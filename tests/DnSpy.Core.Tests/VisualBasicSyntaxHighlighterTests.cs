using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class VisualBasicSyntaxHighlighterTests
{
    private static List<(CodeTokenKind Kind, string Text)> Tokens(string line)
    {
        var spans = SyntaxHighlighter.HighlightLine(line, CodeLanguage.VisualBasic);
        return spans.Select(s => (s.Kind, line.Substring(s.Start, s.Length))).ToList();
    }

    [Fact]
    public void VisualBasic_KeywordsTypesAndMembersAreHighlighted()
    {
        var tokens = Tokens("Public Async Function BuildReportAsync(now As Date) As Task(Of String)");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "Public");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "Async");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "Function");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.MethodName && t.Text == "BuildReportAsync");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "As");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "Date");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.TypeName && t.Text == "Task");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Keyword && t.Text == "String");
    }

    [Fact]
    public void VisualBasic_ApostropheCommentsAndRemCommentsAreHighlighted()
    {
        var commentTokens = Tokens("    ' Token: 0x02000002 RID: 2");
        Assert.Contains(commentTokens, t => t.Kind == CodeTokenKind.Comment && t.Text.StartsWith("' Token: 0x02000002", StringComparison.Ordinal));

        var remTokens = Tokens("    REM old-style comment");
        Assert.Contains(remTokens, t => t.Kind == CodeTokenKind.Comment && t.Text.StartsWith("REM old-style", StringComparison.Ordinal));

        var trailing = Tokens("Dim x = 1 ' trailing comment");
        Assert.Contains(trailing, t => t.Kind == CodeTokenKind.Keyword && t.Text == "Dim");
        Assert.Contains(trailing, t => t.Kind == CodeTokenKind.Number && t.Text == "1");
        Assert.Contains(trailing, t => t.Kind == CodeTokenKind.Comment && t.Text == "' trailing comment");
    }

    [Fact]
    public void VisualBasic_StringsWithDoubledQuotesDoNotStartComments()
    {
        var line = "Dim s = \"a \"\"quoted\"\" value\" ' after";
        var tokens = Tokens(line);
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Text == "\"a \"\"quoted\"\" value\"");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Comment && t.Text == "' after");
        Assert.DoesNotContain(tokens, t => t.Kind == CodeTokenKind.Comment && t.Text.Contains("quoted", StringComparison.Ordinal));
    }

    [Fact]
    public void VisualBasic_NumbersAndPreprocessorDirectivesAreHighlighted()
    {
        var tokens = Tokens("Dim mask = &HFF And &B1010 Or 12.5F");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Number && t.Text == "&HFF");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Number && t.Text == "&B1010");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Number && t.Text == "12.5F");

        var directive = Tokens("#If DEBUG Then");
        Assert.Contains(directive, t => t.Kind == CodeTokenKind.Preprocessor && t.Text.StartsWith("#If", StringComparison.Ordinal));
    }

    [Fact]
    public void VisualBasic_HighlightedDocumentPreservesSpansAndLanguage()
    {
        var text = "Public Class Foo\n    ' comment\n    Public Property Name As String\nEnd Class";
        var doc = HighlightedDocument.Create(text, CodeLanguage.VisualBasic);
        Assert.Equal(CodeLanguage.VisualBasic, doc.Language);
        Assert.Equal(4, doc.Lines.Count);
        Assert.Contains(doc.HighlightedLines[1].Spans, s => s.Kind == CodeTokenKind.Comment);
        Assert.Contains(doc.HighlightedLines[0].Spans, s => s.Kind == CodeTokenKind.Keyword && doc.Lines[0].Substring(s.Start, s.Length) == "Public");
        foreach (var line in doc.HighlightedLines)
            Assert.Equal(line.Text.Length, line.Spans.Sum(s => s.Length));
    }
}
