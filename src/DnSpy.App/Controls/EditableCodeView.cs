using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System.Text;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Indentation;
using AvaloniaEdit.Rendering;
using DnSpy.App.Services;
using DnSpy.Core.Text;
using DnSpy.Extensions;

namespace DnSpy.App.Controls;

/// <summary>Input passed to <see cref="EditableCodeView.CompletionProvider"/> (line and column are 1-based).</summary>
public sealed record CompletionRequest(string Text, int Line, int Column);

/// <summary>
/// Editable code editor backed by AvaloniaEdit, with incremental syntax highlighting driven by
/// <see cref="DnSpy.Core.Text.SyntaxHighlighter"/> and colors taken from <see cref="ThemeManager"/>.
/// </summary>
public sealed class EditableCodeView : UserControl
{
	private const string EditorFontFamilyList = "JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, Liberation Mono, monospace";
	private const double DefaultFontSize = 13.5;
	private const int CompletionDebounceMilliseconds = 150;
	private const int CompletionPageSize = 8;
	private const int SignatureHelpDebounceMilliseconds = 80;
	private const int QuickInfoHoverDelayMilliseconds = 450;
	private const int MaxMruItems = 10;
	private const double ChordTimeoutSeconds = 2;

	private static readonly char[] DefaultCommitCharacters =
	[
		' ', '{', '}', '[', ']', '(', ')', '.', ',', ':', ';',
		'+', '-', '*', '/', '%', '&', '|', '^', '!', '~',
		'=', '<', '>', '?', '@', '#', '\'', '"', '`',
	];

	private static readonly List<string> SharedMruItems = new(MaxMruItems);
	private static readonly object SharedMruLock = new();
	private static int _attachedViewCount;
	private bool _forceSuggestionMode;
	private bool _ctrlKPendingChord;
	private DateTime _ctrlKChordUtc;
	private char _pendingChordKey;
	private DateTime _pendingChordUtc;

	/// <summary>Clock source for multi-key chord expiry; tests may replace it to advance time deterministically.</summary>
	public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

	/// <summary>True while a two-key chord prefix (Ctrl+K, Ctrl+R or Ctrl+E) is waiting for its second key.</summary>
	public bool IsWaitingForChord => _ctrlKPendingChord || _pendingChordKey != '\0';

	/// <summary>Drops any pending multi-key chord state (focus loss, document switch, Escape).</summary>
	public void CancelPendingChords()
	{
		_ctrlKPendingChord = false;
		_pendingChordKey = '\0';
	}

	public static readonly StyledProperty<string?> TextProperty =
		AvaloniaProperty.Register<EditableCodeView, string?>(nameof(Text), string.Empty, defaultBindingMode: BindingMode.TwoWay);

	public static readonly StyledProperty<CodeLanguage> LanguageProperty =
		AvaloniaProperty.Register<EditableCodeView, CodeLanguage>(nameof(Language), CodeLanguage.IL);

	public static readonly StyledProperty<bool> IsReadOnlyProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(IsReadOnly), false);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<EditableCodeView, double>(nameof(FontSize), DefaultFontSize, coerce: (_, v) => double.IsFinite(v) && v >= 4 ? v : DefaultFontSize);

	public static readonly StyledProperty<bool> ShowLineNumbersProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ShowLineNumbers), true);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<EditableCodeView, string>(nameof(EditorFontFamily), EditorFontFamilyList);

	public static readonly StyledProperty<bool> WordWrapProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(WordWrap), false);

	public static readonly StyledProperty<bool> HighlightCurrentLineProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(HighlightCurrentLine), true);

	public static readonly StyledProperty<int> TabSizeProperty =
		AvaloniaProperty.Register<EditableCodeView, int>(nameof(TabSize), 4, coerce: (_, v) => Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<int> IndentationSizeProperty =
		AvaloniaProperty.Register<EditableCodeView, int>(nameof(IndentationSize), 4, coerce: (_, v) => Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<bool> ConvertTabsToSpacesProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ConvertTabsToSpaces), true);

	public static readonly StyledProperty<bool> AllowScrollBelowDocumentProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(AllowScrollBelowDocument), true);

	public static readonly StyledProperty<bool> ShowSpacesProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ShowSpaces), false);

	public static readonly StyledProperty<bool> ShowTabsProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ShowTabs), false);

	public static readonly StyledProperty<bool> ShowEndOfLineProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ShowEndOfLine), false);

	/// <summary>Unified visible-whitespace toggle (old ToggleVisSpace command): any of spaces/tabs/EOL shown.</summary>
	public bool ShowWhitespace
	{
		get => ShowSpaces || ShowTabs || ShowEndOfLine;
		set
		{
			if (ShowWhitespace == value)
				return;
			ShowSpaces = value;
			ShowTabs = value;
			ShowEndOfLine = value;
		}
	}

	public void ToggleVisibleWhitespace() => ShowWhitespace = !ShowWhitespace;

	public void ToggleWordWrap() => WordWrap = !WordWrap;

	public static readonly StyledProperty<bool> EnableHyperlinksProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(EnableHyperlinks), false);

	public static readonly StyledProperty<double> ZoomLevelProperty =
		AvaloniaProperty.Register<EditableCodeView, double>(nameof(ZoomLevel), 100d, coerce: (_, v) => double.IsFinite(v) ? Math.Clamp(v, 20, 400) : 100d);

	public static readonly StyledProperty<bool> MouseWheelZoomEnabledProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(MouseWheelZoomEnabled), true);

	public static readonly StyledProperty<bool> UseVirtualSpaceProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(UseVirtualSpace), false);

	public static readonly StyledProperty<int> HorizontalScrollBarVisibilityProperty =
		AvaloniaProperty.Register<EditableCodeView, int>(nameof(HorizontalScrollBarVisibility), 0, coerce: (_, v) => Math.Clamp(v, 0, 3));

	public static readonly StyledProperty<int> VerticalScrollBarVisibilityProperty =
		AvaloniaProperty.Register<EditableCodeView, int>(nameof(VerticalScrollBarVisibility), 0, coerce: (_, v) => Math.Clamp(v, 0, 3));

	public static readonly StyledProperty<bool> LineSeparatorsProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(LineSeparators), false);

	public static readonly StyledProperty<int> BlockStructureLineKindProperty =
		AvaloniaProperty.Register<EditableCodeView, int>(nameof(BlockStructureLineKind), 3, coerce: (_, v) => Math.Clamp(v, 0, 4));

	public static readonly StyledProperty<bool> SelectionMarginProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(SelectionMargin), true);

	public static readonly StyledProperty<bool> HighlightReferencesProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(HighlightReferences), true);

	public static readonly StyledProperty<bool> DisplayUrlsAsHyperlinksProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(DisplayUrlsAsHyperlinks), true);

	public static readonly StyledProperty<bool> WordWrapVisualGlyphsProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(WordWrapVisualGlyphs), true);

	public static readonly StyledProperty<bool> HighlightRelatedKeywordsProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(HighlightRelatedKeywords), true);

	public static readonly StyledProperty<bool> BraceMatchingProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(BraceMatching), true);

	public static readonly StyledProperty<bool> ShowBlockStructureProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ShowBlockStructure), true);

	public static readonly StyledProperty<bool> CompressEmptyOrWhitespaceLinesProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(CompressEmptyOrWhitespaceLines), false);

	public static readonly StyledProperty<bool> CompressNonLetterLinesProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(CompressNonLetterLines), false);

	public static readonly StyledProperty<bool> MinimumLineSpacingProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(MinimumLineSpacing), false);

	public static readonly StyledProperty<bool> GlyphMarginProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(GlyphMargin), true);

	public static readonly StyledProperty<bool> CutOrCopyBlankLineIfNoSelectionProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(CutOrCopyBlankLineIfNoSelection), true);

	public static readonly StyledProperty<bool> ForceClearTypeIfNeededProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(ForceClearTypeIfNeeded), false);

	private readonly TextEditor _editor;
	private readonly HighlightColorizer _colorizer;
	private readonly List<HighlightedLineState> _highlightedLines = new();
	private readonly CompletionPopupView _completionPopup;
	private readonly SignatureHelpPopupView _signatureHelpPopup;
	private readonly QuickInfoPopupView _quickInfoPopup;
	private readonly EditableGlyphMargin _glyphMargin;
	private readonly SelectionMarginControl _selectionMarginControl;
	private readonly EditableExtraHighlighter _extraHighlighter;
	private readonly EditableBlockStructureRenderer _blockStructureRenderer;
	private readonly EditableBackgroundRenderer _backgroundRenderer;
	private bool _selectionMarginInMargins;
	private bool _glyphMarginInMargins;
	private string? _caretWord;
	private HashSet<int>? _braceHighlightLines;
	private Dictionary<int, List<int>>? _braceHighlightColumns;
	private string? _relatedKeyword;
	private readonly Popup _glyphPopup;
	private readonly TextBlock _glyphPopupText;
	private readonly List<Button> _glyphPopupButtons = new();
	private readonly DispatcherTimer _completionTimer;
	private readonly DispatcherTimer _signatureHelpTimer;
	private readonly DispatcherTimer _quickInfoTimer;
	private readonly DispatcherTimer _glyphPopupHideTimer;
	private bool _pointerInGlyphPopup;
	private CodeGlyphMarker? _glyphHoverMarker;
	private int? _currentStatementLine;
	private IReadOnlyList<CodeGlyphMarker> _glyphMarkers = Array.Empty<CodeGlyphMarker>();

	private IBrush[] _tokenBrushes = Array.Empty<IBrush>();
	private ImmutableSolidColorBrush _lineSeparatorBrush = new(Colors.Gray, 0.35);
	private IBrush _plainBrush = new ImmutableSolidColorBrush(Colors.White);
	private IReadOnlyList<CSharpCompletionItem> _allCompletionItems = Array.Empty<CSharpCompletionItem>();
	private IReadOnlyList<CSharpCompletionItem> _completionItems = Array.Empty<CSharpCompletionItem>();
	private CancellationTokenSource? _completionCts;
	private int _completionGeneration;
	private int _selectedCompletionIndex = -1;
	private bool _completionOpen;
	private string _completionInputText = "";
	private bool _applyingCompletion;
	private bool _pendingBackspaceTrigger;
	private CancellationTokenSource? _signatureHelpCts;
	private int _signatureHelpGeneration;
	private CancellationTokenSource? _quickInfoCts;
	private int _quickInfoGeneration;
	private bool _quickInfoByHover;
	private Point _quickInfoAnchor;
	private bool _initialized;
	private bool _syncingFromProperty;
	private bool _syncingFromEditor;
	private bool _pendingLineChange;
	private int _pendingOldFirstLine;
	private int _pendingOldLastLine;
	private int _pendingOldLineCount;

	public EditableCodeView()
	{
		// AvaloniaEdit 12 ships its control themes as compiled XAML resources rather than
		// applying them implicitly, so include the Fluent theme in this control's style scope.
		var themeUri = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml");
		Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/"))
		{
			Source = themeUri,
		});

		_colorizer = new HighlightColorizer(this);

		_editor = new TextEditor
		{
			FontFamily = ParseFontFamily(EditorFontFamily),
			FontSize = DefaultFontSize,
			WordWrap = WordWrap,
			ShowLineNumbers = ShowLineNumbers,
			IsReadOnly = false,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Padding = new Thickness(4, 4, 4, 4),
			Options = new TextEditorOptions
			{
				IndentationSize = IndentationSize,
				ConvertTabsToSpaces = ConvertTabsToSpaces,
				AllowScrollBelowDocument = AllowScrollBelowDocument,
				EnableHyperlinks = EnableHyperlinks,
				HighlightCurrentLine = HighlightCurrentLine,
				ShowSpaces = ShowSpaces,
				ShowTabs = ShowTabs,
				ShowEndOfLine = ShowEndOfLine,
				EnableRectangularSelection = true,
				EnableVirtualSpace = UseVirtualSpace,
			},
		};

		_editor.TextArea.IndentationStrategy = new EditableIndentationStrategy(this);
		AddHandler(PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
		_editor.TextArea.TextView.LineTransformers.Add(_colorizer);
		_extraHighlighter = new EditableExtraHighlighter(this);
		_editor.TextArea.TextView.LineTransformers.Add(_extraHighlighter);
		_editor.TextArea.TextView.BackgroundRenderers.Add(new EditableLineSeparatorRenderer(this));
		_blockStructureRenderer = new EditableBlockStructureRenderer(this);
		_editor.TextArea.TextView.BackgroundRenderers.Add(_blockStructureRenderer);
		_backgroundRenderer = new EditableBackgroundRenderer(this);
		_editor.TextArea.TextView.BackgroundRenderers.Add(_backgroundRenderer);
		_selectionMarginControl = new SelectionMarginControl(this);
		_editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
		_editor.Document.Changing += OnDocumentChanging;
		_editor.Document.Changed += OnDocumentChanged;
		_editor.Document.TextChanged += OnDocumentTextChanged;
		_editor.TextArea.TextEntered += OnTextEntered;
		_editor.TextArea.PointerPressed += OnEditorPointerPressed;
		_editor.TextArea.LostFocus += OnEditorLostFocus;
		_editor.TextArea.TextView.ScrollOffsetChanged += OnTextViewScrollOffsetChanged;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

		_completionTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(CompletionDebounceMilliseconds),
		};
		_completionTimer.Tick += OnCompletionTimerTick;
		_completionPopup = new CompletionPopupView(this, _editor.TextArea.TextView);
		_completionPopup.ItemClicked += OnCompletionItemClicked;
		_completionPopup.ItemHovered += OnCompletionItemHovered;
		_completionPopup.FilterToggled += OnCompletionFilterToggled;
		((ISetLogicalParent)_completionPopup.Popup).SetParent(this);

		_signatureHelpTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(SignatureHelpDebounceMilliseconds),
		};
		_signatureHelpTimer.Tick += OnSignatureHelpTimerTick;
		_signatureHelpPopup = new SignatureHelpPopupView(this, _editor.TextArea.TextView);
		((ISetLogicalParent)_signatureHelpPopup.Popup).SetParent(this);

		_quickInfoTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(QuickInfoHoverDelayMilliseconds),
		};
		_quickInfoTimer.Tick += OnQuickInfoTimerTick;
		_quickInfoPopup = new QuickInfoPopupView(this, _editor.TextArea.TextView);
		((ISetLogicalParent)_quickInfoPopup.Popup).SetParent(this);

		_editor.TextArea.TextEntering += OnTextEntering;
		_editor.TextArea.TextView.PointerMoved += OnTextViewPointerMoved;
		_editor.TextArea.TextView.PointerExited += OnTextViewPointerExited;

		_glyphMargin = new EditableGlyphMargin();
		_glyphMargin.GlyphClicked += (_, args) => GlyphMarginClicked?.Invoke(this, args);
		_glyphMargin.GlyphDoubleClicked += (_, args) => GlyphMarginDoubleClicked?.Invoke(this, args);
		_glyphMargin.HoverChanged += OnGlyphMarginHoverChanged;
		try { _editor.TextArea.LeftMargins.Insert(0, _glyphMargin); _glyphMarginInMargins = true; } catch { }
		try { _editor.TextArea.LeftMargins.Insert(0, _selectionMarginControl); _selectionMarginInMargins = true; } catch { }

		_glyphPopupText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
		var glyphButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
		void AddGlyphButton(string header, CodeGlyphAction action)
		{
			var button = new Button { Content = header, FontSize = 11, Padding = new Thickness(6, 2), MinHeight = 22 };
			button.Click += (_, _) => InvokeGlyphAction(action);
			glyphButtons.Children.Add(button);
			_glyphPopupButtons.Add(button);
		}
		AddGlyphButton(Localization.T("Delete"), CodeGlyphAction.Delete);
		AddGlyphButton(Localization.T("Enable"), CodeGlyphAction.Enable);
		AddGlyphButton(Localization.T("Disable"), CodeGlyphAction.Disable);
		AddGlyphButton(Localization.T("Edit Settings"), CodeGlyphAction.EditSettings);
		AddGlyphButton(Localization.T("Tracepoint"), CodeGlyphAction.Tracepoint);
		var glyphPanel = new StackPanel();
		glyphPanel.Children.Add(_glyphPopupText);
		glyphPanel.Children.Add(glyphButtons);
		var glyphBorder = new Border
		{
			Background = new ImmutableSolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
			BorderBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(2),
			Padding = new Thickness(8, 5),
			Child = glyphPanel,
			MaxWidth = 440,
		};
		_glyphPopup = new Popup
		{
			Child = glyphBorder,
			PlacementTarget = _editor.TextArea.TextView,
			Placement = PlacementMode.Pointer,
			HorizontalOffset = 14,
			VerticalOffset = 12,
			IsLightDismissEnabled = false,
			Focusable = false,
			IsHitTestVisible = true,
		};
		_glyphPopupHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
		_glyphPopupHideTimer.Tick += (_, _) =>
		{
			_glyphPopupHideTimer.Stop();
			if (!_pointerInGlyphPopup && _glyphHoverMarker is null)
				_glyphPopup.IsOpen = false;
		};
		glyphBorder.PointerEntered += (_, _) => { _pointerInGlyphPopup = true; _glyphPopupHideTimer.Stop(); };
		glyphBorder.PointerExited += (_, _) =>
		{
			_pointerInGlyphPopup = false;
			if (_glyphPopup is { IsOpen: true })
				_glyphPopupHideTimer.Start();
		};
		((ISetLogicalParent)_glyphPopup).SetParent(this);
		_glyphPopup.Closed += (_, _) => { _pointerInGlyphPopup = false; };

		_editor.ContextMenu = BuildEditorContextMenu();
		Content = _editor;

		ApplyTheme();

		_editor.FontSize = FontSize;
		_editor.IsReadOnly = IsReadOnly;
		_editor.ShowLineNumbers = ShowLineNumbers;
		_editor.WordWrap = WordWrap;
		_editor.FontFamily = ParseFontFamily(EditorFontFamily);
		ApplyEditorOptions();
		ApplyZoomFontSize();
		ApplyScrollBarVisibility();
		ApplyTextRenderingMode();
		_initialized = true;
		RefreshHighlightNow();
	}

	private void ApplyTextRenderingMode()
	{
		var mode = ForceClearTypeIfNeeded ? TextRenderingMode.SubpixelAntialias : TextRenderingMode.Unspecified;
		TextOptions.SetTextRenderingMode(this, mode);
		TextOptions.SetTextRenderingMode(_editor, mode);
		if (_editor.TextArea?.TextView is { } view)
			TextOptions.SetTextRenderingMode(view, mode);
	}

	private ContextMenu BuildEditorContextMenu()
	{
		MenuItem Item(string header, Action action, string? gesture = null)
		{
			var item = new MenuItem { Header = Localization.T(header) };
			if (!string.IsNullOrWhiteSpace(gesture))
			{
				try { item.InputGesture = KeyGesture.Parse(gesture); }
				catch { }
			}
			item.Click += (_, _) => action();
			return item;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Undo", () => _editor.Undo(), "Ctrl+Z"));
		menu.Items.Add(Item("Redo", () => _editor.Redo(), "Ctrl+Y"));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Cut", () => Cut(), "Ctrl+X"));
		menu.Items.Add(Item("Copy", () => Copy(), "Ctrl+C"));
		menu.Items.Add(Item("Paste", () => _editor.Paste(), "Ctrl+V"));
		menu.Items.Add(Item("Select All", () => _editor.SelectAll(), "Ctrl+A"));
		menu.Items.Add(Item("Select Current Word", () => SelectCurrentWord(), "Ctrl+W"));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Cut Line", () => CutLine(), "Ctrl+L"));
		menu.Items.Add(Item("Delete Line", () => DeleteLine(), "Ctrl+Shift+L"));
		menu.Items.Add(Item("Open Line Above", () => OpenLineAbove(), "Ctrl+Enter"));
		menu.Items.Add(Item("Open Line Below", () => OpenLineBelow(), "Ctrl+Shift+Enter"));
		menu.Items.Add(Item("Transpose Character", () => TransposeCharacter(), "Ctrl+T"));
		menu.Items.Add(Item("Transpose Word", () => TransposeWord(), "Ctrl+Shift+T"));
		menu.Items.Add(Item("Transpose Line", () => TransposeLine(), "Shift+Alt+T"));
		menu.Items.Add(Item("Delete Word Left", () => DeleteWordLeft(), "Ctrl+Backspace"));
		menu.Items.Add(Item("Delete Word Right", () => DeleteWordRight(), "Ctrl+Delete"));
		menu.Items.Add(Item("Move Lines Up", () => MoveLinesUp(), "Alt+Up"));
		menu.Items.Add(Item("Move Lines Down", () => MoveLinesDown(), "Alt+Down"));
		menu.Items.Add(Item("Indent Selection", () => IndentSelection(), "Tab"));
		menu.Items.Add(Item("Unindent Selection", () => UnindentSelection(), "Shift+Tab"));
		menu.Items.Add(Item("Upper Case", () => ConvertSelectionCase(TextCaseKind.Upper), "Ctrl+Shift+U"));
		menu.Items.Add(Item("Lower Case", () => ConvertSelectionCase(TextCaseKind.Lower), "Ctrl+U"));
		menu.Items.Add(Item("Title Case", () => ConvertSelectionCase(TextCaseKind.Title)));
		menu.Items.Add(Item("Toggle Case", () => ConvertSelectionCase(TextCaseKind.Toggle)));
		menu.Items.Add(Item("Convert Tabs to Spaces", () => ConvertTabsToSpacesInSelection(), "Ctrl+Shift+Q"));
		menu.Items.Add(Item("Convert Spaces to Tabs", () => ConvertSpacesToTabsInSelection(), "Ctrl+Q"));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Find…", () => FindRequested?.Invoke(this, EventArgs.Empty), "Ctrl+F"));
		menu.Items.Add(Item("Replace…", () => ReplaceRequested?.Invoke(this, EventArgs.Empty), "Ctrl+Shift+H"));
		menu.Items.Add(Item("Incremental Search", () => IncrementalSearchRequested?.Invoke(this, EventArgs.Empty), "Ctrl+I"));
		menu.Items.Add(Item("Incremental Search Backward", () => IncrementalSearchBackwardRequested?.Invoke(this, EventArgs.Empty), "Ctrl+Shift+I"));
		menu.Items.Add(Item("Go To Line…", () => GoToLineRequested?.Invoke(this, EventArgs.Empty), "Ctrl+G"));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Compile", () => CompileRequested?.Invoke(this, EventArgs.Empty), "Ctrl+Enter"));
		return menu;
	}

	/// <summary>True when the editor has an undoable user edit.</summary>
	public bool CanUndo => _editor.CanUndo;

	/// <summary>True when the editor has a redoable user edit.</summary>
	public bool CanRedo => _editor.CanRedo;

	/// <summary>
	/// Copies the selection, or the current line when there is no selection. When
	/// <see cref="CutOrCopyBlankLineIfNoSelection"/> is false a whitespace-only line is not copied.
	/// </summary>
	public void Copy()
	{
		if (_editor.SelectionLength > 0)
		{
			_editor.Copy();
			return;
		}
		TryCopyCurrentLine(cut: false);
	}

	/// <summary>Cuts the selection, or the current line when there is no selection (blank-line option honored).</summary>
	public void Cut()
	{
		if (_editor.SelectionLength > 0)
		{
			_editor.Cut();
			return;
		}
		TryCopyCurrentLine(cut: true);
	}

	private bool TryCopyCurrentLine(bool cut)
	{
		var doc = _editor.Document;
		if (doc is null || doc.TextLength == 0)
			return false;
		if (cut && (IsReadOnly || _editor.IsReadOnly))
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
			// Clipboard can be unavailable in headless hosts; cut still edits the document.
		}
		if (cut)
		{
			doc.Remove(line.Offset, line.TotalLength);
			_editor.CaretOffset = Math.Min(line.Offset, doc.TextLength);
		}
		return true;
	}

	/// <summary>Reverts the last user edit.</summary>
	public void Undo() => _editor.Undo();

	/// <summary>Reapplies the last undone edit.</summary>
	public void Redo() => _editor.Redo();

	// ---------------------------------------------------------------------
	// Public properties
	// ---------------------------------------------------------------------

	public string? Text
	{
		get => GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	public CodeLanguage Language
	{
		get => GetValue(LanguageProperty);
		set => SetValue(LanguageProperty, value);
	}

	public bool IsReadOnly
	{
		get => GetValue(IsReadOnlyProperty);
		set => SetValue(IsReadOnlyProperty, value);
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

	public string EditorFontFamily
	{
		get => GetValue(EditorFontFamilyProperty);
		set => SetValue(EditorFontFamilyProperty, value);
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

	public bool AllowScrollBelowDocument
	{
		get => GetValue(AllowScrollBelowDocumentProperty);
		set => SetValue(AllowScrollBelowDocumentProperty, value);
	}

	public bool ShowSpaces
	{
		get => GetValue(ShowSpacesProperty);
		set => SetValue(ShowSpacesProperty, value);
	}

	public bool ShowTabs
	{
		get => GetValue(ShowTabsProperty);
		set => SetValue(ShowTabsProperty, value);
	}

	public bool ShowEndOfLine
	{
		get => GetValue(ShowEndOfLineProperty);
		set => SetValue(ShowEndOfLineProperty, value);
	}

	public bool EnableHyperlinks
	{
		get => GetValue(EnableHyperlinksProperty);
		set => SetValue(EnableHyperlinksProperty, value);
	}

	/// <summary>Zoom percentage (20..400) multiplied with <see cref="FontSize"/>.</summary>
	public double ZoomLevel
	{
		get => GetValue(ZoomLevelProperty);
		set => SetValue(ZoomLevelProperty, value);
	}

	public bool MouseWheelZoomEnabled
	{
		get => GetValue(MouseWheelZoomEnabledProperty);
		set => SetValue(MouseWheelZoomEnabledProperty, value);
	}

	public bool UseVirtualSpace
	{
		get => GetValue(UseVirtualSpaceProperty);
		set => SetValue(UseVirtualSpaceProperty, value);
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

	public bool LineSeparators
	{
		get => GetValue(LineSeparatorsProperty);
		set => SetValue(LineSeparatorsProperty, value);
	}

	public int BlockStructureLineKind
	{
		get => GetValue(BlockStructureLineKindProperty);
		set => SetValue(BlockStructureLineKindProperty, value);
	}

	public bool SelectionMargin
	{
		get => GetValue(SelectionMarginProperty);
		set => SetValue(SelectionMarginProperty, value);
	}

	public bool HighlightReferences
	{
		get => GetValue(HighlightReferencesProperty);
		set => SetValue(HighlightReferencesProperty, value);
	}

	public bool DisplayUrlsAsHyperlinks
	{
		get => GetValue(DisplayUrlsAsHyperlinksProperty);
		set => SetValue(DisplayUrlsAsHyperlinksProperty, value);
	}

	public bool WordWrapVisualGlyphs
	{
		get => GetValue(WordWrapVisualGlyphsProperty);
		set => SetValue(WordWrapVisualGlyphsProperty, value);
	}

	public bool HighlightRelatedKeywords
	{
		get => GetValue(HighlightRelatedKeywordsProperty);
		set => SetValue(HighlightRelatedKeywordsProperty, value);
	}

	public bool BraceMatching
	{
		get => GetValue(BraceMatchingProperty);
		set => SetValue(BraceMatchingProperty, value);
	}

	public bool ShowBlockStructure
	{
		get => GetValue(ShowBlockStructureProperty);
		set => SetValue(ShowBlockStructureProperty, value);
	}

	public bool CompressEmptyOrWhitespaceLines
	{
		get => GetValue(CompressEmptyOrWhitespaceLinesProperty);
		set => SetValue(CompressEmptyOrWhitespaceLinesProperty, value);
	}

	public bool CompressNonLetterLines
	{
		get => GetValue(CompressNonLetterLinesProperty);
		set => SetValue(CompressNonLetterLinesProperty, value);
	}

	public bool MinimumLineSpacing
	{
		get => GetValue(MinimumLineSpacingProperty);
		set => SetValue(MinimumLineSpacingProperty, value);
	}

	public bool GlyphMargin
	{
		get => GetValue(GlyphMarginProperty);
		set => SetValue(GlyphMarginProperty, value);
	}

	public bool CutOrCopyBlankLineIfNoSelection
	{
		get => GetValue(CutOrCopyBlankLineIfNoSelectionProperty);
		set => SetValue(CutOrCopyBlankLineIfNoSelectionProperty, value);
	}

	public bool ForceClearTypeIfNeeded
	{
		get => GetValue(ForceClearTypeIfNeededProperty);
		set => SetValue(ForceClearTypeIfNeededProperty, value);
	}

	/// <summary>Effective rendered font size including <see cref="ZoomLevel"/>.</summary>
	public double EffectiveFontSize => FontSize * (Math.Clamp(ZoomLevel, 20, 400) / 100.0);

	/// <summary>True when the completion popup is in suggestion (consume-first / no selection) mode.</summary>
	public bool IsSuggestionModeToggled => _forceSuggestionMode;

	public void SetZoom(double zoomLevel)
	{
		var clamped = double.IsFinite(zoomLevel) ? Math.Clamp(zoomLevel, 20, 400) : 100d;
		if (Math.Abs(ZoomLevel - clamped) < 0.001)
			return;
		SetCurrentValue(ZoomLevelProperty, clamped);
	}

	public void ZoomIn() => SetZoom(CodeView.GetNextZoomInLevel(ZoomLevel));
	public void ZoomOut() => SetZoom(CodeView.GetNextZoomOutLevel(ZoomLevel));
	public void ResetZoom() => SetZoom(100);

	/// <summary>
	/// Completion source; receives the full editor text and 1-based caret line/column. When null,
	/// completion is unavailable (for example the editable IL editor).
	/// </summary>
	public Func<CompletionRequest, CancellationToken, Task<IReadOnlyList<CSharpCompletionItem>>>? CompletionProvider { get; set; }

	/// <summary>True while the completion popup is visible.</summary>
	public bool IsCompletionOpen => _completionOpen;

	/// <summary>Items currently shown in the completion popup (empty when closed).</summary>
	public IReadOnlyList<CSharpCompletionItem> CompletionItems => _completionItems;

	/// <summary>Index of the highlighted completion item, or -1 when closed.</summary>
	public int SelectedCompletionIndex => _selectedCompletionIndex;

	/// <summary>The completion popup control (for tests/automation).</summary>
	public Popup CompletionPopup => _completionPopup.Popup;

	/// <summary>Row controls inside the completion popup list (for tests/automation).</summary>
	public IReadOnlyList<Control> CompletionRows => _completionPopup.Rows;

	/// <summary>The 16 completion category filters (shared state with the popup toggles).</summary>
	public IReadOnlyList<CompletionFilterItem> CompletionFilters => _completionPopup.Filters;

	/// <summary>Filter toggle buttons shown at the bottom of the completion popup.</summary>
	public IReadOnlyList<ToggleButton> CompletionFilterButtons => _completionPopup.FilterButtons;

	/// <summary>Text shown in the separate completion description popup (signature + docs).</summary>
	public string? CompletionDescriptionText => _completionPopup.DescriptionText;

	/// <summary>True when the completion description popup is visible.</summary>
	public bool IsCompletionDescriptionVisible => _completionPopup.IsDescriptionVisible;

	/// <summary>Signature help provider (parameter info on '(' / ',').</summary>
	public Func<CompletionRequest, CancellationToken, Task<CSharpSignatureHelp?>>? SignatureHelpProvider { get; set; }

	/// <summary>Quick info provider (hover and Ctrl+K, Ctrl+I).</summary>
	public Func<CompletionRequest, CancellationToken, Task<CSharpQuickInfo?>>? QuickInfoProvider { get; set; }

	/// <summary>True while the signature help popup is visible.</summary>
	public bool IsSignatureHelpOpen => _signatureHelpPopup.IsOpen;

	/// <summary>Current signature help data, or null when closed.</summary>
	public CSharpSignatureHelp? SignatureHelp => _signatureHelpPopup.Help;

	/// <summary>Index of the signature currently highlighted in the signature help popup.</summary>
	public int SelectedSignatureIndex => _signatureHelpPopup.SelectedSignatureIndex;

	/// <summary>The signature help popup control (for tests/automation).</summary>
	public Popup SignatureHelpPopup => _signatureHelpPopup.Popup;

	/// <summary>Text of the active signature shown in the signature help popup.</summary>
	public string? SignatureHelpText => _signatureHelpPopup.SignatureText;

	/// <summary>True while the quick info popup is visible.</summary>
	public bool IsQuickInfoOpen => _quickInfoPopup.IsOpen;

	/// <summary>Current quick info data, or null when closed.</summary>
	public CSharpQuickInfo? QuickInfo => _quickInfoPopup.Info;

	/// <summary>The quick info popup control (for tests/automation).</summary>
	public Popup QuickInfoPopup => _quickInfoPopup.Popup;

	/// <summary>Text of the active quick info popup.</summary>
	public string? QuickInfoText => _quickInfoPopup.Text;

	/// <summary>Glyph margin markers (shared <see cref="CodeGlyphMarker"/> model with CodeView).</summary>
	public IReadOnlyList<CodeGlyphMarker> GlyphMarkers
	{
		get => _glyphMarkers;
		set
		{
			_glyphMarkers = value ?? Array.Empty<CodeGlyphMarker>();
			if (_glyphMargin is not null)
				_glyphMargin.Markers = _glyphMarkers;
		}
	}

	/// <summary>1-based line of the current debugger statement (arrow marker).</summary>
	public int? CurrentStatementLine
	{
		get => _currentStatementLine;
		set
		{
			_currentStatementLine = value;
			if (_glyphMargin is not null)
				_glyphMargin.CurrentStatementLine = value;
		}
	}

	/// <summary>The editable glyph margin control.</summary>
	public EditableGlyphMargin GlyphMarginControl => _glyphMargin;

	/// <summary>The glyph hover popup (tooltip + action buttons).</summary>
	public Popup GlyphTooltipPopup => _glyphPopup;

	/// <summary>Buttons in the glyph hover popup (Delete/Enable/Disable/Edit Settings/Tracepoint).</summary>
	public IReadOnlyList<Button> GlyphPopupButtons => _glyphPopupButtons;

	/// <summary>True while the glyph hover popup is open.</summary>
	public bool IsGlyphTooltipOpen => _glyphPopup?.IsOpen == true;

	/// <summary>Tooltip text currently shown in the glyph popup, or null.</summary>
	public string? ActiveGlyphTooltipText => _glyphPopup?.IsOpen == true ? _glyphPopupText.Text : null;

	/// <summary>Immediately shows the glyph popup for a 1-based line (hover and tests).</summary>
	public bool TryShowGlyphTooltip(int line1Based)
	{
		var marker = _glyphMarkers.FirstOrDefault(m => m.Line == line1Based);
		if (marker is null)
			return false;
		_glyphHoverMarker = marker;
		_glyphPopupText.Text = marker.ToolTip + "\n" + Localization.T("Click toggles; double-click edits settings; Ctrl+F9 toggles enable/disable");
		bool isBookmark = marker.Kind is CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled;
		foreach (var button in _glyphPopupButtons)
			button.IsVisible = !isBookmark;
		_glyphPopup.PlacementTarget = _editor.TextArea.TextView;
		_glyphPopup.IsOpen = true;
		return true;
	}

	/// <summary>Closes the glyph hover popup.</summary>
	public void HideGlyphTooltip()
	{
		_glyphPopupHideTimer?.Stop();
		if (_glyphPopup is { IsOpen: true })
			_glyphPopup.IsOpen = false;
		_glyphHoverMarker = null;
	}

	/// <summary>Raised when a glyph margin marker is clicked (single click).</summary>
	public event EventHandler<CodeGlyphClickEventArgs>? GlyphMarginClicked;

	/// <summary>Raised when a glyph margin marker is double-clicked.</summary>
	public event EventHandler<CodeGlyphClickEventArgs>? GlyphMarginDoubleClicked;

	/// <summary>Raised when a glyph hover popup action is chosen.</summary>
	public event EventHandler<CodeGlyphActionEventArgs>? GlyphActionRequested;

	// ---------------------------------------------------------------------
	// Public events
	// ---------------------------------------------------------------------

	/// <summary>Raised when the caret moves; line and column are 1-based.</summary>
	public event EventHandler<(int Line, int Column)>? CaretPositionChanged;

	/// <summary>Raised when the text is changed by the user rather than by setting <see cref="Text"/>.</summary>
	public event EventHandler? TextModified;

	/// <summary>Raised when the completion popup opens, updates its selection or closes.</summary>
	public event EventHandler? CompletionStateChanged;

	/// <summary>Raised when the signature help popup opens, changes overload or closes.</summary>
	public event EventHandler? SignatureHelpStateChanged;

	/// <summary>Raised when the quick info popup opens, updates or closes.</summary>
	public event EventHandler? QuickInfoStateChanged;

	public event EventHandler? FindRequested;
	public event EventHandler? ReplaceRequested;
	public event EventHandler? IncrementalSearchRequested;
	public event EventHandler? IncrementalSearchBackwardRequested;
	public event EventHandler? GoToLineRequested;
	public event EventHandler? CompileRequested;
	public event EventHandler? ZoomLevelChanged;

	// ---------------------------------------------------------------------
	// Public methods
	// ---------------------------------------------------------------------

	public void FocusEditor()
	{
		_editor.TextArea.Focus();
	}

	/// <summary>Integer-argument GOTOLINE command: clamps out-of-range lines/columns.</summary>
	public void GoToLineClamped(int lineNumber, int columnNumber = 1) => SetCaretPosition(lineNumber, columnNumber);

	/// <summary>Moves the caret to the start of the given 1-based line and scrolls it into view.</summary>
	public void GoToLine(int lineNumber)
	{
		var doc = _editor.Document;
		if (doc is null || doc.LineCount <= 0)
			return;
		int line = Math.Clamp(lineNumber, 1, doc.LineCount);
		var docLine = doc.GetLineByNumber(line);
		_editor.Select(docLine.Offset, 0);
		_editor.CaretOffset = docLine.Offset;
		_editor.ScrollToLine(line);
		ScrollToLineWhenMeasured(line);
	}

	/// <summary>Moves the caret to the given 1-based line and column and scrolls it into view.</summary>
	public void SetCaretPosition(int lineNumber, int columnNumber)
	{
		var doc = _editor.Document;
		if (doc is null || doc.LineCount <= 0)
			return;
		int line = Math.Clamp(lineNumber, 1, doc.LineCount);
		var docLine = doc.GetLineByNumber(line);
		int maxColumn = docLine.Length + 1;
		int column = Math.Clamp(columnNumber, 1, Math.Max(1, maxColumn));
		int offset = Math.Clamp(docLine.Offset + column - 1, 0, doc.TextLength);
		_editor.Select(offset, 0);
		_editor.CaretOffset = offset;
		_editor.ScrollToLine(line);
		ScrollToLineWhenMeasured(line);
	}

	// AvaloniaEdit cannot scroll to a line reliably before the text view has measured
	// its lines (e.g. right after the window opens); retry once layout has run.
	private void ScrollToLineWhenMeasured(int line)
	{
		Dispatcher.UIThread.Post(() =>
		{
			var doc = _editor.Document;
			if (doc is null || line < 1 || line > doc.LineCount)
				return;
			try { _editor.TextArea.TextView.EnsureVisualLines(); } catch { }
			_editor.ScrollToLine(line);
		}, DispatcherPriority.Background);
	}

	/// <summary>Vertical scroll offset of the editor's text view (used by tests/automation).</summary>
	public double VerticalScrollOffset => _editor.TextArea.TextView.ScrollOffset.Y;

	/// <summary>Current caret offset (0-based) in the editor document.</summary>
	public int CaretOffset
	{
		get => Math.Clamp(_editor.CaretOffset, 0, _editor.Document?.TextLength ?? 0);
		set
		{
			int offset = Math.Clamp(value, 0, _editor.Document?.TextLength ?? 0);
			_editor.Select(offset, 0);
			_editor.CaretOffset = offset;
		}
	}

	/// <summary>Selects a document range (start/length offsets) and scrolls it into view.</summary>
	public void SelectRange(int start, int length)
	{
		var doc = _editor.Document;
		if (doc is null)
			return;
		start = Math.Clamp(start, 0, doc.TextLength);
		length = Math.Clamp(length, 0, doc.TextLength - start);
		_editor.Select(start, length);
		_editor.CaretOffset = start + length;
		try { _editor.ScrollTo(doc.GetLocation(start).Line, doc.GetLocation(start + length).Line); }
		catch { }
	}

	/// <summary>Selects a range without changing focus (used by find/highlight while typing).</summary>
	public void SelectAndReveal(int start, int length)
	{
		var doc = _editor.Document;
		if (doc is null)
			return;
		start = Math.Clamp(start, 0, doc.TextLength);
		length = Math.Clamp(length, 0, doc.TextLength - start);
		_editor.Select(start, length);
		int line = doc.GetLineByOffset(start).LineNumber;
		_editor.ScrollToLine(line);
	}

	/// <summary>Replaces text in the document as an undoable edit.</summary>
	public bool ReplaceRange(int start, int length, string replacement)
	{
		var doc = _editor.Document;
		if (doc is null || IsReadOnly || _editor.IsReadOnly)
			return false;
		start = Math.Clamp(start, 0, doc.TextLength);
		length = Math.Clamp(length, 0, doc.TextLength - start);
		string text = replacement ?? string.Empty;
		bool same = length == text.Length && string.Equals(doc.GetText(start, length), text, StringComparison.Ordinal);
		if (!same)
			doc.Replace(start, length, text);
		int caret = Math.Clamp(start + text.Length, 0, doc.TextLength);
		_editor.Select(caret, 0);
		_editor.CaretOffset = caret;
		return true;
	}

	/// <summary>Returns the caret line and column, both 1-based.</summary>
	public (int Line, int Column) GetCaretPosition()
	{
		var doc = _editor.Document;
		if (doc is null)
			return (1, 1);
		int offset = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		var location = doc.GetLocation(offset);
		return (location.Line, location.Column);
	}

	public void SelectAll()
	{
		_editor.SelectAll();
	}

	/// <summary>Currently selected editor text (tests/automation).</summary>
	public string SelectedText => _editor.SelectedText ?? "";

	/// <summary>
	/// <summary>
	/// Requests completions immediately (Ctrl+Space semantics) and updates the popup. Returns once the
	/// provider has completed and the popup state has been updated.
	/// </summary>
	public async Task TriggerCompletionAsync()
	{
		if (!CanShowCompletion) {
			CloseCompletion();
			return;
		}
		CancelPendingCompletion();
		int generation = ++_completionGeneration;
		await RunCompletionRequestAsync(generation);
	}

	/// <summary>Hides the completion popup and cancels any pending request.</summary>
	public void CloseCompletion()
	{
		CancelPendingCompletion();
		bool changed = _completionOpen || _completionItems.Count > 0 || _selectedCompletionIndex >= 0;
		_completionOpen = false;
		_allCompletionItems = Array.Empty<CSharpCompletionItem>();
		_completionItems = Array.Empty<CSharpCompletionItem>();
		_selectedCompletionIndex = -1;
		_completionInputText = "";
		_completionPopup.Close();
		_completionPopup.Clear();
		_completionPopup.ResetFilterStates();
		foreach (var filter in _completionPopup.Filters)
			filter.IsChecked = false;
		if (changed)
			CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Toggles one of the 16 completion category filters (by its Alt+letter access key).</summary>
	public bool ToggleCompletionFilter(string accessKey)
	{
		if (!_completionOpen || string.IsNullOrEmpty(accessKey))
			return false;
		return _completionPopup.ToggleFilter(accessKey);
	}

	/// <summary>Accepts the selected completion item, replacing its range and keeping focus in the editor.</summary>
	public void AcceptCompletion()
	{
		if (!_completionOpen || _completionItems.Count == 0 || _selectedCompletionIndex < 0 || _selectedCompletionIndex >= _completionItems.Count) {
			CloseCompletion();
			return;
		}
		if (IsReadOnly || _editor.IsReadOnly) {
			CloseCompletion();
			return;
		}

		int index = Math.Clamp(_selectedCompletionIndex, 0, _completionItems.Count - 1);
		var item = _completionItems[index];
		RememberMru(CompletionPopupView.GetListText(item));
		var doc = _editor.Document;
		int start = doc is null ? 0 : Math.Clamp(item.ReplaceStart, 0, doc.TextLength);
		int length = doc is null ? 0 : Math.Clamp(item.ReplaceLength, 0, doc.TextLength - start);
		string insertion = item.InsertionText ?? string.Empty;

		_applyingCompletion = true;
		try {
			if (doc is not null) {
				bool sameText = length == insertion.Length &&
					string.Equals(doc.GetText(start, length), insertion, StringComparison.Ordinal);
				if (!sameText)
					doc.Replace(start, length, insertion);
				int caret = Math.Clamp(start + insertion.Length + item.CaretOffset, 0, doc.TextLength);
				_editor.Select(caret, 0);
				_editor.CaretOffset = caret;
			}
		}
		finally {
			_applyingCompletion = false;
			CloseCompletion();
			_editor.TextArea.Focus();
		}
	}

	/// <summary>
	/// Processes a completion/signature-help/quick-info key. Returns true when the key was
	/// consumed; returns false when the editor should handle the key normally.
	/// </summary>
	public bool HandleCompletionKey(KeyEventArgs e)
	{
		if (_completionOpen) {
			if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && TryGetAccessKeyLetter(e.Key, out var accessKey)) {
				if (ToggleCompletionFilter(accessKey)) {
					e.Handled = true;
					return true;
				}
			}
			switch (e.Key) {
				case Key.Up:
					MoveCompletionSelection(-1);
					e.Handled = true;
					return true;
				case Key.Down:
					MoveCompletionSelection(1);
					e.Handled = true;
					return true;
				case Key.PageUp:
					MoveCompletionSelection(-CompletionPageSize);
					e.Handled = true;
					return true;
				case Key.PageDown:
					MoveCompletionSelection(CompletionPageSize);
					e.Handled = true;
					return true;
				case Key.Enter:
					if (_selectedCompletionIndex >= 0 && _selectedCompletionIndex < _completionItems.Count) {
						var item = _completionItems[_selectedCompletionIndex];
						bool passThrough = ShouldPassThroughEnterKey(item);
						AcceptCompletion();
						e.Handled = !passThrough;
						return !passThrough;
					}
					CloseCompletion();
					e.Handled = false;
					return false;
				case Key.Tab:
					if (_selectedCompletionIndex >= 0 && _selectedCompletionIndex < _completionItems.Count) {
						e.Handled = true;
						AcceptCompletion();
						return true;
					}
					CloseCompletion();
					return false;
				case Key.Escape:
					e.Handled = true;
					CloseCompletion();
					return true;
				case Key.Home:
					if (_completionItems.Count > 0) {
						SelectCompletion(0);
						e.Handled = true;
						return true;
					}
					return false;
				case Key.End:
					if (_completionItems.Count > 0) {
						SelectCompletion(_completionItems.Count - 1);
						e.Handled = true;
						return true;
					}
					return false;
				case Key.Left:
				case Key.Right:
				case Key.Delete:
					CloseCompletion();
					return false;
				case Key.Back:
					// Baseline Roslyn keeps the completion session open while deleting filter text.
					return false;
				default:
					return false;
			}
		}

		if (_signatureHelpPopup.IsOpen) {
			if ((e.Key == Key.Up || e.Key == Key.Down) &&
				!e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
				!e.KeyModifiers.HasFlag(KeyModifiers.Alt)) {
				_signatureHelpPopup.CycleSignature(e.Key == Key.Up ? -1 : 1);
				e.Handled = true;
				SignatureHelpStateChanged?.Invoke(this, EventArgs.Empty);
				return true;
			}
			if (e.Key == Key.Escape) {
				e.Handled = true;
				DismissSignatureHelp();
				return true;
			}
		}

		if (_quickInfoPopup.IsOpen && e.Key == Key.Escape) {
			e.Handled = true;
			DismissQuickInfo();
			return true;
		}
		return false;
	}

	/// <summary>Selects the given completion index (clamped) and scrolls it into view.</summary>
	public void SelectCompletion(int index)
	{
		if (!_completionOpen || _completionItems.Count == 0)
			return;
		int next = Math.Clamp(index, 0, _completionItems.Count - 1);
		if (next == _selectedCompletionIndex)
			return;
		_selectedCompletionIndex = next;
		_completionPopup.Select(next, ensureVisible: true);
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Requests signature help (parameter info) immediately at the caret.</summary>
	public async Task TriggerSignatureHelpAsync()
	{
		if (!CanShowSignatureHelp) {
			DismissSignatureHelp();
			return;
		}
		CancelPendingSignatureHelp();
		int generation = ++_signatureHelpGeneration;
		await RunSignatureHelpRequestAsync(generation);
	}

	/// <summary>Hides the signature help popup.</summary>
	public void DismissSignatureHelp()
	{
		CancelPendingSignatureHelp();
		bool changed = _signatureHelpPopup.IsOpen || _signatureHelpPopup.Help is not null || _signatureHelpPopup.SignatureText is not null;
		_signatureHelpGeneration++;
		_signatureHelpPopup.Close();
		_signatureHelpPopup.Clear();
		if (changed)
			SignatureHelpStateChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Shows quick info for the symbol or literal at the caret (Ctrl+K, Ctrl+I).</summary>
	public async Task TriggerQuickInfoAsync()
	{
		var provider = QuickInfoProvider;
		if (provider is null || IsReadOnly || _editor.IsReadOnly) {
			DismissQuickInfo();
			return;
		}
		CancelPendingQuickInfo();
		int generation = ++_quickInfoGeneration;
		await RunQuickInfoRequestAsync(generation, GetCaretPosition().Line, GetCaretPosition().Column,
			GetCompletionAnchorPoint(), byHover: false);
	}

	/// <summary>Hides the quick info popup.</summary>
	public void DismissQuickInfo()
	{
		CancelPendingQuickInfo();
		_quickInfoGeneration++;
		bool changed = _quickInfoPopup.IsOpen || _quickInfoPopup.Info is not null;
		_quickInfoPopup.Close();
		_quickInfoPopup.Clear();
		if (changed)
			QuickInfoStateChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// Inserts text at the caret (replacing the current selection) as a user edit.
	/// Does nothing when the editor is read-only.
	/// </summary>
	public void InsertTextAtCaret(string text)
	{
		if (IsReadOnly || _editor.IsReadOnly)
			return;
		text ??= string.Empty;
		if (text.Length == 0)
			return;
		var doc = _editor.Document;
		int start = Math.Clamp(_editor.SelectionStart, 0, doc.TextLength);
		int length = Math.Clamp(_editor.SelectionLength, 0, doc.TextLength - start);
		if (length > 0)
			doc.Replace(start, length, text);
		else
			doc.Insert(start, text);
		int caret = start + text.Length;
		_editor.Select(caret, 0);
		_editor.CaretOffset = caret;
	}

	// ---------------------------------------------------------------------
	// Property changes
	// ---------------------------------------------------------------------

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (!_initialized)
			return;

		if (change.Property == TextProperty) {
			CancelPendingChords();
			if (!_syncingFromEditor)
				ApplyPropertyText(change.GetNewValue<string?>());
		}
		else if (change.Property == LanguageProperty) {
			CancelPendingChords();
			RefreshHighlightNow();
			CloseCompletion();
			DismissSignatureHelp();
			DismissQuickInfo();
		}
		else if (change.Property == IsReadOnlyProperty) {
			_editor.IsReadOnly = change.GetNewValue<bool>();
			if (change.GetNewValue<bool>()) {
				CloseCompletion();
				DismissSignatureHelp();
				DismissQuickInfo();
			}
		}
		else if (change.Property == FontSizeProperty) {
			ApplyZoomFontSize();
		}
		else if (change.Property == ZoomLevelProperty) {
			ApplyZoomFontSize();
			ZoomLevelChanged?.Invoke(this, EventArgs.Empty);
		}
		else if (change.Property == MouseWheelZoomEnabledProperty) {
		}
		else if (change.Property == HorizontalScrollBarVisibilityProperty || change.Property == VerticalScrollBarVisibilityProperty) {
			ApplyScrollBarVisibility();
		}
		else if (change.Property == ForceClearTypeIfNeededProperty) {
			ApplyTextRenderingMode();
		}
		else if (change.Property == MinimumLineSpacingProperty) {
			ApplyLineMetrics();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == LineSeparatorsProperty ||
			change.Property == BlockStructureLineKindProperty ||
			change.Property == ShowBlockStructureProperty ||
			change.Property == WordWrapVisualGlyphsProperty ||
			change.Property == CompressEmptyOrWhitespaceLinesProperty ||
			change.Property == CompressNonLetterLinesProperty) {
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == SelectionMarginProperty) {
			ApplySelectionMargin();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == GlyphMarginProperty) {
			ApplyGlyphMargin();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == HighlightReferencesProperty ||
			change.Property == HighlightRelatedKeywordsProperty ||
			change.Property == BraceMatchingProperty) {
			RefreshCaretHighlights();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == ShowLineNumbersProperty) {
			_editor.ShowLineNumbers = change.GetNewValue<bool>();
		}
		else if (change.Property == EditorFontFamilyProperty) {
			_editor.FontFamily = ParseFontFamily(change.GetNewValue<string>());
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == WordWrapProperty) {
			_editor.WordWrap = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == HighlightCurrentLineProperty ||
			change.Property == TabSizeProperty ||
			change.Property == IndentationSizeProperty ||
			change.Property == ConvertTabsToSpacesProperty ||
			change.Property == AllowScrollBelowDocumentProperty ||
			change.Property == ShowSpacesProperty ||
			change.Property == ShowTabsProperty ||
			change.Property == ShowEndOfLineProperty ||
			change.Property == EnableHyperlinksProperty ||
			change.Property == DisplayUrlsAsHyperlinksProperty ||
			change.Property == UseVirtualSpaceProperty) {
			ApplyEditorOptions();
		}
	}

	private static FontFamily ParseFontFamily(string? value)
	{
		var text = string.IsNullOrWhiteSpace(value) ? EditorFontFamilyList : value.Trim();
		try {
			return new FontFamily(text);
		}
		catch {
			return new FontFamily(EditorFontFamilyList);
		}
	}

	private void ApplyEditorOptions()
	{
		var options = _editor.Options;
		if (options is null)
			return;
		options.IndentationSize = IndentationSize;
		options.ConvertTabsToSpaces = ConvertTabsToSpaces;
		options.AllowScrollBelowDocument = AllowScrollBelowDocument;
		options.EnableHyperlinks = EnableHyperlinks && DisplayUrlsAsHyperlinks;
		options.HighlightCurrentLine = HighlightCurrentLine;
		options.ShowSpaces = ShowSpaces;
		options.ShowTabs = ShowTabs;
		options.ShowEndOfLine = ShowEndOfLine;
		options.EnableVirtualSpace = UseVirtualSpace;
		_editor.TextArea?.TextView?.Redraw();
	}

	private void ApplyZoomFontSize()
	{
		_editor.FontSize = EffectiveFontSize;
		ApplyLineMetrics();
	}

	private void ApplyLineMetrics()
	{
		double vertical = MinimumLineSpacing ? 2 : 4;
		_editor.Padding = new Thickness(4, vertical, 4, vertical);
		_editor.TextArea?.TextView?.Redraw();
	}

	private void ApplyScrollBarVisibility()
	{
		static ScrollBarVisibility Map(int value) => value switch
		{
			1 => ScrollBarVisibility.Visible,
			2 => ScrollBarVisibility.Hidden,
			3 => ScrollBarVisibility.Disabled,
			_ => ScrollBarVisibility.Auto,
		};
		_editor.HorizontalScrollBarVisibility = Map(HorizontalScrollBarVisibility);
		_editor.VerticalScrollBarVisibility = Map(VerticalScrollBarVisibility);
	}

	private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
	{
		if (!MouseWheelZoomEnabled || !e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta))
			return;
		if (e.Delta.Y > 0)
			ZoomIn();
		else if (e.Delta.Y < 0)
			ZoomOut();
		e.Handled = true;
	}

	private void ApplyPropertyText(string? value)
	{
		string newText = value ?? string.Empty;
		if (string.Equals(_editor.Text, newText, StringComparison.Ordinal))
			return;

		CloseCompletion();
		DismissSignatureHelp();
		DismissQuickInfo();
		_syncingFromProperty = true;
		try {
			var doc = _editor.Document;
			int caret = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
			doc.BeginUpdate();
			try {
				doc.Replace(0, doc.TextLength, newText);
			}
			finally {
				doc.EndUpdate();
			}
			_editor.CaretOffset = Math.Clamp(caret, 0, doc.TextLength);
		}
		finally {
			_syncingFromProperty = false;
		}

		RefreshHighlightNow();
	}

	private void OnDocumentTextChanged(object? sender, EventArgs e)
	{
		if (!_initialized || _syncingFromProperty)
			return;

		string text = _editor.Text ?? string.Empty;
		if (!string.Equals(Text, text, StringComparison.Ordinal)) {
			_syncingFromEditor = true;
			try {
				SetCurrentValue(TextProperty, text);
			}
			finally {
				_syncingFromEditor = false;
			}
		}

		if (!_applyingCompletion)
			OnUserTextChanged();
		RefreshCaretHighlights();
		TextModified?.Invoke(this, EventArgs.Empty);
	}

	// ---------------------------------------------------------------------
	// Syntax highlighting
	// ---------------------------------------------------------------------

	private sealed class HighlightedLineState
	{
		public HighlightedLineState(string text, IReadOnlyList<HighlightedSpan> spans, SyntaxHighlightState startState, SyntaxHighlightState endState)
		{
			Text = text;
			Spans = spans;
			StartState = startState;
			EndState = endState;
		}

		public string Text { get; }
		public IReadOnlyList<HighlightedSpan> Spans { get; }
		public SyntaxHighlightState StartState { get; }
		public SyntaxHighlightState EndState { get; }
	}

	private void OnDocumentChanging(object? sender, DocumentChangeEventArgs e)
	{
		if (!_initialized || _syncingFromProperty)
		{
			_pendingLineChange = false;
			return;
		}
		var doc = _editor.Document;
		if (doc is null)
		{
			_pendingLineChange = false;
			return;
		}
		_pendingOldLineCount = doc.LineCount;
		int oldLength = doc.TextLength;
		int offset = Math.Clamp(e.Offset, 0, oldLength);
		var firstLine = doc.GetLineByOffset(offset);
		int first = firstLine.LineNumber;
		int last = first;
		if (e.RemovalLength > 0 && oldLength > 0)
		{
			int lastRemovedOffset = Math.Clamp(e.Offset + e.RemovalLength - 1, 0, oldLength - 1);
			var lastLine = doc.GetLineByOffset(lastRemovedOffset);
			last = lastLine.LineNumber;
			// Removing a newline merges the following line into the edited range.
			if (doc.GetCharAt(lastRemovedOffset) == '\n' && lastLine.NextLine is not null)
				last++;
		}
		_pendingOldFirstLine = first;
		_pendingOldLastLine = last;
		_pendingLineChange = true;
	}

	private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
	{
		if (!_initialized || _syncingFromProperty)
		{
			_pendingLineChange = false;
			return;
		}
		var doc = _editor.Document;
		if (doc is null)
		{
			_pendingLineChange = false;
			return;
		}
		if (!_pendingLineChange || _highlightedLines.Count != _pendingOldLineCount)
		{
			_pendingLineChange = false;
			RefreshHighlightNow();
			return;
		}
		_pendingLineChange = false;

		int deltaLines = doc.LineCount - _pendingOldLineCount;
		int oldStart = Math.Clamp(_pendingOldFirstLine - 1, 0, _highlightedLines.Count);
		int oldEnd = Math.Clamp(_pendingOldLastLine, oldStart, _highlightedLines.Count);
		int newEnd = Math.Clamp(_pendingOldLastLine + deltaLines, oldStart, doc.LineCount);
		var (firstChanged, lastChanged) = UpdateHighlightRange(oldStart, oldEnd, newEnd, doc);
		RedrawHighlightLines(doc, firstChanged, lastChanged);
	}

	private (int First, int Last) UpdateHighlightRange(int oldStart, int oldEnd, int newEnd, TextDocument doc)
	{
		var state = oldStart > 0
			? _highlightedLines[oldStart - 1].EndState
			: SyntaxHighlighter.CreateState(Language);
		var replacement = new List<HighlightedLineState>(Math.Max(0, newEnd - oldStart));
		for (int i = oldStart; i < newEnd; i++)
		{
			var docLine = doc.GetLineByNumber(i + 1);
			var text = doc.GetText(docLine.Offset, docLine.Length);
			replacement.Add(TokenizeLine(text, ref state));
		}
		_highlightedLines.RemoveRange(oldStart, oldEnd - oldStart);
		_highlightedLines.InsertRange(oldStart, replacement);

		int firstChanged = oldStart;
		int lastChanged = Math.Max(oldStart, newEnd - 1);
		for (int i = newEnd; i < _highlightedLines.Count; i++)
		{
			var existing = _highlightedLines[i];
			if (state == existing.StartState)
				break;
			var tokenized = TokenizeLine(existing.Text, ref state);
			_highlightedLines[i] = tokenized;
			lastChanged = i;
		}
		return (firstChanged, lastChanged);
	}

	private HighlightedLineState TokenizeLine(string text, ref SyntaxHighlightState state)
	{
		var startState = state;
		var spans = SyntaxHighlighter.HighlightLine(text, Language, ref state);
		return new HighlightedLineState(text, spans, startState, state);
	}

	private void RedrawHighlightLines(TextDocument doc, int firstLineIndex, int lastLineIndex)
	{
		if (firstLineIndex < 0 || lastLineIndex < firstLineIndex)
			return;
		int firstLineNumber = Math.Clamp(firstLineIndex + 1, 1, doc.LineCount);
		int lastLineNumber = Math.Clamp(lastLineIndex + 1, 1, doc.LineCount);
		var firstLine = doc.GetLineByNumber(firstLineNumber);
		var lastLine = doc.GetLineByNumber(lastLineNumber);
		int endOffset = lastLine.Offset + Math.Max(lastLine.Length, lastLine.TotalLength);
		int length = endOffset - firstLine.Offset;
		if (length > 0)
			_editor.TextArea?.TextView?.Redraw(firstLine.Offset, length);
	}

	private void RefreshHighlightNow()
	{
		_pendingLineChange = false;
		_highlightedLines.Clear();
		var doc = _editor.Document;
		if (doc is not null)
		{
			var state = SyntaxHighlighter.CreateState(Language);
			for (int lineNumber = 1; lineNumber <= doc.LineCount; lineNumber++)
			{
				var docLine = doc.GetLineByNumber(lineNumber);
				var text = doc.GetText(docLine.Offset, docLine.Length);
				_highlightedLines.Add(TokenizeLine(text, ref state));
			}
		}
		_editor.TextArea?.TextView?.Redraw();
	}

	private static IBrush CreateBrush(Color color) => new ImmutableSolidColorBrush(color);

	// ---------------------------------------------------------------------
	// Theme
	// ---------------------------------------------------------------------

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		lock (SharedMruLock)
		{
			// Completion MRU is shared by concurrently open editors, but not kept across
			// sessions where every editor was closed (which would also leak state across tests).
			if (_attachedViewCount == 0)
				SharedMruItems.Clear();
			_attachedViewCount++;
		}
		ThemeManager.Changed -= OnThemeManagerChanged;
		ThemeManager.Changed += OnThemeManagerChanged;
		BackgroundImageService.Changed -= OnBackgroundImageChanged;
		BackgroundImageService.Changed += OnBackgroundImageChanged;
		ApplyTheme();
		RefreshCaretHighlights();
	}

	private void OnBackgroundImageChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			_editor.TextArea?.TextView?.Redraw();
		else
			Dispatcher.UIThread.Post(() => _editor.TextArea?.TextView?.Redraw());
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		lock (SharedMruLock)
		{
			if (_attachedViewCount > 0)
				_attachedViewCount--;
		}
		ThemeManager.Changed -= OnThemeManagerChanged;
		BackgroundImageService.Changed -= OnBackgroundImageChanged;
		CancelPendingChords();
		CloseCompletion();
		DismissSignatureHelp();
		DismissQuickInfo();
		_completionTimer.Stop();
		_signatureHelpTimer.Stop();
		_quickInfoTimer.Stop();
		_editor.TextArea.TextView.PointerMoved -= OnTextViewPointerMoved;
		_editor.TextArea.TextView.PointerExited -= OnTextViewPointerExited;
		base.OnDetachedFromVisualTree(e);
	}

	private void OnThemeManagerChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			ApplyTheme();
		else
			Dispatcher.UIThread.Post(ApplyTheme);
	}

	private void ApplyTheme()
	{
		var p = ThemeManager.Current;

		var kinds = Enum.GetValues<CodeTokenKind>();
		int maxKind = 0;
		foreach (var kind in kinds) {
			if ((int)kind > maxKind)
				maxKind = (int)kind;
		}
		var brushes = new IBrush[maxKind + 1];
		foreach (var kind in kinds)
			brushes[(int)kind] = CreateBrush(p.ColorFor(kind));
		_tokenBrushes = brushes;
		_plainBrush = CreateBrush(p.SyntaxPlain);

		_editor.Background = CreateBrush(p.CodeBackground);
		_editor.Foreground = _plainBrush;
		_editor.BorderBrush = CreateBrush(p.BorderLight);
		_editor.BorderThickness = new Thickness(1);
		_editor.LineNumbersForeground = CreateBrush(p.GutterForeground);
		_editor.SearchResultsBrush = CreateBrush(p.SearchMatchBackground);
		_lineSeparatorBrush = new ImmutableSolidColorBrush(p.BorderLight, 0.55);

		var textArea = _editor.TextArea;
		textArea.Background = CreateBrush(p.CodeBackground);
		textArea.SelectionBrush = CreateBrush(p.SelectionBackground);
		textArea.SelectionForeground = null;
		textArea.CaretBrush = _plainBrush;

		var textView = textArea.TextView;
		textView.CurrentLineBackground = CreateBrush(p.CurrentLineBackground);
		textView.CurrentLineBorder = null;
		textView.NonPrintableCharacterBrush = new ImmutableSolidColorBrush(p.SyntaxPlain, 0.45);
		_completionPopup.ApplyTheme(p);
		_signatureHelpPopup.ApplyTheme(p);
		_quickInfoPopup.ApplyTheme(p);

		textView.Redraw();
		ApplySelectionMargin();
	}

	private void ApplySelectionMargin()
	{
		if (_editor?.TextArea?.LeftMargins is not { } margins)
			return;
		if (SelectionMargin && !_selectionMarginInMargins)
		{
			int index = _glyphMarginInMargins ? Math.Max(0, margins.IndexOf(_glyphMargin)) : 0;
			margins.Insert(index, _selectionMarginControl);
			_selectionMarginInMargins = true;
		}
		else if (!SelectionMargin && _selectionMarginInMargins)
		{
			margins.Remove(_selectionMarginControl);
			_selectionMarginInMargins = false;
		}
	}

	private void ApplyGlyphMargin()
	{
		if (_editor?.TextArea?.LeftMargins is not { } margins)
			return;
		if (GlyphMargin && !_glyphMarginInMargins)
		{
			int index = _selectionMarginInMargins ? Math.Max(0, margins.IndexOf(_selectionMarginControl) + 1) : 0;
			margins.Insert(Math.Min(index, margins.Count), _glyphMargin);
			_glyphMarginInMargins = true;
		}
		else if (!GlyphMargin && _glyphMarginInMargins)
		{
			margins.Remove(_glyphMargin);
			_glyphMarginInMargins = false;
		}
	}

	// ---------------------------------------------------------------------
	// Caret
	// ---------------------------------------------------------------------

	private void OnCaretPositionChanged(object? sender, EventArgs e)
	{
		var (line, column) = GetCaretPosition();
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();
		RefreshCaretHighlights();
		_editor.TextArea?.TextView?.Redraw();
		CaretPositionChanged?.Invoke(this, (line, column));
	}

	private void RefreshCaretHighlights()
	{
		_caretWord = null;
		_relatedKeyword = null;
		_braceHighlightLines = null;
		_braceHighlightColumns = null;
		var doc = _editor?.Document;
		if (doc is null || doc.TextLength == 0)
			return;
		var (line, column) = GetCaretPosition();
		var docLine = doc.GetLineByNumber(Math.Clamp(line, 1, doc.LineCount));
		string text = doc.GetText(docLine.Offset, docLine.Length);
		int index = Math.Clamp(column - 1, 0, text.Length);
		int wordStart = index;
		while (wordStart > 0 && IsWordChar(text[wordStart - 1]))
			wordStart--;
		int wordEnd = wordStart;
		while (wordEnd < text.Length && IsWordChar(text[wordEnd]))
			wordEnd++;
		if (wordEnd > wordStart && HighlightReferences)
			_caretWord = text[wordStart..wordEnd];
		if (wordEnd > wordStart && HighlightRelatedKeywords)
		{
			var word = text[wordStart..wordEnd];
			foreach (var group in RelatedKeywordGroups)
			{
				if (group.Contains(word))
				{
					_relatedKeyword = word;
					break;
				}
			}
		}
		if (BraceMatching)
		{
			var lines = new List<string>(doc.LineCount);
			for (int n = 1; n <= doc.LineCount; n++)
			{
				var dl = doc.GetLineByNumber(n);
				lines.Add(doc.GetText(dl.Offset, dl.Length));
			}
			var matcher = BraceMatcher.Build(lines, Language);
			int zeroBasedColumn = Math.Clamp(column - 1, 0, Math.Max(0, text.Length - 1));
			if (matcher.TryGetPairAt(line, zeroBasedColumn, out var pair) ||
				(zeroBasedColumn > 0 && matcher.TryGetPairAt(line, zeroBasedColumn - 1, out pair)))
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

	private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

	// ---------------------------------------------------------------------
	// Completion / signature help / quick info
	// ---------------------------------------------------------------------

	private bool CanShowCompletion => CompletionProvider is not null && !IsReadOnly && !_editor.IsReadOnly;

	private bool CanShowSignatureHelp => SignatureHelpProvider is not null && !IsReadOnly && !_editor.IsReadOnly;

	private bool CanShowQuickInfo => QuickInfoProvider is not null && !IsReadOnly && !_editor.IsReadOnly;

	private void OnGlyphMarginHoverChanged(object? sender, EditableGlyphHoverEventArgs e)
	{
		_glyphHoverMarker = e.Marker;
		if (e.Marker is null)
		{
			_glyphPopupHideTimer.Stop();
			if (!_pointerInGlyphPopup)
				_glyphPopupHideTimer.Start();
			return;
		}
		_glyphPopupHideTimer.Stop();
		_glyphPopupText.Text = e.Marker.ToolTip + "\n" + Localization.T("Click toggles; double-click edits settings; Ctrl+F9 toggles enable/disable");
		bool isBookmark = e.Marker.Kind is CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled;
		foreach (var button in _glyphPopupButtons)
			button.IsVisible = !isBookmark;
		_glyphPopup.IsOpen = true;
	}

	private void InvokeGlyphAction(CodeGlyphAction action)
	{
		var marker = _glyphHoverMarker;
		int line = marker?.Line ?? _editor.TextArea.Caret.Line;
		GlyphActionRequested?.Invoke(this, new CodeGlyphActionEventArgs(line, marker, action));
		_glyphPopup.IsOpen = false;
		_glyphHoverMarker = null;
	}

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (!_initialized)
			return;

		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

		if (ctrl && !shift && !alt && e.Key == Key.F9)
		{
			int caretLine = _editor.TextArea.Caret.Line;
			var marker = _glyphHoverMarker ?? _glyphMarkers.FirstOrDefault(m => m.Line == caretLine);
			if (marker is not null)
			{
				bool? enabled = null;
				try
				{
					var tag = marker.Tag;
					var prop = tag?.GetType().GetProperty("Enabled");
					if (prop is not null)
						enabled = prop.GetValue(tag) as bool?;
				}
				catch
				{
				}
				GlyphActionRequested?.Invoke(this, new CodeGlyphActionEventArgs(marker.Line, marker,
					enabled == false ? CodeGlyphAction.Enable : CodeGlyphAction.Disable));
				_glyphPopup.IsOpen = false;
				e.Handled = true;
				return;
			}
		}

		// Baseline two-key chords: Ctrl+K Ctrl+I (quick info), Ctrl+K Ctrl+P / Ctrl+K P
		// (parameter info), Ctrl+R Ctrl+W (visible whitespace), Ctrl+E S (visible whitespace)
		// and Ctrl+E W (word wrap).
		if (_ctrlKPendingChord)
		{
			var elapsed = (UtcNowProvider() - _ctrlKChordUtc).TotalSeconds;
			_ctrlKPendingChord = false;
			if (elapsed <= ChordTimeoutSeconds && !alt && !shift && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control))
			{
				if (e.Key == Key.I)
				{
					e.Handled = true;
					_ = TriggerQuickInfoAsync();
					return;
				}
				if (e.Key == Key.P)
				{
					e.Handled = true;
					_ = TriggerSignatureHelpAsync();
					return;
				}
			}
		}
		if (_pendingChordKey != '\0')
		{
			char chord = _pendingChordKey;
			var elapsed = (UtcNowProvider() - _pendingChordUtc).TotalSeconds;
			_pendingChordKey = '\0';
			bool secondModsOk = e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control;
			if (elapsed <= ChordTimeoutSeconds && secondModsOk && !alt && !shift)
			{
				if (chord == 'R' && e.Key == Key.W)
				{
					ToggleVisibleWhitespace();
					e.Handled = true;
					return;
				}
				if (chord == 'E' && e.Key == Key.W)
				{
					ToggleWordWrap();
					e.Handled = true;
					return;
				}
				if (chord == 'E' && e.Key == Key.S)
				{
					ToggleVisibleWhitespace();
					e.Handled = true;
					return;
				}
			}
		}
		if (ctrl && !alt && !shift && e.Key == Key.K)
		{
			_ctrlKPendingChord = true;
			_ctrlKChordUtc = UtcNowProvider();
			e.Handled = true;
			return;
		}
		if (ctrl && !alt && !shift && e.Key == Key.R)
		{
			// Leave the prefix key unhandled so a bare Ctrl+R still reaches window-level
			// shortcuts when the user does not complete Ctrl+R, Ctrl+W.
			_pendingChordKey = 'R';
			_pendingChordUtc = UtcNowProvider();
			return;
		}
		if (ctrl && !alt && !shift && e.Key == Key.E)
		{
			// Leave bare Ctrl+E unhandled (window Export fallback) unless Ctrl+E, Ctrl+W/S completes.
			_pendingChordKey = 'E';
			_pendingChordUtc = UtcNowProvider();
			return;
		}
		if (ctrl && shift && !alt && e.Key == Key.D8)
		{
			ToggleVisibleWhitespace();
			e.Handled = true;
			return;
		}
		if (alt && !ctrl && !shift && e.Key == Key.Right)
		{
			if (CanShowCompletion)
			{
				e.Handled = true;
				_ = TriggerCompletionAsync();
			}
			return;
		}
		if (ctrl && alt && !shift && e.Key == Key.T)
		{
			if (CanShowCompletion)
			{
				e.Handled = true;
				_ = TriggerCompletionAsync();
			}
			return;
		}

		if (ctrl && !alt && e.Key == Key.Space && shift)
		{
			e.Handled = true;
			_ = TriggerSignatureHelpAsync();
			return;
		}
		if (ctrl && alt && !shift && e.Key == Key.Space)
		{
			e.Handled = true;
			ToggleCompletionSuggestionMode();
			return;
		}
		if (ctrl && !alt && !shift && (e.Key == Key.Space || e.Key == Key.J))
		{
			if (CanShowCompletion)
			{
				e.Handled = true;
				_ = TriggerCompletionAsync();
			}
			return;
		}
		if (ctrl && !alt && (e.Key == Key.OemPlus || e.Key == Key.Add))
		{
			ZoomIn(); e.Handled = true; return;
		}
		if (ctrl && !alt && (e.Key == Key.OemMinus || e.Key == Key.Subtract))
		{
			ZoomOut(); e.Handled = true; return;
		}
		if (ctrl && !alt && (e.Key == Key.D0 || e.Key == Key.NumPad0))
		{
			ResetZoom(); e.Handled = true; return;
		}
		if (ctrl && shift && !alt && e.Key == Key.OemPeriod)
		{
			ZoomIn(); e.Handled = true; return;
		}
		if (ctrl && shift && !alt && e.Key == Key.OemComma)
		{
			ZoomOut(); e.Handled = true; return;
		}
		if (ctrl && !alt && !shift && e.Key is Key.C or Key.X)
		{
			if (_editor.SelectionLength == 0)
			{
				if (e.Key == Key.C)
					Copy();
				else
					Cut();
				e.Handled = true;
				return;
			}
		}
		if (!_completionOpen && !_signatureHelpPopup.IsOpen && !_quickInfoPopup.IsOpen && !IsReadOnly && !_editor.IsReadOnly)
		{
			if (HandleEditingCommandKey(e, ctrl, shift, alt))
				return;
		}
		if (ctrl && !alt && !shift && e.Key == Key.I)
		{
			// Ctrl+I alone also triggers quick info (matches the Edit Code baseline shortcut set).
			if (CanShowQuickInfo)
			{
				e.Handled = true;
				_ = TriggerQuickInfoAsync();
			}
			return;
		}

		if (e.Key == Key.Back && !e.Handled && CanShowCompletion)
		{
			int offset = Math.Clamp(_editor.CaretOffset, 0, _editor.Document?.TextLength ?? 0);
			if (offset > 0)
			{
				int selStart = Math.Min(_editor.SelectionStart, _editor.SelectionStart + _editor.SelectionLength);
				if (_editor.SelectionLength > 0)
					offset = Math.Clamp(selStart, 0, _editor.Document?.TextLength ?? 0);
				if (offset > 0)
				{
					char previous = string.IsNullOrEmpty(_editor.Document!.GetText(offset - 1, 1)) ? '\0' : _editor.Document!.GetText(offset - 1, 1)[0];
					_pendingBackspaceTrigger = previous == '.' || char.IsLetterOrDigit(previous) || previous == '_';
				}
			}
		}

		if (e.Handled)
			return;
		if (_completionOpen || _signatureHelpPopup.IsOpen || _quickInfoPopup.IsOpen)
			HandleCompletionKey(e);
	}

	private void ToggleCompletionSuggestionMode()
	{
		_forceSuggestionMode = !_forceSuggestionMode;
		if (!_completionOpen)
		{
			if (CanShowCompletion)
				_ = TriggerCompletionAsync();
			return;
		}
		int selected = _forceSuggestionMode ? -1 : ComputeBestMatchIndex(_completionItems);
		_selectedCompletionIndex = selected;
		_completionPopup.Select(selected, ensureVisible: true);
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private bool HandleEditingCommandKey(KeyEventArgs e, bool ctrl, bool shift, bool alt)
	{
		if (ctrl && !alt && !shift && e.Key == Key.T) { TransposeCharacter(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.T) { TransposeWord(); e.Handled = true; return true; }
		if (alt && shift && !ctrl && e.Key == Key.T) { TransposeLine(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.L) { CutLine(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.L) { DeleteLine(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.Back) { DeleteWordLeft(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.Delete) { DeleteWordRight(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.Enter) { OpenLineAbove(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.Enter) { OpenLineBelow(); e.Handled = true; return true; }
		if (alt && !ctrl && !shift && e.Key == Key.Up) { MoveLinesUp(); e.Handled = true; return true; }
		if (alt && !ctrl && !shift && e.Key == Key.Down) { MoveLinesDown(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.W) { SelectCurrentWord(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.W) { SelectCurrentWord(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.OemCloseBrackets) { JumpToMatchingBrace(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.OemCloseBrackets) { SelectToMatchingBrace(); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.U) { ConvertSelectionCase(TextCaseKind.Lower); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.U) { ConvertSelectionCase(TextCaseKind.Upper); e.Handled = true; return true; }
		if (ctrl && !alt && !shift && e.Key == Key.Q) { ConvertSpacesToTabsInSelection(); e.Handled = true; return true; }
		if (ctrl && shift && !alt && e.Key == Key.Q) { ConvertTabsToSpacesInSelection(); e.Handled = true; return true; }
		if (e.Key == Key.Tab && !ctrl && !alt)
		{
			if (shift) UnindentSelection(); else IndentSelection();
			e.Handled = true;
			return true;
		}
		return false;
	}

	public enum TextCaseKind { Upper, Lower, Title, Toggle }

	private TextDocument? EditableDocument => _editor.Document;

	private (int Start, int Length) GetSelectionOrCaretRange()
	{
		var doc = _editor.Document;
		if (doc is null)
			return (0, 0);
		int start = Math.Clamp(_editor.SelectionStart, 0, doc.TextLength);
		int length = Math.Clamp(_editor.SelectionLength, 0, doc.TextLength - start);
		return (start, length);
	}

	private void ApplyEdit(int start, int length, string replacement, int caretOffset, int selectionLength = 0)
	{
		var doc = _editor.Document;
		if (doc is null || IsReadOnly || _editor.IsReadOnly)
			return;
		_applyingCompletion = true;
		try
		{
			if (length > 0 || replacement.Length > 0)
				doc.Replace(start, length, replacement);
			int caret = Math.Clamp(start + caretOffset, 0, doc.TextLength);
			_editor.Select(caret, Math.Clamp(selectionLength, 0, doc.TextLength - caret));
			_editor.CaretOffset = caret;
		}
		finally
		{
			_applyingCompletion = false;
		}
	}

	public void TransposeCharacter()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		int caret = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		if (caret == 0)
			return;
		if (caret >= doc.TextLength)
			caret = Math.Max(1, doc.TextLength - 1);
		int start = Math.Max(0, caret - 1);
		if (start + 1 >= doc.TextLength)
			return;
		var a = doc.GetText(start, 1);
		var b = doc.GetText(start + 1, 1);
		if (a == "\r" || a == "\n" || b == "\r" || b == "\n")
			return;
		ApplyEdit(start, 2, b + a, 1);
	}

	public void TransposeWord()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		string text = doc.Text;
		int caret = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		int leftEnd = caret;
		while (leftEnd > 0 && char.IsWhiteSpace(text[leftEnd - 1])) leftEnd--;
		int leftStart = leftEnd;
		while (leftStart > 0 && (char.IsLetterOrDigit(text[leftStart - 1]) || text[leftStart - 1] == '_')) leftStart--;
		int midStart = leftEnd;
		while (midStart < text.Length && char.IsWhiteSpace(text[midStart])) midStart++;
		int rightStart = midStart;
		while (rightStart < text.Length && (char.IsLetterOrDigit(text[rightStart]) || text[rightStart] == '_')) rightStart++;
		if (leftStart >= leftEnd || midStart >= rightStart)
			return;
		string left = text[leftStart..leftEnd];
		string middle = text[leftEnd..midStart];
		string right = text[midStart..rightStart];
		ApplyEdit(leftStart, rightStart - leftStart, right + middle + left, right.Length + middle.Length + left.Length);
	}

	public void TransposeLine()
	{
		var doc = EditableDocument;
		if (doc is null || doc.LineCount < 2)
			return;
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		var next = line.NextLine;
		if (next is null)
		{
			var prev = line.PreviousLine;
			if (prev is null)
				return;
			int s = prev.Offset;
			int len = line.Offset + line.TotalLength - prev.Offset;
			string prevText = doc.GetText(prev.Offset, prev.TotalLength);
			string curText = doc.GetText(line.Offset, line.TotalLength);
			ApplyEdit(s, len, curText + prevText, curText.Length);
			return;
		}
		int start = line.Offset;
		int length = line.TotalLength + next.TotalLength;
		string first = doc.GetText(line.Offset, line.TotalLength);
		string second = doc.GetText(next.Offset, next.TotalLength);
		bool firstEndsNewline = first.EndsWith("\n", StringComparison.Ordinal);
		bool secondEndsNewline = second.EndsWith("\n", StringComparison.Ordinal);
		if (firstEndsNewline && !secondEndsNewline)
		{
			string f = first.TrimEnd('\r', '\n');
			string nl = first.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			ApplyEdit(start, length, second + nl + f, (second + nl).Length);
		}
		else
		{
			ApplyEdit(start, length, second + first, (second + first).TrimEnd('\r', '\n').Length);
		}
	}

	public void DeleteLine()
	{
		var doc = EditableDocument;
		if (doc is null || doc.LineCount == 0)
			return;
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		int start = line.Offset;
		int len = line.TotalLength;
		if (len == 0 && line.PreviousLine is not null)
		{
			start = line.PreviousLine.Offset + line.PreviousLine.Length;
			len = line.PreviousLine.TotalLength - line.PreviousLine.Length;
		}
		ApplyEdit(start, len, string.Empty, 0);
	}

	public async void CutLine()
	{
		var doc = EditableDocument;
		if (doc is null || doc.LineCount == 0)
			return;
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		string text = doc.GetText(line.Offset, line.TotalLength);
		try
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				await clipboard.SetTextAsync(text);
		}
		catch { }
		DeleteLine();
	}

	public void DeleteWordLeft()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var (selStart, selLen) = GetSelectionOrCaretRange();
		int start = selStart;
		int end = selStart + selLen;
		if (selLen == 0)
		{
			string text = doc.Text;
			int i = start;
			while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
			while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_')) i--;
			start = i;
		}
		if (end > start)
			ApplyEdit(start, end - start, string.Empty, 0);
	}

	public void DeleteWordRight()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var (selStart, selLen) = GetSelectionOrCaretRange();
		int start = selStart;
		int end = selStart + selLen;
		if (selLen == 0)
		{
			string text = doc.Text;
			int i = end;
			while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
			while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
			end = i;
		}
		if (end > start)
			ApplyEdit(start, end - start, string.Empty, 0);
	}

	private string GetCurrentLineIndent()
	{
		var doc = EditableDocument;
		if (doc is null)
			return "";
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		string text = doc.GetText(line.Offset, line.Length);
		int i = 0;
		while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
		return text[..i];
	}

	public void OpenLineAbove()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		string indent = GetCurrentLineIndent();
		string newline = doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		ApplyEdit(line.Offset, 0, indent + newline, indent.Length);
	}

	public void OpenLineBelow()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var line = doc.GetLineByOffset(Math.Clamp(_editor.CaretOffset, 0, doc.TextLength));
		string indent = GetCurrentLineIndent();
		string newline = doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		int offset = line.Offset + line.Length;
		ApplyEdit(offset, 0, newline + indent, newline.Length + indent.Length);
	}

	/// <summary>Moves the caret to the matching brace/bracket/parenthesis (Ctrl+]).</summary>
	public bool JumpToMatchingBrace()
	{
		var doc = EditableDocument;
		if (doc is null || doc.LineCount == 0)
			return false;
		if (!TryGetEditableBracePair(out var pair, out int line, out int braceCol, out bool isOpener))
			return false;
		int targetLine;
		int targetColumn;
		if (isOpener)
		{
			targetLine = pair.Close.Line;
			targetColumn = pair.Close.Column;
		}
		else
		{
			targetLine = pair.Open.Line;
			targetColumn = pair.Open.Column;
		}
		var targetDocLine = doc.GetLineByNumber(Math.Clamp(targetLine + 1, 1, doc.LineCount));
		int offset = Math.Clamp(targetDocLine.Offset + targetColumn, 0, doc.TextLength);
		_editor.Select(offset, 0);
		_editor.CaretOffset = offset;
		_editor.ScrollToLine(targetLine + 1);
		return true;
	}

	/// <summary>Selects the whole matching brace pair from the brace at the caret (Ctrl+Shift+]).</summary>
	public bool SelectToMatchingBrace()
	{
		var doc = EditableDocument;
		if (doc is null || doc.LineCount == 0)
			return false;
		if (!TryGetEditableBracePair(out var pair, out int line, out int braceCol, out bool isOpener))
			return false;
		var openLine = doc.GetLineByNumber(Math.Clamp(pair.Open.Line + 1, 1, doc.LineCount));
		var closeLine = doc.GetLineByNumber(Math.Clamp(pair.Close.Line + 1, 1, doc.LineCount));
		int start = Math.Clamp(openLine.Offset + pair.Open.Column, 0, doc.TextLength);
		int end = Math.Clamp(closeLine.Offset + pair.Close.Column + 1, start, doc.TextLength);
		_editor.Select(start, end - start);
		_editor.CaretOffset = end;
		_editor.ScrollToLine(pair.Close.Line + 1);
		return true;
	}

	private bool TryGetEditableBracePair(out BracePairMatch pair, out int line, out int braceCol, out bool isOpener)
	{
		pair = default;
		line = 0;
		braceCol = -1;
		isOpener = false;
		var doc = EditableDocument;
		if (doc is null)
			return false;
		var lines = new List<string>(doc.LineCount);
		for (int lineNumber = 1; lineNumber <= doc.LineCount; lineNumber++)
		{
			var docLine = doc.GetLineByNumber(lineNumber);
			lines.Add(doc.GetText(docLine.Offset, docLine.Length));
		}
		var matcher = BraceMatcher.Build(lines, Language);
		line = Math.Clamp(_editor.TextArea.Caret.Line - 1, 0, Math.Max(0, lines.Count - 1));
		if (lines.Count == 0)
			return false;
		string text = lines[line];
		int caretColumn = Math.Clamp(_editor.TextArea.Caret.Column - 1, 0, text.Length);
		if (caretColumn < text.Length && matcher.IsBraceAt(line, caretColumn))
			braceCol = caretColumn;
		else if (caretColumn > 0 && caretColumn - 1 < text.Length && matcher.IsBraceAt(line, caretColumn - 1))
			braceCol = caretColumn - 1;
		if (braceCol < 0 || !matcher.TryGetPairAt(line, braceCol, out pair))
			return false;
		char ch = text[braceCol];
		isOpener = ch is '{' or '[' or '(';
		return true;
	}

	public void SelectCurrentWord()
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		string text = doc.Text;
		int pos = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		if (pos < text.Length && !(char.IsLetterOrDigit(text[pos]) || text[pos] == '_') && pos > 0 &&
			(char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_'))
			pos--;
		if (pos >= text.Length || !(char.IsLetterOrDigit(text[pos]) || text[pos] == '_'))
			return;
		int start = pos;
		while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
		int end = pos;
		while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
		_editor.Select(start, end - start);
		_editor.CaretOffset = end;
	}

	private void GetSelectedLines(out int firstLine, out int lastLine)
	{
		var doc = EditableDocument!;
		var (selStart, selLen) = GetSelectionOrCaretRange();
		if (selLen == 0)
		{
			var line = doc.GetLineByOffset(Math.Clamp(selStart, 0, doc.TextLength));
			firstLine = line.LineNumber;
			lastLine = line.LineNumber;
			return;
		}
		int endOffset = Math.Clamp(selStart + selLen, 0, doc.TextLength);
		firstLine = doc.GetLineByOffset(Math.Clamp(selStart, 0, Math.Max(0, doc.TextLength - 1))).LineNumber;
		var endLine = doc.GetLineByOffset(endOffset);
		lastLine = endLine.LineNumber;
		if (endOffset == endLine.Offset && lastLine > firstLine && endOffset > 0 && doc.GetText(endOffset - 1, 1) == "\n")
			lastLine--;
	}

	private string IndentUnit()
	{
		int size = Math.Clamp(IndentationSize, 1, 60);
		return ConvertTabsToSpaces ? new string(' ', size) : "\t";
	}

	public void IndentSelection()
	{
		var doc = EditableDocument;
		if (doc is null || IsReadOnly || _editor.IsReadOnly)
			return;
		GetSelectedLines(out int firstLine, out int lastLine);
		string unit = IndentUnit();
		_applyingCompletion = true;
		try
		{
			doc.BeginUpdate();
			for (int lineNumber = lastLine; lineNumber >= firstLine; lineNumber--)
			{
				var line = doc.GetLineByNumber(lineNumber);
				doc.Insert(line.Offset, unit);
			}
			doc.EndUpdate();
		}
		finally { _applyingCompletion = false; }
	}

	public void UnindentSelection()
	{
		var doc = EditableDocument;
		if (doc is null || IsReadOnly || _editor.IsReadOnly)
			return;
		GetSelectedLines(out int firstLine, out int lastLine);
		int size = Math.Clamp(IndentationSize, 1, 60);
		_applyingCompletion = true;
		try
		{
			doc.BeginUpdate();
			for (int lineNumber = lastLine; lineNumber >= firstLine; lineNumber--)
			{
				var line = doc.GetLineByNumber(lineNumber);
				if (line.Length == 0)
					continue;
				if (doc.GetCharAt(line.Offset) == '\t')
					doc.Remove(line.Offset, 1);
				else
				{
					int spaces = 0;
					while (spaces < size && spaces < line.Length && doc.GetCharAt(line.Offset + spaces) == ' ')
						spaces++;
					if (spaces > 0)
						doc.Remove(line.Offset, spaces);
				}
			}
			doc.EndUpdate();
		}
		finally { _applyingCompletion = false; }
	}

	public void MoveLinesUp() => MoveLines(-1);
	public void MoveLinesDown() => MoveLines(1);

	private void MoveLines(int direction)
	{
		var doc = EditableDocument;
		if (doc is null || IsReadOnly || _editor.IsReadOnly || doc.LineCount < 2)
			return;
		GetSelectedLines(out int firstLine, out int lastLine);
		if (direction < 0 && firstLine <= 1 || direction > 0 && lastLine >= doc.LineCount)
			return;
		int otherLineNumber = direction < 0 ? firstLine - 1 : lastLine + 1;
		var blockFirst = doc.GetLineByNumber(firstLine);
		var blockLast = doc.GetLineByNumber(lastLine);
		var other = doc.GetLineByNumber(otherLineNumber);
		string blockText = doc.GetText(blockFirst.Offset, blockLast.Offset + blockLast.TotalLength - blockFirst.Offset);
		string blockCore = blockText;
		string blockEol = "";
		if (blockCore.EndsWith("\r\n", StringComparison.Ordinal)) { blockEol = "\r\n"; blockCore = blockCore[..^2]; }
		else if (blockCore.EndsWith("\n", StringComparison.Ordinal)) { blockEol = "\n"; blockCore = blockCore[..^1]; }
		var (selStart, selLen) = GetSelectionOrCaretRange();
		if (direction < 0)
		{
			string otherText = doc.GetText(other.Offset, other.TotalLength);
			string otherCore = otherText;
			if (otherCore.EndsWith("\r\n", StringComparison.Ordinal)) otherCore = otherCore[..^2];
			else if (otherCore.EndsWith("\n", StringComparison.Ordinal)) otherCore = otherCore[..^1];
			int start = other.Offset;
			int length = blockLast.Offset + blockLast.TotalLength - other.Offset;
			string replacement = blockCore + blockEol + otherCore + blockEol;
			int delta = blockCore.Length + blockEol.Length - otherText.Length;
			int newSelStart = Math.Clamp(selStart + (selStart >= blockFirst.Offset ? delta : 0), 0, start + replacement.Length);
			ApplyEdit(start, length, replacement, 0);
			_editor.Select(Math.Max(start, newSelStart), selLen);
		}
		else
		{
			string otherText = doc.GetText(other.Offset, other.TotalLength);
			string otherCore = otherText;
			string otherEol = "";
			if (otherCore.EndsWith("\r\n", StringComparison.Ordinal)) { otherEol = "\r\n"; otherCore = otherCore[..^2]; }
			else if (otherCore.EndsWith("\n", StringComparison.Ordinal)) { otherEol = "\n"; otherCore = otherCore[..^1]; }
			int start = blockFirst.Offset;
			int length = other.Offset + other.TotalLength - blockFirst.Offset;
			string replacement = otherCore + blockEol + blockCore + otherEol;
			int delta = otherCore.Length + blockEol.Length;
			int newSelStart = Math.Clamp(selStart + delta, 0, start + replacement.Length);
			ApplyEdit(start, length, replacement, 0);
			_editor.Select(newSelStart, selLen);
		}
	}

	public void ConvertSelectionCase(TextCaseKind kind)
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var (selStart, selLen) = GetSelectionOrCaretRange();
		if (selLen <= 0)
			return;
		string text = doc.GetText(selStart, selLen);
		string converted = kind switch
		{
			TextCaseKind.Upper => text.ToUpperInvariant(),
			TextCaseKind.Lower => text.ToLowerInvariant(),
			TextCaseKind.Title => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant()),
			TextCaseKind.Toggle => ToggleCaseText(text),
			_ => text,
		};
		if (!string.Equals(text, converted, StringComparison.Ordinal))
			ApplyEdit(selStart, selLen, converted, 0, converted.Length);
	}

	private static string ToggleCaseText(string text)
	{
		var chars = text.ToCharArray();
		for (int i = 0; i < chars.Length; i++)
			chars[i] = char.IsUpper(chars[i]) ? char.ToLowerInvariant(chars[i]) : char.ToUpperInvariant(chars[i]);
		return new string(chars);
	}

	public void ConvertTabsToSpacesInSelection() => ConvertTabsAndSpaces(tabsToSpaces: true);

	public void ConvertSpacesToTabsInSelection() => ConvertTabsAndSpaces(tabsToSpaces: false);

	private void ConvertTabsAndSpaces(bool tabsToSpaces)
	{
		var doc = EditableDocument;
		if (doc is null)
			return;
		var (selStart, selLen) = GetSelectionOrCaretRange();
		if (selLen <= 0)
		{
			selStart = 0;
			selLen = doc.TextLength;
		}
		if (selLen <= 0)
			return;
		string text = doc.GetText(selStart, selLen);
		int size = Math.Clamp(TabSize, 1, 60);
		string converted;
		if (tabsToSpaces)
		{
			var sb = new StringBuilder();
			int col = 0;
			foreach (char c in text)
			{
				if (c == '\t')
				{
					int spaces = size - (col % size);
					sb.Append(' ', spaces);
					col += spaces;
				}
				else
				{
					sb.Append(c);
					col = c == '\n' ? 0 : col + 1;
				}
			}
			converted = sb.ToString();
		}
		else
		{
			var sb = new StringBuilder();
			bool atLineStart = true;
			int col = 0;
			int pendingSpaces = 0;
			foreach (char c in text)
			{
				if (c == ' ')
				{
					pendingSpaces++;
					col++;
					continue;
				}
				if (pendingSpaces > 0)
				{
					if (atLineStart)
					{
						while (pendingSpaces >= size)
						{
							sb.Append('\t');
							pendingSpaces -= size;
							col -= size;
						}
					}
					sb.Append(' ', pendingSpaces);
					pendingSpaces = 0;
				}
				if (c == '\t')
				{
					sb.Append('\t');
					col += size - (col % size);
				}
				else
				{
					sb.Append(c);
					col = c == '\n' ? 0 : col + 1;
				}
				atLineStart = c == '\n';
			}
			if (pendingSpaces > 0)
				sb.Append(' ', pendingSpaces);
			converted = sb.ToString();
		}
		if (!string.Equals(text, converted, StringComparison.Ordinal))
			ApplyEdit(selStart, selLen, converted, 0, converted.Length);
	}

	private void OnTextEntering(object? sender, TextInputEventArgs e)
	{
		if (!_initialized || string.IsNullOrEmpty(e.Text))
			return;
		if (!_completionOpen || e.Text.Length != 1)
			return;
		int index = _selectedCompletionIndex;
		if (index < 0 || index >= _completionItems.Count)
			return;
		if (IsCommitCharacter(_completionItems[index], e.Text[0]))
		{
			// Commit the selected item before the typed character is inserted; the character itself
			// is then inserted at the new caret position (matching Roslyn's commit-character rules).
			AcceptCompletion();
		}
	}

	private void OnTextEntered(object? sender, TextInputEventArgs e)
	{
		if (!_initialized)
			return;
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();

		string? entered = e.Text;
		string currentText = _editor.Text ?? string.Empty;
		int offset = Math.Clamp(_editor.CaretOffset, 0, currentText.Length);
		bool inLiteralOrComment = CSharpLexicalScanner.IsInLiteralOrComment(currentText, offset);

		if (!string.IsNullOrEmpty(entered) && !inLiteralOrComment)
		{
			if (entered is "(" or "," or "<" or ")")
				_ = TriggerSignatureHelpAsync();
			else if (_signatureHelpPopup.IsOpen)
				ScheduleSignatureHelpRefresh();
		}
		else if (_signatureHelpPopup.IsOpen)
			ScheduleSignatureHelpRefresh();

		if (!CanShowCompletion)
		{
			if (_completionOpen)
				CloseCompletion();
			return;
		}
		if (string.IsNullOrEmpty(entered))
			return;
		bool modifierSpaceTrigger = entered == " " && IsSpaceAfterModifierTrigger(currentText, offset);
		if (!IsCompletionTriggerText(entered) && !modifierSpaceTrigger)
		{
			if (_completionOpen)
				CloseCompletion();
			return;
		}
		if (inLiteralOrComment)
		{
			if (_completionOpen)
				CloseCompletion();
			return;
		}
		// Baseline Roslyn ignores a digit typed with no active session (numbers shouldn't open completion).
		if (!_completionOpen && entered.Length == 1 && char.IsDigit(entered[0]))
		{
			CancelPendingCompletion();
			return;
		}
		ScheduleDebouncedCompletion();
	}

	private void OnUserTextChanged()
	{
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();

		if (_signatureHelpPopup.IsOpen)
			ScheduleSignatureHelpRefresh();

		bool completionAvailable = CompletionProvider is not null && CanShowCompletion;
		if (_completionOpen)
		{
			string text = _editor.Text ?? string.Empty;
			int offset = Math.Clamp(_editor.CaretOffset, 0, text.Length);
			if (!completionAvailable || CSharpLexicalScanner.IsInLiteralOrComment(text, offset))
			{
				CloseCompletion();
				return;
			}
			ScheduleDebouncedCompletion();
			if (_pendingBackspaceTrigger)
				_pendingBackspaceTrigger = false;
		}
		else if (_pendingBackspaceTrigger && completionAvailable)
		{
			_pendingBackspaceTrigger = false;
			ScheduleDebouncedCompletion();
		}
		else
		{
			_pendingBackspaceTrigger = false;
			CancelPendingCompletion();
		}
	}

	private void ScheduleDebouncedCompletion()
	{
		CancelPendingCompletion();
		_completionTimer.Start();
	}

	private void CancelPendingCompletion()
	{
		_completionTimer.Stop();
		_completionGeneration++;
		var cts = _completionCts;
		_completionCts = null;
		if (cts is null)
			return;
		try {
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// Request already finished and disposed its token source.
		}
	}

	private void OnCompletionTimerTick(object? sender, EventArgs e)
	{
		_completionTimer.Stop();
		if (!CanShowCompletion) {
			CloseCompletion();
			return;
		}
		string text = _editor.Text ?? string.Empty;
		int offset = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		if (CSharpLexicalScanner.IsInLiteralOrComment(text, offset)) {
			CloseCompletion();
			return;
		}
		int generation = ++_completionGeneration;
		_ = RunCompletionRequestAsync(generation);
	}

	private async Task RunCompletionRequestAsync(int generation)
	{
		var provider = CompletionProvider;
		if (provider is null || generation != _completionGeneration)
			return;

		string text = _editor.Text ?? string.Empty;
		var (line, column) = GetCaretPosition();
		var request = new CompletionRequest(text, line, column);
		var cts = new CancellationTokenSource();
		_completionCts = cts;
		IReadOnlyList<CSharpCompletionItem>? items = null;
		try {
			items = await provider(request, cts.Token);
		}
		catch (OperationCanceledException) {
			items = null;
		}
		catch {
			if (generation == _completionGeneration) {
				if (Dispatcher.UIThread.CheckAccess())
					CloseCompletion();
				else
					Dispatcher.UIThread.Post(CloseCompletion);
			}
			items = null;
		}
		finally {
			if (ReferenceEquals(_completionCts, cts))
				_completionCts = null;
			cts.Dispose();
		}

		if (items is null || generation != _completionGeneration)
			return;

		if (Dispatcher.UIThread.CheckAccess())
			ApplyCompletionResult(generation, request, items);
		else
			await Dispatcher.UIThread.InvokeAsync(() => ApplyCompletionResult(generation, request, items));
	}

	private void ApplyCompletionResult(int generation, CompletionRequest request, IReadOnlyList<CSharpCompletionItem> items)
	{
		if (generation != _completionGeneration || !CanShowCompletion)
			return;

		string currentText = _editor.Text ?? string.Empty;
		var (line, column) = GetCaretPosition();
		if (!string.Equals(currentText, request.Text, StringComparison.Ordinal) ||
			line != request.Line || column != request.Column)
			return;

		if (items.Count == 0) {
			CloseCompletion();
			return;
		}

		bool wasOpen = _completionOpen;
		if (!wasOpen) {
			_completionPopup.ResetFilterStates();
			foreach (var filter in _completionPopup.Filters)
				filter.IsChecked = false;
		}

		_allCompletionItems = items;
		int caretOffset = ComputeRequestOffset(request.Text, request.Line, request.Column);
		_completionInputText = GetTypedPrefix(request.Text, items[0], caretOffset);

		var displayed = FilterCompletionItems(items);
		if (displayed.Count == 0) {
			if (!wasOpen || !_completionPopup.Filters.Any(f => f.IsChecked)) {
				CloseCompletion();
				return;
			}
			_completionItems = Array.Empty<CSharpCompletionItem>();
			_selectedCompletionIndex = -1;
			_completionInputText = GetTypedPrefix(request.Text, items[0], caretOffset);
			_completionPopup.SetItems(displayed);
			_completionPopup.Select(-1, ensureVisible: false);
			CompletionStateChanged?.Invoke(this, EventArgs.Empty);
			return;
		}

		_completionItems = displayed;
		int selected = ComputeBestMatchIndex(displayed);
		_selectedCompletionIndex = selected;
		_completionOpen = true;
		_completionPopup.ApplyTheme(ThemeManager.Current);
		if (!wasOpen) {
			_completionPopup.Open(displayed, GetCompletionAnchorPoint(), selected);
		}
		else {
			_completionPopup.SetItems(displayed);
			_completionPopup.UpdatePosition(GetCompletionAnchorPoint());
			_completionPopup.Select(selected, ensureVisible: true);
		}
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private static int ComputeRequestOffset(string text, int line, int column)
	{
		// Mirrors CSharpEditorService.ComputeCaretOffset for the editor's 1-based line/column.
		int targetLine = Math.Max(1, line);
		int targetColumn = Math.Max(1, column);
		int currentLine = 1;
		int lineStart = 0;
		int i = 0;
		while (currentLine < targetLine && i < text.Length)
		{
			char c = text[i];
			if (c == '\r')
			{
				if (i + 1 < text.Length && text[i + 1] == '\n')
					i++;
				i++;
				currentLine++;
				lineStart = i;
			}
			else if (c == '\n')
			{
				i++;
				currentLine++;
				lineStart = i;
			}
			else
				i++;
		}
		int lineEnd = lineStart;
		while (lineEnd < text.Length && text[lineEnd] != '\r' && text[lineEnd] != '\n')
			lineEnd++;
		return Math.Clamp(lineStart + Math.Min(targetColumn - 1, lineEnd - lineStart), 0, text.Length);
	}

	private static string GetTypedPrefix(string text, CSharpCompletionItem item, int caretOffset)
	{
		int start = Math.Clamp(item.ReplaceStart, 0, text.Length);
		int length = Math.Clamp(item.ReplaceLength, 0, text.Length - start);
		if (length > 0)
			return text.Substring(start, length);
		// Fall back to the identifier prefix directly before the caret.
		int end = Math.Clamp(caretOffset, 0, text.Length);
		int identStart = end;
		while (identStart > 0 && (char.IsLetterOrDigit(text[identStart - 1]) || text[identStart - 1] == '_'))
			identStart--;
		if (identStart > 0 && text[identStart - 1] == '@')
			identStart--;
		return text[identStart..end];
	}

	private IReadOnlyList<CSharpCompletionItem> FilterCompletionItems(IReadOnlyList<CSharpCompletionItem> items)
	{
		var checkedFilters = _completionPopup.Filters.Where(f => f.IsChecked).ToList();
		if (checkedFilters.Count == 0)
			return items;
		var allowed = new HashSet<string>(StringComparer.Ordinal);
		foreach (var filter in checkedFilters)
		{
			foreach (var tag in filter.Tags)
				allowed.Add(tag);
		}
		return items.Where(item =>
		{
			var tags = CSharpCompletionFilterCatalog.ResolveTags(item);
			return tags.Any(allowed.Contains);
		}).ToList();
	}

	private int ComputeBestMatchIndex(IReadOnlyList<CSharpCompletionItem> items)
	{
		if (items.Count == 0)
			return -1;
		string input = _completionInputText ?? "";
		bool suggestionMode = _forceSuggestionMode || items.Any(i => i.IsSuggestionMode);
		if (suggestionMode)
		{
			if (input.Length == 0)
				return -1;
			for (int i = 0; i < items.Count; i++)
			{
				var filterText = GetFilterText(items[i]);
				if (string.Equals(filterText, input, StringComparison.CurrentCultureIgnoreCase))
					return i;
			}
			return -1;
		}
		if (input.Length == 0)
			return 0;

		int bestSelector = 0;
		int bestPriority = int.MaxValue;
		int mruCaseIndex = -1;
		int mruCaseRank = int.MaxValue;
		int mruIgnoreIndex = -1;
		int mruIgnoreRank = int.MaxValue;
		bool useMru = input.Length > 1;
		for (int i = 0; i < items.Count; i++)
		{
			var filterText = GetFilterText(items[i]);
			int priority = GetMatchPriority(filterText, input);
			if (priority < bestPriority)
			{
				bestPriority = priority;
				bestSelector = i;
			}
			if (useMru && filterText.StartsWith(input, StringComparison.Ordinal))
			{
				int rank = GetMruIndex(filterText);
				if (mruCaseIndex < 0 || rank < mruCaseRank)
				{
					mruCaseIndex = i;
					mruCaseRank = rank;
				}
			}
			else if (useMru && filterText.StartsWith(input, StringComparison.OrdinalIgnoreCase))
			{
				int rank = GetMruIndex(filterText);
				if (mruIgnoreIndex < 0 || rank < mruIgnoreRank)
				{
					mruIgnoreIndex = i;
					mruIgnoreRank = rank;
				}
			}
		}

		int selected = useMru
			? (mruCaseIndex >= 0 ? mruCaseIndex : mruIgnoreIndex >= 0 ? mruIgnoreIndex : bestSelector)
			: bestSelector;
		if (bestSelector >= 0 && bestSelector < items.Count &&
			string.Equals(GetFilterText(items[bestSelector]), input, StringComparison.OrdinalIgnoreCase))
		{
			selected = bestSelector;
		}
		return selected;
	}

	private static string GetFilterText(CSharpCompletionItem item)
	{
		if (!string.IsNullOrEmpty(item.FilterText))
			return item.FilterText!;
		return CompletionPopupView.GetListText(item);
	}

	private static int GetMatchPriority(string filterText, string input)
	{
		if (filterText.Equals(input, StringComparison.CurrentCulture))
			return 0;
		if (filterText.Equals(input, StringComparison.CurrentCultureIgnoreCase))
			return 1;
		if (filterText.StartsWith(input, StringComparison.CurrentCulture))
			return 2;
		if (filterText.StartsWith(input, StringComparison.CurrentCultureIgnoreCase))
			return 3;
		int index = filterText.IndexOf(input, StringComparison.CurrentCulture);
		if (index >= 0)
			return 4;
		if (filterText.IndexOf(input, StringComparison.CurrentCultureIgnoreCase) >= 0)
			return 5;
		return IsAcronymMatch(filterText, input) ? 6 : 7;
	}

	private static bool IsAcronymMatch(string text, string input)
	{
		int ti = 0;
		foreach (char c in input)
		{
			bool found = false;
			while (ti < text.Length)
			{
				char tc = text[ti++];
				if (char.ToUpperInvariant(tc) == char.ToUpperInvariant(c) && char.IsUpper(tc))
				{
					found = true;
					break;
				}
			}
			if (!found)
				return false;
		}
		return true;
	}

	private static bool IsCommitCharacter(CSharpCompletionItem item, char c)
	{
		bool result = Array.IndexOf(DefaultCommitCharacters, c) >= 0;
		if (item.CommitCharacterRules is { Count: > 0 } rules)
		{
			foreach (var rule in rules)
			{
				if (!rule.Characters.Contains(c))
					continue;
				result = rule.Kind switch
				{
					CSharpCommitCharacterModificationKind.Add => true,
					CSharpCommitCharacterModificationKind.Replace => true,
					CSharpCommitCharacterModificationKind.Remove => false,
					_ => result,
				};
			}
		}
		return result;
	}

	private bool ShouldPassThroughEnterKey(CSharpCompletionItem item)
	{
		var rule = item.EnterKeyRule;
		switch (rule)
		{
			case CSharpEnterKeyRule.Never:
				return false;
			case CSharpEnterKeyRule.Always:
				return true;
			case CSharpEnterKeyRule.AfterFullyTypedWord:
				var filterText = GetFilterText(item);
				return filterText.Equals(_completionInputText ?? "", StringComparison.CurrentCultureIgnoreCase);
			case CSharpEnterKeyRule.Default:
			default:
				// Roslyn's default enter key rule is Default, whose pass-through result is false.
				return false;
		}
	}

	private static void RememberMru(string text)
	{
		if (string.IsNullOrEmpty(text))
			return;
		lock (SharedMruLock)
		{
			int index = SharedMruItems.IndexOf(text);
			if (index == 0)
				return;
			if (index > 0)
				SharedMruItems.RemoveAt(index);
			else if (SharedMruItems.Count >= MaxMruItems)
				SharedMruItems.RemoveAt(SharedMruItems.Count - 1);
			SharedMruItems.Insert(0, text);
		}
	}

	private static int GetMruIndex(string text)
	{
		lock (SharedMruLock)
		{
			int index = SharedMruItems.IndexOf(text);
			return index >= 0 ? index : int.MaxValue;
		}
	}

	private static bool TryGetAccessKeyLetter(Key key, out string letter)
	{
		letter = "";
		var name = key.ToString();
		if (name.Length == 1 && char.IsLetter(name[0]))
		{
			letter = char.ToUpperInvariant(name[0]).ToString();
			return true;
		}
		return false;
	}

	private void OnCompletionFilterToggled(string accessKey)
	{
		if (!_completionOpen)
			return;
		var displayed = FilterCompletionItems(_allCompletionItems);
		_completionItems = displayed;
		if (displayed.Count == 0)
		{
			_selectedCompletionIndex = -1;
			_completionPopup.SetItems(displayed);
			_completionPopup.Select(-1, ensureVisible: false);
			CompletionStateChanged?.Invoke(this, EventArgs.Empty);
			return;
		}
		int selected = ComputeBestMatchIndex(displayed);
		_selectedCompletionIndex = selected;
		_completionPopup.SetItems(displayed);
		_completionPopup.Select(selected, ensureVisible: true);
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private void MoveCompletionSelection(int delta)
	{
		if (!_completionOpen || _completionItems.Count == 0)
			return;
		int next;
		if (_selectedCompletionIndex < 0)
			next = delta > 0 ? 0 : _completionItems.Count - 1;
		else
			next = Math.Clamp(_selectedCompletionIndex + delta, 0, _completionItems.Count - 1);
		if (next == _selectedCompletionIndex)
			return;
		_selectedCompletionIndex = next;
		_completionPopup.Select(next, ensureVisible: true);
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private void OnCompletionItemClicked(int index)
	{
		if (!_completionOpen || index < 0 || index >= _completionItems.Count)
			return;
		_selectedCompletionIndex = index;
		AcceptCompletion();
	}

	private void OnCompletionItemHovered(int index)
	{
		if (!_completionOpen || index < 0 || index >= _completionItems.Count)
			return;
		if (_selectedCompletionIndex == index)
			return;
		_selectedCompletionIndex = index;
		_completionPopup.Select(index, ensureVisible: false);
		CompletionStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private Point GetCompletionAnchorPoint()
	{
		var textView = _editor.TextArea.TextView;
		try {
			textView.EnsureVisualLines();
			var visual = textView.GetVisualPosition(_editor.TextArea.Caret.Position, VisualYPosition.LineBottom);
			var scroll = textView.ScrollOffset;
			return new Point(visual.X - scroll.X, visual.Y - scroll.Y);
		}
		catch {
			var rect = _editor.TextArea.Caret.CalculateCaretRectangle();
			return new Point(rect.Left, rect.Bottom);
		}
	}

	private void UpdateCompletionPopupPosition()
	{
		if (_completionOpen)
			_completionPopup.UpdatePosition(GetCompletionAnchorPoint());
	}

	private void OnTextViewScrollOffsetChanged(object? sender, EventArgs e)
	{
		UpdateCompletionPopupPosition();
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();
	}

	private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (_completionOpen)
			CloseCompletion();
		if (_signatureHelpPopup.IsOpen)
			DismissSignatureHelp();
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();
	}

	private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
	{
		CancelPendingChords();
		Dispatcher.UIThread.Post(() =>
		{
			if (!_initialized)
				return;
			bool editorFocused = _editor.TextArea.IsKeyboardFocusWithin;
			if (_completionOpen)
			{
				bool popupFocused = _completionPopup.Popup.Child?.IsKeyboardFocusWithin == true;
				if (!editorFocused && !popupFocused)
					CloseCompletion();
			}
			if (!editorFocused)
			{
				if (_signatureHelpPopup.IsOpen)
					DismissSignatureHelp();
				if (_quickInfoPopup.IsOpen)
					DismissQuickInfo();
			}
		}, DispatcherPriority.Background);
	}

	private static bool IsCompletionTriggerText(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return false;
		foreach (char c in text) {
			if (c == '.' || c == '_' || c == '#' || c == '[' || c == '@' || char.IsLetterOrDigit(c))
				return true;
		}
		return false;
	}

	private static readonly HashSet<string> CompletionTriggerModifiers = new(StringComparer.Ordinal)
	{
		"override", "new", "partial", "async", "extern", "unsafe", "static", "virtual", "abstract",
		"sealed", "public", "private", "protected", "internal", "readonly", "const", "using", "namespace",
		"class", "struct", "interface", "enum", "record", "delegate", "event", "return", "case",
	};

	private bool IsSpaceAfterModifierTrigger(string text, int offset)
	{
		if (offset <= 0 || offset > text.Length || text[offset - 1] != ' ')
			return false;
		int end = offset - 1;
		while (end > 0 && (text[end - 1] == ' ' || text[end - 1] == '\t'))
			end--;
		int start = end;
		while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
			start--;
		if (end <= start)
			return false;
		return CompletionTriggerModifiers.Contains(text[start..end]);
	}

	// ---------------------------------------------------------------------
	// Signature help
	// ---------------------------------------------------------------------

	private void ScheduleSignatureHelpRefresh()
	{
		if (!CanShowSignatureHelp)
		{
			if (_signatureHelpPopup.IsOpen)
				DismissSignatureHelp();
			return;
		}
		CancelPendingSignatureHelp();
		_signatureHelpTimer.Start();
	}

	private void CancelPendingSignatureHelp()
	{
		_signatureHelpTimer.Stop();
		var cts = _signatureHelpCts;
		_signatureHelpCts = null;
		if (cts is not null)
		{
			try {
				cts.Cancel();
			}
			catch (ObjectDisposedException)
			{
			}
		}
	}

	private void OnSignatureHelpTimerTick(object? sender, EventArgs e)
	{
		_signatureHelpTimer.Stop();
		if (!CanShowSignatureHelp)
		{
			DismissSignatureHelp();
			return;
		}
		string text = _editor.Text ?? string.Empty;
		int offset = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		if (CSharpLexicalScanner.IsInLiteralOrComment(text, offset))
			return;
		int generation = ++_signatureHelpGeneration;
		_ = RunSignatureHelpRequestAsync(generation);
	}

	private async Task RunSignatureHelpRequestAsync(int generation)
	{
		var provider = SignatureHelpProvider;
		if (provider is null || generation != _signatureHelpGeneration)
			return;
		string text = _editor.Text ?? string.Empty;
		var (line, column) = GetCaretPosition();
		var request = new CompletionRequest(text, line, column);
		var cts = new CancellationTokenSource();
		_signatureHelpCts = cts;
		CSharpSignatureHelp? help = null;
		bool canceled = false;
		try {
			help = await provider(request, cts.Token);
		}
		catch (OperationCanceledException) {
			canceled = true;
		}
		catch {
			help = null;
		}
		finally {
			if (ReferenceEquals(_signatureHelpCts, cts))
				_signatureHelpCts = null;
			cts.Dispose();
		}
		if (canceled || generation != _signatureHelpGeneration)
			return;
		if (Dispatcher.UIThread.CheckAccess())
			ApplySignatureHelpResult(generation, request, help);
		else
			await Dispatcher.UIThread.InvokeAsync(() => ApplySignatureHelpResult(generation, request, help));
	}

	private void ApplySignatureHelpResult(int generation, CompletionRequest request, CSharpSignatureHelp? help)
	{
		if (generation != _signatureHelpGeneration || !CanShowSignatureHelp)
			return;
		string currentText = _editor.Text ?? string.Empty;
		var (line, column) = GetCaretPosition();
		if (!string.Equals(currentText, request.Text, StringComparison.Ordinal) ||
			line != request.Line || column != request.Column)
			return;
		if (help is null || help.Signatures.Count == 0)
		{
			DismissSignatureHelp();
			return;
		}
		_signatureHelpPopup.ApplyTheme(ThemeManager.Current);
		if (_signatureHelpPopup.IsOpen)
			_signatureHelpPopup.Update(help, GetCompletionAnchorPoint());
		else
			_signatureHelpPopup.Open(help, GetCompletionAnchorPoint());
		SignatureHelpStateChanged?.Invoke(this, EventArgs.Empty);
	}

	// ---------------------------------------------------------------------
	// Quick info
	// ---------------------------------------------------------------------

	private void OnTextViewPointerMoved(object? sender, PointerEventArgs e)
	{
		if (!CanShowQuickInfo)
			return;
		var textView = _editor.TextArea.TextView;
		var point = e.GetPosition(textView);
		var position = textView.GetPosition(point);
		if (position is null)
		{
			_quickInfoTimer.Stop();
			if (_quickInfoPopup.IsOpen && _quickInfoByHover)
				DismissQuickInfo();
			return;
		}
		_quickInfoByHover = true;
		_quickInfoHoverLine = position.Value.Line;
		_quickInfoHoverColumn = position.Value.Column;
		_quickInfoAnchor = new Point(point.X + 12, point.Y + 16);
		_quickInfoTimer.Stop();
		_quickInfoTimer.Start();
	}

	private void OnTextViewPointerExited(object? sender, PointerEventArgs e)
	{
		_quickInfoTimer.Stop();
		if (_quickInfoPopup.IsOpen && _quickInfoByHover)
			DismissQuickInfo();
	}

	private void OnQuickInfoTimerTick(object? sender, EventArgs e)
	{
		_quickInfoTimer.Stop();
		if (!_quickInfoByHover || !CanShowQuickInfo)
			return;
		int generation = ++_quickInfoGeneration;
		_ = RunQuickInfoRequestAsync(generation, _quickInfoHoverLine, _quickInfoHoverColumn, _quickInfoAnchor, byHover: true);
	}

	private void CancelPendingQuickInfo()
	{
		_quickInfoTimer.Stop();
		var cts = _quickInfoCts;
		_quickInfoCts = null;
		if (cts is not null)
		{
			try {
				cts.Cancel();
			}
			catch (ObjectDisposedException)
			{
			}
		}
	}

	private async Task RunQuickInfoRequestAsync(int generation, int line, int column, Point anchor, bool byHover)
	{
		var provider = QuickInfoProvider;
		if (provider is null || generation != _quickInfoGeneration)
			return;
		string text = _editor.Text ?? string.Empty;
		var request = new CompletionRequest(text, line, column);
		var cts = new CancellationTokenSource();
		_quickInfoCts = cts;
		CSharpQuickInfo? info = null;
		bool canceled = false;
		try {
			info = await provider(request, cts.Token);
		}
		catch (OperationCanceledException) {
			canceled = true;
		}
		catch {
			info = null;
		}
		finally {
			if (ReferenceEquals(_quickInfoCts, cts))
				_quickInfoCts = null;
			cts.Dispose();
		}
		if (canceled || generation != _quickInfoGeneration)
			return;
		if (Dispatcher.UIThread.CheckAccess())
			ApplyQuickInfoResult(generation, request, info, anchor, byHover);
		else
			await Dispatcher.UIThread.InvokeAsync(() => ApplyQuickInfoResult(generation, request, info, anchor, byHover));
	}

	private void ApplyQuickInfoResult(int generation, CompletionRequest request, CSharpQuickInfo? info, Point anchor, bool byHover)
	{
		if (generation != _quickInfoGeneration || !CanShowQuickInfo)
			return;
		string currentText = _editor.Text ?? string.Empty;
		if (!string.Equals(currentText, request.Text, StringComparison.Ordinal))
			return;
		if (info is null || string.IsNullOrWhiteSpace(info.Text))
		{
			DismissQuickInfo();
			return;
		}
		_quickInfoByHover = byHover;
		_quickInfoAnchor = anchor;
		_quickInfoPopup.ApplyTheme(ThemeManager.Current);
		_quickInfoPopup.Open(info, anchor);
		QuickInfoStateChanged?.Invoke(this, EventArgs.Empty);
	}

	private int _quickInfoHoverLine = 1;
	private int _quickInfoHoverColumn = 1;


	// ---------------------------------------------------------------------
	// Syntax colorizer
	// ---------------------------------------------------------------------

	private sealed class HighlightColorizer : DocumentColorizingTransformer
	{
		private readonly EditableCodeView _owner;

		public HighlightColorizer(EditableCodeView owner)
		{
			_owner = owner;
		}

		protected override void ColorizeLine(DocumentLine line)
		{
			int lineLength = line.Length;
			if (lineLength <= 0)
				return;
			int lineStart = line.Offset;
			int index = line.LineNumber - 1;
			var lines = _owner._highlightedLines;
			HighlightedLineState? highlightedLine = index >= 0 && index < lines.Count ? lines[index] : null;
			var spans = highlightedLine is not null && highlightedLine.Text.Length == lineLength
				? highlightedLine.Spans
				: null;
			if (spans is null || spans.Count == 0) {
				ApplyPlain(lineStart, lineStart + lineLength);
				return;
			}

			int walked = 0;
			for (int i = 0; i < spans.Count; i++) {
				var span = spans[i];
				int start = Math.Clamp(span.Start, 0, lineLength);
				int end = Math.Clamp(span.Start + span.Length, start, lineLength);
				if (end <= start)
					continue;
				if (start > walked)
					ApplyPlain(lineStart + walked, lineStart + start);
				var brush = BrushFor(span.Kind);
				int spanStart = lineStart + start;
				int spanEnd = lineStart + end;
				ChangeLinePart(spanStart, spanEnd, element => element.TextRunProperties.SetForegroundBrush(brush));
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
			var brushes = _owner._tokenBrushes;
			int index = (int)kind;
			if (index >= 0 && index < brushes.Length && brushes[index] is { } brush)
				return brush;
			return _owner._plainBrush;
		}
	}

	private sealed class SelectionMarginControl : AbstractMargin
	{
		private const double MarginWidth = 10;
		private readonly EditableCodeView _owner;

		public SelectionMarginControl(EditableCodeView owner)
		{
			_owner = owner;
		}

		protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

		public override void Render(DrawingContext drawingContext)
		{
			base.Render(drawingContext);
			var bounds = Bounds;
			if (bounds.Width <= 0 || bounds.Height <= 0)
				return;
			var p = ThemeManager.Current;
			drawingContext.FillRectangle(new ImmutableSolidColorBrush(p.GutterBackground), new Rect(0, 0, bounds.Width, bounds.Height));
			drawingContext.DrawLine(new ImmutablePen(new ImmutableSolidColorBrush(p.BorderLight), 1), new Point(bounds.Width - 0.5, 0), new Point(bounds.Width - 0.5, bounds.Height));
		}
	}

	private sealed class EditableExtraHighlighter : DocumentColorizingTransformer
	{
		private readonly EditableCodeView _owner;

		public EditableExtraHighlighter(EditableCodeView owner) => _owner = owner;

		protected override void ColorizeLine(DocumentLine line)
		{
			var doc = _owner._editor.Document;
			if (doc is null)
				return;
			string text = doc.GetText(line.Offset, line.Length);
			if (line.Length <= 0)
				return;

			// Compressed rows: small text run height to approximate the baseline compressed lines.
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
				double size = Math.Max(4, _owner.EffectiveFontSize * 0.72);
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

			string? word = _owner._caretWord;
			if (!string.IsNullOrEmpty(word) && word!.Length >= 2 && line.Length >= word.Length)
			{
				int start = 0;
				while (start <= line.Length - word.Length)
				{
					int idx = text.IndexOf(word, start, StringComparison.Ordinal);
					if (idx < 0)
						break;
					bool leftOk = idx == 0 || !IsWordChar(text[idx - 1]);
					bool rightOk = idx + word.Length >= text.Length || !IsWordChar(text[idx + word.Length]);
					if (leftOk && rightOk)
					{
						int s = line.Offset + idx;
						int len = word.Length;
						ChangeLinePart(s, s + len, element => element.TextRunProperties.SetBackgroundBrush(referenceBrush));
					}
					start = idx + Math.Max(1, word.Length);
				}
			}

			string? related = _owner._relatedKeyword;
			if (!string.IsNullOrEmpty(related))
			{
				foreach (var group in RelatedKeywordGroups)
				{
					if (!group.Contains(related))
						continue;
					foreach (var keyword in group)
					{
						int start = 0;
						while (start <= text.Length - keyword.Length)
						{
							int idx = text.IndexOf(keyword, start, StringComparison.Ordinal);
							if (idx < 0)
								break;
							bool leftOk = idx == 0 || !IsWordChar(text[idx - 1]);
							bool rightOk = idx + keyword.Length >= text.Length || !IsWordChar(text[idx + keyword.Length]);
							if (leftOk && rightOk)
							{
								int s = line.Offset + idx;
								int len = keyword.Length;
								ChangeLinePart(s, s + len, element => element.TextRunProperties.SetBackgroundBrush(relatedBrush));
							}
							start = idx + Math.Max(1, keyword.Length);
						}
					}
					break;
				}
			}
		}
	}

	private sealed class EditableBlockStructureRenderer : IBackgroundRenderer
	{
		private readonly EditableCodeView _owner;

		public EditableBlockStructureRenderer(EditableCodeView owner) => _owner = owner;

		public KnownLayer Layer => KnownLayer.Background;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (textView.VisualLinesValid == false || textView.Document is null)
				return;
			var doc = textView.Document;
			var palette = ThemeManager.Current;
			var brush = new ImmutableSolidColorBrush(palette.BorderLight, 0.65);
			double width = textView.Bounds.Width;
			if (!(width > 0))
				return;

			if (_owner.WordWrapVisualGlyphs && _owner.WordWrap)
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

			if (!_owner.ShowBlockStructure)
				return;
			int kind = Math.Clamp(_owner.BlockStructureLineKind, 0, 4);
			IPen pen = kind == 0
				? new ImmutablePen(brush, 1)
				: new Pen(brush, 1, new DashStyle(new double[] { kind, kind }, 0));
			int indentSize = Math.Max(1, _owner.IndentationSize);
			foreach (var vl in textView.VisualLines)
			{
				var dl = vl.FirstDocumentLine;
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
				double top = vl.VisualTop - textView.ScrollOffset.Y;
				double bottom = top + vl.Height;
				for (int col = indentSize; col <= columns; col += indentSize)
				{
					var pos = textView.GetVisualPosition(new TextViewPosition(dl.LineNumber, Math.Min(dl.Length + 1, col + 1)), VisualYPosition.LineMiddle);
					if (double.IsNaN(pos.X))
						continue;
					drawingContext.DrawLine(pen, new Point(pos.X, top), new Point(pos.X, bottom));
				}
			}
		}
	}

	private sealed class EditableBackgroundRenderer : IBackgroundRenderer
	{
		private readonly EditableCodeView _owner;

		public EditableBackgroundRenderer(EditableCodeView owner) => _owner = owner;

		public KnownLayer Layer => KnownLayer.Background;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			double w = textView.Bounds.Width;
			double h = textView.Bounds.Height;
			if (w <= 0 || h <= 0)
				return;
			try
			{
				BackgroundImageService.Draw(drawingContext, new Rect(0, 0, w, h), BackgroundImageTarget.CodeEditor);
			}
			catch
			{
				// background image rendering is best effort
			}
		}
	}

	private sealed class EditableLineSeparatorRenderer : IBackgroundRenderer
	{
		private readonly EditableCodeView _owner;
		private string? _cachedText;
		private HashSet<int> _separatorLines = new();

		public EditableLineSeparatorRenderer(EditableCodeView owner) => _owner = owner;

		public KnownLayer Layer => KnownLayer.Background;

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (!_owner.LineSeparators || textView.VisualLinesValid == false)
				return;
			string text = textView.Document?.Text ?? string.Empty;
			if (!string.Equals(_cachedText, text, StringComparison.Ordinal))
			{
				_cachedText = text;
				_separatorLines = CodeLineSeparators.Compute(text);
			}
			if (_separatorLines.Count == 0)
				return;
			var pen = new ImmutablePen(_owner._lineSeparatorBrush, 1);
			double width = textView.Bounds.Width;
			if (!(width > 0))
				return;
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

	// ---------------------------------------------------------------------
	// Indentation
	// ---------------------------------------------------------------------

	private sealed class EditableIndentationStrategy : IIndentationStrategy
	{
		private readonly EditableCodeView _owner;

		public EditableIndentationStrategy(EditableCodeView owner) => _owner = owner;

		public void IndentLine(TextDocument document, DocumentLine line)
		{
			if (line is null || document is null)
				return;
			int indentationSize = Math.Clamp(_owner.IndentationSize, 1, 60);
			string indent;
			if (_owner.Language == CodeLanguage.CSharp) {
				var previous = line.PreviousLine;
				if (previous is not null) {
					string previousLineText = document.GetText(previous.Offset, previous.Length);
					string previousTrimmed = previousLineText.TrimEnd();
					if (previousTrimmed.EndsWith("{", StringComparison.Ordinal) || previousTrimmed.EndsWith(":", StringComparison.Ordinal)) {
						int leadingWs = previousLineText.Length - previousLineText.TrimStart().Length;
						int prevIndentLevel = 0;
						foreach (char c in previousLineText[..leadingWs]) prevIndentLevel += c == '\t' ? 1 : 0;
						if (prevIndentLevel == 0 && leadingWs > 0) prevIndentLevel = leadingWs / Math.Max(1, indentationSize);
						string formatted = CSharpSmartIndentation.FormatLineForEnter(previousLineText, prevIndentLevel, indentationSize, _owner.ConvertTabsToSpaces, _owner.TabSize);
						if (!string.Equals(formatted, previousLineText, StringComparison.Ordinal))
							document.Replace(previous.Offset, previousLineText.Length, formatted);
					}
				}
				indent = CSharpSmartIndentation.ComputeIndent(document.Text, line.LineNumber, indentationSize, _owner.ConvertTabsToSpaces, _owner.TabSize);
			}
			else {
				indent = ComputeIlIndent(document, line, indentationSize, _owner.ConvertTabsToSpaces);
			}

			string currentText = document.GetText(line.Offset, line.Length);
			int currentLeading = 0;
			while (currentLeading < currentText.Length && (currentText[currentLeading] == ' ' || currentText[currentLeading] == '\t'))
				currentLeading++;
			if (currentLeading != indent.Length || !string.Equals(currentText.Substring(0, currentLeading), indent, StringComparison.Ordinal))
				document.Replace(line.Offset, currentLeading, indent);
		}

		private static string ComputeIlIndent(TextDocument document, DocumentLine line, int indentationSize, bool convertTabsToSpaces)
		{
			var previous = line.PreviousLine;
			if (previous is null)
				return string.Empty;
			string previousText = document.GetText(previous.Offset, previous.Length);
			string indent = GetLeadingWhitespace(previousText);
			string previousTrimmed = previousText.TrimEnd();
			string unit = convertTabsToSpaces ? new string(' ', indentationSize) : "\t";
			if (previousTrimmed.EndsWith('{') || previousTrimmed.EndsWith('(') || previousTrimmed.EndsWith('['))
				indent += unit;
			string currentText = document.GetText(line.Offset, line.Length);
			string currentTrimmed = currentText.TrimStart();
			if (currentTrimmed.StartsWith('}') || currentTrimmed.StartsWith(')') || currentTrimmed.StartsWith(']')) {
				if (indent.EndsWith(unit, StringComparison.Ordinal))
					indent = indent[..^unit.Length];
				else if (convertTabsToSpaces && indent.Length >= indentationSize)
					indent = indent[..^indentationSize];
			}
			return indent;
		}

		public void IndentLines(TextDocument document, int beginLine, int endLine)
		{
			int first = Math.Max(beginLine, 1);
			int last = Math.Min(endLine, document.LineCount);
			for (int lineNumber = first; lineNumber <= last; lineNumber++)
				IndentLine(document, document.GetLineByNumber(lineNumber));
		}

		private static string GetLeadingWhitespace(string text)
		{
			int length = 0;
			while (length < text.Length && (text[length] == ' ' || text[length] == '\t'))
				length++;
			return length == 0 ? string.Empty : text.Substring(0, length);
		}
	}
}
