using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;
using DnSpy.Core.Text;
using DnSpy.Extensions;

namespace DnSpy.App.Controls;

/// <summary>
/// Builds theme-aware, syntax-colored tooltip text (completion descriptions, quick info and
/// signature help) from a C# snippet using the Core highlighter and the active palette.
/// </summary>
internal static class SyntaxTooltipBuilder
{
	public static TextBlock CreateSignatureText(
		string text,
		ThemePalette palette,
		double fontSize = 12.5,
		bool wrap = true,
		int highlightStart = -1,
		int highlightLength = 0)
	{
		var block = new TextBlock
		{
			FontSize = fontSize,
			TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
			Foreground = new ImmutableSolidColorBrush(palette.TextPrimary),
		};
		var inlines = new InlineCollection();
		AppendHighlightedLines(inlines, text ?? string.Empty, palette, highlightStart, highlightLength);
		block.Inlines = inlines;
		return block;
	}

	/// <summary>
	/// Renders Roslyn-style tagged text parts with syntax classification taken from the tag names
	/// (Keyword, Method, Class, String, Comment, ...). Literal punctuation/whitespace keeps the plain
	/// color.
	/// </summary>
	public static TextBlock CreateTaggedText(IReadOnlyList<CSharpTaggedText> parts, ThemePalette palette, double fontSize = 12.5, bool wrap = true)
	{
		var block = new TextBlock
		{
			FontSize = fontSize,
			TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
			Foreground = new ImmutableSolidColorBrush(palette.SyntaxPlain),
		};
		var inlines = new InlineCollection();
		foreach (var part in parts)
		{
			if (string.IsNullOrEmpty(part.Text))
				continue;
			var color = ColorForTag(part.Tag, palette);
			var segments = part.Text.Replace("\r\n", "\n").Split('\n');
			for (int i = 0; i < segments.Length; i++)
			{
				if (i > 0)
					inlines.Add(new LineBreak());
				if (segments[i].Length > 0)
					inlines.Add(new Run(segments[i]) { Foreground = new ImmutableSolidColorBrush(color) });
			}
		}
		block.Inlines = inlines;
		return block;
	}

	private static Color ColorForTag(string? tag, ThemePalette palette)
	{
		if (string.IsNullOrEmpty(tag))
			return palette.SyntaxPlain;
		var t = tag.ToLowerInvariant();
		if (t.Contains("keyword")) return palette.SyntaxKeyword;
		if (t.Contains("namespace")) return palette.SyntaxNamespace;
		if (t.Contains("extensionmethod")) return palette.SyntaxExtensionMethod;
		if (t.Contains("method")) return t.Contains("static") ? palette.SyntaxStaticMethod : palette.SyntaxMethodName;
		if (t.Contains("property")) return t.Contains("static") ? palette.SyntaxStaticProperty : palette.SyntaxInstanceProperty;
		if (t.Contains("event")) return t.Contains("static") ? palette.SyntaxStaticEvent : palette.SyntaxInstanceEvent;
		if (t.Contains("field")) return t.Contains("enum") ? palette.SyntaxEnumField : t.Contains("static") ? palette.SyntaxStaticField : palette.SyntaxInstanceField;
		if (t.Contains("local") || t.Contains("parameter")) return palette.SyntaxLocal;
		if (t.Contains("string") || t.Contains("character")) return palette.SyntaxString;
		if (t.Contains("number") || t.Contains("numeric")) return palette.SyntaxNumber;
		if (t.Contains("comment") || t.Contains("documentation")) return palette.SyntaxComment;
		if (t.Contains("interface")) return palette.SyntaxInterface;
		if (t.Contains("enum")) return palette.SyntaxEnum;
		if (t.Contains("struct") || t.Contains("valuetype")) return palette.SyntaxValueType;
		if (t.Contains("delegate")) return palette.SyntaxDelegate;
		if (t.Contains("class") || t.Contains("type")) return palette.SyntaxTypeName;
		if (t.Contains("operator")) return palette.SyntaxOperator;
		if (t.Contains("punctuation")) return palette.SyntaxPunctuation;
		if (t.Contains("preprocessor")) return palette.SyntaxPreprocessor;
		return palette.SyntaxPlain;
	}

	public static TextBlock CreateDocumentationText(string text, ThemePalette palette, double fontSize = 11.5, bool wrap = true)
	{
		return new TextBlock
		{
			Text = text ?? string.Empty,
			FontSize = fontSize,
			TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
			Foreground = new ImmutableSolidColorBrush(palette.TextSecondary),
		};
	}

	public static Control BuildSignatureAndDocumentation(
		string? signature,
		string? documentation,
		ThemePalette palette,
		double signatureFontSize = 12.5,
		double documentationFontSize = 11.5,
		bool wrap = true)
	{
		var panel = new StackPanel
		{
			Orientation = Orientation.Vertical,
			Spacing = 4,
		};
		if (!string.IsNullOrWhiteSpace(signature))
			panel.Children.Add(CreateSignatureText(signature, palette, signatureFontSize, wrap));
		if (!string.IsNullOrWhiteSpace(documentation))
			panel.Children.Add(CreateDocumentationText(documentation, palette, documentationFontSize, wrap));
		return panel;
	}

	private static void AppendHighlightedLines(
		InlineCollection inlines,
		string text,
		ThemePalette palette,
		int highlightStart = -1,
		int highlightLength = 0)
	{
		var highlightRange = highlightStart >= 0 && highlightLength > 0
			? new TextRange(highlightStart, Math.Min(text.Length, highlightStart + highlightLength))
			: (TextRange?)null;
		HighlightedDocument highlighted;
		try
		{
			highlighted = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		}
		catch
		{
			inlines.Add(new Run(text) { Foreground = new ImmutableSolidColorBrush(palette.SyntaxPlain) });
			return;
		}

		bool firstLine = true;
		int lineOffset = 0;
		foreach (var line in highlighted.HighlightedLines)
		{
			if (!firstLine)
				inlines.Add(new LineBreak());
			firstLine = false;
			if (line.Spans is null || line.Spans.Count == 0)
			{
				if (line.Text.Length > 0)
					AddRangeRun(inlines, line.Text, lineOffset, palette.SyntaxPlain, palette, highlightRange);
				lineOffset += line.Text.Length + 1;
				continue;
			}
			// Spans cover the line contiguously when generated by the Core highlighter; walk the
			// line text defensively so any gap still renders with the plain color.
			int position = 0;
			foreach (var span in line.Spans)
			{
				int start = Math.Clamp(span.Start, 0, line.Text.Length);
				int end = Math.Clamp(span.Start + span.Length, start, line.Text.Length);
				if (start > position)
					AddRangeRun(inlines, line.Text.Substring(position, start - position), lineOffset + position, palette.SyntaxPlain, palette, highlightRange);
				if (end > start)
				{
					var color = palette.ColorFor(span.Kind);
					AddRangeRun(inlines, line.Text.Substring(start, end - start), lineOffset + start, color, palette, highlightRange);
				}
				position = Math.Max(position, end);
			}
			if (position < line.Text.Length)
				AddRangeRun(inlines, line.Text[position..], lineOffset + position, palette.SyntaxPlain, palette, highlightRange);
			lineOffset += line.Text.Length + 1;
		}
	}

	private readonly record struct TextRange(int Start, int End);

	private static void AddRangeRun(
		InlineCollection inlines,
		string text,
		int absoluteStart,
		Color baseColor,
		ThemePalette palette,
		TextRange? highlightRange)
	{
		if (text.Length == 0)
			return;
		if (highlightRange is not { } range || absoluteStart + text.Length <= range.Start || absoluteStart >= range.End)
		{
			inlines.Add(new Run(text) { Foreground = new ImmutableSolidColorBrush(baseColor) });
			return;
		}
		int localStart = Math.Clamp(range.Start - absoluteStart, 0, text.Length);
		int localEnd = Math.Clamp(range.End - absoluteStart, localStart, text.Length);
		if (localStart > 0)
			inlines.Add(new Run(text[..localStart]) { Foreground = new ImmutableSolidColorBrush(baseColor) });
		if (localEnd > localStart)
		{
			inlines.Add(new Run(text[localStart..localEnd])
			{
				Foreground = new ImmutableSolidColorBrush(palette.Accent),
				FontWeight = FontWeight.Bold,
			});
		}
		if (localEnd < text.Length)
			inlines.Add(new Run(text[localEnd..]) { Foreground = new ImmutableSolidColorBrush(baseColor) });
	}
}
