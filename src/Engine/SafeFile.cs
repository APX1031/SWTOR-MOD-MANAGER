using System;
using System.IO;
using System.Text;
using System.Threading;

namespace FileChanger;

// MOD MANAGER: writes a file so that a crash or a power cut leaves the old one or the new one, never half of it.
//
// Windows puts renames on the disk in order, but the contents of a file whenever it gets to it. After a power cut a
// file can have its name and its size and still be empty or half full. So the new one is written under another name,
// goes to the disk, and only then takes its place. The flush after that is for the rename: what the caller changes
// next must not get to the disk before it. (The tests cover the order of these steps. That the flushes do their part,
// only a real power cut could show.)
static class SafeFile
{
	// Copies an archive before it is patched. "unfinished" is the name the copy has until it is complete; same drive as "to".
	// A virus scanner or a sync tool can have the new file open: each step waits as long as the patch waits for an archive
	// that is in use, about 12 seconds.
	//
	// The copy of a read-only file would be read-only too, and then it can't be flushed or replaced: the mark comes off the copy.
	// A read-only "to" was protected by somebody.
	// copied: asked when all of it is there. It throws when the original was changed meanwhile: then the copy never gets its name
	public static void Copy(string from, string to, string unfinished, int tries = 48, Action copied = null)
	{
		string name = Path.GetFileName(from);
		to = Path.GetFullPath(to);
		if (File.Exists(to) && new FileInfo(to).IsReadOnly)
			throw new IOException(to + " is outdated, but it is read-only and can't be replaced. Switch read-only off or move the file away, then patch again. " + name + " was not changed.");
		try
		{
			Delete(unfinished, tries);
			if (File.Exists(to) && FreeSpace(to) < new FileInfo(from).Length) Delete(to, tries);   // no room for both, and the old one is outdated
			File.Copy(from, unfinished, overwrite: true);
			try { copied?.Invoke(); }
			catch
			{
				try { Delete(unfinished, tries: 1); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // several GB
				throw;
			}
			Writable(unfinished);
			Retry(() => Flush(unfinished), tries);
			Retry(() => Replace(unfinished, to), tries);
			try { Retry(() => Flush(to), Math.Min(tries, 8)); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // a virus scanner has it open: all of it is there, only not for certain yet (see WriteText)
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// the new copy is open somewhere, or the old one it replaces; without a new one it is the archive
			var holders = InUse(ex) || ex is UnauthorizedAccessException
				? ModManager.FileLocks.WhoHas(File.Exists(unfinished) ? Path.GetFullPath(unfinished) : from, to) : new();
			throw new IOException("The copy of " + name + " in " + Path.GetDirectoryName(to) + " could not be made: " + ex.Message.TrimEnd('.') + "."
				+ (holders.Count > 0 ? " It is held open by: " + string.Join(", ", holders) + "." : "") + " " + name + " was not changed.", ex);
		}
	}

	// (enough when Windows can't tell: a network folder without a drive letter is no drive)
	internal static Func<string, long> FreeSpace = path =>
	{
		try { return new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace; }
		catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return long.MaxValue; }
	};

	// Replacing a file that another program has open is "access denied" for Windows, as if the right to change it were missing.
	// Opening it tells the two apart: when it is in use, that fails with "in use".
	public static void Replace(string unfinished, string path)
	{
		try { File.Move(unfinished, path, overwrite: true); }
		catch (UnauthorizedAccessException) when (File.Exists(path))
		{
			File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
			File.Move(unfinished, path, overwrite: true);   // it has been let go just now
		}
	}

	// takes the read-only mark off; true when there was one
	public static bool Writable(string path)
	{
		var file = new FileInfo(path);
		if (!file.Exists || !file.IsReadOnly) return false;
		file.IsReadOnly = false;
		return true;
	}

	// Not while another program has it open for itself, or a part of it locked, and not without the right to read it.
	public static bool CanBeRead(string path)
	{
		try
		{
			using var file = File.OpenRead(path);
			file.ReadByte();
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
	}

	// no error when it isn't there; a read-only file goes too
	public static void Delete(string path, int tries = 20) => Retry(() =>
	{
		Writable(path);
		if (File.Exists(path)) File.Delete(path);
	}, tries);

	public static void WriteText(string path, string text, int tries = 5)
	{
		string unfinished = path + ".tmp";
		Retry(() =>
		{
			Writable(unfinished);   // one that was left behind read-only would block this for good
			using var file = new FileStream(unfinished, FileMode.Create, FileAccess.Write, FileShare.None);
			file.Write(Encoding.UTF8.GetBytes(text));
			file.Flush(flushToDisk: true);
		}, tries);
		Retry(() => { Writable(path); Replace(unfinished, path); }, tries);
		try { Retry(() => Flush(path), tries); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // it is in place, only not for certain yet
	}

	// everything written to the file so far goes to the disk, also what other programs wrote
	public static void Flush(string path)
	{
		using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
		RandomAccess.FlushToDisk(file);
	}

	// another program has it open (sharing or lock violation)
	public static bool InUse(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;

	// also when that was the reason for another failure (see Copy)
	public static bool DiskFull(Exception ex) => ex != null && (ex is IOException && (ex.HResult & 0xFFFF) is 112 or 39 || DiskFull(ex.InnerException));

	internal static int Pause = 250;   // ms between two tries; the tests don't wait that long

	// An antivirus or the launcher can have a file open for a moment. A file that isn't there won't come either.
	public static void Retry(Action step, int tries = 20)
	{
		for (int i = 1; ; i++)
			try { step(); return; }
			catch (Exception ex) when (i < tries && ex is IOException or UnauthorizedAccessException && ex is not (FileNotFoundException or DirectoryNotFoundException))
			{
				Thread.Sleep(Pause);
			}
	}
}
