using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using dnlib.DotNet;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

public partial class CodeDocumentView : UserControl
{
    private CodeDocumentViewModel? _vm;
    private readonly CodeSymbolNavigator _symbolNavigator = new();
    private GoToLineDialog? _activeGoToLineDialog;
    private GoToTokenDialog? _activeGoToTokenDialog;
    private GoToMetadataTableRowDialog? _activeGoToTableRowDialog;
    private BreakpointSettingsDialog? _activeBreakpointSettingsDialog;
    private DebugCodeIntegrationService? _debugIntegration;
    private BookmarkPanelViewModel? _bookmarkPanel;
    private AppSettings? _viewerSettings;
    private bool _showXmlDocumentation = true;
    private DebugDocumentMap? _debugMap;
    private IReadOnlyList<CodeGlyphMarker> _glyphMarkers = Array.Empty<CodeGlyphMarker>();
    private IReadOnlyList<CodeGlyphMarker> _bookmarkGlyphMarkers = Array.Empty<CodeGlyphMarker>();
    private bool _autoResolvedDebugIntegration;
    private int? _currentStatementDisplayLine;
    private int _glyphRefreshGeneration;
    private bool _suppressZoomBoxEvents;
    private double? _zoomAtFocus;
    private bool _waitingForWordWrapChord;
    private int _semanticGeneration;
    private CancellationTokenSource? _semanticCts;
    private Task<bool>? _lastGoToTokenTask;
    private Task<bool>? _lastGoToTableRowTask;
    private readonly List<Control> _extensionContextMenuItems = new();
    private HexMetadataTableWindow? _hexMetadataTableWindow;
    private bool _hexIncrementalActive;
    private bool _hexSearchUiReady;
    private long _hexIncrementalOriginalAnchor;
    private long _hexIncrementalOriginalFocus;
    private bool _hexIncrementalOriginalHasSelection;
    private bool _hexSuppressIncrementalText;
    private bool _hexIncrementalSearchFound;
    private HexDocument? _hexWatchedDocument;
    private long _hexStructureLength;

    public CodeDocumentView()
    {
        Localization.EnsureResources();
        InitializeComponent();
        LocalizeContextMenus();
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Code.SymbolTooltipProvider = BuildSymbolTooltipForView;
        Code.ReferenceHighlightProvider = BuildReferenceHighlights;
        Code.ReferenceTapped += Code_ReferenceTapped;
        Code.UriOpenRequested += Code_UriOpenRequested;
        Code.GoToLineRequested += (_, _) => OpenGoToLineDialog();
        Code.ZoomLevelChanged += (_, _) => UpdateZoomBoxText();
        Code.GlyphMarginClicked += OnGlyphMarginClicked;
        Code.GlyphMarginDoubleClicked += OnGlyphMarginDoubleClicked;
        Code.GlyphActionRequested += OnGlyphActionRequested;
        Editable.GlyphMarginClicked += OnEditableGlyphMarginClicked;
        Editable.GlyphMarginDoubleClicked += OnEditableGlyphMarginDoubleClicked;
        Editable.GlyphActionRequested += OnGlyphActionRequested;
        Editable.TextModified += OnEditableTextModified;
        Code.AddHandler(PointerPressedEvent, OnCodePointerPressedTunnel, RoutingStrategies.Tunnel);
        if (Code.ContextMenu is { } menu)
            menu.Opening += (_, _) => UpdateContextMenuState();
        Hex.SaveRequested += async (_, _) =>
        {
            if (Main is { } main && _vm is { IsHex: true })
                await main.SaveHexDocumentAsync(_vm);
        };
        Hex.CommandExecutor = ExecuteHexCommand;
        Hex.SelectionChanged += (_, _) => SyncHexSelectionSnapshot();
        Hex.CommandStatusChanged += (_, _) =>
        {
            if (!string.IsNullOrEmpty(Hex.LastCommandStatus) && Main is { } main)
                main.StatusMessage = Hex.LastCommandStatus!;
        };
        HexSearchBox.TextChanged += (_, _) => OnHexSearchTextChanged();
        HexMatchCaseCheck.IsCheckedChanged += (_, _) => OnHexSearchOptionsChanged();
        HexBigEndianCheck.IsCheckedChanged += (_, _) => OnHexSearchOptionsChanged();
        HexDataKindCombo.SelectionChanged += (_, _) => OnHexSearchOptionsChanged();
        Dispatcher.UIThread.Post(() => _hexSearchUiReady = true, DispatcherPriority.Background);
        if (Hex.ContextMenu is { } hexMenu)
            hexMenu.Opening += (_, _) => UpdateHexContextMenuState();
        BuildHexDynamicMenus();

        ZoomBox.ItemsSource = CodeView.ZoomPresets.Select(FormatZoom).ToList();
        ZoomBox.AddHandler(KeyDownEvent, ZoomBox_KeyDown, RoutingStrategies.Tunnel);
        ZoomBox.AddHandler(GotFocusEvent, ZoomBox_GotFocus, RoutingStrategies.Tunnel);
        ZoomBox.AddHandler(LostFocusEvent, ZoomBox_LostFocus, RoutingStrategies.Tunnel);
        ZoomBox.SelectionChanged += ZoomBox_SelectionChanged;
        UpdateZoomBoxText();
        UpdateContextMenuState();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CultureService.Changed += OnCultureChanged;
        LocalizeContextMenus();
        ResolveDebugIntegrationFromWindow();
        ResolveBookmarkPanelFromWindow();
        ResolveViewerSettingsFromWindow();
        RefreshDebugState();
        PushGlyphMarkers(_vm);
        UpdateContextMenuState();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        CultureService.Changed -= OnCultureChanged;
        if (_autoResolvedDebugIntegration)
        {
            DebugIntegration = null;
            _autoResolvedDebugIntegration = false;
        }
        if (_bookmarkPanel is not null)
        {
            _bookmarkPanel.Changed -= OnBookmarksChanged;
            _bookmarkPanel = null;
        }
        if (_viewerSettings is not null)
        {
            _viewerSettings.Changed -= OnViewerSettingsChanged;
            _viewerSettings = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void ResolveBookmarkPanelFromWindow()
    {
        var panel = Main?.Bookmarks;
        if (ReferenceEquals(_bookmarkPanel, panel))
            return;
        if (_bookmarkPanel is not null)
            _bookmarkPanel.Changed -= OnBookmarksChanged;
        _bookmarkPanel = panel;
        if (_bookmarkPanel is not null)
            _bookmarkPanel.Changed += OnBookmarksChanged;
    }

    private void OnBookmarksChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            PushGlyphMarkers(_vm);
            UpdateContextMenuState();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                PushGlyphMarkers(_vm);
                UpdateContextMenuState();
            });
        }
    }

    private void ResolveViewerSettingsFromWindow()
    {
        AppSettings? settings = null;
        try
        {
            settings = Main?.Settings;
        }
        catch
        {
            settings = null;
        }
        if (ReferenceEquals(_viewerSettings, settings))
        {
            if (_viewerSettings is not null)
                ApplyViewerSettings(_viewerSettings);
            return;
        }
        if (_viewerSettings is not null)
            _viewerSettings.Changed -= OnViewerSettingsChanged;
        _viewerSettings = settings;
        if (_viewerSettings is not null)
            _viewerSettings.Changed += OnViewerSettingsChanged;
        ApplyViewerSettings(_viewerSettings);
    }

    private void OnViewerSettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyViewerSettings(_viewerSettings);
        else
            Dispatcher.UIThread.Post(() => ApplyViewerSettings(_viewerSettings));
    }

    private void ApplyViewerSettings(AppSettings? settings)
    {
        Code.CopyBlankLineIfNoSelection = settings?.TextViewerCutOrCopyBlankLineIfNoSelection ?? true;
        Code.HighlightReferences = settings?.TextViewerHighlightReferences ?? true;
        Code.HighlightRelatedKeywords = settings?.TextViewerHighlightRelatedKeywords ?? true;
        Code.ShowIndentGuides = settings?.TextViewerShowIndentGuides ?? true;
        Code.ShowBlockStructureLines = settings?.TextViewerShowBlockStructureLines ?? true;
        Code.CompressBlankLines = settings?.TextViewerCompressBlankLines ?? true;
        Code.CompressLinesWithoutAlphanumeric = settings?.TextViewerCompressLinesWithoutAlphanumeric ?? true;
        Code.LineSeparators = settings?.TextViewerLineSeparators ?? true;
        Code.BlockStructureLineKind = settings?.TextViewerBlockStructureLineKind ?? 3;
        Code.SelectionMargin = settings?.TextViewerSelectionMargin ?? true;
        Code.GlyphMargin = settings?.TextViewerGlyphMargin ?? true;
        Code.MinimumLineSpacing = settings?.TextViewerMinimumLineSpacing ?? false;
        Code.HorizontalScrollBarVisibility = settings?.TextViewerHorizontalScrollBarVisibility ?? 0;
        Code.VerticalScrollBarVisibility = settings?.TextViewerVerticalScrollBarVisibility ?? 0;
        Code.WordWrapVisualGlyphs = settings?.TextViewerWordWrapVisualGlyphs ?? true;
        Code.DisplayUrlsAsHyperlinks = settings?.TextViewerDisplayUrlsAsHyperlinks ?? true;
        if (ZoomBox is not null && settings is not null)
            ZoomBox.IsVisible = settings.TextViewerShowZoomControl;
        _showXmlDocumentation = settings?.TextViewerShowXmlDocumentation ?? true;
    }

    private void ResolveDebugIntegrationFromWindow()
    {
        if (_debugIntegration is not null)
            return;
        if (TopLevel.GetTopLevel(this) is MainWindow main && main.DebugIntegration is { } integration)
        {
            DebugIntegration = integration;
            _autoResolvedDebugIntegration = true;
        }
    }

    /// <summary>Shared breakpoint/source-map service supplied by the hosting MainWindow.</summary>
    public DebugCodeIntegrationService? DebugIntegration
    {
        get => _debugIntegration;
        set
        {
            if (ReferenceEquals(_debugIntegration, value))
                return;
            if (_debugIntegration is not null)
            {
                _debugIntegration.BreakpointsChanged -= OnIntegrationBreakpointsChanged;
                _debugIntegration.CurrentStatementChanged -= OnIntegrationCurrentStatementChanged;
                _debugIntegration.DebuggerStateChanged -= OnIntegrationDebuggerStateChanged;
                _debugIntegration.DocumentMapChanged -= OnIntegrationDocumentMapChanged;
                _debugIntegration.NavigationRequested -= OnIntegrationNavigationRequested;
            }
            _debugIntegration = value;
            if (_debugIntegration is not null)
            {
                _debugIntegration.BreakpointsChanged += OnIntegrationBreakpointsChanged;
                _debugIntegration.CurrentStatementChanged += OnIntegrationCurrentStatementChanged;
                _debugIntegration.DebuggerStateChanged += OnIntegrationDebuggerStateChanged;
                _debugIntegration.DocumentMapChanged += OnIntegrationDocumentMapChanged;
                _debugIntegration.NavigationRequested += OnIntegrationNavigationRequested;
            }
            RefreshDebugState();
        }
    }

    /// <summary>The breakpoint settings dialog currently shown for this document, if any.</summary>
    public BreakpointSettingsDialog? ActiveBreakpointSettingsDialog => _activeBreakpointSettingsDialog;

    /// <summary>Cached debugger source map for the bound document, if computed.</summary>
    public DebugDocumentMap? CurrentDebugMap => _debugMap;

    /// <summary>Glyph markers currently pushed to the code viewer (debugger breakpoints/tracepoints).</summary>
    public IReadOnlyList<CodeGlyphMarker> DebugGlyphMarkers => _glyphMarkers;

    /// <summary>Bookmark glyph markers currently merged into the code viewer.</summary>
    public IReadOnlyList<CodeGlyphMarker> BookmarkGlyphMarkers => _bookmarkGlyphMarkers;

    /// <summary>The Go to Line dialog currently shown for this document, if any.</summary>
    public GoToLineDialog? ActiveGoToLineDialog => _activeGoToLineDialog;

    /// <summary>The Go to MD Token dialog currently shown for this document, if any.</summary>
    public GoToTokenDialog? ActiveGoToTokenDialog => _activeGoToTokenDialog;

    /// <summary>The Go to MD Table Row dialog currently shown for this document, if any.</summary>
    public GoToMetadataTableRowDialog? ActiveGoToMetadataTableRowDialog => _activeGoToTableRowDialog;

    /// <summary>Navigation task started when the last Go to MD Token dialog was accepted.</summary>
    public Task<bool>? LastGoToTokenTask => _lastGoToTokenTask;

    /// <summary>Navigation task started when the last Go to MD Table Row dialog was accepted.</summary>
    public Task<bool>? LastGoToTableRowTask => _lastGoToTableRowTask;

    /// <summary>The read-only code viewer hosted by this view.</summary>
    public CodeView Viewer => Code;

    /// <summary>The bottom-left zoom selector (editable ComboBox with 20..400 presets).</summary>
    public ComboBox ZoomSelector => ZoomBox;

    /// <summary>Optional URI launcher used by Search MSDN (tests inject a recorder).</summary>
    public Func<Uri, Task>? UriLauncher { get; set; }

    /// <summary>Mirrors <see cref="CodeView.HighlightCurrentLine"/> for host menu wiring.</summary>
    public bool HighlightCurrentLine
    {
        get => Code.HighlightCurrentLine;
        set => Code.HighlightCurrentLine = value;
    }

    /// <summary>Mirrors <see cref="CodeView.BraceMatchingEnabled"/> for host menu wiring.</summary>
    public bool BraceMatchingEnabled
    {
        get => Code.BraceMatchingEnabled;
        set => Code.BraceMatchingEnabled = value;
    }

    /// <summary>Mirrors <see cref="CodeView.WordWrap"/> and the document view model for host menu wiring.</summary>
    public bool WordWrap
    {
        get => Code.WordWrap;
        set
        {
            Code.WordWrap = value;
            if (_vm is not null)
                _vm.WordWrap = value;
        }
    }

    /// <summary>Toggles Word Wrap (View ▸ Word Wrap / Ctrl+E,Ctrl+W).</summary>
    public void ToggleWordWrap() => WordWrap = !WordWrap;

    /// <summary>Mirrors <see cref="CodeView.ZoomIn"/> for host View menu wiring.</summary>
    public void ZoomIn() => Code.ZoomIn();

    /// <summary>Mirrors <see cref="CodeView.ZoomOut"/> for host View menu wiring.</summary>
    public void ZoomOut() => Code.ZoomOut();

    /// <summary>Mirrors <see cref="CodeView.ResetZoom"/> for host View menu wiring.</summary>
    public void ResetZoom() => Code.ResetZoom();

    /// <summary>Moves the read-only caret to a 1-based line and optional column.</summary>
    public bool GoToLine(int line1Based, int? column1Based = null) => Code.GoToLine(line1Based, column1Based);

    private async void ShowInHex_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || Main is not { } main)
            return;
        AssemblyTreeNode? node = null;
        if (TryGetContextToken(out _, out var contextNode))
            node = contextNode;
        node ??= _vm.Node ?? _vm.Assembly.FindNodeByToken(_vm.EntityToken);
        if (node is not null)
            await main.ShowInHexEditorAsync(node);
    }

    /// <summary>Navigates a hex structure range to its metadata token or resource node.</summary>
    public async Task<bool> NavigateToStructureRangeAsync(HexStructureRange range)
    {
        var main = Main;
        var vm = _vm;
        if (main is null || vm is null || range is null)
            return false;
        if (range.Token is { } token)
            return await main.NavigateToTokenAsync(vm.Assembly, token);
        if (!string.IsNullOrEmpty(range.ResourceName))
            return await main.NavigateToResourceAsync(vm.Assembly, range.ResourceName!);
        return false;
    }

    /// <summary>Clamped variant used by integer-argument command paths (baseline parity).</summary>
    public bool GoToLineClamped(int line1Based, int? column1Based = null) => Code.GoToLineClamped(line1Based, column1Based);

    private async Task OpenHexGoToOffsetAsync()
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return;
        var dialog = new HexGoToDialog(_vm.Assembly, _vm.HexDocument?.Bytes, _vm.HexDocument, Hex.CaretOffset);
        var accepted = await dialog.ShowDialog<bool?>(TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException());
        if (!accepted.GetValueOrDefault() || !dialog.Accepted)
            return;
        if (dialog.ResultLength > 0)
            Hex.SelectRange(dialog.ResultOffset, dialog.ResultLength);
        else
            Hex.GoToOffset(dialog.ResultOffset);
        Hex.Focus();
        main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} (decimal {1})"), dialog.ResultOffset, dialog.ResultOffset);
    }

    private void FocusHexSearchBox()
    {
        if (_vm is not { IsHex: true })
            return;
        Dispatcher.UIThread.Post(() => {
            HexSearchBox.Focus();
            HexSearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private HexDataKind CurrentHexSearchDataKind => Main?.HexSearchDataKind ?? HexDataKind.Bytes;
    private bool CurrentHexSearchMatchCase => Main?.HexSearchMatchCase ?? false;
    private bool CurrentHexSearchBigEndian => Main?.HexSearchBigEndian ?? false;

    private bool ConfigureHexSearch(string query, bool incremental, out string? error)
    {
        var kind = CurrentHexSearchDataKind;
        bool matchCase = CurrentHexSearchMatchCase;
        bool bigEndian = CurrentHexSearchBigEndian;
        if (incremental)
            matchCase = query.Any(char.IsUpper);
        if (Hex.TrySetSearch(kind, query, matchCase, bigEndian, out error))
            return true;
        // Preserve the pre-existing incremental-search convenience where plain ASCII text
        // (e.g. "MZ") finds its UTF-8 bytes even when the Hex data kind is selected.
        if (incremental && kind == HexDataKind.Bytes && query.Length > 0 &&
            query.Any(c => !Uri.IsHexDigit(c) && !char.IsWhiteSpace(c) && c != '?'))
        {
            if (Hex.TrySetSearch(HexDataKind.Utf8String, query, matchCase, bigEndian, out error))
                return true;
        }
        return false;
    }

    private string FormatHexSearchResult(long offset)
    {
        int number = Hex.ActiveSearchMatchNumber;
        if (number <= 0)
        {
            var list = Hex.SearchMatchOffsets.ToList();
            number = list.IndexOf(offset) + 1;
        }
        return string.Format(Localization.T("{0}/{1} at 0x{2:X}"), number, Hex.SearchMatchCount, offset);
    }

    private void RunHexSearch(bool forward)
    {
        if (_vm is not { IsHex: true } || _vm.HexDocument is null)
            return;
        var query = HexSearchBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            Hex.ClearSearch();
            (Main)?.HexSearchStatus = string.Empty;
            return;
        }
        if (!ConfigureHexSearch(query, incremental: false, out var error))
        {
            (Main)?.HexSearchStatus = error ?? Localization.T("Invalid value");
            return;
        }
        var offset = Hex.FindNext(forward, wrap: true);
        if (offset < 0)
        {
            (Main)?.HexSearchStatus = Localization.T("No matches");
            return;
        }
        (Main)?.HexSearchStatus = FormatHexSearchResult(offset);
        Hex.Focus();
    }

    private void RunHexReplace(bool all)
    {
        if (_vm is not { IsHex: true } || _vm.HexDocument is null)
            return;
        var query = HexSearchBox.Text ?? string.Empty;
        var replace = HexReplaceBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            Hex.ClearSearch();
            (Main)?.HexSearchStatus = Localization.T("No pattern");
            return;
        }
        var kind = CurrentHexSearchDataKind;
        bool matchCase = CurrentHexSearchMatchCase;
        bool bigEndian = CurrentHexSearchBigEndian;
        if (all)
        {
            int count = Hex.ReplaceAll(kind, query, replace, matchCase, bigEndian, out var error);
            if (!string.IsNullOrEmpty(error))
            {
                (Main)?.HexSearchStatus = error;
                return;
            }
            (Main)?.HexSearchStatus = count == 0
                ? Localization.T("No matches")
                : string.Format(CultureInfo.CurrentCulture, "{0}: {1}", Localization.T("Replace all"), count);
            return;
        }
        long offset = Hex.ReplaceNext(kind, query, replace, matchCase, bigEndian, out bool replaced, out var replaceError);
        if (!string.IsNullOrEmpty(replaceError))
        {
            (Main)?.HexSearchStatus = replaceError;
            return;
        }
        if (offset < 0)
        {
            (Main)?.HexSearchStatus = Localization.T("No matches");
            return;
        }
        if (replaced)
        {
            int selectionIndex = Hex.HasSelection ? Hex.ActiveSearchMatchNumber : 0;
            (Main)?.HexSearchStatus = selectionIndex > 0
                ? FormatHexSearchResult(Hex.ActiveSearchOffset)
                : string.Format(CultureInfo.CurrentCulture, "{0}: 0x{1:X}", Localization.T("Replace next"), offset);
        }
        else
            (Main)?.HexSearchStatus = FormatHexSearchResult(offset);
    }

    private void HexToggleReplace_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main)
            main.ToggleHexSearchReplaceMode();
        if (Main?.HexSearchReplaceMode == true)
            FocusHexReplaceBox();
    }

    private void HexReplaceNext_Click(object? sender, RoutedEventArgs e) => RunHexReplace(all: false);
    private void HexReplaceAll_Click(object? sender, RoutedEventArgs e) => RunHexReplace(all: true);

    private void FocusHexReplaceBox()
    {
        if (_vm is not { IsHex: true })
            return;
        if (Main is { } main)
            main.HexSearchReplaceMode = true;
        Dispatcher.UIThread.Post(() => {
            HexReplaceBox.Focus();
            HexReplaceBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void HexReplaceBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RunHexReplace(all: e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            RunHexSearch(!e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Hex.Focus();
            e.Handled = true;
        }
    }

    private void OnHexSearchOptionsChanged()
    {
        if (_vm is not { IsHex: true } || _vm.HexDocument is null)
            return;
        if (!_hexSearchUiReady)
            return;
        var query = HexSearchBox.Text ?? string.Empty;
        if (query.Length == 0)
            return;
        if (_hexIncrementalActive)
        {
            OnHexSearchTextChanged();
            return;
        }
        if (ConfigureHexSearch(query, incremental: false, out var error))
            (Main)?.HexSearchStatus = Hex.SearchMatchCount == 0 ? Localization.T("No matches") : FormatHexSearchResult(Hex.ActiveSearchOffset >= 0 ? Hex.ActiveSearchOffset : Hex.SearchMatchOffsets.FirstOrDefault());
        else
            (Main)?.HexSearchStatus = error ?? Localization.T("Invalid value");
    }

    /// <summary>True while the hex incremental search overlay/box is active (Ctrl+I).</summary>
    public bool IsHexIncrementalSearchActive => _hexIncrementalActive;

    /// <summary>The active metadata table window opened from the hex view, if any.</summary>
    public HexMetadataTableWindow? ActiveHexMetadataTableWindow => _hexMetadataTableWindow;

    /// <summary>Starts hex incremental search from the current caret/selection (Ctrl+I).</summary>
    public void BeginHexIncrementalSearch()
    {
        if (_vm is not { IsHex: true })
            return;
        _hexIncrementalActive = true;
        _hexIncrementalSearchFound = false;
        _hexIncrementalOriginalAnchor = Hex.SelectionAnchorOffset;
        _hexIncrementalOriginalFocus = Hex.CaretOffset;
        _hexIncrementalOriginalHasSelection = Hex.HasSelection;
        _hexSuppressIncrementalText = true;
        try { HexSearchBox.Text = string.Empty; }
        finally { _hexSuppressIncrementalText = false; }
        Hex.ClearSearch();
        (Main)?.HexSearchStatus = Localization.T("Incremental search");
        FocusHexSearchBox();
    }

    /// <summary>Cancels incremental search and restores the pre-search selection/caret.</summary>
    public void CancelHexIncrementalSearch()
    {
        if (!_hexIncrementalActive)
            return;
        _hexIncrementalActive = false;
        _hexSuppressIncrementalText = true;
        try { HexSearchBox.Text = string.Empty; }
        finally { _hexSuppressIncrementalText = false; }
        Hex.ClearSearch();
        Hex.RestoreSelectionState(_hexIncrementalOriginalAnchor, _hexIncrementalOriginalFocus, _hexIncrementalOriginalHasSelection);
        (Main)?.HexSearchStatus = string.Empty;
        Hex.Focus();
    }

    /// <summary>Accepts the current incremental search match.</summary>
    public void CommitHexIncrementalSearch()
    {
        if (!_hexIncrementalActive)
            return;
        _hexIncrementalActive = false;
        (Main)?.HexSearchStatus = _hexIncrementalSearchFound
            ? string.Format(Localization.T("Incremental search: {0} match(es)"), Hex.SearchMatchCount)
            : Localization.T("No matches");
        Hex.Focus();
    }

    private void OnHexSearchTextChanged()
    {
        if (!_hexIncrementalActive || _hexSuppressIncrementalText || _vm is not { IsHex: true })
            return;
        var query = HexSearchBox.Text ?? string.Empty;
        if (query.Length == 0)
        {
            Hex.ClearSearch();
            Hex.RestoreSelectionState(_hexIncrementalOriginalAnchor, _hexIncrementalOriginalFocus, _hexIncrementalOriginalHasSelection);
            _hexIncrementalSearchFound = false;
            (Main)?.HexSearchStatus = Localization.T("Incremental search");
            return;
        }
        if (!ConfigureHexSearch(query, incremental: true, out var error))
        {
            _hexIncrementalSearchFound = false;
            (Main)?.HexSearchStatus = error ?? Localization.T("Invalid value");
            return;
        }
        long start = _hexIncrementalOriginalFocus;
        long offset = Hex.FindFrom(start, forward: true, wrap: true);
        if (offset < 0)
        {
            _hexIncrementalSearchFound = false;
            (Main)?.HexSearchStatus = Localization.T("No matches");
            return;
        }
        _hexIncrementalSearchFound = true;
        (Main)?.HexSearchStatus = FormatHexSearchResult(offset);
    }

    private void HexSearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_hexIncrementalActive)
            {
                CommitHexIncrementalSearch();
                e.Handled = true;
                return;
            }
            RunHexSearch(!e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            RunHexSearch(!e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_hexIncrementalActive)
            {
                CancelHexIncrementalSearch();
                e.Handled = true;
                return;
            }
            HexSearchBox.Text = string.Empty;
            Hex.ClearSearch();
            (Main)?.HexSearchStatus = string.Empty;
            Hex.Focus();
            e.Handled = true;
        }
        else if (HandleHexSearchShortcutKey(e))
            e.Handled = true;
    }

    private bool HandleHexSearchShortcutKey(KeyEventArgs e)
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return false;
        bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        if (alt && !ctrl)
        {
            switch (e.Key)
            {
                case Key.C: main.HexSearchMatchCase = !main.HexSearchMatchCase; return true;
                case Key.B: main.HexSearchBigEndian = !main.HexSearchBigEndian; return true;
                case Key.H: main.HexSearchDataKind = HexDataKind.Bytes; return true;
                case Key.U: main.HexSearchDataKind = HexDataKind.Utf16String; return true;
                case Key.D8: main.HexSearchDataKind = HexDataKind.Utf8String; return true;
                case Key.N: FocusHexSearchBox(); return true;
                case Key.P: FocusHexReplaceBox(); return true;
                case Key.R: if (!shift) RunHexReplace(all: false); else RunHexSearch(false); return true;
                case Key.A: if (!shift) RunHexReplace(all: true); return true;
            }
        }
        if (e.Key == Key.F3)
        {
            if (ctrl)
            {
                long offset = Hex.FindNextSelected(!shift);
                (Main)?.HexSearchStatus = offset < 0 ? Localization.T("No matches") : FormatHexSearchResult(offset);
            }
            else
                RunHexSearch(!shift);
            return true;
        }
        if (e.Key == Key.Escape)
        {
            Hex.ClearSearch();
            (Main)?.HexSearchStatus = string.Empty;
            Hex.Focus();
            return true;
        }
        return false;
    }

    private void HexSearchNext_Click(object? sender, RoutedEventArgs e) => RunHexSearch(true);
    private void HexSearchPrev_Click(object? sender, RoutedEventArgs e) => RunHexSearch(false);
    private void HexSearchClear_Click(object? sender, RoutedEventArgs e)
    {
        if (_hexIncrementalActive)
        {
            CancelHexIncrementalSearch();
            return;
        }
        HexSearchBox.Text = string.Empty;
        Hex.ClearSearch();
        if (_vm is not null)
            (Main)?.HexSearchStatus = string.Empty;
    }

    private async void ResourceSave_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main && _vm is not null)
            await main.SaveResourceDocumentAsync(_vm);
    }

    private void HexFind_Click(object? sender, RoutedEventArgs e) => FocusHexSearchBox();
    private void HexIncrementalSearch_Click(object? sender, RoutedEventArgs e) => BeginHexIncrementalSearch();

    private void HexSave_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main && _vm is { IsHex: true })
            _ = main.SaveHexDocumentAsync(_vm);
    }

    private void HexUndo_Click(object? sender, RoutedEventArgs e) => Hex.UndoEdit();
    private void HexRedo_Click(object? sender, RoutedEventArgs e) => Hex.RedoEdit();
    private void HexToggleInsert_Click(object? sender, RoutedEventArgs e)
    {
        Hex.InsertMode = !Hex.InsertMode;
        if (_vm is not null)
            (Main)?.HexInsertMode = Hex.InsertMode;
    }

    private void HexClear_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true })
            return;
        bool cleared = Hex.ClearData();
        if (Main is { } main)
            main.StatusMessage = cleared ? Hex.LastCommandStatus ?? Localization.T("Cleared bytes") : Localization.T("Could not clear byte(s).");
    }

    private async void HexFillSelection_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return;
        if (!Hex.HasSelection)
        {
            main.StatusMessage = Localization.T("Select a byte range to fill.");
            return;
        }
        var input = await main.Dialogs.PromptAsync(Localization.T("Fill Selection"), Localization.T("Fill value (hex 0xNN or decimal 0-255):"), "0x00", "0x00");
        if (string.IsNullOrWhiteSpace(input))
            return;
        input = input.Trim();
        byte value;
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
            : byte.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        if (!ok)
        {
            main.StatusMessage = string.Format(Localization.T("Invalid fill value: {0}"), input);
            return;
        }
        Hex.FillSelection(value);
        main.StatusMessage = string.Format(Localization.T("Filled {0} byte(s) with 0x{1:X2}"), Hex.SelectionLength, value);
    }

    private void HexSortMetadataTable_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Main?.SortMetadataTable();
    }

    private void HexShowOnly_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.ShowOnlySelectedBytes();
    }

    private void HexShowAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.ShowAllBytes();
    }

    private void HexSelectFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.SelectFile();
    }

    private void HexSelectNestedFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.SelectNestedFile();
    }

    private void HexSelectStructure_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.SelectStructure();
    }

    private void HexGoToCodeOrStructure_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            _ = NavigateHexCodeOrStructureAsync();
    }

    private void HexFollowReference_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.FollowFieldValueReference();
    }

    private async void HexSaveSelection_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return;
        SyncHexSelectionSnapshot();
        if (Hex.HasSelection)
            await main.SaveHexSelectionAsync(_vm);
        else
            main.StatusMessage = Localization.T("Select bytes to save.");
    }

    private async void HexLocalSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var dialog = new HexLocalSettingsDialog(Hex.GetLocalSettings());
        bool accepted = await dialog.ShowDialog<bool?>(owner) == true && dialog.Accepted;
        if (accepted && dialog.Result is { } settings)
        {
            long maxEnd = Math.Max(0, Hex.ByteLength - 1);
            settings.StartPosition = Math.Min(settings.StartPosition, maxEnd);
            settings.EndPosition = Math.Clamp(settings.EndPosition, settings.StartPosition, maxEnd);
            Hex.ApplyLocalSettings(settings);
            if (Main is { } main)
                main.StatusMessage = Localization.T("Applied local hex editor settings");
        }
    }

    private async Task OpenHexGoToMetadataAsync()
    {
        if (_vm is not { IsHex: true } || Main is not { } main || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        if (_vm.HexDocument is null)
            return;
        var map = _vm.StructureMap ?? HexStructureMap.TryBuild(_vm.Assembly, _vm.HexDocument.Bytes);
        _vm.StructureMap = map;
        var dialog = new HexGoToMetadataDialog(_vm.HexDocument, map, _vm.Assembly, Hex.CaretOffset);
        bool accepted = await dialog.ShowDialog<bool?>(owner) == true && dialog.Accepted;
        if (!accepted)
            return;
        if (dialog.ResultLength > 0)
            Hex.SelectRange(dialog.ResultOffset, dialog.ResultLength);
        else
            Hex.GoToOffset(dialog.ResultOffset);
        Hex.Focus();
        main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} — {1}"), dialog.ResultOffset, dialog.ModeName);
    }

    private async Task OpenHexSelectAsync()
    {
        if (_vm is not { IsHex: true } || Main is not { } main || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        if (_vm.HexDocument is null)
            return;
        var dialog = new HexSelectDialog(_vm.HexDocument, Hex.CaretOffset, Hex.HasSelection ? Hex.SelectionStartOffset : Hex.CaretOffset);
        bool accepted = await dialog.ShowDialog<bool?>(owner) == true && dialog.Accepted;
        if (!accepted)
            return;
        Hex.SelectRange(dialog.ResultOffset, dialog.ResultLength);
        Hex.Focus();
        main.StatusMessage = string.Format(Localization.T("Selected 0x{0:X}..0x{1:X} ({2} bytes)"), dialog.ResultOffset, dialog.ResultOffset + dialog.ResultLength - 1, dialog.ResultLength);
    }

    private async void HexOpenMetadataTable_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || _vm.HexDocument is null)
            return;
        if (_hexMetadataTableWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var doc = _vm.HexDocument;
        var win = new HexMetadataTableWindow(doc);
        win.View.GoToOffsetRequested += (_, range) =>
        {
            if (_vm is not { IsHex: true })
                return;
            if (Hex.IsFiltered && (range.Offset < Hex.FilterStartOffset || range.Offset + range.Length > Hex.FilterEndOffset))
                Hex.ShowAllBytes();
            Hex.SelectRange(range.Offset, range.Length);
            Hex.GoToOffset(range.Offset);
            Hex.Focus();
        };
        if (Main is { } main)
            win.View.PromptAsync = (title, label, def) => main.Dialogs.PromptAsync(title, label, def ?? "", def);
        win.Closed += (_, _) => { if (ReferenceEquals(_hexMetadataTableWindow, win)) _hexMetadataTableWindow = null; };
        _hexMetadataTableWindow = win;
        win.Show();
        win.View.PromptAsync ??= async (title, label, def) => await Task.FromResult<string?>(null);
    }

    private async void HexRefresh_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true })
            return;
        if (Main is { } main)
            await main.RefreshHexDocumentAsync(_vm);
        Hex.StructureMap = _vm.StructureMap;
        Hex.RefreshView(reloadFromFile: Main is null);
    }

    private bool ExecuteHexCommand(HexCommand command)
    {
        if (_vm is not { IsHex: true })
            return false;
        switch (command)
        {
            case HexCommand.GoToPosition:
                _ = OpenHexGoToOffsetAsync();
                return true;
            case HexCommand.GoToMetadata:
                _ = OpenHexGoToMetadataAsync();
                return true;
            case HexCommand.GoToCodeOrStructure:
                _ = NavigateHexCodeOrStructureAsync();
                return true;
            case HexCommand.FollowFieldValueReference:
                Hex.FollowFieldValueReference();
                return true;
            case HexCommand.SaveSelection:
                SyncHexSelectionSnapshot();
                _ = Main?.SaveHexSelectionAsync(_vm);
                return true;
            case HexCommand.Select:
                _ = OpenHexSelectAsync();
                return true;
            case HexCommand.SelectFile:
                Hex.SelectFile();
                return true;
            case HexCommand.SelectNestedFile:
                Hex.SelectNestedFile();
                return true;
            case HexCommand.SelectStructure:
                Hex.SelectStructure();
                return true;
            case HexCommand.IncrementalSearchForward:
                BeginHexIncrementalSearch();
                return true;
            case HexCommand.EditLocalSettings:
                HexLocalSettings_Click(this, new RoutedEventArgs());
                return true;
            case HexCommand.Refresh:
                HexRefresh_Click(this, new RoutedEventArgs());
                return true;
            case HexCommand.ShowOnlySelectedBytes:
                Hex.ShowOnlySelectedBytes();
                return true;
            case HexCommand.ShowAllBytes:
                Hex.ShowAllBytes();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Navigates from the hex caret to the referenced code token or structure (F12).</summary>
    public async Task<bool> NavigateHexCodeOrStructureAsync()
    {
        var vm = _vm;
        if (vm is not { IsHex: true } || vm.HexDocument is null)
            return false;
        var main = Main;
        var map = vm.StructureMap ??= HexStructureMap.TryBuild(vm.Assembly, vm.HexDocument.Bytes);
        Hex.StructureMap = map;
        long caret = Hex.CaretOffset;
        var bytes = vm.HexDocument.Bytes;
        if (map.TryResolveReference(bytes, caret, out var reference))
        {
            if (reference.Token is { } token && main is not null)
            {
                if (await main.NavigateToTokenAsync(vm.Assembly, token))
                {
                    main.StatusMessage = string.Format(Localization.T("Navigated to token 0x{0:X8} ({1})"), token, reference.Description);
                    return true;
                }
            }
            if (!string.IsNullOrEmpty(reference.ResourceName) && main is not null)
            {
                if (await main.NavigateToResourceAsync(vm.Assembly, reference.ResourceName!))
                    return true;
            }
            if (reference.TargetOffset >= 0 && reference.TargetOffset < vm.HexDocument.Length)
            {
                if (Hex.IsFiltered && (reference.TargetOffset < Hex.FilterStartOffset || reference.TargetOffset >= Hex.FilterEndOffset))
                    Hex.ShowAllBytes();
                Hex.GoToOffset(reference.TargetOffset);
                if (main is not null)
                    main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} — {1}"), reference.TargetOffset, reference.Description);
                return true;
            }
        }
        var range = map.Find(caret);
        if (range is not null && range.HasNavigationTarget)
            return await NavigateToStructureRangeAsync(range);
        if (range?.ReferenceOffset is { } refOffset && refOffset >= 0 && refOffset < vm.HexDocument.Length)
        {
            Hex.GoToOffset(refOffset);
            if (main is not null)
                main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} — {1}"), refOffset, range.Description);
            return true;
        }
        return Hex.GoToCodeOrStructure();
    }

    private void OnHexWatchedDocumentChanged(object? sender, EventArgs e)
    {
        if (_vm is not { IsHex: true } || _vm.HexDocument is not { } doc || !ReferenceEquals(sender, doc))
            return;
        if (doc.Length == _hexStructureLength)
            return;
        _hexStructureLength = doc.Length;
        var map = HexStructureMap.TryBuild(_vm.Assembly, doc.Bytes);
        _vm.StructureMap = map;
        Hex.StructureMap = map;
    }

    private void SyncHexSelectionSnapshot()
    {
        if (_vm is not { IsHex: true })
            return;
        _vm.HexSelectionBytes = Hex.HasSelection ? Hex.GetSelectedBytes() : null;
        _vm.HexSelectionStart = Hex.HasSelection ? Hex.SelectionStartOffset : Hex.CaretOffset;
        _vm.HexSelectionEnd = Hex.HasSelection ? Hex.SelectionEndOffset : Hex.CaretOffset;
    }

    private void BuildHexDynamicMenus()
    {
        HexBytesPerLineMenu.Items.Clear();
        foreach (var (bytes, text) in HexFormatCatalog.BytesPerLineChoices)
        {
            int value = bytes;
            var item = new MenuItem
            {
                Header = text,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = Hex.BytesPerRow == value,
                Tag = value,
            };
            item.Click += (_, _) =>
            {
                Hex.BytesPerRow = value;
                if (Main is { } main)
                    main.HexBytesPerRow = value;
                Hex.Focus();
            };
            HexBytesPerLineMenu.Items.Add(item);
        }
        HexValueFormatMenu.Items.Clear();
        foreach (var info in HexFormatCatalog.ValueFormatList)
        {
            var format = info.Format;
            var item = new MenuItem
            {
                Header = info.Text,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = Hex.ValueFormat == format,
                Tag = format,
            };
            item.Click += (_, _) =>
            {
                Hex.ValueFormat = format;
                if (Main is { } main)
                    main.HexValueFormat = format;
                Hex.Focus();
            };
            HexValueFormatMenu.Items.Add(item);
        }
    }

    /// <summary>Updates enabled/checked/visible state for the hex context menu when it opens.</summary>
    public void UpdateHexContextMenuState()
    {
        if (_vm is not { IsHex: true })
            return;
        bool hasSelection = Hex.HasSelection;
        bool editable = Hex.IsEditable && _vm.HexDocument is { IsReadOnly: false };
        if (Hex.StructureMap is null && _vm.StructureMapIfBuilt is { } builtMap)
            Hex.StructureMap = builtMap;
        else if (Hex.StructureMap is null && editable)
            Hex.StructureMap = _vm.StructureMap;
        HexSaveSelectionItem.IsEnabled = hasSelection;
        HexShowOnlyItem.IsVisible = hasSelection;
        HexShowAllItem.IsVisible = Hex.IsFiltered;
        HexShowOnlyItem.IsEnabled = hasSelection;
        HexClearItem.IsEnabled = editable;
        HexClearItem.Header = hasSelection ? Localization.T("Clear Selected Bytes") : Localization.T("Clear Byte");
        HexFillSelectionItem.IsEnabled = editable && hasSelection;
        HexCopySpecialMenu.IsEnabled = hasSelection;
        HexPasteItem.IsVisible = editable;
        HexPasteSpecialMenu.IsVisible = editable;
        HexSelectSpecialItem.IsEnabled = true;
        HexRefreshItem.IsEnabled = Hex.ByteLength > 0;
        foreach (var item in HexBytesPerLineMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag is int bytes && Hex.BytesPerRow == bytes;
        foreach (var item in HexValueFormatMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag is HexValueFormat format && Hex.ValueFormat == format;
        HexEditFieldItem.Items.Clear();
        var field = Hex.StructureMap?.FindEditableField(Hex.CaretOffset);
        HexEditFieldItem.IsVisible = editable && field is not null;
        if (field is not null && editable && _vm.HexDocument is { } hexDoc)
        {
            var bytes = hexDoc.Bytes;
            for (int i = 0; i < field.Options.Count; i++)
            {
                int index = i;
                var option = field.Options[i];
                var item = new MenuItem
                {
                    Header = option.Name,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = field.IsChecked(bytes, i),
                };
                item.Click += (_, _) =>
                {
                    var current = Hex.StructureMap?.FindEditableField(Hex.CaretOffset) ?? field;
                    if (current.TryToggle(hexDoc.Bytes, index, out var newData))
                    {
                        hexDoc.ReplaceBytes(current.Start, newData.Length, newData);
                        if (Main is { } main)
                            main.StatusMessage = string.Format(Localization.T("Toggled {0}.{1}"), current.Name, option.Name);
                    }
                    Hex.Focus();
                };
                HexEditFieldItem.Items.Add(item);
            }
        }
        SyncHexSelectionSnapshot();
    }

    private async void HexGoToToken_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return;
        var tokenText = await main.Dialogs.PromptAsync(Localization.T("Go to Metadata Token"), Localization.T("Token (decimal or 0x hex):"), "0x", "0x");
        if (string.IsNullOrWhiteSpace(tokenText))
            return;
        tokenText = tokenText.Trim();
        bool parsed = tokenText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(tokenText[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint token)
            : uint.TryParse(tokenText, NumberStyles.Integer, CultureInfo.InvariantCulture, out token);
        if (!parsed)
        {
            main.StatusMessage = string.Format(Localization.T("Invalid token: {0}"), tokenText);
            return;
        }
        if (_vm.HexDocument is null || !HexAddressing.TryTokenToFileOffset(_vm.HexDocument.Bytes, token, out long offset, out var desc))
        {
            main.StatusMessage = string.Format(Localization.T("Token 0x{0:X8} could not be mapped into this file."), token);
            return;
        }
        Hex.GoToOffset(offset);
        main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} — {1}"), offset, desc);
    }

    private async void HexGoToTableRow_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true } || Main is not { } main)
            return;
        var input = await main.Dialogs.PromptAsync(Localization.T("Go to Metadata Table Row"), Localization.T("Table row (e.g. TypeDef 6 or 0x02000006):"), "TypeDef 1", "TypeDef 1");
        if (string.IsNullOrWhiteSpace(input))
            return;
        if (_vm.HexDocument is null || !HexAddressing.TryTableRowToFileOffset(_vm.HexDocument.Bytes, input, out long offset, out var desc))
        {
            main.StatusMessage = string.Format(Localization.T("Metadata row '{0}' could not be mapped into this file."), input);
            return;
        }
        Hex.GoToOffset(offset);
        main.StatusMessage = string.Format(Localization.T("Hex offset 0x{0:X} — {1}"), offset, desc);
    }

    private async void HexCopyCSharp_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.CSharpByteArray);
    private async void HexCopyVb_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.VbByteArray);
    private async void HexCopyOffset_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.Offset);
    private async void HexCopyRva_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.Rva);
    private async void HexCopyFileOffset_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.FileOffset);
    private async void HexCopyAbsoluteFileOffset_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.AbsoluteFileOffset);
    private async void HexCopyText_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.Text);
    private async void HexCopyValue_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.Value);
    private async void HexCopyUtf8_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.Utf8String);
    private async void HexCopyUnicode_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UnicodeString);
    private async void HexCopySpecial_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.CopySpecial);
    private async void HexCopyUInt16_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt16);
    private async void HexCopyUInt16BE_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt16BigEndian);
    private async void HexCopyUInt32_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt32);
    private async void HexCopyUInt32BE_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt32BigEndian);
    private async void HexCopyUInt64_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt64);
    private async void HexCopyUInt64BE_Click(object? sender, RoutedEventArgs e) => await Hex.CopySelectionAsync(HexCopyFormat.UInt64BigEndian);

    private async void HexPaste_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            await Hex.PasteFromClipboardAsync(Hex.InsertMode, HexPasteFormat.Auto);
    }

    private async void HexPasteSpecial_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsHex: true })
            return;
        var format = ((sender as MenuItem)?.CommandParameter as string ?? (sender as MenuItem)?.Tag as string) switch
        {
            "Utf8" => HexPasteFormat.Utf8,
            "Unicode" => HexPasteFormat.Unicode,
            "HexBytes" => HexPasteFormat.HexBytes,
            "CSharpArray" => HexPasteFormat.CSharpArray,
            "VbArray" => HexPasteFormat.VbArray,
            "Utf8WithLength" => HexPasteFormat.Utf8WithLength,
            "UnicodeWithLength" => HexPasteFormat.UnicodeWithLength,
            "MetadataBlob" => HexPasteFormat.MetadataBlob,
            _ => HexPasteFormat.Auto,
        };
        await Hex.PasteFromClipboardAsync(Hex.InsertMode, format);
    }

    private async void HexGoToOffset_Click(object? sender, RoutedEventArgs e) => await OpenHexGoToOffsetAsync();
    private async void HexGoToMetadata_Click(object? sender, RoutedEventArgs e) => await OpenHexGoToMetadataAsync();
    private async void HexSelectSpecial_Click(object? sender, RoutedEventArgs e) => await OpenHexSelectAsync();

    private async void HexCopyHex_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            await Hex.CopySelectedHexBytesAsync();
    }

    private async void HexCopyAscii_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            await Hex.CopySelectedAsciiAsync();
    }

    private async void HexCopyCStyle_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            await Hex.CopySelectedCStyleBytesAsync();
    }

    private void HexSelectAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsHex: true })
            Hex.SelectAll();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            if (!_vm.IsHex && !_vm.IsEditableIl)
                _vm.ScrollOffset = Code.VerticalOffset;
            _vm.ActiveMatchChanged -= OnActiveMatchChanged;
            _vm.CaretNavigationRequested -= OnCaretNavigationRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.FindFocusRequested -= OnFindFocusRequested;
        }
        if (_activeGoToLineDialog is { IsVisible: true } openGoToLine)
            openGoToLine.Close();
        if (_activeGoToTokenDialog is { IsVisible: true } openGoToToken)
            openGoToToken.Close();
        if (_activeGoToTableRowDialog is { IsVisible: true } openGoToTableRow)
            openGoToTableRow.Close();
        if (_hexMetadataTableWindow is { IsVisible: true } openMetadataTable)
            openMetadataTable.Close();
        _hexMetadataTableWindow = null;
        _hexIncrementalActive = false;
        if (_hexWatchedDocument is not null)
        {
            _hexWatchedDocument.Changed -= OnHexWatchedDocumentChanged;
            _hexWatchedDocument = null;
        }
        _vm = DataContext as CodeDocumentViewModel;
        if (_vm is { IsHex: true })
        {
            // Hex documents do not use the text viewer, debug mapping or bookmark glyphs.
            Code.GlyphMarkers = null;
            Code.CurrentStatementLine = null;
            var vm = _vm;
            Hex.StructureMap = vm.StructureMapIfBuilt;
            HexStructureMap EnsureStructureMap()
            {
                var built = vm.StructureMap!;
                Hex.StructureMap = built;
                return built;
            }
            if (vm.HexDocument is { } watched)
            {
                _hexWatchedDocument = watched;
                _hexStructureLength = watched.Length;
                watched.Changed += OnHexWatchedDocumentChanged;
            }
            Hex.StructureTooltipProvider = offset => {
                var range = EnsureStructureMap().Find(offset);
                if (range is null)
                    return null;
                return range.HasNavigationTarget
                    ? range.Description + "\n" + Localization.T("Double-click or Ctrl+click to open")
                    : range.Description;
            };
            Hex.StructureReferenceResolver = offset => EnsureStructureMap().Find(offset)?.ReferenceOffset;
            Hex.StructureNavigationHandler = offset => {
                var range = EnsureStructureMap().Find(offset);
                if (range is null || !range.HasNavigationTarget)
                    return false;
                _ = NavigateToStructureRangeAsync(range);
                return true;
            };
            if (_vm.PendingHexOffset is { } pendingOffset)
            {
                _vm.PendingHexOffset = null;
                Dispatcher.UIThread.Post(() => {
                    if (ReferenceEquals(_vm, vm))
                        Hex.GoToOffset(pendingOffset);
                }, DispatcherPriority.Background);
            }
            Hex.Focus();
            return;
        }
        Code.ResetForNewDocument();
        _debugMap = null;
        _glyphMarkers = Array.Empty<CodeGlyphMarker>();
        _bookmarkGlyphMarkers = Array.Empty<CodeGlyphMarker>();
        _currentStatementDisplayLine = null;
        Code.GlyphMarkers = null;
        Code.CurrentStatementLine = null;
        Editable.GlyphMarkers = Array.Empty<CodeGlyphMarker>();
        Editable.CurrentStatementLine = null;
        if (_vm is not null)
        {
            _vm.ActiveMatchChanged += OnActiveMatchChanged;
            _vm.CaretNavigationRequested += OnCaretNavigationRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.FindFocusRequested += OnFindFocusRequested;
            if (_vm.IsIncrementalSearchActive)
                FocusIncrementalBox();
            else if (_vm.IsFindVisible)
                FocusFindBox();
        }
        ResolveDebugIntegrationFromWindow();
        ResolveBookmarkPanelFromWindow();
        ResolveViewerSettingsFromWindow();
        RefreshDebugState();
        PushGlyphMarkers(_vm);
        UpdateContextMenuState();
        UpdateZoomBoxText();
        RefreshSemanticTokens();
        if (_vm is not null)
        {
            if (_vm.ConsumePendingCaret() is { } pending)
            {
                Code.SetCaret(pending.Line - 1, pending.Column - 1);
                Code.ScrollToLine(pending.Line - 1, center: true);
            }
            else if (!_vm.IsEditableIl)
            {
                Code.SetCaret(Math.Max(0, _vm.CaretLine - 1), Math.Max(0, _vm.CaretColumn - 1));
                Code.RestoreVerticalOffset(_vm.ScrollOffset);
            }
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (_vm.IsHex)
        {
            bool hexCtrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool hexShift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            bool hexAlt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
            // Let the hex search controls handle their own editing keys, but keep F3/Alt shortcuts working.
            bool searchControlFocused = HexSearchBox.IsFocused || HexSearchBox.IsKeyboardFocusWithin ||
                HexReplaceBox.IsFocused || HexReplaceBox.IsKeyboardFocusWithin ||
                HexMatchCaseCheck.IsFocused || HexBigEndianCheck.IsFocused || HexDataKindCombo.IsFocused;
            if (searchControlFocused)
            {
                if (e.Key == Key.F3 && !hexAlt)
                {
                    if (hexCtrl)
                    {
                        long offset = Hex.FindNextSelected(!hexShift);
                        (Main)?.HexSearchStatus = offset < 0 ? Localization.T("No matches") : FormatHexSearchResult(offset);
                    }
                    else
                        RunHexSearch(!hexShift);
                    e.Handled = true;
                }
                else if (hexAlt && HandleHexSearchShortcutKey(e))
                    e.Handled = true;
                return;
            }
            if (Hex.IsWaitingForChord)
            {
                if (Hex.HandleCommandKey(e))
                    e.Handled = true;
                return;
            }
            if (hexCtrl && !hexShift && !hexAlt && e.Key == Key.F)
            {
                FocusHexSearchBox();
                e.Handled = true;
                return;
            }
            if (hexCtrl && !hexShift && !hexAlt && e.Key == Key.H)
            {
                FocusHexReplaceBox();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F3 && hexCtrl)
            {
                long offset = Hex.FindNextSelected(!hexShift);
                (Main)?.HexSearchStatus = offset < 0 ? Localization.T("No matches") : FormatHexSearchResult(offset);
                e.Handled = true;
                return;
            }
            if (hexCtrl && hexShift && e.Key == Key.T)
            {
                Main?.SortMetadataTable();
                e.Handled = true;
                return;
            }
            if (hexCtrl && !hexShift && !hexAlt && e.Key == Key.S)
            {
                _ = Main?.SaveHexDocumentAsync(_vm);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F3)
            {
                RunHexSearch(!hexShift);
                e.Handled = true;
                return;
            }
            if (Hex.HandleCommandKey(e))
            {
                e.Handled = true;
                return;
            }
            return;
        }
        // Ctrl+E, Ctrl+W chord (baseline WordWrap toggle).
        if (!_vm.IsEditableIl) {
            if (!_waitingForWordWrapChord && e.KeyModifiers == KeyModifiers.Control && e.Key == Key.E) {
                _waitingForWordWrapChord = true;
                e.Handled = true;
                return;
            }
            if (_waitingForWordWrapChord) {
                bool validMods = e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.None;
                _waitingForWordWrapChord = false;
                if (validMods && e.Key == Key.W) {
                    ToggleWordWrap();
                    e.Handled = true;
                    return;
                }
            }
        }

        bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        if (ctrl && !shift && !alt && e.Key == Key.F10)
        {
            _ = RunToCursorAtContextLineAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.G)
        {
            if (!_vm.IsEditableIl)
            {
                OpenGoToLineDialog();
                e.Handled = true;
            }
            return;
        }
        if (_vm.IsEditableIl)
            return;
        if (!IsTextInputFocused() && HandleReferenceNavigationKey(e, ref ctrl, ref shift, ref alt))
            return;

        // Viewer text-edit undo/redo (Replace/Revert). Host metadata-undo shortcuts may intercept
        // Ctrl+Z before this handler when a metadata undo is available; lead wiring should route
        // viewer undo first when the code viewer is focused.
        if (ctrl && !alt && !shift && e.Key == Key.Z)
        {
            if (_vm.UndoTextEdit())
            {
                e.Handled = true;
                return;
            }
        }
        if (ctrl && !alt && (e.Key == Key.Y || (shift && e.Key == Key.Z)))
        {
            if (_vm.RedoTextEdit())
            {
                e.Handled = true;
                return;
            }
        }

        // Find / Replace / Incremental shortcuts.
        if (ctrl && !alt && !shift && e.Key == Key.F)
        {
            OpenFind();
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && !shift && e.Key == Key.H)
        {
            OpenReplace();
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && e.Key == Key.I)
        {
            if (shift)
                OpenIncrementalSearchBackward();
            else
                OpenIncrementalSearch();
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && e.Key == Key.F3)
        {
            string? query = Code.SelectedText;
            if (string.IsNullOrWhiteSpace(query))
                query = Code.WordAtCaret;
            int? selStartLine = null, selStartColumn = null, selEndLine = null, selEndColumn = null;
            if (Code.TryGetSelectionRange(out int sl, out int sc, out int el, out int ec))
            {
                selStartLine = sl + 1;
                selStartColumn = sc + 1;
                selEndLine = el + 1;
                selEndColumn = ec + 1;
            }
            bool moved = _vm.FindNextSelected(query, forward: !shift, selStartLine, selStartColumn, selEndLine, selEndColumn);
            if (!moved && Main is { } main && !string.IsNullOrWhiteSpace(query))
                main.StatusMessage = string.Format(Localization.T("No occurrence of '{0}' found."), query.Trim());
            e.Handled = true;
            return;
        }

        // Find bar Alt shortcuts (Alt+N/P/C/W/E/R/A/F) and Esc.
        if (alt && !ctrl && _vm.IsFindVisible && !_vm.IsIncrementalSearchActive)
        {
            switch (e.Key)
            {
                case Key.N:
                    FocusFindBox();
                    e.Handled = true;
                    return;
                case Key.P:
                    if (_vm.IsReplaceMode) {
                        FocusReplaceBox();
                        e.Handled = true;
                    }
                    return;
                case Key.C:
                    _vm.FindMatchCase = !_vm.FindMatchCase;
                    e.Handled = true;
                    return;
                case Key.W:
                    _vm.FindWholeWord = !_vm.FindWholeWord;
                    e.Handled = true;
                    return;
                case Key.E:
                    _vm.FindUseRegex = !_vm.FindUseRegex;
                    e.Handled = true;
                    return;
                case Key.R:
                    if (_vm.IsReplaceMode) {
                        _vm.ReplaceNext();
                        e.Handled = true;
                    }
                    return;
                case Key.A:
                    if (_vm.IsReplaceMode) {
                        _vm.ReplaceAll();
                        e.Handled = true;
                    }
                    return;
                case Key.F:
                    _vm.FindNext();
                    e.Handled = true;
                    return;
            }
        }
        if (ctrl && !alt && e.Key == Key.F && shift)
            return; // handled above with !shift; nothing else
        if (ctrl && !shift && !alt && e.Key == Key.OemCloseBrackets)
        {
            Code.JumpToMatchingBrace();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.OemCloseBrackets)
        {
            Code.SelectToMatchingBrace();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.S)
            return;
        if (ctrl && !shift && !alt && e.Key == Key.OemPlus || ctrl && !shift && !alt && e.Key == Key.Add)
        {
            Code.ZoomIn();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && (e.Key == Key.OemMinus || e.Key == Key.Subtract))
        {
            Code.ZoomOut();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && (e.Key == Key.D0 || e.Key == Key.NumPad0))
        {
            Code.ResetZoom();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && (e.Key == Key.OemPeriod))
        {
            Code.ZoomIn();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && (e.Key == Key.OemComma))
        {
            Code.ZoomOut();
            e.Handled = true;
            return;
        }
        if (!ctrl && !alt && !shift && e.Key == Key.F3)
        {
            if (_vm.IsIncrementalSearchActive) {
                _vm.AcceptIncrementalSearch(forward: true);
                Code.Focus();
            }
            else {
                _vm.FindNext();
            }
            e.Handled = true;
            return;
        }
        if (!ctrl && !alt && shift && e.Key == Key.F3)
        {
            if (_vm.IsIncrementalSearchActive) {
                _vm.AcceptIncrementalSearch(forward: false);
                Code.Focus();
            }
            else {
                _vm.FindPrevious();
            }
            e.Handled = true;
            return;
        }
        if (!ctrl && !alt && !shift && e.Key == Key.Escape)
        {
            if (_vm.IsIncrementalSearchActive) {
                _vm.CancelIncrementalSearch(restoreCaret: true);
                Code.Focus();
                e.Handled = true;
                return;
            }
            if (_vm.IsFindVisible) {
                _vm.CloseFind();
                Code.Focus();
                e.Handled = true;
                return;
            }
        }
    }

    private void OnCodePointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is { IsIncrementalSearchActive: true } && !_vm.IsEditableIl) {
            _vm.CancelIncrementalSearch(restoreCaret: true);
            e.Handled = true;
        }
    }

    private bool IsTextInputFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        return focused is TextBox or ComboBox;
    }

    private bool HandleReferenceNavigationKey(KeyEventArgs e, ref bool ctrl, ref bool shift, ref bool alt)
    {
        var vm = _vm;
        var main = Main;
        if (vm is null)
            return false;
        // F12 / Ctrl+F12: follow definition (current tab / new tab).
        if (!alt && !shift && e.Key == Key.F12)
        {
            e.Handled = true;
            if (main is not null)
                _ = main.NavigateToSymbolAsync(vm, Math.Max(0, Code.CaretLine - 1), Math.Max(0, Code.CaretColumn - 1), newTab: ctrl);
            return true;
        }
        // Enter / Ctrl+Enter: follow reference at caret.
        if (!alt && !shift && e.Key == Key.Enter)
        {
            e.Handled = true;
            if (main is not null)
                _ = main.NavigateToSymbolAsync(vm, Math.Max(0, Code.CaretLine - 1), Math.Max(0, Code.CaretColumn - 1), newTab: ctrl);
            return true;
        }
        // Tab / Shift+Tab (and Ctrl+Shift+Down/Up): next/previous reference in document.
        if (e.Key == Key.Tab && !ctrl && !alt)
        {
            if (MoveToReference(next: !shift))
                e.Handled = true;
            return e.Handled;
        }
        if (ctrl && shift && !alt && (e.Key == Key.Down || e.Key == Key.Up))
        {
            if (MoveToReference(next: e.Key == Key.Down))
                e.Handled = true;
            return e.Handled;
        }
        // Alt+Up / Alt+Down: previous/next definition.
        if (alt && !ctrl && !shift && (e.Key == Key.Down || e.Key == Key.Up))
        {
            if (MoveToDefinition(next: e.Key == Key.Down))
                e.Handled = true;
            return e.Handled;
        }
        return false;
    }

    private bool MoveToReference(bool next)
    {
        var vm = _vm;
        if (vm is null)
            return false;
        var contextNode = vm.Node ?? (vm.EntityToken != 0 ? vm.Assembly.FindNodeByToken(vm.EntityToken) : null);
        int line = Math.Max(0, Code.CaretLine - 1);
        int col = Math.Max(0, Code.CaretColumn - 1);
        var occurrences = _symbolNavigator.FindReferenceOccurrences(vm.Assembly, contextNode, vm.Text, line, col, GetOtherAssemblies());
        if (occurrences.Count == 0)
            return false;
        int current = -1;
        for (int i = 0; i < occurrences.Count; i++)
        {
            if (occurrences[i].Line == line && occurrences[i].Column == col)
            {
                current = i;
                break;
            }
        }
        int target;
        if (current >= 0)
            target = (current + (next ? 1 : -1) + occurrences.Count) % occurrences.Count;
        else if (next)
        {
            target = 0;
            for (int i = 0; i < occurrences.Count; i++)
            {
                if (occurrences[i].Line > line || occurrences[i].Line == line && occurrences[i].Column > col)
                {
                    target = i;
                    break;
                }
            }
        }
        else
        {
            target = occurrences.Count - 1;
            for (int i = occurrences.Count - 1; i >= 0; i--)
            {
                if (occurrences[i].Line < line || occurrences[i].Line == line && occurrences[i].Column < col)
                {
                    target = i;
                    break;
                }
            }
        }
        var occurrence = occurrences[target];
        Code.SelectRange(occurrence.Line, occurrence.Column, occurrence.Line, occurrence.Column + occurrence.Length);
        Code.Focus();
        return true;
    }

    private bool MoveToDefinition(bool next)
    {
        var vm = _vm;
        if (vm is null)
            return false;
        int line = Math.Max(0, Code.CaretLine - 1);
        var definitions = _symbolNavigator.FindDefinitionPositions(vm.Assembly, vm.Text, GetOtherAssemblies());
        if (definitions.Count == 0 && vm.TokenLines is { Count: > 0 } tokenLines)
            definitions = tokenLines.Values.Distinct().OrderBy(l => l).Select(l => (Math.Max(0, l - 1), 0)).ToList();
        if (definitions.Count == 0)
            return false;
        (int Line, int Column) chosen = definitions[0];
        if (next)
        {
            chosen = definitions[0];
            foreach (var d in definitions)
            {
                if (d.Line > line)
                {
                    chosen = d;
                    break;
                }
            }
            if (chosen.Line <= line)
                chosen = definitions[0];
        }
        else
        {
            chosen = definitions[^1];
            for (int i = definitions.Count - 1; i >= 0; i--)
            {
                if (definitions[i].Line < line)
                {
                    chosen = definitions[i];
                    break;
                }
            }
            if (chosen.Line >= line)
                chosen = definitions[^1];
        }
        Code.SetCaret(chosen.Line, chosen.Column);
        Code.ScrollToLine(chosen.Line);
        Code.Focus();
        return true;
    }

    /// <summary>Opens the baseline-style Go to Line dialog for the read-only view.</summary>
    public void OpenGoToLineDialog()
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        if (_activeGoToLineDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.FocusInput();
            return;
        }
        var dialog = new GoToLineDialog(Code.CaretLine, Math.Max(1, _vm.LineCount));
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeGoToLineDialog, dialog))
                _activeGoToLineDialog = null;
            if (dialog.Accepted && dialog.ResultLine is { } line)
            {
                Code.GoToLine(line, dialog.ResultColumn);
                Code.Focus();
            }
        };
        _activeGoToLineDialog = dialog;
        ShowDialogWindow(dialog);
    }

    private void ShowDialogWindow(Window dialog)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            dialog.Show(owner);
        else
            dialog.Show();
    }

    private List<LoadedAssembly> GetOtherAssemblies()
    {
        if (_vm is null)
            return new List<LoadedAssembly>();
        var main = Main;
        if (main is null)
            return new List<LoadedAssembly>();
        return main.Workspace.Assemblies.Where(a => !ReferenceEquals(a, _vm.Assembly)).ToList();
    }

    /// <summary>Opens the baseline-style Go to MD Token dialog for the current module.</summary>
    public void OpenGoToTokenDialog(string initialText = "")
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        if (_activeGoToTokenDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.FocusInput();
            return;
        }
        var dialog = new GoToTokenDialog(_vm.Assembly, GetOtherAssemblies(), initialText);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeGoToTokenDialog, dialog))
                _activeGoToTokenDialog = null;
            if (dialog.Accepted && dialog.ResultToken is uint token)
                LastGoToTokenNavigation(token, dialog.ResultInfo);
        };
        _activeGoToTokenDialog = dialog;
        ShowDialogWindow(dialog);
    }

    private void LastGoToTokenNavigation(uint token, MetadataTokenInfo? info)
    {
        var task = NavigateToMetadataTokenAsync(token, info);
        _lastGoToTokenTask = task;
    }

    /// <summary>Opens the baseline-style Go to MD Table Row dialog for the current module.</summary>
    public void OpenGoToMetadataTableRowDialog(string initialText = "")
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        if (_activeGoToTableRowDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.FocusInput();
            return;
        }
        var dialog = new GoToMetadataTableRowDialog(_vm.Assembly, GetOtherAssemblies(), initialText);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeGoToTableRowDialog, dialog))
                _activeGoToTableRowDialog = null;
            if (dialog.Accepted && dialog.ResultToken is uint token) {
                var task = NavigateToMetadataTokenAsync(token, dialog.ResultInfo);
                _lastGoToTableRowTask = task;
            }
        };
        _activeGoToTableRowDialog = dialog;
        ShowDialogWindow(dialog);
    }

    /// <summary>
    /// Resolves a metadata token in the current document's module and opens its definition node.
    /// Non-definition rows (TypeRef/MemberRef/TypeSpec/MethodSpec/StandAloneSig/...) update the
    /// status bar with their resolved description when no loaded definition exists.
    /// </summary>
    public async Task<bool> NavigateToMetadataTokenAsync(uint token, MetadataTokenInfo? info = null)
    {
        var main = Main;
        if (main is null || _vm is null)
            return false;
        if (info is null) {
            if (!MetadataTokenResolver.TryResolve(_vm.Assembly, token, GetOtherAssemblies(), out info, out string? error)) {
                main.StatusMessage = error ?? string.Format(Localization.T("Invalid token: {0}"), MetadataTokenParser.FormatToken(token));
                return false;
            }
        }
        if (info is null)
            return false;
        if (info.Node is not null) {
            var opened = await main.OpenEntityAsync(info.Assembly, info.Node, main.SelectedLanguage);
            if (opened is not null) {
                main.StatusMessage = string.Format(Localization.T("Opened {0}"), info.Description);
                return true;
            }
            main.StatusMessage = string.Format(Localization.T("Token {0} resolves to {1}, but it could not be opened."), info.TokenText, info.Description);
            return false;
        }
        main.StatusMessage = string.Format(Localization.T("{0} (metadata row {1}; no definition is available in the loaded assemblies)."), info.Description, info.TableRowText);
        return false;
    }

    /// <summary>Parses table-row syntax ("TypeDef 6", "0x02000006") and navigates to that metadata row.</summary>
    public async Task<bool> NavigateToMetadataTableRowAsync(string input)
    {
        var main = Main;
        if (main is null || _vm is null)
            return false;
        string? error = MetadataTokenResolver.ValidateTableRow(_vm.Assembly, input, out var parsed);
        if (error is not null) {
            main.StatusMessage = error;
            return false;
        }
        return await NavigateToMetadataTokenAsync(parsed.Token);
    }

    /// <summary>Resolves the symbol under the last right-click (or the caret) using <see cref="CodeSymbolNavigator"/>.</summary>
    public SymbolNavigationTarget? ResolveContextTarget()
    {
        if (_vm is null || _vm.IsEditableIl || _vm.Kind != CodeDocumentKind.CSharp)
            return null;
        var contextNode = _vm.Node ?? (_vm.EntityToken != 0 ? _vm.Assembly.FindNodeByToken(_vm.EntityToken) : null);
        var pos = Code.ContextPosition;
        try {
            return _symbolNavigator.Resolve(_vm.Assembly, contextNode, _vm.Text, pos.Line, pos.Column, GetOtherAssemblies());
        }
        catch {
            return null;
        }
    }

    /// <summary>Metadata token under the right-click/caret, if a definition node was resolved.</summary>
    public bool TryGetContextToken(out int token, out AssemblyTreeNode? node)
    {
        token = 0;
        node = null;
        if (_vm is null || _vm.IsEditableIl)
            return false;
        var target = ResolveContextTarget();
        if (target is { Node: { Token: not 0 } resolvedNode }) {
            token = resolvedNode.Token;
            node = resolvedNode;
            return true;
        }
        if (target is { SameDocument: true })
            return false;
        if (target is null) {
            var fallback = _vm.Node ?? (_vm.EntityToken != 0 ? _vm.Assembly.FindNodeByToken(_vm.EntityToken) : null);
            if (fallback is not null && fallback.Token != 0) {
                token = fallback.Token;
                node = fallback;
                return true;
            }
        }
        return false;
    }

    /// <summary>Full name of the symbol under the right-click/caret (or current entity/document).</summary>
    public string? GetContextFullName()
    {
        if (_vm is null)
            return null;
        var target = ResolveContextTarget();
        if (target is not null) {
            if (target.Node is not null)
                return target.Node.FullName ?? target.Node.DisplayName;
            if (!string.IsNullOrEmpty(target.DisplayName))
                return target.DisplayName;
        }
        return _vm.Node?.FullName ?? _vm.Node?.DisplayName ?? _vm.Title;
    }

    /// <summary>Assembly tree node targeted by Analyze (symbol under right-click or its containing type).</summary>
    public AssemblyTreeNode? GetContextAnalysisNode()
    {
        if (_vm is null)
            return null;
        var target = ResolveContextTarget();
        if (target?.Node is { } node && node.Kind != AssemblyNodeKind.Folder && node.Kind != AssemblyNodeKind.Namespace)
            return node;
        return GetContainingTypeNode() ?? _vm.Node;
    }

    /// <summary>Containing TypeDef node for the symbol under the right-click/caret or the document entity.</summary>
    public AssemblyTreeNode? GetContainingTypeNode()
    {
        if (_vm is null)
            return null;
        var target = ResolveContextTarget();
        AssemblyTreeNode? node = target?.Node;
        if (target is { SameDocument: true } || node is null)
            node = _vm.Node;
        for (var current = node; current is not null; current = current.Parent) {
            if (current.Kind == AssemblyNodeKind.Type && current.MetadataObject is TypeDef td && !td.IsGlobalModuleType)
                return current;
            if (current.MetadataObject is IMemberDef member && member.DeclaringType is { } declaring && !declaring.IsGlobalModuleType) {
                var found = current.Assembly.FindNodeByToken((int)declaring.MDToken.Raw) ?? current.Assembly.FindTypeNode(declaring.FullName);
                if (found is not null)
                    return found;
            }
        }
        if (_vm.Node?.MetadataObject is TypeDef contextType && !contextType.IsGlobalModuleType) {
            var found = _vm.Assembly.FindNodeByToken((int)contextType.MDToken.Raw) ?? _vm.Assembly.FindTypeNode(contextType.FullName);
            if (found is not null)
                return found;
        }
        return null;
    }

    /// <summary>Opens the containing type's metadata editor through the main window's Edit Type command.</summary>
    public bool RequestEditContainingType()
    {
        var main = Main;
        var typeNode = GetContainingTypeNode();
        if (main is null || typeNode is null) {
            if (main is not null)
                main.StatusMessage = Localization.T("No containing type is available for metadata editing.");
            return false;
        }
        main.Explorer.SelectNode(typeNode);
        if (!main.EditTypeCommand.CanExecute(null)) {
            main.StatusMessage = Localization.T("Edit Type is not available.");
            return false;
        }
        main.EditTypeCommand.Execute(null);
        main.StatusMessage = string.Format(Localization.T("Opening metadata editor for {0}…"), typeNode.DisplayName);
        return true;
    }

    /// <summary>Copies the metadata token under the right-click/caret as 0xXXXXXXXX; returns it or null.</summary>
    public async Task<string?> CopyContextTokenAsync()
    {
        if (!TryGetContextToken(out int token, out _)) {
            if (Main is { } noMain)
                noMain.StatusMessage = Localization.T("No metadata token at the cursor.");
            return null;
        }
        string text = $"0x{token:X8}";
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) {
            try { await clipboard.SetTextAsync(text); }
            catch { /* clipboard unavailable in headless runs */ }
        }
        if (Main is { } main)
            main.StatusMessage = string.Format(Localization.T("Copied metadata token {0}."), text);
        return text;
    }

    /// <summary>Copies the full name of the symbol under the right-click/caret; returns it or null.</summary>
    public async Task<string?> CopyContextFullNameAsync()
    {
        string? text = GetContextFullName();
        if (string.IsNullOrEmpty(text))
            return null;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) {
            try { await clipboard.SetTextAsync(text); }
            catch { /* clipboard unavailable in headless runs */ }
        }
        if (Main is { } main)
            main.StatusMessage = string.Format(Localization.T("Copied full name: {0}"), text);
        return text;
    }

    /// <summary>Resolves a generated Resources accessor at the right-click/caret to its resource target.</summary>
    public ResourceAccessorTarget? ResolveResourceAccessorTarget()
    {
        if (_vm is null || _vm.IsEditableIl)
            return null;
        var target = ResolveContextTarget();
        object? metadata = target?.Node?.MetadataObject;
        if (metadata is not MethodDef and not PropertyDef)
        {
            if (target?.TargetToken is int targetToken && targetToken != 0)
            {
                var tokenNode = target.Assembly?.FindNodeByToken(targetToken);
                if (tokenNode?.MetadataObject is MethodDef or PropertyDef)
                    metadata = tokenNode.MetadataObject;
            }
        }
        if (metadata is not MethodDef and not PropertyDef)
        {
            var memberName = target?.DisplayName ?? Code.WordAtCaret;
            if (!string.IsNullOrWhiteSpace(memberName))
            {
                memberName = memberName.Trim();
                int paren = memberName.IndexOf('(');
                if (paren > 0)
                    memberName = memberName[..paren];
                int dot = memberName.LastIndexOf('.');
                if (dot >= 0 && dot + 1 < memberName.Length)
                    memberName = memberName[(dot + 1)..];
                var typeNode = GetContainingTypeNode();
                var type = typeNode?.MetadataObject as TypeDef
                    ?? (_vm.Node?.MetadataObject as TypeDef)
                    ?? (_vm.Node?.MetadataObject as IMemberDef)?.DeclaringType;
                if (type is not null)
                {
                    var property = type.Properties.FirstOrDefault(p =>
                        string.Equals(p.Name?.String, memberName, StringComparison.Ordinal));
                    if (property is not null)
                        metadata = property;
                    else
                    {
                        var method = type.Methods.FirstOrDefault(m =>
                            string.Equals(m.Name?.String, memberName, StringComparison.Ordinal));
                        if (method is not null)
                            metadata = method;
                    }
                }
            }
        }
        if (metadata is MethodDef methodMeta)
            return ResourceAccessorResolver.TryResolveMethod(methodMeta);
        return ResourceAccessorResolver.TryResolve(metadata);
    }

    private async Task GoToResourceAsync()
    {
        if (_vm is null || Main is not { } main)
            return;
        if (ResolveResourceAccessorTarget() is not { } target)
        {
            main.StatusMessage = Localization.T("No resource accessor is at the cursor.");
            return;
        }
        await main.GoToResourceAsync(_vm.Assembly, target);
    }

    private async void GoToResource_Click(object? sender, RoutedEventArgs e) => await GoToResourceAsync();

    /// <summary>Builds the baseline Search MSDN URL for a symbol name.</summary>
    public static string BuildMsdnSearchUrl(string symbol) =>
        "https://learn.microsoft.com/search/?q=" + Uri.EscapeDataString(symbol ?? "");

    /// <summary>Opens the Search MSDN URL for the symbol at the right-click/caret.</summary>
    public string? SearchMsdnForContextSymbol()
    {
        var target = ResolveContextTarget();
        string symbol = target?.DisplayName
            ?? target?.Node?.Name
            ?? Code.WordAtCaret
            ?? _vm?.Node?.Name
            ?? _vm?.Title
            ?? "";
        if (string.IsNullOrWhiteSpace(symbol))
            return null;
        string url = BuildMsdnSearchUrl(symbol);
        if (Main is { } main)
            main.StatusMessage = string.Format(Localization.T("Search MSDN: {0}"), url);
        try {
            var uri = new Uri(url);
            if (UriLauncher is not null)
                _ = UriLauncher(uri);
            else
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex) {
            if (Main is { } mainAfterError)
                mainAfterError.StatusMessage = string.Format(Localization.T("Search MSDN: {0} ({1})"), url, ex.Message);
        }
        return url;
    }

    /// <summary>
    /// Opens the target symbol (or a duplicate of the current document when no symbol is resolved)
    /// in a new tab.
    /// </summary>
    public async Task<bool> OpenInNewTabAsync()
    {
        var main = Main;
        if (main is null || _vm is null)
            return false;
        var target = ResolveContextTarget();
        if (target?.Node is { } targetNode) {
            var language = _vm.Language ?? DecompilerLanguage.CSharp;
            var opened = await main.OpenEntityAsync(target.Assembly!, targetNode, language, recordHistory: true, forceNewTab: true);
            if (opened is not null) {
                main.StatusMessage = string.Format(Localization.T("Opened {0} in a new tab"), opened.Title);
                return true;
            }
            return false;
        }

        var clone = new CodeDocumentViewModel(
            _vm.Assembly,
            _vm.Node,
            _vm.EntityToken,
            _vm.Kind,
            _vm.Title,
            _vm.IconHint,
            _vm.Highlighted,
            _vm.Elapsed,
            _vm.Error,
            _vm.ToolTip) { IsEditableIl = _vm.IsEditableIl };
        main.Documents.Add(clone);
        main.ActivateDocument(clone);
        main.StatusMessage = string.Format(Localization.T("Opened {0} in a new tab"), _vm.Title);
        return true;
    }

    /// <summary>Recomputes context-menu item headers/enablement for the current right-click/caret.</summary>
    public void RefreshContextMenuState() => UpdateContextMenuState();

    private void OnCultureChanged(object? sender, EventArgs e) => LocalizeContextMenus();

    private void LocalizeContextMenus()
    {
        if (Code.ContextMenu is { } codeMenu)
            LocalizeContextMenuItems(codeMenu.Items);
        if (Hex.ContextMenu is { } hexMenu)
            LocalizeContextMenuItems(hexMenu.Items);
        ApplyHexCustomLabels();
    }

    private void ApplyHexCustomLabels()
    {
        HexShowOffsetCheck.Content = Localization.T("Offset");
        HexShowValuesCheck.Content = Localization.T("Show Values");
        HexOffsetLowerCaseCheck.Content = Localization.T("Lower case hex (offset)");
        HexMetadataTableButton.Content = Localization.T("Metadata Table");
        ToolTip.SetTip(HexMetadataTableButton, Localization.T("Open the metadata table row list"));
        ToolTip.SetTip(HexLocalSettingsButton, Localization.T("Local Hex Editor settings"));
        HexOpenMetadataTableItem.Header = Localization.T("Metadata Table...");
        HexCopyUInt16Item.Header = Localization.T("Copy UInt16");
        HexCopyUInt16BEItem.Header = Localization.T("Copy UInt16 (Big Endian)");
        HexCopyUInt32Item.Header = Localization.T("Copy UInt32");
        HexCopyUInt32BEItem.Header = Localization.T("Copy UInt32 (Big Endian)");
        HexCopyUInt64Item.Header = Localization.T("Copy UInt64");
        HexCopyUInt64BEItem.Header = Localization.T("Copy UInt64 (Big Endian)");
        HexCopySpecialBlockItem.Header = Localization.T("Copy Special Block");
    }

    private static void LocalizeContextMenuItems(Avalonia.Controls.ItemCollection items)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (item.Tag is string spec && spec.Length > 0)
            {
                var parts = spec.Split('|');
                item.Header = Localization.KeyText(parts[0], parts[0]);
                if (parts.Length > 1)
                    ToolTip.SetTip(item, Localization.KeyText(parts[1], parts[1]));
            }
            if (item.Items.Count > 0)
                LocalizeContextMenuItems(item.Items);
        }
    }

    private void UpdateContextMenuState()
    {
        if (Code.ContextMenu is not { } menu)
            return;
        var tableRowItem = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "GoToTableRowCurrentItem");
        if (tableRowItem is not null)
        {
            if (TryGetContextToken(out int token, out _))
            {
                tableRowItem.Header = string.Format(CultureInfo.CurrentCulture, Localization.T("Go to MD Table Row ({0})"), token.ToString("X8", CultureInfo.InvariantCulture));
                tableRowItem.IsEnabled = true;
            }
            else
            {
                tableRowItem.Header = Localization.T("Go to MD Table Row (current token)");
                tableRowItem.IsEnabled = false;
            }
        }

        var toggleItem = FindContextItem(menu, "DebugToggleBreakpointItem");
        var traceItem = FindContextItem(menu, "DebugAddTracepointItem");
        var enableItem = FindContextItem(menu, "DebugEnableDisableBreakpointItem");
        var settingsItem = FindContextItem(menu, "DebugBreakpointSettingsItem");
        var classItem = FindContextItem(menu, "DebugAddClassBreakpointItem");
        var classTraceItem = FindContextItem(menu, "DebugAddClassTracepointItem");
        var exceptionItem = FindContextItem(menu, "DebugBreakWhenExceptionThrownItem");
        var nextStatementItem = FindContextItem(menu, "DebugShowNextStatementItem");
        var disassemblyItem = FindContextItem(menu, "DebugGoToDisassemblyItem");
        var runToCursorItem = FindContextItem(menu, "DebugRunToCursorItem");
        var startItem = FindContextItem(menu, "DebugStartItem");

        var integration = _debugIntegration;
        bool supported = _vm is not null && !_vm.IsEditableIl &&
            _vm.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.Mixed &&
            integration is not null;
        if (startItem is not null)
            startItem.IsEnabled = integration is not null || Main is not null;
        if (toggleItem is not null)
            toggleItem.IsEnabled = supported;
        if (traceItem is not null)
            traceItem.IsEnabled = supported;
        if (enableItem is not null)
            enableItem.IsEnabled = supported;
        if (settingsItem is not null)
            settingsItem.IsEnabled = supported;

        var line = GetContextLine1Based();
        var column = GetContextColumn1Based();
        DebugStoredBreakpoint? existing = null;
        if (supported && _debugMap is not null && integration is not null && _vm is not null)
            existing = integration.FindBreakpointForDocumentLine(_vm, _debugMap, line, column);
        else if (supported && integration is not null && _debugMap is null &&
            (integration.Breakpoints.Count > 0 || integration.CurrentSourceLocation is not null))
            _ = RefreshDebugMarkersAsync(allowCompute: true);

        if (toggleItem is not null)
            toggleItem.Header = existing is null ? Localization.T("Add Breakpoint") : Localization.T("Delete Breakpoint");
        if (enableItem is not null)
        {
            enableItem.Header = existing is { Enabled: true } ? Localization.T("Disable Breakpoint") : Localization.T("Enable Breakpoint");
            enableItem.IsEnabled = supported && existing is not null;
            enableItem.IsVisible = true;
        }
        if (classItem is not null)
            classItem.IsEnabled = supported && _vm is not null && integration?.ResolveDocumentType(_vm) is not null;
        if (classTraceItem is not null)
            classTraceItem.IsEnabled = supported && _vm is not null && integration?.ResolveDocumentType(_vm) is not null;
        if (exceptionItem is not null)
            exceptionItem.IsEnabled = integration is not null;
        if (nextStatementItem is not null)
            nextStatementItem.IsEnabled = integration?.CanShowNextStatement == true;
        if (disassemblyItem is not null)
            disassemblyItem.IsEnabled = supported && _vm is not null && integration?.CanGoToDisassembly(_vm) == true;
        if (runToCursorItem is not null)
            runToCursorItem.IsEnabled = supported && integration is not null && integration.IsPaused;

        var goToResourceItem = FindContextItem(menu, "GoToResourceItem");
        if (goToResourceItem is not null)
        {
            var accessor = ResolveResourceAccessorTarget();
            goToResourceItem.IsVisible = accessor is not null;
            goToResourceItem.IsEnabled = accessor is not null;
            goToResourceItem.Header = Localization.T("Go to Resource");
        }

        var main = Main;
        var bookmarkToggleItem = FindContextItem(menu, "BookmarkToggleItem");
        var bookmarkRemoveItem = FindContextItem(menu, "BookmarkRemoveItem");
        var bookmarkPreviousItem = FindContextItem(menu, "BookmarkPreviousItem");
        var bookmarkNextItem = FindContextItem(menu, "BookmarkNextItem");
        var bookmarkClearDocumentItem = FindContextItem(menu, "BookmarkClearDocumentItem");
        var bookmarkShowPanelItem = FindContextItem(menu, "BookmarkShowPanelItem");
        bool bookmarkSupported = _vm is not null && !_vm.IsEditableIl && main is not null;
        BookmarkEntry? contextBookmark = bookmarkSupported ? main!.Bookmarks.FindAtDocumentLine(_vm!, line) : null;
        if (bookmarkToggleItem is not null)
        {
            bookmarkToggleItem.Header = contextBookmark is null ? Localization.T("Add Bookmark") : Localization.T("Remove Bookmark");
            bookmarkToggleItem.IsEnabled = bookmarkSupported;
        }
        if (bookmarkRemoveItem is not null)
        {
            bookmarkRemoveItem.IsVisible = contextBookmark is not null;
            bookmarkRemoveItem.IsEnabled = bookmarkSupported && contextBookmark is not null;
        }
        if (bookmarkPreviousItem is not null)
            bookmarkPreviousItem.IsEnabled = main is not null && main.Bookmarks.Items.Any(b => b.Enabled);
        if (bookmarkNextItem is not null)
            bookmarkNextItem.IsEnabled = main is not null && main.Bookmarks.Items.Any(b => b.Enabled);
        if (bookmarkClearDocumentItem is not null)
            bookmarkClearDocumentItem.IsEnabled = bookmarkSupported && main!.Bookmarks.Items.Any(b => ReferenceEquals(b.Document, _vm));
        if (bookmarkShowPanelItem is not null)
            bookmarkShowPanelItem.IsEnabled = main is not null;
        var bamlDisassembleItem = FindContextItem(menu, "BamlDisassembleItem");
        var bamlSaveItem = FindContextItem(menu, "BamlSaveItem");
        var bamlSeparator = menu.Items.OfType<Separator>().FirstOrDefault(i => i.Name == "BamlSeparator");
        bool isBaml = _vm is { Kind: CodeDocumentKind.Baml };
        if (bamlDisassembleItem is not null) {
            bamlDisassembleItem.IsVisible = isBaml;
            bamlDisassembleItem.IsEnabled = isBaml && _vm!.BamlRawBytes is not null;
            bamlDisassembleItem.Header = isBaml && _vm!.BamlDisassemble ? Localization.T("Decompile BAML to XAML") : Localization.T("Disassemble BAML");
        }
        if (bamlSaveItem is not null) {
            bamlSaveItem.IsVisible = isBaml;
            bamlSaveItem.IsEnabled = isBaml;
            bamlSaveItem.Header = isBaml && _vm!.BamlDisassemble ? Localization.T("Save BAML…") : Localization.T("Save XAML…");
        }
        if (bamlSeparator is not null)
            bamlSeparator.IsVisible = isBaml;

        UpdateExtensionContextMenuItems(menu, main);
    }

    private async void BamlDisassemble_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main && _vm is { Kind: CodeDocumentKind.Baml })
            await main.ToggleBamlDisassembleAsync(_vm);
    }

    private async void BamlSave_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main && _vm is not null)
            await main.SaveCodeDocumentAsync(_vm);
    }

    private void UpdateExtensionContextMenuItems(ContextMenu menu, MainWindowViewModel? main)
    {
        foreach (var old in _extensionContextMenuItems)
        {
            try { menu.Items.Remove(old); } catch { }
        }
        _extensionContextMenuItems.Clear();
        if (main is null || _vm is null)
            return;
        var token = TryGetContextToken(out int contextToken, out _) ? contextToken : _vm.EntityToken;
        if (token == 0 && _vm.Node is { } node)
            token = node.Token;
        var context = new ExtensionContextMenuContext(
            ExtensionContextMenuTarget.CodeDocument,
            _vm.Assembly,
            _vm.Node,
            token,
            _vm.Kind.ToString(),
            _vm.IsModified,
            _vm.IsEditableIl);
        var commands = main.Extensions.Commands.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var entries = main.Extensions.ContextMenuItems
            .Where(e => e.Target == ExtensionContextMenuTarget.CodeDocument)
            .Where(e => e.Predicate?.Invoke(context) != false)
            .OrderBy(e => e.Order)
            .ToList();
        if (entries.Count == 0)
            return;
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
        {
            var sep = new Separator();
            menu.Items.Add(sep);
            _extensionContextMenuItems.Add(sep);
        }
        foreach (var entry in entries)
        {
            if (!commands.TryGetValue(entry.CommandId, out var command))
                continue;
            var segments = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length == 0)
                segments = new[] { command.Title };
            ItemsControl current = menu;
            MenuItem? parent = null;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                var title = segments[i];
                var next = current.Items.OfType<MenuItem>()
                    .FirstOrDefault(m => string.Equals(MenuHeaderText(m.Header), title, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    next = new MenuItem { Header = title };
                    current.Items.Add(next);
                    _extensionContextMenuItems.Add(next);
                }
                current = next;
                parent = next;
            }
            var leaf = new MenuItem { Header = segments[^1] };
            var gesture = entry.KeyGesture ?? command.KeyGesture;
            if (!string.IsNullOrWhiteSpace(gesture))
            {
                try { leaf.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            var captured = command;
            leaf.Click += (_, _) =>
            {
                try
                {
                    if (captured.ExecuteWithContext is not null)
                    {
                        if (captured.CanExecuteWithContext?.Invoke(context) == false)
                            return;
                        captured.ExecuteWithContext(context);
                    }
                    else if (captured.CanExecute?.Invoke() != false)
                    {
                        captured.Execute();
                    }
                }
                catch { }
            };
            current.Items.Add(leaf);
            _extensionContextMenuItems.Add(leaf);
        }
    }

    private static string MenuHeaderText(object? header) =>
        (header?.ToString() ?? "").Replace("_", "").Trim();

    private static MenuItem? FindContextItem(ContextMenu menu, string name) =>
        menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == name);

    // ---------------------------------------------------------------------
    // Debugger integration (glyph margin, breakpoint state, current statement)
    // ---------------------------------------------------------------------

    private void OnIntegrationBreakpointsChanged(object? sender, EventArgs e) =>
        _ = RefreshDebugMarkersAsync(allowCompute: _debugIntegration is not null &&
            (_debugIntegration.Breakpoints.Count > 0 || _debugIntegration.CurrentSourceLocation is not null));

    private void OnIntegrationCurrentStatementChanged(object? sender, EventArgs e) =>
        _ = RefreshDebugMarkersAsync(allowCompute: _debugIntegration is not null &&
            (_debugIntegration.CurrentSourceLocation is not null || _debugIntegration.Breakpoints.Count > 0));

    private void OnIntegrationDebuggerStateChanged(object? sender, EventArgs e) =>
        UpdateContextMenuState();

    private void OnIntegrationDocumentMapChanged(object? sender, CodeDocumentViewModel document)
    {
        if (_vm is not null && ReferenceEquals(_vm, document))
            _ = RefreshDebugMarkersAsync(allowCompute: true);
    }

    private void OnIntegrationNavigationRequested(object? sender, DebugNavigationRequest e)
    {
        if (_vm is null || !ReferenceEquals(_vm, e.Document) || e.Line <= 0)
            return;
        Code.GoToLine(e.Line);
        Code.ScrollToLine(e.Line - 1, center: true);
    }

    private void RefreshDebugState() =>
        _ = RefreshDebugMarkersAsync(allowCompute: _debugIntegration is not null &&
            (_debugIntegration.Breakpoints.Count > 0 || _debugIntegration.CurrentSourceLocation is not null));

    private async Task RefreshDebugMarkersAsync(bool allowCompute)
    {
        int generation = ++_glyphRefreshGeneration;
        var vm = _vm;
        var integration = _debugIntegration;
        if (vm is null || integration is null || vm.IsEditableIl ||
            vm.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.Mixed))
        {
            _debugMap = null;
            ApplyGlyphMarkers(Array.Empty<CodeGlyphMarker>(), null, vm);
            UpdateContextMenuState();
            return;
        }

        var map = integration.TryGetCachedMap(vm);
        if (map is null)
        {
            if (!allowCompute)
            {
                _debugMap = null;
                ApplyGlyphMarkers(Array.Empty<CodeGlyphMarker>(), null, vm);
                UpdateContextMenuState();
                return;
            }
            map = await integration.GetDocumentMapAsync(vm).ConfigureAwait(true);
            if (generation != _glyphRefreshGeneration || !ReferenceEquals(_vm, vm) || !ReferenceEquals(_debugIntegration, integration))
                return;
        }
        _debugMap = map;

        int maxDocumentLine = vm.IsEditableIl
            ? vm.EditableText.Count(c => c == '\n') + 2
            : vm.LineCount;
        var markerMap = new Dictionary<int, (CodeGlyphKind Kind, string ToolTip, object? Tag)>();
        foreach (var bp in integration.Breakpoints)
        {
            if (bp.IsFunctionBreakpoint)
                continue;
            var entries = map.FindBySource(bp.FilePath, bp.Line);
            if (entries.Count == 0)
                continue;
            var kind = GetGlyphKind(bp);
            var tooltip = bp.ToolTipText;
            var seenLines = new HashSet<int>();
            foreach (var entry in entries)
            {
                int line = entry.DocumentStartLine;
                if (line < 1 || line > maxDocumentLine || !seenLines.Add(line))
                    continue;
                if (markerMap.TryGetValue(line, out var existing))
                {
                    var chosenKind = PreferGlyphKind(existing.Kind, kind);
                    string mergedTip = existing.ToolTip.Contains(tooltip, StringComparison.Ordinal)
                        ? existing.ToolTip
                        : existing.ToolTip + "\n" + tooltip;
                    markerMap[line] = (chosenKind, mergedTip, existing.Tag ?? bp);
                }
                else
                {
                    markerMap[line] = (kind, tooltip, bp);
                }
            }
        }

        var markers = markerMap
            .OrderBy(pair => pair.Key)
            .Select(pair => new CodeGlyphMarker(pair.Key, pair.Value.Kind, pair.Value.ToolTip, pair.Value.Tag))
            .ToList();

        int? currentLine = null;
        if (integration.CurrentSourceLocation is { } location)
        {
            var entries = map.FindBySource(location.SourcePath, location.Line);
            if (entries.Count > 0)
            {
                int line = entries.Min(e => e.DocumentStartLine);
                if (line >= 1 && line <= maxDocumentLine)
                    currentLine = line;
            }
        }

        ApplyGlyphMarkers(markers, currentLine, vm);
        if (Code.HoveredGlyphLine is { } hoverLine && Code.GetGlyphMarkerAtLine(hoverLine) is null)
            Code.HideGlyphTooltip();
        if (currentLine != _currentStatementDisplayLine)
        {
            bool scroll = currentLine is not null && vm.IsActive && !vm.IsEditableIl;
            _currentStatementDisplayLine = currentLine;
            if (scroll)
                Code.ScrollToLine(currentLine!.Value - 1, center: true);
        }
        UpdateContextMenuState();
    }

    private void ApplyGlyphMarkers(IReadOnlyList<CodeGlyphMarker> markers, int? currentStatementLine, CodeDocumentViewModel? vm)
    {
        _glyphMarkers = markers;
        Code.CurrentStatementLine = currentStatementLine;
        Editable.CurrentStatementLine = currentStatementLine;
        if (currentStatementLine is null)
            _currentStatementDisplayLine = null;
        PushGlyphMarkers(vm);
    }

    private void PushGlyphMarkers(CodeDocumentViewModel? vm)
    {
        var bookmarkMarkers = new List<CodeGlyphMarker>();
        if (vm is not null && !vm.IsEditableIl && _bookmarkPanel is not null)
        {
            foreach (var raw in _bookmarkPanel.GetGlyphMarkers(vm))
            {
                string tooltip = raw.ToolTip;
                var debugMarker = _glyphMarkers.FirstOrDefault(m => m.Line == raw.Line);
                if (debugMarker is not null && !string.IsNullOrWhiteSpace(debugMarker.ToolTip))
                    tooltip = raw.ToolTip + "\n" + debugMarker.ToolTip;
                bookmarkMarkers.Add(raw with { ToolTip = tooltip });
            }
        }
        _bookmarkGlyphMarkers = bookmarkMarkers;
        if (_glyphMarkers.Count == 0 && bookmarkMarkers.Count == 0)
        {
            Code.GlyphMarkers = null;
            Editable.GlyphMarkers = Array.Empty<CodeGlyphMarker>();
            return;
        }
        var combined = new List<CodeGlyphMarker>(_glyphMarkers.Count + bookmarkMarkers.Count);
        combined.AddRange(_glyphMarkers);
        combined.AddRange(bookmarkMarkers);
        Code.GlyphMarkers = combined;
        Editable.GlyphMarkers = combined;
    }

    private static CodeGlyphKind GetGlyphKind(DebugStoredBreakpoint bp)
    {
        bool disabled = !bp.Enabled;
        bool tracepoint = bp.IsTracepoint;
        bool advanced = bp.HasOptions;
        bool hasMessage = !string.IsNullOrWhiteSpace(bp.Message);
        bool error = hasMessage && (bp.Message!.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            bp.Message.Contains("fail", StringComparison.OrdinalIgnoreCase));
        bool warning = hasMessage && !bp.Verified && !error;
        if (tracepoint)
        {
            if (disabled)
                return advanced ? CodeGlyphKind.AdvancedTracepointDisabled : CodeGlyphKind.TracepointDisabled;
            if (error)
                return CodeGlyphKind.TracepointError;
            if (warning)
                return CodeGlyphKind.TracepointWarning;
            return advanced ? CodeGlyphKind.AdvancedTracepointEnabled : CodeGlyphKind.TracepointEnabled;
        }
        if (disabled)
            return advanced ? CodeGlyphKind.AdvancedBreakpointDisabled : CodeGlyphKind.BreakpointDisabled;
        if (error)
            return advanced ? CodeGlyphKind.AdvancedBreakpointError : CodeGlyphKind.BreakpointError;
        if (warning)
            return advanced ? CodeGlyphKind.AdvancedBreakpointWarning : CodeGlyphKind.BreakpointWarning;
        return advanced ? CodeGlyphKind.AdvancedBreakpointEnabled : CodeGlyphKind.BreakpointEnabled;
    }

    private static bool IsDisabledGlyph(CodeGlyphKind kind) => kind is
        CodeGlyphKind.BreakpointDisabled or CodeGlyphKind.AdvancedBreakpointDisabled or
        CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled;

    private static CodeGlyphKind PreferGlyphKind(CodeGlyphKind oldKind, CodeGlyphKind newKind)
    {
        if (IsDisabledGlyph(oldKind) && !IsDisabledGlyph(newKind))
            return newKind;
        return oldKind;
    }

    private void OnGlyphMarginClicked(object? sender, CodeGlyphClickEventArgs e) =>
        _ = HandleGlyphMarginClickAsync(e);

    private void OnGlyphMarginDoubleClicked(object? sender, CodeGlyphClickEventArgs e)
    {
        if (_vm is null || e.IsRightButton)
            return;
        bool hasDebugMarker = _glyphMarkers.Any(m => m.Line == e.Line);
        var bookmarkMarker = _bookmarkGlyphMarkers.FirstOrDefault(m => m.Line == e.Line);
        if (!hasDebugMarker && bookmarkMarker?.Tag is BookmarkEntry entry)
        {
            _ = Main?.GoToBookmarkAsync(entry);
            return;
        }
        _ = OpenBreakpointSettingsForLineAsync(e.Line, null, tracepointMode: false, restoreRecentlyRemoved: true);
    }

    private void OnGlyphActionRequested(object? sender, CodeGlyphActionEventArgs e)
    {
        if (_vm is null || _debugIntegration is null)
            return;
        _ = HandleGlyphActionAsync(e.Line, e.Action);
    }

    private async Task HandleGlyphActionAsync(int line, CodeGlyphAction action)
    {
        var vm = _vm;
        var integration = _debugIntegration;
        if (vm is null || integration is null)
            return;
        switch (action)
        {
            case CodeGlyphAction.Delete:
                await integration.ToggleBreakpointAtDocumentLineAsync(vm, line, null).ConfigureAwait(true);
                break;
            case CodeGlyphAction.Enable:
                if (!await integration.SetBreakpointEnabledAtDocumentLineAsync(vm, line, true, null).ConfigureAwait(true))
                    await integration.AddBreakpointAtDocumentLineAsync(vm, line, null).ConfigureAwait(true);
                break;
            case CodeGlyphAction.Disable:
                await integration.SetBreakpointEnabledAtDocumentLineAsync(vm, line, false, null).ConfigureAwait(true);
                break;
            case CodeGlyphAction.EditSettings:
                await OpenBreakpointSettingsForLineAsync(line, null, tracepointMode: false, restoreRecentlyRemoved: true).ConfigureAwait(true);
                return;
            case CodeGlyphAction.Tracepoint:
                await OpenBreakpointSettingsForLineAsync(line, null, tracepointMode: true, restoreRecentlyRemoved: true).ConfigureAwait(true);
                return;
        }
        if (ReferenceEquals(_vm, vm))
        {
            _debugMap = integration.TryGetCachedMap(vm);
            _ = RefreshDebugMarkersAsync(allowCompute: true);
            UpdateContextMenuState();
        }
    }

    private void OnEditableGlyphMarginClicked(object? sender, CodeGlyphClickEventArgs e) =>
        _ = HandleGlyphMarginClickAsync(e);

    private void OnEditableGlyphMarginDoubleClicked(object? sender, CodeGlyphClickEventArgs e)
    {
        if (_vm is null)
            return;
        bool hasDebugMarker = _glyphMarkers.Any(m => m.Line == e.Line);
        if (!hasDebugMarker)
            return;
        _ = OpenBreakpointSettingsForLineAsync(e.Line, null, tracepointMode: false, restoreRecentlyRemoved: true);
    }

    private void OnEditableTextModified(object? sender, EventArgs e)
    {
        if (_vm is { IsEditableIl: true })
            _ = RefreshDebugMarkersAsync(allowCompute: true);
    }

    private async Task HandleGlyphMarginClickAsync(CodeGlyphClickEventArgs e)
    {
        if (_vm is null || e.IsDoubleClick)
            return;
        var main = Main;
        bool hasDebugMarker = _glyphMarkers.Any(m => m.Line == e.Line);
        var bookmarkMarker = _bookmarkGlyphMarkers.FirstOrDefault(m => m.Line == e.Line);
        // Bookmark-only glyphs select the bookmark; double-click navigates to it. A line that
        // also has a breakpoint keeps the existing breakpoint click behavior.
        if (bookmarkMarker?.Tag is BookmarkEntry entry && !hasDebugMarker)
        {
            if (main is not null)
            {
                main.Bookmarks.SelectedItem = entry;
                main.StatusMessage = string.Format(Localization.T("Bookmark {0} — {1}"), entry.DisplayName, entry.LocationText);
            }
            UpdateContextMenuState();
            return;
        }
        if (_debugIntegration is null)
            return;
        await _debugIntegration.ToggleBreakpointAtDocumentLineAsync(_vm, e.Line, null).ConfigureAwait(true);
        if (!ReferenceEquals(_vm, DataContext))
            return;
        _ = RefreshDebugMarkersAsync(allowCompute: true);
        UpdateContextMenuState();
    }

    /// <summary>Toggles a bookmark at the context/caret line of this document (Ctrl+F2 / context menu).</summary>
    public bool ToggleBookmarkAtContextLine()
    {
        var main = Main;
        if (main is null || _vm is null || _vm.IsEditableIl)
            return false;
        bool result = main.ToggleBookmarkAt(_vm, GetContextLine1Based(), GetContextColumn1Based());
        UpdateContextMenuState();
        return result;
    }

    /// <summary>Removes the bookmark at the context/caret line of this document.</summary>
    public bool RemoveBookmarkAtContextLine()
    {
        var main = Main;
        if (main is null || _vm is null || _vm.IsEditableIl)
            return false;
        bool result = main.RemoveBookmarkAtActiveContext(GetContextLine1Based());
        UpdateContextMenuState();
        return result;
    }

    public Task<bool> GoToNextBookmarkAsync() => Main?.GoToNextBookmarkAsync() ?? Task.FromResult(false);
    public Task<bool> GoToPreviousBookmarkAsync() => Main?.GoToPreviousBookmarkAsync() ?? Task.FromResult(false);

    /// <summary>1-based line used by context menu/keys: the right-click line or the caret line.</summary>
    public int GetContextLine1Based()
    {
        if (Code.HasContextPosition)
            return Code.ContextPosition.Line + 1;
        return _vm?.CaretLine ?? 1;
    }

    /// <summary>1-based column used by context menu/keys: the right-click column or the caret column.</summary>
    public int? GetContextColumn1Based()
    {
        if (_vm is null)
            return null;
        if (Code.HasContextPosition)
            return Code.ContextPosition.Column + 1;
        return _vm.CaretColumn;
    }

    /// <summary>Toggles a real mapped breakpoint at the context/caret line (F9 / margin click).</summary>
    public Task<bool> ToggleBreakpointAtContextLineAsync()
    {
        if (_vm is null || _debugIntegration is null)
            return Task.FromResult(false);
        return ToggleAndRefreshAsync(_debugIntegration, _vm, GetContextLine1Based(), GetContextColumn1Based());
    }

    private async Task<bool> ToggleAndRefreshAsync(DebugCodeIntegrationService integration, CodeDocumentViewModel vm, int line, int? column)
    {
        bool ok = await integration.ToggleBreakpointAtDocumentLineAsync(vm, line, column).ConfigureAwait(true);
        if (ReferenceEquals(_vm, vm) && ReferenceEquals(_debugIntegration, integration))
        {
            _debugMap = integration.TryGetCachedMap(vm);
            _ = RefreshDebugMarkersAsync(allowCompute: true);
            UpdateContextMenuState();
        }
        return ok;
    }

    /// <summary>Enables or disables the breakpoint at the context/caret line (Ctrl+F9).</summary>
    public async Task<bool> ToggleEnableBreakpointAtContextLineAsync()
    {
        if (_vm is null || _debugIntegration is null)
            return false;
        var integration = _debugIntegration;
        var vm = _vm;
        bool ok = await integration.SetBreakpointEnabledAtDocumentLineAsync(vm, GetContextLine1Based(), null, GetContextColumn1Based()).ConfigureAwait(true);
        if (ReferenceEquals(_vm, vm) && ReferenceEquals(_debugIntegration, integration))
        {
            _debugMap = integration.TryGetCachedMap(vm);
            _ = RefreshDebugMarkersAsync(allowCompute: true);
            UpdateContextMenuState();
        }
        return ok;
    }

    /// <summary>Opens Breakpoint Settings for the context/caret line (edit existing, or create new).</summary>
    public Task<bool> OpenBreakpointSettingsForContextLineAsync(bool tracepointMode = false) =>
        OpenBreakpointSettingsForLineAsync(GetContextLine1Based(), GetContextColumn1Based(), tracepointMode);

    private async Task<bool> OpenBreakpointSettingsForLineAsync(int displayLine, int? column, bool tracepointMode, bool restoreRecentlyRemoved = false)
    {
        if (_vm is null || _debugIntegration is null)
            return false;
        var vm = _vm;
        var integration = _debugIntegration;
        var map = await integration.GetDocumentMapAsync(vm).ConfigureAwait(true);
        if (!ReferenceEquals(_vm, vm))
            return false;
        _debugMap = map;
        var entry = map.FindByDocumentLine(displayLine, column);
        if (entry is null)
        {
            string reason = string.IsNullOrWhiteSpace(map.Status) ? Localization.T("no PDB source mapping") : map.Status;
            if (Main is { } main)
                main.StatusMessage = string.Format(Localization.T("Cannot open breakpoint settings for {0}:{1} — {2}"), vm.Title, displayLine, reason);
            return false;
        }
        var existing = integration.FindBreakpointForSource(entry.SourcePath, entry.SourceLine);
        if (existing is null && restoreRecentlyRemoved &&
            integration.TryConsumeRecentlyRemovedBreakpoint(entry.SourcePath, entry.SourceLine, TimeSpan.FromSeconds(2)) is { } removed)
        {
            // A double-click is reported after the first click already toggled/removed the breakpoint;
            // restore it so double-click edits the existing breakpoint instead of losing its options.
            await integration.UpdateBreakpointAtSourceAsync(entry.SourcePath, entry.SourceLine, removed.Spec with { Line = entry.SourceLine }).ConfigureAwait(true);
            existing = integration.FindBreakpointForSource(entry.SourcePath, entry.SourceLine) ?? removed with { Line = entry.SourceLine };
        }
        BreakpointSettingsViewModel settingsVm;
        if (existing is not null)
        {
            settingsVm = BreakpointSettingsViewModel.ForEdit(existing.FilePath, existing.Line, existing.Spec with { Line = existing.Line });
            if (tracepointMode && !existing.IsTracepoint)
                settingsVm.TraceEnabled = true;
        }
        else
        {
            settingsVm = BreakpointSettingsViewModel.ForNew(entry.SourcePath, entry.SourceLine);
            if (tracepointMode)
                settingsVm.TraceEnabled = true;
        }
        var dialog = await ShowBreakpointSettingsDialogAsync(settingsVm).ConfigureAwait(true);
        if (dialog is null || !dialog.Accepted || dialog.ResultSpec is not { } spec)
            return false;
        bool ok;
        if (existing is not null)
            ok = await integration.UpdateBreakpointAtSourceAsync(existing.FilePath, existing.Line, spec).ConfigureAwait(true);
        else
            ok = await integration.AddBreakpointAtSourceAsync(dialog.ResultFilePath, dialog.ResultLine, spec).ConfigureAwait(true);
        if (ReferenceEquals(_vm, vm) && ReferenceEquals(_debugIntegration, integration))
        {
            _debugMap = await integration.GetDocumentMapAsync(vm).ConfigureAwait(true);
            _ = RefreshDebugMarkersAsync(allowCompute: true);
            UpdateContextMenuState();
        }
        return ok;
    }

    private async Task<BreakpointSettingsDialog?> ShowBreakpointSettingsDialogAsync(BreakpointSettingsViewModel settingsVm)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return null;
        var main = Main;
        var dialog = new BreakpointSettingsDialog(settingsVm, main?.Dialogs);
        _activeBreakpointSettingsDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeBreakpointSettingsDialog, dialog))
                _activeBreakpointSettingsDialog = null;
        };
        try
        {
            await dialog.ShowDialog<bool>(owner).ConfigureAwait(true);
        }
        catch
        {
            // Dialog failures leave the document/breakpoints untouched.
        }
        return dialog;
    }

    /// <summary>Adds a tracepoint at the context/caret line through the Breakpoint Settings dialog.</summary>
    public Task<bool> AddTracepointAtContextLineAsync() =>
        OpenBreakpointSettingsForContextLineAsync(tracepointMode: true);

    /// <summary>
    /// Adds method-entry source breakpoints for every mapped method of the current type, or opens
    /// the tracepoint settings dialog first when <paramref name="tracepoint"/> is true.
    /// </summary>
    public async Task<int> AddClassBreakpointAsync(bool tracepoint)
    {
        if (_vm is null || _debugIntegration is null)
            return 0;
        var vm = _vm;
        var integration = _debugIntegration;
        var type = integration.ResolveDocumentType(vm);
        if (type is null)
        {
            if (Main is { } main)
                main.StatusMessage = Localization.T("No type is available at the current position for a class breakpoint.");
            return 0;
        }
        if (!tracepoint)
        {
            int added = await integration.AddClassBreakpointsAsync(vm, null, type).ConfigureAwait(true);
            if (ReferenceEquals(_vm, vm) && ReferenceEquals(_debugIntegration, integration))
                _ = RefreshDebugMarkersAsync(allowCompute: true);
            return added;
        }
        var entries = integration.GetClassMethodEntryLocations(vm, type);
        if (entries.Count == 0)
        {
            if (Main is { } main)
                main.StatusMessage = string.Format(Localization.T("No source-mapped methods found for {0} (missing PDB or methods have no sequence points)."), type.Name);
            return 0;
        }
        var settingsVm = BreakpointSettingsViewModel.ForNew(entries[0].SourcePath, entries[0].SourceLine);
        settingsVm.TraceEnabled = true;
        var dialog = await ShowBreakpointSettingsDialogAsync(settingsVm).ConfigureAwait(true);
        if (dialog is null || !dialog.Accepted || dialog.ResultSpec is not { } spec)
            return 0;
        int addedTrace = await integration.AddClassBreakpointsAsync(vm, spec with { Line = 1 }, type).ConfigureAwait(true);
        if (ReferenceEquals(_vm, vm) && ReferenceEquals(_debugIntegration, integration))
            _ = RefreshDebugMarkersAsync(allowCompute: true);
        return addedTrace;
    }

    /// <summary>Starts debugging from the code viewer: ensures the Debugger window and opens Debug Program.</summary>
    public async Task<bool> StartDebuggingAsync()
    {
        var integration = _debugIntegration ?? (TopLevel.GetTopLevel(this) as MainWindow)?.DebugIntegration;
        if (integration is null)
            return false;
        var window = integration.EnsureDebuggerWindow();
        if (window is null)
            return false;
        await window.ShowStartDebuggingDialogAsync().ConfigureAwait(true);
        return true;
    }

    /// <summary>Shows the current debugger statement by navigating this/open documents to its source map line.</summary>
    public async Task<bool> ShowNextStatementAsync()
    {
        if (_debugIntegration is null)
            return false;
        return await _debugIntegration.ShowNextStatementAsync().ConfigureAwait(true);
    }

    /// <summary>Opens the IL/disassembly view for the current document entity.</summary>
    public async Task<bool> GoToDisassemblyAsync()
    {
        if (_debugIntegration is null || _vm is null)
            return false;
        return await _debugIntegration.GoToDisassemblyAsync(_vm, GetContextLine1Based(), GetContextColumn1Based()).ConfigureAwait(true);
    }

    private async void StartDebugging_Click(object? sender, RoutedEventArgs e) =>
        await StartDebuggingAsync();

        /// <summary>Run To Cursor via the active debug integration (temporary DAP breakpoint at the context line).</summary>
    public async Task<bool> RunToCursorAtContextLineAsync()
    {
        if (_vm is null || _debugIntegration is null)
            return false;
        if (!_debugIntegration.IsPaused)
        {
            if (Main is { } main)
                main.StatusMessage = Localization.T("Run To Cursor requires the debugger to be paused.");
            return false;
        }
        bool ok = await _debugIntegration.RunToCursorAsync(_vm, GetContextLine1Based(), GetContextColumn1Based()).ConfigureAwait(true);
        UpdateContextMenuState();
        return ok;
    }

    private async void DebugRunToCursor_Click(object? sender, RoutedEventArgs e) =>
        await RunToCursorAtContextLineAsync();

private void DebugToggleBreakpoint_Click(object? sender, RoutedEventArgs e) =>
        _ = ToggleBreakpointAtContextLineAsync();

    private void DebugAddTracepoint_Click(object? sender, RoutedEventArgs e) =>
        _ = AddTracepointAtContextLineAsync();

    private void DebugEnableDisableBreakpoint_Click(object? sender, RoutedEventArgs e) =>
        _ = ToggleEnableBreakpointAtContextLineAsync();

    private void DebugBreakpointSettings_Click(object? sender, RoutedEventArgs e) =>
        _ = OpenBreakpointSettingsForContextLineAsync();

    private void DebugAddClassBreakpoint_Click(object? sender, RoutedEventArgs e) =>
        _ = AddClassBreakpointAsync(tracepoint: false);

    private void DebugAddClassTracepoint_Click(object? sender, RoutedEventArgs e) =>
        _ = AddClassBreakpointAsync(tracepoint: true);

    private void DebugBreakWhenExceptionThrown_Click(object? sender, RoutedEventArgs e)
    {
        if (_debugIntegration is null)
            return;
        _debugIntegration.ShowExceptionSettings(_vm);
        UpdateContextMenuState();
    }

    private void DebugShowNextStatement_Click(object? sender, RoutedEventArgs e) =>
        _ = ShowNextStatementAsync();

    private void DebugGoToDisassembly_Click(object? sender, RoutedEventArgs e) =>
        _ = GoToDisassemblyAsync();

    private void BookmarkToggle_Click(object? sender, RoutedEventArgs e) =>
        ToggleBookmarkAtContextLine();

    private void BookmarkRemove_Click(object? sender, RoutedEventArgs e) =>
        RemoveBookmarkAtContextLine();

    private void BookmarkPrevious_Click(object? sender, RoutedEventArgs e) =>
        _ = GoToPreviousBookmarkAsync();

    private void BookmarkNext_Click(object? sender, RoutedEventArgs e) =>
        _ = GoToNextBookmarkAsync();

    private void BookmarkClearDocument_Click(object? sender, RoutedEventArgs e)
    {
        Main?.ClearBookmarksInActiveDocument();
        UpdateContextMenuState();
    }

    private void BookmarkShowPanel_Click(object? sender, RoutedEventArgs e) =>
        Main?.ShowBookmarksDockCommand.Execute(null);

    // ---------------------------------------------------------------------
    // Find / Replace / Incremental helpers
    // ---------------------------------------------------------------------

    /// <summary>Opens the normal find bar and focuses the search box.</summary>
    public void OpenFind()
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        _vm.OpenFind();
        FocusFindBox();
    }

    /// <summary>Opens the find bar with the replace row visible (Ctrl+H).</summary>
    public void OpenReplace()
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        _vm.OpenReplace();
        FocusFindBox();
    }

    /// <summary>Enters true incremental search mode (Ctrl+I) starting at the caret.</summary>
    public void OpenIncrementalSearch()
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        _vm.OpenIncrementalSearch();
        FocusIncrementalBox();
    }

    /// <summary>Opens the incremental search box searching backwards from the caret (Ctrl+Shift+I).</summary>
    public void OpenIncrementalSearchBackward()
    {
        if (_vm is null || _vm.IsEditableIl)
            return;
        _vm.OpenIncrementalSearchBackward();
        FocusIncrementalBox();
    }

    private void FocusFindBox()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (FindBox is null)
                return;
            FindBox.Focus();
            FindBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void FocusReplaceBox()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ReplaceBox is null)
                return;
            ReplaceBox.Focus();
            ReplaceBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void FocusIncrementalBox()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IncrementalSearchBox is null)
                return;
            IncrementalSearchBox.Focus();
            IncrementalSearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnFindFocusRequested(object? sender, EventArgs e)
    {
        if (_vm is null)
            return;
        if (_vm.IsIncrementalSearchActive)
            FocusIncrementalBox();
        else if (_vm.IsFindVisible)
            FocusFindBox();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.PropertyName == nameof(CodeDocumentViewModel.IsIncrementalSearchActive) && _vm.IsIncrementalSearchActive)
            FocusIncrementalBox();
        else if (e.PropertyName == nameof(CodeDocumentViewModel.IsFindVisible) && _vm.IsFindVisible && !_vm.IsIncrementalSearchActive)
            FocusFindBox();
        else if (e.PropertyName == nameof(CodeDocumentViewModel.EditableText) && _vm.IsEditableIl)
            _ = RefreshDebugMarkersAsync(allowCompute: true);
        else if (e.PropertyName == nameof(CodeDocumentViewModel.Highlighted))
            RefreshSemanticTokens();
    }

    private void RefreshSemanticTokens()
    {
        var vm = _vm;
        if (vm is null)
            return;
        int generation = ++_semanticGeneration;
        _semanticCts?.Cancel();
        _semanticCts?.Dispose();
        _semanticCts = null;
        if (vm.Kind != CodeDocumentKind.CSharp)
        {
            Code.SemanticTokens = null;
            return;
        }
        var assembly = vm.Assembly;
        var text = vm.Text;
        var others = GetOtherAssemblies();
        var cts = new CancellationTokenSource();
        _semanticCts = cts;
        var token = cts.Token;
        var navigator = _symbolNavigator;
        // Semantic classification builds a Roslyn compilation and must stay off the UI thread so
        // document opening and explorer highlighting remain responsive. Stale results are
        // discarded by generation/text checks, and teardown races are caught inside the worker.
        _ = Task.Run(() =>
        {
            IReadOnlyList<SemanticTokenSpan>? tokens = null;
            try
            {
                tokens = navigator.GetSemanticClassification(assembly, text, others, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                tokens = null;
            }
            if (token.IsCancellationRequested)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _semanticGeneration || token.IsCancellationRequested ||
                    !ReferenceEquals(_vm, vm) || !string.Equals(vm.Text, text, StringComparison.Ordinal))
                    return;
                vm.SemanticTokens = tokens;
            });
        }, token);
    }

    private IReadOnlyList<ReferenceHighlightSpan>? BuildReferenceHighlights(int lineIndex, int columnIndex)
    {
        var vm = _vm;
        if (vm is null || vm.Kind != CodeDocumentKind.CSharp)
            return null;
        var contextNode = vm.Node ?? (vm.EntityToken != 0 ? vm.Assembly.FindNodeByToken(vm.EntityToken) : null);
        return _symbolNavigator.GetSemanticReferenceHighlights(vm.Assembly, contextNode, vm.Text, lineIndex, columnIndex, GetOtherAssemblies());
    }

    private async void Code_ReferenceTapped(object? sender, CodeNavigationRequest e)
    {
        var vm = _vm;
        var main = Main;
        if (vm is null || main is null)
            return;
        bool isReference = false;
        try
        {
            isReference = await Task.Run(() => _symbolNavigator.IsReferencePosition(vm.Assembly, vm.Text, e.LineIndex, e.ColumnIndex, GetOtherAssemblies()));
        }
        catch { isReference = false; }
        if (!isReference)
            return;
        await main.NavigateToSymbolAsync(vm, e.LineIndex, e.ColumnIndex, newTab: false);
    }

    private void Code_UriOpenRequested(object? sender, Uri uri)
    {
        _ = OpenUriAsync(uri);
    }

    private async Task OpenUriAsync(Uri uri)
    {
        try
        {
            if (UriLauncher is not null)
            {
                await UriLauncher(uri);
                return;
            }
            var launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher is not null)
                await launcher.LaunchUriAsync(uri);
        }
        catch
        {
            // Opening URLs is best effort (may be unavailable headless).
        }
    }

    private void OnActiveMatchChanged(object? sender, int index)
    {
        if (_vm is null || index < 0)
            return;
        if (index >= _vm.Matches.Count)
            return;
        Code.ScrollToMatch(index);
        Code.SelectTextMatch(_vm.Matches[index]);
    }

    private void OnCaretNavigationRequested(object? sender, (int Line, int Column) position)
    {
        Code.SetCaret(position.Line - 1, position.Column - 1);
        Code.ScrollToLine(position.Line - 1, center: true);
        Code.Focus();
    }

    private async void Code_NavigationRequested(object? sender, CodeNavigationRequest e)
    {
        var main = Main;
        if (main is null || _vm is null)
            return;
        await main.NavigateToSymbolAsync(_vm, e.LineIndex, e.ColumnIndex);
    }

    private void FindBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.Key == Key.Enter) {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else
                _vm.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) {
            _vm.CloseFind();
            Code.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.F3 && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else
                _vm.FindNext();
            e.Handled = true;
        }
    }

    private void ReplaceBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.Key == Key.Enter) {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else if (!_vm.ReplaceNext())
                _vm.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) {
            _vm.CloseFind();
            Code.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.F3 && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.FindPrevious();
            else
                _vm.FindNext();
            e.Handled = true;
        }
    }

    private void IncrementalBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool forward = _vm.IncrementalSearchForward != shift;
        if (e.Key == Key.Enter) {
            _vm.AcceptIncrementalSearch(forward: forward);
            Code.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.F3) {
            if (ctrl) {
                string? query = _vm.FindQuery;
                _vm.AcceptIncrementalSearch(forward: forward);
                _vm.FindNextSelected(query, forward: forward);
            }
            else {
                _vm.AcceptIncrementalSearch(forward: forward);
            }
            Code.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) {
            _vm.CancelIncrementalSearch(restoreCaret: true);
            Code.Focus();
            e.Handled = true;
        }
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) => _vm?.FindPrevious();
    private void Next_Click(object? sender, RoutedEventArgs e) => _vm?.FindNext();
    private void Close_Click(object? sender, RoutedEventArgs e) => _vm?.CloseFind();
    private void ToggleReplace_Click(object? sender, RoutedEventArgs e) => _vm?.ToggleReplaceMode();
    private void ReplaceNext_Click(object? sender, RoutedEventArgs e) => _vm?.ReplaceNext();
    private void ReplaceAll_Click(object? sender, RoutedEventArgs e) => _vm?.ReplaceAll();

    // ---------------------------------------------------------------------
    // Zoom control
    // ---------------------------------------------------------------------

    private static string FormatZoom(double zoom)
    {
        double rounded = Math.Round(zoom);
        string text = Math.Abs(zoom - rounded) < 0.001
            ? rounded.ToString("0", CultureInfo.InvariantCulture)
            : zoom.ToString("0.##", CultureInfo.InvariantCulture);
        return text + " %";
    }

    private static bool TryParseZoomText(string? text, out double zoom)
    {
        zoom = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        string s = text.Trim();
        if (s.EndsWith("%", StringComparison.Ordinal))
            s = s.Substring(0, s.Length - 1).Trim();
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out zoom) &&
            !double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out zoom))
            return false;
        if (!double.IsFinite(zoom) || zoom < CodeView.MinZoomLevel || zoom > CodeView.MaxZoomLevel)
            return false;
        zoom = Math.Clamp(zoom, CodeView.MinZoomLevel, CodeView.MaxZoomLevel);
        return true;
    }

    private void UpdateZoomBoxText()
    {
        if (ZoomBox is null || Code is null)
            return;
        _suppressZoomBoxEvents = true;
        try {
            ZoomBox.Text = FormatZoom(Code.ZoomLevel);
        }
        finally {
            _suppressZoomBoxEvents = false;
        }
    }

    private void CommitZoomBoxText()
    {
        if (!TryParseZoomText(ZoomBox.Text, out double zoom)) {
            UpdateZoomBoxText();
            return;
        }
        Code.SetZoom(zoom);
        UpdateZoomBoxText();
    }

    private void ZoomBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressZoomBoxEvents)
            return;
        if (ZoomBox.SelectedItem is string item && TryParseZoomText(item, out double zoom)) {
            Code.SetZoom(zoom);
            UpdateZoomBoxText();
        }
    }

    private void ZoomBox_GotFocus(object? sender, RoutedEventArgs e)
    {
        if (_zoomAtFocus is null)
            _zoomAtFocus = Code.ZoomLevel;
    }

    private void ZoomBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        _zoomAtFocus = null;
        UpdateZoomBoxText();
    }

    private void ZoomBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift)
            return;
        if (e.Key == Key.Enter) {
            CommitZoomBoxText();
            Code.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) {
            if (_zoomAtFocus is { } original && Math.Abs(Code.ZoomLevel - original) > 0.001)
                Code.SetZoom(original);
            UpdateZoomBoxText();
            Code.Focus();
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------------
    // Symbol tooltip provider
    // ---------------------------------------------------------------------

    /// <summary>Resolves hover tooltip data for a 0-based document position using the symbol navigator.</summary>
    public SymbolTooltipInfo? BuildSymbolTooltip(int lineIndex, int columnIndex) =>
        BuildSymbolTooltipForView(lineIndex, columnIndex);

    /// <summary>Returns the formatted hover tooltip text for a 0-based document position, or null.</summary>
    public string? GetTooltipForPosition(int lineIndex, int columnIndex) =>
        BuildSymbolTooltipForView(lineIndex, columnIndex)?.Text;

    private SymbolTooltipInfo? BuildSymbolTooltipForView(int lineIndex, int columnIndex)
    {
        if (_vm is null)
            return null;
        if (_vm.Kind == CodeDocumentKind.Baml)
        {
            var spans = _vm.BamlTooltips;
            if (spans is null)
                return null;
            foreach (var span in spans)
            {
                if (span.Line == lineIndex && columnIndex >= span.Column && columnIndex < span.Column + span.Length)
                    return new SymbolTooltipInfo(span.Text, span.Kind, null, null, 0, null, 0, "");
            }
            return null;
        }
        if (_vm.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed))
            return null;
        var contextNode = _vm.Node ?? (_vm.EntityToken != 0 ? _vm.Assembly.FindNodeByToken(_vm.EntityToken) : null);
        var others = Main?.Workspace.Assemblies.Where(a => !ReferenceEquals(a, _vm.Assembly)).ToList();
        var symbol = SymbolTooltipBuilder.Build(_symbolNavigator, _vm.Assembly, contextNode, _vm.Text, lineIndex, columnIndex, others, _showXmlDocumentation);
        return symbol ?? TryBuildNumberLiteralTooltip(lineIndex, columnIndex);
    }

    /// <summary>Hover tooltip for integer number literals (decimal, hex, binary, octal prefixes).</summary>
    private SymbolTooltipInfo? TryBuildNumberLiteralTooltip(int lineIndex, int columnIndex)
    {
        if (_vm is null || _vm.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.Mixed))
            return null;
        var lines = _vm.Highlighted.Lines;
        if (lineIndex < 0 || lineIndex >= lines.Count)
            return null;
        string line = lines[lineIndex] ?? "";
        if (line.Length == 0)
            return null;
        int pos = Math.Clamp(columnIndex, 0, line.Length);
        static bool IsLiteralChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        if ((pos >= line.Length || !IsLiteralChar(line[pos])) && pos > 0 && IsLiteralChar(line[pos - 1]))
            pos--;
        if (pos >= line.Length || !IsLiteralChar(line[pos]))
            return null;
        int start = pos;
        while (start > 0 && IsLiteralChar(line[start - 1]))
            start--;
        int end = pos;
        while (end < line.Length && IsLiteralChar(line[end]))
            end++;
        string token = line.Substring(start, end - start);
        if (token.Length == 0 || !char.IsDigit(token[0]))
            return null;

        string body = token;
        while (body.Length > 0 && (body[^1] is 'u' or 'U' or 'l' or 'L'))
            body = body.Substring(0, body.Length - 1);
        if (body.Length == 0)
            return null;
        bool parsed = false;
        ulong value = 0;
        string kind = "decimal";
        try {
            if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
                parsed = ulong.TryParse(body.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
                kind = "hex";
            }
            else if (body.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) {
                string bits = body.Substring(2);
                parsed = bits.Length > 0 && bits.All(c => c == '0' || c == '1');
                if (parsed) {
                    foreach (char c in bits) {
                        if (value > (ulong.MaxValue >> 1)) { parsed = false; break; }
                        ulong digit = c == '1' ? 1UL : 0UL;
                        value = (value << 1) | digit;
                    }
                }
                kind = "binary";
            }
            else if (body.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) {
                string oct = body.Substring(2);
                parsed = oct.Length > 0 && oct.All(c => c >= '0' && c <= '7');
                if (parsed) {
                    foreach (char c in oct) {
                        if (value > ulong.MaxValue / 8) { parsed = false; break; }
                        value = value * 8 + (ulong)(c - '0');
                    }
                }
                kind = "octal";
            }
            else {
                parsed = ulong.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            }
        }
        catch {
            parsed = false;
        }
        if (!parsed)
            return null;

        var bitsText = new System.Text.StringBuilder();
        if (value == 0) {
            bitsText.Append('0');
        }
        else {
            var temp = value;
            var rev = new Stack<char>();
            while (temp > 0) {
                rev.Push((temp & 1) == 0 ? '0' : '1');
                temp >>= 1;
            }
            while (rev.Count > 0)
                bitsText.Append(rev.Pop());
        }
        string signedNote = value <= int.MaxValue ? "" : string.Format(Localization.T(" (int {0})"), unchecked((int)(uint)value));
        string summary = string.Format(Localization.T("decimal {0}{1} · hex 0x{2} · binary 0b{3}"), value, signedNote, value.ToString("X", System.Globalization.CultureInfo.InvariantCulture), bitsText);
        return new SymbolTooltipInfo(token, string.Format(Localization.T("number literal ({0})"), kind), summary, null, 0, null, 0, "");
    }

    // ---------------------------------------------------------------------
    // Navigation helpers
    // ---------------------------------------------------------------------

    /// <summary>Opens the module entry point in the active language.</summary>
    public Task<bool> GoToEntryPointAsync()
    {
        if (_vm is null)
            return Task.FromResult(false);
        MethodDef? entryPoint;
        try { entryPoint = _vm.Assembly.Module.EntryPoint; }
        catch { entryPoint = null; }
        return GoToSpecialMethodAsync(entryPoint, Localization.T("entry point"));
    }

    /// <summary>Opens the module's global type static constructor (&lt;Module&gt;..cctor).</summary>
    public Task<bool> GoToGlobalCctorAsync()
    {
        if (_vm is null)
            return Task.FromResult(false);
        MethodDef? cctor;
        try { cctor = _vm.Assembly.Module.GlobalType?.FindStaticConstructor(); }
        catch { cctor = null; }
        return GoToSpecialMethodAsync(cctor, Localization.T("global type constructor"));
    }

    private async Task<bool> GoToSpecialMethodAsync(MethodDef? method, string description)
    {
        if (_vm is null)
            return false;
        var main = Main;
        if (main is null)
            return false;
        if (method is null)
        {
            main.StatusMessage = string.Format(Localization.T("{0} has no {1}."), _vm.Assembly.Name, description);
            return false;
        }
        int token = (int)method.MDToken.Raw;
        var node = _vm.Assembly.FindNodeByToken(token);
        if (node is null)
        {
            foreach (var candidate in _vm.Assembly.Tree.DescendantsAndSelf())
            {
                if (ReferenceEquals(candidate.MetadataObject, method) ||
                    (candidate.Token == token && candidate.Kind != AssemblyNodeKind.Namespace))
                {
                    node = candidate;
                    break;
                }
            }
        }
        if (node is null)
        {
            main.StatusMessage = string.Format(Localization.T("Could not find the {0} node in the explorer tree."), description);
            return false;
        }
        var opened = await main.OpenEntityAsync(_vm.Assembly, node, main.SelectedLanguage);
        return opened is not null;
    }

    private void Revert_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { IsEditableIl: true })
            return;
        _vm.EditableText = _vm.Text;
    }

    private MainWindowViewModel? Main =>
        (TopLevel.GetTopLevel(this) as Window)?.DataContext as MainWindowViewModel;

    private AssemblyTreeNode? TargetNode => _vm?.Node ?? Main?.Explorer.SelectedNode?.Node;

    private static bool IsMemberNode(AssemblyTreeNode? node) =>
        node is { Kind: AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field };

    /// <summary>
    /// Member targeted by the right-click/caret context or enclosing member at the caret.
    /// Whole-type documents store the type node, so the document node alone cannot be used.
    /// </summary>
    public AssemblyTreeNode? ResolveContextMemberNode()
    {
        if (_vm is null || _vm.IsEditableIl || _vm.Kind == CodeDocumentKind.Hex)
            return null;
        var target = ResolveContextTarget();
        int contextLine = GetContextLine1Based();
        // Clicking on a nested/type declaration itself has no enclosing member to edit.
        if (target?.Node is { Kind: AssemblyNodeKind.Type } targetType &&
            _vm.TokenLines is { } tokenLines &&
            tokenLines.TryGetValue(targetType.Token, out int typeLine) &&
            typeLine == contextLine)
            return null;
        // Prefer the member whose source line range contains the click over a referenced
        // symbol under the pointer (e.g. clicking a property name inside a method body
        // edits the enclosing method and jumps to the clicked line).
        if (MainWindowViewModel.ResolveDocumentMemberNodeAtLine(_vm, contextLine) is { } enclosing)
            return enclosing;
        if (TryGetContextToken(out _, out var tokenNode) && IsMemberNode(tokenNode))
            return tokenNode;
        if (IsMemberNode(target?.Node))
            return target!.Node;
        if (IsMemberNode(_vm.Node))
            return _vm.Node;
        var selected = Main?.Explorer.SelectedNode?.Node;
        return IsMemberNode(selected) ? selected : null;
    }

    private void EditMethodCSharp_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = ResolveContextMemberNode();
        if (main is null || node is null)
        {
            if (main is not null)
                main.StatusMessage = Localization.T("Select a method, property, field or event in the document or Assembly Explorer to use Edit Method (C#).");
            return;
        }
        var lineOffset = MainWindowViewModel.GetMemberSourceLineOffset(_vm, node.Token, GetContextLine1Based());
        main.RequestCodeEdit(node, methodContext: true, memberLineOffset: lineOffset);
    }

    private void EditClassCSharp_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = GetContainingTypeNode() ?? ResolveContextMemberNode() ?? TargetNode;
        if (main is null || node is null)
            return;
        main.RequestCodeEdit(node, methodContext: false);
    }

    private void AddClassMembersCSharp_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = GetContainingTypeNode() ?? ResolveContextMemberNode() ?? TargetNode;
        if (main is not null && node is not null)
            main.RequestAddClassMembers(node);
    }

    private void AddClassCSharp_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.AddClassCSharpCommand.CanExecute(null) == true)
            main.AddClassCSharpCommand.Execute(null);
    }

    private void EditMethodVB_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = ResolveContextMemberNode();
        if (main is null || node is null)
            return;
        var lineOffset = MainWindowViewModel.GetMemberSourceLineOffset(_vm, node.Token, GetContextLine1Based());
        main.RequestCodeEdit(node, methodContext: true, memberLineOffset: lineOffset, language: DecompilerLanguage.VisualBasic);
    }

    private void EditClassVB_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = GetContainingTypeNode() ?? ResolveContextMemberNode() ?? TargetNode;
        if (main is null || node is null)
            return;
        main.RequestCodeEdit(node, methodContext: false, language: DecompilerLanguage.VisualBasic);
    }

    private void AddClassMembersVB_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = GetContainingTypeNode() ?? ResolveContextMemberNode() ?? TargetNode;
        if (main is not null && node is not null)
            main.RequestAddClassMembers(node, DecompilerLanguage.VisualBasic);
    }

    private void AddClassVB_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.AddClassVBCommand.CanExecute(null) == true)
            main.AddClassVBCommand.Execute(null);
    }

    private void EditAssemblyAttributesVB_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.EditAssemblyAttributesVBCommand.CanExecute(null) == true)
            main.EditAssemblyAttributesVBCommand.Execute(null);
    }

    private void EditIl_Click(object? sender, RoutedEventArgs e)
    {
        if (Main is { } main && _vm is not null)
            _ = main.OpenAssemblyIlEditorAsync(_vm.Assembly);
    }

    private AssemblyTreeNode? ResolveContextMethodNode()
    {
        var node = ResolveContextMemberNode();
        if (node is not { } member)
            return null;
        if (member.Kind == AssemblyNodeKind.Method)
            return member;
        MethodDef? accessor = member.MetadataObject switch
        {
            PropertyDef property => property.GetMethod ?? property.SetMethod,
            EventDef evt => evt.AddMethod ?? evt.RemoveMethod ?? evt.InvokeMethod,
            _ => null,
        };
        if (accessor is null)
            return null;
        return member.Assembly.FindNodeByToken((int)accessor.MDToken.Raw)
            ?? AssemblyTreeLookup.FindNodeByToken(member.Assembly, (int)accessor.MDToken.Raw);
    }

    private void EditIlInstructions_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = ResolveContextMethodNode();
        if (main is not null && node is not null)
        {
            var lineOffset = MainWindowViewModel.GetMemberSourceLineOffset(_vm, node.Token, GetContextLine1Based());
            if (!main.RequestIlInstructions(node, lineOffset))
                main.StatusMessage = Localization.T("Select a method with a CIL body in Assembly Explorer to edit its IL instructions.");
        }
    }

    private void EditAssemblyAttributesCode_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.EditAssemblyAttributesCodeCommand.CanExecute(null) == true)
            main.EditAssemblyAttributesCodeCommand.Execute(null);
    }

    private void MergeWithAssembly_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.MergeWithAssemblyCommand.CanExecute(null) == true)
            main.MergeWithAssemblyCommand.Execute(null);
    }

    private void ConvertNetModuleToAssembly_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.ConvertNetModuleToAssemblyCommand.CanExecute(null) == true)
            main.ConvertNetModuleToAssemblyCommand.Execute(null);
    }

    private void ConvertAssemblyToNetModule_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        if (main?.ConvertAssemblyToNetModuleCommand.CanExecute(null) == true)
            main.ConvertAssemblyToNetModuleCommand.Execute(null);
    }

    private async void ReplaceStub_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = ResolveContextMethodNode();
        if (main is null || node is null)
        {
            if (main is not null)
                main.StatusMessage = Localization.T("Select a method with a CIL body to replace its body with a stub.");
            return;
        }
        var kind = DnSpy.Core.IlStubKind.Default;
        var tag = (sender as MenuItem)?.CommandParameter as string;
        if (!string.IsNullOrEmpty(tag) && Enum.TryParse<DnSpy.Core.IlStubKind>(tag, out var parsed))
            kind = parsed;
        if (!DnSpy.Core.MethodBodyCommands.CanEditMethodBody(node.Assembly, node.Token))
        {
            main.StatusMessage = Localization.T("Select a method with a CIL body to replace its body with a stub.");
            return;
        }
        await main.ReplaceMethodBodyWithStubAsync(node, kind);
    }

    private async void CopyIlBytes_Click(object? sender, RoutedEventArgs e)
    {
        var main = Main;
        var node = ResolveContextMethodNode();
        if (main is null || node is null)
            return;
        var hex = main.TryGetIlBytesHex(node);
        if (hex is null)
        {
            main.StatusMessage = Localization.T("Select a method with a CIL body to copy its IL bytes.");
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(hex);
        main.StatusMessage = string.Format(Localization.T("Copied {0} IL byte(s) as hex."), hex.Length / 2);
    }

    private void GoToMetadataToken_Click(object? sender, RoutedEventArgs e) => OpenGoToTokenDialog();
    private void GoToMetadataTableRow_Click(object? sender, RoutedEventArgs e) => OpenGoToMetadataTableRowDialog();
    private async void GoToTableRowCurrent_Click(object? sender, RoutedEventArgs e)
    {
        if (!TryGetContextToken(out int token, out _)) {
            if (Main is { } main)
                main.StatusMessage = Localization.T("No metadata token at the cursor.");
            return;
        }
        _lastGoToTableRowTask = NavigateToMetadataTokenAsync((uint)token);
        await _lastGoToTableRowTask;
    }

    private async void OpenInNewTab_Click(object? sender, RoutedEventArgs e) => await OpenInNewTabAsync();
    private void EditType_Click(object? sender, RoutedEventArgs e) => RequestEditContainingType();
    private async void CopyMdToken_Click(object? sender, RoutedEventArgs e) => await CopyContextTokenAsync();
    private async void CopyFullName_Click(object? sender, RoutedEventArgs e) => await CopyContextFullNameAsync();
    /// <summary>Analyzes the symbol under the right-click/caret (or containing type) through the main VM.</summary>
    public async Task<bool> AnalyzeContextAsync()
    {
        var main = Main;
        var node = GetContextAnalysisNode();
        if (main is null || node is null) {
            if (main is not null)
                main.StatusMessage = Localization.T("No symbol is available to analyze.");
            return false;
        }
        await main.AnalyzeNodeAsync(node);
        return true;
    }

    private async void AnalyzeContext_Click(object? sender, RoutedEventArgs e) => await AnalyzeContextAsync();
    private void SearchMsdn_Click(object? sender, RoutedEventArgs e) => SearchMsdnForContextSymbol();

    private void Find_Click(object? sender, RoutedEventArgs e) => OpenFind();
    private void Replace_Click(object? sender, RoutedEventArgs e) => OpenReplace();
    private void IncrementalSearch_Click(object? sender, RoutedEventArgs e) => OpenIncrementalSearch();
    private void FindNext_Click(object? sender, RoutedEventArgs e) => _vm?.FindNext();
    private void FindPrevious_Click(object? sender, RoutedEventArgs e) => _vm?.FindPrevious();

    private void GoToLine_Click(object? sender, RoutedEventArgs e) => OpenGoToLineDialog();

    private async void GoToEntryPoint_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && !_vm.IsEditableIl)
            await GoToEntryPointAsync();
    }

    private async void GoToGlobalCctor_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && !_vm.IsEditableIl)
            await GoToGlobalCctorAsync();
    }

    private async void CopySelection_Click(object? sender, RoutedEventArgs e)
    {
        var text = Code.GetCopyText();
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch
        {
            return;
        }
        if (Main is { } main)
            main.StatusMessage = string.Format(Localization.T("Copied {0:N0} character(s) to the clipboard."), text.Length);
    }

    private void SelectAll_Click(object? sender, RoutedEventArgs e) => Code.SelectAll();
}
