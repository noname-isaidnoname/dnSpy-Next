using DnSpy.Core.Text;

namespace DnSpy.App.Controls;

/// <summary>0-based character position in a <see cref="CodeView"/> document.</summary>
public readonly record struct BracePosition(int Line, int Column);

/// <summary>A matched opener/closer pair. <see cref="Open"/> always precedes <see cref="Close"/>.</summary>
public readonly record struct BracePairMatch(BracePosition Open, BracePosition Close)
{
	public int OpenLine => Open.Line;
	public int OpenColumn => Open.Column;
	public int CloseLine => Close.Line;
	public int CloseColumn => Close.Column;

	public BracePosition GetMatch(BracePosition position) => position == Open ? Close : Open;
}

/// <summary>
/// Lexical brace/bracket/parenthesis matcher for decompiled documents. Skips strings, character
/// literals and comments for C#/IL, XML comments/CDATA/quoted attributes for XAML and matches raw
/// text for plain text documents.
/// </summary>
public sealed class BraceMatcher
{
	public static readonly BraceMatcher Empty = new(new Dictionary<(int Line, int Column), (int Line, int Column)>(), CodeLanguage.Text);

	private readonly Dictionary<(int Line, int Column), (int Line, int Column)> _pairs;

	private BraceMatcher(Dictionary<(int Line, int Column), (int Line, int Column)> pairs, CodeLanguage language)
	{
		_pairs = pairs;
		Language = language;
	}

	public CodeLanguage Language { get; }

	public int PairCount => _pairs.Count / 2;

	public static BraceMatcher Build(IReadOnlyList<string>? lines, CodeLanguage language)
	{
		var pairs = new Dictionary<(int Line, int Column), (int Line, int Column)>();
		if (lines is null || lines.Count == 0)
			return new BraceMatcher(pairs, language);

		var stack = new Stack<(int Line, int Column, char Open)>();
		if (language is CodeLanguage.CSharp or CodeLanguage.IL) {
			bool inBlockComment = false;
			bool inVerbatimString = false;
			bool inString = false;
			bool inChar = false;
			int rawQuoteCount = 0;
			bool inInterpolated = false;
			bool interpolatedVerbatim = false;
			bool inInterpolationHole = false;
			int interpolationBraceDepth = 0;
			for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++) {
				string line = lines[lineIndex] ?? string.Empty;
				for (int i = 0; i < line.Length; i++) {
					char c = line[i];
					char next = i + 1 < line.Length ? line[i + 1] : '\0';

					if (rawQuoteCount > 0) {
						if (c == '"') {
							int count = 0;
							while (i + count < line.Length && line[i + count] == '"')
								count++;
							if (count >= rawQuoteCount) {
								rawQuoteCount = 0;
								i += count - 1;
							}
							else {
								i += count - 1;
							}
						}
						continue;
					}

					if (inInterpolated && !inInterpolationHole) {
						if (interpolatedVerbatim) {
							if (c == '"') {
								if (next == '"') {
									i++;
								}
								else {
									inInterpolated = false;
									interpolatedVerbatim = false;
								}
								continue;
							}
						}
						else {
							if (c == '\\') {
								i++;
								continue;
							}
							if (c == '"') {
								inInterpolated = false;
								continue;
							}
						}
						if (c == '{') {
							if (next == '{') {
								i++;
								continue;
							}
							inInterpolationHole = true;
							interpolationBraceDepth = 0;
							continue;
						}
						if (c == '}' && next == '}') {
							i++;
							continue;
						}
						continue;
					}

					if (inInterpolationHole && !inBlockComment && !inString && !inChar && !inVerbatimString) {
						if (c == '/' && next == '/')
							break;
						if (c == '/' && next == '*') {
							inBlockComment = true;
							i++;
							continue;
						}
						if (c == '{') {
							ProcessCharacter(c, lineIndex, i, stack, pairs);
							interpolationBraceDepth++;
							continue;
						}
						if (c == '}') {
							if (interpolationBraceDepth == 0) {
								inInterpolationHole = false;
								continue;
							}
							interpolationBraceDepth--;
							ProcessCharacter(c, lineIndex, i, stack, pairs);
							continue;
						}
						ProcessCharacter(c, lineIndex, i, stack, pairs);
						continue;
					}

					if (inBlockComment) {
						if (c == '*' && next == '/') {
							inBlockComment = false;
							i++;
						}
						continue;
					}

					if (inVerbatimString) {
						if (c == '"') {
							if (next == '"')
								i++;
							else
								inVerbatimString = false;
						}
						continue;
					}

					if (inString) {
						if (c == '\\') {
							i++;
							continue;
						}
						if (c == '"')
							inString = false;
						continue;
					}

					if (inChar) {
						if (c == '\\') {
							i++;
							continue;
						}
						if (c == '\'')
							inChar = false;
						continue;
					}

					if (c == '/' && next == '/')
						break;
					if (c == '/' && next == '*') {
						inBlockComment = true;
						i++;
						continue;
					}
					if (c == '@' && next == '"') {
						inVerbatimString = true;
						i++;
						continue;
					}
					if (c == '$' && next == '@' && i + 2 < line.Length && line[i + 2] == '"') {
						inInterpolated = true;
						interpolatedVerbatim = true;
						inInterpolationHole = false;
						i += 2;
						continue;
					}
					if (c == '@' && next == '$' && i + 2 < line.Length && line[i + 2] == '"') {
						inInterpolated = true;
						interpolatedVerbatim = true;
						inInterpolationHole = false;
						i += 2;
						continue;
					}
					if (c == '$' && next == '"') {
						if (i + 3 < line.Length && line[i + 1] == '"' && line[i + 2] == '"' && line[i + 3] == '"') {
							int count = CountRun(line, i + 1, '"');
							if (count >= 3) {
								rawQuoteCount = count;
								i += count;
								continue;
							}
						}
						inInterpolated = true;
						interpolatedVerbatim = false;
						inInterpolationHole = false;
						i++;
						continue;
					}
					if (c == '"') {
						if (next == '"' && i + 2 < line.Length && line[i + 2] == '"') {
							int count = CountRun(line, i, '"');
							rawQuoteCount = count;
							i += count - 1;
							continue;
						}
						inString = true;
						continue;
					}
					if (c == '\'') {
						inChar = true;
						continue;
					}

					ProcessCharacter(c, lineIndex, i, stack, pairs);
				}
			}
		}
		else if (language == CodeLanguage.VisualBasic) {
			bool inString = false;
			for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++) {
				string line = lines[lineIndex] ?? string.Empty;
				for (int i = 0; i < line.Length; i++) {
					char c = line[i];
					if (inString) {
						if (c == '"') {
							if (i + 1 < line.Length && line[i + 1] == '"') {
								i++;
							}
							else {
								inString = false;
							}
						}
						continue;
					}
					if (c == '"') {
						inString = true;
						continue;
					}
					if (c == (char)39) {
						// VB comment to end of line (covers XML doc comments as well).
						break;
					}
					if ((i == 0 || char.IsWhiteSpace(line[i - 1])) &&
						i + 3 <= line.Length &&
						string.Compare(line, i, "REM", 0, 3, StringComparison.OrdinalIgnoreCase) == 0 &&
						(i + 3 == line.Length || char.IsWhiteSpace(line[i + 3]))) {
						break;
					}
					ProcessCharacter(c, lineIndex, i, stack, pairs);
				}
			}
		}
		else if (language == CodeLanguage.Xml) {
			bool inComment = false;
			bool inCData = false;
			char quote = '\0';
			for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++) {
				string line = lines[lineIndex] ?? string.Empty;
				for (int i = 0; i < line.Length; i++) {
					char c = line[i];
					if (inComment) {
						if (c == '-' && i + 2 < line.Length && line[i + 1] == '-' && line[i + 2] == '>') {
							inComment = false;
							i += 2;
						}
						continue;
					}
					if (inCData) {
						if (c == ']' && i + 2 < line.Length && line[i + 1] == ']' && line[i + 2] == '>') {
							inCData = false;
							i += 2;
						}
						continue;
					}
					if (quote != '\0') {
						if (c == quote)
							quote = '\0';
						continue;
					}
					if (c == '<' && i + 3 < line.Length && line[i + 1] == '!' && line[i + 2] == '-' && line[i + 3] == '-') {
						inComment = true;
						i += 3;
						continue;
					}
					if (c == '<' && i + 1 < line.Length && line[i + 1] == '?') {
						int endPi = line.IndexOf("?>", i + 2, StringComparison.Ordinal);
						if (endPi >= 0) {
							i = endPi + 1;
							continue;
						}
						inComment = true;
						continue;
					}
					if (c == '<' && i + 8 < line.Length &&
						string.CompareOrdinal(line, i, "<![CDATA[", 0, 9) == 0) {
						inCData = true;
						i += 8;
						continue;
					}
					if (c == '"' || c == '\'') {
						quote = c;
						continue;
					}
					ProcessCharacter(c, lineIndex, i, stack, pairs);
				}
			}
		}
		else {
			for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++) {
				string line = lines[lineIndex] ?? string.Empty;
				for (int i = 0; i < line.Length; i++)
					ProcessCharacter(line[i], lineIndex, i, stack, pairs);
			}
		}

		return new BraceMatcher(pairs, language);
	}

	private static int CountRun(string text, int start, char value)
	{
		int count = 0;
		while (start + count < text.Length && text[start + count] == value)
			count++;
		return count;
	}

	private static bool IsOpen(char c) => c is '{' or '[' or '(';
	private static bool IsClose(char c) => c is '}' or ']' or ')';

	private static char MatchingOpen(char close) => close switch
	{
		'}' => '{',
		']' => '[',
		')' => '(',
		_ => '\0',
	};

	private static void ProcessCharacter(
		char c,
		int line,
		int column,
		Stack<(int Line, int Column, char Open)> stack,
		Dictionary<(int Line, int Column), (int Line, int Column)> pairs)
	{
		if (IsOpen(c)) {
			stack.Push((line, column, c));
			return;
		}
		if (!IsClose(c))
			return;
		if (stack.Count == 0)
			return;
		var open = stack.Peek();
		if (open.Open != MatchingOpen(c))
			return;
		stack.Pop();
		var openKey = (open.Line, open.Column);
		var closeKey = (line, column);
		pairs[openKey] = closeKey;
		pairs[closeKey] = openKey;
	}

	/// <summary>
	/// Finds the partner of the brace at (line, column), or of the brace immediately before that
	/// position (caret-adjacency semantics). Returns false when the position is not on/matched to a brace.
	/// </summary>
	public bool TryGetMatchingBrace(int line, int column, out BracePairMatch match)
	{
		match = default;
		if (_pairs.TryGetValue((line, column), out var other)) {
			var a = new BracePosition(line, column);
			var b = new BracePosition(other.Line, other.Column);
			match = Compare(a, b) <= 0 ? new BracePairMatch(a, b) : new BracePairMatch(b, a);
			return true;
		}
		if (column > 0 && _pairs.TryGetValue((line, column - 1), out other)) {
			var a = new BracePosition(line, column - 1);
			var b = new BracePosition(other.Line, other.Column);
			match = Compare(a, b) <= 0 ? new BracePairMatch(a, b) : new BracePairMatch(b, a);
			return true;
		}
		return false;
	}

	/// <summary>Finds the partner of a brace at an exact document position.</summary>
	public bool TryGetPairAt(int line, int column, out BracePairMatch match)
	{
		match = default;
		if (!_pairs.TryGetValue((line, column), out var other))
			return false;
		var a = new BracePosition(line, column);
		var b = new BracePosition(other.Line, other.Column);
		match = Compare(a, b) <= 0 ? new BracePairMatch(a, b) : new BracePairMatch(b, a);
		return true;
	}

	public bool IsBraceAt(int line, int column) => _pairs.ContainsKey((line, column));

	/// <summary>Returns all matched opener/closer pairs ordered by opener position.</summary>
	public IReadOnlyList<BracePairMatch> GetPairs()
	{
		var result = new List<BracePairMatch>(_pairs.Count / 2);
		foreach (var kv in _pairs) {
			var a = new BracePosition(kv.Key.Line, kv.Key.Column);
			var b = new BracePosition(kv.Value.Line, kv.Value.Column);
			if (Compare(a, b) < 0)
				result.Add(new BracePairMatch(a, b));
		}
		result.Sort(static (x, y) => {
			int c = x.Open.Line.CompareTo(y.Open.Line);
			return c != 0 ? c : x.Open.Column.CompareTo(y.Open.Column);
		});
		return result;
	}

	private static int Compare(BracePosition a, BracePosition b) =>
		a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);
}
