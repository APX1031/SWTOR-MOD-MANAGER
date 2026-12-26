using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FileChanger;

    public class Config
{
	public List<string> torFiles { get; set; } = new();
	public Dictionary<string, string> changeList { get; set; } = new(); // game path, replacement file
	public Dictionary<ulong, string> hashChangeList { get; set; } = new(); // hash, replacement file
	public Dictionary<string, string> nodeChangeList { get; set; } = new(); // node, replacement file
	public Dictionary<uint, string> wemChangeList { get; set; } = new(); // wem id, replacement file (or a game wem id as file name)

	/// <summary>settings.txt line number (1 based) that a "replace" entry came from, keyed by game path.</summary>
	public Dictionary<string, int> lineNumberByGamePath { get; set; } = new();

	/// <summary>settings.txt line number (1 based) that a "replacehash" entry came from, keyed by hash.</summary>
	public Dictionary<ulong, int> lineNumberByHash { get; set; } = new();

	/// <summary>settings.txt line number (1 based) that a "replacewem" entry came from, keyed by WEM id.</summary>
	public Dictionary<uint, int> lineNumberByWem { get; set; } = new();

	//public HashSet<ulong> bucketList { get; set; } = new(); // todo don't pass this?
	public bool createBackup { get; set; }

	/// <summary>
	/// Hashes that must compress at max strength (22) instead of the fast default when
	/// ReplaceFiles gets to them. Populated by ReplaceNodes for the rewritten bucket files a
	/// node patch produces - those need to stay as small as the old fixed-level-22 default
	/// made them, or they blow past their original archive slot and get relocated to the end
	/// of the archive instead of patched in place, which some consumers don't pick up.
	/// </summary>
	public HashSet<ulong> highCompressionHashes { get; set; } = new();

	/// <summary>MOD MANAGER: called with an archive's path right before the first write to it.</summary>
	public Action<string> beforeArchiveWrite { get; set; }

	/// <summary>
	/// MOD MANAGER: (archive, existing backup) -> true when the backup is from an older game version and the
	/// archive in the game folder is a clean copy of the current one, so the backup should be replaced.
	/// Without it an existing backup is always kept.
	/// </summary>
	public Func<string, string, bool> backupIsStale { get; set; }

	/// <summary>MOD MANAGER: true when this archive still holds the mods of an earlier patch. No backup is made of it then.</summary>
	public Func<string, bool> holdsMods { get; set; }

	/// <summary>
	/// MOD MANAGER: asked before each archive is written; a non-null reason stops the run there
	/// (e.g. the game was started mid-patch and would load half-patched archives). Archives already
	/// written stay complete; the rest are left untouched.
	/// </summary>
	public Func<string> stopCheck { get; set; }

	/// <summary>MOD MANAGER: every archive the run wrote to.</summary>
	public HashSet<string> modifiedArchives { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// MOD MANAGER: archive -> its size and date right after the run has written it, and the size it had before.
	/// Once they are different, something else has changed it.
	/// </summary>
	public Dictionary<string, long[]> writtenAs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>MOD MANAGER: archive -> the file hashes the run wrote into it.</summary>
	public Dictionary<string, List<ulong>> archiveHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>MOD MANAGER: those of them that didn't get in, because another program had the mod file open, for example.</summary>
	public HashSet<ulong> leftOut { get; set; } = new();

}
