using System.Collections.Generic;

namespace FileChanger;

/// <summary>Tally of what a patch run actually managed to do.</summary>
public class ReplaceResult
{
	/// <summary>Files written into the archives.</summary>
	public int modsApplied { get; set; }

	/// <summary>Nodes rewritten inside bucket files.</summary>
	public int nodesApplied { get; set; }

	/// <summary>replacewem lines applied (a WEM can live in many sound banks, those count once).</summary>
	public int soundsApplied { get; set; }

	/// <summary>Hashes actually written into the archives this run.</summary>
	public HashSet<ulong> appliedHashes { get; } = new();

	/// <summary>Textures (.dds) written into the archives.</summary>
	public int texturesApplied { get; set; }

	/// <summary>Textures over the game's 12 MB limit, written smaller so they fit (see TextureLimit).</summary>
	public int texturesFitted { get; set; }

	/// <summary>FX (.fxspec) written into the archives.</summary>
	public int fxApplied { get; set; }

	/// <summary>Everything else (.bnk, .rul, etc.) written into the archives.</summary>
	public int otherApplied { get; set; }

	/// <summary>Entries whose replacement file was not in the files folder.</summary>
	public int missingReplacementFiles { get; set; }

	/// <summary>Entries that were not present in any of the game archives.</summary>
	public int notFoundInArchives { get; set; }

	/// <summary>Entries that threw while being prepared or written.</summary>
	public int failed { get; set; }

	/// <summary>settings.txt line numbers (1 based) that produced an error, for the summary.</summary>
	public HashSet<int> erroredLines { get; } = new();

	/// <summary>MOD MANAGER: those of them whose file is in an archive, but whose replacement could not be read or written.</summary>
	public HashSet<int> leftOutLines { get; } = new();

	/// <summary>MOD MANAGER: the hashes of these files, and of those that the patch makes from other lines.</summary>
	public HashSet<ulong> leftOut { get; } = new();

	public int totalErrors => missingReplacementFiles + notFoundInArchives + failed;

	public double seconds { get; set; }
}
