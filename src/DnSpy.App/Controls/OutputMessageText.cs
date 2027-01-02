using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>
/// Renders one Output window entry with the common text-editor display options: reference and
/// related-keyword highlighting, brace matching, block-structure indent guides, URL hyperlinks,
/// wrap visual glyphs and line compression.
/// </summary>
public sealed class OutputMessageText : Control
{
    private static readonly Regex UrlRegex = new(@"(https?://[^\s<>""']+|www\.[^\s<>""']+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[][] RelatedKeywordGroups =
    [
        ["return", "yield"],
        ["async", "await"],
        ["try", "catch", "finally"],
        ["if", "else"],
        ["switch", "case", "default"],
        ["do", "while"],
        ["foreach", "for", "while"],
        ["public", "private", "protected", "internal"],
        ["class", "struct", "interface", "record", "enum"],
        ["get", "set", "init", "add", "remove"],
        ["using", "namespace"],
        ["break", "continue"],
    ];

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<OutputMessageText, string?>(nameof(Text), string.Empty);

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        AvaloniaProperty.Register<OutputMessageText, FontFamily>(nameof(FontFamily), new FontFamily("DejaVu Sans Mono, monospace"));

    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<OutputMessageText, double>(nameof(FontSize), 12.0);

    public static readonly StyledProperty<bool> WordWrapProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(WordWrap), true);

    public static readonly StyledProperty<bool> WordWrapVisualGlyphsProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(WordWrapVisualGlyphs), true);

    public static readonly StyledProperty<bool> DisplayUrlsAsHyperlinksProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(DisplayUrlsAsHyperlinks), true);

    public static readonly StyledProperty<bool> HighlightReferencesProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(HighlightReferences), true);

    public static readonly StyledProperty<bool> HighlightRelatedKeywordsProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(HighlightRelatedKeywords), true);

    public static readonly StyledProperty<bool> BraceMatchingProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(BraceMatching), true);

    public static readonly StyledProperty<bool> ShowBlockStructureProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(ShowBlockStructure), true);

    public static readonly StyledProperty<int> BlockStructureLineKindProperty =
        AvaloniaProperty.Register<OutputMessageText, int>(nameof(BlockStructureLineKind), 3);

    public static readonly StyledProperty<int> IndentationSizeProperty =
        AvaloniaProperty.Register<OutputMessageText, int>(nameof(IndentationSize), 4);

    public static readonly StyledProperty<string?> CurrentMessageProperty =
        AvaloniaProperty.Register<OutputMessageText, string?>(nameof(CurrentMessage), string.Empty);

    public static readonly StyledProperty<bool> CompressedProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(Compressed), false);

    public static readonly StyledProperty<bool> MinimumLineSpacingProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(MinimumLineSpacing), false);

    public static readonly StyledProperty<bool> ForceClearTypeIfNeededProperty =
        AvaloniaProperty.Register<OutputMessageText, bool>(nameof(ForceClearTypeIfNeeded), false);

    private static readonly Color FallbackText = Colors.White;
    private static readonly Color FallbackAccent = Color.Parse("#3399FF");
    private static readonly Color FallbackSelection = Color.Parse("#264F78");
    private static readonly Color FallbackKeyword = Color.Parse("#569CD6");
    private static readonly Color FallbackMuted = Color.Parse("#858585");

    private FormattedText? _formatted;
    private string? _formattedText;
    private double _formattedWidth = double.NaN;
    private double _formattedFontSize = double.NaN;
    private string? _formattedFontFamily;
    private bool _formattedCompressed;
    private readonly List<(int Start, int Length, Color Color, bool Underline)> _highlights = new();
    private readonly List<(int Start, int Length, string Url)> _urls = new();
    private readonly List<Rect> _urlRects = new();
    private double _charWidth = 8;

    public OutputMessageText()
    {
        ClipToBounds = true;
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public bool WordWrap { get => GetValue(WordWrapProperty); set => SetValue(WordWrapProperty, value); }
    public bool WordWrapVisualGlyphs { get => GetValue(WordWrapVisualGlyphsProperty); set => SetValue(WordWrapVisualGlyphsProperty, value); }
    public bool DisplayUrlsAsHyperlinks { get => GetValue(DisplayUrlsAsHyperlinksProperty); set => SetValue(DisplayUrlsAsHyperlinksProperty, value); }
    public bool HighlightReferences { get => GetValue(HighlightReferencesProperty); set => SetValue(HighlightReferencesProperty, value); }
    public bool HighlightRelatedKeywords { get => GetValue(HighlightRelatedKeywordsProperty); set => SetValue(HighlightRelatedKeywordsProperty, value); }
    public bool BraceMatching { get => GetValue(BraceMatchingProperty); set => SetValue(BraceMatchingProperty, value); }
    public bool ShowBlockStructure { get => GetValue(ShowBlockStructureProperty); set => SetValue(ShowBlockStructureProperty, value); }
    public int BlockStructureLineKind { get => GetValue(BlockStructureLineKindProperty); set => SetValue(BlockStructureLineKindProperty, value); }
    public int IndentationSize { get => GetValue(IndentationSizeProperty); set => SetValue(IndentationSizeProperty, value); }
    public string? CurrentMessage { get => GetValue(CurrentMessageProperty); set => SetValue(CurrentMessageProperty, value); }
    public bool Compressed { get => GetValue(CompressedProperty); set => SetValue(CompressedProperty, value); }
    public bool MinimumLineSpacing { get => GetValue(MinimumLineSpacingProperty); set => SetValue(MinimumLineSpacingProperty, value); }
    public bool ForceClearTypeIfNeeded { get => GetValue(ForceClearTypeIfNeededProperty); set => SetValue(ForceClearTypeIfNeededProperty, value); }

    /// <summary>Number of hyperlink ranges detected in the current text.</summary>
    public int DetectedUrlCount => _urls.Count;
    /// <summary>Number of active highlight ranges (references, related keywords and matched braces).</summary>
    public int HighlightRangeCount => _highlights.Count;
    /// <summary>Reference word derived from <see cref="CurrentMessage"/> when reference highlighting is enabled.</summary>
    public string? ReferenceWord { get; private set; }
    /// <summary>Related keyword anchor derived from <see cref="CurrentMessage"/>.</summary>
    public string? RelatedKeyword { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ForceClearTypeIfNeededProperty)
        {
            ApplyTextRenderingMode();
            return;
        }
        if (change.Property == TextProperty || change.Property == FontFamilyProperty || change.Property == FontSizeProperty ||
            change.Property == WordWrapProperty || change.Property == WordWrapVisualGlyphsProperty ||
            change.Property == DisplayUrlsAsHyperlinksProperty || change.Property == HighlightReferencesProperty ||
            change.Property == HighlightRelatedKeywordsProperty || change.Property == BraceMatchingProperty ||
            change.Property == ShowBlockStructureProperty || change.Property == BlockStructureLineKindProperty ||
            change.Property == IndentationSizeProperty || change.Property == CurrentMessageProperty ||
            change.Property == CompressedProperty || change.Property == MinimumLineSpacingProperty)
        {
            _formatted = null;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyTextRenderingMode();
    }

    private void ApplyTextRenderingMode()
    {
        TextOptions.SetTextRenderingMode(this, ForceClearTypeIfNeeded
            ? TextRenderingMode.SubpixelAntialias
            : TextRenderingMode.Unspecified);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var formatted = EnsureFormatted(availableSize.Width);
        if (formatted is null)
            return new Size(0, Math.Max(0, FontSize));
        double height = formatted.Height + (MinimumLineSpacing ? 0 : 2);
        double width = double.IsInfinity(availableSize.Width)
            ? formatted.WidthIncludingTrailingWhitespace
            : Math.Min(availableSize.Width, formatted.WidthIncludingTrailingWhitespace);
        return new Size(Math.Max(0, width), Math.Max(0, height));
    }

    private FormattedText? EnsureFormatted(double availableWidth)
    {
        var text = Text ?? "";
        var family = FontFamily;
        double fontSize = double.IsFinite(FontSize) && FontSize >= 4 ? FontSize : 12;
        double maxWidth = WordWrap
            ? (double.IsInfinity(availableWidth) || availableWidth <= 0 ? 10000 : Math.Max(1, availableWidth - 2))
            : double.PositiveInfinity;
        if (_formatted is not null && string.Equals(_formattedText, text, StringComparison.Ordinal) &&
            Math.Abs(_formattedFontSize - fontSize) < 0.001 &&
            string.Equals(_formattedFontFamily, family.ToString(), StringComparison.Ordinal) &&
            _formattedCompressed == Compressed &&
            (double.IsInfinity(maxWidth) || Math.Abs(_formattedWidth - maxWidth) < 0.5))
            return _formatted;

        _formattedText = text;
        _formattedFontSize = fontSize;
        _formattedFontFamily = family.ToString();
        _formattedCompressed = Compressed;
        _formattedWidth = maxWidth;
        _highlights.Clear();
        _urls.Clear();
        _urlRects.Clear();
        ReferenceWord = null;
        RelatedKeyword = null;

        var palette = ThemeManager.Current;
        var textColor = palette?.TextPrimary ?? FallbackText;
        var typeface = new Typeface(family);
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize,
            new ImmutableSolidColorBrush(textColor));
        if (!double.IsInfinity(maxWidth))
            formatted.MaxTextWidth = maxWidth;
        if (Compressed)
            formatted.LineHeight = Math.Max(4, fontSize * 0.8);
        _formatted = formatted;

        // Measure monospace character width for block structure guides and wrap glyph placement.
        try
        {
            var measure = new FormattedText("M", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize,
                new ImmutableSolidColorBrush(textColor));
            _charWidth = measure.WidthIncludingTrailingWhitespace > 0 ? measure.WidthIncludingTrailingWhitespace : fontSize * 0.6;
        }
        catch
        {
            _charWidth = fontSize * 0.6;
        }

        var selectionColor = palette?.SelectionBackground ?? FallbackSelection;
        var accent = palette?.Accent ?? FallbackAccent;
        var keywordColor = palette?.SyntaxKeyword ?? FallbackKeyword;

        if (HighlightReferences && !string.IsNullOrWhiteSpace(CurrentMessage))
        {
            ReferenceWord = ExtractAnchorWord(CurrentMessage!);
            if (ReferenceWord is not null)
            {
                foreach (var range in FindWordRanges(text, ReferenceWord))
                    _highlights.Add((range.Start, range.Length, WithAlpha(selectionColor, 0.45), false));
            }
        }
        if (HighlightRelatedKeywords && !string.IsNullOrWhiteSpace(CurrentMessage))
        {
            RelatedKeyword = ExtractKeywordAnchor(CurrentMessage!);
            if (RelatedKeyword is not null)
            {
                foreach (var group in RelatedKeywordGroups)
                {
                    if (!group.Contains(RelatedKeyword, StringComparer.Ordinal))
                        continue;
                    foreach (var keyword in group)
                    {
                        foreach (var range in FindWordRanges(text, keyword))
                            _highlights.Add((range.Start, range.Length, WithAlpha(keywordColor, 0.35), false));
                    }
                    break;
                }
            }
        }
        if (BraceMatching && text.Length > 0)
        {
            var matcher = BraceMatcher.Build(new[] { text }, DnSpy.Core.Text.CodeLanguage.CSharp);
            foreach (var pair in matcher.GetPairs())
            {
                if (pair.Open.Line != 0 || pair.Close.Line != 0)
                    continue;
                if (pair.Open.Column >= 0 && pair.Open.Column < text.Length)
                    _highlights.Add((pair.Open.Column, 1, WithAlpha(accent, 0.55), false));
                if (pair.Close.Column >= 0 && pair.Close.Column < text.Length)
                    _highlights.Add((pair.Close.Column, 1, WithAlpha(accent, 0.55), false));
                break;
            }
        }
        if (DisplayUrlsAsHyperlinks)
        {
            foreach (Match match in UrlRegex.Matches(text))
            {
                string url = TrimUrl(match.Value);
                if (url.Length < 4)
                    continue;
                _urls.Add((match.Index, url.Length, url));
                _highlights.Add((match.Index, url.Length, accent, true));
            }
        }

        // Apply foreground/decoration styling per range; background highlight rects are drawn in Render.
        foreach (var highlight in _highlights)
        {
            if (highlight.Start < 0 || highlight.Length <= 0 || highlight.Start >= text.Length)
                continue;
            int length = Math.Min(highlight.Length, text.Length - highlight.Start);
            var brush = new ImmutableSolidColorBrush(highlight.Color);
            if (highlight.Underline)
            {
                formatted.SetForegroundBrush(brush, highlight.Start, length);
                formatted.SetTextDecorations(TextDecorations.Underline, highlight.Start, length);
            }
            else if (HighlightReferences || HighlightRelatedKeywords)
            {
                // Keep the text foreground readable; the highlight is drawn as a background rect.
                _ = brush;
            }
        }
        return formatted;
    }

    private static Color WithAlpha(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Clamp(Math.Round(255 * opacity), 0, 255), color.R, color.G, color.B);

    private static string? ExtractAnchorWord(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_')) { i++; continue; }
            int start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            if (i - start >= 2)
                return text[start..i];
        }
        return null;
    }

    private static string? ExtractKeywordAnchor(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_')) { i++; continue; }
            int start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            var word = text[start..i];
            foreach (var group in RelatedKeywordGroups)
            {
                if (group.Contains(word, StringComparer.Ordinal))
                    return word;
            }
        }
        return null;
    }

    private static IEnumerable<(int Start, int Length)> FindWordRanges(string text, string word)
    {
        if (word.Length < 2)
            yield break;
        int start = 0;
        while (start <= text.Length - word.Length)
        {
            int idx = text.IndexOf(word, start, StringComparison.Ordinal);
            if (idx < 0)
                yield break;
            bool leftOk = idx == 0 || !(char.IsLetterOrDigit(text[idx - 1]) || text[idx - 1] == '_');
            bool rightOk = idx + word.Length >= text.Length ||
                !(char.IsLetterOrDigit(text[idx + word.Length]) || text[idx + word.Length] == '_');
            if (leftOk && rightOk)
                yield return (idx, word.Length);
            start = idx + Math.Max(1, word.Length);
        }
    }

    private static string TrimUrl(string raw)
    {
        int end = raw.Length;
        while (end > 0 && raw[end - 1] is '.' or ',' or ';' or ':' or ')' or ']' or '}' or '>' or '"' or '\'')
            end--;
        return raw[..end];
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var formatted = EnsureFormatted(bounds.Width);
        if (formatted is null || string.IsNullOrEmpty(Text))
            return;
        var text = Text!;
        var origin = new Point(1, MinimumLineSpacing ? 0 : 1);
        _urlRects.Clear();

        if (ShowBlockStructure)
        {
            int indentSize = Math.Clamp(IndentationSize, 1, 256);
            int columns = 0;
            foreach (char c in text)
            {
                if (c == ' ') columns++;
                else if (c == '\t') columns += indentSize - (columns % indentSize);
                else break;
            }
            if (columns > 0 && _charWidth > 0)
            {
                var palette = ThemeManager.Current;
                var brush = new ImmutableSolidColorBrush(palette?.BorderLight ?? FallbackMuted, 0.7);
                int kind = Math.Clamp(BlockStructureLineKind, 0, 4);
                IPen pen = kind == 0
                    ? new ImmutablePen(brush, 1)
                    : new Pen(brush, 1, new DashStyle(new double[] { kind, kind }, 0));
                for (int col = indentSize; col <= columns; col += indentSize)
                {
                    double x = origin.X + col * _charWidth;
                    context.DrawLine(pen, new Point(x, origin.Y), new Point(x, bounds.Height));
                }
            }
        }

        foreach (var highlight in _highlights)
        {
            if (highlight.Start < 0 || highlight.Length <= 0 || highlight.Start >= text.Length)
                continue;
            int length = Math.Min(highlight.Length, text.Length - highlight.Start);
            try
            {
                var geometry = formatted.BuildHighlightGeometry(origin, highlight.Start, length);
                if (geometry is not null)
                    context.DrawGeometry(new ImmutableSolidColorBrush(highlight.Color), null, geometry);
            }
            catch
            {
                // Highlight geometry is decorative; never fail entry rendering.
            }
        }

        context.DrawText(formatted, origin);

        // Detect wrapped visual line geometry for URL hit testing and wrap glyphs.
        int visualLines = formatted.Height > 0
            ? Math.Max(1, (int)Math.Round(formatted.Height / Math.Max(1, formatted.LineHeight > 0 ? formatted.LineHeight : FontSize * 1.2)))
            : 1;
        double lineHeight = visualLines > 0 ? formatted.Height / visualLines : FontSize * 1.2;
        foreach (var url in _urls)
        {
            if (url.Start < 0 || url.Start >= text.Length || url.Length <= 0)
                continue;
            try
            {
                var geometry = formatted.BuildHighlightGeometry(origin, url.Start, Math.Min(url.Length, text.Length - url.Start));
                if (geometry is not null)
                    _urlRects.Add(geometry.Bounds);
            }
            catch
            {
                // Ignore URL rect failures; click handling just won't trigger for this entry.
            }
        }

        if (WordWrap && WordWrapVisualGlyphs && visualLines > 1)
        {
            var palette = ThemeManager.Current;
            var glyphBrush = new ImmutableSolidColorBrush(palette?.TextMuted ?? FallbackMuted);
            var glyph = new FormattedText("\u21B5", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily), Math.Max(6, FontSize * 0.8), glyphBrush);
            for (int line = 0; line < visualLines - 1; line++)
            {
                double y = origin.Y + (line + 1) * lineHeight - glyph.Height;
                double x = Math.Max(0, bounds.Width - glyph.Width - 2);
                context.DrawText(glyph, new Point(x, y));
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!DisplayUrlsAsHyperlinks || _urlRects.Count == 0)
            return;
        var point = e.GetPosition(this);
        for (int i = 0; i < _urlRects.Count && i < _urls.Count; i++)
        {
            if (!_urlRects[i].Contains(point))
                continue;
            var url = _urls[i].Url;
            try
            {
                var uri = url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;
                if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
                    _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(parsed);
            }
            catch
            {
                // Opening a link is best effort (headless test hosts have no launcher).
            }
            e.Handled = true;
            return;
        }
    }
}
