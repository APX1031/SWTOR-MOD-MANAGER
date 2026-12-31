using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FileChanger;

namespace ModManager;

// SYNC: the same mods on several PCs, through a folder that all of them can reach (Google Drive, a network folder, a USB disk).
//
//   <sync folder>\PCs\<name>-<id>-<number>.snap    what a PC had after its last sync: its list and which files belong to it
//   <sync folder>\files\<id>-<time>-<n>.pack       the files, many in one: a cloud drive takes a few big files far faster than 35000 small ones
//
// A PC only ever writes its own files there, under names that are never used again. So two PCs can't write over each other, and a cloud drive
// never has to make a "conflicted copy". Every file is known by its SHA-256. It is checked before it goes into files\, and nothing goes in
// before all of it has arrived: a list never comes without its files.
//
// Who has changed something? Each PC keeps the last common state (see Common). What differs from it on one side only is a change of that side.
// Nothing is ever deleted from files\: a file that no line uses does no harm.
//
// What stays on its own PC: options, logins and passwords, the game folder, backups, the FAST SWAP cache.

sealed class SyncFile
{
	public string Hash { get; set; }
	public long Size { get; set; }
	public DateTime Time { get; set; }
}

sealed class SyncPlace
{
	public string Pack { get; set; }
	public long At { get; set; }
	public int Length { get; set; }
}

sealed class SyncState
{
	public int Format { get; set; } = ModSync.FORMAT;
	public string Id { get; set; }
	public string Name { get; set; }
	public string App { get; set; }
	public long Number { get; set; }
	public DateTime Made { get; set; }
	public Dictionary<string, long> Seen { get; set; } = new();       // the last state of each other PC that is in this one
	public List<string> List { get; set; } = new();                   // settings.txt, with the lines from BROKEN back in their places
	public Dictionary<string, List<string>> Remembered { get; set; } = new();
	public Dictionary<string, SyncFile> Files { get; set; } = new();  // by path in files\, with /
	public Dictionary<string, SyncPlace> Places { get; set; } = new();   // by hash
	public Dictionary<string, string> Overruled { get; set; } = new();   // path -> hash of the version that lost: the PC that has it keeps a copy
}

// a message for the user. Nothing is broken, and the next sync goes on from there
class SyncStop : Exception { public SyncStop(string text) : base(text) { } }
// the other PC, or the cloud, isn't through yet
sealed class SyncWaits : SyncStop { public SyncWaits(string text) : base(text) { } }
// only the user can decide this, and nobody was asked
sealed class SyncAsks : SyncStop { public SyncAsks(string text) : base(text) { } }

enum SyncAnswer { Cancel, Mine, Theirs }

sealed class SyncQuestion
{
	public bool First;               // the two PCs have no common state yet
	public string Peer;
	public DateTime Made;
	public List<string> Mine, Theirs;
	public List<string> Clashes = new();   // what both have changed
}

sealed class SyncTake
{
	public string Path;
	public SyncFile File;
	public SyncPlace Place;
	public SyncFile Here;            // what was there when it was planned (null: nothing)
	public bool KeepOld;
	public string From;
}

sealed class SyncPlan
{
	public List<string> Before, List;
	public Dictionary<string, List<string>> Remembered;
	public readonly List<SyncTake> Takes = new();
	public readonly List<SyncState> Peers = new();
	public readonly Dictionary<string, string> Overruled = new(StringComparer.OrdinalIgnoreCase);
	public int Clashing;             // files that both have changed
	public bool ListChanges => !ModSync.SameList(List, Before);
	public bool Merged;
}

sealed class ModSync
{
	public const int FORMAT = 1;
	const long BIGGEST = 1500L << 20;
	public const long SPARE = 8L << 30;
	static readonly Regex StateName = new(@"^(.+)-([0-9a-f]{8})-(\d{6,})\.snap$", RegexOptions.IgnoreCase);

	readonly string files, data, hub, name, app;
	public string Id { get; }
	public Action<string, long, long> Tell = (_, _, _) => { };
	public long Spare = SPARE, PackSize = 96L << 20;       // (the tests have less)
	public TimeSpan KeepPacks = TimeSpan.FromDays(3);

	string StatesDir => Path.Combine(hub, "PCs");
	string PacksDir => Path.Combine(hub, "files");
	string SeenDir => Path.Combine(data, "seen");
	string IncomingDir => Path.Combine(data, "incoming");
	public string ReplacedDir => Path.Combine(data, "replaced");

	public ModSync(string files, string data, string hub, string id, string name, string app)
	{
		(this.files, this.data, this.hub, Id, this.app) = (Path.GetFullPath(files), Path.GetFullPath(data), Path.GetFullPath(hub), id, app);
		this.name = Regex.Replace(name, @"[^\w ()]", "_");
	}

	// ---- the files of a list ------------------------------------------------------------------------

	// only what stays inside files\: the paths of another PC are not to be trusted
	public static string Clean(string file)
	{
		if (string.IsNullOrWhiteSpace(file)) return null;
		string path = file.Replace('\\', '/');
		if (path.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0 || path.Any(c => c < ' ')) return null;
		foreach (string part in path.Split('/'))
			if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.StartsWith(' ')
			    || Device.IsMatch(part)) return null;
		return path;
	}

	string Local(string path) => Path.Combine(files, path.Replace('/', '\\'));

	static readonly Regex Device = new(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	static IEnumerable<string> FilesOf(IEnumerable<string> list) =>
		list.Select(l => SettingsDocument.Classify(l, 0).File).Select(Clean).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase);

	Dictionary<string, SyncFile> known;   // path -> what it was the last time it was read
	string KnownFile => Path.Combine(data, "hashes.json");

	Dictionary<string, SyncFile> Known => known ??= Dict(ReadJson<Dictionary<string, SyncFile>>(KnownFile));

	static Dictionary<string, T> Dict<T>(Dictionary<string, T> from)
	{
		var d = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
		foreach (var (k, v) in from ?? new()) if (v != null) d[k] = v;
		return d;
	}

	// what the lines need and what is here of it. Only files that have changed since the last time are read
	Dictionary<string, SyncFile> Scan(IEnumerable<string> list, CancellationToken stop)
	{
		var found = new Dictionary<string, SyncFile>(StringComparer.OrdinalIgnoreCase);
		var toRead = new List<(string Path, FileInfo Info)>();
		foreach (string path in FilesOf(list))
		{
			var info = new FileInfo(Local(path));
			if (!info.Exists) continue;
			if (info.Length > BIGGEST) throw new SyncStop($"{path} is bigger than 1.5 GB, which SYNC can't send.");
			if (Known.TryGetValue(path, out var k) && k.Size == info.Length && k.Time == info.LastWriteTimeUtc) found[path] = k;
			else toRead.Add((path, info));
		}
		if (toRead.Count == 0) return found;

		long total = toRead.Sum(r => r.Info.Length), done = 0;
		var read = new SyncFile[toRead.Count];
		Parallel.For(0, toRead.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stop }, i =>
		{
			var (path, info) = toRead[i];
			string hash;
			using (var f = Open(info.FullName, path)) hash = Convert.ToHexString(SHA256.HashData(f));
			var after = new FileInfo(info.FullName);
			if (after.Length != info.Length || after.LastWriteTimeUtc != info.LastWriteTimeUtc) throw new SyncWaits($"{path} is being written right now.");
			read[i] = new SyncFile { Hash = hash, Size = info.Length, Time = info.LastWriteTimeUtc };
			Tell("READING YOUR MODS", Interlocked.Add(ref done, info.Length), total);
		});
		for (int i = 0; i < read.Length; i++) found[toRead[i].Path] = Known[toRead[i].Path] = read[i];
		WriteJson(KnownFile, Known);
		return found;
	}

	static FileStream Open(string file, string path)
	{
		for (int attempt = 0; ; attempt++)
		{
			try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				if (attempt == 5) throw new SyncWaits($"{path} can't be read right now: {ex.Message}");
				Thread.Sleep(100);
			}
		}
	}

	// ---- the states -----------------------------------------------------------------------------------

	static T ReadJson<T>(string file) where T : class
	{
		try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file)) : null; }
		catch { return null; }
	}

	static void WriteJson<T>(string file, T what)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file));
		File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(what));
		File.Move(file + ".tmp", file, true);
	}

	static byte[] Pack(SyncState s)
	{
		using var ms = new MemoryStream();
		using (var gz = new GZipStream(ms, CompressionLevel.Fastest, true)) JsonSerializer.Serialize(gz, s);
		return ms.ToArray();
	}

	static SyncState Unpack(byte[] bytes)
	{
		using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
		var s = JsonSerializer.Deserialize<SyncState>(gz);
		if (s.Format > FORMAT) return s;
		(s.Files, s.Overruled, s.Places, s.List, s.Seen, s.Remembered) = (Dict(s.Files), Dict(s.Overruled), s.Places ?? new(), s.List ?? new(), s.Seen ?? new(), s.Remembered ?? new());
		return s;
	}

	List<(string File, string Name, string Id, long Number)> StatesInHub()
	{
		if (!Directory.Exists(StatesDir)) return new();
		return new DirectoryInfo(StatesDir).GetFiles("*.snap").Select(f => (f, m: StateName.Match(f.Name))).Where(x => x.m.Success)
			.Select(x => (x.f.FullName, x.m.Groups[1].Value, x.m.Groups[2].Value.ToLowerInvariant(), long.Parse(x.m.Groups[3].Value))).ToList();
	}

	string SeenPath(string id, long number) => Path.Combine(SeenDir, $"{id}-{number:000000}.snap");

	SyncState Kept(string id, long number)
	{
		try { return number > 0 && File.Exists(SeenPath(id, number)) ? Unpack(File.ReadAllBytes(SeenPath(id, number))) : null; }
		catch { return null; }
	}

	void Keep(SyncState s)
	{
		Directory.CreateDirectory(SeenDir);
		File.WriteAllBytes(SeenPath(s.Id, s.Number) + ".tmp", Pack(s));
		File.Move(SeenPath(s.Id, s.Number) + ".tmp", SeenPath(s.Id, s.Number), true);
	}

	Dictionary<string, long> SeenNow => ReadJson<Dictionary<string, long>>(Path.Combine(data, "seen.json")) ?? new();

	// the last one that this PC has sent
	SyncState Own()
	{
		long number = SeenNow.GetValueOrDefault(Id);
		return Kept(Id, number);
	}

	// Is there anything new from another PC? Only looks at names, so it's quick
	public List<string> News()
	{
		var seen = SeenNow;
		return StatesInHub().Where(s => s.Id != Id && s.Number > seen.GetValueOrDefault(s.Id)).Select(s => s.Name).Distinct().ToList();
	}

	public bool SyncedBefore => SeenNow.Count > 0;

	List<SyncState> Peers()
	{
		var peers = new List<SyncState>();
		foreach (var pc in StatesInHub().Where(s => s.Id != Id).GroupBy(s => s.Id))
		{
			var newest = pc.OrderByDescending(s => s.Number).First();
			SyncState state;
			try { state = Kept(newest.Id, newest.Number) ?? Unpack(File.ReadAllBytes(newest.File)); }
			catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
			{
				throw new SyncWaits($"The mod list of {newest.Name} hasn't arrived completely yet.");
			}
			if (state.Format > FORMAT) throw new SyncStop($"{newest.Name} has a newer version of the Mod Manager. Update this one first.");
			if (state.Id != newest.Id || state.Number != newest.Number) throw new SyncStop($"The state of {newest.Name} in the sync folder is damaged. Press SYNC on {newest.Name} once more.");
			peers.Add(state);
		}
		return peers;
	}

	// The last state that this PC and another one have in common. sure: no doubt that it is the last one. When both have synced past each other
	// there are two, and what they say may be out of date for the other: then nothing is taken for a change of one side only
	(SyncState State, bool Sure) Common(SyncState peer)
	{
		long number = peer.Seen.GetValueOrDefault(Id), last = SeenNow.GetValueOrDefault(peer.Id);
		var mine = Kept(Id, number);
		var theirs = Kept(peer.Id, last);
		if (mine == null || theirs == null) return (mine ?? theirs, (number == 0 || mine != null) && (last == 0 || theirs != null));
		if (theirs.Seen.GetValueOrDefault(Id) >= mine.Number) return (theirs, true);
		if (mine.Seen.GetValueOrDefault(peer.Id) >= theirs.Number) return (mine, true);
		return (mine, false);
	}

	// ---- 1. what is to be done ------------------------------------------------------------------------

	// Reads everything, asks what has to be asked and fetches the files that are needed. Nothing changes here yet
	public SyncPlan Prepare(List<string> list, Dictionary<string, List<string>> remembered, Func<SyncQuestion, SyncAnswer> ask, CancellationToken stop)
	{
		var plan = new SyncPlan { Before = list, List = list, Remembered = remembered };
		Tell("LOOKING FOR CHANGES", 0, 0);
		var here = Scan(list, stop);
		var want = new Dictionary<string, SyncTake>(StringComparer.OrdinalIgnoreCase);

		foreach (var peer in Peers())
		{
			var (common, sure) = Common(peer);
			var prefer = SyncAnswer.Cancel;   // nobody was asked
			MergeLists(plan, peer, common, sure, ask, ref prefer);

			foreach (var (path, f) in Scan(plan.List.Except(list), stop)) here.TryAdd(path, f);
			foreach (string path in FilesOf(plan.List))
			{
				if (!peer.Files.TryGetValue(path, out var theirs)) continue;
				var mine = want.TryGetValue(path, out var earlier) ? earlier.File : here.GetValueOrDefault(path);
				if (mine?.Hash == theirs.Hash) continue;
				bool take = true, keepOld = false;
				if (mine != null)
				{
					string before = sure ? common?.Files.GetValueOrDefault(path)?.Hash : null;
					if (before == theirs.Hash) continue;            // only changed here
					if (before != mine.Hash)                        // on both, or nobody knows
					{
						take = prefer == SyncAnswer.Cancel ? theirs.Time > mine.Time : prefer == SyncAnswer.Theirs;
						keepOld = true;
						plan.Clashing++;
						if (!take) plan.Overruled[path] = theirs.Hash;
					}
					// this change is known to be the losing one over there, and this PC is the one that has it
					if (peer.Overruled.TryGetValue(path, out string lost) && lost == mine.Hash) keepOld = true;
				}
				if (!take) continue;
				if (!peer.Places.TryGetValue(theirs.Hash, out var place)) throw new SyncStop($"The state of {peer.Name} in the sync folder is damaged. Press SYNC on {peer.Name} once more.");
				want[path] = new SyncTake { Path = path, File = theirs, Place = place, Here = here.GetValueOrDefault(path), KeepOld = keepOld || earlier?.KeepOld == true, From = peer.Name };
			}
			plan.Peers.Add(peer);
		}
		plan.Takes.AddRange(want.Values);
		Fetch(plan.Takes, stop);
		return plan;
	}

	static void MergeLists(SyncPlan plan, SyncState peer, SyncState common, bool sure, Func<SyncQuestion, SyncAnswer> ask, ref SyncAnswer prefer)
	{
		var (mine, theirs) = (plan.List, peer.List);
		bool TakeRemembered(bool all)
		{
			var both = new Dictionary<string, List<string>>(all ? plan.Remembered : peer.Remembered);
			foreach (var (k, v) in all ? peer.Remembered : plan.Remembered) both[k] = v;
			plan.Remembered = both;
			return true;
		}
		if (SameList(mine, theirs)) return;
		if (theirs.All(string.IsNullOrWhiteSpace)) return;
		if (mine.All(string.IsNullOrWhiteSpace)) { plan.List = theirs; TakeRemembered(true); prefer = SyncAnswer.Theirs; return; }

		SyncAnswer Ask(SyncQuestion q)
		{
			q.Peer = peer.Name; q.Made = peer.Made; q.Mine = plan.List; q.Theirs = peer.List;
			if (ask == null) throw new SyncAsks(q.First ? $"This PC and {peer.Name} have different mod lists. Press SYNC and choose one." : $"This PC and {peer.Name} have both changed the same mods. Press SYNC and choose.");
			var answer = ask(q);
			return answer == SyncAnswer.Cancel ? throw new OperationCanceledException() : answer;
		}

		if (common == null)
		{
			prefer = Ask(new SyncQuestion { First = true });
			if (prefer == SyncAnswer.Theirs) { plan.List = theirs; TakeRemembered(true); }
			return;
		}
		if (SameList(common.List, theirs) && sure) return;                                          // only changed here
		if (SameList(common.List, mine) && sure) { plan.List = theirs; TakeRemembered(true); return; }   // only changed there

		var merge = new ListMerge(common.List, mine, theirs);
		if (merge.Clashes.Count > 0)
		{
			prefer = Ask(new SyncQuestion { Clashes = merge.Clashes });
			// (it is about the lists. For the files the newer one still counts)
			plan.List = merge.Result(prefer == SyncAnswer.Mine);
			prefer = SyncAnswer.Cancel;
		}
		else plan.List = merge.Result(true);
		plan.Merged = !SameList(plan.List, mine) && !SameList(plan.List, theirs);
		TakeRemembered(false);
	}

	// ---- 2. fetching ------------------------------------------------------------------------------------

	string Incoming(string hash) => Path.Combine(IncomingDir, hash);

	void Fetch(List<SyncTake> takes, CancellationToken stop)
	{
		var needed = takes.GroupBy(t => t.File.Hash).Select(g => g.First()).Where(t => !File.Exists(Incoming(t.File.Hash))).ToList();
		if (needed.Count == 0) return;

		var notHere = needed.GroupBy(t => t.Place.Pack).Where(g => !HasPack(g.Key, g.Max(t => t.Place.At + t.Place.Length))).ToList();
		if (notHere.Count > 0)
			throw new SyncWaits($"{notHere.First().First().From} is still sending: {notHere.Sum(g => g.Count())} of {needed.Count} files haven't arrived in the sync folder yet. Nothing was changed.");

		long total = needed.Sum(t => t.File.Size), done = 0;
		Directory.CreateDirectory(IncomingDir);
		CheckRoom(IncomingDir, total, "get the mods from the other PC");
		Parallel.ForEach(needed.GroupBy(t => t.Place.Pack), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop }, pack =>
		{
			using var decompressor = new ZstdSharp.Decompressor();
			using var f = OpenPack(pack.Key);
			foreach (var t in pack.OrderBy(t => t.Place.At))
			{
				stop.ThrowIfCancellationRequested();
				byte[] raw;
				try
				{
					var packed = new byte[t.Place.Length];
					f.Position = t.Place.At;
					f.ReadExactly(packed);
					raw = new byte[t.File.Size];
					if (decompressor.Unwrap(packed, raw) != raw.Length || Convert.ToHexString(SHA256.HashData(raw)) != t.File.Hash) throw new InvalidDataException();
				}
				catch (Exception ex) when (ex is InvalidDataException or ZstdSharp.ZstdException or ArgumentException)
				{
					throw new SyncStop($"{t.Path} is damaged in the sync folder ({pack.Key}). Nothing was changed. Delete that pack there, then press SYNC on {t.From}: it sends the files again.");
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					throw new SyncWaits($"The sync folder can't be read right now: {ex.Message} Nothing was changed.");
				}
				File.WriteAllBytes(Incoming(t.File.Hash) + ".tmp", raw);
				File.Move(Incoming(t.File.Hash) + ".tmp", Incoming(t.File.Hash), true);
				Tell("GETTING MODS", Interlocked.Add(ref done, raw.Length), total);
			}
		});
	}

	bool HasPack(string pack, long length)
	{
		if (pack != Path.GetFileName(pack)) return false;
		var info = new FileInfo(Path.Combine(PacksDir, pack));
		return info.Exists && info.Length >= length;
	}

	FileStream OpenPack(string pack)
	{
		try { return new FileStream(Path.Combine(PacksDir, pack), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new SyncWaits($"The sync folder can't be read right now: {ex.Message} Nothing was changed."); }
	}

	void CheckRoom(string where, long needed, string what)
	{
		long free;
		try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(where))).AvailableFreeSpace; }
		catch { return; }   // a network folder: it says so itself
		if (free - needed < Spare)
			throw new SyncStop($"Not enough room on {Path.GetPathRoot(Path.GetFullPath(where)).TrimEnd('\\')} to {what}: {free >> 30} GB free, {(needed + Spare - free >> 30) + 1} GB more needed. Free some up, then press SYNC again. It goes on where it stopped.");
	}

	// ---- 3. putting them in ---------------------------------------------------------------------------

	// The files go in here, the list after that. Throws before the first one if something has changed since Prepare
	public (int Files, int Kept) Place(SyncPlan plan)
	{
		foreach (var t in plan.Takes)
		{
			var info = new FileInfo(Local(t.Path));
			if (!File.Exists(Incoming(t.File.Hash)) || (t.Here == null ? info.Exists : !info.Exists || info.Length != t.Here.Size || info.LastWriteTimeUtc != t.Here.Time))
				throw new SyncWaits($"{t.Path} has changed in the meantime.");
		}
		string kept = null;
		int copies = 0;
		var uses = plan.Takes.GroupBy(t => t.File.Hash).ToDictionary(g => g.Key, g => g.Count());
		try
		{
			foreach (var t in plan.Takes)
			{
				string to = Local(t.Path), from = Incoming(t.File.Hash);
				Directory.CreateDirectory(Path.GetDirectoryName(to));
				if (t.Here != null && t.KeepOld)
				{
					kept ??= Path.Combine(ReplacedDir, DateTime.Now.ToString("yyyy-MM-dd HHmmss"));
					string copy = Path.Combine(kept, t.Path.Replace('/', '\\'));
					Directory.CreateDirectory(Path.GetDirectoryName(copy));
					File.Copy(to, copy, true);
					copies++;
				}
				// (same size and same time, but other bytes: nothing would notice that it has changed)
				var time = t.Here != null && t.Here.Size == t.File.Size && t.Here.Time == t.File.Time ? DateTime.UtcNow : t.File.Time;
				bool last = --uses[t.File.Hash] == 0;
				string ready = from;
				if (!last) File.Copy(from, ready = from + ".copy", true);
				File.SetLastWriteTimeUtc(ready, time);
				SafeFile.Retry(() =>
				{
					if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
					File.Move(ready, to, true);
				});
				var now = new FileInfo(to);
				Known[t.Path] = new SyncFile { Hash = t.File.Hash, Size = now.Length, Time = now.LastWriteTimeUtc };
			}
		}
		finally { WriteJson(KnownFile, Known); }
		return (plan.Takes.Count, copies);
	}

	// after the list is saved: what the others had is in here now
	public void Done(SyncPlan plan)
	{
		var seen = SeenNow;
		foreach (var p in plan.Peers) { Keep(p); seen[p.Id] = p.Number; }
		WriteJson(Path.Combine(data, "seen.json"), seen);
		try { if (Directory.Exists(IncomingDir)) Directory.Delete(IncomingDir, true); } catch { }   // (ours alone)
	}

	// ---- 4. sending --------------------------------------------------------------------------------------

	string PlacesFile => Path.Combine(data, "places.json");

	// how much has to be sent, before compression. sure: asks before a lot is sent
	public (int Files, long Bytes) ToSend(List<string> list, CancellationToken stop)
	{
		var files = Scan(list, stop);
		var places = GoodPlaces(files, out _);
		var todo = files.Values.DistinctBy(f => f.Hash).Where(f => !places.ContainsKey(f.Hash)).ToList();
		return (todo.Count, todo.Sum(f => f.Size));
	}

	// where the files are already. A pack of this PC that is mostly out of date doesn't count: what is still needed of it is sent once more, and
	// then it can go
	Dictionary<string, SyncPlace> GoodPlaces(Dictionary<string, SyncFile> files, out List<SyncState> all)
	{
		var newest = StatesInHub().GroupBy(s => s.Id).Select(g => g.MaxBy(s => s.Number)).ToList();
		all = newest.Where(s => s.Id != Id).Select(s => { try { return Kept(s.Id, s.Number) ?? Unpack(File.ReadAllBytes(s.File)); } catch { return null; } }).ToList();
		var own = Own();
		if (own != null) all.Add(own);
		var packs = Directory.Exists(PacksDir) ? new DirectoryInfo(PacksDir).GetFiles("*.pack").ToDictionary(f => f.Name, f => f.Length, StringComparer.OrdinalIgnoreCase) : new();

		var places = new Dictionary<string, SyncPlace>();
		var sent = ReadJson<Dictionary<string, SyncPlace>>(PlacesFile) ?? new();
		foreach (var source in all.Where(s => s != null).Select(s => s.Places).Append(sent))
			foreach (var (hash, place) in source)
				if (packs.TryGetValue(place.Pack, out long length) && length >= place.At + place.Length) places.TryAdd(hash, place);

		var used = files.Values.Select(f => f.Hash).ToHashSet();
		foreach (var pack in places.GroupBy(p => p.Value.Pack).Where(g => g.Key.StartsWith(Id, StringComparison.OrdinalIgnoreCase)).ToList())
			if (packs[pack.Key] > 1 << 20 && pack.Where(p => used.Contains(p.Key)).Sum(p => (long)p.Value.Length) < packs[pack.Key] * 0.4)
				foreach (var (hash, _) in pack) places.Remove(hash);
		return places;
	}

	// Sends what the others don't have yet. The state goes last: whoever sees it can count on the files. Nothing is sent when nothing has changed
	public (int Files, long Bytes) Send(List<string> list, Dictionary<string, List<string>> remembered, Dictionary<string, string> overruled, CancellationToken stop)
	{
		var now = Scan(list, stop);
		var own = Own();
		var places = GoodPlaces(now, out var all);
		var todo = now.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).DistinctBy(f => f.Value.Hash).Where(f => !places.ContainsKey(f.Value.Hash)).ToList();
		// has every other PC been told that its last state is in here, if it isn't the same as this one? (Without that, both would ask the same question)
		var before = SeenNow;
		bool told = own != null && all.All(p => p == null || p.Id == Id || p.Number > before.GetValueOrDefault(p.Id) || own.Seen.GetValueOrDefault(p.Id) >= p.Number
		                                        || SameList(p.List, list) && SameFiles(p.Files, now));
		if (told && todo.Count == 0 && overruled.Count == 0 && SameList(own.List, list) && SameFiles(own.Files, now) && now.Values.All(f => own.Places.TryGetValue(f.Hash, out var p) && p.Pack == places[f.Hash].Pack))
			return (0, 0);

		Directory.CreateDirectory(PacksDir);
		Directory.CreateDirectory(StatesDir);
		ReadMe();
		var sent = ReadJson<Dictionary<string, SyncPlace>>(PlacesFile) ?? new();
		long total = todo.Sum(t => t.Value.Size), done = 0;
		int n = 0;
		string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();   // never used twice
		for (int at = 0; at < todo.Count;)
		{
			var batch = new List<KeyValuePair<string, SyncFile>>();
			for (long size = 0; at < todo.Count && (batch.Count == 0 || size + todo[at].Value.Size <= PackSize && batch.Count < 4000); at++) { batch.Add(todo[at]); size += todo[at].Value.Size; }
			// a cloud drive keeps on C: what it hasn't sent yet, whatever its own letter is
			CheckRoom(PacksDir, batch.Sum(b => b.Value.Size), "send your mods");
			if (IsGoogleDrive(PacksDir)) CheckRoom(Environment.SystemDirectory, batch.Sum(b => b.Value.Size), "send your mods (Google Drive keeps them there until they are uploaded)");

			var packed = new byte[batch.Count][];
			Parallel.For(0, batch.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), CancellationToken = stop }, i =>
			{
				var raw = new byte[batch[i].Value.Size];
				using (var f = Open(Local(batch[i].Key), batch[i].Key))
					if (f.Length != raw.Length) throw new SyncWaits($"{batch[i].Key} is being written right now.");
					else f.ReadExactly(raw);
				if (Convert.ToHexString(SHA256.HashData(raw)) != batch[i].Value.Hash) throw new SyncWaits($"{batch[i].Key} is being written right now.");
				using var compressor = new ZstdSharp.Compressor(3);
				packed[i] = compressor.Wrap(raw).ToArray();
				Tell("SENDING MODS", Interlocked.Add(ref done, raw.Length), total);
			});
			string pack = $"{Id}-{stamp}-{++n:0000}.pack";
			using (var f = new FileStream(Path.Combine(PacksDir, pack), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20))
				for (int i = 0; i < batch.Count; i++)
				{
					sent[batch[i].Value.Hash] = places[batch[i].Value.Hash] = new SyncPlace { Pack = pack, At = f.Position, Length = packed[i].Length };
					f.Write(packed[i]);
				}
			WriteJson(PlacesFile, sent);   // stopped now, it goes on from here
		}
		stop.ThrowIfCancellationRequested();

		var seen = SeenNow;
		var state = new SyncState { Id = Id, Name = name, App = app, Made = DateTime.UtcNow, List = list, Remembered = remembered, Files = now };
		state.Number = Math.Max(seen.GetValueOrDefault(Id), StatesInHub().Where(s => s.Id == Id).Select(s => s.Number).DefaultIfEmpty().Max()) + 1;
		foreach (var (id, number) in seen) if (id != Id) state.Seen[id] = number;
		foreach (string hash in now.Values.Select(f => f.Hash).Distinct()) state.Places[hash] = places[hash];
		// (those of the last one are still needed until every PC has seen it)
		if (own != null && all.Any(p => p == null || p.Id != Id && p.Seen.GetValueOrDefault(Id) < own.Number))
			foreach (var (path, hash) in own.Overruled) state.Overruled[path] = hash;
		foreach (var (path, hash) in overruled) state.Overruled[path] = hash;

		Keep(state);
		string file = Path.Combine(StatesDir, $"{name}-{Id}-{state.Number:000000}.snap");
		File.Copy(SeenPath(Id, state.Number), file + ".tmp", true);
		File.Move(file + ".tmp", file, true);
		seen[Id] = state.Number;
		WriteJson(Path.Combine(data, "seen.json"), seen);
		try { CleanUp(state, all); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		return (todo.Count, total);
	}

	public static bool IsGoogleDrive(string folder)
	{
		try { return new DriveInfo(Path.GetPathRoot(folder)).VolumeLabel == "Google Drive"; }
		catch { return false; }
	}

	// Blank lines don't count: parking lines in BROKEN and taking them back can leave one more, and that would go back and forth for ever
	public static bool SameList(IEnumerable<string> a, IEnumerable<string> b) =>
		a.Where(l => !string.IsNullOrWhiteSpace(l)).SequenceEqual(b.Where(l => !string.IsNullOrWhiteSpace(l)));

	static bool SameFiles(Dictionary<string, SyncFile> a, Dictionary<string, SyncFile> b) =>
		a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var g) && g.Hash == f.Value.Hash);

	// Only what this PC has written itself: states from before, and packs that no PC needs any more
	void CleanUp(SyncState now, List<SyncState> all)
	{
		foreach (var old in StatesInHub().Where(s => s.Id == Id && s.Number < now.Number)) File.Delete(old.File);
		if (all.Contains(null)) return;   // one couldn't be read: nobody knows what it needs
		var needed = all.Where(s => s.Id != Id).Append(now).SelectMany(s => s.Places.Values).Select(p => p.Pack).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var pack in new DirectoryInfo(PacksDir).GetFiles(Id + "-*.pack"))
			if (!needed.Contains(pack.Name) && DateTime.UtcNow - pack.LastWriteTimeUtc > KeepPacks) pack.Delete();
		// here: what a later sync can still need to compare with
		var seen = SeenNow;
		long oldest = all.Where(s => s.Id != Id).Select(s => s.Seen.GetValueOrDefault(Id)).Where(n => n > 0).DefaultIfEmpty(now.Number).Min();
		foreach (string kept in Directory.GetFiles(SeenDir, "*.snap"))
		{
			var parts = Path.GetFileNameWithoutExtension(kept).Split('-');
			if (parts.Length != 2 || !long.TryParse(parts[1], out long number)) continue;
			if (parts[0] == Id ? number < oldest : number < seen.GetValueOrDefault(parts[0])) File.Delete(kept);
		}
	}

	void ReadMe()
	{
		string file = Path.Combine(hub, "READ ME.txt");
		if (File.Exists(file)) return;
		File.WriteAllText(file, "The SWTOR Mod Manager keeps the mods of your PCs in sync through this folder.\r\n\r\n" +
			"Please don't change, rename or move anything in here. To get the mods onto another PC, open the Mod Manager there and press SYNC.\r\n" +
			"There are no passwords, logins or options in here, only the mod list and the mod files.\r\n\r\n" +
			"No longer need it? Switch SYNC off on every PC, then you can delete the whole folder. The mods on your PCs stay.\r\n");
	}
}

// Three lists: how it was, and what two PCs have made of it. What only one of them has changed goes in. Where both have changed the same place,
// it's a clash, unless both have only added something there: then both go in.
sealed class ListMerge
{
	readonly List<(List<string> Lines, List<string> Other)> parts = new();   // Other: null when there is no choice
	public readonly List<string> Clashes = new();

	public List<string> Result(bool mine) => parts.SelectMany(p => mine || p.Other == null ? p.Lines : p.Other).ToList();

	public ListMerge(List<string> before, List<string> mine, List<string> theirs)
	{
		var a = Match(before, mine);
		var b = Match(before, theirs);
		int o = 0, m = 0, t = 0;
		while (o <= before.Count)
		{
			// the next line that all three have
			int next = o;
			while (next < before.Count && (a[next] < 0 || b[next] < 0)) next++;
			int mEnd = next < before.Count ? a[next] : mine.Count, tEnd = next < before.Count ? b[next] : theirs.Count;
			Part(before.GetRange(o, next - o), mine.GetRange(m, mEnd - m), theirs.GetRange(t, tEnd - t), mine, m);
			if (next == before.Count) break;
			parts.Add((new List<string> { before[next] }, null));
			(o, m, t) = (next + 1, mEnd + 1, tEnd + 1);
		}
	}

	void Part(List<string> was, List<string> x, List<string> y, List<string> mine, int at)
	{
		if (was.Count + x.Count + y.Count == 0) return;
		if (ModSync.SameList(y, was) || ModSync.SameList(x, y)) { parts.Add((x, null)); return; }
		if (ModSync.SameList(x, was)) { parts.Add((y, null)); return; }
		if (was.All(string.IsNullOrWhiteSpace))
		{
			var both = x.Where(l => l.Trim().Length > 0).ToHashSet();
			// (mods without a category of their own have to stay in front of a new category, or they would end up in it)
			var order = y.Any(both.Contains) ? null : Starts(y) || !Has(x) ? x.Concat(y) : Starts(x) || !Has(y) ? y.Concat(x) : null;
			if (order != null) { parts.Add((order.ToList(), null)); return; }
		}
		parts.Add((x, y));
		foreach (string name in Names(x, mine, at).Concat(Names(y, mine, at)).Distinct())
			if (!Clashes.Contains(name)) Clashes.Add(name);
	}

	static bool IsHeader(string raw) => SettingsDocument.Classify(raw, 0).Kind == LineKind.Header;
	static bool Has(List<string> part) => part.Any(IsHeader);
	static bool Starts(List<string> part) => part.FirstOrDefault(l => l.Trim().Length > 0) is { } first && IsHeader(first);

	// the mods a changed place is in
	static IEnumerable<string> Names(List<string> part, List<string> mine, int at)
	{
		bool first = true;
		foreach (string raw in part)
		{
			var line = SettingsDocument.Classify(raw, 0);
			if (line.Kind is LineKind.Title) yield return SettingsDocument.SplitTitle(raw).title;
			else if (line.Kind is LineKind.Header) yield return line.Target;
			else if (first && line.Kind != LineKind.Blank)
				for (int i = Math.Min(at, mine.Count) - 1; i >= 0; i--)
				{
					var above = SettingsDocument.Classify(mine[i], 0);
					if (above.Kind is not (LineKind.Title or LineKind.Header)) continue;
					yield return above.Kind == LineKind.Title ? SettingsDocument.SplitTitle(mine[i]).title : above.Target;
					break;
				}
			if (line.Kind != LineKind.Blank) first = false;
		}
	}

	// for every line of a: where it is in b, or -1. In the same order in both ("patience diff": lines that are there only once hold on to each other,
	// and between them it goes on the same way). It doesn't have to be the longest match: a worse one only makes more clashes, never a wrong merge
	internal static int[] Match(List<string> a, List<string> b)
	{
		var to = new int[a.Count];
		Array.Fill(to, -1);
		var work = new Stack<(int A, int AEnd, int B, int BEnd)>();
		work.Push((0, a.Count, 0, b.Count));
		while (work.Count > 0)
		{
			var (lo, hi, from, end) = work.Pop();
			while (lo < hi && from < end && a[lo] == b[from]) to[lo++] = from++;
			while (lo < hi && from < end && a[hi - 1] == b[end - 1]) to[--hi] = --end;
			if (lo >= hi || from >= end) continue;

			var inA = new Dictionary<string, int>();
			for (int i = lo; i < hi; i++) inA[a[i]] = inA.ContainsKey(a[i]) ? -1 : i;
			var inB = new Dictionary<string, int>();
			for (int i = from; i < end; i++) inB[b[i]] = inB.ContainsKey(b[i]) ? -1 : i;
			var pairs = inA.Where(p => p.Value >= 0 && inB.GetValueOrDefault(p.Key, -1) >= 0).Select(p => (A: p.Value, B: inB[p.Key])).OrderBy(p => p.A).ToList();
			if (pairs.Count == 0) continue;

			// the longest run of them that is in order in both
			var tails = new List<int>();
			var previous = new int[pairs.Count];
			for (int i = 0; i < pairs.Count; i++)
			{
				int l = 0, r = tails.Count;
				while (l < r) { int mid = (l + r) / 2; if (pairs[tails[mid]].B < pairs[i].B) l = mid + 1; else r = mid; }
				previous[i] = l > 0 ? tails[l - 1] : -1;
				if (l == tails.Count) tails.Add(i); else tails[l] = i;
			}
			var run = new List<(int A, int B)>();
			for (int i = tails[^1]; i >= 0; i = previous[i]) run.Add(pairs[i]);
			run.Reverse();
			int pa = lo, pb = from;
			foreach (var (x, y) in run)
			{
				to[x] = y;
				work.Push((pa, x, pb, y));
				(pa, pb) = (x + 1, y + 1);
			}
			work.Push((pa, hi, pb, end));
		}
		return to;
	}
}
