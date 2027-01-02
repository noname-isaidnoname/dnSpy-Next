using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.Core.Text;
using Avalonia.Controls;
using DnSpy.App.Services;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

public enum EditCodeMode
{
    EditType,
    AddMembers,
    AddType,
    EditAssembly,
}

/// <summary>
/// Top-level C# "Edit Code" / "Add Class" window backed by the AsmEditor
/// <see cref="DnSpy.Extensions.ICSharpEditorService"/>. Shows a syntax-highlighted editor, a
/// diagnostics panel and Compile / Cancel actions.
/// </summary>
public partial class EditCodeWindow : Window
{
    private bool _uiReady;
    private bool _isClosed;
    private bool _cleanedUp;
    private bool _navigationApplied;
    private AddGacReferenceDialog? _gacReferenceDialog;
    private readonly Dictionary<EditCodeDocumentViewModel, EditableCodeView> _documentViews = new();
    private EditableCodeView? _activeEditor;
    private bool _syncingEditorToViewModel;
    private bool _syncingViewModelToEditor;
    private GoToLineDialog? _activeGoToLineDialog;
    private IReadOnlyList<TextMatch> _findMatches = Array.Empty<TextMatch>();
    private int _findMatchIndex = -1;
    private bool _incrementalForward = true;
    private bool _incrementalWrapped;
    private int _incrementalStartOffset;
    private int _incrementalOriginalLine = 1;
    private int _incrementalOriginalColumn = 1;
    private bool _suppressZoomBoxEvents;
    private double? _zoomAtFocus;

    private EditableCodeView ActiveEditor => _activeEditor ?? Editor;

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, int typeToken, int? memberToken = null, bool addMembersOnly = false, int memberLineOffset = 0, DecompilerLanguage language = DecompilerLanguage.CSharp)
        : this(new EditCodeWindowViewModel(main, assembly, typeToken, memberToken, addMembersOnly, memberLineOffset, language))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, string @namespace, string? suggestedName = null, DecompilerLanguage language = DecompilerLanguage.CSharp)
        : this(new EditCodeWindowViewModel(main, assembly, @namespace, suggestedName, language))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, NewTypeOptions options, DecompilerLanguage language = DecompilerLanguage.CSharp)
        : this(new EditCodeWindowViewModel(main, assembly, options, language))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, CompilationKind kind, DecompilerLanguage language = DecompilerLanguage.CSharp)
        : this(new EditCodeWindowViewModel(main, assembly, kind, language))
    {
    }

    private EditCodeWindow(EditCodeWindowViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        _uiReady = true;
        _activeEditor = Editor;
        AttachEditorEvents(Editor);
        InitializeZoomBox();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;

        UpdateUndoRedoState();
        var caret = ActiveEditor.GetCaretPosition();
        ViewModel.UpdateCaret(caret.Line, caret.Column);

        ViewModel.InitializationTask.ContinueWith(
            _ => Dispatcher.UIThread.Post(OnInitializationCompleted),
            TaskScheduler.Default);
    }

    public EditCodeWindowViewModel ViewModel { get; }

    /// <summary>One-based caret line/column text of the C# editor.</summary>
    public string CaretPositionText
    {
        get
        {
            var p = ActiveEditor.GetCaretPosition();
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Ln {0}, Col {1}"), p.Line, p.Column);
        }
    }

    /// <summary>True when the C# completion popup is currently open.</summary>
    public bool IsCompletionOpen => _uiReady && ActiveEditor.IsCompletionOpen;

    /// <summary>Moves the editor caret to a 1-based line/column (used by automation and tests).</summary>
    public void SetCaretPosition(int line, int column)
    {
        if (_uiReady && !_isClosed)
            ActiveEditor.SetCaretPosition(line, column);
    }

    /// <summary>Explicitly opens C# completion at the current caret position.</summary>
    public async Task<int> TriggerCompletionAsync()
    {
        if (!_uiReady || _isClosed)
            return 0;
        await ActiveEditor.TriggerCompletionAsync();
        return ActiveEditor.CompletionItems.Count;
    }

    /// <summary>Selects a completion item by index and accepts it.</summary>
    public bool AcceptCompletion(int? index = null)
    {
        if (!_uiReady || _isClosed || !ActiveEditor.IsCompletionOpen)
            return false;
        if (index is { } i)
            ActiveEditor.SelectCompletion(i);
        ActiveEditor.AcceptCompletion();
        return true;
    }

    /// <summary>Completes once the source document has been created (or failed to load).</summary>
    public Task InitializationTask => ViewModel.InitializationTask;

    /// <summary>The currently open Add Assembly Reference (GAC) picker, if any.</summary>
    public AddGacReferenceDialog? ActiveGacReferenceDialog => _gacReferenceDialog;

    /// <summary>Text that Ctrl+C on the diagnostics list would copy for the current selection.</summary>
    public string GetSelectedDiagnosticsClipboardText()
    {
        var items = new List<DiagnosticItemViewModel>();
        if (DiagnosticsList.SelectedItems is { } selected)
        {
            foreach (var item in selected)
            {
                if (item is DiagnosticItemViewModel diag && !items.Contains(diag))
                    items.Add(diag);
            }
        }
        if (items.Count == 0 && DiagnosticsList.SelectedItem is DiagnosticItemViewModel current)
            items.Add(current);
        return ViewModel.FormatSelectedDiagnosticsForClipboard(items);
    }

    /// <summary>The current C# source text shown in the editor.</summary>
    public string CodeText
    {
        get => _uiReady && Editor is not null ? ActiveEditor.Text ?? ViewModel.CodeText : ViewModel.CodeText;
        set
        {
            var text = value ?? "";
            ViewModel.CodeText = text;
            if (_uiReady && Editor is not null && !string.Equals(ActiveEditor.Text, text, StringComparison.Ordinal))
                ActiveEditor.Text = text;
            UpdateUndoRedoState();
        }
    }

    /// <summary>
    /// Compiles the current source. Returns true when the changes were applied and the window was
    /// closed; returns false when diagnostics kept the window open (or compilation is unavailable).
    /// </summary>
    public async Task<bool> CompileAsync()
    {
        var applied = await ViewModel.CompileAsync();
        if (applied)
        {
            if (Dispatcher.UIThread.CheckAccess())
                CloseWindow();
            else
                await Dispatcher.UIThread.InvokeAsync(CloseWindow);
        }
        if (!_isClosed)
            UpdateUndoRedoState();
        return applied;
    }

    public void CloseWindow()
    {
        if (_isClosed)
            return;
        _isClosed = true;
        try
        {
            Close();
        }
        catch
        {
            CleanupWindow();
        }
    }

    // ---------------------------------------------------------------------
    // Window / initialization events
    // ---------------------------------------------------------------------

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        ApplyInitialNavigation();
        // Initialization can finish before the window opens (warm decompile cache); the
        // caret/scroll pass must also run against the laid-out view once the window is open.
        if (_navigationApplied && !_isClosed && ViewModel.HasSource)
            PositionCaretAtTarget();
        UpdateUndoRedoState();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        CleanupWindow();
    }

    private void OnInitializationCompleted()
    {
        if (_isClosed)
            return;
        ApplyInitialNavigation();
        UpdateUndoRedoState();
    }

    private void AttachEditorEvents(EditableCodeView view)
    {
        view.TextModified += OnEditorTextModified;
        view.CaretPositionChanged += OnEditorCaretChanged;
        view.CompletionProvider = GetCompletionsAsync;
        view.SignatureHelpProvider = GetSignatureHelpAsync;
        view.QuickInfoProvider = GetQuickInfoAsync;
        view.FindRequested += (_, _) => OpenFind();
        view.ReplaceRequested += (_, _) => OpenReplace();
        view.IncrementalSearchRequested += (_, _) => OpenIncrementalSearch(forward: true);
        view.IncrementalSearchBackwardRequested += (_, _) => OpenIncrementalSearch(forward: false);
        view.GoToLineRequested += (_, _) => OpenGoToLineDialog();
        view.CompileRequested += (_, _) => { if (!ViewModel.IsCompiling) _ = CompileAsync(); };
        view.ZoomLevelChanged += OnEditorZoomChanged;
    }

    private void DetachEditorEvents(EditableCodeView view)
    {
        view.TextModified -= OnEditorTextModified;
        view.CaretPositionChanged -= OnEditorCaretChanged;
        view.CompletionProvider = null;
        view.SignatureHelpProvider = null;
        view.QuickInfoProvider = null;
        view.ZoomLevelChanged -= OnEditorZoomChanged;
        view.CloseCompletion();
        view.DismissSignatureHelp();
        view.DismissQuickInfo();
    }

    private EditableCodeView GetOrCreateDocumentView(EditCodeDocumentViewModel document)
    {
        if (_documentViews.TryGetValue(document, out var existing))
            return existing;
        var view = new EditableCodeView
        {
            Language = ViewModel.EditorCodeLanguage,
            Text = document.Text,
        };
        CopyEditorSettings(ActiveEditor, view);
        view.ZoomLevel = ActiveEditor.ZoomLevel;
        AttachEditorEvents(view);
        _documentViews[document] = view;
        return view;
    }

    private static void CopyEditorSettings(EditableCodeView source, EditableCodeView target)
    {
        target.FontSize = source.FontSize;
        target.EditorFontFamily = source.EditorFontFamily;
        target.ShowLineNumbers = source.ShowLineNumbers;
        target.WordWrap = source.WordWrap;
        target.HighlightCurrentLine = source.HighlightCurrentLine;
        target.TabSize = source.TabSize;
        target.IndentationSize = source.IndentationSize;
        target.ConvertTabsToSpaces = source.ConvertTabsToSpaces;
        target.AllowScrollBelowDocument = source.AllowScrollBelowDocument;
        target.ShowSpaces = source.ShowSpaces;
        target.ShowTabs = source.ShowTabs;
        target.ShowEndOfLine = source.ShowEndOfLine;
        target.EnableHyperlinks = source.EnableHyperlinks;
        target.MouseWheelZoomEnabled = source.MouseWheelZoomEnabled;
        target.LineSeparators = source.LineSeparators;
        target.UseVirtualSpace = source.UseVirtualSpace;
        target.HorizontalScrollBarVisibility = source.HorizontalScrollBarVisibility;
        target.VerticalScrollBarVisibility = source.VerticalScrollBarVisibility;
        target.BlockStructureLineKind = source.BlockStructureLineKind;
        target.SelectionMargin = source.SelectionMargin;
        target.HighlightReferences = source.HighlightReferences;
        target.DisplayUrlsAsHyperlinks = source.DisplayUrlsAsHyperlinks;
        target.WordWrapVisualGlyphs = source.WordWrapVisualGlyphs;
        target.HighlightRelatedKeywords = source.HighlightRelatedKeywords;
        target.BraceMatching = source.BraceMatching;
        target.ShowBlockStructure = source.ShowBlockStructure;
        target.CompressEmptyOrWhitespaceLines = source.CompressEmptyOrWhitespaceLines;
        target.CompressNonLetterLines = source.CompressNonLetterLines;
        target.MinimumLineSpacing = source.MinimumLineSpacing;
        target.GlyphMargin = source.GlyphMargin;
        target.CutOrCopyBlankLineIfNoSelection = source.CutOrCopyBlankLineIfNoSelection;
        target.ForceClearTypeIfNeeded = source.ForceClearTypeIfNeeded;
        target.IsReadOnly = source.IsReadOnly;
    }

    private void SwitchToSelectedDocument()
    {
        if (!_uiReady || _isClosed)
            return;
        var document = ViewModel.SelectedDocument;
        EditableCodeView view;
        if (document is null || !ViewModel.HasSource)
        {
            view = Editor;
            if (!string.Equals(view.Text, ViewModel.CodeText, StringComparison.Ordinal))
                view.Text = ViewModel.CodeText;
        }
        else
        {
            view = GetOrCreateDocumentView(document);
            if (!string.Equals(view.Text, document.Text, StringComparison.Ordinal))
                view.Text = document.Text;
        }
        if (!ReferenceEquals(_activeEditor, view))
        {
            if (_activeEditor is not null)
            {
                _activeEditor.CloseCompletion();
                _activeEditor.DismissSignatureHelp();
                _activeEditor.DismissQuickInfo();
            }
            EditorHost.Children.Clear();
            EditorHost.Children.Add(view);
            _activeEditor = view;
        }
        CopyEditorSettings(Editor, view);
        ApplyViewBindingOverrides(view);
        UpdateZoomBoxText();
    }

    private void ApplyViewBindingOverrides(EditableCodeView view)
    {
        // Extra views are created in code, so mirror the view model's bound editor options.
        view.FontSize = ViewModel.EditorFontSize;
        view.EditorFontFamily = ViewModel.EditorFontFamily;
        view.ShowLineNumbers = ViewModel.ShowLineNumbers;
        view.WordWrap = ViewModel.WordWrap;
        view.HighlightCurrentLine = ViewModel.HighlightCurrentLine;
        view.TabSize = ViewModel.TabSize;
        view.IndentationSize = ViewModel.IndentationSize;
        view.ConvertTabsToSpaces = ViewModel.ConvertTabsToSpaces;
        view.AllowScrollBelowDocument = ViewModel.AllowScrollBelowDocument;
        view.ShowSpaces = ViewModel.ShowSpaces;
        view.ShowTabs = ViewModel.ShowTabs;
        view.ShowEndOfLine = ViewModel.ShowEndOfLine;
        view.EnableHyperlinks = ViewModel.EnableHyperlinks;
        view.MouseWheelZoomEnabled = ViewModel.MouseWheelZoomEnabled;
        view.LineSeparators = ViewModel.LineSeparators;
        view.UseVirtualSpace = ViewModel.UseVirtualSpace;
        view.HorizontalScrollBarVisibility = ViewModel.HorizontalScrollBarVisibility;
        view.VerticalScrollBarVisibility = ViewModel.VerticalScrollBarVisibility;
        view.BlockStructureLineKind = ViewModel.BlockStructureLineKind;
        view.SelectionMargin = ViewModel.SelectionMargin;
        view.HighlightReferences = ViewModel.HighlightReferences;
        view.DisplayUrlsAsHyperlinks = ViewModel.DisplayUrlsAsHyperlinks;
        view.WordWrapVisualGlyphs = ViewModel.WordWrapVisualGlyphs;
        view.HighlightRelatedKeywords = ViewModel.HighlightRelatedKeywords;
        view.BraceMatching = ViewModel.BraceMatching;
        view.ShowBlockStructure = ViewModel.ShowBlockStructure;
        view.CompressEmptyOrWhitespaceLines = ViewModel.CompressEmptyOrWhitespaceLines;
        view.CompressNonLetterLines = ViewModel.CompressNonLetterLines;
        view.MinimumLineSpacing = ViewModel.MinimumLineSpacing;
        view.GlyphMargin = ViewModel.GlyphMargin;
        view.CutOrCopyBlankLineIfNoSelection = ViewModel.CutOrCopyBlankLineIfNoSelection;
        view.ForceClearTypeIfNeeded = ViewModel.ForceClearTypeIfNeeded;
        view.IsReadOnly = ViewModel.IsCompiling;
    }

    private void CleanupWindow()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;
        _isClosed = true;
        DetachEditorEvents(Editor);
        foreach (var view in _documentViews.Values)
        {
            if (!ReferenceEquals(view, Editor))
                DetachEditorEvents(view);
        }
        _documentViews.Clear();
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Dispose();
        if (_gacReferenceDialog is not null)
        {
            try { _gacReferenceDialog.Close(); } catch { }
            _gacReferenceDialog = null;
        }
        if (_activeGoToLineDialog is not null)
        {
            try { _activeGoToLineDialog.Close(); } catch { }
            _activeGoToLineDialog = null;
        }
    }

    private async Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        if (!ViewModel.HasSource)
            return Array.Empty<CSharpCompletionItem>();
        return await ViewModel.GetCompletionsAsync(request.Text, request.Line, request.Column, cancellationToken);
    }

    private async Task<CSharpSignatureHelp?> GetSignatureHelpAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        if (!ViewModel.HasSource)
            return null;
        return await ViewModel.GetSignatureHelpAsync(request.Text, request.Line, request.Column, cancellationToken);
    }

    private async Task<CSharpQuickInfo?> GetQuickInfoAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        if (!ViewModel.HasSource)
            return null;
        return await ViewModel.GetQuickInfoAsync(request.Text, request.Line, request.Column, cancellationToken);
    }

    private void ApplyInitialNavigation()
    {
        if (!_uiReady || _isClosed || _navigationApplied)
            return;
        if (!ViewModel.HasSource)
            return;
        SwitchToSelectedDocument();
        string expectedText = ViewModel.CodeText;
        if (!string.Equals(ActiveEditor.Text, expectedText, StringComparison.Ordinal))
            ActiveEditor.Text = expectedText;
        _navigationApplied = true;
        PositionCaretAtTarget();
        UpdateUndoRedoState();
    }

    private void PositionCaretAtTarget()
    {
        if (ViewModel.Mode != EditCodeMode.AddType && ViewModel.TargetLine > 0)
        {
            int targetColumn = ViewModel.TargetColumn > 0 ? ViewModel.TargetColumn : 1;
            ActiveEditor.SetCaretPosition(ViewModel.TargetLine, targetColumn);
        }
        var caret = ActiveEditor.GetCaretPosition();
        ViewModel.UpdateCaret(caret.Line, caret.Column);
        ActiveEditor.FocusEditor();
    }

    // ---------------------------------------------------------------------
    // Editor / view model events
    // ---------------------------------------------------------------------

    private void OnEditorTextModified(object? sender, EventArgs e)
    {
        if (!_uiReady || _isClosed || sender is not EditableCodeView view || !ReferenceEquals(view, ActiveEditor))
            return;
        if (!_syncingViewModelToEditor)
        {
            _syncingEditorToViewModel = true;
            try
            {
                string text = view.Text ?? string.Empty;
                if (ViewModel.SelectedDocument is { } doc && doc.IsModified)
                {
                    // ViewModel.CodeText setter updates the selected document and resets diagnostics.
                }
                if (!string.Equals(ViewModel.CodeText, text, StringComparison.Ordinal))
                    ViewModel.CodeText = text;
            }
            finally { _syncingEditorToViewModel = false; }
        }
        ViewModel.ScheduleAutoCompile();
        Dispatcher.UIThread.Post(UpdateUndoRedoState, DispatcherPriority.Background);
    }

    private void OnEditorCaretChanged(object? sender, (int Line, int Column) position)
    {
        if (!_uiReady || _isClosed || sender is not EditableCodeView view || !ReferenceEquals(view, ActiveEditor))
            return;
        ViewModel.UpdateCaret(position.Line, position.Column);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditCodeWindowViewModel.IsModified) or nameof(EditCodeWindowViewModel.IsCompiling) or nameof(EditCodeWindowViewModel.IsAutoCompiling))
            UpdateUndoRedoState();
        if (e.PropertyName is nameof(EditCodeWindowViewModel.EditorFontSize) or nameof(EditCodeWindowViewModel.EditorFontFamily) or
            nameof(EditCodeWindowViewModel.ShowLineNumbers) or nameof(EditCodeWindowViewModel.WordWrap) or
            nameof(EditCodeWindowViewModel.HighlightCurrentLine) or nameof(EditCodeWindowViewModel.TabSize) or
            nameof(EditCodeWindowViewModel.IndentationSize) or nameof(EditCodeWindowViewModel.ConvertTabsToSpaces) or
            nameof(EditCodeWindowViewModel.AllowScrollBelowDocument) or nameof(EditCodeWindowViewModel.ShowSpaces) or
            nameof(EditCodeWindowViewModel.ShowTabs) or nameof(EditCodeWindowViewModel.ShowEndOfLine) or
            nameof(EditCodeWindowViewModel.EnableHyperlinks) or nameof(EditCodeWindowViewModel.MouseWheelZoomEnabled) or
            nameof(EditCodeWindowViewModel.ShowZoomControl) or nameof(EditCodeWindowViewModel.LineSeparators) or
            nameof(EditCodeWindowViewModel.UseVirtualSpace) or nameof(EditCodeWindowViewModel.HorizontalScrollBarVisibility) or
            nameof(EditCodeWindowViewModel.VerticalScrollBarVisibility) or nameof(EditCodeWindowViewModel.BlockStructureLineKind) or
            nameof(EditCodeWindowViewModel.SelectionMargin) or nameof(EditCodeWindowViewModel.HighlightReferences) or
            nameof(EditCodeWindowViewModel.DisplayUrlsAsHyperlinks) or nameof(EditCodeWindowViewModel.WordWrapVisualGlyphs) or
            nameof(EditCodeWindowViewModel.HighlightRelatedKeywords) or nameof(EditCodeWindowViewModel.BraceMatching) or
            nameof(EditCodeWindowViewModel.ShowBlockStructure) or nameof(EditCodeWindowViewModel.CompressEmptyOrWhitespaceLines) or
            nameof(EditCodeWindowViewModel.CompressNonLetterLines) or nameof(EditCodeWindowViewModel.MinimumLineSpacing) or
            nameof(EditCodeWindowViewModel.GlyphMargin) or nameof(EditCodeWindowViewModel.CutOrCopyBlankLineIfNoSelection) or
            nameof(EditCodeWindowViewModel.ForceClearTypeIfNeeded) or nameof(EditCodeWindowViewModel.IsCompiling))
        {
            if (_uiReady && !_isClosed)
                ApplyViewBindingOverrides(ActiveEditor);
        }
        if (e.PropertyName == nameof(EditCodeWindowViewModel.CodeText) && !_syncingEditorToViewModel && _uiReady && !_isClosed)
        {
            string expected = ViewModel.CodeText;
            if (!string.Equals(ActiveEditor.Text, expected, StringComparison.Ordinal))
            {
                _syncingViewModelToEditor = true;
                try { ActiveEditor.Text = expected; }
                finally { _syncingViewModelToEditor = false; }
            }
            RefreshFindMatches(selectFirst: false);
        }
        if (e.PropertyName is nameof(EditCodeWindowViewModel.FindQuery) or nameof(EditCodeWindowViewModel.FindMatchCase) or nameof(EditCodeWindowViewModel.FindWholeWord) or nameof(EditCodeWindowViewModel.FindUseRegex))
        {
            if (ViewModel.IsIncrementalSearchActive)
                RefreshIncrementalSearch();
            else if (ViewModel.IsFindBarVisible)
                RefreshFindMatches(selectFirst: true);
        }
        if (e.PropertyName == nameof(EditCodeWindowViewModel.SelectedDocument))
        {
            ActiveEditor.CloseCompletion();
            ActiveEditor.DismissSignatureHelp();
            ActiveEditor.DismissQuickInfo();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_uiReady || _isClosed)
                    return;
                SwitchToSelectedDocument();
                UpdateUndoRedoState();
            }, DispatcherPriority.Background);
        }
    }

    private void UpdateUndoRedoState()
    {
        if (!_uiReady || _isClosed || UndoButton is null || RedoButton is null || RestoreButton is null)
            return;
        var busy = ViewModel.IsCompiling;
        UndoButton.IsEnabled = !busy && ActiveEditor.CanUndo;
        RedoButton.IsEnabled = !busy && ActiveEditor.CanRedo;
        RestoreButton.IsEnabled = !busy && ViewModel.IsModified;
    }

    // ---------------------------------------------------------------------
    // Toolbar actions
    // ---------------------------------------------------------------------

    private void Undo_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling)
            return;
        ActiveEditor.Undo();
        UpdateUndoRedoState();
    }

    private void Redo_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling)
            return;
        ActiveEditor.Redo();
        UpdateUndoRedoState();
    }

    private void Restore_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling || !ViewModel.HasSource)
            return;
        ViewModel.RestoreSelectedDocument();
        if (!string.Equals(ActiveEditor.Text, ViewModel.CodeText, StringComparison.Ordinal))
            ActiveEditor.Text = ViewModel.CodeText;
        ActiveEditor.GoToLine(1);
        ActiveEditor.FocusEditor();
        UpdateUndoRedoState();
    }

    // ---------------------------------------------------------------------
    // Diagnostics actions
    // ---------------------------------------------------------------------

    private void DiagnosticsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _isClosed)
            return;
        if (DiagnosticsList.SelectedItem is DiagnosticItemViewModel item)
            JumpToDiagnostic(item);
    }

    private void DiagnosticsList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!_uiReady || _isClosed)
            return;
        if (DiagnosticsList.SelectedItem is DiagnosticItemViewModel item)
            JumpToDiagnostic(item);
        e.Handled = true;
    }

    private void JumpToDiagnostic(DiagnosticItemViewModel item)
    {
        if (ViewModel.SelectDocumentForDiagnostic(item.FullPath))
        {
            var expected = ViewModel.CodeText;
            if (!string.Equals(ActiveEditor.Text, expected, StringComparison.Ordinal))
                ActiveEditor.Text = expected;
        }
        if (item.Line > 0)
        {
            if (item.Column > 0)
                ActiveEditor.SetCaretPosition(item.Line, item.Column);
            else
                ActiveEditor.GoToLine(item.Line);
            ActiveEditor.FocusEditor();
        }
    }

    /// <summary>Moves to the next visible diagnostic, selecting its row and jumping in the editor.</summary>
    public bool GoToNextDiagnostic() => NavigateDiagnostic(1);

    /// <summary>Moves to the previous visible diagnostic, selecting its row and jumping in the editor.</summary>
    public bool GoToPreviousDiagnostic() => NavigateDiagnostic(-1);

    private bool NavigateDiagnostic(int delta)
    {
        if (!_uiReady || _isClosed)
            return false;
        if (!ViewModel.NavigateDiagnostic(delta))
            return false;
        if (ViewModel.SelectedDiagnostic is { } selected)
        {
            DiagnosticsList.ScrollIntoView(selected);
            JumpToDiagnostic(selected);
        }
        return true;
    }

    private async void CopyAll_Click(object? sender, RoutedEventArgs e)
    {
        await CopyTextToClipboardAsync(ViewModel.FormatDiagnosticsForClipboard());
    }

    private void DiagnosticsList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            return;
        var text = GetSelectedDiagnosticsClipboardText();
        if (text.Length == 0)
            return;
        e.Handled = true;
        _ = CopyTextToClipboardAsync(text);
    }

    private async void DiagnosticHelp_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not DiagnosticItemViewModel item ||
            string.IsNullOrWhiteSpace(item.HelpUri))
            return;
        try
        {
            if (Uri.TryCreate(item.HelpUri, UriKind.Absolute, out var uri))
            {
                var launcher = TopLevel.GetTopLevel(this)?.Launcher;
                if (launcher is not null)
                    await launcher.LaunchUriAsync(uri);
            }
        }
        catch
        {
            // Opening the browser can fail in headless/isolated environments.
        }
    }

    private async Task CopyTextToClipboardAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
                return;
            await clipboard.SetTextAsync(text);
        }
        catch
        {
            // Clipboard access can be unavailable (for example headless without a clipboard).
        }
    }

    // ---------------------------------------------------------------------
    // References / source documents
    // ---------------------------------------------------------------------

    private async void AddAssemblyReference_Click(object? sender, RoutedEventArgs e)
    {
        await ViewModel.PickAndAddAssemblyReferencesAsync();
        UpdateUndoRedoState();
    }

    private void AddGacReference_Click(object? sender, RoutedEventArgs e)
    {
        ShowAddGacReferenceDialog();
    }

    private void ShowAddGacReferenceDialog()
    {
        if (_isClosed)
            return;
        if (_gacReferenceDialog is { IsVisible: true })
        {
            _gacReferenceDialog.Activate();
            return;
        }
        var dialog = new AddGacReferenceDialog();
        _gacReferenceDialog = dialog;
        dialog.Accepted += paths =>
        {
            ViewModel.AddReferencePaths(paths);
            UpdateUndoRedoState();
        };
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_gacReferenceDialog, dialog))
                _gacReferenceDialog = null;
        };
        dialog.Show(this);
    }

    private async void AddSourceCode_Click(object? sender, RoutedEventArgs e)
    {
        await ViewModel.PickAndAddSourceDocumentsAsync();
        UpdateUndoRedoState();
    }

    // ---------------------------------------------------------------------
    // Bottom bar actions / shortcuts
    // ---------------------------------------------------------------------

    private void Compile_Click(object? sender, RoutedEventArgs e)
    {
        _ = CompileAsync();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        CloseWindow();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_uiReady || _isClosed)
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        // Compile shortcuts (baseline Edit Code keys plus Ctrl+Enter/F5) win even while the
        // completion popup is open.
        var ctrlEnter = e.Key == Key.Enter && ctrl;
        var plainFunctionKey = (e.Key is Key.F5 or Key.F6 or Key.F7) && !ctrl && !shift && !alt;
        var ctrlShiftB = e.Key == Key.B && ctrl && shift && !alt;
        var ctrlAltF7 = e.Key == Key.F7 && ctrl && alt && !shift;
        var altF8 = e.Key == Key.F8 && alt && !ctrl && !shift;
        if (ctrlEnter || plainFunctionKey || ctrlShiftB || ctrlAltF7 || altF8)
        {
            e.Handled = true;
            if (!ViewModel.IsCompiling)
                _ = CompileAsync();
            return;
        }

        // Add assembly reference (Ctrl+O), GAC reference (Ctrl+Shift+O), source code (Ctrl+Shift+A).
        if (ctrl && !alt && e.Key == Key.O)
        {
            e.Handled = true;
            if (shift)
                ShowAddGacReferenceDialog();
            else
                _ = ViewModel.PickAndAddAssemblyReferencesAsync();
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.A)
        {
            e.Handled = true;
            _ = ViewModel.PickAndAddSourceDocumentsAsync();
            return;
        }

        // Find / Replace / Incremental / Go To Line shortcuts.
        if (ctrl && !alt && !shift && e.Key == Key.F)
        {
            e.Handled = true;
            OpenFind();
            return;
        }
        if (ctrl && !alt && !shift && e.Key == Key.H)
        {
            e.Handled = true;
            OpenReplace();
            return;
        }
        if (ctrl && !alt && e.Key == Key.I)
        {
            e.Handled = true;
            OpenIncrementalSearch(forward: !shift);
            return;
        }
        if (ctrl && !alt && !shift && e.Key == Key.G)
        {
            e.Handled = true;
            OpenGoToLineDialog();
            return;
        }
        if (!ctrl && !alt && !shift && e.Key == Key.F3)
        {
            e.Handled = true;
            if (ViewModel.IsIncrementalSearchActive)
                AcceptIncrementalSearch(forward: _incrementalForward);
            else
                FindNextMatch(forward: true);
            return;
        }
        if (!ctrl && !alt && shift && e.Key == Key.F3)
        {
            e.Handled = true;
            if (ViewModel.IsIncrementalSearchActive)
                AcceptIncrementalSearch(forward: !_incrementalForward);
            else
                FindNextMatch(forward: false);
            return;
        }

        // F4 / F8 and Shift+F4 / Shift+F8 navigate diagnostics.
        if ((e.Key == Key.F8 || e.Key == Key.F4) && !ctrl && !alt)
        {
            e.Handled = true;
            _ = shift ? GoToPreviousDiagnostic() : GoToNextDiagnostic();
            return;
        }

        // The tunnel handler runs before the editor's own key handlers, so give the completion,
        // signature help and quick info popups first refusal on navigation/accept/dismiss keys.
        if (ActiveEditor.HandleCompletionKey(e))
            return;

        // Esc closes the find/incremental overlays before it is swallowed by the window.
        if (e.Key == Key.Escape)
        {
            if (ViewModel.IsIncrementalSearchActive)
                CancelIncrementalSearch(restoreCaret: true);
            else if (ViewModel.IsFindVisible)
            {
                CloseFindOverlay();
                ActiveEditor.FocusEditor();
            }
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------------
    // Find / Replace / Incremental search / Go to line / Zoom
    // ---------------------------------------------------------------------

    public GoToLineDialog? ActiveGoToLineDialog => _activeGoToLineDialog;

    public void OpenFind() => OpenFind(null);

    public void OpenFind(string? initialQuery)
    {
        if (!_uiReady || _isClosed)
            return;
        if (ViewModel.IsIncrementalSearchActive)
            CancelIncrementalSearch(restoreCaret: true);
        ViewModel.IsReplaceMode = false;
        ViewModel.IsFindVisible = true;
        if (initialQuery is not null)
            ViewModel.FindQuery = initialQuery;
        RefreshFindMatches(selectFirst: true);
        FocusTextBox(EditorFindBox);
    }

    public void OpenReplace() => OpenReplace(null);

    public void OpenReplace(string? initialQuery)
    {
        if (!_uiReady || _isClosed)
            return;
        if (ViewModel.IsIncrementalSearchActive)
            CancelIncrementalSearch(restoreCaret: true);
        ViewModel.IsReplaceMode = true;
        ViewModel.IsFindVisible = true;
        if (initialQuery is not null)
            ViewModel.FindQuery = initialQuery;
        RefreshFindMatches(selectFirst: true);
        FocusTextBox(EditorFindBox);
    }

    private void CloseFindOverlay()
    {
        ViewModel.IsReplaceMode = false;
        ViewModel.IsFindVisible = false;
        ViewModel.IsIncrementalSearchActive = false;
        ViewModel.FindStatus = "";
        _findMatches = Array.Empty<TextMatch>();
        _findMatchIndex = -1;
    }

    private static void FocusTextBox(TextBox? box)
    {
        if (box is null)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void RefreshFindMatches(bool selectFirst)
    {
        string text = ActiveEditor.Text ?? string.Empty;
        string query = ViewModel.FindQuery;
        if (string.IsNullOrEmpty(query))
        {
            _findMatches = Array.Empty<TextMatch>();
            _findMatchIndex = -1;
            ViewModel.FindStatus = "";
            return;
        }
        _findMatches = TextSearch.FindAll(text, query, ViewModel.FindMatchCase, ViewModel.FindWholeWord, ViewModel.FindUseRegex);
        if (_findMatches.Count == 0)
        {
            _findMatchIndex = -1;
            ViewModel.FindStatus = Localization.T("No results");
            return;
        }
        if (selectFirst || _findMatchIndex < 0 || _findMatchIndex >= _findMatches.Count)
            _findMatchIndex = 0;
        else
            _findMatchIndex = Math.Clamp(_findMatchIndex, 0, _findMatches.Count - 1);
        SelectFindMatch(_findMatchIndex);
        UpdateFindStatus();
    }

    private void SelectFindMatch(int index)
    {
        if (index < 0 || index >= _findMatches.Count)
            return;
        var match = _findMatches[index];
        ActiveEditor.SelectAndReveal(match.Start, match.Length);
    }

    private void UpdateFindStatus()
    {
        if (string.IsNullOrEmpty(ViewModel.FindQuery))
        {
            ViewModel.FindStatus = "";
            return;
        }
        if (_findMatches.Count == 0)
        {
            ViewModel.FindStatus = Localization.T("No results");
            return;
        }
        var status = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} of {1}"), Math.Max(0, _findMatchIndex) + 1, _findMatches.Count);
        if (ViewModel.IsIncrementalSearchActive && _incrementalWrapped)
            status += _incrementalForward ? Localization.T(" (wrapped to start)") : Localization.T(" (wrapped to end)");
        ViewModel.FindStatus = status;
    }

    public void FindNext(bool forward = true) => FindNextMatch(forward);

    private void FindNextMatch(bool forward)
    {
        if (_findMatches.Count == 0)
        {
            RefreshFindMatches(selectFirst: true);
            return;
        }
        if (_findMatchIndex < 0 || _findMatchIndex >= _findMatches.Count)
            _findMatchIndex = 0;
        else
            _findMatchIndex = forward
                ? (_findMatchIndex + 1) % _findMatches.Count
                : (_findMatchIndex <= 0 ? _findMatches.Count - 1 : _findMatchIndex - 1);
        SelectFindMatch(_findMatchIndex);
        UpdateFindStatus();
    }

    public bool ReplaceNextMatch() => ReplaceNextCore();

    private bool ReplaceNextCore()
    {
        if (string.IsNullOrEmpty(ViewModel.FindQuery))
            return false;
        if (_findMatches.Count == 0)
            RefreshFindMatches(selectFirst: true);
        if (_findMatches.Count == 0)
            return false;
        int index = _findMatchIndex < 0 || _findMatchIndex >= _findMatches.Count ? 0 : _findMatchIndex;
        var match = _findMatches[index];
        string text = ActiveEditor.Text ?? string.Empty;
        if (match.Start < 0 || match.Length <= 0 || match.Start + match.Length > text.Length)
            return false;
        string replacement = ComputeReplacement(text, match);
        if (!ActiveEditor.ReplaceRange(match.Start, match.Length, replacement))
            return false;
        string newText = ActiveEditor.Text ?? string.Empty;
        _findMatches = TextSearch.FindAll(newText, ViewModel.FindQuery, ViewModel.FindMatchCase, ViewModel.FindWholeWord, ViewModel.FindUseRegex);
        if (_findMatches.Count == 0)
        {
            _findMatchIndex = -1;
            ViewModel.FindStatus = Localization.T("No results");
            return true;
        }
        int next = 0;
        int newPosition = match.Start + replacement.Length;
        for (int i = 0; i < _findMatches.Count; i++)
        {
            if (_findMatches[i].Start >= newPosition)
            {
                next = i;
                break;
            }
        }
        _findMatchIndex = next;
        SelectFindMatch(_findMatchIndex);
        UpdateFindStatus();
        return true;
    }

    public int ReplaceAllMatches() => ReplaceAllCore();

    private int ReplaceAllCore()
    {
        if (string.IsNullOrEmpty(ViewModel.FindQuery))
            return 0;
        string oldText = ActiveEditor.Text ?? "";
        string newText;
        int count;
        if (ViewModel.FindUseRegex)
        {
            if (!TryReplaceAllRegex(oldText, out newText, out count))
                return 0;
        }
        else
        {
            newText = ReplaceAllLiteral(oldText, out count);
        }
        if (count == 0)
            return 0;
        if (!ActiveEditor.ReplaceRange(0, oldText.Length, newText))
            return 0;
        RefreshFindMatches(selectFirst: false);
        return count;
    }

    private static string UnescapeReplacement(string s)
    {
        if (s.IndexOf('\\') < 0)
            return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                i++;
                char n = s[i];
                sb.Append(n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => c });
                if (n is not ('n' or 'r' or 't'))
                    sb.Append(n);
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private string ComputeReplacement(string text, TextMatch match)
    {
        if (!ViewModel.FindUseRegex)
            return ViewModel.ReplaceText ?? "";
        try
        {
            var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
            if (!ViewModel.FindMatchCase)
                options |= RegexOptions.IgnoreCase;
            var pattern = ViewModel.FindWholeWord ? TextSearch.WrapRegexWholeWord(ViewModel.FindQuery) : ViewModel.FindQuery;
            var regex = new Regex(pattern, options);
            var m = regex.Match(text, match.Start);
            if (!m.Success || m.Index != match.Start || m.Length != match.Length)
                return ViewModel.ReplaceText ?? "";
            var replacementPattern = UnescapeReplacement(ViewModel.ReplaceText ?? "");
            return m.Result(replacementPattern);
        }
        catch { return ViewModel.ReplaceText ?? ""; }
    }

    private string ReplaceAllLiteral(string oldText, out int count)
    {
        count = 0;
        string query = ViewModel.FindQuery;
        var comparison = ViewModel.FindMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string replacement = ViewModel.ReplaceText ?? "";
        var sb = new StringBuilder(oldText.Length);
        int position = 0;
        int lastCopied = 0;
        while (position <= oldText.Length - query.Length)
        {
            int found = oldText.IndexOf(query, position, comparison);
            if (found < 0)
                break;
            bool accept = true;
            if (ViewModel.FindWholeWord)
            {
                if (found > 0 && TextSearch.IsIdentifierChar(oldText[found - 1]))
                    accept = false;
                int after = found + query.Length;
                if (after < oldText.Length && TextSearch.IsIdentifierChar(oldText[after]))
                    accept = false;
            }
            if (!accept) { position = found + 1; continue; }
            sb.Append(oldText, lastCopied, found - lastCopied);
            sb.Append(replacement);
            count++;
            position = found + query.Length;
            lastCopied = found + query.Length;
        }
        sb.Append(oldText, lastCopied, oldText.Length - lastCopied);
        return sb.ToString();
    }

    private bool TryReplaceAllRegex(string oldText, out string newText, out int count)
    {
        newText = oldText;
        count = 0;
        try
        {
            var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
            if (!ViewModel.FindMatchCase)
                options |= RegexOptions.IgnoreCase;
            var pattern = ViewModel.FindWholeWord ? TextSearch.WrapRegexWholeWord(ViewModel.FindQuery) : ViewModel.FindQuery;
            var regex = new Regex(pattern, options);
            string replacementPattern = UnescapeReplacement(ViewModel.ReplaceText ?? "");
            var matches = regex.Matches(oldText);
            var sb = new StringBuilder(oldText.Length);
            int lastCopied = 0;
            foreach (Match match in matches)
            {
                if (!match.Success || match.Length == 0)
                    continue;
                sb.Append(oldText, lastCopied, match.Index - lastCopied);
                sb.Append(match.Result(replacementPattern));
                count++;
                lastCopied = match.Index + match.Length;
            }
            if (count == 0)
                return false;
            sb.Append(oldText, lastCopied, oldText.Length - lastCopied);
            newText = sb.ToString();
            return true;
        }
        catch { return false; }
    }

    public void OpenIncrementalSearch(bool forward = true)
    {
        if (!_uiReady || _isClosed)
            return;
        bool wasActive = ViewModel.IsIncrementalSearchActive;
        _incrementalForward = forward;
        _incrementalWrapped = false;
        var (line, col) = ActiveEditor.GetCaretPosition();
        _incrementalStartOffset = ActiveEditor.CaretOffset;
        _incrementalOriginalLine = line;
        _incrementalOriginalColumn = col;
        ViewModel.IsReplaceMode = false;
        ViewModel.IsFindVisible = true;
        ViewModel.IsIncrementalSearchActive = true;
        if (!wasActive)
        {
            ViewModel.FindQuery = "";
            ViewModel.FindStatus = "";
            _findMatches = Array.Empty<TextMatch>();
            _findMatchIndex = -1;
        }
        else
        {
            RefreshIncrementalSearch();
        }
        FocusTextBox(EditorIncrementalSearchBox);
    }

    private void RefreshIncrementalSearch()
    {
        if (!ViewModel.IsIncrementalSearchActive)
            return;
        string query = ViewModel.FindQuery;
        string text = ActiveEditor.Text ?? "";
        if (string.IsNullOrEmpty(query))
        {
            _findMatches = Array.Empty<TextMatch>();
            _findMatchIndex = -1;
            ViewModel.FindStatus = "";
            return;
        }
        bool matchCase = query.Any(char.IsUpper);
        _findMatches = TextSearch.FindAll(text, query, matchCase, wholeWord: false, useRegex: false);
        if (_findMatches.Count == 0)
        {
            _findMatchIndex = -1;
            ViewModel.FindStatus = Localization.T("No results");
            return;
        }
        _incrementalWrapped = false;
        int chosen = -1;
        if (_incrementalForward)
        {
            for (int i = 0; i < _findMatches.Count; i++)
            {
                if (_findMatches[i].Start >= _incrementalStartOffset)
                {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0) { chosen = 0; _incrementalWrapped = true; }
        }
        else
        {
            for (int i = _findMatches.Count - 1; i >= 0; i--)
            {
                if (_findMatches[i].Start < _incrementalStartOffset)
                {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0) { chosen = _findMatches.Count - 1; _incrementalWrapped = true; }
        }
        _findMatchIndex = chosen;
        SelectFindMatch(chosen);
        UpdateFindStatus();
    }

    private void AcceptIncrementalSearch(bool forward)
    {
        if (!ViewModel.IsIncrementalSearchActive)
            return;
        int accepted = _findMatchIndex;
        ViewModel.IsIncrementalSearchActive = false;
        ViewModel.IsFindVisible = false;
        ViewModel.IsReplaceMode = false;
        _incrementalWrapped = false;
        if (_findMatches.Count > 0)
        {
            int next;
            if (accepted < 0)
                next = forward ? 0 : _findMatches.Count - 1;
            else if (forward)
                next = (accepted + 1) % _findMatches.Count;
            else
                next = accepted <= 0 ? _findMatches.Count - 1 : accepted - 1;
            _findMatchIndex = next;
            SelectFindMatch(next);
        }
        UpdateFindStatus();
        ActiveEditor.FocusEditor();
    }

    public void CancelIncrementalSearchForTest(bool restoreCaret = true) => CancelIncrementalSearch(restoreCaret);

    private void CancelIncrementalSearch(bool restoreCaret)
    {
        if (!ViewModel.IsIncrementalSearchActive)
            return;
        ViewModel.IsIncrementalSearchActive = false;
        ViewModel.IsFindVisible = false;
        ViewModel.IsReplaceMode = false;
        _incrementalWrapped = false;
        _findMatches = Array.Empty<TextMatch>();
        _findMatchIndex = -1;
        ViewModel.FindStatus = "";
        if (restoreCaret)
            ActiveEditor.SetCaretPosition(_incrementalOriginalLine, _incrementalOriginalColumn);
        ActiveEditor.FocusEditor();
    }

    public void OpenGoToLineDialog()
    {
        if (!_uiReady || _isClosed)
            return;
        if (_activeGoToLineDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.FocusInput();
            return;
        }
        var (line, _) = ActiveEditor.GetCaretPosition();
        int lineCount = Math.Max(1, (ActiveEditor.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Length);
        var dialog = new GoToLineDialog(line, lineCount);
        _activeGoToLineDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeGoToLineDialog, dialog))
                _activeGoToLineDialog = null;
            if (dialog.Accepted && dialog.ResultLine is { } targetLine)
            {
                if (dialog.ResultColumn is { } targetColumn)
                    ActiveEditor.SetCaretPosition(targetLine, targetColumn);
                else
                    ActiveEditor.GoToLine(targetLine);
                ActiveEditor.FocusEditor();
            }
        };
        dialog.Show(this);
    }

    private void EditorFindBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            FindNextMatch(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindOverlay();
            ActiveEditor.FocusEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            FindNextMatch(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
    }

    private void EditorReplaceBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                FindNextMatch(forward: false);
            else if (!ReplaceNextCore())
                FindNextMatch(forward: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindOverlay();
            ActiveEditor.FocusEditor();
            e.Handled = true;
        }
    }

    private void EditorIncrementalBox_KeyDown(object? sender, KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool forward = _incrementalForward != shift;
        if (e.Key == Key.Enter)
        {
            AcceptIncrementalSearch(forward);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelIncrementalSearch(restoreCaret: true);
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            AcceptIncrementalSearch(ctrl ? forward : forward);
            if (ctrl && !string.IsNullOrWhiteSpace(ViewModel.FindQuery))
                FindNext(forward);
            e.Handled = true;
        }
    }

    private void EditorToggleReplace_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsFindVisible)
            ViewModel.IsReplaceMode = !ViewModel.IsReplaceMode;
        else
            OpenReplace();
    }

    private void EditorFindPrevious_Click(object? sender, RoutedEventArgs e) => FindNextMatch(forward: false);
    private void EditorFindNext_Click(object? sender, RoutedEventArgs e) => FindNextMatch(forward: true);
    private void EditorFindClose_Click(object? sender, RoutedEventArgs e) { CloseFindOverlay(); ActiveEditor.FocusEditor(); }
    private void EditorReplaceNext_Click(object? sender, RoutedEventArgs e) { if (!ReplaceNextCore()) FindNextMatch(forward: true); }
    private void EditorReplaceAll_Click(object? sender, RoutedEventArgs e) => ReplaceAllCore();

    // ---- Editor zoom combo ----
    private void InitializeZoomBox()
    {
        if (EditorZoomBox is null)
            return;
        EditorZoomBox.ItemsSource = CodeView.ZoomPresets.Select(FormatZoom).ToList();
        EditorZoomBox.AddHandler(KeyDownEvent, EditorZoomBox_KeyDown, RoutingStrategies.Tunnel);
        EditorZoomBox.SelectionChanged += EditorZoomBox_SelectionChanged;
        EditorZoomBox.GotFocus += (_, _) => _zoomAtFocus ??= ActiveEditor.ZoomLevel;
        EditorZoomBox.LostFocus += (_, _) => { _zoomAtFocus = null; UpdateZoomBoxText(); };
        UpdateZoomBoxText();
    }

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
            s = s[..^1].Trim();
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out zoom) &&
            !double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out zoom))
            return false;
        if (!double.IsFinite(zoom) || zoom < 20 || zoom > 400)
            return false;
        zoom = Math.Clamp(zoom, 20, 400);
        return true;
    }

    private void UpdateZoomBoxText()
    {
        if (EditorZoomBox is null)
            return;
        _suppressZoomBoxEvents = true;
        try { EditorZoomBox.Text = FormatZoom(ActiveEditor.ZoomLevel); }
        finally { _suppressZoomBoxEvents = false; }
    }

    private void CommitZoomBoxText()
    {
        if (!TryParseZoomText(EditorZoomBox.Text, out double zoom))
        {
            UpdateZoomBoxText();
            return;
        }
        ActiveEditor.SetZoom(zoom);
        UpdateZoomBoxText();
    }

    private void EditorZoomBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressZoomBoxEvents)
            return;
        if (EditorZoomBox.SelectedItem is string item && TryParseZoomText(item, out double zoom))
        {
            ActiveEditor.SetZoom(zoom);
            UpdateZoomBoxText();
        }
    }

    private void EditorZoomBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift)
            return;
        if (e.Key == Key.Enter)
        {
            CommitZoomBoxText();
            ActiveEditor.FocusEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_zoomAtFocus is { } original && Math.Abs(ActiveEditor.ZoomLevel - original) > 0.001)
                ActiveEditor.SetZoom(original);
            UpdateZoomBoxText();
            ActiveEditor.FocusEditor();
            e.Handled = true;
        }
    }

    private void OnEditorZoomChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActiveEditor))
            UpdateZoomBoxText();
    }
}
