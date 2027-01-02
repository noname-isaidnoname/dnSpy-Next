using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.Core.Text;

namespace DnSpy.App.Controls;

/// <summary>Describes a Ctrl+click navigation request from <see cref="CodeView"/>.</summary>
public sealed class CodeNavigationRequest : EventArgs
{
	public CodeNavigationRequest(int lineIndex, int columnIndex, string lineText, string? word)
	{
		LineIndex = lineIndex;
		ColumnIndex = columnIndex;
		LineText = lineText;
		Word = word;
	}

	/// <summary>0-based logical line index.</summary>
	public int LineIndex { get; }

	/// <summary>0-based logical column index.</summary>
	public int ColumnIndex { get; }

	public string LineText { get; }

	/// <summary>Identifier under the pointer, or null on whitespace/punctuation.</summary>
	public string? Word { get; }
}

/// <summary>
/// Read-only monospace code viewer with line numbers, syntax highlighting, current-line marker,
/// selection, search-match highlights and clipboard/keyboard navigation.
/// </summary>
public sealed class CodeView : UserControl
{
	private const double TopPadding = 6;
	private const double BottomPadding = 12;
	private const double TextLeftPadding = 10;
	private const double TextRightPadding = 24;
	private const double GutterLeftPadding = 12;
	private const double GutterRightPadding = 12;
	private const double GutterDividerWidth = 1;
	private const string FontFamilyList = "JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, Liberation Mono, monospace";

	public static readonly StyledProperty<HighlightedDocument?> DocumentProperty =
		AvaloniaProperty.Register<CodeView, HighlightedDocument?>(nameof(Document));

	public static readonly StyledProperty<IReadOnlyList<TextMatch>?> SearchMatchesProperty =
		AvaloniaProperty.Register<CodeView, IReadOnlyList<TextMatch>?>(nameof(SearchMatches));

	public static readonly StyledProperty<int> ActiveMatchIndexProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(ActiveMatchIndex), -1);

	public static readonly StyledProperty<int> CaretLineProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(CaretLine), 1, defaultBindingMode: BindingMode.TwoWay, coerce: (_, v) => v < 1 ? 1 : v);

	public static readonly StyledProperty<int> CaretColumnProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(CaretColumn), 1, defaultBindingMode: BindingMode.TwoWay, coerce: (_, v) => v < 1 ? 1 : v);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<CodeView, double>(nameof(FontSize), 13.5, coerce: (_, v) => double.IsFinite(v) && v >= 4 ? v : 13.5);

	public static readonly StyledProperty<bool> ShowLineNumbersProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(ShowLineNumbers), true);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<CodeView, string>(nameof(EditorFontFamily), FontFamilyList);

	public static readonly StyledProperty<int> TabSizeProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(TabSize), 4, coerce: (_, v) => Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<bool> HighlightCurrentLineProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(HighlightCurrentLine), true);

	public static readonly StyledProperty<bool> BraceMatchingEnabledProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(BraceMatchingEnabled), true);

	public static readonly StyledProperty<double> ZoomLevelProperty =
		AvaloniaProperty.Register<CodeView, double>(nameof(ZoomLevel), 100d, coerce: (_, v) => double.IsFinite(v) ? Math.Clamp(v, MinZoomLevel, MaxZoomLevel) : 100d);

	public static readonly StyledProperty<bool> WordWrapProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(WordWrap), true, defaultBindingMode: BindingMode.TwoWay);

	public static readonly StyledProperty<bool> MouseWheelZoomEnabledProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(MouseWheelZoomEnabled), true);

	public static readonly StyledProperty<IReadOnlyList<CodeGlyphMarker>?> GlyphMarkersProperty =
		AvaloniaProperty.Register<CodeView, IReadOnlyList<CodeGlyphMarker>?>(nameof(GlyphMarkers));

	public static readonly StyledProperty<int?> CurrentStatementLineProperty =
		AvaloniaProperty.Register<CodeView, int?>(nameof(CurrentStatementLine));

	public static readonly StyledProperty<bool> CopyBlankLineIfNoSelectionProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(CopyBlankLineIfNoSelection), true);

	public static readonly StyledProperty<bool> HighlightReferencesProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(HighlightReferences), true);

	public static readonly StyledProperty<bool> HighlightRelatedKeywordsProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(HighlightRelatedKeywords), true);

	public static readonly StyledProperty<bool> ShowIndentGuidesProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(ShowIndentGuides), true);

	public static readonly StyledProperty<bool> ShowBlockStructureLinesProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(ShowBlockStructureLines), true);

	public static readonly StyledProperty<bool> CompressBlankLinesProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(CompressBlankLines), true);

	public static readonly StyledProperty<bool> CompressLinesWithoutAlphanumericProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(CompressLinesWithoutAlphanumeric), true);

	public static readonly StyledProperty<bool> LineSeparatorsProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(LineSeparators), false);

	public static readonly StyledProperty<int> BlockStructureLineKindProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(BlockStructureLineKind), 0, coerce: (_, v) => Math.Clamp(v, 0, 4));

	public static readonly StyledProperty<bool> SelectionMarginProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(SelectionMargin), true);

	public static readonly StyledProperty<bool> GlyphMarginProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(GlyphMargin), true);

	public static readonly StyledProperty<bool> MinimumLineSpacingProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(MinimumLineSpacing), false);

	public static readonly StyledProperty<int> HorizontalScrollBarVisibilityProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(HorizontalScrollBarVisibility), 0, coerce: (_, v) => Math.Clamp(v, 0, 3));

	public static readonly StyledProperty<int> VerticalScrollBarVisibilityProperty =
		AvaloniaProperty.Register<CodeView, int>(nameof(VerticalScrollBarVisibility), 0, coerce: (_, v) => Math.Clamp(v, 0, 3));

	public static readonly StyledProperty<bool> WordWrapVisualGlyphsProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(WordWrapVisualGlyphs), true);

	public static readonly StyledProperty<bool> DisplayUrlsAsHyperlinksProperty =
		AvaloniaProperty.Register<CodeView, bool>(nameof(DisplayUrlsAsHyperlinks), true);

	public static readonly StyledProperty<IReadOnlyList<SemanticTokenSpan>?> SemanticTokensProperty =
		AvaloniaProperty.Register<CodeView, IReadOnlyList<SemanticTokenSpan>?>(nameof(SemanticTokens));

	public const double MinZoomLevel = 20;
	public const double MaxZoomLevel = 400;

	// Zoom steps mirror baseline dnSpy's ZoomSelector (GPLv3, dnSpyEx).
	private static readonly double[] ZoomLevels = {
		MinZoomLevel, 22, 24, 26, 29, 32, 35, 39, 42, 47, 50, 56, 62, 70, 75, 83, 91, 100,
		110, 125, 140, 150, 175, 200, 225, 250, 275, 300, 350, MaxZoomLevel,
	};

	/// <summary>Standard zoom presets (20..400) matching the baseline zoom selector.</summary>
	public static IReadOnlyList<double> ZoomPresets => ZoomLevels;

	private readonly ScrollViewer _scrollViewer;
	private readonly CodeSurface _surface;
	private readonly DispatcherTimer _hoverTimer;
	private readonly DispatcherTimer _autoScrollTimer;
	private Popup? _tooltipPopup;
	private Border? _tooltipBorder;
	private TextBlock? _tooltipHeaderText;
	private TextBlock? _tooltipKindText;
	private TextBlock? _tooltipFullNameText;
	private TextBlock? _tooltipTokenText;
	private TextBlock? _tooltipDeclarationText;
	private TextBlock? _tooltipDocumentationText;
	private TextBlock? _tooltipHintText;
	private SymbolTooltipInfo? _activeTooltip;
	private HoverTarget? _activeTooltipTarget;
	private (int Line, int Column, Point Position)? _pendingHover;

	private readonly record struct HoverTarget(int Line, int Start, int End, bool IsUrl);
	private BraceMatcher? _braceMatcher;
	private IReadOnlyList<BracePairMatch>? _blockStructurePairs;
	private readonly Dictionary<CodeGlyphKind, IImage?> _glyphImageCache = new();
	private IImage? _currentStatementImage;
	private Popup? _glyphTooltipPopup;
	private Border? _glyphTooltipBorder;
	private TextBlock? _glyphTooltipText;
	private readonly List<Button> _glyphPopupButtons = new();
	private bool _pointerInGlyphPopup;
	private DispatcherTimer? _glyphHoverTimer;
	private DispatcherTimer? _glyphTooltipHideTimer;
	private int? _pendingGlyphHoverLine;
	private int? _hoveredGlyphLine;
	private int? _activeGlyphPopupLine;
	private string? _activeGlyphTooltipText;

	// Font / layout metrics.
	private FontFamily _fontFamily = new(FontFamilyList);
	private Typeface _typeface;
	private double _fontSize = 13.5;
	private double _charWidth = 8;
	private double _lineHeight = 20;
	private double _textTopOffset = 2;
	private double _referenceTextHeight = 16;
	private double _gutterWidth;
	private int _gutterDigits = 3;
	private double _textStartX;
	private int _maxVisualColumns;
	private double _glyphMarginWidth;

	// Theme brushes / pens.
	private ImmutableSolidColorBrush _codeBgBrush = new(Colors.Black);
	private ImmutableSolidColorBrush _gutterBgBrush = new(Colors.Black);
	private ImmutableSolidColorBrush _gutterForegroundBrush = new(Colors.Gray);
	private ImmutableSolidColorBrush _currentLineNumberBrush = new(Colors.White);
	private ImmutableSolidColorBrush _currentLineBrush = new(Colors.Transparent);
	private ImmutableSolidColorBrush _currentStatementBrush = new(Colors.Transparent);
	private ImmutableSolidColorBrush _selectionBrush = new(Colors.Transparent);
	private ImmutableSolidColorBrush _searchMatchBrush = new(Colors.Transparent);
	private ImmutableSolidColorBrush _activeSearchMatchBrush = new(Colors.Transparent);
	private ImmutableSolidColorBrush _caretBrush = new(Colors.White);
	private ImmutableSolidColorBrush _caretDimBrush = new(Colors.Gray);
	private ImmutableSolidColorBrush _braceMatchBrush = new(Colors.Transparent);
	private ImmutablePen _braceMatchPen = new(new ImmutableSolidColorBrush(Colors.DodgerBlue), 1);
	private ImmutableSolidColorBrush _breakpointRedBrush = new(Color.Parse("#E51400"));
	private ImmutableSolidColorBrush _bookmarkBrush = new(Color.Parse("#2D9CDB"));
	private ImmutableSolidColorBrush _warningBrush = new(Colors.Goldenrod);
	private ImmutableSolidColorBrush _errorBrush = new(Colors.Red);
	private ImmutableSolidColorBrush _mutedBrush = new(Colors.Gray);
	private ImmutableSolidColorBrush _tooltipBackgroundBrush = new(Colors.Black);
	private ImmutableSolidColorBrush _tooltipBorderBrush = new(Colors.Gray);
	private ImmutableSolidColorBrush _tooltipPrimaryBrush = new(Colors.White);
	private ImmutableSolidColorBrush _tooltipSecondaryBrush = new(Colors.LightGray);
	private ImmutableSolidColorBrush _tooltipAccentBrush = new(Colors.DodgerBlue);
	private ImmutablePen _dividerPen = new(new ImmutableSolidColorBrush(Colors.Gray), 1);
	private ImmutablePen _accentPen = new(new ImmutableSolidColorBrush(Colors.DodgerBlue), 1);
	private ImmutablePen _indentGuidePen = new(new ImmutableSolidColorBrush(Colors.Gray, 0.25), 1);
	private ImmutablePen _blockStructurePen = new(new ImmutableSolidColorBrush(Colors.Gray, 0.45), 1);
	private ImmutableSolidColorBrush _referenceHighlightBrush = new(Colors.DodgerBlue, 0.18);
	private ImmutableSolidColorBrush _relatedKeywordBrush = new(Colors.Goldenrod, 0.22);
	private ImmutableSolidColorBrush _lineSeparatorBrush = new(Colors.Gray, 0.35);
	private ImmutablePen _urlPen = new(new ImmutableSolidColorBrush(Colors.DodgerBlue), 1);
	private int _blockStructureKind;
	private bool _boxSelection;
	private bool _pointerDownOnText;
	private int _pointerDownLine;
	private int _pointerDownColumn;
	private bool _pointerDownMoved;
	private int _pointerClickCount;
	private double _selectionMarginWidth;
	private readonly Dictionary<int, IReadOnlyList<UriSpan>> _uriCache = new();
	private readonly Dictionary<int, IReadOnlyList<HighlightedSpan>> _semanticLineCache = new();
	private HighlightedDocument? _lineSeparatorsDocument;
	private HashSet<int> _lineSeparatorLines = new();
	private Dictionary<int, List<SemanticTokenSpan>>? _semanticByLine;
	private IReadOnlyList<(int Line, int Start, int Length, bool Related)>? _semanticReferenceCache;
	private string? _semanticReferenceKey;

	private IBrush[] _tokenBrushes = Array.Empty<IBrush>();
	private IBrush _plainBrush = new ImmutableSolidColorBrush(Colors.White);

	// Selection/caret state (all 0-based logical indexes).
	private int _anchorLine;
	private int _anchorColumn;
	private int _focusLine;
	private int _focusColumn;
	private int _desiredVisColumn = -1;
	private bool _syncingCaretProps;

	// Mouse interaction state.
	private enum DragMode
	{
		None,
		Text,
		Gutter,
	}

	private DragMode _dragMode;
	private int _gutterAnchorLine;
	private Point _autoScrollViewportPoint;
	private bool _autoScrollPointValid;
	private Cursor? _handCursor;
	private Cursor? _ibeamCursor;
	private bool _navigationCursorActive;

	// Search match index: line -> spans touching that line.
	private readonly struct MatchSpan
	{
		public MatchSpan(int startLine, int startCol, int endLine, int endCol, int index)
		{
			StartLine = startLine;
			StartCol = startCol;
			EndLine = endLine;
			EndCol = endCol;
			Index = index;
		}

		public int StartLine { get; }
		public int StartCol { get; }
		public int EndLine { get; }
		public int EndCol { get; }
		public int Index { get; }
	}

	private readonly Dictionary<int, List<MatchSpan>> _matchesByLine = new();

	// Per-line run cache (cleared when document, theme or font changes).
	private sealed class CachedLine
	{
		public readonly List<CachedRun> Runs = new();
	}

	private readonly struct CachedRun
	{
		public CachedRun(double x, FormattedText text)
		{
			X = x;
			Text = text;
		}

		public double X { get; }
		public FormattedText Text { get; }
	}

	private readonly Dictionary<int, CachedLine> _lineCache = new();
	private readonly Dictionary<string, List<(int Line, int Start, int Length, bool Related)>> _referenceCache = new(StringComparer.Ordinal);
	private string? _activeReferenceWord;
	private bool _activeReferenceIsRelated;
	private readonly Dictionary<(string Text, CodeTokenKind Kind), FormattedText> _textCache = new();
	private readonly Dictionary<(string Text, bool Current), FormattedText> _gutterTextCache = new();
	private readonly List<Rect> _activeMatchRects = new();

	private (int Line, int? Column, bool Center)? _pendingScroll;
	private double _pendingVerticalOffset = -1;
	private WrapLayout? _wrapLayout;
	private int _focusVisualRowHint = -1;
	private HighlightedDocument? _currentDocument;
	private bool _resetViewOnNextDocumentChange = true;
	private int _contextLine;
	private int _contextColumn;
	private bool _hasContextPosition;

	private sealed class WrapRow
	{
		public int Line;
		public int StartCol;
		public int EndCol;
		public int StartVis;
		public int EndVis;
		public int Indent;
		public bool IsFirst;
		public bool IsCompressed;
	}

	private sealed class WrapLayout
	{
		public static readonly WrapLayout Empty = new();
		public double LayoutWidth;
		public bool WordWrap;
		public bool CompressBlankLines;
		public bool CompressLinesWithoutAlphanumeric;
		public int MaxCols;
		public int LineCount;
		public List<WrapRow> Rows = new();
		public int[] LineFirstRow = Array.Empty<int>();
		public int[] LineRowCount = Array.Empty<int>();
		// Prefix sums of row heights in line-height units (index i = top of row i; last = total).
		public double[] RowTopScales = Array.Empty<double>();
	}

	public CodeView()
	{
		Focusable = true;
		IsTabStop = true;
		ClipToBounds = true;

		_typeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);

		_scrollViewer = new ScrollViewer
		{
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Stretch,
			Padding = default,
			Focusable = false,
			IsTabStop = false,
		};

		_surface = new CodeSurface(this);
		_scrollViewer.Content = _surface;
		_scrollViewer.ScrollChanged += OnScrollViewerScrollChanged;
		_scrollViewer.SizeChanged += (_, _) => OnViewportSizeChanged();
		_scrollViewer.AddHandler(PointerWheelChangedEvent, OnScrollViewerPointerWheelChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
		_scrollViewer.HorizontalScrollBarVisibility = WordWrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;

		_surface.PointerPressed += OnSurfacePointerPressed;
		_surface.PointerMoved += OnSurfacePointerMoved;
		_surface.PointerReleased += OnSurfacePointerReleased;
		_surface.PointerCaptureLost += OnSurfacePointerCaptureLost;
		_surface.PointerExited += OnSurfacePointerExited;
		AddHandler(PointerPressedEvent, OnPointerPressedTunnelForContext, RoutingStrategies.Tunnel, handledEventsToo: true);

		_hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
		_hoverTimer.Tick += OnHoverTimerTick;

		_autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
		_autoScrollTimer.Tick += OnAutoScrollTimerTick;

		_tooltipPopup = BuildTooltipPopup();

		_glyphHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
		_glyphHoverTimer.Tick += OnGlyphHoverTimerTick;
		_glyphTooltipHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
		_glyphTooltipHideTimer.Tick += (_, _) =>
		{
			_glyphTooltipHideTimer?.Stop();
			if (!_pointerInGlyphPopup)
				HideGlyphTooltip();
		};
		_glyphTooltipPopup = BuildGlyphTooltipPopup();

		GotFocus += (_, _) => _surface.InvalidateVisual();
		LostFocus += (_, _) => _surface.InvalidateVisual();

		Content = _scrollViewer;

		ApplyTheme();
		_blockStructureKind = BlockStructureLineKind;
		RecomputeFontMetrics();
		RecomputeGeometry();
		ApplyScrollBarVisibility();
	}

	private void ApplyScrollBarVisibility()
	{
		if (_scrollViewer is null)
			return;
		ScrollBarVisibility Map(int value) => value switch
		{
			1 => ScrollBarVisibility.Visible,
			2 => ScrollBarVisibility.Hidden,
			3 => ScrollBarVisibility.Disabled,
			_ => ScrollBarVisibility.Auto,
		};
		_scrollViewer.VerticalScrollBarVisibility = Map(VerticalScrollBarVisibility);
		_scrollViewer.HorizontalScrollBarVisibility = WordWrap
			? ScrollBarVisibility.Disabled
			: Map(HorizontalScrollBarVisibility);
	}

	private Popup BuildTooltipPopup()
	{
		_tooltipHeaderText = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		_tooltipKindText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		_tooltipFullNameText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		_tooltipTokenText = new TextBlock { FontSize = 11.5 };
		_tooltipDeclarationText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		_tooltipDocumentationText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		_tooltipHintText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
		var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2 };
		panel.Children.Add(_tooltipHeaderText);
		panel.Children.Add(_tooltipKindText);
		panel.Children.Add(_tooltipFullNameText);
		panel.Children.Add(_tooltipTokenText);
		panel.Children.Add(_tooltipDeclarationText);
		panel.Children.Add(_tooltipDocumentationText);
		panel.Children.Add(_tooltipHintText);
		_tooltipBorder = new Border {
			Background = _tooltipBackgroundBrush,
			BorderBrush = _tooltipBorderBrush,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(2),
			Padding = new Thickness(8, 5),
			Child = panel,
			MaxWidth = 560,
		};
		var popup = new Popup {
			Child = _tooltipBorder,
			PlacementTarget = _surface,
			Placement = PlacementMode.Pointer,
			HorizontalOffset = 12,
			VerticalOffset = 18,
			IsLightDismissEnabled = false,
			Focusable = false,
			IsHitTestVisible = false,
		};
		popup.Closed += (_, _) => { _activeTooltip = null; _activeTooltipTarget = null; };
		return popup;
	}

	private Popup BuildGlyphTooltipPopup()
	{
		_glyphTooltipText = new TextBlock
		{
			FontSize = 11.5,
			TextWrapping = TextWrapping.Wrap,
			MaxWidth = 420,
		};
		var buttons = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 4,
			Margin = new Thickness(0, 6, 0, 0),
		};
		void AddButton(string header, CodeGlyphAction action)
		{
			var button = new Button
			{
				Content = header,
				FontSize = 11,
				Padding = new Thickness(6, 2),
				MinHeight = 22,
			};
			button.Click += (_, _) => InvokeGlyphPopupAction(action);
			buttons.Children.Add(button);
			_glyphPopupButtons.Add(button);
		}
		AddButton(Localization.T("Delete"), CodeGlyphAction.Delete);
		AddButton(Localization.T("Enable"), CodeGlyphAction.Enable);
		AddButton(Localization.T("Disable"), CodeGlyphAction.Disable);
		AddButton(Localization.T("Edit Settings"), CodeGlyphAction.EditSettings);
		AddButton(Localization.T("Tracepoint"), CodeGlyphAction.Tracepoint);
		var content = new StackPanel();
		content.Children.Add(_glyphTooltipText);
		content.Children.Add(buttons);
		_glyphTooltipBorder = new Border
		{
			Background = _tooltipBackgroundBrush,
			BorderBrush = _tooltipBorderBrush,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(2),
			Padding = new Thickness(8, 5),
			Child = content,
			MaxWidth = 440,
		};
		_glyphTooltipBorder.PointerEntered += (_, _) =>
		{
			_pointerInGlyphPopup = true;
			_glyphTooltipHideTimer?.Stop();
		};
		_glyphTooltipBorder.PointerExited += (_, _) =>
		{
			_pointerInGlyphPopup = false;
			if (_glyphTooltipPopup is { IsOpen: true })
				_glyphTooltipHideTimer?.Start();
		};
		var popup = new Popup
		{
			Child = _glyphTooltipBorder,
			PlacementTarget = _surface,
			Placement = PlacementMode.Pointer,
			HorizontalOffset = 14,
			VerticalOffset = 12,
			IsLightDismissEnabled = false,
			Focusable = false,
			IsHitTestVisible = true,
		};
		popup.Closed += (_, _) =>
		{
			_activeGlyphTooltipText = null;
			_activeGlyphPopupLine = null;
			_pointerInGlyphPopup = false;
			_glyphTooltipHideTimer?.Stop();
		};
		return popup;
	}

	/// <summary>The glyph hover popup (tooltip + action buttons).</summary>
	public Popup? GlyphTooltipPopup => _glyphTooltipPopup;

	/// <summary>True while the glyph hover popup is open.</summary>
	public bool IsGlyphTooltipOpen => _glyphTooltipPopup?.IsOpen == true;

	/// <summary>Buttons shown in the glyph hover popup (Delete/Enable/Disable/Edit Settings/Tracepoint).</summary>
	public IReadOnlyList<Button> GlyphPopupButtons => _glyphPopupButtons;

	/// <summary>Raised when a glyph hover popup action button is clicked.</summary>
	public event EventHandler<CodeGlyphActionEventArgs>? GlyphActionRequested;

	private void InvokeGlyphPopupAction(CodeGlyphAction action)
	{
		int? line = _activeGlyphPopupLine ?? _hoveredGlyphLine;
		if (line is null)
			return;
		var marker = GetGlyphMarkerAtLine(line.Value);
		GlyphActionRequested?.Invoke(this, new CodeGlyphActionEventArgs(line.Value, marker, action));
		HideGlyphTooltip();
	}

	// ---------------------------------------------------------------------
	// Public properties
	// ---------------------------------------------------------------------

	public HighlightedDocument? Document
	{
		get => GetValue(DocumentProperty);
		set => SetValue(DocumentProperty, value);
	}

	public IReadOnlyList<TextMatch>? SearchMatches
	{
		get => GetValue(SearchMatchesProperty);
		set => SetValue(SearchMatchesProperty, value);
	}

	public int ActiveMatchIndex
	{
		get => GetValue(ActiveMatchIndexProperty);
		set => SetValue(ActiveMatchIndexProperty, value);
	}

	/// <summary>1-based caret line (the active end of the selection).</summary>
	public int CaretLine
	{
		get => GetValue(CaretLineProperty);
		set => SetValue(CaretLineProperty, value);
	}

	/// <summary>1-based logical caret column (the active end of the selection).</summary>
	public int CaretColumn
	{
		get => GetValue(CaretColumnProperty);
		set => SetValue(CaretColumnProperty, value);
	}

	public new double FontSize
	{
		get => GetValue(FontSizeProperty);
		set => SetValue(FontSizeProperty, value);
	}

	public bool ShowLineNumbers
	{
		get => GetValue(ShowLineNumbersProperty);
		set => SetValue(ShowLineNumbersProperty, value);
	}

	/// <summary>Editor font family list (comma-separated fallbacks) applied to code text.</summary>
	public string EditorFontFamily
	{
		get => GetValue(EditorFontFamilyProperty);
		set => SetValue(EditorFontFamilyProperty, value);
	}

	/// <summary>Number of columns a tab character advances (1..16).</summary>
	public int TabSize
	{
		get => GetValue(TabSizeProperty);
		set => SetValue(TabSizeProperty, value);
	}

	/// <summary>Highlights the caret line with the current-line background (default on).</summary>
	public bool HighlightCurrentLine
	{
		get => GetValue(HighlightCurrentLineProperty);
		set => SetValue(HighlightCurrentLineProperty, value);
	}

	/// <summary>Highlights and jumps between matching <c>{}</c>, <c>[]</c> and <c>()</c> pairs (default on).</summary>
	public bool BraceMatchingEnabled
	{
		get => GetValue(BraceMatchingEnabledProperty);
		set => SetValue(BraceMatchingEnabledProperty, value);
	}

	/// <summary>
	/// Zoom percentage (100 = 100%, clamped to 20..400). Effective font size is
	/// <see cref="FontSize"/> multiplied by this value.
	/// </summary>
	public double ZoomLevel
	{
		get => GetValue(ZoomLevelProperty);
		set => SetValue(ZoomLevelProperty, value);
	}

	/// <summary>Wraps long logical lines at the viewport width (default on, baseline behavior).</summary>
	public bool WordWrap
	{
		get => GetValue(WordWrapProperty);
		set => SetValue(WordWrapProperty, value);
	}

	/// <summary>When true, Ctrl+mouse wheel zooms the view instead of scrolling (default on).</summary>
	public bool MouseWheelZoomEnabled
	{
		get => GetValue(MouseWheelZoomEnabledProperty);
		set => SetValue(MouseWheelZoomEnabledProperty, value);
	}

	/// <summary>Breakpoint/tracepoint glyphs rendered in the left glyph margin (1-based logical lines).</summary>
	public IReadOnlyList<CodeGlyphMarker>? GlyphMarkers
	{
		get => GetValue(GlyphMarkersProperty);
		set => SetValue(GlyphMarkersProperty, value);
	}

	/// <summary>1-based logical line of the current debugger statement/instruction pointer, or null.</summary>
	public int? CurrentStatementLine
	{
		get => GetValue(CurrentStatementLineProperty);
		set => SetValue(CurrentStatementLineProperty, value);
	}

	/// <summary>
	/// When true, Ctrl+C with no selection copies the current line (baseline
	/// CutOrCopyBlankLineIfNoSelection behavior). When false, whitespace-only lines are not copied.
	/// </summary>
	public bool CopyBlankLineIfNoSelection
	{
		get => GetValue(CopyBlankLineIfNoSelectionProperty);
		set => SetValue(CopyBlankLineIfNoSelectionProperty, value);
	}

	/// <summary>Baseline option name alias for <see cref="CopyBlankLineIfNoSelection"/>.</summary>
	public bool CutOrCopyBlankLineIfNoSelection
	{
		get => CopyBlankLineIfNoSelection;
		set => CopyBlankLineIfNoSelection = value;
	}

	/// <summary>Highlights other occurrences of the identifier at the caret (default on).</summary>
	public bool HighlightReferences
	{
		get => GetValue(HighlightReferencesProperty);
		set => SetValue(HighlightReferencesProperty, value);
	}

	/// <summary>Highlights related control-flow keywords at the caret (default on).</summary>
	public bool HighlightRelatedKeywords
	{
		get => GetValue(HighlightRelatedKeywordsProperty);
		set => SetValue(HighlightRelatedKeywordsProperty, value);
	}

	/// <summary>Draws vertical indentation guides (default on).</summary>
	public bool ShowIndentGuides
	{
		get => GetValue(ShowIndentGuidesProperty);
		set => SetValue(ShowIndentGuidesProperty, value);
	}

	/// <summary>Draws vertical block structure guides between matching brace pairs (default on).</summary>
	public bool ShowBlockStructureLines
	{
		get => GetValue(ShowBlockStructureLinesProperty);
		set => SetValue(ShowBlockStructureLinesProperty, value);
	}

	/// <summary>Hides blank/whitespace-only lines in the visual row layout (baseline default on).</summary>
	public bool CompressBlankLines
	{
		get => GetValue(CompressBlankLinesProperty);
		set => SetValue(CompressBlankLinesProperty, value);
	}

	/// <summary>
	/// Hides lines containing no alphanumeric characters (including blank/whitespace-only
	/// lines) in the visual row layout (baseline default on).
	/// </summary>
	public bool CompressLinesWithoutAlphanumeric
	{
		get => GetValue(CompressLinesWithoutAlphanumericProperty);
		set => SetValue(CompressLinesWithoutAlphanumericProperty, value);
	}

	/// <summary>Draws horizontal separators between visual rows (baseline default on via settings).</summary>
	public bool LineSeparators
	{
		get => GetValue(LineSeparatorsProperty);
		set => SetValue(LineSeparatorsProperty, value);
	}

	/// <summary>0 = Solid, 1..4 = Dashed_1_1 .. Dashed_4_4 block structure line styles.</summary>
	public int BlockStructureLineKind
	{
		get => GetValue(BlockStructureLineKindProperty);
		set => SetValue(BlockStructureLineKindProperty, value);
	}

	/// <summary>Reserves a clickable selection margin band next to the line numbers.</summary>
	public bool SelectionMargin
	{
		get => GetValue(SelectionMarginProperty);
		set => SetValue(SelectionMarginProperty, value);
	}

	/// <summary>Reserves and draws the left glyph margin (breakpoints/bookmarks/current statement).</summary>
	public bool GlyphMargin
	{
		get => GetValue(GlyphMarginProperty);
		set => SetValue(GlyphMarginProperty, value);
	}

	/// <summary>Removes extra vertical pixels from rows (baseline MinimumLineSpacing option).</summary>
	public bool MinimumLineSpacing
	{
		get => GetValue(MinimumLineSpacingProperty);
		set => SetValue(MinimumLineSpacingProperty, value);
	}

	/// <summary>0 = Auto, 1 = Visible, 2 = Hidden, 3 = Disabled.</summary>
	public int HorizontalScrollBarVisibility
	{
		get => GetValue(HorizontalScrollBarVisibilityProperty);
		set => SetValue(HorizontalScrollBarVisibilityProperty, value);
	}

	/// <summary>0 = Auto, 1 = Visible, 2 = Hidden, 3 = Disabled.</summary>
	public int VerticalScrollBarVisibility
	{
		get => GetValue(VerticalScrollBarVisibilityProperty);
		set => SetValue(VerticalScrollBarVisibilityProperty, value);
	}

	/// <summary>Draws the wrap glyph at the end of wrapped visual rows (baseline WordWrapVisualGlyphs).</summary>
	public bool WordWrapVisualGlyphs
	{
		get => GetValue(WordWrapVisualGlyphsProperty);
		set => SetValue(WordWrapVisualGlyphsProperty, value);
	}

	/// <summary>Underlines URLs and allows Ctrl+click to open them (baseline DisplayUrlsAsHyperlinks).</summary>
	public bool DisplayUrlsAsHyperlinks
	{
		get => GetValue(DisplayUrlsAsHyperlinksProperty);
		set => SetValue(DisplayUrlsAsHyperlinksProperty, value);
	}

	/// <summary>Semantic token classification overlaying the lexical highlighter's spans.</summary>
	public IReadOnlyList<SemanticTokenSpan>? SemanticTokens
	{
		get => GetValue(SemanticTokensProperty);
		set => SetValue(SemanticTokensProperty, value);
	}

	/// <summary>Optional semantic reference-highlight provider; null keeps lexical matching.</summary>
	public Func<int, int, IReadOnlyList<ReferenceHighlightSpan>?>? ReferenceHighlightProvider { get; set; }

	/// <summary>Tooltip text currently shown for a hovered glyph margin marker, or null.</summary>
	public string? ActiveGlyphTooltipText => _activeGlyphTooltipText;

	/// <summary>1-based line whose glyph is currently hovered (or null).</summary>
	public int? HoveredGlyphLine => _hoveredGlyphLine;

	/// <summary>True when the right-click context position is inside the glyph margin.</summary>
	public bool ContextInGlyphMargin { get; private set; }

	/// <summary>Raises <see cref="GlyphMarginClicked"/> when the user clicks the glyph margin.</summary>
	public event EventHandler<CodeGlyphClickEventArgs>? GlyphMarginClicked;

	/// <summary>Raises <see cref="GlyphMarginDoubleClicked"/> when the user double-clicks the glyph margin.</summary>
	public event EventHandler<CodeGlyphClickEventArgs>? GlyphMarginDoubleClicked;

	/// <summary>The cursor line/column of the last right-click, or the caret when there is none.</summary>
	public (int Line, int Column) ContextPosition => _hasContextPosition
		? (_contextLine, _contextColumn)
		: (_focusLine, _focusColumn);

	/// <summary>True after a right-click recorded a <see cref="ContextPosition"/>.</summary>
	public bool HasContextPosition => _hasContextPosition;

	/// <summary>Word/identifier at the caret, or null on whitespace/punctuation.</summary>
	public string? WordAtCaret => GetWordAt(GetLineText(_focusLine), _focusColumn);

	/// <summary>Current vertical scroll offset in pixels.</summary>
	public double VerticalOffset => _scrollViewer?.Offset.Y ?? 0;

	/// <summary>Restores a previously saved vertical scroll offset once the viewer has layout.</summary>
	public void RestoreVerticalOffset(double offset)
	{
		if (offset < 0 || double.IsNaN(offset) || double.IsInfinity(offset))
			offset = 0;
		if (_scrollViewer is not null && _scrollViewer.Extent.Height > 0 && EffectiveViewportHeight() > 0) {
			_pendingVerticalOffset = -1;
			_scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, Math.Clamp(offset, 0, Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height)));
		}
		else {
			_pendingVerticalOffset = offset;
		}
	}

	/// <summary>Total number of visual rows (visible logical lines or wrapped rows).</summary>
	public int VisualRowCount
	{
		get
		{
			if (LineCount <= 0)
				return 0;
			return EnsureWrapLayout().Rows.Count;
		}
	}

	/// <summary>
	/// Number of visual rows a logical line occupies (0 when the line is hidden by
	/// <see cref="CompressBlankLines"/>/<see cref="CompressLinesWithoutAlphanumeric"/>).
	/// </summary>
	public int GetVisualRowCountForLine(int lineIndex)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return 0;
		lineIndex = Math.Clamp(lineIndex, 0, lineCount - 1);
		var layout = EnsureWrapLayout();
		return lineIndex < layout.LineRowCount.Length ? layout.LineRowCount[lineIndex] : 0;
	}

	/// <summary>Logical start position of a visual row.</summary>
	public (int Line, int Column) GetVisualRowStart(int visualRowIndex)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return (0, 0);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return (0, 0);
		var row = layout.Rows[Math.Clamp(visualRowIndex, 0, layout.Rows.Count - 1)];
		return (row.Line, row.StartCol);
	}

	/// <summary>Logical end position of a visual row.</summary>
	public (int Line, int Column) GetVisualRowEnd(int visualRowIndex)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return (0, 0);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return (0, 0);
		var row = layout.Rows[Math.Clamp(visualRowIndex, 0, layout.Rows.Count - 1)];
		return (row.Line, row.EndCol);
	}

	/// <summary>
	/// Visual row index containing a 0-based logical line/column. Hidden lines map to the
	/// nearest following visible row (or the last row when hidden at the end of the document).
	/// </summary>
	public int GetVisualRowIndex(int lineIndex, int columnIndex)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return 0;
		lineIndex = Math.Clamp(lineIndex, 0, lineCount - 1);
		return GetRowOfPosition(lineIndex, Math.Clamp(columnIndex, 0, GetLineLength(lineIndex)), preferNextAtBoundary: true);
	}

	/// <summary>Toggles word wrap on/off.</summary>
	public void ToggleWordWrap() => WordWrap = !WordWrap;

	/// <summary>
	/// Returns the point (relative to this CodeView's viewport) at the center of a 0-based logical
	/// position, accounting for word wrap and scroll offset. Useful for hit-testing tests and host
	/// pointer placement.
	/// </summary>
	public Point GetPointForPosition(int lineIndex, int columnIndex)
	{
		if (LineCount <= 0)
			return default;
		lineIndex = Math.Clamp(lineIndex, 0, LineCount - 1);
		columnIndex = Math.Clamp(columnIndex, 0, GetLineLength(lineIndex));
		double x;
		double y;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return default;
		int rowIndex = Math.Clamp(GetRowOfPosition(lineIndex, columnIndex, preferNextAtBoundary: true), 0, layout.Rows.Count - 1);
		var row = layout.Rows[rowIndex];
		if (row.Line != lineIndex)
			columnIndex = 0;
		x = XForRowColumn(row, columnIndex);
		y = GetRowTop(layout, rowIndex) + GetRowHeight(layout, rowIndex) / 2;
		return new Point(x - _scrollViewer.Offset.X, y - _scrollViewer.Offset.Y);
	}

	/// <summary>Returns the glyph marker at a 1-based logical line, or null.</summary>
	public CodeGlyphMarker? GetGlyphMarkerAtLine(int line1Based)
	{
		var markers = GlyphMarkers;
		if (markers is null || markers.Count == 0 || line1Based <= 0)
			return null;
		CodeGlyphMarker? found = null;
		for (int i = 0; i < markers.Count; i++)
		{
			if (markers[i].Line == line1Based)
				found = markers[i];
		}
		return found;
	}

	/// <summary>Returns every glyph marker at a 1-based logical line (breakpoint and bookmark can share a line).</summary>
	public IReadOnlyList<CodeGlyphMarker> GetGlyphMarkersAtLine(int line1Based)
	{
		var markers = GlyphMarkers;
		if (markers is null || markers.Count == 0 || line1Based <= 0)
			return Array.Empty<CodeGlyphMarker>();
		var result = new List<CodeGlyphMarker>(2);
		for (int i = 0; i < markers.Count; i++)
		{
			if (markers[i].Line == line1Based)
				result.Add(markers[i]);
		}
		return result;
	}

	/// <summary>Immediately shows the glyph tooltip for a 1-based line (used by hover and tests).</summary>
	public bool TryShowGlyphTooltip(int line1Based)
	{
		var marker = GetGlyphMarkerAtLine(line1Based);
		if (marker is null || string.IsNullOrWhiteSpace(marker.ToolTip))
			return false;
		CancelHover();
		HideSymbolTooltip();
		ShowGlyphTooltip(marker);
		return true;
	}

	/// <summary>Closes the glyph margin tooltip, if open.</summary>
	public void HideGlyphTooltip()
	{
		CancelGlyphHover();
		_glyphTooltipHideTimer?.Stop();
		if (_glyphTooltipPopup is { IsOpen: true })
			_glyphTooltipPopup.IsOpen = false;
		_activeGlyphTooltipText = null;
		_activeGlyphPopupLine = null;
	}

	/// <summary>Returns the glyph margin width in pixels for the current zoom/font.</summary>
	public double GlyphMarginWidth => _glyphMarginWidth;

	/// <summary>Returns a point inside the glyph margin for a 1-based logical line (useful for tests/hit testing).</summary>
	public Point GetGlyphMarginPoint(int line1Based)
	{
		if (LineCount <= 0 || line1Based <= 0)
			return default;
		int line = Math.Clamp(line1Based - 1, 0, LineCount - 1);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return default;
		int row = layout.LineFirstRow.Length > line ? layout.LineFirstRow[line] : 0;
		row = Math.Clamp(row, 0, layout.Rows.Count - 1);
		double y = GetRowTop(layout, row) + GetRowHeight(layout, row) / 2;
		double x = Math.Max(2, _glyphMarginWidth / 2);
		return new Point(x - _scrollViewer.Offset.X, y - _scrollViewer.Offset.Y);
	}

	/// <summary>Font size actually used for layout/render after applying <see cref="ZoomLevel"/>.</summary>
	public double EffectiveFontSize
	{
		get => _fontSize;
	}

	/// <summary>Rendered line height for the current zoom level.</summary>
	public double LineHeight => _lineHeight;

	/// <summary>Optional symbol resolver used to show hover tooltips (0-based line/column).</summary>
	public Func<int, int, SymbolTooltipInfo?>? SymbolTooltipProvider { get; set; }

	/// <summary>The symbol tooltip currently displayed, if any.</summary>
	public SymbolTooltipInfo? ActiveTooltip => _activeTooltip;

	/// <summary>True when the hover tooltip popup is open.</summary>
	public bool IsSymbolTooltipOpen => _tooltipPopup?.IsOpen == true;

	public bool HasSelection => _anchorLine != _focusLine || _anchorColumn != _focusColumn;

	public string SelectedText => GetSelectedText();

	/// <summary>Returns the normalized selection span when there is an active selection (0-based line/column).</summary>
	public bool TryGetSelectionRange(out int startLine, out int startColumn, out int endLine, out int endColumn)
	{
		startLine = startColumn = endLine = endColumn = 0;
		if (!HasSelection)
			return false;
		GetSelectionNormalized(out startLine, out startColumn, out endLine, out endColumn);
		return true;
	}

	/// <summary>Raised on Ctrl+left click with the logical position and identifier under the pointer.</summary>
	public event EventHandler<CodeNavigationRequest>? NavigationRequested;

	/// <summary>Raised on a plain single click over text (used for single-click reference follow).</summary>
	public event EventHandler<CodeNavigationRequest>? ReferenceTapped;

	/// <summary>Raised on Ctrl+left click over a URL when <see cref="DisplayUrlsAsHyperlinks"/> is on.</summary>
	public event EventHandler<Uri>? UriOpenRequested;

	/// <summary>Raised on Ctrl+G so a hosting view can show the Go to Line dialog.</summary>
	public event EventHandler? GoToLineRequested;

	/// <summary>Raised whenever <see cref="ZoomLevel"/> changes (keyboard, wheel, settings binding).</summary>
	public event EventHandler? ZoomLevelChanged;

	/// <summary>Optional clipboard writer for headless hosts/tests; defaults to the top-level clipboard.</summary>
	public Func<string, Task>? ClipboardWriter { get; set; }

	// ---------------------------------------------------------------------
	// Public methods
	// ---------------------------------------------------------------------

	/// <summary>Sets the caret using 0-based line and column indexes, clearing any selection.</summary>
	public void SetCaret(int lineIndex, int columnIndex)
	{
		int lineCount = LineCount;
		if (lineCount <= 0) {
			ResetCaretState();
			_surface.InvalidateVisual();
			return;
		}
		int line = Math.Clamp(lineIndex, 0, lineCount - 1);
		int col = Math.Clamp(columnIndex, 0, GetLineLength(line));
		SetFocusInternal(line, col, clearSelection: true, ensureVisible: true);
	}

	/// <summary>Scrolls the view so the given 0-based line is visible (centered when <paramref name="center"/> is true).</summary>
	public void ScrollToLine(int lineIndex, bool center = true)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		int line = Math.Clamp(lineIndex, 0, lineCount - 1);
		ScrollToPosition(line, null, center);
	}

	/// <summary>Scrolls the view so the given 0-based position is visible (centered when <paramref name="center"/> is true).</summary>
	public void ScrollToPosition(int lineIndex, int? columnIndex, bool center = true)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		int line = Math.Clamp(lineIndex, 0, lineCount - 1);
		int? column = columnIndex is { } c ? Math.Clamp(c, 0, GetLineLength(line)) : null;
		if (EffectiveViewportHeight() <= 0) {
			_pendingScroll = (line, column, center);
			return;
		}
		ApplyScrollToLine(line, column, center);
	}

	/// <summary>Scrolls the view to the line of <see cref="SearchMatches"/>[matchIndex].</summary>
	public void ScrollToMatch(int matchIndex)
	{
		var matches = SearchMatches;
		if (matches is null || matchIndex < 0 || matchIndex >= matches.Count)
			return;
		int line = matches[matchIndex].Line;
		if (line < 0)
			line = 0;
		ScrollToPosition(line, matches[matchIndex].Column, center: true);
	}

	/// <summary>Selects a 0-based logical range and places the caret at the range end.</summary>
	public void SelectRange(int startLine, int startColumn, int endLine, int endColumn)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		startLine = Math.Clamp(startLine, 0, lineCount - 1);
		endLine = Math.Clamp(endLine, 0, lineCount - 1);
		startColumn = Math.Clamp(startColumn, 0, GetLineLength(startLine));
		endColumn = Math.Clamp(endColumn, 0, GetLineLength(endLine));
		if (startLine > endLine || (startLine == endLine && startColumn > endColumn)) {
			(startLine, endLine) = (endLine, startLine);
			(startColumn, endColumn) = (endColumn, startColumn);
		}
		_anchorLine = startLine;
		_anchorColumn = startColumn;
		_focusLine = endLine;
		_focusColumn = endColumn;
		_desiredVisColumn = -1;
		_focusVisualRowHint = -1;
		SyncCaretProperties();
		EnsureCaretVisible();
		_surface.InvalidateVisual();
	}

	/// <summary>Selects the span of a search match and scrolls it into view.</summary>
	public void SelectTextMatch(TextMatch match)
	{
		var doc = Document;
		int lineCount = LineCount;
		if (doc is null || lineCount <= 0)
			return;
		int startLine = match.Line;
		int startCol = match.Column;
		if (startLine < 0 || startLine >= lineCount) {
			// Fall back to computing the start position from the absolute offset.
			(startLine, startCol) = OffsetToLineColumn(match.Start);
		}
		startLine = Math.Clamp(startLine, 0, lineCount - 1);
		startCol = Math.Clamp(startCol, 0, GetLineLength(startLine));
		int remaining = Math.Max(0, match.Length);
		int endLine = startLine;
		int endCol = startCol;
		while (remaining > 0 && endLine < lineCount) {
			int lineLen = GetLineLength(endLine);
			int avail = lineLen - endCol;
			if (remaining <= avail) {
				endCol += remaining;
				remaining = 0;
				break;
			}
			remaining -= avail + 1;
			endLine++;
			endCol = 0;
		}
		if (endLine >= lineCount) {
			endLine = lineCount - 1;
			endCol = GetLineLength(endLine);
		}
		SelectRange(startLine, startCol, endLine, endCol);
	}

	private (int Line, int Column) OffsetToLineColumn(int offset)
	{
		var lines = Document?.Lines;
		if (lines is null || lines.Count == 0)
			return (0, 0);
		if (offset < 0)
			offset = 0;
		int pos = 0;
		for (int i = 0; i < lines.Count; i++) {
			int len = lines[i]?.Length ?? 0;
			if (offset <= pos + len)
				return (i, offset - pos);
			pos += len + 1;
		}
		int last = lines.Count - 1;
		return (last, lines[last]?.Length ?? 0);
	}

	/// <summary>Clears selection and view state (used when a new document is bound to the same view).</summary>
	public void ResetForNewDocument()
	{
		_resetViewOnNextDocumentChange = true;
		ResetViewState();
	}

	private void ResetViewState()
	{
		_anchorLine = 0;
		_anchorColumn = 0;
		_focusLine = 0;
		_focusColumn = 0;
		_desiredVisColumn = -1;
		_focusVisualRowHint = -1;
		_pendingScroll = null;
		_pendingVerticalOffset = -1;
		SetCaretPropsQuietly(1, 1);
		if (_scrollViewer is not null)
			_scrollViewer.Offset = default;
		_surface?.InvalidateVisual();
	}

	public void SelectAll()
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		int last = lineCount - 1;
		_anchorLine = 0;
		_anchorColumn = 0;
		_focusLine = last;
		_focusColumn = GetLineLength(last);
		_desiredVisColumn = -1;
		SyncCaretProperties();
		_surface.InvalidateVisual();
	}

	public void ClearSelection()
	{
		if (!HasSelection)
			return;
		_anchorLine = _focusLine;
		_anchorColumn = _focusColumn;
		_surface.InvalidateVisual();
	}

	/// <summary>
	/// Moves the caret to a 1-based line and optional 1-based column and scrolls it into view.
	/// When <paramref name="column1Based"/> is omitted the caret moves to the first non-whitespace
	/// character (baseline dnSpy behavior). Returns false for an out-of-range line/column.
	/// </summary>
	public bool GoToLine(int line1Based, int? column1Based = null)
	{
		int lineCount = LineCount;
		if (lineCount <= 0 || line1Based < 1 || line1Based > lineCount)
			return false;
		if (column1Based is { } column && column < 1)
			return false;
		int lineIndex = line1Based - 1;
		string text = GetLineText(lineIndex);
		int colIndex;
		if (column1Based is { } requestedColumn) {
			colIndex = Math.Clamp(requestedColumn - 1, 0, text.Length);
		}
		else {
			colIndex = 0;
			while (colIndex < text.Length && char.IsWhiteSpace(text[colIndex]))
				colIndex++;
		}
		SetCaret(lineIndex, colIndex);
		return true;
	}

	/// <summary>
	/// Baseline integer-argument GOTOLINE command behavior: clamps out-of-range lines/columns
	/// (the Go to Line dialog still validates input; this path is used by command callers).
	/// </summary>
	public bool GoToLineClamped(int line1Based, int? column1Based = null)
	{
		if (LineCount <= 0)
			return false;
		int line = Math.Clamp(line1Based, 1, LineCount);
		int? column = column1Based is { } c ? Math.Max(1, c) : null;
		return GoToLine(line, column);
	}

	/// <summary>Returns the matched brace pair for a 0-based position (on or immediately after a brace).</summary>
	public BracePairMatch? GetMatchingBrace(int lineIndex, int columnIndex)
	{
		return GetBraceMatcher().TryGetMatchingBrace(lineIndex, columnIndex, out var match) ? match : null;
	}

	/// <summary>Baseline-style matching brace lookup by 0-based position.</summary>
	public bool TryGetMatchingBrace(int lineIndex, int columnIndex, out BracePairMatch match)
	{
		return GetBraceMatcher().TryGetMatchingBrace(lineIndex, columnIndex, out match);
	}

	/// <summary>The brace pair highlighted at the current caret position, or null.</summary>
	public BracePairMatch? CurrentBracePair
	{
		get
		{
			if (Document is null || LineCount <= 0)
				return null;
			return GetMatchingBrace(_focusLine, _focusColumn);
		}
	}

	/// <summary>
	/// Moves the caret to the matching brace at the caret (Ctrl+]). Jumps from an opener to after
	/// its closer and from a closer to before its opener. Returns false when no match exists.
	/// </summary>
	public bool JumpToMatchingBrace()
	{
		if (Document is null || LineCount <= 0)
			return false;
		if (!TryGetCaretBracePair(out var pair, out int line, out int braceCol, out bool isOpener))
			return false;
		BracePosition target;
		if (isOpener)
			target = new BracePosition(pair.Close.Line, pair.Close.Column + 1);
		else
			target = pair.Open;
		SetCaret(target.Line, target.Column);
		return true;
	}

	/// <summary>
	/// Selects the whole matching brace pair from the brace at the caret (Ctrl+Shift+]). Returns
	/// false when the caret is not on a matched brace.
	/// </summary>
	public bool SelectToMatchingBrace()
	{
		if (Document is null || LineCount <= 0)
			return false;
		if (!TryGetCaretBracePair(out var pair, out int line, out int braceCol, out bool isOpener))
			return false;
		if (isOpener) {
			_anchorLine = line;
			_anchorColumn = braceCol;
			_focusLine = pair.Close.Line;
			_focusColumn = pair.Close.Column + 1;
		}
		else {
			_anchorLine = line;
			_anchorColumn = braceCol + 1;
			_focusLine = pair.Open.Line;
			_focusColumn = pair.Open.Column;
		}
		_desiredVisColumn = -1;
		_focusVisualRowHint = -1;
		SyncCaretProperties();
		EnsureCaretVisible();
		_surface.InvalidateVisual();
		return true;
	}

	private bool TryGetCaretBracePair(out BracePairMatch pair, out int line, out int braceCol, out bool isOpener)
	{
		pair = default;
		line = 0;
		braceCol = -1;
		isOpener = false;
		var matcher = GetBraceMatcher();
		line = Math.Clamp(_focusLine, 0, Math.Max(0, LineCount - 1));
		string text = GetLineText(line);
		int col = Math.Clamp(_focusColumn, 0, text.Length);
		if (col < text.Length && matcher.IsBraceAt(line, col))
			braceCol = col;
		else if (col > 0 && col - 1 < text.Length && matcher.IsBraceAt(line, col - 1))
			braceCol = col - 1;
		if (braceCol < 0)
			return false;
		if (!matcher.TryGetPairAt(line, braceCol, out pair))
			return false;
		char ch = text[braceCol];
		isOpener = ch is '{' or '[' or '(';
		return true;
	}

	/// <summary>Increases zoom to the next standard step.</summary>
	public void ZoomIn() => SetZoom(ZoomLevels[GetNextZoomInIndex(ZoomLevel)]);

	/// <summary>Decreases zoom to the previous standard step.</summary>
	public void ZoomOut() => SetZoom(ZoomLevels[GetNextZoomOutIndex(ZoomLevel)]);

	/// <summary>Resets zoom to 100%.</summary>
	public void ResetZoom() => SetZoom(100);

	/// <summary>Returns the next zoom percentage used by the zoom-in command.</summary>
	public static double GetNextZoomInLevel(double zoomLevel) => ZoomLevels[GetNextZoomInIndex(zoomLevel)];

	/// <summary>Returns the next zoom percentage used by the zoom-out command.</summary>
	public static double GetNextZoomOutLevel(double zoomLevel) => ZoomLevels[GetNextZoomOutIndex(zoomLevel)];

	/// <summary>Sets the zoom percentage (clamped to 20..400; 100 = 100%).</summary>
	public void SetZoom(double zoomLevel)
	{
		if (!double.IsFinite(zoomLevel))
			return;
		SetCurrentValue(ZoomLevelProperty, Math.Clamp(zoomLevel, MinZoomLevel, MaxZoomLevel));
	}

	private static int GetNextZoomInIndex(double zoomLevel)
	{
		zoomLevel = Math.Round(zoomLevel);
		if (zoomLevel < MinZoomLevel)
			return 0;
		for (int i = 1; i < ZoomLevels.Length; i++) {
			if (ZoomLevels[i - 1] <= zoomLevel && zoomLevel < ZoomLevels[i])
				return i;
		}
		return ZoomLevels.Length - 1;
	}

	private static int GetNextZoomOutIndex(double zoomLevel)
	{
		zoomLevel = Math.Round(zoomLevel);
		if (zoomLevel > MaxZoomLevel)
			return ZoomLevels.Length - 1;
		for (int i = ZoomLevels.Length - 2; i >= 0; i--) {
			if (ZoomLevels[i] < zoomLevel && zoomLevel <= ZoomLevels[i + 1])
				return i;
		}
		return 0;
	}

	/// <summary>Resolves the hover tooltip at a 0-based document position.</summary>
	public SymbolTooltipInfo? GetTooltipForPosition(int lineIndex, int columnIndex)
	{
		var provider = SymbolTooltipProvider;
		var doc = Document;
		if (provider is null || doc is null || lineIndex < 0 || lineIndex >= LineCount)
			return null;
		string text = GetLineText(lineIndex);
		int col = Math.Clamp(columnIndex, 0, text.Length);
		if (GetWordAt(text, col) is null)
			return null;
		try {
			return provider(lineIndex, col);
		}
		catch {
			return null;
		}
	}

	/// <summary>Programmatically resolves and opens the symbol tooltip for a 0-based position.</summary>
	public bool TryShowSymbolTooltip(int lineIndex, int columnIndex)
	{
		var info = GetTooltipForPosition(lineIndex, columnIndex);
		if (info is null)
			return false;
		ShowSymbolTooltip(info, ResolveHoverTarget(lineIndex, columnIndex));
		return true;
	}

	/// <summary>Closes the hover tooltip, if open.</summary>
	public void HideSymbolTooltip()
	{
		CancelHover();
		if (_tooltipPopup is { IsOpen: true })
			_tooltipPopup.IsOpen = false;
		_activeTooltip = null;
		_activeTooltipTarget = null;
	}

	/// <summary>
	/// Returns the text that Ctrl+C copies: the selection when present, otherwise the current line
	/// including its trailing line break (blank/whitespace lines can be suppressed by
	/// <see cref="CopyBlankLineIfNoSelection"/>).
	/// </summary>
	public string GetCopyText()
	{
		if (HasSelection)
			return GetSelectedText();
		var doc = Document;
		if (doc is null || LineCount <= 0)
			return string.Empty;
		int line = Math.Clamp(_focusLine, 0, LineCount - 1);
		string text = GetLineText(line);
		if (!CopyBlankLineIfNoSelection && string.IsNullOrWhiteSpace(text))
			return string.Empty;
		if (line >= LineCount - 1)
			return text;
		string newline = doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		return text + newline;
	}

	/// <summary>Returns the selected document text (lines joined with '\n', no trailing newline).</summary>
	public string GetSelectedText()
	{
		var doc = Document;
		if (doc is null || !HasSelection)
			return string.Empty;
		var lines = doc.Lines;
		if (lines is null || lines.Count == 0)
			return string.Empty;
		if (_boxSelection) {
			int bl = Math.Min(_anchorLine, _focusLine);
			int be = Math.Max(_anchorLine, _focusLine);
			int bc0 = Math.Min(_anchorColumn, _focusColumn);
			int bc1 = Math.Max(_anchorColumn, _focusColumn);
			bl = Math.Clamp(bl, 0, lines.Count - 1);
			be = Math.Clamp(be, 0, lines.Count - 1);
			var boxBuilder = new StringBuilder();
			for (int i = bl; i <= be; i++) {
				if (i > bl)
					boxBuilder.Append('\n');
				string lineText = lines[i] ?? string.Empty;
				int s0 = Math.Clamp(bc0, 0, lineText.Length);
				int s1 = Math.Clamp(bc1, s0, lineText.Length);
				if (s1 > s0)
					boxBuilder.Append(lineText, s0, s1 - s0);
			}
			return boxBuilder.ToString();
		}
		GetSelectionNormalized(out int sl, out int sc, out int el, out int ec);
		sl = Math.Clamp(sl, 0, lines.Count - 1);
		el = Math.Clamp(el, 0, lines.Count - 1);
		if (sl > el) {
			(sl, el) = (el, sl);
			(sc, ec) = (ec, sc);
		}
		string first = lines[sl] ?? string.Empty;
		sc = Math.Clamp(sc, 0, first.Length);
		if (sl == el) {
			ec = Math.Clamp(ec, sc, first.Length);
			return first.Substring(sc, ec - sc);
		}
		string last = lines[el] ?? string.Empty;
		ec = Math.Clamp(ec, 0, last.Length);
		var sb = new StringBuilder();
		sb.Append(first, sc, first.Length - sc);
		for (int i = sl + 1; i < el; i++) {
			sb.Append('\n');
			sb.Append(lines[i]);
		}
		sb.Append('\n');
		sb.Append(last, 0, ec);
		return sb.ToString();
	}

	// ---------------------------------------------------------------------
	// Property changes
	// ---------------------------------------------------------------------

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (_surface is null || _scrollViewer is null)
			return;
		var property = change.Property;
		if (property == DocumentProperty) {
			OnDocumentChanged();
		}
		else if (property == SearchMatchesProperty) {
			RebuildMatchIndex();
			_surface.InvalidateVisual();
		}
		else if (property == ActiveMatchIndexProperty) {
			_surface.InvalidateVisual();
		}
		else if (property == CaretLineProperty || property == CaretColumnProperty) {
			OnCaretPropertyChanged();
		}
		else if (property == FontSizeProperty) {
			RecomputeFontMetrics();
			RecomputeGeometry();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == ZoomLevelProperty) {
			RecomputeFontMetrics();
			RecomputeGeometry();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
			ZoomLevelChanged?.Invoke(this, EventArgs.Empty);
		}
		else if (property == ShowLineNumbersProperty) {
			RecomputeGeometry();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == EditorFontFamilyProperty) {
			var family = change.GetNewValue<string>();
			try {
				_fontFamily = new FontFamily(string.IsNullOrWhiteSpace(family) ? FontFamilyList : family);
			}
			catch {
				_fontFamily = new FontFamily(FontFamilyList);
			}
			RecomputeFontMetrics();
			RecomputeGeometry();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == TabSizeProperty) {
			RecomputeDocumentExtents();
			RecomputeGeometry();
			_textCache.Clear();
			_lineCache.Clear();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == WordWrapProperty) {
			OnWordWrapChanged();
		}
		else if (property == HighlightCurrentLineProperty || property == BraceMatchingEnabledProperty) {
			_surface.InvalidateVisual();
		}
		else if (property == GlyphMarkersProperty || property == CurrentStatementLineProperty ||
			property == CopyBlankLineIfNoSelectionProperty || property == ShowIndentGuidesProperty ||
			property == ShowBlockStructureLinesProperty || property == LineSeparatorsProperty ||
			property == BlockStructureLineKindProperty || property == DisplayUrlsAsHyperlinksProperty) {
			if (property == DisplayUrlsAsHyperlinksProperty)
				_uriCache.Clear();
			if (property == BlockStructureLineKindProperty)
				_blockStructureKind = BlockStructureLineKind;
			_surface.InvalidateVisual();
		}
		else if (property == WordWrapVisualGlyphsProperty) {
			_surface.InvalidateVisual();
		}
		else if (property == SelectionMarginProperty || property == GlyphMarginProperty) {
			RecomputeGeometry();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == MinimumLineSpacingProperty) {
			RecomputeFontMetrics();
			RecomputeGeometry();
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == HorizontalScrollBarVisibilityProperty || property == VerticalScrollBarVisibilityProperty) {
			ApplyScrollBarVisibility();
		}
		else if (property == SemanticTokensProperty) {
			_semanticLineCache.Clear();
			_semanticByLine = null;
			_lineCache.Clear();
			_textCache.Clear();
			_surface.InvalidateVisual();
		}
		else if (property == HighlightReferencesProperty || property == HighlightRelatedKeywordsProperty) {
			InvalidateReferenceHighlights();
			_surface.InvalidateVisual();
		}
		else if (property == CompressBlankLinesProperty || property == CompressLinesWithoutAlphanumericProperty) {
			InvalidateWrapLayout();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
			if (LineCount > 0)
				EnsureCaretVisible();
		}
	}

	private void InvalidateWrapLayout()
	{
		_wrapLayout = null;
		_focusVisualRowHint = -1;
	}

	private void OnWordWrapChanged()
	{
		bool wrap = WordWrap;
		ApplyScrollBarVisibility();
		InvalidateWrapLayout();
		if (wrap) {
			var off = _scrollViewer.Offset;
			if (off.X != 0)
				_scrollViewer.Offset = new Vector(0, off.Y);
		}
		else {
			var off = _scrollViewer.Offset;
			if (off.X != 0)
				_scrollViewer.Offset = new Vector(0, off.Y);
		}
		_surface.InvalidateMeasure();
		_surface.InvalidateVisual();
		if (wrap)
			EnsureWrapLayout();
		if (LineCount > 0)
			EnsureCaretVisible();
	}

	private void OnDocumentChanged()
	{
		bool reset = _resetViewOnNextDocumentChange || _currentDocument is null;
		int oldFocusLine = _focusLine;
		int oldFocusCol = _focusColumn;
		int oldAnchorLine = _anchorLine;
		int oldAnchorCol = _anchorColumn;

		_lineCache.Clear();
		_textCache.Clear();
		_activeMatchRects.Clear();
		_desiredVisColumn = -1;
		_dragMode = DragMode.None;
		StopAutoScroll();
		_pendingScroll = null;
		_braceMatcher = null;
		_blockStructurePairs = null;
		InvalidateReferenceHighlights();
		HideSymbolTooltip();
		InvalidateWrapLayout();

		RecomputeDocumentExtents();
		RecomputeGeometry();
		RecomputeWrapExtentsIfNeeded();

		if (reset) {
			_anchorLine = 0;
			_anchorColumn = 0;
			_focusLine = 0;
			_focusColumn = 0;
			SetCaretPropsQuietly(1, 1);
			_scrollViewer.Offset = default;
		}
		else {
			int lineCount = LineCount;
			if (lineCount <= 0) {
				_anchorLine = _anchorColumn = _focusLine = _focusColumn = 0;
				SetCaretPropsQuietly(1, 1);
			}
			else {
				_focusLine = Math.Clamp(oldFocusLine, 0, lineCount - 1);
				_focusColumn = Math.Clamp(oldFocusCol, 0, GetLineLength(_focusLine));
				_anchorLine = Math.Clamp(oldAnchorLine, 0, lineCount - 1);
				_anchorColumn = Math.Clamp(oldAnchorCol, 0, GetLineLength(_anchorLine));
				SetCaretPropsQuietly(_focusLine + 1, _focusColumn + 1);
				_pendingScroll = (_focusLine, _focusColumn, false);
			}
		}
		_currentDocument = Document;
		_resetViewOnNextDocumentChange = false;

		RebuildMatchIndex();
		_surface.InvalidateMeasure();
		_surface.InvalidateVisual();
	}

	private void RecomputeWrapExtentsIfNeeded()
	{
		if (WordWrap)
			InvalidateWrapLayout();
	}

	private void OnCaretPropertyChanged()
	{
		if (_syncingCaretProps)
			return;
		int lineCount = LineCount;
		if (lineCount <= 0) {
			ResetCaretState();
			_surface.InvalidateVisual();
			return;
		}
		int line = Math.Clamp(CaretLine - 1, 0, lineCount - 1);
		int col = Math.Clamp(CaretColumn - 1, 0, GetLineLength(line));
		_anchorLine = line;
		_anchorColumn = col;
		_focusLine = line;
		_focusColumn = col;
		_desiredVisColumn = -1;
		_focusVisualRowHint = -1;
		if (CaretLine != line + 1 || CaretColumn != col + 1)
			SetCaretPropsQuietly(line + 1, col + 1);
		EnsureCaretVisible();
		_surface.InvalidateVisual();
	}

	private void ResetCaretState()
	{
		_anchorLine = 0;
		_anchorColumn = 0;
		_focusLine = 0;
		_focusColumn = 0;
		_desiredVisColumn = -1;
		_focusVisualRowHint = -1;
		SetCaretPropsQuietly(1, 1);
	}

	private void SetCaretPropsQuietly(int line1Based, int column1Based)
	{
		if (_syncingCaretProps)
			return;
		_syncingCaretProps = true;
		try {
			if (CaretLine != line1Based)
				SetCurrentValue(CaretLineProperty, line1Based);
			if (CaretColumn != column1Based)
				SetCurrentValue(CaretColumnProperty, column1Based);
		}
		finally {
			_syncingCaretProps = false;
		}
	}

	private void SyncCaretProperties()
	{
		SetCaretPropsQuietly(_focusLine + 1, _focusColumn + 1);
	}

	// ---------------------------------------------------------------------
	// Theme / metrics
	// ---------------------------------------------------------------------

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ThemeManager.Changed -= OnThemeChanged;
		ThemeManager.Changed += OnThemeChanged;
		DnSpy.App.Services.BackgroundImageService.Changed -= OnBackgroundImageChanged;
		DnSpy.App.Services.BackgroundImageService.Changed += OnBackgroundImageChanged;
		ApplyTheme();
		SyncViewportConstraints();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		ThemeManager.Changed -= OnThemeChanged;
		_dragMode = DragMode.None;
		StopAutoScroll();
		_hoverTimer.Stop();
		_pendingHover = null;
		_glyphHoverTimer?.Stop();
		_pendingGlyphHoverLine = null;
		if (_tooltipPopup is { IsOpen: true })
			_tooltipPopup.IsOpen = false;
		if (_glyphTooltipPopup is { IsOpen: true })
			_glyphTooltipPopup.IsOpen = false;
		base.OnDetachedFromVisualTree(e);
	}

	private void OnBackgroundImageChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			_surface?.InvalidateVisual();
		else
			Dispatcher.UIThread.Post(() => _surface?.InvalidateVisual());
	}

	private void OnThemeChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			ApplyTheme();
		else
			Dispatcher.UIThread.Post(ApplyTheme);
	}

	private static ImmutableSolidColorBrush Brush(Color color) => new(color);

	private void ApplyTheme()
	{
		var p = ThemeManager.Current;
		_codeBgBrush = Brush(p.CodeBackground);
		_gutterBgBrush = Brush(p.GutterBackground);
		_gutterForegroundBrush = Brush(p.GutterForeground);
		_currentLineNumberBrush = Brush(p.TextPrimary);
		_currentLineBrush = Brush(p.CurrentLineBackground);
		_currentStatementBrush = new ImmutableSolidColorBrush(p.Warning, 0.10);
		_selectionBrush = Brush(p.SelectionBackground);
		_searchMatchBrush = Brush(p.SearchMatchBackground);
		_activeSearchMatchBrush = Brush(p.ActiveSearchMatchBackground);
		_caretBrush = Brush(p.SyntaxPlain);
		_caretDimBrush = new ImmutableSolidColorBrush(p.SyntaxPlain, 0.55);
		_dividerPen = new ImmutablePen(Brush(p.BorderLight), 1);
		_accentPen = new ImmutablePen(Brush(p.Accent), 1);
		_braceMatchBrush = new ImmutableSolidColorBrush(p.Accent, 0.42);
		_braceMatchPen = new ImmutablePen(Brush(p.Accent), 1);
		_indentGuidePen = new ImmutablePen(new ImmutableSolidColorBrush(p.BorderLight, 0.55), 1);
		_blockStructurePen = new ImmutablePen(new ImmutableSolidColorBrush(p.TextMuted, 0.45), 1);
		_referenceHighlightBrush = new ImmutableSolidColorBrush(p.Accent, 0.22);
		_relatedKeywordBrush = new ImmutableSolidColorBrush(p.Warning, 0.24);
		_lineSeparatorBrush = new ImmutableSolidColorBrush(p.BorderLight, 0.55);
		_urlPen = new ImmutablePen(Brush(p.Accent), 1);
		_semanticLineCache.Clear();
		_lineCache.Clear();
		_textCache.Clear();
		_tooltipBackgroundBrush = Brush(p.PanelAltBackground);
		_tooltipBorderBrush = Brush(p.Border);
		_tooltipPrimaryBrush = Brush(p.TextPrimary);
		_tooltipSecondaryBrush = Brush(p.TextSecondary);
		_tooltipAccentBrush = Brush(p.Accent);
		_warningBrush = Brush(p.Warning);
		_errorBrush = Brush(p.Error);
		_mutedBrush = Brush(p.TextMuted);
		_breakpointRedBrush = new ImmutableSolidColorBrush(Color.Parse("#E51400"));

		var kinds = Enum.GetValues<CodeTokenKind>();
		int maxKind = 0;
		foreach (var k in kinds) {
			if ((int)k > maxKind)
				maxKind = (int)k;
		}
		var brushes = new IBrush[maxKind + 1];
		foreach (var k in kinds)
			brushes[(int)k] = Brush(p.ColorFor(k));
		_tokenBrushes = brushes;
		int plainIndex = (int)CodeTokenKind.Plain;
		_plainBrush = plainIndex >= 0 && plainIndex < brushes.Length ? brushes[plainIndex] : Brush(p.SyntaxPlain);

		_textCache.Clear();
		_lineCache.Clear();
		_gutterTextCache.Clear();
		ApplyTooltipTheme();
		if (_scrollViewer is not null)
			_scrollViewer.Background = _codeBgBrush;
		_surface?.InvalidateVisual();
	}

	private void ApplyTooltipTheme()
	{
		if (_tooltipBorder is not null) {
			_tooltipBorder.Background = _tooltipBackgroundBrush;
			_tooltipBorder.BorderBrush = _tooltipBorderBrush;
		}
		if (_tooltipHeaderText is not null)
			_tooltipHeaderText.Foreground = _tooltipPrimaryBrush;
		if (_tooltipKindText is not null)
			_tooltipKindText.Foreground = _tooltipSecondaryBrush;
		if (_tooltipFullNameText is not null)
			_tooltipFullNameText.Foreground = _tooltipSecondaryBrush;
		if (_tooltipTokenText is not null)
			_tooltipTokenText.Foreground = _tooltipSecondaryBrush;
		if (_tooltipDeclarationText is not null)
			_tooltipDeclarationText.Foreground = _tooltipSecondaryBrush;
		if (_tooltipDocumentationText is not null)
			_tooltipDocumentationText.Foreground = _tooltipSecondaryBrush;
		if (_tooltipHintText is not null)
			_tooltipHintText.Foreground = _tooltipAccentBrush;
		if (_glyphTooltipBorder is not null) {
			_glyphTooltipBorder.Background = _tooltipBackgroundBrush;
			_glyphTooltipBorder.BorderBrush = _tooltipBorderBrush;
		}
		if (_glyphTooltipText is not null)
			_glyphTooltipText.Foreground = _tooltipPrimaryBrush;
	}

	private void RecomputeFontMetrics()
	{
		double baseSize = FontSize >= 4 && double.IsFinite(FontSize) ? FontSize : 13.5;
		double zoom = double.IsFinite(ZoomLevel) ? Math.Clamp(ZoomLevel, MinZoomLevel, MaxZoomLevel) : 100d;
		_fontSize = baseSize * (zoom / 100.0);
		_typeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);

		var probe = new FormattedText("Mg", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _plainBrush);
		var widthProbe = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _plainBrush);
		double cw = widthProbe.WidthIncludingTrailingWhitespace / 10.0;
		if (double.IsNaN(cw) || double.IsInfinity(cw) || cw <= 0)
			cw = _fontSize * 0.6;
		_charWidth = cw;

		double refHeight = probe.Height;
		if (double.IsNaN(refHeight) || double.IsInfinity(refHeight) || refHeight <= 0)
			refHeight = _fontSize * 1.2;
		_lineHeight = MinimumLineSpacing
			? Math.Max(Math.Round(refHeight), Math.Round(_fontSize * 1.05))
			: Math.Max(Math.Round(_fontSize * 1.45), Math.Ceiling(refHeight + 2));
		_referenceTextHeight = refHeight;
		_textTopOffset = Math.Max(0, (_lineHeight - refHeight) / 2.0);

		_textCache.Clear();
		_lineCache.Clear();
		_gutterTextCache.Clear();
	}

	private void RecomputeGeometry()
	{
		int lineCount = LineCount;
		_gutterDigits = Math.Max(3, lineCount.ToString(CultureInfo.InvariantCulture).Length);
		_glyphMarginWidth = GlyphMargin ? Math.Max(18, Math.Round(_fontSize * 1.45)) : 0;
		_selectionMarginWidth = SelectionMargin ? 10 : 0;
		double lineNumberWidth = ShowLineNumbers
			? GutterLeftPadding + _gutterDigits * _charWidth + GutterRightPadding
			: 0;
		_gutterWidth = _glyphMarginWidth + _selectionMarginWidth + lineNumberWidth + GutterDividerWidth;
		_textStartX = _gutterWidth + TextLeftPadding;
	}

	private void RecomputeDocumentExtents()
	{
		var lines = Document?.Lines;
		int maxCols = 0;
		if (lines is not null) {
			for (int i = 0; i < lines.Count; i++) {
				string s = lines[i] ?? string.Empty;
				int vis = 0;
				for (int j = 0; j < s.Length; j++) {
					if (s[j] == '\t')
						vis += TabSize - (vis % TabSize);
					else
						vis++;
				}
				if (vis > maxCols)
					maxCols = vis;
			}
		}
		_maxVisualColumns = maxCols;
	}

	private WrapLayout EnsureWrapLayout()
	{
		double width = EffectiveViewportWidth();
		if (!(width > 0) || double.IsNaN(width) || double.IsInfinity(width)) {
			double w = Bounds.Width;
			if (!(w > 0) || double.IsNaN(w) || double.IsInfinity(w))
				w = _surface?.Bounds.Width ?? 0;
			if (!(w > 0) || double.IsNaN(w) || double.IsInfinity(w))
				w = 800;
			width = w;
		}
		return EnsureWrapLayout(width);
	}

	private WrapLayout EnsureWrapLayout(double width)
	{
		if (!(width > 0) || double.IsNaN(width) || double.IsInfinity(width))
			width = 800;
		int lineCount = LineCount;
		bool wrap = WordWrap;
		double keyWidth = wrap ? width : 0;
		if (_wrapLayout is not null &&
			_wrapLayout.WordWrap == wrap &&
			_wrapLayout.CompressBlankLines == CompressBlankLines &&
			_wrapLayout.CompressLinesWithoutAlphanumeric == CompressLinesWithoutAlphanumeric &&
			Math.Abs(_wrapLayout.LayoutWidth - keyWidth) < 0.5 &&
			_wrapLayout.LineCount == lineCount) {
			return _wrapLayout;
		}
		_wrapLayout = BuildWrapLayout(wrap ? width : 0);
		_focusVisualRowHint = -1;
		return _wrapLayout;
	}

	private const double CompressedRowScale = 0.75;
	private const double MaxCompressedLineLength = 150;

	// Baseline dnSpy compresses blank / non-alphanumeric lines by scaling their height
	// (LineCompressor SCALE = 0.75), never by removing the row: structural lines such as
	// `{`, `}` or `);` stay visible.
	private static bool IsCompressedLine(string text, bool compressBlankLines, bool compressLinesWithoutAlphanumeric)
	{
		if (text.Length > MaxCompressedLineLength)
			return false;
		if (compressLinesWithoutAlphanumeric) {
			for (int i = 0; i < text.Length; i++) {
				if (char.IsLetterOrDigit(text[i]))
					return false;
			}
			return true;
		}
		if (compressBlankLines)
			return string.IsNullOrWhiteSpace(text);
		return false;
	}

	private double GetRowTop(WrapLayout layout, int rowIndex)
	{
		if (layout.RowTopScales.Length == 0)
			return TopPadding + rowIndex * _lineHeight;
		int clamped = Math.Clamp(rowIndex, 0, layout.Rows.Count);
		return TopPadding + layout.RowTopScales[clamped] * _lineHeight;
	}

	private double GetRowTop(int rowIndex) => GetRowTop(EnsureWrapLayout(), rowIndex);

	private double GetRowHeight(WrapLayout layout, int rowIndex)
	{
		if (rowIndex < 0 || rowIndex >= layout.Rows.Count)
			return _lineHeight;
		return layout.Rows[rowIndex].IsCompressed ? _lineHeight * CompressedRowScale : _lineHeight;
	}

	private double GetRowHeight(int rowIndex) => GetRowHeight(EnsureWrapLayout(), rowIndex);

	private double GetRowHeight(WrapRow row) => row.IsCompressed ? _lineHeight * CompressedRowScale : _lineHeight;

	private int GetRowAtY(double y)
	{
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return 0;
		double scaleY = (y - TopPadding) / _lineHeight;
		if (scaleY <= 0)
			return 0;
		var tops = layout.RowTopScales;
		if (tops.Length == 0)
			return Math.Clamp((int)Math.Floor(scaleY), 0, layout.Rows.Count - 1);
		int lo = 0, hi = tops.Length - 1;
		while (lo < hi) {
			int mid = (lo + hi + 1) / 2;
			if (tops[mid] <= scaleY)
				lo = mid;
			else
				hi = mid - 1;
		}
		return Math.Clamp(lo, 0, layout.Rows.Count - 1);
	}

	private double GetTextTopOffset(WrapRow row) =>
		row.IsCompressed
			? Math.Max(0, (_lineHeight * CompressedRowScale - _referenceTextHeight) / 2.0)
			: _textTopOffset;

	private WrapLayout BuildWrapLayout(double width)
	{
		var lines = Document?.Lines;
		int lineCount = lines?.Count ?? 0;
		bool wrap = WordWrap;
		bool compressBlankLines = CompressBlankLines;
		bool compressLinesWithoutAlphanumeric = CompressLinesWithoutAlphanumeric;
		var layout = new WrapLayout {
			LayoutWidth = wrap ? width : 0,
			WordWrap = wrap,
			CompressBlankLines = compressBlankLines,
			CompressLinesWithoutAlphanumeric = compressLinesWithoutAlphanumeric,
			LineCount = lineCount,
			LineFirstRow = new int[lineCount],
			LineRowCount = new int[lineCount],
		};
		if (lineCount == 0)
			return layout;

		int maxCols = 1;
		if (wrap) {
			double available = width - _textStartX - TextRightPadding;
			if (available < _charWidth)
				available = Math.Max(_charWidth, width - _gutterWidth);
			maxCols = Math.Max(1, (int)Math.Floor(available / _charWidth));
		}
		layout.MaxCols = maxCols;

		for (int lineIndex = 0; lineIndex < lineCount; lineIndex++) {
			string text = lines![lineIndex] ?? string.Empty;
			layout.LineFirstRow[lineIndex] = layout.Rows.Count;
			bool isCompressed = IsCompressedLine(text, compressBlankLines, compressLinesWithoutAlphanumeric);
			int len = text.Length;
			if (len == 0 || !wrap) {
				layout.Rows.Add(new WrapRow {
					Line = lineIndex,
					StartCol = 0,
					EndCol = len,
					StartVis = 0,
					EndVis = AdvanceVisualColumns(text, 0, len, 0),
					Indent = 0,
					IsFirst = true,
					IsCompressed = isCompressed,
				});
				layout.LineRowCount[lineIndex] = 1;
				continue;
			}

			int leadingChars = 0;
			while (leadingChars < len && (text[leadingChars] == ' ' || text[leadingChars] == '\t'))
				leadingChars++;
			int leadingVis = AdvanceVisualColumns(text, 0, leadingChars, 0);
			int indent = Math.Min(leadingVis, Math.Max(0, maxCols - 1));

			int startCol = 0;
			int startVis = 0;
			int rowCount = 0;
			while (startCol < len) {
				bool first = rowCount == 0;
				int rowIndent = (!first && startVis >= leadingVis) ? indent : 0;
				int cap = Math.Max(1, maxCols - rowIndent);
				int pos = startCol;
				int visRel = 0;
				int lastBreak = -1;
				while (pos < len) {
					char ch = text[pos];
					int w = ch == '\t' ? TabSize - ((startVis + visRel) % TabSize) : 1;
					if (visRel + w > cap && pos > startCol)
						break;
					visRel += w;
					pos++;
					if (char.IsWhiteSpace(text[pos - 1]))
						lastBreak = pos;
				}
				int endCol;
				if (pos >= len)
					endCol = len;
				else if (lastBreak > startCol && lastBreak <= pos)
					endCol = lastBreak;
				else
					endCol = pos > startCol ? pos : Math.Min(len, startCol + 1);
				if (endCol <= startCol)
					endCol = Math.Min(len, startCol + 1);
				int endVis = AdvanceVisualColumns(text, startCol, endCol, startVis);
				layout.Rows.Add(new WrapRow {
					Line = lineIndex,
					StartCol = startCol,
					EndCol = endCol,
					StartVis = startVis,
					EndVis = endVis,
					Indent = rowIndent,
					IsFirst = first,
					IsCompressed = isCompressed,
				});
				startCol = endCol;
				startVis = endVis;
				rowCount++;
			}
			layout.LineRowCount[lineIndex] = rowCount;
		}
		var tops = new double[layout.Rows.Count + 1];
		for (int i = 0; i < layout.Rows.Count; i++)
			tops[i + 1] = tops[i] + (layout.Rows[i].IsCompressed ? CompressedRowScale : 1.0);
		layout.RowTopScales = tops;
		return layout;
	}

	private int FirstRowOfLine(int lineIndex)
	{
		if (LineCount <= 0)
			return 0;
		lineIndex = Math.Clamp(lineIndex, 0, LineCount - 1);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return 0;
		int row = lineIndex < layout.LineFirstRow.Length ? layout.LineFirstRow[lineIndex] : 0;
		return Math.Clamp(row, 0, layout.Rows.Count - 1);
	}

	private int GetRowOfPosition(int line, int col, bool preferNextAtBoundary)
	{
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return 0;
		line = Math.Clamp(line, 0, Math.Max(0, layout.LineCount - 1));
		int count = layout.LineRowCount[line];
		if (count <= 0)
			return Math.Clamp(layout.LineFirstRow[line], 0, layout.Rows.Count - 1);
		int first = layout.LineFirstRow[line];
		if (count <= 1)
			return first;
		int lo = first;
		int hi = first + count - 1;
		int ans = first;
		while (lo <= hi) {
			int mid = (lo + hi) / 2;
			if (layout.Rows[mid].StartCol <= col) {
				ans = mid;
				lo = mid + 1;
			}
			else {
				hi = mid - 1;
			}
		}
		if (ans > first && col == layout.Rows[ans].StartCol && col == layout.Rows[ans - 1].EndCol) {
			if (!preferNextAtBoundary)
				ans--;
		}
		return ans;
	}

	private int GetFocusRowIndex()
	{
		if (LineCount <= 0)
			return 0;
		var layout = EnsureWrapLayout();
		var rows = layout.Rows;
		if (rows.Count == 0)
			return 0;
		if (_focusVisualRowHint >= 0 && _focusVisualRowHint < rows.Count) {
			var hinted = rows[_focusVisualRowHint];
			if (hinted.Line == _focusLine && _focusColumn >= hinted.StartCol && _focusColumn <= hinted.EndCol)
				return _focusVisualRowHint;
		}
		int row = GetRowOfPosition(_focusLine, _focusColumn, preferNextAtBoundary: true);
		_focusVisualRowHint = row;
		return row;
	}

	private double XForRowColumn(WrapRow row, int col)
	{
		string text = GetLineText(row.Line);
		int clamped = Math.Clamp(col, row.StartCol, row.EndCol);
		int vis = clamped == row.StartCol
			? row.StartVis
			: AdvanceVisualColumns(text, row.StartCol, clamped, row.StartVis);
		return _textStartX + (row.Indent + (vis - row.StartVis)) * _charWidth;
	}

	private int ColumnFromRowVisualOffset(WrapRow row, double offset)
	{
		string text = GetLineText(row.Line);
		if (offset <= row.Indent)
			return row.StartCol;
		double targetVis = row.StartVis + (offset - row.Indent);
		int col = ColumnFromVisualColumn(text, targetVis);
		return Math.Clamp(col, row.StartCol, row.EndCol);
	}

	private int RowAtY(double y) => GetRowAtY(y);

	private void EnsureWrapLayoutForMeasure(double width)
	{
		if (WordWrap && width > 0 && !double.IsNaN(width) && !double.IsInfinity(width))
			EnsureWrapLayout(width);
		else
			EnsureWrapLayout(0);
	}

	private BraceMatcher GetBraceMatcher()
	{
		if (_braceMatcher is not null)
			return _braceMatcher;
		var doc = Document;
		_braceMatcher = doc is null
			? BraceMatcher.Empty
			: BraceMatcher.Build(doc.Lines, doc.Language);
		return _braceMatcher;
	}

	private int LineCount => Document?.Lines?.Count ?? 0;

	private string GetLineText(int lineIndex)
	{
		var lines = Document?.Lines;
		if (lines is null || lineIndex < 0 || lineIndex >= lines.Count)
			return string.Empty;
		return lines[lineIndex] ?? string.Empty;
	}

	private int GetLineLength(int lineIndex) => GetLineText(lineIndex).Length;

	private double ComputeContentWidth()
	{
		if (WordWrap) {
			var layout = EnsureWrapLayout();
			return Math.Max(0, layout.LayoutWidth);
		}
		return _textStartX + _maxVisualColumns * _charWidth + TextRightPadding;
	}

	private double ComputeContentHeight()
	{
		var layout = EnsureWrapLayout();
		double totalScale = layout.RowTopScales.Length > 0 ? layout.RowTopScales[^1] : layout.Rows.Count;
		return TopPadding + totalScale * _lineHeight + BottomPadding;
	}

	// ---------------------------------------------------------------------
	// Search match indexing
	// ---------------------------------------------------------------------

	private void RebuildMatchIndex()
	{
		_matchesByLine.Clear();
		var doc = Document;
		var matches = SearchMatches;
		if (doc is null || matches is null || matches.Count == 0)
			return;
		var lines = doc.Lines;
		if (lines is null)
			return;
		int lineCount = lines.Count;
		if (lineCount == 0)
			return;
		for (int index = 0; index < matches.Count; index++) {
			var m = matches[index];
			if (m.Length <= 0)
				continue;
			int startLine;
			int startCol;
			if (m.Line >= 0 && m.Line < lineCount) {
				startLine = m.Line;
				string s = lines[startLine] ?? string.Empty;
				startCol = m.Column >= 0 && m.Column <= s.Length
					? m.Column
					: Math.Clamp(m.Start - GetLineStart(doc, startLine), 0, s.Length);
			}
			else {
				startLine = FindLineIndexForOffset(doc, m.Start);
				string s = lines[startLine] ?? string.Empty;
				startCol = Math.Clamp(m.Start - GetLineStart(doc, startLine), 0, s.Length);
			}
			int endOffset = m.Start + m.Length;
			int endLine = FindLineIndexForOffset(doc, endOffset);
			string endText = lines[Math.Clamp(endLine, 0, lineCount - 1)] ?? string.Empty;
			int endCol = Math.Clamp(endOffset - GetLineStart(doc, endLine), 0, endText.Length);
			if (endLine < startLine) {
				endLine = startLine;
				endCol = startCol;
			}
			var span = new MatchSpan(startLine, startCol, endLine, endCol, index);
			for (int l = startLine; l <= endLine; l++) {
				if (!_matchesByLine.TryGetValue(l, out var list)) {
					list = new List<MatchSpan>(2);
					_matchesByLine[l] = list;
				}
				list.Add(span);
			}
		}
	}

	private static int GetLineStart(HighlightedDocument doc, int lineIndex)
	{
		var lines = doc.Lines;
		if (lines is null || lines.Count == 0)
			return 0;
		lineIndex = Math.Clamp(lineIndex, 0, lines.Count - 1);
		var hl = doc.HighlightedLines;
		if (hl is not null && hl.Count == lines.Count)
			return hl[lineIndex].Start;
		int pos = 0;
		for (int i = 0; i < lineIndex; i++)
			pos += (lines[i]?.Length ?? 0) + 1;
		return pos;
	}

	private static int FindLineIndexForOffset(HighlightedDocument doc, int offset)
	{
		var lines = doc.Lines;
		if (lines is null)
			return 0;
		int count = lines.Count;
		if (count == 0)
			return 0;
		if (offset < 0)
			offset = 0;
		var hl = doc.HighlightedLines;
		if (hl is not null && hl.Count == count) {
			int lo = 0, hi = count - 1, ans = 0;
			while (lo <= hi) {
				int mid = (lo + hi) / 2;
				if (hl[mid].Start <= offset) {
					ans = mid;
					lo = mid + 1;
				}
				else {
					hi = mid - 1;
				}
			}
			return ans;
		}
		int pos = 0;
		for (int i = 0; i < count; i++) {
			int end = pos + (lines[i]?.Length ?? 0);
			if (offset <= end)
				return i;
			pos = end + 1;
		}
		return count - 1;
	}

	// ---------------------------------------------------------------------
	// Visual column helpers (tabs expand to 4-column stops visually only)
	// ---------------------------------------------------------------------

	private int AdvanceVisualColumns(string text, int from, int to, int visCol)
	{
		if (from < 0)
			from = 0;
		if (to > text.Length)
			to = text.Length;
		for (int i = from; i < to; i++) {
			if (text[i] == '\t')
				visCol += TabSize - (visCol % TabSize);
			else
				visCol++;
		}
		return visCol;
	}

	private int VisualColumnOf(string text, int logicalColumn)
	{
		logicalColumn = Math.Clamp(logicalColumn, 0, text.Length);
		return AdvanceVisualColumns(text, 0, logicalColumn, 0);
	}

	private int ColumnFromVisualColumn(string text, double targetVis)
	{
		if (targetVis <= 0 || text.Length == 0)
			return 0;
		double vis = 0;
		for (int i = 0; i < text.Length; i++) {
			int w = text[i] == '\t' ? TabSize - ((int)vis % TabSize) : 1;
			if (targetVis < vis + w) {
				return targetVis >= vis + w * 0.5 ? i + 1 : i;
			}
			vis += w;
		}
		return text.Length;
	}

	// ---------------------------------------------------------------------
	// Caret / selection movement
	// ---------------------------------------------------------------------

	private void GetSelectionNormalized(out int startLine, out int startCol, out int endLine, out int endCol)
	{
		if (_anchorLine < _focusLine || (_anchorLine == _focusLine && _anchorColumn <= _focusColumn)) {
			startLine = _anchorLine;
			startCol = _anchorColumn;
			endLine = _focusLine;
			endCol = _focusColumn;
		}
		else {
			startLine = _focusLine;
			startCol = _focusColumn;
			endLine = _anchorLine;
			endCol = _anchorColumn;
		}
	}

	private void SetFocusInternal(int line, int column, bool clearSelection, bool ensureVisible, int visualRowHint = -1)
	{
		int lineCount = LineCount;
		if (lineCount <= 0) {
			ResetCaretState();
			_surface.InvalidateVisual();
			return;
		}
		line = Math.Clamp(line, 0, lineCount - 1);
		column = Math.Clamp(column, 0, GetLineLength(line));
		if (clearSelection) {
			_boxSelection = false;
		}
		_semanticReferenceCache = null;
		_semanticReferenceKey = null;
		_focusLine = line;
		_focusColumn = column;
		if (clearSelection) {
			_anchorLine = line;
			_anchorColumn = column;
		}
		_desiredVisColumn = -1;
		_focusVisualRowHint = visualRowHint;
		SyncCaretProperties();
		if (ensureVisible)
			EnsureCaretVisible();
		_surface.InvalidateVisual();
	}

	private void MoveHorizontal(int direction, bool extend)
	{
		var doc = Document;
		if (doc is null || doc.Lines.Count == 0)
			return;
		if (!extend && HasSelection) {
			GetSelectionNormalized(out int sl, out int sc, out int el, out int ec);
			if (direction < 0)
				SetFocusInternal(sl, sc, clearSelection: true, ensureVisible: true);
			else
				SetFocusInternal(el, ec, clearSelection: true, ensureVisible: true);
			return;
		}
		int line = _focusLine;
		int col = Math.Clamp(_focusColumn, 0, GetLineLength(line));
		int len = GetLineLength(line);
		if (direction < 0) {
			if (col > 0) {
				col--;
			}
			else if (line > 0) {
				line--;
				col = GetLineLength(line);
			}
			else {
				if (!extend)
					SetFocusInternal(line, col, clearSelection: true, ensureVisible: true);
				return;
			}
		}
		else {
			if (col < len) {
				col++;
			}
			else if (line < doc.Lines.Count - 1) {
				line++;
				col = 0;
			}
			else {
				if (!extend)
					SetFocusInternal(line, col, clearSelection: true, ensureVisible: true);
				return;
			}
		}
		if (line == _focusLine && col == _focusColumn && extend) {
			_surface.InvalidateVisual();
			return;
		}
		SetFocusInternal(line, col, clearSelection: !extend, ensureVisible: true);
	}

	private void MoveHorizontalWord(int direction, bool extend)
	{
		var doc = Document;
		if (doc is null || doc.Lines.Count == 0)
			return;
		if (!extend && HasSelection) {
			GetSelectionNormalized(out int sl, out int sc, out int el, out int ec);
			if (direction < 0)
				SetFocusInternal(sl, sc, clearSelection: true, ensureVisible: true);
			else
				SetFocusInternal(el, ec, clearSelection: true, ensureVisible: true);
			return;
		}
		int line = Math.Clamp(_focusLine, 0, doc.Lines.Count - 1);
		int col = Math.Clamp(_focusColumn, 0, GetLineLength(line));
		if (direction > 0) {
			string text = GetLineText(line);
			if (col < text.Length && !char.IsWhiteSpace(text[col])) {
				if (IsIdentifierChar(text[col])) {
					while (col < text.Length && IsIdentifierChar(text[col]))
						col++;
				}
				else {
					while (col < text.Length && !char.IsWhiteSpace(text[col]) && !IsIdentifierChar(text[col]))
						col++;
				}
			}
			else {
				// Skip whitespace (including line breaks) to the next token, then to its end.
				while (true) {
					text = GetLineText(line);
					if (col < text.Length) {
						if (char.IsWhiteSpace(text[col])) {
							col++;
							continue;
						}
						break;
					}
					if (line >= doc.Lines.Count - 1)
						break;
					line++;
					col = 0;
				}
				text = GetLineText(line);
				if (col < text.Length) {
					if (IsIdentifierChar(text[col])) {
						while (col < text.Length && IsIdentifierChar(text[col]))
							col++;
					}
					else {
						while (col < text.Length && !char.IsWhiteSpace(text[col]) && !IsIdentifierChar(text[col]))
							col++;
					}
				}
			}
		}
		else {
			string text = GetLineText(line);
			if (col > 0 && !char.IsWhiteSpace(text[col - 1])) {
				if (IsIdentifierChar(text[col - 1])) {
					while (col > 0 && IsIdentifierChar(text[col - 1]))
						col--;
				}
				else {
					while (col > 0 && !char.IsWhiteSpace(text[col - 1]) && !IsIdentifierChar(text[col - 1]))
						col--;
				}
			}
			else {
				// Skip whitespace (including line breaks) to the previous token, then to its start.
				while (true) {
					if (col > 0) {
						if (char.IsWhiteSpace(text[col - 1])) {
							col--;
							continue;
						}
						break;
					}
					if (line <= 0)
						break;
					line--;
					col = GetLineLength(line);
					text = GetLineText(line);
				}
				if (col > 0) {
					if (IsIdentifierChar(text[col - 1])) {
						while (col > 0 && IsIdentifierChar(text[col - 1]))
							col--;
					}
					else {
						while (col > 0 && !char.IsWhiteSpace(text[col - 1]) && !IsIdentifierChar(text[col - 1]))
							col--;
					}
				}
			}
		}
		if (line == _focusLine && col == _focusColumn && extend) {
			_surface.InvalidateVisual();
			return;
		}
		SetFocusInternal(line, col, clearSelection: !extend, ensureVisible: true);
	}

	private void MoveVertical(int delta, bool extend)
	{
		var doc = Document;
		int lineCount = doc?.Lines.Count ?? 0;
		if (doc is null || lineCount == 0)
			return;
		var layout = EnsureWrapLayout();
		var rows = layout.Rows;
		if (rows.Count == 0)
			return;
		int currentRowIndex = GetFocusRowIndex();
		int currentLine = Math.Clamp(_focusLine, 0, lineCount - 1);
		int currentColumn = Math.Clamp(_focusColumn, 0, GetLineLength(currentLine));
		int desired = _desiredVisColumn;
		if (desired < 0) {
			var currentRow = rows[Math.Clamp(currentRowIndex, 0, rows.Count - 1)];
			if (currentRow.Line != currentLine) {
				currentLine = currentRow.Line;
				currentColumn = currentRow.StartCol;
			}
			int vis = VisualColumnOf(GetLineText(currentLine), currentColumn);
			desired = (int)Math.Round((double)(currentRow.Indent + (vis - currentRow.StartVis)));
		}
		int targetRowIndex = Math.Clamp(currentRowIndex + delta, 0, rows.Count - 1);
		if (targetRowIndex == currentRowIndex && !extend) {
			_desiredVisColumn = desired;
			return;
		}
		var targetRow = rows[targetRowIndex];
		int newCol = ColumnFromRowVisualOffset(targetRow, desired);
		SetFocusInternal(targetRow.Line, newCol, clearSelection: !extend, ensureVisible: true, visualRowHint: targetRowIndex);
		_desiredVisColumn = desired;
	}

	private void MoveToLineBoundary(bool end, bool extend)
	{
		if (LineCount <= 0)
			return;
		var layout = EnsureWrapLayout();
		var rows = layout.Rows;
		if (rows.Count == 0)
			return;
		int rowIndex = GetFocusRowIndex();
		var row = rows[Math.Clamp(rowIndex, 0, rows.Count - 1)];
		int colBoundary = end ? row.EndCol : row.StartCol;
		SetFocusInternal(row.Line, colBoundary, clearSelection: !extend, ensureVisible: true, visualRowHint: rowIndex);
	}

	private void MoveToHome(bool extend)
	{
		if (LineCount <= 0)
			return;
		var layout = EnsureWrapLayout();
		var rows = layout.Rows;
		if (rows.Count == 0)
			return;
		int rowIndex = GetFocusRowIndex();
		var row = rows[Math.Clamp(rowIndex, 0, rows.Count - 1)];
		int firstRowIndex = GetRowOfPosition(row.Line, 0, preferNextAtBoundary: false);
		if (rowIndex > firstRowIndex) {
			SetFocusInternal(row.Line, row.StartCol, clearSelection: !extend, ensureVisible: true, visualRowHint: rowIndex);
			return;
		}
		string text = GetLineText(row.Line);
		int firstNonWs = 0;
		while (firstNonWs < text.Length && (text[firstNonWs] == ' ' || text[firstNonWs] == '\t'))
			firstNonWs++;
		int current = _focusLine == row.Line ? _focusColumn : row.StartCol;
		int target;
		if (firstNonWs == 0)
			target = 0;
		else if (current == firstNonWs)
			target = 0;
		else if (current == 0)
			target = firstNonWs;
		else
			target = firstNonWs;
		SetFocusInternal(row.Line, target, clearSelection: !extend, ensureVisible: true, visualRowHint: rowIndex);
	}

	private void MoveToDocumentBoundary(bool end, bool extend)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		int last = lineCount - 1;
		int line = end ? last : 0;
		int col = end ? GetLineLength(last) : 0;
		SetFocusInternal(line, col, clearSelection: !extend, ensureVisible: true);
	}

	// ---------------------------------------------------------------------
	// Scrolling
	// ---------------------------------------------------------------------

	private double EffectiveViewportHeight()
	{
		double v = _scrollViewer.Viewport.Height;
		if (v > 0 && double.IsFinite(v))
			return v;
		double b = _scrollViewer.Bounds.Height;
		return b > 0 && double.IsFinite(b) ? b : 0;
	}

	private double EffectiveViewportWidth()
	{
		double v = _scrollViewer.Viewport.Width;
		if (v > 0 && double.IsFinite(v))
			return v;
		double b = _scrollViewer.Bounds.Width;
		return b > 0 && double.IsFinite(b) ? b : 0;
	}

	private void ApplyScrollToLine(int line, int? column, bool center)
	{
		double vh = EffectiveViewportHeight();
		if (vh <= 0)
			return;
		double lineTop;
		double lineBottom;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return;
		line = Math.Clamp(line, 0, Math.Max(0, LineCount - 1));
		int rowIndex = column is { } c
			? GetRowOfPosition(line, c, preferNextAtBoundary: true)
			: FirstRowOfLine(line);
		rowIndex = Math.Clamp(rowIndex, 0, layout.Rows.Count - 1);
		lineTop = GetRowTop(layout, rowIndex);
		lineBottom = lineTop + GetRowHeight(layout, rowIndex);
		var offset = _scrollViewer.Offset;
		double maxY = Math.Max(0, ComputeContentHeight() - vh);
		double targetY;
		if (center)
			targetY = lineTop + GetRowHeight(layout, rowIndex) / 2 - vh / 2;
		else if (lineTop < offset.Y)
			targetY = lineTop;
		else if (lineBottom > offset.Y + vh)
			targetY = lineBottom - vh;
		else
			targetY = offset.Y;
		targetY = Math.Clamp(targetY, 0, maxY);
		// If the ScrollViewer has not yet measured the current content size, defer until layout updates the extent.
		double currentExtent = _scrollViewer.Extent.Height;
		double currentMaxScrollY = currentExtent > 0 ? Math.Max(0, currentExtent - vh) : maxY;
		if (targetY > currentMaxScrollY + 0.5) {
			_pendingScroll = (line, column, center);
			return;
		}
		if (Math.Abs(targetY - offset.Y) > 0.01) {
			double x = WordWrap ? 0 : offset.X;
			_scrollViewer.Offset = new Vector(x, targetY);
		}
		_surface.InvalidateVisual();
	}

	private void EnsureCaretVisible()
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return;
		double vh = EffectiveViewportHeight();
		double vw = EffectiveViewportWidth();
		if (vh <= 0 || vw <= 0)
			return;
		int line = Math.Clamp(_focusLine, 0, lineCount - 1);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return;
		int rowIndex = Math.Clamp(GetFocusRowIndex(), 0, layout.Rows.Count - 1);
		double rowTop = GetRowTop(layout, rowIndex);
		double rowBottom = rowTop + GetRowHeight(layout, rowIndex);
		var offset = _scrollViewer.Offset;
		double newY = offset.Y;
		if (rowTop < offset.Y)
			newY = rowTop;
		else if (rowBottom > offset.Y + vh)
			newY = rowBottom - vh;
		newY = Math.Clamp(newY, 0, Math.Max(0, ComputeContentHeight() - vh));
		double extentHeight = _scrollViewer.Extent.Height;
		double currentMaxY = extentHeight > 0 ? Math.Max(0, extentHeight - vh) : 0;
		if (newY > currentMaxY + 0.5) {
			// Content is taller than the last measured extent; finish scrolling after layout.
			_pendingScroll = (line, _focusColumn, false);
			newY = currentMaxY;
		}

		double newX = WordWrap ? 0 : offset.X;
		if (!WordWrap) {
			string text = GetLineText(line);
			int visCol = VisualColumnOf(text, _focusColumn);
			double caretX = _textStartX + visCol * _charWidth;
			double screenX = caretX - offset.X;
			double minScreenX = _gutterWidth + TextLeftPadding * 0.5;
			double maxScreenX = vw - _charWidth - 12;
			if (maxScreenX < minScreenX)
				maxScreenX = minScreenX;
			if (screenX < minScreenX)
				newX = caretX - minScreenX;
			else if (screenX > maxScreenX)
				newX = caretX - maxScreenX;
			newX = Math.Clamp(newX, 0, Math.Max(0, ComputeContentWidth() - vw));
		}

		if (Math.Abs(newX - offset.X) > 0.01 || Math.Abs(newY - offset.Y) > 0.01)
			_scrollViewer.Offset = new Vector(newX, newY);
	}

	private void OnScrollViewerScrollChanged(object? sender, ScrollChangedEventArgs e)
	{
		SyncViewportConstraints();
		OnViewportSizeChanged();
		if (_pendingScroll is { } pending) {
			_pendingScroll = null;
			_pendingVerticalOffset = -1;
			if (EffectiveViewportHeight() > 0)
				ApplyScrollToLine(pending.Line, pending.Column, pending.Center);
		}
		else if (_pendingVerticalOffset >= 0 && _scrollViewer.Extent.Height > 0 && EffectiveViewportHeight() > 0) {
			double target = Math.Clamp(_pendingVerticalOffset, 0, Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height));
			_pendingVerticalOffset = -1;
			_scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, target);
		}
		if (_activeTooltip is not null || _pendingHover is not null)
			HideSymbolTooltip();
		_surface.InvalidateVisual();
	}

	private void OnViewportSizeChanged()
	{
		if (_surface is null || !WordWrap)
			return;
		double width = EffectiveViewportWidth();
		if (!(width > 0) || double.IsNaN(width) || double.IsInfinity(width)) {
			width = _scrollViewer.Bounds.Width;
			if (!(width > 0) || double.IsNaN(width) || double.IsInfinity(width))
				return;
		}
		if (_wrapLayout is null || Math.Abs(_wrapLayout.LayoutWidth - width) > 0.5) {
			_wrapLayout = null;
			_focusVisualRowHint = -1;
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
	}

	private void OnScrollViewerPointerWheelChanged(object? sender, PointerWheelEventArgs e)
	{
		if (!MouseWheelZoomEnabled)
			return;
		if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
			return;
		if (e.Delta.Y > 0)
			ZoomIn();
		else if (e.Delta.Y < 0)
			ZoomOut();
		e.Handled = true;
	}

	private void SyncViewportConstraints()
	{
		if (_surface is null)
			return;
		double w = _scrollViewer.Viewport.Width;
		double h = _scrollViewer.Viewport.Height;
		if (!(w > 0) || !double.IsFinite(w))
			w = _scrollViewer.Bounds.Width;
		if (!(h > 0) || !double.IsFinite(h))
			h = _scrollViewer.Bounds.Height;
		if (w > 0 && Math.Abs(_surface.MinWidth - w) > 0.01)
			_surface.MinWidth = w;
		if (h > 0 && Math.Abs(_surface.MinHeight - h) > 0.01)
			_surface.MinHeight = h;
	}

	// ---------------------------------------------------------------------
	// Keyboard
	// ---------------------------------------------------------------------

	protected override void OnKeyDown(KeyEventArgs e)
	{
		if (HandleKey(e)) {
			e.Handled = true;
			if (_activeTooltip is not null || _pendingHover is not null)
				HideSymbolTooltip();
		}
		else
			base.OnKeyDown(e);
	}

	private bool HandleKey(KeyEventArgs e)
	{
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
		switch (e.Key) {
			case Key.Left:
				if (ctrl)
					MoveHorizontalWord(-1, shift);
				else
					MoveHorizontal(-1, shift);
				return true;
			case Key.Right:
				if (ctrl)
					MoveHorizontalWord(1, shift);
				else
					MoveHorizontal(1, shift);
				return true;
			case Key.Up:
				MoveVertical(-1, shift);
				return true;
			case Key.Down:
				MoveVertical(1, shift);
				return true;
			case Key.Home:
				if (ctrl)
					MoveToDocumentBoundary(false, shift);
				else
					MoveToHome(shift);
				return true;
			case Key.End:
				if (ctrl)
					MoveToDocumentBoundary(true, shift);
				else
					MoveToLineBoundary(true, shift);
				return true;
			case Key.PageUp:
			case Key.PageDown: {
				double vh = EffectiveViewportHeight();
				int pageLines = Math.Max(1, (int)Math.Floor(vh / _lineHeight) - 1);
				MoveVertical(e.Key == Key.PageUp ? -pageLines : pageLines, shift);
				return true;
			}
			case Key.A:
				if (ctrl) {
					SelectAll();
					return true;
				}
				break;
			case Key.C:
				if (ctrl) {
					CopySelectionToClipboard();
					return true;
				}
				break;
			case Key.W:
				if (ctrl) {
					SelectWord(_focusLine, _focusColumn);
					return true;
				}
				break;
			case Key.G:
				if (ctrl && !shift) {
					GoToLineRequested?.Invoke(this, EventArgs.Empty);
					return true;
				}
				break;
			case Key.OemCloseBrackets:
				if (ctrl) {
					if (shift)
						SelectToMatchingBrace();
					else
						JumpToMatchingBrace();
					return true;
				}
				break;
			case Key.OemPlus:
			case Key.Add:
				if (ctrl) {
					ZoomIn();
					return true;
				}
				break;
			case Key.OemPeriod:
				if (ctrl && shift) {
					ZoomIn();
					return true;
				}
				break;
			case Key.OemMinus:
			case Key.Subtract:
				if (ctrl) {
					ZoomOut();
					return true;
				}
				break;
			case Key.OemComma:
				if (ctrl && shift) {
					ZoomOut();
					return true;
				}
				break;
			case Key.D0:
			case Key.NumPad0:
				if (ctrl) {
					ResetZoom();
					return true;
				}
				break;
			case Key.Escape:
				if (HasSelection)
					ClearSelection();
				// Do not consume Escape so window-level handlers (e.g. closing find) still run.
				return false;
		}
		return false;
	}

	private void CopySelectionToClipboard()
	{
		string text = GetCopyText();
		if (string.IsNullOrEmpty(text))
			return;
		if (ClipboardWriter is { } writer) {
			try {
				var writerTask = writer(text);
				if (writerTask is not null)
					_ = ObserveClipboardAsync(writerTask);
			}
			catch {
				// Clipboard writer failures are ignored, matching the real clipboard path.
			}
			return;
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is null)
			return;
		try {
			var task = clipboard.SetTextAsync(text);
			if (task is not null)
				_ = ObserveClipboardAsync(task);
		}
		catch {
			// Clipboard access can be unavailable (e.g. headless without clipboard); ignore.
		}
	}

	private static async Task ObserveClipboardAsync(Task task)
	{
		try {
			await task.ConfigureAwait(false);
		}
		catch {
			// Ignore clipboard failures.
		}
	}

	// ---------------------------------------------------------------------
	// Mouse
	// ---------------------------------------------------------------------

	private bool IsInGlyphMargin(Point p, out int line)
	{
		line = 0;
		if (_glyphMarginWidth <= 0)
			return false;
		double offX = Math.Max(0, _scrollViewer.Offset.X);
		if (p.X < offX || p.X >= offX + _glyphMarginWidth)
			return false;
		int lineCount = LineCount;
		if (lineCount <= 0)
			return false;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return false;
		int row = GetRowAtY(p.Y);
		line = layout.Rows[row].Line;
		return true;
	}

	private bool IsInGutter(Point p, out int line)
	{
		line = 0;
		if (_gutterWidth <= 0)
			return false;
		double offX = Math.Max(0, _scrollViewer.Offset.X);
		if (p.X < offX + _glyphMarginWidth || p.X >= offX + _gutterWidth)
			return false;
		int lineCount = LineCount;
		if (lineCount <= 0)
			return false;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return false;
		int row = GetRowAtY(p.Y);
		line = layout.Rows[row].Line;
		return true;
	}

	private int HitTestLine(Point p)
	{
		int lineCount = LineCount;
		if (lineCount <= 0)
			return 0;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return 0;
		int row = GetRowAtY(p.Y);
		return layout.Rows[row].Line;
	}

	private (int Line, int Column) HitTestText(Point p) => HitTestText(p, out _);

	private (int Line, int Column) HitTestText(Point p, out int visualRow)
	{
		visualRow = 0;
		int lineCount = LineCount;
		if (lineCount <= 0)
			return (0, 0);
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return (0, 0);
		int hitRow = GetRowAtY(p.Y);
		visualRow = hitRow;
		var row = layout.Rows[hitRow];
		double offset = (p.X - _textStartX) / _charWidth;
		if (double.IsNaN(offset))
			offset = 0;
		int col = ColumnFromRowVisualOffset(row, offset);
		return (row.Line, col);
	}

	private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

	private static string? GetWordAt(string text, int column)
	{
		if (string.IsNullOrEmpty(text))
			return null;
		return TryGetWordSpan(text, column, out int start, out int end)
			? text.Substring(start, end - start)
			: null;
	}

	private static bool TryGetWordSpan(string text, int column, out int start, out int end)
	{
		start = end = 0;
		if (string.IsNullOrEmpty(text))
			return false;
		int pos = Math.Clamp(column, 0, text.Length);
		int probe = pos;
		if (probe >= text.Length || !IsIdentifierChar(text[probe])) {
			if (probe > 0 && IsIdentifierChar(text[probe - 1]))
				probe--;
			else
				return false;
		}
		if (probe < 0 || probe >= text.Length || !IsIdentifierChar(text[probe]))
			return false;
		start = probe;
		while (start > 0 && IsIdentifierChar(text[start - 1]))
			start--;
		end = probe;
		while (end < text.Length && IsIdentifierChar(text[end]))
			end++;
		return true;
	}

	private HoverTarget? ResolveHoverTarget(int line, int column)
	{
		if (TryGetUriAt(line, column, out var uriSpan))
			return new HoverTarget(line, uriSpan.Start, uriSpan.Start + uriSpan.Length, IsUrl: true);
		if (TryGetWordSpan(GetLineText(line), column, out int start, out int end))
			return new HoverTarget(line, start, end, IsUrl: false);
		return null;
	}

	private Cursor? GetNavigationCursor(ref Cursor? cache, StandardCursorType type)
	{
		if (cache is not null)
			return cache;
		try {
			cache = new Cursor(type);
		}
		catch {
			return null;
		}
		return cache;
	}

	private void UpdateNavigationCursor(PointerEventArgs e)
	{
		bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
		if (!ctrl) {
			if (_navigationCursorActive) {
				_navigationCursorActive = false;
				_surface.Cursor = null;
			}
			return;
		}
		var p = e.GetPosition(_surface);
		if (DisplayUrlsAsHyperlinks && GetUriAtPoint(p) is not null) {
			_navigationCursorActive = true;
			_surface.Cursor = GetNavigationCursor(ref _handCursor, StandardCursorType.Hand);
			return;
		}
		var hit = HitTestText(p);
		string? word = GetWordAt(GetLineText(hit.Line), hit.Column);
		_navigationCursorActive = true;
		if (word is not null)
			_surface.Cursor = GetNavigationCursor(ref _handCursor, StandardCursorType.Hand);
		else
			_surface.Cursor = GetNavigationCursor(ref _ibeamCursor, StandardCursorType.Ibeam);
	}

	private void UpdateHoverState(PointerEventArgs e)
	{
		var p = e.GetPosition(_surface);
		if (_dragMode == DragMode.None && IsInGlyphMargin(p, out int glyphLine)) {
			HandleGlyphHover(glyphLine);
			return;
		}
		CancelGlyphHover();
		if (_glyphTooltipPopup is { IsOpen: true } && !_pointerInGlyphPopup)
			_glyphTooltipHideTimer?.Start();
		if (_hoveredGlyphLine is not null && !_pointerInGlyphPopup)
			_hoveredGlyphLine = null;
		if ((e.KeyModifiers & KeyModifiers.Control) != 0 || _dragMode != DragMode.None) {
			CancelHover();
			if (_activeTooltip is not null)
				HideSymbolTooltip();
			return;
		}
		var hit = HitTestText(p);
		HoverTarget? target = ResolveHoverTarget(hit.Line, hit.Column);
		if (_activeTooltip is not null) {
			// Keep the tooltip open while the pointer stays on the same word/URL (small
			// movements change the column within the same symbol); moving to another symbol
			// closes it and starts a new hover delay for that symbol.
			if (target is { } active && _activeTooltipTarget == active)
				return;
			HideSymbolTooltip();
		}
		if (target is null || (target.Value.IsUrl == false && SymbolTooltipProvider is null)) {
			CancelHover();
			return;
		}
		if (_pendingHover is { } pending && pending.Line == hit.Line && pending.Column == hit.Column)
			return;
		_pendingHover = (hit.Line, hit.Column, p);
		_hoverTimer.Stop();
		_hoverTimer.Start();
	}

	private void OnHoverTimerTick(object? sender, EventArgs e)
	{
		_hoverTimer.Stop();
		if (_pendingHover is not { } pending)
			return;
		if (_dragMode != DragMode.None)
			return;
		var target = ResolveHoverTarget(pending.Line, pending.Column);
		if (target is null) {
			_pendingHover = null;
			return;
		}
		if (target.Value.IsUrl && TryGetUriAt(pending.Line, pending.Column, out var uriSpan)) {
			ShowSymbolTooltip(new SymbolTooltipInfo(uriSpan.Text, "URL", null, null, 0, null, 0, Localization.T("Ctrl+Click to open")), target);
			return;
		}
		if (SymbolTooltipProvider is null)
			return;
		var info = GetTooltipForPosition(pending.Line, pending.Column);
		if (info is null)
			return;
		ShowSymbolTooltip(info, target);
	}

	private void ShowSymbolTooltip(SymbolTooltipInfo info, HoverTarget? target = null)
	{
		if (_tooltipPopup is null || _tooltipHeaderText is null || _tooltipKindText is null ||
			_tooltipFullNameText is null || _tooltipTokenText is null ||
			_tooltipDeclarationText is null || _tooltipDocumentationText is null || _tooltipHintText is null)
			return;
		_activeTooltip = info;
		_activeTooltipTarget = target;
		_pendingHover = null;
		_tooltipHeaderText.Text = info.Header;
		string kindLine = info.Kind;
		if (!string.IsNullOrEmpty(info.ContainingType))
			kindLine = string.Format(Localization.T("{0} in {1}"), kindLine, info.ContainingType);
		_tooltipKindText.Text = kindLine;
		_tooltipKindText.IsVisible = !string.IsNullOrEmpty(kindLine);
		bool hasFullName = !string.IsNullOrEmpty(info.FullName) && !string.Equals(info.FullName, info.Header, StringComparison.Ordinal);
		_tooltipFullNameText.Text = hasFullName ? info.FullName : string.Empty;
		_tooltipFullNameText.IsVisible = hasFullName;
		bool hasToken = info.Token != 0;
		_tooltipTokenText.Text = hasToken ? string.Format(Localization.T("Token: 0x{0:X8}"), info.Token) : string.Empty;
		_tooltipTokenText.IsVisible = hasToken;
		bool hasDeclaration = info.DeclarationLine > 0;
		_tooltipDeclarationText.Text = hasDeclaration
			? (string.IsNullOrEmpty(info.DeclarationText)
				? string.Format(Localization.T("Line {0}"), info.DeclarationLine)
				: string.Format(Localization.T("Line {0}: {1}"), info.DeclarationLine, info.DeclarationText))
			: string.Empty;
		_tooltipDeclarationText.IsVisible = hasDeclaration;
		bool hasDocumentation = !string.IsNullOrWhiteSpace(info.Documentation);
		_tooltipDocumentationText.Text = hasDocumentation ? info.Documentation : string.Empty;
		_tooltipDocumentationText.IsVisible = hasDocumentation;
		_tooltipHintText.Text = info.Hint;
		_tooltipHintText.IsVisible = !string.IsNullOrEmpty(info.Hint);
		_tooltipPopup.PlacementTarget = _surface;
		_tooltipPopup.IsOpen = true;
	}

	private void CancelHover()
	{
		if (_hoverTimer is not null)
			_hoverTimer.Stop();
		_pendingHover = null;
	}

	private void OnSurfacePointerExited(object? sender, PointerEventArgs e)
	{
		CancelGlyphHover();
		// Keep the glyph tooltip open briefly so the pointer can cross into its action buttons.
		// The hide timer is cancelled when the popup receives PointerEntered.
		if (_glyphTooltipPopup is { IsOpen: true } && !_pointerInGlyphPopup)
			_glyphTooltipHideTimer?.Start();
		_hoveredGlyphLine = null;
		if (_dragMode == DragMode.None) {
			CancelHover();
			if (_activeTooltip is not null)
				HideSymbolTooltip();
		}
	}

	private void OnPointerPressedTunnelForContext(object? sender, PointerPressedEventArgs e)
	{
		var point = e.GetCurrentPoint(_surface);
		if (!point.Properties.IsRightButtonPressed)
			return;
		var p = e.GetPosition(_surface);
		ContextInGlyphMargin = IsInGlyphMargin(p, out _);
		var hit = HitTestText(p);
		_contextLine = hit.Line;
		_contextColumn = hit.Column;
		_hasContextPosition = true;
	}

	private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
	{
		var point = e.GetCurrentPoint(_surface);
		if (point.Properties.IsRightButtonPressed) {
			OnPointerPressedTunnelForContext(sender, e);
			return;
		}
		if (!point.Properties.IsLeftButtonPressed)
			return;
		if (_activeTooltip is not null || _pendingHover is not null)
			HideSymbolTooltip();
		else
			CancelHover();
		Focus(NavigationMethod.Pointer);
		int lineCount = LineCount;
		if (lineCount <= 0) {
			e.Handled = true;
			return;
		}
		var p = e.GetPosition(_surface);
		bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
		bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
		_pointerClickCount = e.ClickCount;
		if (IsInGlyphMargin(p, out int glyphLine)) {
			_dragMode = DragMode.None;
			int line1 = glyphLine + 1;
			var marker = GetGlyphMarkerAtLine(line1);
			var args = new CodeGlyphClickEventArgs(line1, 0, e.ClickCount >= 2, false, marker);
			if (e.ClickCount >= 2)
				GlyphMarginDoubleClicked?.Invoke(this, args);
			else
				GlyphMarginClicked?.Invoke(this, args);
			e.Handled = true;
			return;
		}
		if (ctrl) {
			var hit = HitTestText(p, out _);
			if (DisplayUrlsAsHyperlinks && TryGetUriAt(hit.Line, hit.Column, out var uriSpan)) {
				try { UriOpenRequested?.Invoke(this, new Uri(uriSpan.Text)); }
				catch { }
				e.Handled = true;
				return;
			}
			string lineText = GetLineText(hit.Line);
			string? word = GetWordAt(lineText, hit.Column);
			NavigationRequested?.Invoke(this, new CodeNavigationRequest(hit.Line, hit.Column, lineText, word));
			e.Handled = true;
			return;
		}
		if (IsInSelectionMargin(p, out int marginLine)) {
			SelectWholeLine(marginLine);
			e.Pointer.Capture(_surface);
			e.Handled = true;
			return;
		}
		if (IsInGutter(p, out int gutterLine)) {
			string text = GetLineText(gutterLine);
			_gutterAnchorLine = gutterLine;
			_anchorLine = gutterLine;
			_anchorColumn = 0;
			SetFocusInternal(gutterLine, text.Length, clearSelection: false, ensureVisible: false);
			_dragMode = DragMode.Gutter;
		}
		else {
			var hit = HitTestText(p, out int hitRow);
			_pointerDownOnText = true;
			_pointerDownLine = hit.Line;
			_pointerDownColumn = hit.Column;
			_pointerDownMoved = false;
			if (alt && e.ClickCount == 1) {
				_boxSelection = true;
				_anchorLine = hit.Line;
				_anchorColumn = hit.Column;
				SetFocusInternal(hit.Line, hit.Column, clearSelection: false, ensureVisible: false, visualRowHint: hitRow);
				_dragMode = DragMode.Text;
			}
			else if (e.ClickCount >= 3) {
				SelectWholeLine(hit.Line);
			}
			else if (e.ClickCount >= 2) {
				_boxSelection = false;
				SelectWord(hit.Line, hit.Column);
				_dragMode = DragMode.Text;
			}
			else {
				bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
				if (!shift) {
					_boxSelection = false;
					_anchorLine = hit.Line;
					_anchorColumn = hit.Column;
				}
				SetFocusInternal(hit.Line, hit.Column, clearSelection: false, ensureVisible: false, visualRowHint: hitRow);
				_dragMode = DragMode.Text;
			}
		}
		e.Pointer.Capture(_surface);
		e.Handled = true;
	}

	private void SelectWholeLine(int line)
	{
		if (line < 0 || line >= LineCount)
			return;
		string text = GetLineText(line);
		_boxSelection = false;
		_pointerDownOnText = false;
		_anchorLine = line;
		_anchorColumn = 0;
		SetFocusInternal(line, text.Length, clearSelection: false, ensureVisible: false);
		_dragMode = DragMode.Text;
	}

	private bool IsInSelectionMargin(Point p, out int line)
	{
		line = 0;
		if (!SelectionMargin || _selectionMarginWidth <= 0)
			return false;
		double offX = Math.Max(0, _scrollViewer.Offset.X);
		if (p.X < offX + _glyphMarginWidth || p.X >= offX + _glyphMarginWidth + _selectionMarginWidth)
			return false;
		if (LineCount <= 0)
			return false;
		var layout = EnsureWrapLayout();
		if (layout.Rows.Count == 0)
			return false;
		int row = GetRowAtY(p.Y);
		line = layout.Rows[row].Line;
		return true;
	}

	private IReadOnlyList<UriSpan> GetUriSpans(int line)
	{
		if (_uriCache.TryGetValue(line, out var cached))
			return cached;
		if (_uriCache.Count > 1024)
			_uriCache.Clear();
		var spans = UriFinder.FindAll(GetLineText(line));
		_uriCache[line] = spans;
		return spans;
	}

	private bool TryGetUriAt(int line, int column, out UriSpan span)
	{
		span = default;
		if (!DisplayUrlsAsHyperlinks)
			return false;
		foreach (var candidate in GetUriSpans(line))
		{
			if (column >= candidate.Start && column <= candidate.Start + candidate.Length)
			{
				span = candidate;
				return true;
			}
		}
		return false;
	}

	private UriSpan? GetUriAtPoint(Point p)
	{
		if (!DisplayUrlsAsHyperlinks)
			return null;
		var hit = HitTestText(p);
		return TryGetUriAt(hit.Line, hit.Column, out var span) ? span : null;
	}

	private void SelectWord(int line, int column)
	{
		string text = GetLineText(line);
		int pos = Math.Clamp(column, 0, text.Length);
		static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
		int probe = pos;
		if (probe >= text.Length || !IsWordChar(text[probe])) {
			if (probe > 0 && IsWordChar(text[probe - 1]))
				probe--;
		}
		if (probe >= 0 && probe < text.Length && IsWordChar(text[probe])) {
			int start = probe;
			while (start > 0 && IsWordChar(text[start - 1]))
				start--;
			int end = probe;
			while (end < text.Length && IsWordChar(text[end]))
				end++;
			_anchorLine = line;
			_anchorColumn = start;
			int hint = WordWrap ? GetRowOfPosition(line, end, preferNextAtBoundary: false) : -1;
			SetFocusInternal(line, end, clearSelection: false, ensureVisible: false, visualRowHint: hint);
		}
		else {
			_anchorLine = line;
			_anchorColumn = pos;
			SetFocusInternal(line, pos, clearSelection: false, ensureVisible: false);
		}
	}

	private void OnSurfacePointerMoved(object? sender, PointerEventArgs e)
	{
		if (_dragMode == DragMode.None) {
			UpdateNavigationCursor(e);
			UpdateHoverState(e);
			return;
		}
		if (!e.GetCurrentPoint(_surface).Properties.IsLeftButtonPressed) {
			EndDrag(e.Pointer);
			return;
		}
		if (LineCount <= 0)
			return;
		var viewportPoint = e.GetPosition(_scrollViewer);
		_autoScrollViewportPoint = viewportPoint;
		_autoScrollPointValid = true;
		if (_dragMode == DragMode.Text) {
			var movedHit = HitTestText(e.GetPosition(_surface));
			if (movedHit.Line != _pointerDownLine || movedHit.Column != _pointerDownColumn)
				_pointerDownMoved = true;
		}
		if (IsPointerOutsideViewport(viewportPoint)) {
			StartAutoScroll();
			AutoScrollStep();
		}
		else {
			StopAutoScroll();
			UpdateDragSelectionAt(e.GetPosition(_surface), ensureVisible: true);
		}
		e.Handled = true;
	}

	private bool IsPointerOutsideViewport(Point viewportPoint)
	{
		double vw = EffectiveViewportWidth();
		double vh = EffectiveViewportHeight();
		if (vw <= 0)
			vw = _scrollViewer.Bounds.Width;
		if (vh <= 0)
			vh = _scrollViewer.Bounds.Height;
		if (viewportPoint.Y < 0 || (vh > 0 && viewportPoint.Y > vh))
			return true;
		if (!WordWrap && (viewportPoint.X < 0 || (vw > 0 && viewportPoint.X > vw)))
			return true;
		return false;
	}

	private void StartAutoScroll()
	{
		if (!_autoScrollTimer.IsEnabled)
			_autoScrollTimer.Start();
	}

	private void StopAutoScroll()
	{
		_autoScrollTimer?.Stop();
		_autoScrollPointValid = false;
	}

	private void OnAutoScrollTimerTick(object? sender, EventArgs e)
	{
		if (_dragMode == DragMode.None || !_autoScrollPointValid) {
			StopAutoScroll();
			return;
		}
		if (!AutoScrollStep())
			StopAutoScroll();
	}

	private bool AutoScrollStep()
	{
		if (_dragMode == DragMode.None || !_autoScrollPointValid || LineCount <= 0)
			return false;
		double vw = EffectiveViewportWidth();
		double vh = EffectiveViewportHeight();
		if (vw <= 0)
			vw = _scrollViewer.Bounds.Width;
		if (vh <= 0)
			vh = _scrollViewer.Bounds.Height;
		var vp = _autoScrollViewportPoint;
		var offset = _scrollViewer.Offset;
		double newX = offset.X;
		double newY = offset.Y;
		if (vp.Y < 0)
			newY = offset.Y - AutoScrollSpeed(-vp.Y);
		else if (vh > 0 && vp.Y > vh)
			newY = offset.Y + AutoScrollSpeed(vp.Y - vh);
		if (!WordWrap) {
			if (vp.X < 0)
				newX = offset.X - AutoScrollSpeed(-vp.X);
			else if (vw > 0 && vp.X > vw)
				newX = offset.X + AutoScrollSpeed(vp.X - vw);
		}
		double maxY = Math.Max(0, ComputeContentHeight() - Math.Max(0, vh));
		double maxX = WordWrap ? 0 : Math.Max(0, ComputeContentWidth() - Math.Max(0, vw));
		newY = Math.Clamp(newY, 0, maxY);
		newX = Math.Clamp(newX, 0, maxX);
		bool changed = Math.Abs(newX - offset.X) > 0.01 || Math.Abs(newY - offset.Y) > 0.01;
		if (changed)
			_scrollViewer.Offset = new Vector(newX, newY);
		var current = _scrollViewer.Offset;
		var surfacePoint = new Point(vp.X + current.X, vp.Y + current.Y);
		UpdateDragSelectionAt(surfacePoint, ensureVisible: false);
		return changed;
	}

	private static double AutoScrollSpeed(double distanceOutside) => distanceOutside <= 0 ? 0 : Math.Clamp(distanceOutside * 0.75, 16, 140);

	private void UpdateDragSelectionAt(Point surfacePoint, bool ensureVisible)
	{
		if (LineCount <= 0)
			return;
		if (_dragMode == DragMode.Gutter) {
			int line = HitTestLine(surfacePoint);
			if (line >= _gutterAnchorLine) {
				_anchorLine = _gutterAnchorLine;
				_anchorColumn = 0;
				_focusLine = line;
				_focusColumn = GetLineLength(line);
			}
			else {
				_anchorLine = _gutterAnchorLine;
				_anchorColumn = GetLineLength(_gutterAnchorLine);
				_focusLine = line;
				_focusColumn = 0;
			}
			_desiredVisColumn = -1;
			_focusVisualRowHint = -1;
			SyncCaretProperties();
			if (ensureVisible)
				EnsureCaretVisible();
			_surface.InvalidateVisual();
		}
		else {
			var hit = HitTestText(surfacePoint, out int hitRow);
			SetFocusInternal(hit.Line, hit.Column, clearSelection: false, ensureVisible: ensureVisible, visualRowHint: hitRow);
		}
	}

	private void OnSurfacePointerReleased(object? sender, PointerReleasedEventArgs e)
	{
		bool wasTextDrag = _dragMode == DragMode.Text;
		if (_dragMode != DragMode.None) {
			EndDrag(e.Pointer);
			e.Handled = true;
		}
		if (wasTextDrag && _pointerDownOnText && !_pointerDownMoved && _pointerClickCount == 1 &&
			!HasSelection && ReferenceTapped is not null &&
			(e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt)) == 0) {
			var hit = HitTestText(e.GetPosition(_surface));
			if (hit.Line >= 0 && hit.Line < LineCount) {
				string lineText = GetLineText(hit.Line);
				string? word = GetWordAt(lineText, hit.Column);
				if (word is not null)
					ReferenceTapped.Invoke(this, new CodeNavigationRequest(hit.Line, hit.Column, lineText, word));
			}
		}
		_pointerDownOnText = false;
		_pointerDownMoved = false;
		_pointerClickCount = 0;
	}

	private void OnSurfacePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
	{
		_dragMode = DragMode.None;
		StopAutoScroll();
	}

	private void EndDrag(IPointer pointer)
	{
		_dragMode = DragMode.None;
		StopAutoScroll();
		pointer.Capture(null);
	}

	// ---------------------------------------------------------------------
	// Glyph margin helpers
	// ---------------------------------------------------------------------

	private IImage? GetGlyphImage(CodeGlyphKind kind)
	{
		if (_glyphImageCache.TryGetValue(kind, out var cached))
			return cached;
		string hint = kind switch
		{
			CodeGlyphKind.BreakpointEnabled => "BreakpointEnabled",
			CodeGlyphKind.AdvancedBreakpointEnabled => "AdvancedBreakpointEnabled",
			CodeGlyphKind.BreakpointDisabled => "BreakpointDisabled",
			CodeGlyphKind.AdvancedBreakpointDisabled => "AdvancedBreakpointDisabled",
			CodeGlyphKind.TracepointEnabled => "TracepointEnabled",
			CodeGlyphKind.AdvancedTracepointEnabled => "AdvancedTracepointEnabled",
			CodeGlyphKind.TracepointDisabled => "TracepointDisabled",
			CodeGlyphKind.AdvancedTracepointDisabled => "AdvancedTracepointDisabled",
			CodeGlyphKind.BreakpointWarning => "BreakpointWarning",
			CodeGlyphKind.AdvancedBreakpointWarning => "AdvancedBreakpointWarning",
			CodeGlyphKind.BreakpointError => "BreakpointError",
			CodeGlyphKind.AdvancedBreakpointError => "AdvancedBreakpointError",
			CodeGlyphKind.TracepointWarning => "TracepointWarning",
			CodeGlyphKind.TracepointError => "TracepointError",
			CodeGlyphKind.BookmarkEnabled => "Bookmark",
			CodeGlyphKind.BookmarkDisabled => "BookmarkDisabled",
			_ => "BreakpointEnabled",
		};
		IImage? image = IconProvider.Get(hint);
		_glyphImageCache[kind] = image;
		return image;
	}

	private IImage? GetCurrentStatementImage()
	{
		_currentStatementImage ??= IconProvider.Get("CurrentInstructionPointerPaused") ??
			IconProvider.Get("CurrentInstructionPointer");
		return _currentStatementImage;
	}

	private int GetCurrentStatementLineIndex()
	{
		if (CurrentStatementLine is not { } line)
			return -1;
		int count = LineCount;
		if (count <= 0 || line < 1 || line > count)
			return -1;
		return line - 1;
	}

	private void DrawLineGlyphs(DrawingContext context, int lineIndex, double gutterLeft, double lineTop, IReadOnlyList<CodeGlyphMarker>? markers)
	{
		int line1Based = lineIndex + 1;
		int lineMarkerCount = 0;
		int lineMarkerIndex = 0;
		if (markers is not null)
		{
			for (int i = 0; i < markers.Count; i++)
			{
				if (markers[i].Line == line1Based)
					lineMarkerCount++;
			}
			for (int i = 0; i < markers.Count; i++)
			{
				var marker = markers[i];
				if (marker.Line != line1Based)
					continue;
				var image = GetGlyphImage(marker.Kind);
				double availableWidth = Math.Max(4, _glyphMarginWidth);
				double centerX = lineMarkerCount <= 1
					? gutterLeft + availableWidth / 2
					: gutterLeft + availableWidth * (lineMarkerIndex + 0.5) / lineMarkerCount;
				double scale = lineMarkerCount <= 1 ? 1.0 : 0.78;
				DrawGlyphIcon(context, image, marker.Kind, gutterLeft, lineTop, centerX, scale);
				lineMarkerIndex++;
			}
		}
		if (lineIndex == GetCurrentStatementLineIndex())
			DrawGlyphIcon(context, GetCurrentStatementImage(), null, gutterLeft, lineTop);
	}

	private void DrawGlyphIcon(DrawingContext context, IImage? image, CodeGlyphKind? kind, double gutterLeft, double lineTop, double? centerXOverride = null, double scale = 1.0)
	{
		double availableWidth = Math.Max(4, _glyphMarginWidth);
		double availableHeight = Math.Max(4, _lineHeight);
		double size = Math.Min(18, Math.Max(8, Math.Min(availableHeight - 2, availableWidth - 4))) * scale;
		double centerX = centerXOverride ?? gutterLeft + availableWidth / 2;
		double x = centerX - size / 2;
		double y = lineTop + (availableHeight - size) / 2;
		if (image is not null) {
			context.DrawImage(image, new Rect(x, y, size, size));
			return;
		}
		// Fallback for missing icon assets: clean theme-aware shapes.
		if (kind is null) {
			// Current statement arrow (yellow right-pointing triangle).
			var arrow = new StreamGeometry();
			using (var gctx = arrow.Open()) {
				gctx.BeginFigure(new Point(x, y), true);
				gctx.LineTo(new Point(x + size, y + size / 2));
				gctx.LineTo(new Point(x, y + size));
				gctx.EndFigure(true);
			}
			context.DrawGeometry(_warningBrush, null, arrow);
			return;
		}
		if (kind is CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled) {
			bool bookmarkDisabled = kind == CodeGlyphKind.BookmarkDisabled;
			IImmutableBrush bookmarkBrush = bookmarkDisabled ? _mutedBrush : _bookmarkBrush;
			var ribbon = new StreamGeometry();
			using (var gctx = ribbon.Open()) {
				double notch = size * 0.28;
				gctx.BeginFigure(new Point(x + size * 0.16, y), true);
				gctx.LineTo(new Point(x + size * 0.84, y));
				gctx.LineTo(new Point(x + size * 0.84, y + size));
				gctx.LineTo(new Point(centerX, y + size - notch));
				gctx.LineTo(new Point(x + size * 0.16, y + size));
				gctx.EndFigure(true);
			}
			if (bookmarkDisabled)
				context.DrawGeometry(null, new ImmutablePen(bookmarkBrush, 1.4), ribbon);
			else
				context.DrawGeometry(bookmarkBrush, null, ribbon);
			return;
		}
		bool error = kind is CodeGlyphKind.BreakpointError or CodeGlyphKind.AdvancedBreakpointError or CodeGlyphKind.TracepointError;
		bool warning = kind is CodeGlyphKind.BreakpointWarning or CodeGlyphKind.AdvancedBreakpointWarning or CodeGlyphKind.TracepointWarning;
		bool disabled = kind is CodeGlyphKind.BreakpointDisabled or CodeGlyphKind.AdvancedBreakpointDisabled or CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled;
		bool tracepoint = kind is CodeGlyphKind.TracepointEnabled or CodeGlyphKind.AdvancedTracepointEnabled or CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled or CodeGlyphKind.TracepointWarning or CodeGlyphKind.TracepointError;
		IImmutableBrush brush = error ? _errorBrush : warning ? _warningBrush : disabled ? _mutedBrush : _breakpointRedBrush;
		var center = new Point(centerX, y + size / 2);
		if (tracepoint) {
			var diamond = new StreamGeometry();
			using (var gctx = diamond.Open()) {
				gctx.BeginFigure(new Point(center.X, y), disabled);
				gctx.LineTo(new Point(x + size, center.Y));
				gctx.LineTo(new Point(center.X, y + size));
				gctx.LineTo(new Point(x, center.Y));
				gctx.EndFigure(true);
			}
			if (disabled)
				context.DrawGeometry(null, new ImmutablePen(brush, 1.5), diamond);
			else
				context.DrawGeometry(brush, null, diamond);
		}
		else {
			double radius = size / 2;
			if (disabled)
				context.DrawEllipse(null, new ImmutablePen(brush, 1.5), center, radius - 1, radius - 1);
			else
				context.DrawEllipse(brush, null, center, radius - 1, radius - 1);
		}
	}

	private void OnGlyphHoverTimerTick(object? sender, EventArgs e)
	{
		_glyphHoverTimer?.Stop();
		if (_pendingGlyphHoverLine is not { } line || _dragMode != DragMode.None)
			return;
		var marker = GetGlyphMarkerAtLine(line);
		if (marker is null || string.IsNullOrWhiteSpace(marker.ToolTip))
			return;
		ShowGlyphTooltip(marker);
	}

	private void ShowGlyphTooltip(CodeGlyphMarker marker)
	{
		if (_glyphTooltipPopup is null || _glyphTooltipText is null)
			return;
		string text = marker.ToolTip;
		_glyphTooltipText.Text = text + "\n" + (marker.Kind is CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled
			? Localization.T("Double-click to go to bookmark; right-click for bookmark actions")
			: Localization.T("Click toggles; double-click edits settings; Ctrl+F9 toggles enable/disable"));
		foreach (var button in _glyphPopupButtons)
			button.IsVisible = marker.Kind is not (CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled);
		_hoveredGlyphLine = marker.Line;
		_activeGlyphPopupLine = marker.Line;
		_activeGlyphTooltipText = text;
		_glyphTooltipHideTimer?.Stop();
		_glyphTooltipPopup.PlacementTarget = _surface;
		_glyphTooltipPopup.IsOpen = true;
	}

	private void CancelGlyphHover()
	{
		_glyphHoverTimer?.Stop();
		_pendingGlyphHoverLine = null;
	}

	private void HandleGlyphHover(int lineIndex0Based)
	{
		int line1Based = lineIndex0Based + 1;
		var marker = GetGlyphMarkerAtLine(line1Based);
		if (marker is null || string.IsNullOrWhiteSpace(marker.ToolTip)) {
			CancelGlyphHover();
			if (_glyphTooltipPopup is { IsOpen: true })
				HideGlyphTooltip();
			_hoveredGlyphLine = null;
			return;
		}
		if (_hoveredGlyphLine == line1Based && _activeGlyphTooltipText == marker.ToolTip)
			return;
		if (_activeGlyphPopupLine == line1Based && _activeGlyphTooltipText == marker.ToolTip &&
			_glyphTooltipPopup is { IsOpen: true }) {
			// Pointer returned to the same marker while its popup is still open (for example
			// after briefly leaving the glyph margin); keep the popup instead of closing and
			// restarting the hover delay.
			_glyphTooltipHideTimer?.Stop();
			CancelGlyphHover();
			_hoveredGlyphLine = line1Based;
			return;
		}
		if (_pendingGlyphHoverLine == line1Based && _glyphHoverTimer?.IsEnabled == true)
			return;
		CancelHover();
		if (_activeTooltip is not null)
			HideSymbolTooltip();
		if (_glyphTooltipPopup is { IsOpen: true })
			_glyphTooltipPopup.IsOpen = false;
		_pendingGlyphHoverLine = line1Based;
		_hoveredGlyphLine = null;
		_glyphHoverTimer?.Stop();
		_glyphHoverTimer?.Start();
	}

	// ---------------------------------------------------------------------
	// Rendering helpers: reference highlighting, indent guides, block structure
	// ---------------------------------------------------------------------

	private static readonly Dictionary<string, string[]> RelatedCSharpKeywords = new(StringComparer.Ordinal) {
		["if"] = new[] { "else" },
		["else"] = new[] { "if" },
		["try"] = new[] { "catch", "finally" },
		["catch"] = new[] { "try", "finally" },
		["finally"] = new[] { "try", "catch" },
		["switch"] = new[] { "case", "default" },
		["case"] = new[] { "switch", "default" },
		["default"] = new[] { "switch", "case" },
		["do"] = new[] { "while" },
		["while"] = new[] { "do" },
		["for"] = new[] { "break", "continue" },
		["foreach"] = new[] { "break", "continue" },
		["break"] = new[] { "for", "foreach", "while", "do", "switch" },
		["continue"] = new[] { "for", "foreach", "while", "do" },
	};

	private void InvalidateReferenceHighlights()
	{
		_referenceCache.Clear();
		_activeReferenceWord = null;
		_activeReferenceIsRelated = false;
	}

	private static CodeTokenKind GetTokenKindAt(HighlightedDocument doc, int line, int column)
	{
		var hl = doc.HighlightedLines;
		if (hl is null || line < 0 || line >= hl.Count || hl[line] is null)
			return CodeTokenKind.Plain;
		string text = line >= 0 && line < doc.Lines.Count ? doc.Lines[line] ?? string.Empty : string.Empty;
		int pos = Math.Clamp(column, 0, text.Length);
		var spans = hl[line].Spans;
		if (spans is null)
			return CodeTokenKind.Plain;
		for (int i = 0; i < spans.Count; i++) {
			var span = spans[i];
			if (span.Length > 0 && pos >= span.Start && pos < span.Start + span.Length)
				return span.Kind;
		}
		if (pos > 0) {
			for (int i = 0; i < spans.Count; i++) {
				var span = spans[i];
				if (span.Length > 0 && pos - 1 >= span.Start && pos - 1 < span.Start + span.Length)
					return span.Kind;
			}
		}
		return CodeTokenKind.Plain;
	}

	private IReadOnlyList<(int Line, int Start, int Length, bool Related)>? GetReferenceHighlights()
	{
		if (!HighlightReferences && !HighlightRelatedKeywords)
			return null;
		var doc = Document;
		if (doc is null || LineCount <= 0)
			return null;
		int line = Math.Clamp(_focusLine, 0, LineCount - 1);
		string text = GetLineText(line);
		string? word = GetWordAt(text, _focusColumn);
		if (string.IsNullOrEmpty(word)) {
			_activeReferenceWord = null;
			_activeReferenceIsRelated = false;
			return null;
		}
		var kind = GetTokenKindAt(doc, line, _focusColumn);
		if (kind is CodeTokenKind.Comment or CodeTokenKind.String or CodeTokenKind.Character or CodeTokenKind.Whitespace)
			return null;
		bool isRelated = kind == CodeTokenKind.Keyword && RelatedCSharpKeywords.ContainsKey(word!);
		if (isRelated && HighlightRelatedKeywords)
			return EnsureReferenceList(doc, word!, related: true);
		if (!HighlightReferences) {
			_activeReferenceWord = null;
			_activeReferenceIsRelated = false;
			return null;
		}
		if (ReferenceHighlightProvider is not null) {
			string key = "S:" + line + ":" + _focusColumn + ":" + word;
			if (_semanticReferenceKey == key && _semanticReferenceCache is not null)
				return _semanticReferenceCache;
			_semanticReferenceKey = key;
			_semanticReferenceCache = null;
			try {
				var semanticRefs = ReferenceHighlightProvider(_focusLine, _focusColumn);
				if (semanticRefs is not null) {
					var list = new List<(int Line, int Start, int Length, bool Related)>(semanticRefs.Count);
					foreach (var r in semanticRefs)
						list.Add((r.Line, r.Start, r.Length, r.Related));
					_semanticReferenceCache = list;
					_activeReferenceWord = key;
					_activeReferenceIsRelated = false;
					return list;
				}
			}
			catch {
				// fall back to lexical reference matching
			}
		}
		return EnsureReferenceList(doc, word!, related: false);
	}

	private IReadOnlyList<(int Line, int Start, int Length, bool Related)> EnsureReferenceList(HighlightedDocument doc, string word, bool related)
	{
		string key = (related ? "R:" : "I:") + word;
		_activeReferenceWord = key;
		_activeReferenceIsRelated = related;
		if (_referenceCache.TryGetValue(key, out var cached))
			return cached;
		if (_referenceCache.Count > 64)
			_referenceCache.Clear();
		var result = new List<(int Line, int Start, int Length, bool Related)>();
		var lines = doc.Lines;
		HashSet<string>? targets = null;
		if (related && RelatedCSharpKeywords.TryGetValue(word, out var relatedWords))
			targets = new HashSet<string>(relatedWords, StringComparer.Ordinal);
		for (int lineIndex = 0; lineIndex < lines.Count && result.Count < 2000; lineIndex++) {
			string lineText = lines[lineIndex] ?? string.Empty;
			if (lineText.Length == 0)
				continue;
			if (related && targets is not null) {
				for (int i = 0; i < lineText.Length && result.Count < 2000;) {
					if (!IsIdentifierChar(lineText[i])) {
						i++;
						continue;
					}
					int start = i;
					while (i < lineText.Length && IsIdentifierChar(lineText[i]))
						i++;
					if (targets.Contains(lineText.Substring(start, i - start)) &&
						GetTokenKindAt(doc, lineIndex, start) == CodeTokenKind.Keyword)
						result.Add((lineIndex, start, i - start, true));
				}
			}
			else {
				int search = 0;
				while (search < lineText.Length && result.Count < 2000) {
					int idx = lineText.IndexOf(word, search, StringComparison.Ordinal);
					if (idx < 0)
						break;
					int end = idx + word.Length;
					bool leftBoundary = idx == 0 || !IsIdentifierChar(lineText[idx - 1]);
					bool rightBoundary = end >= lineText.Length || !IsIdentifierChar(lineText[end]);
					if (leftBoundary && rightBoundary) {
						var kind = GetTokenKindAt(doc, lineIndex, idx);
						if (kind is not (CodeTokenKind.Comment or CodeTokenKind.String or CodeTokenKind.Character or CodeTokenKind.Whitespace))
							result.Add((lineIndex, idx, word.Length, false));
					}
					search = end;
				}
			}
		}
		_referenceCache[key] = result;
		return result;
	}

	private void DrawReferenceHighlightsForLine(DrawingContext context, int lineIndex, string lineText, double lineTop,
		IReadOnlyList<(int Line, int Start, int Length, bool Related)>? highlights)
	{
		if (highlights is null || highlights.Count == 0)
			return;
		for (int i = 0; i < highlights.Count; i++) {
			var h = highlights[i];
			if (h.Line != lineIndex)
				continue;
			int s = Math.Clamp(h.Start, 0, lineText.Length);
			int e = Math.Clamp(h.Start + h.Length, s, lineText.Length);
			if (e <= s)
				continue;
			int v0 = VisualColumnOf(lineText, s);
			int v1 = VisualColumnOf(lineText, e);
			double x0 = _textStartX + v0 * _charWidth;
			double x1 = _textStartX + v1 * _charWidth;
			if (x1 <= x0)
				continue;
			context.FillRectangle(h.Related ? _relatedKeywordBrush : _referenceHighlightBrush, new Rect(x0, lineTop, x1 - x0, _lineHeight));
		}
	}

	private void DrawReferenceHighlightsForRow(DrawingContext context, WrapRow row, string lineText, double rowTop,
		IReadOnlyList<(int Line, int Start, int Length, bool Related)>? highlights)
	{
		if (highlights is null || highlights.Count == 0)
			return;
		for (int i = 0; i < highlights.Count; i++) {
			var h = highlights[i];
			if (h.Line != row.Line)
				continue;
			int rs = Math.Max(row.StartCol, Math.Clamp(h.Start, 0, lineText.Length));
			int re = Math.Min(row.EndCol, Math.Clamp(h.Start + h.Length, 0, lineText.Length));
			if (re <= rs)
				continue;
			double x0 = XForRowColumn(row, rs);
			double x1 = XForRowColumn(row, re);
			if (x1 <= x0)
				continue;
			context.FillRectangle(h.Related ? _relatedKeywordBrush : _referenceHighlightBrush, new Rect(x0, rowTop, x1 - x0, GetRowHeight(row)));
		}
	}

	private int GetLeadingIndentVisualColumns(string lineText)
	{
		int leading = 0;
		while (leading < lineText.Length && (lineText[leading] == ' ' || lineText[leading] == '\t'))
			leading++;
		return AdvanceVisualColumns(lineText, 0, leading, 0);
	}

	private void DrawIndentGuidesForRow(DrawingContext context, string lineText, double rowTop, double rowHeight, int? indentOverride = null)
	{
		if (!ShowIndentGuides)
			return;
		bool hasCode = false;
		for (int i = 0; i < lineText.Length; i++) {
			if (!char.IsWhiteSpace(lineText[i])) {
				hasCode = true;
				break;
			}
		}
		if (!hasCode && indentOverride is null)
			return;
		int indent = indentOverride ?? GetLeadingIndentVisualColumns(lineText);
		int step = Math.Max(1, TabSize);
		if (indent < step)
			return;
		for (int vis = step; vis <= indent; vis += step) {
			double x = _textStartX + vis * _charWidth;
			context.DrawLine(_indentGuidePen, new Point(x, rowTop), new Point(x, rowTop + rowHeight));
		}
	}

	private IReadOnlyList<BracePairMatch>? GetBlockStructurePairs()
	{
		if (!ShowBlockStructureLines || Document is null)
			return null;
		_blockStructurePairs ??= GetBraceMatcher().GetPairs();
		return _blockStructurePairs;
	}

	private void DrawBlockStructureForLine(DrawingContext context, int lineIndex, double lineTop, double rowHeight,
		IReadOnlyList<BracePairMatch>? pairs, bool halfOnCloseLine)
	{
		if (pairs is null || pairs.Count == 0)
			return;
		for (int i = 0; i < pairs.Count; i++) {
			var pair = pairs[i];
			if (pair.Close.Line <= pair.Open.Line)
				continue;
			if (lineIndex <= pair.Open.Line)
				break;
			if (lineIndex > pair.Close.Line)
				continue;
			string openLine = GetLineText(pair.Open.Line);
			int openCol = Math.Clamp(pair.Open.Column, 0, openLine.Length);
			int openVis = VisualColumnOf(openLine, openCol);
			double x = _textStartX + openVis * _charWidth;
			if (x < _gutterWidth)
				continue;
			double y0 = lineTop;
			double y1 = lineTop + rowHeight;
			if (halfOnCloseLine && lineIndex == pair.Close.Line)
				y1 = lineTop + rowHeight * 0.5;
			DrawBlockStructureSegment(context, x, y0, y1);
		}
	}

	private void DrawBlockStructureSegment(DrawingContext context, double x, double y0, double y1)
	{
		int kind = _blockStructureKind;
		if (kind <= 0) {
			context.DrawLine(_blockStructurePen, new Point(x, y0), new Point(x, y1));
			return;
		}
		double dash = Math.Clamp(kind, 1, 4);
		double gap = dash;
		double y = y0;
		while (y < y1 - 0.01) {
			double end = Math.Min(y + dash, y1);
			context.DrawLine(_blockStructurePen, new Point(x, y), new Point(x, end));
			y = end + gap;
		}
	}

	// ---------------------------------------------------------------------
	// Rendering
	// ---------------------------------------------------------------------

	private FormattedText GetTokenText(string text, CodeTokenKind kind)
	{
		var key = (text, kind);
		if (_textCache.TryGetValue(key, out var ft))
			return ft;
		if (_textCache.Count > 8192)
			_textCache.Clear();
		IBrush brush = kind >= 0 && (int)kind < _tokenBrushes.Length ? _tokenBrushes[(int)kind] : _plainBrush;
		ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, brush);
		_textCache[key] = ft;
		return ft;
	}

	private FormattedText GetGutterText(string label, bool current)
	{
		var key = (label, current);
		if (_gutterTextCache.TryGetValue(key, out var ft))
			return ft;
		if (_gutterTextCache.Count > 1024)
			_gutterTextCache.Clear();
		IBrush brush = current ? _currentLineNumberBrush : _gutterForegroundBrush;
		ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, brush);
		_gutterTextCache[key] = ft;
		return ft;
	}

	private static bool HasNonWhitespace(string text, int start, int end)
	{
		for (int i = start; i < end; i++) {
			if (text[i] != ' ')
				return true;
		}
		return false;
	}

	private void AddSpanRuns(CachedLine line, string text, int start, int end, CodeTokenKind kind, ref int visCol)
	{
		int pos = start;
		while (pos < end) {
			int tab = -1;
			for (int i = pos; i < end; i++) {
				if (text[i] == '\t') {
					tab = i;
					break;
				}
			}
			int runEnd = tab >= 0 ? tab : end;
			if (runEnd > pos) {
				int len = runEnd - pos;
				if (HasNonWhitespace(text, pos, runEnd)) {
					string runText = text.Substring(pos, len);
					var ft = GetTokenText(runText, kind);
					double x = _textStartX + visCol * _charWidth;
					line.Runs.Add(new CachedRun(x, ft));
				}
				visCol += len;
				pos = runEnd;
			}
			if (tab >= 0 && pos < end && text[pos] == '\t') {
				visCol += TabSize - (visCol % TabSize);
				pos++;
			}
		}
	}

	private CachedLine GetCachedLine(int lineIndex, string text, IReadOnlyList<HighlightedSpan>? spans)
	{
		if (_lineCache.TryGetValue(lineIndex, out var cached))
			return cached;
		if (_lineCache.Count > 800)
			_lineCache.Clear();
		var line = new CachedLine();
		if (text.Length > 0) {
			int visCol = 0;
			if (spans is not null && spans.Count > 0) {
				int walked = 0;
				for (int i = 0; i < spans.Count; i++) {
					var span = spans[i];
					int s = Math.Clamp(span.Start, 0, text.Length);
					int e = Math.Clamp(span.Start + span.Length, 0, text.Length);
					if (e <= s)
						continue;
					if (s > walked) {
						visCol = AdvanceVisualColumns(text, walked, s, visCol);
						walked = s;
					}
					else if (s < walked) {
						continue;
					}
					AddSpanRuns(line, text, s, e, span.Kind, ref visCol);
					walked = e;
				}
				if (walked < text.Length)
					AddSpanRuns(line, text, walked, text.Length, CodeTokenKind.Plain, ref visCol);
			}
			else {
				AddSpanRuns(line, text, 0, text.Length, CodeTokenKind.Plain, ref visCol);
			}
		}
		_lineCache[lineIndex] = line;
		return line;
	}

	private void GetLineInfo(HighlightedDocument doc, int lineIndex, out string text, out IReadOnlyList<HighlightedSpan>? spans)
	{
		var lines = doc.Lines;
		text = lineIndex >= 0 && lineIndex < lines.Count ? (lines[lineIndex] ?? string.Empty) : string.Empty;
		spans = null;
		var hl = doc.HighlightedLines;
		if (hl is not null && lineIndex >= 0 && lineIndex < hl.Count) {
			var highlightedLine = hl[lineIndex];
			if (highlightedLine is not null)
				spans = highlightedLine.Spans;
		}
	}

	private void DrawBraceHighlightAt(DrawingContext context, double x, double lineTop, double height = -1)
	{
		double h = height > 0 ? height : _lineHeight;
		var rect = new Rect(x, lineTop, Math.Max(2, _charWidth), h);
		context.FillRectangle(_braceMatchBrush, rect);
		var border = new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
		context.DrawRectangle(null, _braceMatchPen, border);
	}

	private void DrawBraceHighlight(DrawingContext context, string lineText, double lineTop, BracePosition position)
	{
		int col = Math.Clamp(position.Column, 0, lineText.Length);
		int visCol = VisualColumnOf(lineText, col);
		double x = _textStartX + visCol * _charWidth;
		DrawBraceHighlightAt(context, x, lineTop);
	}

	private void DrawWrappedRowSegment(DrawingContext context, WrapRow row, string text, int from, int to, CodeTokenKind kind, double textY)
	{
		int pos = from;
		while (pos < to) {
			int tab = -1;
			for (int i = pos; i < to; i++) {
				if (text[i] == '\t') {
					tab = i;
					break;
				}
			}
			int runEnd = tab >= 0 ? tab : to;
			if (runEnd > pos) {
				if (HasNonWhitespace(text, pos, runEnd)) {
					string runText = text.Substring(pos, runEnd - pos);
					var ft = GetTokenText(runText, kind);
					double x = XForRowColumn(row, pos);
					context.DrawText(ft, new Point(x, textY));
				}
				pos = runEnd;
			}
			if (tab >= 0 && pos < to && text[pos] == '\t')
				pos++;
		}
	}

	private void DrawWrappedRowText(DrawingContext context, WrapRow row, string text, IReadOnlyList<HighlightedSpan>? spans, double textY)
	{
		int start = row.StartCol;
		int end = row.EndCol;
		if (end <= start)
			return;
		if (spans is null || spans.Count == 0) {
			DrawWrappedRowSegment(context, row, text, start, end, CodeTokenKind.Plain, textY);
			return;
		}
		bool any = false;
		for (int i = 0; i < spans.Count; i++) {
			var span = spans[i];
			int s = Math.Clamp(span.Start, 0, text.Length);
			int e = Math.Clamp(span.Start + span.Length, 0, text.Length);
			if (e <= s)
				continue;
			int cs = Math.Max(s, start);
			int ce = Math.Min(e, end);
			if (ce <= cs)
				continue;
			any = true;
			DrawWrappedRowSegment(context, row, text, cs, ce, span.Kind, textY);
		}
		if (!any)
			DrawWrappedRowSegment(context, row, text, start, end, CodeTokenKind.Plain, textY);
	}

	private IReadOnlyList<HighlightedSpan>? ApplySemanticSpans(int lineIndex, string lineText, IReadOnlyList<HighlightedSpan>? lexical)
	{
		if (SemanticTokens is null || SemanticTokens.Count == 0)
			return lexical;
		if (_semanticByLine is null) {
			var map = new Dictionary<int, List<SemanticTokenSpan>>();
			foreach (var token in SemanticTokens) {
				if (token.Length <= 0 || token.Kind == CodeTokenKind.Plain)
					continue;
				if (!map.TryGetValue(token.Line, out var list))
					map[token.Line] = list = new List<SemanticTokenSpan>();
				list.Add(token);
			}
			_semanticByLine = map;
		}
		if (!_semanticByLine.TryGetValue(lineIndex, out var semSpans) || semSpans.Count == 0)
			return lexical;
		if (_semanticLineCache.TryGetValue(lineIndex, out var cached))
			return cached;
		int len = lineText.Length;
		if (len == 0)
			return Array.Empty<HighlightedSpan>();
		var result = new List<HighlightedSpan>();
		int pos = 0;
		int lexIndex = 0;
		var lexicalSorted = lexical;
		while (pos < len) {
			CodeTokenKind kind = CodeTokenKind.Plain;
			int end = pos + 1;
			// Find semantic span covering pos.
			SemanticTokenSpan? sem = null;
			foreach (var candidate in semSpans) {
				if (candidate.Length > 0 && pos >= candidate.Column && pos < candidate.Column + candidate.Length) {
					sem = candidate;
					break;
				}
			}
			if (sem is { } s) {
				kind = s.Kind;
				end = Math.Min(len, s.Column + s.Length);
			}
			else {
				if (lexicalSorted is not null) {
					while (lexIndex < lexicalSorted.Count && lexicalSorted[lexIndex].Start + lexicalSorted[lexIndex].Length <= pos)
						lexIndex++;
					if (lexIndex < lexicalSorted.Count) {
						var ls = lexicalSorted[lexIndex];
						if (pos >= ls.Start && pos < ls.Start + ls.Length) {
							kind = ls.Kind;
							end = Math.Min(len, ls.Start + ls.Length);
						}
					}
				}
				if (end <= pos)
					end = pos + 1;
			}
			// Coalesce adjacent spans with the same kind.
			if (result.Count > 0 && result[^1].Kind == kind && result[^1].Start + result[^1].Length == pos) {
				var last = result[^1];
				result[^1] = new HighlightedSpan(kind, last.Start, last.Length + (end - pos));
			}
			else {
				result.Add(new HighlightedSpan(kind, pos, end - pos));
			}
			pos = end;
		}
		_semanticLineCache[lineIndex] = result;
		return result;
	}

	private void DrawUrlUnderlinesForRow(DrawingContext context, WrapRow row, double textY)
	{
		foreach (var uri in GetUriSpans(row.Line)) {
			int s = Math.Max(uri.Start, row.StartCol);
			int e = Math.Min(uri.Start + uri.Length, row.EndCol);
			if (e <= s)
				continue;
			double x0 = XForRowColumn(row, s);
			double x1 = XForRowColumn(row, e);
			double y = textY + _referenceTextHeight;
			context.DrawLine(_urlPen, new Point(x0, y), new Point(x1, y));
		}
	}

	private HashSet<int> GetLineSeparatorLines(HighlightedDocument doc)
	{
		if (!ReferenceEquals(_lineSeparatorsDocument, doc)) {
			_lineSeparatorsDocument = doc;
			_lineSeparatorLines = CodeLineSeparators.Compute(doc.Lines);
		}
		return _lineSeparatorLines;
	}

	private void RenderWrappedSurface(DrawingContext context, CodeSurface surface, HighlightedDocument doc, IReadOnlyList<string> lines)
	{
		var bounds = surface.Bounds;
		double bw = Math.Max(0, bounds.Width);
		double bh = Math.Max(0, bounds.Height);
		if (bw <= 0 || bh <= 0)
			return;
		var layout = EnsureWrapLayout();
		var rows = layout.Rows;
		int rowCount = rows.Count;
		int lineCount = lines.Count;
		if (rowCount <= 0 || lineCount <= 0)
			return;

		var offset = _scrollViewer.Offset;
		double offX = WordWrap ? 0 : (double.IsFinite(offset.X) && offset.X > 0 ? offset.X : 0);
		double offY = double.IsFinite(offset.Y) && offset.Y > 0 ? offset.Y : 0;
		double vw = EffectiveViewportWidth();
		double vh = EffectiveViewportHeight();
		if (vw <= 0)
			vw = bw;
		if (vh <= 0)
			vh = bh;
		double visTop = offY;
		double visBottom = Math.Min(bh, offY + vh);
		if (visBottom <= visTop)
			return;

		int firstRow = GetRowAtY(visTop);
		int lastRow = GetRowAtY(visBottom - 0.01);
		if (firstRow < 0)
			firstRow = 0;
		if (lastRow >= rowCount)
			lastRow = rowCount - 1;
		if (lastRow < firstRow)
			return;

		int caretLineIndex = Math.Clamp(_focusLine, 0, lineCount - 1);
		int caretRowIndex = Math.Clamp(GetFocusRowIndex(), 0, rowCount - 1);
		double rightEdge = Math.Max(bw, offX + vw);
		var separatorLines = LineSeparators ? GetLineSeparatorLines(doc) : null;

		bool hasSelection = HasSelection;
		bool boxSelection = hasSelection && _boxSelection;
		int selStartLine = 0, selStartCol = 0, selEndLine = 0, selEndCol = 0;
		int boxMinLine = 0, boxMaxLine = 0, boxMinCol = 0, boxMaxCol = 0;
		if (boxSelection) {
			boxMinLine = Math.Min(_anchorLine, _focusLine);
			boxMaxLine = Math.Max(_anchorLine, _focusLine);
			boxMinCol = Math.Min(_anchorColumn, _focusColumn);
			boxMaxCol = Math.Max(_anchorColumn, _focusColumn);
		}
		else if (hasSelection)
			GetSelectionNormalized(out selStartLine, out selStartCol, out selEndLine, out selEndCol);
		int activeIndex = ActiveMatchIndex;
		BracePairMatch? currentBracePair = BraceMatchingEnabled && LineCount > 0
			? GetMatchingBrace(_focusLine, _focusColumn)
			: null;
		int currentStatementLineIndex = GetCurrentStatementLineIndex();
		var refHighlights = GetReferenceHighlights();
		var blockPairs = GetBlockStructurePairs();

		using (context.PushClip(new Rect(0, 0, bw, bh))) {
			_activeMatchRects.Clear();

			for (int r = firstRow; r <= lastRow; r++) {
				var row = rows[r];
				double rowTop = GetRowTop(layout, r);
				double rowHeight = GetRowHeight(layout, r);
				string lineText = GetLineText(row.Line);
				int lineLen = lineText.Length;

				if (currentStatementLineIndex >= 0 && row.Line == currentStatementLineIndex) {
					double stmtLeft = _gutterWidth;
					double stmtWidth = Math.Max(0, rightEdge - stmtLeft);
					if (stmtWidth > 0)
						context.FillRectangle(_currentStatementBrush, new Rect(stmtLeft, rowTop, stmtWidth, rowHeight));
				}
				if (HighlightCurrentLine && row.Line == caretLineIndex) {
					double hlLeft = _gutterWidth;
					double hlWidth = Math.Max(0, rightEdge - hlLeft);
					if (hlWidth > 0)
						context.FillRectangle(_currentLineBrush, new Rect(hlLeft, rowTop, hlWidth, rowHeight));
				}

				if (ShowIndentGuides)
					DrawIndentGuidesForRow(context, lineText, rowTop, rowHeight, row.IsFirst ? (int?)null : row.Indent);
				if (ShowBlockStructureLines)
					DrawBlockStructureForLine(context, row.Line, rowTop, rowHeight, blockPairs, halfOnCloseLine: !WordWrap);

				if (boxSelection) {
					if (row.Line >= boxMinLine && row.Line <= boxMaxLine) {
						int rs = Math.Max(row.StartCol, Math.Min(boxMinCol, lineLen));
						int re = Math.Min(row.EndCol, Math.Min(boxMaxCol, lineLen));
						if (re > rs) {
							double x0 = XForRowColumn(row, rs);
							double x1 = XForRowColumn(row, re);
							if (x1 > x0)
								context.FillRectangle(_selectionBrush, new Rect(x0, rowTop, x1 - x0, rowHeight));
						}
					}
				}
				else if (hasSelection && row.Line >= selStartLine && row.Line <= selEndLine) {
					int lineSelStart = row.Line == selStartLine ? Math.Clamp(selStartCol, 0, lineLen) : 0;
					int lineSelEnd = row.Line == selEndLine ? Math.Clamp(selEndCol, 0, lineLen) : lineLen;
					int rs = Math.Max(row.StartCol, lineSelStart);
					int re = Math.Min(row.EndCol, lineSelEnd);
					if (re >= rs) {
						double x0 = XForRowColumn(row, rs);
						double x1 = XForRowColumn(row, re);
						if (row.Line < selEndLine && row.EndCol >= lineLen)
							x1 += _charWidth * 0.4;
						if (x1 > x0)
							context.FillRectangle(_selectionBrush, new Rect(x0, rowTop, x1 - x0, rowHeight));
					}
				}

				DrawReferenceHighlightsForRow(context, row, lineText, rowTop, refHighlights);

				if (_matchesByLine.TryGetValue(row.Line, out var lineMatches)) {
					for (int m = 0; m < lineMatches.Count; m++) {
						var ms = lineMatches[m];
						if (row.Line < ms.StartLine || row.Line > ms.EndLine)
							continue;
						int mStart = row.Line == ms.StartLine ? Math.Clamp(ms.StartCol, 0, lineLen) : 0;
						int mEnd = row.Line == ms.EndLine ? Math.Clamp(ms.EndCol, 0, lineLen) : lineLen;
						int rs = Math.Max(row.StartCol, mStart);
						int re = Math.Min(row.EndCol, mEnd);
						if (re <= rs)
							continue;
						double x0 = XForRowColumn(row, rs);
						double x1 = XForRowColumn(row, re);
						if (row.Line < ms.EndLine && row.EndCol >= lineLen)
							x1 += _charWidth * 0.4;
						if (x1 <= x0)
							continue;
						var rect = new Rect(x0, rowTop, x1 - x0, rowHeight);
						bool active = ms.Index == activeIndex;
						context.FillRectangle(active ? _activeSearchMatchBrush : _searchMatchBrush, rect);
						if (active)
							_activeMatchRects.Add(rect);
					}
				}

				if (currentBracePair is { } bracePair) {
					if (bracePair.Open.Line == row.Line && bracePair.Open.Column >= row.StartCol && bracePair.Open.Column < row.EndCol)
						DrawBraceHighlightAt(context, XForRowColumn(row, bracePair.Open.Column), rowTop, rowHeight);
					if (bracePair.Close.Line == row.Line && bracePair.Close.Column >= row.StartCol && bracePair.Close.Column < row.EndCol)
						DrawBraceHighlightAt(context, XForRowColumn(row, bracePair.Close.Column), rowTop, rowHeight);
				}

				GetLineInfo(doc, row.Line, out string _, out var spans);
				spans = ApplySemanticSpans(row.Line, lineText, spans);
				double rowTextY = rowTop + GetTextTopOffset(row);
				DrawWrappedRowText(context, row, lineText, spans, rowTextY);
				if (DisplayUrlsAsHyperlinks)
					DrawUrlUnderlinesForRow(context, row, rowTextY);
				if (separatorLines is not null && separatorLines.Contains(row.Line) &&
					(r + 1 >= rowCount || rows[r + 1].Line != row.Line)) {
					double sepX = Math.Max(0, _gutterWidth);
					double sepW = Math.Max(0, bw - sepX);
					if (sepW > 0)
						context.FillRectangle(_lineSeparatorBrush, new Rect(sepX, rowTop + rowHeight - 1, sepW, 1));
				}
				if (WordWrapVisualGlyphs && r + 1 < rowCount && rows[r + 1].Line == row.Line) {
					var glyph = new FormattedText("↩", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize * 0.85, _mutedBrush);
					double gx = Math.Max(0, bw - glyph.Width - 4);
					context.DrawText(glyph, new Point(gx, rowTextY));
				}
			}

			// Caret.
			{
				var caretRow = rows[Math.Clamp(caretRowIndex, 0, rowCount - 1)];
				string caretText = GetLineText(caretRow.Line);
				int caretCol = caretRow.Line == caretLineIndex
					? Math.Clamp(_focusColumn, 0, caretText.Length)
					: caretRow.StartCol;
				double caretX = XForRowColumn(caretRow, caretCol);
				double caretRowTop = GetRowTop(layout, caretRowIndex);
				double caretRowHeight = GetRowHeight(layout, caretRowIndex);
				double caretTop = caretRowTop + 1;
				double caretHeight = Math.Max(1, caretRowHeight - 2);
				double thickness = Math.Max(1.5, Math.Round(_charWidth * 0.16 * 2) / 2);
				IBrush caretBrush = IsKeyboardFocusWithin || IsFocused ? _caretBrush : _caretDimBrush;
				context.FillRectangle(caretBrush, new Rect(caretX, caretTop, thickness, caretHeight));
			}

			for (int i = 0; i < _activeMatchRects.Count; i++) {
				var r = _activeMatchRects[i];
				var border = new Rect(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
				context.DrawRectangle(null, _accentPen, border);
			}

			if (_gutterWidth > 0) {
				double gutterLeft = offX;
				double gutterTop = offY;
				double gutterHeight = vh;
				context.FillRectangle(_gutterBgBrush, new Rect(gutterLeft, gutterTop, _gutterWidth, gutterHeight));
				double divX = Math.Round(gutterLeft + _gutterWidth) - 0.5;
				context.DrawLine(_dividerPen, new Point(divX, gutterTop), new Point(divX, gutterTop + gutterHeight));

				var glyphMarkers = GlyphMargin ? GlyphMarkers : null;
				if (GlyphMargin) {
					for (int r = firstRow; r <= lastRow; r++) {
						var row = rows[r];
						if (row.IsFirst && row.Line >= 0 && row.Line < lineCount)
							DrawLineGlyphs(context, row.Line, gutterLeft, GetRowTop(layout, r), glyphMarkers);
					}
				}

				if (ShowLineNumbers) {
					for (int r = firstRow; r <= lastRow; r++) {
						var row = rows[r];
						if (!row.IsFirst || row.Line < 0 || row.Line >= lineCount)
							continue;
						string label = (row.Line + 1).ToString(CultureInfo.InvariantCulture);
						var ft = GetGutterText(label, row.Line == caretLineIndex);
						double x = gutterLeft + _gutterWidth - GutterRightPadding - GutterDividerWidth - label.Length * _charWidth;
						double y = GetRowTop(layout, r) + GetTextTopOffset(row);
						context.DrawText(ft, new Point(x, y));
					}
				}
			}
		}
	}

	private void RenderSurface(DrawingContext context, CodeSurface surface)
	{
		var bounds = surface.Bounds;
		double bw = Math.Max(0, bounds.Width);
		double bh = Math.Max(0, bounds.Height);
		if (bw <= 0 || bh <= 0)
			return;

		context.FillRectangle(_codeBgBrush, new Rect(0, 0, bw, bh));
		try { DnSpy.App.Services.BackgroundImageService.Draw(context, new Rect(0, 0, bw, bh), DnSpy.App.Services.BackgroundImageTarget.DocumentViewer); } catch { }

		var doc = Document;
		var lines = doc?.Lines;
		int lineCount = lines?.Count ?? 0;
		if (doc is null || lines is null || lineCount <= 0)
			return;
		RenderWrappedSurface(context, surface, doc, lines);
	}

	// ---------------------------------------------------------------------
	// Surface control
	// ---------------------------------------------------------------------

	private sealed class CodeSurface : Control
	{
		private readonly CodeView _view;

		public CodeSurface(CodeView view)
		{
			_view = view;
			ClipToBounds = true;
			Focusable = false;
			IsTabStop = false;
			HorizontalAlignment = HorizontalAlignment.Stretch;
			VerticalAlignment = VerticalAlignment.Stretch;
		}

		protected override Size MeasureOverride(Size availableSize)
		{
			double width;
			double height;
			if (_view.WordWrap) {
				double w = availableSize.Width;
				if (!(w > 0) || double.IsNaN(w) || double.IsInfinity(w))
					w = _view.ComputeContentWidth();
				_view.EnsureWrapLayoutForMeasure(w);
				width = w;
				height = _view.ComputeContentHeight();
			}
			else {
				width = _view.ComputeContentWidth();
				height = _view.ComputeContentHeight();
			}
			if (double.IsNaN(width) || double.IsInfinity(width) || width < 0)
				width = 0;
			if (double.IsNaN(height) || double.IsInfinity(height) || height < 0)
				height = 0;
			return new Size(width, height);
		}

		public override void Render(DrawingContext context)
		{
			_view.RenderSurface(context, this);
		}
	}
}
