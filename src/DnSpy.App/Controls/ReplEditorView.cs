using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Input.Platform;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DnSpy.App.Services;
using DnSpy.Core.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DnSpy.App.Controls;

/// <summary>
/// C# Interactive input editor backed by AvaloniaEdit with Roslyn-ish syntax highlighting via
/// <see cref="HighlightedDocument"/>, line numbers, wrapping, current-line highlight and tab size.
/// </summary>
public sealed class ReplEditorView : UserControl
{
	private const string DefaultFontFamily = "DejaVu Sans Mono, monospace";

	public static readonly StyledProperty<string?> TextProperty =
		AvaloniaProperty.Register<ReplEditorView, string?>(nameof(Text), string.Empty, defaultBindingMode: BindingMode.TwoWay);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, double>(nameof(FontSize), 12.5, coerce: (_, v) => double.IsFinite(v) && v >= 4 ? v : 12.5);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<ReplEditorView, string>(nameof(EditorFontFamily), DefaultFontFamily);

	public static readonly StyledProperty<bool> ShowLineNumbersProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ShowLineNumbers), true);

	public static readonly StyledProperty<bool> WordWrapProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(WordWrap), true);

	public static readonly StyledProperty<bool> HighlightCurrentLineProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(HighlightCurrentLine), true);

	public static readonly StyledProperty<int> TabSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, int>(nameof(TabSize), 4, coerce: (_, v) => Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<int> IndentationSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, int>(nameof(IndentationSize), 0, coerce: (_, v) => v <= 0 ? 0 : Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<bool> ConvertTabsToSpacesProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ConvertTabsToSpaces), false);

	public static readonly StyledProperty<bool> UseVirtualSpaceProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(UseVirtualSpace), false);
	public static readonly StyledProperty<bool> HorizontalScrollBarProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(HorizontalScrollBar), true);
	public static readonly StyledProperty<bool> VerticalScrollBarProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(VerticalScrollBar), true);
	public static readonly StyledProperty<bool> DisplayUrlsAsHyperlinksProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(DisplayUrlsAsHyperlinks), true);
	public static readonly StyledProperty<bool> LineSeparatorsProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(LineSeparators), true);
	public static readonly StyledProperty<bool> ShowBlockStructureProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ShowBlockStructure), true);
	public static readonly StyledProperty<int> BlockStructureLineKindProperty =
		AvaloniaProperty.Register<ReplEditorView, int>(nameof(BlockStructureLineKind), 3, coerce: (_, v) => Math.Clamp(v, 0, 4));
	public static readonly StyledProperty<bool> SelectionMarginProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(SelectionMargin), true);
	public static readonly StyledProperty<bool> GlyphMarginProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(GlyphMargin), true);
	public static readonly StyledProperty<bool> ShowZoomControlProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ShowZoomControl), true);
	public static readonly StyledProperty<bool> WordWrapVisualGlyphsProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(WordWrapVisualGlyphs), true);
	public static readonly StyledProperty<bool> HighlightReferencesProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(HighlightReferences), true);
	public static readonly StyledProperty<bool> HighlightRelatedKeywordsProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(HighlightRelatedKeywords), true);
	public static readonly StyledProperty<bool> BraceMatchingProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(BraceMatching), true);
	public static readonly StyledProperty<bool> CompressEmptyOrWhitespaceLinesProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(CompressEmptyOrWhitespaceLines), false);
	public static readonly StyledProperty<bool> CompressNonLetterLinesProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(CompressNonLetterLines), false);
	public static readonly StyledProperty<bool> MinimumLineSpacingProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(MinimumLineSpacing), false);
	public static readonly StyledProperty<bool> CutOrCopyBlankLineIfNoSelectionProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(CutOrCopyBlankLineIfNoSelection), true);
	public static readonly StyledProperty<bool> ForceClearTypeIfNeededProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ForceClearTypeIfNeeded), false);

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


	private readonly TextEditor _editor;
	private readonly ReplColorizer _colorizer;
	private readonly ReplExtraColorizer _extraColorizer;
	private string? _caretWord;
	private string? _relatedKeyword;
	private HashSet<int>? _braceHighlightLines;
	private Dictionary<int, List<int>>? _braceHighlightColumns;
	private readonly ReplBackgroundRenderer _backgroundRenderer;
	private readonly ReplLineSeparatorRenderer _lineSeparatorRenderer;
	private HighlightedDocument _highlighted;
	private IBrush[] _tokenBrushes = Array.Empty<IBrush>();
	private IBrush _plainBrush = new ImmutableSolidColorBrush(Colors.White);
	private bool _initialized;
	private bool _syncingFromProperty;
	private bool _syncingFromEditor;
	private EventHandler? _backgroundImageChangedHandler;
	private DispatcherTimer? _semanticTimer;
	private IReadOnlyList<HighlightedSpan>[]? _semanticSpans;
	private int _semanticGeneration;
	private string? _pendingSemanticText;

	public bool SemanticHighlightingEnabled { get; set; } = true;
	public bool IsSemanticHighlightPending => _semanticTimer?.IsEnabled == true;

	public ReplEditorView()
	{
		var themeUri = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml");
		Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/"))
		{
			Source = themeUri,
		});

		_highlighted = HighlightedDocument.Create(string.Empty, CodeLanguage.CSharp);
		_colorizer = new ReplColorizer(this);
		_extraColorizer = new ReplExtraColorizer(this);
		_editor = new TextEditor
		{
			FontFamily = ParseFontFamily(EditorFontFamily),
			FontSize = FontSize,
			WordWrap = WordWrap,
			ShowLineNumbers = ShowLineNumbers,
			IsReadOnly = false,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Padding = new Thickness(6, 4, 6, 4),
			Options = new TextEditorOptions
			{
				IndentationSize = IndentationSize > 0 ? IndentationSize : TabSize,
				ConvertTabsToSpaces = ConvertTabsToSpaces,
				AllowScrollBelowDocument = true,
				EnableHyperlinks = false,
				HighlightCurrentLine = HighlightCurrentLine,
				ShowSpaces = false,
				ShowTabs = false,
				ShowEndOfLine = false,
			},
		};
		_editor.TextArea.TextView.LineTransformers.Add(_colorizer);
		_editor.TextArea.TextView.LineTransformers.Add(_extraColorizer);
		_editor.TextArea.Caret.PositionChanged += (_, _) => { RefreshReplHighlights(); _editor.TextArea?.TextView?.Redraw(); };
		_backgroundRenderer = new ReplBackgroundRenderer();
		_lineSeparatorRenderer = new ReplLineSeparatorRenderer(this);
		_editor.TextArea.TextView.BackgroundRenderers.Add(_backgroundRenderer);
		_editor.TextArea.TextView.BackgroundRenderers.Add(_lineSeparatorRenderer);
		_editor.Document.TextChanged += OnDocumentTextChanged;
		Content = _editor;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		ApplyTheme();
		ApplyMargins();
		ApplyTextRenderingMode();
		_initialized = true;
	}

	private void ApplyTextRenderingMode()
	{
		var mode = ForceClearTypeIfNeeded ? TextRenderingMode.SubpixelAntialias : TextRenderingMode.Unspecified;
		TextOptions.SetTextRenderingMode(this, mode);
		if (_editor is not null)
			TextOptions.SetTextRenderingMode(_editor, mode);
	}

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (!_initialized)
			return;
		bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
		if (ctrl && !shift && !alt && e.Key is Key.C or Key.X && _editor.SelectionLength == 0)
		{
			if (e.Key == Key.C)
				Copy();
			else
				Cut();
			e.Handled = true;
		}
	}

	private void RefreshReplHighlights()
	{
		_caretWord = null;
		_relatedKeyword = null;
		_braceHighlightLines = null;
		_braceHighlightColumns = null;
		var doc = _editor.Document;
		if (doc is null || doc.TextLength == 0)
			return;
		int offset = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		var location = doc.GetLocation(offset);
		var dl = doc.GetLineByNumber(Math.Clamp(location.Line, 1, doc.LineCount));
		string text = doc.GetText(dl.Offset, dl.Length);
		int index = Math.Clamp(location.Column - 1, 0, text.Length);
		int wordStart = index;
		while (wordStart > 0 && (char.IsLetterOrDigit(text[wordStart - 1]) || text[wordStart - 1] == '_'))
			wordStart--;
		int wordEnd = wordStart;
		while (wordEnd < text.Length && (char.IsLetterOrDigit(text[wordEnd]) || text[wordEnd] == '_'))
			wordEnd++;
		if (wordEnd > wordStart)
		{
			var word = text[wordStart..wordEnd];
			if (HighlightReferences)
				_caretWord = word;
			if (HighlightRelatedKeywords)
			{
				foreach (var group in RelatedKeywordGroups)
				{
					if (group.Contains(word)) { _relatedKeyword = word; break; }
				}
			}
		}
		if (BraceMatching)
		{
			var lines = new List<string>(doc.LineCount);
			for (int n = 1; n <= doc.LineCount; n++)
			{
				var l = doc.GetLineByNumber(n);
				lines.Add(doc.GetText(l.Offset, l.Length));
			}
			var matcher = BraceMatcher.Build(lines, CodeLanguage.CSharp);
			int zcol = Math.Clamp(location.Column - 1, 0, Math.Max(0, text.Length - 1));
			if (matcher.TryGetPairAt(location.Line, zcol, out var pair) ||
				(zcol > 0 && matcher.TryGetPairAt(location.Line, zcol - 1, out pair)))
			{
				_braceHighlightLines = new HashSet<int> { pair.Open.Line + 1, pair.Close.Line + 1 };
				_braceHighlightColumns = new Dictionary<int, List<int>>();
				void Add(int ln, int col)
				{
					if (!_braceHighlightColumns.TryGetValue(ln, out var cols))
						_braceHighlightColumns[ln] = cols = new List<int>();
					cols.Add(col);
				}
				Add(pair.Open.Line + 1, pair.Open.Column);
				Add(pair.Close.Line + 1, pair.Close.Column);
			}
		}
	}

	/// <summary>The underlying AvaloniaEdit context menu (parent views can supply REPL commands).</summary>
	public ContextMenu? EditorContextMenu
	{
		get => _editor.ContextMenu;
		set => _editor.ContextMenu = value;
	}

	/// <summary>The underlying AvaloniaEdit control (used by tests/automation).</summary>
	public TextEditor InnerEditor => _editor;

	public string? Text
	{
		get => GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	public new double FontSize
	{
		get => GetValue(FontSizeProperty);
		set => SetValue(FontSizeProperty, value);
	}

	public string EditorFontFamily
	{
		get => GetValue(EditorFontFamilyProperty);
		set => SetValue(EditorFontFamilyProperty, value);
	}

	public bool ShowLineNumbers
	{
		get => GetValue(ShowLineNumbersProperty);
		set => SetValue(ShowLineNumbersProperty, value);
	}

	public bool WordWrap
	{
		get => GetValue(WordWrapProperty);
		set => SetValue(WordWrapProperty, value);
	}

	public bool HighlightCurrentLine
	{
		get => GetValue(HighlightCurrentLineProperty);
		set => SetValue(HighlightCurrentLineProperty, value);
	}

	public int TabSize
	{
		get => GetValue(TabSizeProperty);
		set => SetValue(TabSizeProperty, value);
	}

	public int IndentationSize
	{
		get => GetValue(IndentationSizeProperty);
		set => SetValue(IndentationSizeProperty, value);
	}

	public bool ConvertTabsToSpaces
	{
		get => GetValue(ConvertTabsToSpacesProperty);
		set => SetValue(ConvertTabsToSpacesProperty, value);
	}

	public bool IsReadOnly
	{
		get => _editor.IsReadOnly;
		set => _editor.IsReadOnly = value;
	}

	public bool UseVirtualSpace { get => GetValue(UseVirtualSpaceProperty); set => SetValue(UseVirtualSpaceProperty, value); }
	public bool HorizontalScrollBar { get => GetValue(HorizontalScrollBarProperty); set => SetValue(HorizontalScrollBarProperty, value); }
	public bool VerticalScrollBar { get => GetValue(VerticalScrollBarProperty); set => SetValue(VerticalScrollBarProperty, value); }
	public bool DisplayUrlsAsHyperlinks { get => GetValue(DisplayUrlsAsHyperlinksProperty); set => SetValue(DisplayUrlsAsHyperlinksProperty, value); }
	public bool LineSeparators { get => GetValue(LineSeparatorsProperty); set => SetValue(LineSeparatorsProperty, value); }
	public bool ShowBlockStructure { get => GetValue(ShowBlockStructureProperty); set => SetValue(ShowBlockStructureProperty, value); }
	public int BlockStructureLineKind { get => GetValue(BlockStructureLineKindProperty); set => SetValue(BlockStructureLineKindProperty, value); }
	public bool SelectionMargin { get => GetValue(SelectionMarginProperty); set => SetValue(SelectionMarginProperty, value); }
	public bool GlyphMargin { get => GetValue(GlyphMarginProperty); set => SetValue(GlyphMarginProperty, value); }
	public bool ShowZoomControl { get => GetValue(ShowZoomControlProperty); set => SetValue(ShowZoomControlProperty, value); }
	public bool WordWrapVisualGlyphs { get => GetValue(WordWrapVisualGlyphsProperty); set => SetValue(WordWrapVisualGlyphsProperty, value); }
	public bool HighlightReferences { get => GetValue(HighlightReferencesProperty); set => SetValue(HighlightReferencesProperty, value); }
	public bool HighlightRelatedKeywords { get => GetValue(HighlightRelatedKeywordsProperty); set => SetValue(HighlightRelatedKeywordsProperty, value); }
	public bool BraceMatching { get => GetValue(BraceMatchingProperty); set => SetValue(BraceMatchingProperty, value); }
	public bool CompressEmptyOrWhitespaceLines { get => GetValue(CompressEmptyOrWhitespaceLinesProperty); set => SetValue(CompressEmptyOrWhitespaceLinesProperty, value); }
	public bool CompressNonLetterLines { get => GetValue(CompressNonLetterLinesProperty); set => SetValue(CompressNonLetterLinesProperty, value); }
	public bool MinimumLineSpacing { get => GetValue(MinimumLineSpacingProperty); set => SetValue(MinimumLineSpacingProperty, value); }
	public bool CutOrCopyBlankLineIfNoSelection { get => GetValue(CutOrCopyBlankLineIfNoSelectionProperty); set => SetValue(CutOrCopyBlankLineIfNoSelectionProperty, value); }
	public bool ForceClearTypeIfNeeded { get => GetValue(ForceClearTypeIfNeededProperty); set => SetValue(ForceClearTypeIfNeededProperty, value); }

	/// <summary>Applies the full persisted REPL editor options snapshot.</summary>
	public void ApplyOptions(bool useVirtualSpace, bool horizontalScrollBar, bool verticalScrollBar, bool displayUrlsAsHyperlinks,
		bool lineSeparators, bool showBlockStructure, int blockStructureLineKind, bool selectionMargin, bool glyphMargin,
		bool wordWrapVisualGlyphs, bool highlightReferences, bool highlightRelatedKeywords, bool braceMatching,
		bool compressEmptyOrWhitespaceLines, bool compressNonLetterLines, bool minimumLineSpacing)
	{
		UseVirtualSpace = useVirtualSpace;
		HorizontalScrollBar = horizontalScrollBar;
		VerticalScrollBar = verticalScrollBar;
		DisplayUrlsAsHyperlinks = displayUrlsAsHyperlinks;
		LineSeparators = lineSeparators;
		ShowBlockStructure = showBlockStructure;
		BlockStructureLineKind = Math.Clamp(blockStructureLineKind, 0, 4);
		SelectionMargin = selectionMargin;
		GlyphMargin = glyphMargin;
		WordWrapVisualGlyphs = wordWrapVisualGlyphs;
		HighlightReferences = highlightReferences;
		HighlightRelatedKeywords = highlightRelatedKeywords;
		BraceMatching = braceMatching;
		CompressEmptyOrWhitespaceLines = compressEmptyOrWhitespaceLines;
		CompressNonLetterLines = compressNonLetterLines;
		MinimumLineSpacing = minimumLineSpacing;
		if (_editor.Options is { } options)
		{
			options.EnableVirtualSpace = useVirtualSpace;
			options.EnableHyperlinks = displayUrlsAsHyperlinks;
		}
		_editor.HorizontalScrollBarVisibility = horizontalScrollBar ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		_editor.VerticalScrollBarVisibility = verticalScrollBar ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		ApplyTextRenderingMode();
		_editor.TextArea?.TextView?.Redraw();
	}

	public event EventHandler? TextModified;

	public void FocusEditor() => _editor.TextArea.Focus();

	public void SelectAll() => _editor.SelectAll();

	public void SelectCurrentWord()
	{
		var doc = _editor.Document;
		if (doc is null)
			return;
		string text = doc.Text;
		int pos = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
		if (pos < text.Length && !IsWordChar(text[pos]) && pos > 0 && IsWordChar(text[pos - 1]))
			pos--;
		if (pos >= text.Length || !IsWordChar(text[pos]))
			return;
		int start = pos;
		while (start > 0 && IsWordChar(text[start - 1])) start--;
		int end = pos;
		while (end < text.Length && IsWordChar(text[end])) end++;
		_editor.Select(start, end - start);
		_editor.CaretOffset = end;
	}

	public string GetSelectionText() => _editor.SelectedText ?? "";

	public void Copy()
	{
		if (_editor.SelectionLength == 0)
		{
			if (!TryCopyCurrentLine(cut: false))
				return;
			return;
		}
		_editor.Copy();
	}

	public void Cut()
	{
		if (_editor.SelectionLength == 0)
		{
			TryCopyCurrentLine(cut: true);
			return;
		}
		_editor.Cut();
	}

	private bool TryCopyCurrentLine(bool cut)
	{
		var doc = _editor.Document;
		if (doc is null || doc.TextLength == 0)
			return false;
		int offset = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		var line = doc.GetLineByOffset(offset);
		string text = doc.GetText(line.Offset, line.TotalLength);
		if (!CutOrCopyBlankLineIfNoSelection && string.IsNullOrWhiteSpace(text))
			return false;
		try
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				_ = clipboard.SetTextAsync(text);
		}
		catch
		{
			// Clipboard access can be unavailable in headless hosts; editing still applies for cut.
		}
		if (cut && !IsReadOnly)
		{
			doc.Remove(line.Offset, line.TotalLength);
			_editor.CaretOffset = Math.Min(line.Offset, doc.TextLength);
		}
		return true;
	}

	public void Paste() => _editor.Paste();

	public void ClearText()
	{
		if (!string.IsNullOrEmpty(_editor.Text))
			_editor.Document.Text = string.Empty;
		_editor.CaretOffset = 0;
	}

	public void InsertText(string text)
	{
		if (string.IsNullOrEmpty(text))
			return;
		var doc = _editor.Document;
		int offset = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		int selectionLength = _editor.SelectionLength;
		doc.Replace(offset, selectionLength, text);
		_editor.CaretOffset = offset + text.Length;
	}

	public void SetCaretToEnd()
	{
		_editor.CaretOffset = _editor.Document?.TextLength ?? 0;
		_editor.ScrollToEnd();
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (!_initialized)
			return;
		if (change.Property == TextProperty)
		{
			if (!_syncingFromEditor)
				ApplyPropertyText(change.GetNewValue<string?>());
		}
		else if (change.Property == FontSizeProperty)
		{
			_editor.FontSize = change.GetNewValue<double>();
		}
		else if (change.Property == EditorFontFamilyProperty)
		{
			_editor.FontFamily = ParseFontFamily(change.GetNewValue<string>());
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == ShowLineNumbersProperty)
		{
			_editor.ShowLineNumbers = change.GetNewValue<bool>();
		}
		else if (change.Property == WordWrapProperty)
		{
			_editor.WordWrap = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == HighlightCurrentLineProperty)
		{
			if (_editor.Options is { } options)
				options.HighlightCurrentLine = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == TabSizeProperty)
		{
			if (_editor.Options is { } options && IndentationSize <= 0)
				options.IndentationSize = Math.Clamp(change.GetNewValue<int>(), 1, 60);
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == IndentationSizeProperty)
		{
			if (_editor.Options is { } options)
				options.IndentationSize = Math.Clamp(change.GetNewValue<int>() > 0 ? change.GetNewValue<int>() : TabSize, 1, 60);
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == ConvertTabsToSpacesProperty)
		{
			if (_editor.Options is { } options)
				options.ConvertTabsToSpaces = change.GetNewValue<bool>();
		}
		else if (change.Property == UseVirtualSpaceProperty)
		{
			if (_editor.Options is { } options)
				options.EnableVirtualSpace = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == DisplayUrlsAsHyperlinksProperty)
		{
			if (_editor.Options is { } options)
				options.EnableHyperlinks = change.GetNewValue<bool>();
		}
		else if (change.Property == ForceClearTypeIfNeededProperty)
		{
			ApplyTextRenderingMode();
		}
		else if (change.Property == HorizontalScrollBarProperty)
		{
			_editor.HorizontalScrollBarVisibility = change.GetNewValue<bool>() ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		}
		else if (change.Property == VerticalScrollBarProperty)
		{
			_editor.VerticalScrollBarVisibility = change.GetNewValue<bool>() ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		}
		else if (change.Property == SelectionMarginProperty || change.Property == GlyphMarginProperty || change.Property == MinimumLineSpacingProperty)
		{
			ApplyMargins();
		}
		else if (change.Property == LineSeparatorsProperty || change.Property == ShowBlockStructureProperty ||
			change.Property == BlockStructureLineKindProperty || change.Property == WordWrapVisualGlyphsProperty ||
			change.Property == HighlightReferencesProperty || change.Property == HighlightRelatedKeywordsProperty ||
			change.Property == BraceMatchingProperty || change.Property == CompressEmptyOrWhitespaceLinesProperty ||
			change.Property == CompressNonLetterLinesProperty || change.Property == MinimumLineSpacingProperty)
		{
			RefreshReplHighlights();
			_editor.TextArea?.TextView?.Redraw();
		}
	}

	private void ApplyMargins()
	{
		if (_editor is null)
			return;
		double left = (SelectionMargin ? 4 : 0) + (GlyphMargin ? 4 : 0);
		double top = MinimumLineSpacing ? 2 : 4;
		_editor.Padding = new Thickness(6 + left, top, 6, top);
		_editor.TextArea?.TextView?.Redraw();
	}

	private static FontFamily ParseFontFamily(string? value)
	{
		var text = string.IsNullOrWhiteSpace(value) ? DefaultFontFamily : value.Trim();
		try
		{
			return new FontFamily(text);
		}
		catch
		{
			return new FontFamily(DefaultFontFamily);
		}
	}

	private void ApplyPropertyText(string? value)
	{
		string newText = value ?? string.Empty;
		if (string.Equals(_editor.Text, newText, StringComparison.Ordinal))
			return;
		_syncingFromProperty = true;
		try
		{
			var doc = _editor.Document;
			int caret = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
			doc.BeginUpdate();
			try
			{
				doc.Replace(0, doc.TextLength, newText);
			}
			finally
			{
				doc.EndUpdate();
			}
			_editor.CaretOffset = Math.Clamp(caret, 0, doc.TextLength);
		}
		finally
		{
			_syncingFromProperty = false;
		}
		RebuildHighlight();
	}

	private void OnDocumentTextChanged(object? sender, EventArgs e)
	{
		if (!_initialized || _syncingFromProperty)
			return;
		string text = _editor.Text ?? string.Empty;
		if (!string.Equals(Text, text, StringComparison.Ordinal))
		{
			_syncingFromEditor = true;
			try
			{
				SetCurrentValue(TextProperty, text);
			}
			finally
			{
				_syncingFromEditor = false;
			}
		}
		RebuildHighlight();
		TextModified?.Invoke(this, EventArgs.Empty);
	}

	private void RebuildHighlight()
	{
		_highlighted = HighlightedDocument.Create(_editor.Document?.Text ?? string.Empty, CodeLanguage.CSharp);
		_editor.TextArea?.TextView?.Redraw();
		ScheduleSemanticHighlight();
	}

	private void ScheduleSemanticHighlight()
	{
		if (!SemanticHighlightingEnabled)
		{
			_semanticSpans = null;
			return;
		}
		var text = _editor.Document?.Text ?? string.Empty;
		_pendingSemanticText = text;
		_semanticGeneration++;
		var generation = _semanticGeneration;
		if (_semanticTimer is null)
		{
			_semanticTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
			_semanticTimer.Tick += async (_, _) =>
			{
				_semanticTimer!.Stop();
				var pending = _pendingSemanticText ?? "";
				var gen = _semanticGeneration;
				IReadOnlyList<HighlightedSpan>[]? spans = null;
				try
				{
					spans = await Task.Run(() => ClassifySemantic(pending)).ConfigureAwait(true);
				}
				catch
				{
					spans = null;
				}
				if (gen != _semanticGeneration)
					return;
				_semanticSpans = spans;
				_editor.TextArea?.TextView?.Redraw();
			};
		}
		_semanticTimer.Stop();
		_semanticTimer.Start();
		_ = generation;
	}

	private static IReadOnlyList<HighlightedSpan>[] ClassifySemantic(string text)
	{
		var lineStarts = new List<int> { 0 };
		for (int i = 0; i < text.Length; i++)
			if (text[i] == '\n') lineStarts.Add(i + 1);
		var lineCount = lineStarts.Count;
		var spans = new List<HighlightedSpan>[lineCount];
		for (int i = 0; i < lineCount; i++)
			spans[i] = new List<HighlightedSpan>();
		int LineOf(int pos)
		{
			int lo = 0, hi = lineStarts.Count - 1;
			while (lo < hi)
			{
				int mid = (lo + hi + 1) / 2;
				if (lineStarts[mid] <= pos) lo = mid;
				else hi = mid - 1;
			}
			return lo;
		}
		void AddSpan(int start, int length, CodeTokenKind kind)
		{
			if (length <= 0)
				return;
			int pos = start;
			int end = start + length;
			while (pos < end)
			{
				int line = LineOf(pos);
				int lineStart = lineStarts[line];
				int lineEnd = line + 1 < lineStarts.Count ? lineStarts[line + 1] : text.Length;
				int segmentEnd = Math.Min(end, lineEnd);
				int col = pos - lineStart;
				int len = segmentEnd - pos;
				if (len > 0)
				{
					// lines include the trailing newline in lineStarts; strip CR/LF from column mask
					var lineText = segmentEnd > lineStart ? text.Substring(lineStart, Math.Min(lineEnd - lineStart, text.Length - lineStart)) : "";
					var trimmedLen = lineText.Length;
					if (trimmedLen > 0 && lineText[^1] == '\n') trimmedLen--;
					if (trimmedLen > 0 && trimmedLen - 1 >= 0 && lineText[trimmedLen - 1] == '\r' && trimmedLen > col) trimmedLen--;
					if (col < trimmedLen)
						spans[line].Add(new HighlightedSpan(kind, col, Math.Min(len, trimmedLen - col)));
				}
				pos = segmentEnd;
			}
		}
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script));
			var root = tree.GetRoot();
			foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
			{
				var tk = trivia.Kind();
				if (tk is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia)
					AddSpan(trivia.SpanStart, trivia.Span.Length, CodeTokenKind.Comment);
				else if (tk is SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia || tk == SyntaxKind.None)
					continue;
				else if (trivia.IsDirective)
					AddSpan(trivia.SpanStart, trivia.Span.Length, CodeTokenKind.Preprocessor);
			}
			foreach (var token in root.DescendantTokens())
			{
				if (token.IsKind(SyntaxKind.EndOfFileToken))
					continue;
				CodeTokenKind? kind = null;
				switch (token.Kind())
				{
					case SyntaxKind.StringLiteralToken:
					case SyntaxKind.CharacterLiteralToken when false:
					case SyntaxKind.InterpolatedStringTextToken:
					case SyntaxKind.SingleLineRawStringLiteralToken:
					case SyntaxKind.MultiLineRawStringLiteralToken:
					case SyntaxKind.Utf8StringLiteralToken:
						kind = CodeTokenKind.String;
						break;
					case SyntaxKind.CharacterLiteralToken:
						kind = CodeTokenKind.Character;
						break;
					case SyntaxKind.NumericLiteralToken:
						kind = CodeTokenKind.Number;
						break;
					case SyntaxKind.IdentifierToken:
					{
						var parent = token.Parent;
						if (parent is InvocationExpressionSyntax inv && inv.Expression.Span == token.Span)
							kind = CodeTokenKind.MethodName;
						else if (parent is VariableDeclaratorSyntax vd && vd.Identifier.Span == token.Span)
							kind = CodeTokenKind.Local;
						else if (parent is ParameterSyntax ps && ps.Identifier.Span == token.Span)
							kind = CodeTokenKind.Local;
						else if (parent is TypeSyntax)
							kind = CodeTokenKind.TypeName;
						else if (parent is ObjectCreationExpressionSyntax oc && oc.Type.Span == token.Span)
							kind = CodeTokenKind.TypeName;
						else if (parent is MemberAccessExpressionSyntax ma && ma.Name.Span == token.Span)
							kind = CodeTokenKind.PropertyName;
						else if (token.ValueText.Length > 0 && char.IsUpper(token.ValueText[0]))
							kind = CodeTokenKind.TypeName;
						else
							kind = CodeTokenKind.Plain;
						break;
					}
					default:
						if (token.IsKeyword())
							kind = CodeTokenKind.Keyword;
						else if (SyntaxFacts.IsAnyUnaryExpression(token.Kind()) || SyntaxFacts.IsBinaryExpression(token.Kind()) || token.IsKind(SyntaxKind.EqualsToken))
							kind = CodeTokenKind.Operator;
						else if (token.Span.Length == 1 && !char.IsLetterOrDigit(token.ValueText.Length > 0 ? token.ValueText[0] : ' '))
							kind = CodeTokenKind.Punctuation;
						break;
				}
				if (kind is { } k && k != CodeTokenKind.Plain)
					AddSpan(token.SpanStart, token.Span.Length, k);
			}
		}
		catch
		{
			// lexical fallback remains in use when semantic classification fails
			return null!;
		}
		return spans.Select(l => (IReadOnlyList<HighlightedSpan>)l.OrderBy(s => s.Start).ToArray()).ToArray();
	}

	private void ApplyTheme()
	{
		var palette = ThemeManager.Current;
		var count = Enum.GetValues<CodeTokenKind>().Length;
		var brushes = new IBrush[count];
		for (int i = 0; i < count; i++)
			brushes[i] = new ImmutableSolidColorBrush(palette.ColorFor((CodeTokenKind)i));
		_tokenBrushes = brushes;
		_plainBrush = new ImmutableSolidColorBrush(palette.SyntaxPlain);
		_editor.TextArea?.TextView?.Redraw();
	}

	private void OnThemeManagerChanged(object? sender, EventArgs e) => ApplyTheme();

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ThemeManager.Changed -= OnThemeManagerChanged;
		ThemeManager.Changed += OnThemeManagerChanged;
		_backgroundImageChangedHandler ??= (_, _) =>
		{
			if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
				_editor.TextArea?.TextView?.Redraw();
			else
				Avalonia.Threading.Dispatcher.UIThread.Post(() => _editor.TextArea?.TextView?.Redraw());
		};
		BackgroundImageService.Changed -= _backgroundImageChangedHandler;
		BackgroundImageService.Changed += _backgroundImageChangedHandler;
		ApplyTheme();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		ThemeManager.Changed -= OnThemeManagerChanged;
		if (_backgroundImageChangedHandler is not null)
			BackgroundImageService.Changed -= _backgroundImageChangedHandler;
		base.OnDetachedFromVisualTree(e);
	}

	private sealed class ReplExtraColorizer : DocumentColorizingTransformer
	{
		private readonly ReplEditorView _owner;

		public ReplExtraColorizer(ReplEditorView owner) => _owner = owner;

		protected override void ColorizeLine(DocumentLine line)
		{
			var doc = _owner._editor.Document;
			if (doc is null)
				return;
			string text = doc.GetText(line.Offset, line.Length);
			if (line.Length <= 0)
				return;
			bool compress = false;
			if (text.Length <= 150)
			{
				bool blank = string.IsNullOrWhiteSpace(text);
				bool nonLetter = !text.Any(char.IsLetterOrDigit);
				compress = (_owner.CompressEmptyOrWhitespaceLines && blank) ||
					(_owner.CompressNonLetterLines && nonLetter);
			}
			if (compress)
			{
				double size = Math.Max(4, _owner.FontSize * 0.72);
				ChangeLinePart(line.Offset, line.Offset + line.Length, element => element.TextRunProperties.SetFontRenderingEmSize(size));
			}
			var p = ThemeManager.Current;
			var referenceBrush = new ImmutableSolidColorBrush(p.SelectionBackground, 0.45);
			var relatedBrush = new ImmutableSolidColorBrush(p.CurrentLineBackground, 0.65);
			var braceBrush = new ImmutableSolidColorBrush(p.Accent, 0.55);
			if (_owner._braceHighlightLines is not null && _owner._braceHighlightLines.Contains(line.LineNumber) &&
				_owner._braceHighlightColumns is not null &&
				_owner._braceHighlightColumns.TryGetValue(line.LineNumber, out var braceCols))
			{
				foreach (int col in braceCols)
				{
					if (col >= 0 && col < line.Length)
						ChangeLinePart(line.Offset + col, line.Offset + col + 1, element => element.TextRunProperties.SetBackgroundBrush(braceBrush));
				}
			}
			void HighlightWord(string word, IBrush brush)
			{
				if (word.Length < 2)
					return;
				int start = 0;
				while (start <= text.Length - word.Length)
				{
					int idx = text.IndexOf(word, start, StringComparison.Ordinal);
					if (idx < 0)
						break;
					bool leftOk = idx == 0 || !(char.IsLetterOrDigit(text[idx - 1]) || text[idx - 1] == '_');
					bool rightOk = idx + word.Length >= text.Length || !(char.IsLetterOrDigit(text[idx + word.Length]) || text[idx + word.Length] == '_');
					if (leftOk && rightOk)
					{
						int s = line.Offset + idx;
						int len = word.Length;
						ChangeLinePart(s, s + len, element => element.TextRunProperties.SetBackgroundBrush(brush));
					}
					start = idx + Math.Max(1, word.Length);
				}
			}
			if (!string.IsNullOrEmpty(_owner._caretWord))
				HighlightWord(_owner._caretWord!, referenceBrush);
			if (!string.IsNullOrEmpty(_owner._relatedKeyword))
			{
				foreach (var group in RelatedKeywordGroups)
				{
					if (!group.Contains(_owner._relatedKeyword!))
						continue;
					foreach (var keyword in group)
						HighlightWord(keyword, relatedBrush);
					break;
				}
			}
		}
	}

	private sealed class ReplBackgroundRenderer : IBackgroundRenderer
	{
		public KnownLayer Layer => KnownLayer.Background;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			double w = textView.Bounds.Width;
			double h = textView.Bounds.Height;
			if (w <= 0 || h <= 0)
				return;
			try { BackgroundImageService.Draw(drawingContext, new Rect(0, 0, w, h), BackgroundImageTarget.Repl); }
			catch { }
		}
	}

	private sealed class ReplLineSeparatorRenderer : IBackgroundRenderer
	{
		private readonly ReplEditorView _view;
		private string? _cachedText;
		private HashSet<int> _separatorLines = new();

		public ReplLineSeparatorRenderer(ReplEditorView view) => _view = view;

		public KnownLayer Layer => KnownLayer.Background;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (textView.VisualLinesValid == false)
				return;
			var palette = ThemeManager.Current;
			var pen = new ImmutablePen(new ImmutableSolidColorBrush(palette.BorderLight, 0.55), 1);
			double width = textView.Bounds.Width;
			if (!(width > 0))
				return;
			if (_view.WordWrap && _view.WordWrapVisualGlyphs)
			{
				var glyphBrush = new ImmutableSolidColorBrush(palette.TextMuted, 0.8);
				var lines = textView.VisualLines;
				for (int i = 0; i + 1 < lines.Count; i++)
				{
					if (lines[i].FirstDocumentLine.LineNumber != lines[i + 1].FirstDocumentLine.LineNumber)
						continue;
					var vl = lines[i];
					double y = vl.VisualTop - textView.ScrollOffset.Y + vl.Height - 2;
					double x = width - 8;
					drawingContext.DrawLine(new ImmutablePen(glyphBrush, 1.5), new Point(x, y - 5), new Point(x, y));
					drawingContext.DrawLine(new ImmutablePen(glyphBrush, 1.5), new Point(x, y), new Point(x - 4, y - 4));
					drawingContext.DrawLine(new ImmutablePen(glyphBrush, 1.5), new Point(x, y), new Point(x + 4, y - 4));
				}
			}
			if (_view.LineSeparators)
			{
				string documentText = textView.Document?.Text ?? string.Empty;
				if (!string.Equals(_cachedText, documentText, StringComparison.Ordinal))
				{
					_cachedText = documentText;
					_separatorLines = CodeLineSeparators.Compute(documentText);
				}
				if (_separatorLines.Count > 0)
				{
					foreach (var line in textView.VisualLines)
					{
						int sourceIndex = (line.LastDocumentLine?.LineNumber ?? 0) - 1;
						if (!_separatorLines.Contains(sourceIndex))
							continue;
						double y = line.VisualTop - textView.ScrollOffset.Y + line.Height - 0.5;
						drawingContext.DrawLine(pen, new Point(0, y), new Point(width, y));
					}
				}
			}
			if (_view.ShowBlockStructure && textView.Document is { } doc)
			{
				int kind = Math.Clamp(_view.BlockStructureLineKind, 0, 4);
				var guideBrush = new ImmutableSolidColorBrush(palette.BorderLight, 0.55);
				IPen guidePen = kind == 0
					? new ImmutablePen(guideBrush, 1)
					: new Pen(guideBrush, 1, new DashStyle(new double[] { kind, kind }, 0));
				int indentSize = Math.Max(1, _view.IndentationSize > 0 ? _view.IndentationSize : _view.TabSize);
				foreach (var line in textView.VisualLines)
				{
					var dl = line.FirstDocumentLine;
					if (dl is null || dl.LineNumber > doc.LineCount)
						continue;
					string text = doc.GetText(dl.Offset, dl.Length);
					int columns = 0;
					foreach (char c in text)
					{
						if (c == ' ') columns++;
						else if (c == '\t') columns += indentSize - (columns % indentSize);
						else break;
					}
					if (columns <= 0)
						continue;
					double top = line.VisualTop - textView.ScrollOffset.Y;
					double bottom = top + line.Height;
					for (int col = indentSize; col <= columns; col += indentSize)
					{
						var pos = textView.GetVisualPosition(new TextViewPosition(dl.LineNumber, Math.Min(dl.Length + 1, col + 1)), VisualYPosition.LineMiddle);
						if (!double.IsNaN(pos.X))
							drawingContext.DrawLine(guidePen, new Point(pos.X, top), new Point(pos.X, bottom));
					}
				}
			}
		}
	}

	private sealed class ReplColorizer : DocumentColorizingTransformer
	{
		private readonly ReplEditorView _owner;

		public ReplColorizer(ReplEditorView owner) => _owner = owner;

		protected override void ColorizeLine(DocumentLine line)
		{
			int lineLength = line.Length;
			if (lineLength <= 0)
				return;
			int index = line.LineNumber - 1;
			IReadOnlyList<HighlightedSpan>? spans = null;
			var semantic = _owner._semanticSpans;
			if (semantic is not null && index >= 0 && index < semantic.Length)
				spans = semantic[index];
			if (spans is null || spans.Count == 0)
			{
				var highlighted = _owner._highlighted;
				if (index < 0 || index >= highlighted.HighlightedLines.Count)
					return;
				var highlightedLine = highlighted.HighlightedLines[index];
				if (highlightedLine is null || highlightedLine.Text.Length != lineLength)
					return;
				spans = highlightedLine.Spans;
				if (spans is null || spans.Count == 0)
					return;
			}

			int lineStart = line.Offset;
			int walked = 0;
			for (int i = 0; i < spans.Count; i++)
			{
				var span = spans[i];
				int start = Math.Clamp(span.Start, 0, lineLength);
				int end = Math.Clamp(span.Start + span.Length, start, lineLength);
				if (end <= start)
					continue;
				if (start > walked)
					ApplyPlain(lineStart + walked, lineStart + start);
				var brush = BrushFor(span.Kind);
				ChangeLinePart(lineStart + start, lineStart + end, element => element.TextRunProperties.SetForegroundBrush(brush));
				walked = end;
			}
			if (walked < lineLength)
				ApplyPlain(lineStart + walked, lineStart + lineLength);
		}

		private void ApplyPlain(int startOffset, int endOffset)
		{
			if (endOffset <= startOffset)
				return;
			var brush = _owner._plainBrush;
			ChangeLinePart(startOffset, endOffset, element => element.TextRunProperties.SetForegroundBrush(brush));
		}

		private IBrush BrushFor(CodeTokenKind kind)
		{
			int index = (int)kind;
			if (index >= 0 && index < _owner._tokenBrushes.Length && _owner._tokenBrushes[index] is { } brush)
				return brush;
			return _owner._plainBrush;
		}
	}
}
