using DnSpy.Core.Text;
using System.Text;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class TextFormattingTests
{
	private static void AssertSpanInvariant(HighlightedDocument document)
	{
		Assert.Equal(document.HighlightedLines.Count, document.Lines.Count);
		for (int index = 0; index < document.HighlightedLines.Count; index++) {
			var line = document.HighlightedLines[index];
			Assert.Equal(index, line.LineIndex);
			Assert.Equal(document.Lines[index], line.Text);

			if (line.Text.Length == 0) {
				Assert.Empty(line.Spans);
				continue;
			}

			var rebuilt = new StringBuilder();
			int position = 0;
			foreach (var span in line.Spans) {
				Assert.True(span.Length > 0, $"Empty span at line {index}");
				Assert.Equal(position, span.Start);
				position += span.Length;
				rebuilt.Append(line.Text, span.Start, span.Length);
			}
			Assert.Equal(line.Text.Length, position);
			Assert.Equal(line.Text, rebuilt.ToString());
		}
	}

	private static List<(string Text, CodeTokenKind Kind)> Tokens(HighlightedLine line)
	{
		var result = new List<(string, CodeTokenKind)>();
		foreach (var span in line.Spans)
			result.Add((line.Text.Substring(span.Start, span.Length), span.Kind));
		return result;
	}

	[Fact]
	public void EmptyText_HasSingleEmptyLine_AndNoSpans()
	{
		var document = HighlightedDocument.Create(string.Empty, CodeLanguage.CSharp);
		Assert.Equal(string.Empty, document.Text);
		Assert.Single(document.Lines);
		Assert.Equal(string.Empty, document.Lines[0]);
		Assert.Single(document.HighlightedLines);
		Assert.Empty(document.HighlightedLines[0].Spans);
		Assert.Equal(0, document.HighlightedLines[0].Start);
		Assert.Empty(SyntaxHighlighter.HighlightLine(string.Empty, CodeLanguage.CSharp));
		Assert.Empty(SyntaxHighlighter.Highlight(string.Empty, CodeLanguage.CSharp));
	}

	[Fact]
	public void CSharp_BasicTokens_AreClassified()
	{
		var document = HighlightedDocument.Create("public class Foo { void Bar() { var x = 42; string s = \"hi\"; } }", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var tokens = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("public", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("Foo", CodeTokenKind.TypeName), tokens);
		Assert.Contains(("Bar", CodeTokenKind.MethodName), tokens);
		Assert.Contains(("var", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("x", CodeTokenKind.Plain), tokens);
		Assert.Contains(("=", CodeTokenKind.Operator), tokens);
		Assert.Contains(("42", CodeTokenKind.Number), tokens);
		Assert.Contains(("string", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("\"hi\"", CodeTokenKind.String), tokens);
		Assert.Contains(("{", CodeTokenKind.Punctuation), tokens);
		Assert.Contains((";", CodeTokenKind.Punctuation), tokens);
	}

	[Fact]
	public void CSharp_LineAndDocComments_AreComment()
	{
		var document = HighlightedDocument.Create("/// <summary>doc</summary>\n// line\nint x; // trailing", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		Assert.Contains(("/// <summary>doc</summary>", CodeTokenKind.Comment), Tokens(document.HighlightedLines[0]));
		Assert.Contains(("// line", CodeTokenKind.Comment), Tokens(document.HighlightedLines[1]));
		Assert.Contains(("// trailing", CodeTokenKind.Comment), Tokens(document.HighlightedLines[2]));
	}

	[Fact]
	public void CSharp_BlockComment_MultiLine_PreservesInvariant()
	{
		var document = HighlightedDocument.Create("int a = 1; /* start\nstill comment\nend */ int b = 2;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);

		var first = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("/* start", CodeTokenKind.Comment), first);

		var second = Tokens(document.HighlightedLines[1]);
		Assert.Equal([("still comment", CodeTokenKind.Comment)], second);

		var third = Tokens(document.HighlightedLines[2]);
		Assert.Contains(("end */", CodeTokenKind.Comment), third);
		Assert.Contains(("int", CodeTokenKind.Keyword), third);
		Assert.Contains(("2", CodeTokenKind.Number), third);
	}

	[Fact]
	public void CSharp_BlockComment_UnterminatedContinuesAcrossLines()
	{
		var document = HighlightedDocument.Create("/* a\nb\nc", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		Assert.Contains(("/* a", CodeTokenKind.Comment), Tokens(document.HighlightedLines[0]));
		Assert.Equal([("b", CodeTokenKind.Comment)], Tokens(document.HighlightedLines[1]));
		Assert.Equal([("c", CodeTokenKind.Comment)], Tokens(document.HighlightedLines[2]));
	}

	[Fact]
	public void CSharp_VerbatimString_MultiLine_DoubledQuotes()
	{
		var text = "var s = @\"line one\nhe said \"\"hi\"\" here\nlast\";\r\nint x = 1;";
		var document = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		AssertSpanInvariant(document);

		Assert.Contains(("@\"line one", CodeTokenKind.String), Tokens(document.HighlightedLines[0]));
		Assert.Equal([("he said \"\"hi\"\" here", CodeTokenKind.String)], Tokens(document.HighlightedLines[1]));
		Assert.Contains(("last\"", CodeTokenKind.String), Tokens(document.HighlightedLines[2]));
		Assert.Contains((";", CodeTokenKind.Punctuation), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("1", CodeTokenKind.Number), Tokens(document.HighlightedLines[3]));
	}

	[Fact]
	public void CSharp_InterpolatedStrings_AreString()
	{
		var document = HighlightedDocument.Create("var a = $\"hello {name}\";\nvar b = $@\"multi\nline {x}\";\nvar c = @$\"other\";\nint n = 1;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);

		Assert.Contains(("$\"hello {name}\"", CodeTokenKind.String), Tokens(document.HighlightedLines[0]));
		Assert.Contains(("$@\"multi", CodeTokenKind.String), Tokens(document.HighlightedLines[1]));
		Assert.Contains(("line {x}\"", CodeTokenKind.String), Tokens(document.HighlightedLines[2]));
		Assert.Contains((";", CodeTokenKind.Punctuation), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("@$\"other\"", CodeTokenKind.String), Tokens(document.HighlightedLines[3]));
		Assert.Contains(("1", CodeTokenKind.Number), Tokens(document.HighlightedLines[4]));
	}

	[Fact]
	public void CSharp_RawStringLiteral_MultiLine()
	{
		var text = "var raw = \"\"\"\n    contains \"quotes\" and \"\"two\"\"\n    \"\"\";\nvar t = \"\"\"single\"\"\";\nint done = 0;";
		var document = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		AssertSpanInvariant(document);

		Assert.Contains(("\"\"\"", CodeTokenKind.String), Tokens(document.HighlightedLines[0]));
		Assert.Equal([("    contains \"quotes\" and \"\"two\"\"", CodeTokenKind.String)], Tokens(document.HighlightedLines[1]));
		Assert.Contains(("    \"\"\"", CodeTokenKind.String), Tokens(document.HighlightedLines[2]));
		Assert.Contains((";", CodeTokenKind.Punctuation), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("\"\"\"single\"\"\"", CodeTokenKind.String), Tokens(document.HighlightedLines[3]));
		Assert.Contains(("0", CodeTokenKind.Number), Tokens(document.HighlightedLines[4]));
	}

	[Fact]
	public void CSharp_CharLiterals_AndEscapedStrings()
	{
		var document = HighlightedDocument.Create("char c = '\\''; char d = '\\\\'; string s = \"a\\\"b\"; int n = 2;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var tokens = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("'\\''", CodeTokenKind.Character), tokens);
		Assert.Contains(("'\\\\'", CodeTokenKind.Character), tokens);
		Assert.Contains(("\"a\\\"b\"", CodeTokenKind.String), tokens);
		Assert.Contains(("2", CodeTokenKind.Number), tokens);
		Assert.Contains(("char", CodeTokenKind.Keyword), tokens);
	}

	[Fact]
	public void CSharp_PreprocessorDirective_AfterWhitespace()
	{
		var document = HighlightedDocument.Create("  #if DEBUG\n\t#region Name\nint x;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var first = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("  ", CodeTokenKind.Whitespace), first);
		Assert.Contains(("#if DEBUG", CodeTokenKind.Preprocessor), first);
		var second = Tokens(document.HighlightedLines[1]);
		Assert.Contains(("\t", CodeTokenKind.Whitespace), second);
		Assert.Contains(("#region Name", CodeTokenKind.Preprocessor), second);
		Assert.Contains(("int", CodeTokenKind.Keyword), Tokens(document.HighlightedLines[2]));
	}

	[Fact]
	public void CSharp_NumericLiterals()
	{
		var document = HighlightedDocument.Create("0xFF 0b1010_0101 1_000_000 3.14f 12UL 1e10 .5", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var nonWhitespace = document.HighlightedLines[0].Spans.Where(s => s.Kind != CodeTokenKind.Whitespace).ToList();
		Assert.Equal(7, nonWhitespace.Count);
		Assert.All(nonWhitespace, s => Assert.Equal(CodeTokenKind.Number, s.Kind));
	}

	[Fact]
	public void CSharp_ContextualKeywords_AndHeuristics()
	{
		var document = HighlightedDocument.Create("async Task<int> RunAsync() { await Task.Delay(1); var x = nameof(RunAsync); return x; }", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var tokens = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("async", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("await", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("var", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("nameof", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("Task", CodeTokenKind.TypeName), tokens);
		Assert.Contains(("RunAsync", CodeTokenKind.MethodName), tokens);
		Assert.Contains(("Delay", CodeTokenKind.MethodName), tokens);
		Assert.Contains((".", CodeTokenKind.Punctuation), tokens);
	}

	[Fact]
	public void CSharp_TypeContextKeywords_AndPascalCase()
	{
		var document = HighlightedDocument.Create("class box { }\nrecord Person(string Name);\nwhere T : new()\nnew Foo();\nvar p = obj.Prop;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		Assert.Contains(("box", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[0]));
		Assert.Contains(("Person", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[1]));
		Assert.Contains(("where", CodeTokenKind.Keyword), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("T", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("Foo", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[3]));
		Assert.Contains(("obj", CodeTokenKind.Plain), Tokens(document.HighlightedLines[4]));
		Assert.Contains(("Prop", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[4]));
	}

	[Fact]
	public void CSharp_ConstructorPropertyAndInterfaceDeclarations_UseSemanticKinds()
	{
		const string text =
			"public sealed class Widget\n" +
			"{\n" +
			"\tpublic Widget(int id) { }\n" +
			"\tpublic int Count => _items.Count;\n" +
			"\tpublic string Name { get; }\n" +
			"\tpublic void Run() { }\n" +
			"}\n" +
			"public interface IWidget { }";
		var document = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		Assert.Contains(("Widget", CodeTokenKind.TypeName), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("Count", CodeTokenKind.PropertyName), Tokens(document.HighlightedLines[3]));
		Assert.Contains(("Name", CodeTokenKind.PropertyName), Tokens(document.HighlightedLines[4]));
		Assert.Contains(("Run", CodeTokenKind.MethodName), Tokens(document.HighlightedLines[5]));
		Assert.Contains(("IWidget", CodeTokenKind.InterfaceName), Tokens(document.HighlightedLines[7]));
	}

	[Fact]
	public void CSharp_CRLF_SplittingPreservesText()
	{
		const string text = "a\r\nb\r\n";
		var document = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		Assert.Equal(text, document.Text);
		Assert.Equal(3, document.Lines.Count);
		Assert.Equal("a", document.Lines[0]);
		Assert.Equal("b", document.Lines[1]);
		Assert.Equal(string.Empty, document.Lines[2]);
		Assert.Equal(0, document.HighlightedLines[0].Start);
		Assert.Equal(3, document.HighlightedLines[1].Start);
		Assert.Equal(6, document.HighlightedLines[2].Start);
		AssertSpanInvariant(document);
	}

	[Fact]
	public void CSharp_Tabs_AreWhitespace()
	{
		var document = HighlightedDocument.Create("\tint\tx = 1;", CodeLanguage.CSharp);
		AssertSpanInvariant(document);
		var tokens = Tokens(document.HighlightedLines[0]);
		Assert.Equal(("\t", CodeTokenKind.Whitespace), tokens[0]);
		Assert.Contains(("int", CodeTokenKind.Keyword), tokens);
		Assert.Contains(("x", CodeTokenKind.Plain), tokens);
	}

	[Fact]
	public void HighlightLine_Stateless_AndFlattenedHighlight()
	{
		var lineSpans = SyntaxHighlighter.HighlightLine("public int X;", CodeLanguage.CSharp);
		Assert.True(lineSpans.Count >= 4);
		Assert.Equal(CodeTokenKind.Keyword, lineSpans[0].Kind);

		var flattened = SyntaxHighlighter.Highlight("int a;\nint b;", CodeLanguage.CSharp);
		Assert.Equal("int", "int a;\nint b;".Substring(flattened[0].Start, flattened[0].Length));
		var secondLineToken = flattened.First(s => s.Start >= 7);
		Assert.Equal("int", "int a;\nint b;".Substring(secondLineToken.Start, secondLineToken.Length));
		Assert.Equal(CodeTokenKind.Keyword, secondLineToken.Kind);
	}

	[Fact]
	public void IL_Directives_Opcodes_Labels_Strings()
	{
		var text = """
			.method private hidebysig static void Main(string[] args) cil managed
			{
			    .entrypoint
			    .maxstack 8
			    IL_0000: nop
			    IL_0001: ldstr "hello"
			    IL_0006: call void [mscorlib]System.Console::WriteLine(string)
			    IL_000b: ret
			}
			""";
		var document = HighlightedDocument.Create(text, CodeLanguage.IL);
		AssertSpanInvariant(document);

		var first = Tokens(document.HighlightedLines[0]);
		Assert.Contains((".method", CodeTokenKind.Directive), first);
		Assert.Contains(("private", CodeTokenKind.Keyword), first);
		Assert.Contains(("static", CodeTokenKind.Keyword), first);
		Assert.Contains(("void", CodeTokenKind.Keyword), first);
		Assert.Contains(("string", CodeTokenKind.TypeName), first);

		Assert.Contains((".entrypoint", CodeTokenKind.Directive), Tokens(document.HighlightedLines[2]));
		Assert.Contains((".maxstack", CodeTokenKind.Directive), Tokens(document.HighlightedLines[3]));
		Assert.Contains(("8", CodeTokenKind.Number), Tokens(document.HighlightedLines[3]));

		var nopLine = Tokens(document.HighlightedLines[4]);
		Assert.Contains(("IL_0000", CodeTokenKind.Label), nopLine);
		Assert.Contains(("nop", CodeTokenKind.Opcode), nopLine);

		var ldstrLine = Tokens(document.HighlightedLines[5]);
		Assert.Contains(("IL_0001", CodeTokenKind.Label), ldstrLine);
		Assert.Contains(("ldstr", CodeTokenKind.Opcode), ldstrLine);
		Assert.Contains(("\"hello\"", CodeTokenKind.String), ldstrLine);

		var callLine = Tokens(document.HighlightedLines[6]);
		Assert.Contains(("call", CodeTokenKind.Opcode), callLine);
		Assert.Contains(("System", CodeTokenKind.TypeName), callLine);
		Assert.Contains(("Console", CodeTokenKind.TypeName), callLine);

		Assert.Contains(("ret", CodeTokenKind.Opcode), Tokens(document.HighlightedLines[7]));
	}

	[Fact]
	public void IL_PrefixOpcodes_AndComments()
	{
		var document = HighlightedDocument.Create("constrained. valuetype [mscorlib]System.String\ncallvirt instance string [mscorlib]System.Object::ToString()\n// comment // 0x06000001\ntail. call ret", CodeLanguage.IL);
		AssertSpanInvariant(document);

		var first = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("constrained.", CodeTokenKind.Opcode), first);
		Assert.Contains(("valuetype", CodeTokenKind.Keyword), first);

		var second = Tokens(document.HighlightedLines[1]);
		Assert.Contains(("callvirt", CodeTokenKind.Opcode), second);
		Assert.Contains(("instance", CodeTokenKind.Keyword), second);
		Assert.Contains(("string", CodeTokenKind.TypeName), second);

		Assert.Equal([("// comment // 0x06000001", CodeTokenKind.Comment)], Tokens(document.HighlightedLines[2]));

		var fourth = Tokens(document.HighlightedLines[3]);
		Assert.Contains(("tail.", CodeTokenKind.Opcode), fourth);
		Assert.Contains(("call", CodeTokenKind.Opcode), fourth);
		Assert.Contains(("ret", CodeTokenKind.Opcode), fourth);
	}

	[Fact]
	public void IL_MetadataTokens_AndLocalsAndParameters()
	{
		var document = HighlightedDocument.Create("ldc.i4 42\nldc.i4 0xFFFFFFFF\nldtoken 0x06000001\nIL_0010: nop V_1 A_2", CodeLanguage.IL);
		AssertSpanInvariant(document);

		Assert.Contains(("ldc.i4", CodeTokenKind.Opcode), Tokens(document.HighlightedLines[0]));
		Assert.Contains(("42", CodeTokenKind.Number), Tokens(document.HighlightedLines[0]));
		Assert.Contains(("0xFFFFFFFF", CodeTokenKind.Number), Tokens(document.HighlightedLines[1]));
		Assert.Contains(("ldtoken", CodeTokenKind.Opcode), Tokens(document.HighlightedLines[2]));
		Assert.Contains(("0x06000001", CodeTokenKind.MetadataToken), Tokens(document.HighlightedLines[2]));

		var last = Tokens(document.HighlightedLines[3]);
		Assert.Contains(("IL_0010", CodeTokenKind.Label), last);
		Assert.Contains(("V_1", CodeTokenKind.Local), last);
		Assert.Contains(("A_2", CodeTokenKind.Parameter), last);
	}

	[Fact]
	public void TextLanguage_IsPlainOnly()
	{
		var document = HighlightedDocument.Create("plain text with // not a comment and 123\n\n\"quotes\" <tag>", CodeLanguage.Text);
		AssertSpanInvariant(document);
		Assert.Equal([("plain text with // not a comment and 123", CodeTokenKind.Plain)], Tokens(document.HighlightedLines[0]));
		Assert.Empty(document.HighlightedLines[1].Spans);
		Assert.Equal([("\"quotes\" <tag>", CodeTokenKind.Plain)], Tokens(document.HighlightedLines[2]));
	}

	[Fact]
	public void Xml_BasicTagsAndComments()
	{
		var document = HighlightedDocument.Create("<root attr=\"value\"><!-- comment -->text</root>", CodeLanguage.Xml);
		AssertSpanInvariant(document);
		var tokens = Tokens(document.HighlightedLines[0]);
		Assert.Contains(("<", CodeTokenKind.Punctuation), tokens);
		Assert.Contains(("root", CodeTokenKind.TypeName), tokens);
		Assert.Contains(("attr", CodeTokenKind.Plain), tokens);
		Assert.Contains(("=", CodeTokenKind.Operator), tokens);
		Assert.Contains(("\"value\"", CodeTokenKind.String), tokens);
		Assert.Contains(("<!-- comment -->", CodeTokenKind.Comment), tokens);
		Assert.Contains(("text", CodeTokenKind.Plain), tokens);
	}

	[Fact]
	public void TextSearch_CaseSensitivity()
	{
		var insensitive = TextSearch.FindAll("Foo foo FOO", "foo");
		Assert.Equal(3, insensitive.Count);
		Assert.Equal(0, insensitive[0].Start);
		Assert.Equal(4, insensitive[1].Start);
		Assert.Equal(8, insensitive[2].Start);

		var sensitive = TextSearch.FindAll("Foo foo FOO", "foo", matchCase: true);
		Assert.Single(sensitive);
		Assert.Equal(4, sensitive[0].Start);
		Assert.Equal(3, sensitive[0].Length);
	}

	[Fact]
	public void TextSearch_WholeWord_Boundaries()
	{
		var text = "foo foobar barfoo foo_ foo1 foo-bar (foo)";
		var matches = TextSearch.FindAll(text, "foo", wholeWord: true);
		Assert.Equal(3, matches.Count);
		Assert.Equal(0, matches[0].Start);
		Assert.Equal(text.IndexOf("foo-bar", StringComparison.Ordinal), matches[1].Start);
		Assert.Equal(text.IndexOf("(foo)", StringComparison.Ordinal) + 1, matches[2].Start);

		// Regex queries also honor whole-word matching using Unicode identifier boundaries.
		var regexMatches = TextSearch.FindAll("foobar foo", "foo", wholeWord: true, useRegex: true);
		Assert.Equal(1, regexMatches.Count);
		Assert.Equal(7, regexMatches[0].Start);
	}

	[Fact]
	public void TextSearch_Regex_SkipsZeroLengthMatches()
	{
		var text = "a1 b22 c333";
		var matches = TextSearch.FindAll(text, @"\d*", useRegex: true);
		Assert.Equal(3, matches.Count);
		Assert.All(matches, m => Assert.True(m.Length > 0));
		Assert.Equal([1, 2, 3], matches.Select(m => m.Length).ToArray());
		Assert.Equal(1, matches[0].Start);
		Assert.Equal(4, matches[1].Start);
		Assert.Equal(8, matches[2].Start);

		Assert.Empty(TextSearch.FindAll("abc", "^", useRegex: true));
	}

	[Fact]
	public void TextSearch_InvalidRegex_ReturnsEmpty()
	{
		var matches = TextSearch.FindAll("some text", "(", useRegex: true);
		Assert.Empty(matches);
		Assert.Empty(TextSearch.FindAll("some text", "[a-", useRegex: true));
	}

	[Fact]
	public void TextSearch_Regex_CaseSensitivity_AndMultiline()
	{
		Assert.Equal(2, TextSearch.FindAll("foo Foo", "Foo", useRegex: true).Count);
		Assert.Single(TextSearch.FindAll("foo Foo", "Foo", matchCase: true, useRegex: true));

		var multiline = TextSearch.FindAll("foo\nbar\nfoo", "^foo", useRegex: true);
		Assert.Equal(2, multiline.Count);
		Assert.Equal(0, multiline[0].Line);
		Assert.Equal(0, multiline[0].Column);
		Assert.Equal(2, multiline[1].Line);
		Assert.Equal(0, multiline[1].Column);
	}

	[Fact]
	public void TextSearch_LineAndColumn_HandlesLfAndCrLf()
	{
		const string text = "one\r\ntwo\r\nthree";
		var two = TextSearch.FindAll(text, "two")[0];
		Assert.Equal(1, two.Line);
		Assert.Equal(0, two.Column);
		Assert.Equal(5, two.Start);

		var ne = TextSearch.FindAll(text, "ne")[0];
		Assert.Equal(0, ne.Line);
		Assert.Equal(1, ne.Column);

		var hre = TextSearch.FindAll(text, "hre")[0];
		Assert.Equal(2, hre.Line);
		Assert.Equal(1, hre.Column);
		Assert.Equal(11, hre.Start);

		var tabMatch = TextSearch.FindAll("\tfoo\tbar", "bar");
		Assert.Single(tabMatch);
		Assert.Equal(0, tabMatch[0].Line);
		Assert.Equal(5, tabMatch[0].Column);

		const string lf = "aa\nbb\ncc";
		var bb = TextSearch.FindAll(lf, "bb")[0];
		Assert.Equal(1, bb.Line);
		Assert.Equal(0, bb.Column);

		Assert.Equal((0, 0), TextSearch.GetLineColumn(text, 0));
		Assert.Equal((1, 0), TextSearch.GetLineColumn(text, 5));
		Assert.Equal((2, 5), TextSearch.GetLineColumn(text, text.Length));
	}

	[Fact]
	public void TextSearch_GetLineStart_HandlesOffsetsAndClamping()
	{
		const string text = "abc\ndef\r\nghi";
		Assert.Equal(0, TextSearch.GetLineStart(text, 0));
		Assert.Equal(0, TextSearch.GetLineStart(text, 2));
		Assert.Equal(0, TextSearch.GetLineStart(text, 3));
		Assert.Equal(4, TextSearch.GetLineStart(text, 4));
		Assert.Equal(4, TextSearch.GetLineStart(text, 5));
		Assert.Equal(9, TextSearch.GetLineStart(text, 9));
		Assert.Equal(9, TextSearch.GetLineStart(text, 100));
		Assert.Equal(0, TextSearch.GetLineStart(text, -5));
		Assert.Equal(0, TextSearch.GetLineStart(string.Empty, 0));
	}

	[Fact]
	public void TextSearch_EmptyInputs_ReturnEmpty()
	{
		Assert.Empty(TextSearch.FindAll(string.Empty, "x"));
		Assert.Empty(TextSearch.FindAll("abc", string.Empty));
		Assert.Empty(TextSearch.FindAll(string.Empty, string.Empty));
		Assert.Empty(TextSearch.FindAll("abc", "x"));
		Assert.Equal((0, 0), TextSearch.GetLineColumn(string.Empty, 5));
	}
}
