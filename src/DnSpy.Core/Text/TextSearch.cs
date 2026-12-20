using System.Text.RegularExpressions;

namespace DnSpy.Core.Text;

/// <summary>A search hit. <see cref="Start"/> is a document offset; <see cref="Line"/> and <see cref="Column"/> are 0-based.</summary>
public readonly record struct TextMatch(int Start, int Length, int Line, int Column);

public static class TextSearch
{
	/// <summary>
	/// Finds every non-empty occurrence of <paramref name="query"/> in <paramref name="text"/>.
	/// Regex errors never throw; they yield an empty list. Zero-length regex matches are skipped.
	/// <paramref name="wholeWord"/> requires identifier-character boundaries (<c>[A-Za-z0-9_]</c>)
	/// and is ignored for regex queries.
	/// </summary>
	public static IReadOnlyList<TextMatch> FindAll(string text, string query, bool matchCase = false, bool wholeWord = false, bool useRegex = false)
	{
		if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
			return Array.Empty<TextMatch>();

		if (useRegex)
			return FindRegex(text, query, matchCase);

		var matches = new List<TextMatch>();
		var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		int position = 0;
		while (position <= text.Length - query.Length) {
			int found = text.IndexOf(query, position, comparison);
			if (found < 0)
				break;

			bool accept = true;
			if (wholeWord) {
				if (found > 0 && IsIdentifierChar(text[found - 1]))
					accept = false;
				int after = found + query.Length;
				if (after < text.Length && IsIdentifierChar(text[after]))
					accept = false;
			}

			if (accept) {
				var (line, column) = GetLineColumn(text, found);
				matches.Add(new TextMatch(found, query.Length, line, column));
			}

			position = found + 1;
		}

		return matches;
	}

	private static IReadOnlyList<TextMatch> FindRegex(string text, string query, bool matchCase)
	{
		Regex regex;
		try {
			var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
			if (!matchCase)
				options |= RegexOptions.IgnoreCase;
			regex = new Regex(query, options);
		}
		catch (ArgumentException) {
			return Array.Empty<TextMatch>();
		}

		var matches = new List<TextMatch>();
		try {
			foreach (Match match in regex.Matches(text)) {
				if (!match.Success || match.Length == 0)
					continue;
				var (line, column) = GetLineColumn(text, match.Index);
				matches.Add(new TextMatch(match.Index, match.Length, line, column));
			}
		}
		catch (RegexMatchTimeoutException) {
			return Array.Empty<TextMatch>();
		}

		return matches;
	}

	private static bool IsIdentifierChar(char c) =>
		(c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';

	/// <summary>Returns the offset of the first character of the line containing <paramref name="offset"/>.</summary>
	public static int GetLineStart(string text, int offset)
	{
		if (string.IsNullOrEmpty(text))
			return 0;
		if (offset < 0)
			offset = 0;
		if (offset > text.Length)
			offset = text.Length;
		if (offset == 0)
			return 0;

		int newline = text.LastIndexOf('\n', offset - 1);
		return newline < 0 ? 0 : newline + 1;
	}

	/// <summary>Returns the 0-based line and column for a document offset. A column counts UTF-16 characters; tabs count as one column.</summary>
	public static (int Line, int Column) GetLineColumn(string text, int offset)
	{
		if (string.IsNullOrEmpty(text))
			return (0, 0);
		if (offset < 0)
			offset = 0;
		if (offset > text.Length)
			offset = text.Length;

		int line = 0;
		int lineStart = 0;
		for (int i = 0; i < offset; i++) {
			if (text[i] == '\n') {
				line++;
				lineStart = i + 1;
			}
		}

		return (line, offset - lineStart);
	}
}
