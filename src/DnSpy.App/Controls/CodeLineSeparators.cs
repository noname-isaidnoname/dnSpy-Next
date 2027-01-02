using System.Text.RegularExpressions;

namespace DnSpy.App.Controls;

/// <summary>
/// Computes the source-line boundaries where baseline dnSpy draws horizontal line separators:
/// after the using/Imports block and between non-grouped decompiler declarations (consecutive
/// fields stay in one group). Returns 0-based line indices after which a separator is drawn.
/// </summary>
public static class CodeLineSeparators
{
	private static readonly Regex TokenCommentPattern = new(
		@"^\s*(?://|')\s*(?:\((?:add|remove)\)\s*)?Token:\s*0x[0-9A-Fa-f]+",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	public static HashSet<int> Compute(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return new HashSet<int>();
		return Compute(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
	}

	public static HashSet<int> Compute(IReadOnlyList<string> lines)
	{
		var result = new HashSet<int>();
		if (lines.Count <= 1)
			return result;

		// Separator after the leading using/Imports block (drawn below any blank line before the
		// first declaration, matching dnSpy/ILSpy output).
		int lastImport = -1;
		for (int i = 0; i < lines.Count; i++)
		{
			var trimmed = lines[i].Trim();
			if (trimmed.Length == 0)
				continue;
			if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
				trimmed.StartsWith("'", StringComparison.Ordinal) ||
				trimmed.StartsWith("#", StringComparison.Ordinal))
				continue;
			if (IsUsingOrImport(trimmed))
			{
				lastImport = i;
				continue;
			}
			break;
		}
		if (lastImport >= 0)
		{
			int next = lastImport + 1;
			while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next]))
				next++;
			if (next < lines.Count)
			{
				int sep = next > lastImport + 1 ? next - 1 : lastImport;
				if (sep >= 0)
					result.Add(sep);
			}
		}

		// Declaration boundaries from dnSpy token comments. Comments are indented like the
		// declaration and nested declarations have a deeper indentation, so indentation tracks
		// each enclosing namespace/type independently. Consecutive field declarations form one
		// group (same rule as ILSpy's CSharpOutputVisitor.IsSameGroup).
		var lastFieldByIndent = new Dictionary<int, bool>();
		int line = 0;
		while (line < lines.Count)
		{
			if (!TokenCommentPattern.IsMatch(lines[line]))
			{
				line++;
				continue;
			}
			int commentStart = line;
			while (line < lines.Count && TokenCommentPattern.IsMatch(lines[line]))
				line++;
			int declLine = line;
			while (declLine < lines.Count)
			{
				var trimmed = lines[declLine].Trim();
				if (trimmed.Length == 0 || trimmed.StartsWith("[", StringComparison.Ordinal) || trimmed.StartsWith("<", StringComparison.Ordinal))
				{
					declLine++;
					continue;
				}
				break;
			}
			if (declLine >= lines.Count)
				break;
			int indent = IndentWidth(lines[declLine]);
			bool isField = IsFieldDeclaration(lines[declLine].Trim());
			foreach (var key in lastFieldByIndent.Keys.Where(k => k > indent).ToList())
				lastFieldByIndent.Remove(key);
			if (lastFieldByIndent.TryGetValue(indent, out bool previousWasField) &&
				!(previousWasField && isField) && commentStart > 0)
				result.Add(commentStart - 1);
			lastFieldByIndent[indent] = isField;

			line = Math.Max(line, declLine + 1);
			// Skip any continuation lines of an attribute/declaration until next token comment.
		}

		return result;
	}

	private static bool IsUsingOrImport(string trimmed)
	{
		return trimmed.StartsWith("using ", StringComparison.Ordinal) ||
			trimmed.StartsWith("global using ", StringComparison.Ordinal) ||
			trimmed.StartsWith("Imports ", StringComparison.OrdinalIgnoreCase);
	}

	private static int IndentWidth(string line)
	{
		int width = 0;
		foreach (char c in line)
		{
			if (c == ' ')
				width++;
			else if (c == '\t')
				width += 4 - (width % 4);
			else
				break;
		}
		return width;
	}

	private static bool IsFieldDeclaration(string declaration)
	{
		if (declaration.Length == 0)
			return false;
		if (declaration.IndexOf('(') >= 0)
			return false;
		var lower = declaration.ToLowerInvariant();
		if (lower.StartsWith("event ", StringComparison.Ordinal) ||
			lower.StartsWith("public event ", StringComparison.Ordinal) ||
			lower.StartsWith("private event ", StringComparison.Ordinal) ||
			lower.StartsWith("protected event ", StringComparison.Ordinal) ||
			lower.StartsWith("internal event ", StringComparison.Ordinal) ||
			lower.StartsWith("static event ", StringComparison.Ordinal) ||
			lower.StartsWith("delegate ", StringComparison.Ordinal) ||
			lower.StartsWith("public delegate ", StringComparison.Ordinal) ||
			lower.StartsWith("private delegate ", StringComparison.Ordinal) ||
			lower.StartsWith("protected delegate ", StringComparison.Ordinal) ||
			lower.StartsWith("internal delegate ", StringComparison.Ordinal) ||
			lower.StartsWith("class ", StringComparison.Ordinal) ||
			lower.StartsWith("struct ", StringComparison.Ordinal) ||
			lower.StartsWith("interface ", StringComparison.Ordinal) ||
			lower.StartsWith("enum ", StringComparison.Ordinal) ||
			lower.StartsWith("record ", StringComparison.Ordinal) ||
			lower.StartsWith("namespace ", StringComparison.Ordinal) ||
			lower.StartsWith("module ", StringComparison.Ordinal) ||
			lower.StartsWith("sub ", StringComparison.Ordinal) ||
			lower.StartsWith("function ", StringComparison.Ordinal) ||
			lower.StartsWith("property ", StringComparison.Ordinal) ||
			lower.StartsWith("public property ", StringComparison.Ordinal) ||
			lower.StartsWith("private property ", StringComparison.Ordinal) ||
			lower.StartsWith("friend property ", StringComparison.Ordinal) ||
			lower.StartsWith("protected property ", StringComparison.Ordinal) ||
			lower.StartsWith("shared property ", StringComparison.Ordinal))
			return false;
		if (lower.StartsWith("public ", StringComparison.Ordinal) ||
			lower.StartsWith("private ", StringComparison.Ordinal) ||
			lower.StartsWith("protected ", StringComparison.Ordinal) ||
			lower.StartsWith("internal ", StringComparison.Ordinal) ||
			lower.StartsWith("friend ", StringComparison.Ordinal))
		{
			// Handle common modifier chains followed by a type keyword.
			var parts = lower.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			foreach (var part in parts)
			{
				if (part is "public" or "private" or "protected" or "internal" or "friend" or "shared" or "static" or "readonly" or "const" or "virtual" or "override" or "abstract" or "sealed" or "new" or "extern" or "unsafe" or "partial" or "async" or "volatile" or "fixed" or "required")
					continue;
				if (part is "class" or "struct" or "interface" or "enum" or "record" or "delegate" or "event" or "property" or "sub" or "function" or "module" or "namespace")
					return false;
				break;
			}
		}
		if (lower.Contains(" property ", StringComparison.Ordinal) || lower.Contains(" event ", StringComparison.Ordinal) || lower.Contains(" sub ", StringComparison.Ordinal) || lower.Contains(" function ", StringComparison.Ordinal))
			return false;
		if (lower.Contains("=>", StringComparison.Ordinal))
			return false;
		return declaration.EndsWith(";", StringComparison.Ordinal) || lower.Contains(" as ", StringComparison.Ordinal) || lower.Contains(" dim ", StringComparison.Ordinal);
	}
}
