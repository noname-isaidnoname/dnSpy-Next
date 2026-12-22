using System.ComponentModel;
using Avalonia.Controls;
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

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, int typeToken, int? memberToken = null, bool addMembersOnly = false, int memberLineOffset = 0)
        : this(new EditCodeWindowViewModel(main, assembly, typeToken, memberToken, addMembersOnly, memberLineOffset))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, string @namespace, string? suggestedName = null)
        : this(new EditCodeWindowViewModel(main, assembly, @namespace, suggestedName))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, NewTypeOptions options)
        : this(new EditCodeWindowViewModel(main, assembly, options))
    {
    }

    public EditCodeWindow(MainWindowViewModel main, LoadedAssembly assembly, CompilationKind kind)
        : this(new EditCodeWindowViewModel(main, assembly, kind))
    {
    }

    private EditCodeWindow(EditCodeWindowViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        _uiReady = true;

        Editor.TextModified += OnEditorTextModified;
        Editor.CaretPositionChanged += OnEditorCaretChanged;
        Editor.CompletionProvider = GetCompletionsAsync;
        Editor.SignatureHelpProvider = GetSignatureHelpAsync;
        Editor.QuickInfoProvider = GetQuickInfoAsync;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;

        UpdateUndoRedoState();
        var caret = Editor.GetCaretPosition();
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
            var p = Editor.GetCaretPosition();
            return $"Ln {p.Line}, Col {p.Column}";
        }
    }

    /// <summary>True when the C# completion popup is currently open.</summary>
    public bool IsCompletionOpen => _uiReady && Editor.IsCompletionOpen;

    /// <summary>Moves the editor caret to a 1-based line/column (used by automation and tests).</summary>
    public void SetCaretPosition(int line, int column)
    {
        if (_uiReady && !_isClosed)
            Editor.SetCaretPosition(line, column);
    }

    /// <summary>Explicitly opens C# completion at the current caret position.</summary>
    public async Task<int> TriggerCompletionAsync()
    {
        if (!_uiReady || _isClosed)
            return 0;
        await Editor.TriggerCompletionAsync();
        return Editor.CompletionItems.Count;
    }

    /// <summary>Selects a completion item by index and accepts it.</summary>
    public bool AcceptCompletion(int? index = null)
    {
        if (!_uiReady || _isClosed || !Editor.IsCompletionOpen)
            return false;
        if (index is { } i)
            Editor.SelectCompletion(i);
        Editor.AcceptCompletion();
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
        get => _uiReady && Editor is not null ? Editor.Text ?? ViewModel.CodeText : ViewModel.CodeText;
        set
        {
            var text = value ?? "";
            ViewModel.CodeText = text;
            if (_uiReady && Editor is not null && !string.Equals(Editor.Text, text, StringComparison.Ordinal))
                Editor.Text = text;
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

    private void CleanupWindow()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;
        _isClosed = true;
        Editor.TextModified -= OnEditorTextModified;
        Editor.CaretPositionChanged -= OnEditorCaretChanged;
        Editor.CompletionProvider = null;
        Editor.SignatureHelpProvider = null;
        Editor.QuickInfoProvider = null;
        Editor.CloseCompletion();
        Editor.DismissSignatureHelp();
        Editor.DismissQuickInfo();
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Dispose();
        if (_gacReferenceDialog is not null)
        {
            try { _gacReferenceDialog.Close(); } catch { }
            _gacReferenceDialog = null;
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
        // The editor text binding can lag the view model by a dispatcher pass; sync it
        // directly so the target line exists before moving the caret.
        string expectedText = ViewModel.CodeText;
        if (!string.Equals(Editor.Text, expectedText, StringComparison.Ordinal))
            Editor.Text = expectedText;
        _navigationApplied = true;
        PositionCaretAtTarget();
        UpdateUndoRedoState();
    }

    private void PositionCaretAtTarget()
    {
        if (ViewModel.Mode != EditCodeMode.AddType && ViewModel.TargetLine > 0)
        {
            int targetColumn = ViewModel.TargetColumn > 0 ? ViewModel.TargetColumn : 1;
            Editor.SetCaretPosition(ViewModel.TargetLine, targetColumn);
        }
        var caret = Editor.GetCaretPosition();
        ViewModel.UpdateCaret(caret.Line, caret.Column);
        Editor.FocusEditor();
    }

    // ---------------------------------------------------------------------
    // Editor / view model events
    // ---------------------------------------------------------------------

    private void OnEditorTextModified(object? sender, EventArgs e)
    {
        if (!_uiReady || _isClosed)
            return;
        ViewModel.ScheduleAutoCompile();
        Dispatcher.UIThread.Post(UpdateUndoRedoState, DispatcherPriority.Background);
    }

    private void OnEditorCaretChanged(object? sender, (int Line, int Column) position)
    {
        if (!_uiReady || _isClosed)
            return;
        ViewModel.UpdateCaret(position.Line, position.Column);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditCodeWindowViewModel.IsModified) or nameof(EditCodeWindowViewModel.IsCompiling) or nameof(EditCodeWindowViewModel.IsAutoCompiling))
            UpdateUndoRedoState();
        if (e.PropertyName == nameof(EditCodeWindowViewModel.SelectedDocument))
        {
            Editor.CloseCompletion();
            Editor.DismissSignatureHelp();
            Editor.DismissQuickInfo();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_uiReady || _isClosed)
                    return;
                var expected = ViewModel.CodeText;
                if (!string.Equals(Editor.Text, expected, StringComparison.Ordinal))
                    Editor.Text = expected;
                ApplyInitialNavigation();
                UpdateUndoRedoState();
            }, DispatcherPriority.Background);
        }
    }

    private void UpdateUndoRedoState()
    {
        if (!_uiReady || _isClosed || UndoButton is null || RedoButton is null || RestoreButton is null)
            return;
        var busy = ViewModel.IsCompiling;
        UndoButton.IsEnabled = !busy && Editor.CanUndo;
        RedoButton.IsEnabled = !busy && Editor.CanRedo;
        RestoreButton.IsEnabled = !busy && ViewModel.IsModified;
    }

    // ---------------------------------------------------------------------
    // Toolbar actions
    // ---------------------------------------------------------------------

    private void Undo_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling)
            return;
        Editor.Undo();
        UpdateUndoRedoState();
    }

    private void Redo_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling)
            return;
        Editor.Redo();
        UpdateUndoRedoState();
    }

    private void Restore_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsCompiling || !ViewModel.HasSource)
            return;
        ViewModel.RestoreSelectedDocument();
        if (!string.Equals(Editor.Text, ViewModel.CodeText, StringComparison.Ordinal))
            Editor.Text = ViewModel.CodeText;
        Editor.GoToLine(1);
        Editor.FocusEditor();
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
            if (!string.Equals(Editor.Text, expected, StringComparison.Ordinal))
                Editor.Text = expected;
        }
        if (item.Line > 0)
        {
            if (item.Column > 0)
                Editor.SetCaretPosition(item.Line, item.Column);
            else
                Editor.GoToLine(item.Line);
            Editor.FocusEditor();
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

        // F4 / F8 and Shift+F4 / Shift+F8 navigate diagnostics.
        if ((e.Key == Key.F8 || e.Key == Key.F4) && !ctrl && !alt)
        {
            e.Handled = true;
            _ = shift ? GoToPreviousDiagnostic() : GoToNextDiagnostic();
            return;
        }

        // The tunnel handler runs before the editor's own key handlers, so give the completion,
        // signature help and quick info popups first refusal on navigation/accept/dismiss keys.
        if (Editor.HandleCompletionKey(e))
            return;

        // Baseline Esc only dismisses popups; it never closes the Edit Code window.
        if (e.Key == Key.Escape)
            e.Handled = true;
    }
}
