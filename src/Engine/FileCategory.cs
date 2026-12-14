using System;

namespace FileChanger;

/// <summary>
/// Broad grouping of a settings.txt entry, used both to colour the change list and to
/// break the patch summary down by kind. Purely cosmetic - never affects patching itself.
/// The patch summary only ever reports Texture/Fx/Node/Other (see ReplaceResult); the extra
/// kinds below exist purely so the change list can colour more file types distinctly - they
/// still fall under "other" for counting purposes.
/// </summary>
public static class FileCategory
{
	public enum Kind
	{
		Texture,
		Fx,
		Node,
		Material,
		Model,
		Other
	}

	/// <summary>
	/// Categorizes a replace/replacehash target by its game path extension, or a node
	/// replacement by its verb (node entries have no file extension of their own).
	/// </summary>
	public static Kind Of(string gamePath, bool isNode)
	{
		if (isNode)
			return Kind.Node;

		string extension = Helpers.GetFullExtension(gamePath ?? "");

		if (extension.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
			return Kind.Texture;
		if (extension.EndsWith(".fxspec", StringComparison.OrdinalIgnoreCase))
			return Kind.Fx;
		if (extension.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
			return Kind.Material;
		if (extension.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase))
			return Kind.Model;

		return Kind.Other;
	}
}
