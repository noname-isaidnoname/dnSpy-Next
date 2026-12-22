using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.Core.Text;

/// <summary>
/// Roslyn-syntax-aware smart indenter and lightweight Enter-time token formatter used by the
/// editable C# code editor. Braces, parens/brackets, lambdas, case/switch labels, labels,
/// query clauses, comments/XML docs, preprocessor directives and attributes are computed from
/// the parsed syntax tokens so braces inside strings/comments never affect indentation.
/// </summary>
public static class CSharpSmartIndentation
{
	private static readonly Regex CaseLabelRegex = new(@"^\s*(?:case\b.*|default\s*):", RegexOptions.CultureInvariant);
	private static readonly Regex PlainLabelRegex = new(@"^\s*[A-Za-z_][A-Za-z0-9_]*\s*:\s*$", RegexOptions.CultureInvariant);
	private static readonly Regex QueryClauseRegex = new(@"^\s*(?:from\b|where\b|select\b|group\b|orderby\b|join\b|let\b|into\b|on\b|equals\b|by\b|ascending\b|descending\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
	private static readonly Regex QueryStartRegex = new(@"\b(?:from|join|let|where|orderby|select|group)\b", RegexOptions.CultureInvariant);

	/// <summary>
	/// Computes the indentation string for a 1-based line in the document text.
	/// </summary>
	public static string ComputeIndent(
		string text,
		int lineNumber1Based,
		int indentationSize,
		bool convertTabsToSpaces,
		int tabSize)
	{
		indentationSize = Math.Clamp(indentationSize, 1, 60);
		tabSize = Math.Clamp(tabSize, 1, 60);
		var lines = SplitLines(text, out var lineStarts);
		if (lines.Count == 0)
			return "";
		int index = Math.Clamp(lineNumber1Based - 1, 0, lines.Count - 1);
		string lineText = lines[index] ?? "";
		string trimmedStart = lineText.TrimStart();
		if (trimmedStart.StartsWith('#'))
			return "";
		if (trimmedStart.Length == 0 && IsInsideBlockComment(text, lineStarts, index))
		{
			var prevIndentText = FindPreviousNonEmptyLine(lines, index - 1, out string prevLine);
			if (prevLine.TrimStart().StartsWith("*", StringComparison.Ordinal))
				return prevIndentText + " ";
			return prevIndentText;
		}

		int lineStart = lineStarts[index];
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var tree = CSharpSyntaxTree.ParseText(text, parseOptions);
		var root = tree.GetRoot();
		var tokensBefore = new List<SyntaxToken>();
		SyntaxToken previousToken = default;
		foreach (var token in root.DescendantTokens())
		{
			if (token.Span.End <= lineStart)
			{
				tokensBefore.Add(token);
				previousToken = token;
				continue;
			}
			break;
		}

		int braceDepth = 0;
		int parenDepth = 0;
		int bracketDepth = 0;
		foreach (var token in tokensBefore)
		{
			if (token.IsKind(SyntaxKind.OpenBraceToken))
				braceDepth++;
			else if (token.IsKind(SyntaxKind.CloseBraceToken))
				braceDepth = Math.Max(0, braceDepth - 1);
			else if (token.IsKind(SyntaxKind.OpenParenToken))
				parenDepth++;
			else if (token.IsKind(SyntaxKind.CloseParenToken))
				parenDepth = Math.Max(0, parenDepth - 1);
			else if (token.IsKind(SyntaxKind.OpenBracketToken))
				bracketDepth++;
			else if (token.IsKind(SyntaxKind.CloseBracketToken))
				bracketDepth = Math.Max(0, bracketDepth - 1);
		}

		bool startsCloser = trimmedStart.Length > 0 && trimmedStart[0] is '}' or ')' or ']';
		int prevIndentLevel = FindPreviousNonEmptyLineLevel(lines, index - 1, out string previousTrimmed);
		bool previousIsCaseLabel = CaseLabelRegex.IsMatch(previousTrimmed);
		bool previousEndsContinuation = EndsWithContinuation(previousTrimmed);
		bool previousEndsOpenBrace = previousTrimmed.EndsWith("{", StringComparison.Ordinal);
		bool previousIsCommentOpen = IsInsideBlockComment(text, lineStarts, index) ||
			previousTrimmed.StartsWith("/*", StringComparison.Ordinal) || previousTrimmed.StartsWith("*", StringComparison.Ordinal);

		// XML doc comment lines and regular comments align with the following declaration/block.
		if (trimmedStart.StartsWith("///", StringComparison.Ordinal))
			return BuildIndent(braceDepth, indentationSize, convertTabsToSpaces, tabSize);

		if (trimmedStart.StartsWith("//", StringComparison.Ordinal) || trimmedStart.StartsWith("/*", StringComparison.Ordinal) || previousIsCommentOpen)
		{
			if (previousIsCommentOpen && !trimmedStart.StartsWith("///", StringComparison.Ordinal))
			{
				if (trimmedStart.StartsWith("*", StringComparison.Ordinal))
					return FindPreviousNonEmptyLine(lines, index - 1, out _) + " ";
				return FindPreviousNonEmptyLine(lines, index - 1, out _);
			}
			return BuildIndent(Math.Max(0, braceDepth - (startsCloser ? 1 : 0)), indentationSize, convertTabsToSpaces, tabSize);
		}

		if (trimmedStart.StartsWith("case ", StringComparison.Ordinal) || trimmedStart.StartsWith("default", StringComparison.Ordinal) && trimmedStart.Contains(':'))
		{
			// Switch labels sit one level inside the switch brace depth (braceDepth already includes it).
			return BuildIndent(Math.Max(0, braceDepth), indentationSize, convertTabsToSpaces, tabSize);
		}

		if (PlainLabelRegex.IsMatch(lineText))
			return BuildIndent(Math.Max(0, braceDepth - 1), indentationSize, convertTabsToSpaces, tabSize);

		if (startsCloser)
		{
			// Align closing braces/brackets/parens with the previous statement level (preserves
			// manually indented blocks while still respecting syntax nesting).
			int closerDepth = braceDepth;
			if (trimmedStart.StartsWith("}", StringComparison.Ordinal))
				closerDepth = Math.Max(0, braceDepth - 1);
			else if (trimmedStart.StartsWith(")", StringComparison.Ordinal))
				closerDepth = Math.Max(0, braceDepth);
			int level = Math.Min(braceDepth, Math.Max(0, prevIndentLevel - 1));
			if (trimmedStart.StartsWith("}", StringComparison.Ordinal))
				level = Math.Max(closerDepth > 0 ? closerDepth - 1 : 0, Math.Min(braceDepth, Math.Max(0, prevIndentLevel - 1)));
			// For standard nested code both formulas agree; avoid negative values.
			return BuildIndent(Math.Max(0, level), indentationSize, convertTabsToSpaces, tabSize);
		}

		int indentLevel = braceDepth;
		if (previousIsCaseLabel)
			indentLevel++;
		if (parenDepth > 0 || bracketDepth > 0)
		{
			// Continuation inside an argument/bracket/attribute list; align one level in from the
			// opening line's indentation when possible.
			indentLevel = Math.Max(prevIndentLevel + 1, indentLevel);
		}
		if (previousEndsContinuation && !previousEndsOpenBrace)
			indentLevel = Math.Max(indentLevel, prevIndentLevel + 1);
		if (trimmedStart.StartsWith(".", StringComparison.Ordinal) || trimmedStart.StartsWith("?.", StringComparison.Ordinal) ||
			trimmedStart.StartsWith("?", StringComparison.Ordinal) && trimmedStart.StartsWith("??", StringComparison.Ordinal))
			indentLevel = Math.Max(indentLevel, prevIndentLevel + 1);
		if (QueryClauseRegex.IsMatch(trimmedStart) && !previousTrimmed.EndsWith(";", StringComparison.Ordinal) &&
			!previousTrimmed.EndsWith("{", StringComparison.Ordinal) && !previousTrimmed.EndsWith("}", StringComparison.Ordinal))
			indentLevel = Math.Max(indentLevel, prevIndentLevel + (previousTrimmed.Contains(" from ", StringComparison.Ordinal) || previousTrimmed.StartsWith("from ", StringComparison.Ordinal) ? 1 : 0));
		if (trimmedStart.StartsWith("*", StringComparison.Ordinal))
			indentLevel = Math.Max(0, indentLevel);

		return BuildIndent(Math.Max(0, indentLevel), indentationSize, convertTabsToSpaces, tabSize);
	}

	/// <summary>
	/// Lightweight smart token formatting applied to a line when Enter is pressed: adds spacing
	/// after control keywords and around block braces and normalizes case-label colons.
	/// </summary>
	public static string FormatLineForEnter(string line, int indentLevel, int indentationSize, bool convertTabsToSpaces, int tabSize)
	{
		if (string.IsNullOrEmpty(line))
			return line;
		var indent = GetLeadingWhitespace(line);
		var body = line[indent.Length..].TrimEnd();
		if (body.Length == 0 || body.StartsWith("//", StringComparison.Ordinal) || body.StartsWith("#", StringComparison.Ordinal))
			return line;
		// Normalize "case 1 :" / "default :" labels.
		if (CaseLabelRegex.IsMatch(body))
		{
			body = Regex.Replace(body, @"\s+:", ":", RegexOptions.CultureInvariant);
			body = Regex.Replace(body, @"^(case|default)\s*", m => m.Groups[1].Value == "case" ? "case " : "default", RegexOptions.CultureInvariant);
		}
		// Ensure a space between control keywords and '('.
		body = Regex.Replace(body, @"\b(if|for|foreach|while|switch|catch|lock|using|fixed|when)\(", "$1 (", RegexOptions.CultureInvariant);
		// Ensure a space before an opening brace that follows ')' or an identifier/type name.
		body = Regex.Replace(body, @"\)\{", ") {", RegexOptions.CultureInvariant);
		body = Regex.Replace(body, @"(?<=[A-Za-z0-9_])\{(?=\s*$)", " {", RegexOptions.CultureInvariant);
		return indent + body;
	}

	private static string BuildIndent(int level, int indentationSize, bool convertTabsToSpaces, int tabSize)
	{
		level = Math.Max(0, level);
		if (convertTabsToSpaces)
			return new string(' ', level * indentationSize);
		return new string('\t', level);
	}

	private static string GetLeadingWhitespace(string text)
	{
		int i = 0;
		while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
			i++;
		return i == 0 ? "" : text[..i];
	}

	private static bool EndsWithContinuation(string trimmed)
	{
		if (string.IsNullOrEmpty(trimmed))
			return false;
		if (trimmed.StartsWith("//", StringComparison.Ordinal))
			return false;
		if (trimmed.EndsWith("=>", StringComparison.Ordinal) || trimmed.EndsWith("=", StringComparison.Ordinal) ||
			trimmed.EndsWith("+", StringComparison.Ordinal) || trimmed.EndsWith("-", StringComparison.Ordinal) ||
			trimmed.EndsWith("*", StringComparison.Ordinal) || trimmed.EndsWith("/", StringComparison.Ordinal) ||
			trimmed.EndsWith("%", StringComparison.Ordinal) || trimmed.EndsWith("&&", StringComparison.Ordinal) ||
			trimmed.EndsWith("||", StringComparison.Ordinal) || trimmed.EndsWith("??", StringComparison.Ordinal) ||
			trimmed.EndsWith(",", StringComparison.Ordinal) || trimmed.EndsWith(".", StringComparison.Ordinal) ||
			trimmed.EndsWith("?", StringComparison.Ordinal) || trimmed.EndsWith(":", StringComparison.Ordinal) && !CaseLabelRegex.IsMatch(trimmed) && !PlainLabelRegex.IsMatch(trimmed))
			return true;
		return false;
	}

	private static List<string> SplitLines(string text, out List<int> lineStarts)
	{
		text ??= "";
		var lines = new List<string>();
		lineStarts = new List<int>();
		int start = 0;
		for (int i = 0; i < text.Length; i++)
		{
			if (text[i] == '\n')
			{
				int end = i > start && text[i - 1] == '\r' ? i - 1 : i;
				lineStarts.Add(start);
				lines.Add(text.Substring(start, end - start));
				start = i + 1;
			}
		}
		lineStarts.Add(start);
		int finalEnd = text.Length > start && text[^1] == '\r' ? text.Length - 1 : text.Length;
		lines.Add(text.Substring(start, Math.Max(0, finalEnd - start)));
		return lines;
	}

	private static bool IsInsideBlockComment(string text, List<int> lineStarts, int lineIndex)
	{
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
			int offset = lineIndex >= 0 && lineIndex < lineStarts.Count ? lineStarts[lineIndex] : 0;
			var root = tree.GetRoot();
			foreach (var trivia in root.DescendantTrivia())
			{
				if (trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) &&
					trivia.SpanStart < offset && trivia.Span.End >= offset)
					return true;
			}
		}
		catch
		{
			// fall back to no block comment
		}
		return false;
	}

	private static string FindPreviousNonEmptyLine(List<string> lines, int startIndex, out string line)
	{
		for (int i = Math.Min(startIndex, lines.Count - 1); i >= 0; i--)
		{
			var text = lines[i] ?? "";
			if (string.IsNullOrWhiteSpace(text))
				continue;
			line = text;
			return text[..(text.Length - text.TrimStart().Length)];
		}
		line = "";
		return "";
	}

	private static int FindPreviousNonEmptyLineLevel(List<string> lines, int startIndex, out string line)
	{
		var indentText = FindPreviousNonEmptyLine(lines, startIndex, out line);
		int level = 0;
		foreach (var c in indentText)
			level += c == '\t' ? 1 : 0;
		int spaces = 0;
		foreach (var c in indentText)
			if (c == ' ')
				spaces++;
		if (spaces > 0 && level == 0)
			level = Math.Max(0, spaces / 4);
		else if (spaces > 0)
			level += Math.Max(0, spaces / 4);
		return level;
	}
}
