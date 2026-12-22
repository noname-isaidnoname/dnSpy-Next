namespace DnSpy.Core.Text;

public enum CodeLanguage
{
	CSharp,
	IL,
	Text,
	Xml,
	VisualBasic,
}

public enum CodeTokenKind
{
	Plain,
	Whitespace,
	Comment,
	Keyword,
	TypeName,
	MethodName,
	String,
	Character,
	Number,
	Preprocessor,
	Operator,
	Punctuation,
	Label,
	Opcode,
	Directive,
	MetadataToken,
	Namespace,
	Local,
	Parameter,
	PropertyName,
	InterfaceName,
	// Semantic classification kinds (produced by Roslyn semantic classification or
	// decompiler-emitted classification; lexical highlighting remains the fallback).
	StaticField,
	InstanceField,
	StaticMethod,
	InstanceMethod,
	ExtensionMethod,
	StaticProperty,
	InstanceProperty,
	StaticEvent,
	InstanceEvent,
	EnumField,
	Literal,
	Constant,
	Delegate,
	ValueType,
	EnumType,
	StaticType,
	SealedType,
	TypeParameter,
	Assembly,
	Module,
}

/// <summary>A token span. Offsets are relative to the line that owns the span.</summary>
public readonly record struct HighlightedSpan(CodeTokenKind Kind, int Start, int Length);

/// <summary>One line of a highlighted document. Spans cover the line contiguously and concatenate to <see cref="Text"/>.</summary>
public sealed class HighlightedLine
{
	public HighlightedLine(int lineIndex, int start, string text, IReadOnlyList<HighlightedSpan> spans)
	{
		LineIndex = lineIndex;
		Start = start;
		Text = text;
		Spans = spans;
	}

	/// <summary>0-based line index.</summary>
	public int LineIndex { get; }

	/// <summary>Offset of the first character of this line in the whole document.</summary>
	public int Start { get; }

	/// <summary>Line text without its trailing line terminator (a trailing <c>\r</c> is stripped).</summary>
	public string Text { get; }

	/// <summary>Spans covering the entire line in order. Empty lines have an empty list.</summary>
	public IReadOnlyList<HighlightedSpan> Spans { get; }
}

/// <summary>
/// A highlighted document. <see cref="Text"/> preserves the input exactly. Lines are split on <c>\n</c>,
/// and a trailing <c>\r</c> is removed from each line's text. A lone <c>\r</c> is not a line separator.
/// An empty document still has one empty line.
/// </summary>
public sealed class HighlightedDocument
{
	private HighlightedDocument(string text, CodeLanguage language, IReadOnlyList<string> lines, IReadOnlyList<HighlightedLine> highlightedLines)
	{
		Text = text;
		Language = language;
		Lines = lines;
		HighlightedLines = highlightedLines;
	}

	public string Text { get; }

	public CodeLanguage Language { get; }

	public IReadOnlyList<string> Lines { get; }

	public IReadOnlyList<HighlightedLine> HighlightedLines { get; }

	public static HighlightedDocument Create(string text, CodeLanguage language)
	{
		text ??= string.Empty;
		var rawLines = SplitLines(text);
		var lines = new List<string>(rawLines.Count);
		var highlighted = new List<HighlightedLine>(rawLines.Count);

		var state = SyntaxHighlighter.CreateHighlighterState(language);
		for (int index = 0; index < rawLines.Count; index++) {
			var (lineText, start) = rawLines[index];
			lines.Add(lineText);
			var spans = SyntaxHighlighter.HighlightLineCore(lineText, language, ref state);
			highlighted.Add(new HighlightedLine(index, start, lineText, spans));
		}

		return new HighlightedDocument(text, language, lines, highlighted);
	}

	private static List<(string Text, int Start)> SplitLines(string text)
	{
		var result = new List<(string Text, int Start)>();
		int start = 0;
		for (int i = 0; i < text.Length; i++) {
			if (text[i] != '\n')
				continue;
			int end = i;
			if (end > start && text[end - 1] == '\r')
				end--;
			result.Add((text.Substring(start, end - start), start));
			start = i + 1;
		}

		int finalEnd = text.Length;
		if (finalEnd > start && text[finalEnd - 1] == '\r')
			finalEnd--;
		result.Add((text.Substring(start, finalEnd - start), start));
		return result;
	}
}
