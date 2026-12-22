using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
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

	private static readonly char[] DefaultCommitCharacters =
	[
		' ', '{', '}', '[', ']', '(', ')', '.', ',', ':', ';',
		'+', '-', '*', '/', '%', '&', '|', '^', '!', '~',
		'=', '<', '>', '?', '@', '#', '\'', '"', '`',
	];

	private readonly List<string> _mruItems = new(MaxMruItems);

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

	public static readonly StyledProperty<bool> EnableHyperlinksProperty =
		AvaloniaProperty.Register<EditableCodeView, bool>(nameof(EnableHyperlinks), false);

	private readonly TextEditor _editor;
	private readonly HighlightColorizer _colorizer;
	private readonly List<HighlightedLineState> _highlightedLines = new();
	private readonly CompletionPopupView _completionPopup;
	private readonly SignatureHelpPopupView _signatureHelpPopup;
	private readonly QuickInfoPopupView _quickInfoPopup;
	private readonly EditableGlyphMargin _glyphMargin;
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
	private bool _ctrlKPending;
	private DateTime _ctrlKPressedUtc;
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
			},
		};

		_editor.TextArea.IndentationStrategy = new EditableIndentationStrategy(this);
		_editor.TextArea.TextView.LineTransformers.Add(_colorizer);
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
		try { _editor.TextArea.LeftMargins.Insert(0, _glyphMargin); } catch { }

		_glyphPopupText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
		var glyphButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
		void AddGlyphButton(string header, CodeGlyphAction action)
		{
			var button = new Button { Content = header, FontSize = 11, Padding = new Thickness(6, 2), MinHeight = 22 };
			button.Click += (_, _) => InvokeGlyphAction(action);
			glyphButtons.Children.Add(button);
			_glyphPopupButtons.Add(button);
		}
		AddGlyphButton("Delete", CodeGlyphAction.Delete);
		AddGlyphButton("Enable", CodeGlyphAction.Enable);
		AddGlyphButton("Disable", CodeGlyphAction.Disable);
		AddGlyphButton("Edit Settings", CodeGlyphAction.EditSettings);
		AddGlyphButton("Tracepoint", CodeGlyphAction.Tracepoint);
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
		glyphBorder.PointerEntered += (_, _) => { _pointerInGlyphPopup = true; _glyphPopupHideTimer.Stop(); };
		glyphBorder.PointerExited += (_, _) =>
		{
			_pointerInGlyphPopup = false;
			if (_glyphPopup is { IsOpen: true })
				_glyphPopupHideTimer.Start();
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
		((ISetLogicalParent)_glyphPopup).SetParent(this);
		_glyphPopup.Closed += (_, _) => { _pointerInGlyphPopup = false; };
		_glyphPopupHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
		_glyphPopupHideTimer.Tick += (_, _) =>
		{
			_glyphPopupHideTimer.Stop();
			if (!_pointerInGlyphPopup && _glyphHoverMarker is null)
				_glyphPopup.IsOpen = false;
		};

		_editor.ContextMenu = BuildEditorContextMenu();
		Content = _editor;

		ApplyTheme();

		_editor.FontSize = FontSize;
		_editor.IsReadOnly = IsReadOnly;
		_editor.ShowLineNumbers = ShowLineNumbers;
		_editor.WordWrap = WordWrap;
		_editor.FontFamily = ParseFontFamily(EditorFontFamily);
		ApplyEditorOptions();
		_initialized = true;
		RefreshHighlightNow();
	}

	private ContextMenu BuildEditorContextMenu()
	{
		MenuItem Item(string header, Action action)
		{
			var item = new MenuItem { Header = header };
			item.Click += (_, _) => action();
			return item;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Undo", () => _editor.Undo()));
		menu.Items.Add(Item("Redo", () => _editor.Redo()));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Cut", () => _editor.Cut()));
		menu.Items.Add(Item("Copy", () => _editor.Copy()));
		menu.Items.Add(Item("Paste", () => _editor.Paste()));
		menu.Items.Add(Item("Select All", () => _editor.SelectAll()));
		return menu;
	}

	/// <summary>True when the editor has an undoable user edit.</summary>
	public bool CanUndo => _editor.CanUndo;

	/// <summary>True when the editor has a redoable user edit.</summary>
	public bool CanRedo => _editor.CanRedo;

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
		_glyphPopupText.Text = marker.ToolTip + "\nClick toggles; double-click edits settings; Ctrl+F9 toggles enable/disable";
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

	// ---------------------------------------------------------------------
	// Public methods
	// ---------------------------------------------------------------------

	public void FocusEditor()
	{
		_editor.TextArea.Focus();
	}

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
				case Key.Left:
				case Key.Right:
				case Key.Home:
				case Key.End:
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
			if (!_syncingFromEditor)
				ApplyPropertyText(change.GetNewValue<string?>());
		}
		else if (change.Property == LanguageProperty) {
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
			_editor.FontSize = change.GetNewValue<double>();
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
			change.Property == EnableHyperlinksProperty) {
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
		options.EnableHyperlinks = EnableHyperlinks;
		options.HighlightCurrentLine = HighlightCurrentLine;
		options.ShowSpaces = ShowSpaces;
		options.ShowTabs = ShowTabs;
		options.ShowEndOfLine = ShowEndOfLine;
		_editor.TextArea?.TextView?.Redraw();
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
		ThemeManager.Changed -= OnThemeManagerChanged;
		ThemeManager.Changed += OnThemeManagerChanged;
		ApplyTheme();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		ThemeManager.Changed -= OnThemeManagerChanged;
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
	}

	// ---------------------------------------------------------------------
	// Caret
	// ---------------------------------------------------------------------

	private void OnCaretPositionChanged(object? sender, EventArgs e)
	{
		var (line, column) = GetCaretPosition();
		if (_quickInfoPopup.IsOpen)
			DismissQuickInfo();
		CaretPositionChanged?.Invoke(this, (line, column));
	}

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
		_glyphPopupText.Text = e.Marker.ToolTip + "\nClick toggles; double-click edits settings; Ctrl+F9 toggles enable/disable";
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

		// Ctrl+K, Ctrl+I quick info chord.
		if (_ctrlKPending && ctrl && !alt && e.Key == Key.I)
		{
			_ctrlKPending = false;
			e.Handled = true;
			_ = TriggerQuickInfoAsync();
			return;
		}
		if (_ctrlKPending && (DateTime.UtcNow - _ctrlKPressedUtc).TotalSeconds > 2)
			_ctrlKPending = false;
		if (ctrl && !alt && !shift && e.Key == Key.K)
		{
			_ctrlKPending = true;
			_ctrlKPressedUtc = DateTime.UtcNow;
			e.Handled = true;
			return;
		}
		if (_ctrlKPending)
			_ctrlKPending = false;

		if (ctrl && !alt && e.Key == Key.Space && shift)
		{
			e.Handled = true;
			_ = TriggerSignatureHelpAsync();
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
		if (ctrl && !alt && !shift && e.Key == Key.I && !_ctrlKPending)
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
			if (entered is "(" or ",")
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
		if (!IsCompletionTriggerText(entered))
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
		bool suggestionMode = items.Any(i => i.IsSuggestionMode);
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
		for (int i = 0; i < items.Count; i++)
		{
			var filterText = GetFilterText(items[i]);
			int priority = GetMatchPriority(filterText, input);
			if (priority < bestPriority)
			{
				bestPriority = priority;
				bestSelector = i;
			}
			if (filterText.StartsWith(input, StringComparison.Ordinal))
			{
				int rank = GetMruIndex(filterText);
				if (mruCaseIndex < 0 || rank < mruCaseRank)
				{
					mruCaseIndex = i;
					mruCaseRank = rank;
				}
			}
			else if (filterText.StartsWith(input, StringComparison.OrdinalIgnoreCase))
			{
				int rank = GetMruIndex(filterText);
				if (mruIgnoreIndex < 0 || rank < mruIgnoreRank)
				{
					mruIgnoreIndex = i;
					mruIgnoreRank = rank;
				}
			}
		}

		int selected = mruCaseIndex >= 0 ? mruCaseIndex : mruIgnoreIndex >= 0 ? mruIgnoreIndex : bestSelector;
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

	private void RememberMru(string text)
	{
		if (string.IsNullOrEmpty(text))
			return;
		int index = _mruItems.IndexOf(text);
		if (index == 0)
			return;
		if (index > 0)
			_mruItems.RemoveAt(index);
		else if (_mruItems.Count >= MaxMruItems)
			_mruItems.RemoveAt(_mruItems.Count - 1);
		_mruItems.Insert(0, text);
	}

	private int GetMruIndex(string text)
	{
		int index = _mruItems.IndexOf(text);
		return index >= 0 ? index : int.MaxValue;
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
			if (c == '.' || c == '_' || char.IsLetterOrDigit(c))
				return true;
		}
		return false;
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

	// ---------------------------------------------------------------------
	// Indentation
	// ---------------------------------------------------------------------

	private sealed class EditableIndentationStrategy : IIndentationStrategy
	{
		private readonly EditableCodeView _owner;

		public EditableIndentationStrategy(EditableCodeView owner) => _owner = owner;

		public void IndentLine(TextDocument document, DocumentLine line)
		{
			var previous = line.PreviousLine;
			if (previous is null)
				return;

			int indentationSize = Math.Clamp(_owner.IndentationSize, 1, 60);
			string previousText = document.GetText(previous.Offset, previous.Length);
			string indent = GetLeadingWhitespace(previousText);
			string previousTrimmed = previousText.TrimEnd();
			if (previousTrimmed.EndsWith('{') || previousTrimmed.EndsWith('(') || previousTrimmed.EndsWith('['))
				indent += new string(' ', indentationSize);

			string currentText = document.GetText(line.Offset, line.Length);
			string currentTrimmed = currentText.TrimStart();
			if (currentTrimmed.StartsWith('}') || currentTrimmed.StartsWith(')') || currentTrimmed.StartsWith(']')) {
				if (indent.Length >= indentationSize)
					indent = indent.Substring(0, indent.Length - indentationSize);
				else
					indent = string.Empty;
			}

			int currentLeading = 0;
			while (currentLeading < currentText.Length && (currentText[currentLeading] == ' ' || currentText[currentLeading] == '\t'))
				currentLeading++;
			if (currentLeading != indent.Length || !string.Equals(currentText.Substring(0, currentLeading), indent, StringComparison.Ordinal))
				document.Replace(line.Offset, currentLeading, indent);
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
