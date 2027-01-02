using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Interactive (REPL) tool-window panel bound to one per-language <see cref="ReplSessionViewModel"/>.</summary>
public partial class ReplPanelView : UserControl
{
    private MainWindowViewModel? _vm;
    private ReplSessionViewModel? _session;
    private ContextMenu? _contextMenu;
    private MenuItem? _lineNumbersItem;
    private MenuItem? _wordWrapItem;

    public static readonly StyledProperty<string> LanguageProperty =
        AvaloniaProperty.Register<ReplPanelView, string>(nameof(Language), "C#");

    public string Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    public ReplPanelView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        BuildContextMenu();
        ReplInput.EditorContextMenu = _contextMenu;
        AddHandler(PointerWheelChangedEvent, OnReplPointerWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        OutputHost.ContextMenu = _contextMenu;
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LanguageProperty)
            BindSession();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _vm = DataContext as MainWindowViewModel;
        BindSession();
    }

    private void BindSession()
    {
        if (_session is not null)
        {
            _session.ScriptOutputLines.CollectionChanged -= OnOutputLinesChanged;
            _session.PropertyChanged -= OnSessionPropertyChanged;
        }
        var vm = _vm ?? DataContext as MainWindowViewModel;
        if (vm is null)
        {
            _session = null;
            return;
        }
        _session = string.Equals(Language, "VB", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(Language, "Visual Basic", StringComparison.OrdinalIgnoreCase)
            ? vm.VisualBasicRepl
            : vm.CSharpRepl;
        RootGrid.DataContext = _session;
        if (_session is not null)
        {
            _session.ScriptOutputLines.CollectionChanged += OnOutputLinesChanged;
            _session.PropertyChanged += OnSessionPropertyChanged;
            if (_lineNumbersItem is not null)
                _lineNumbersItem.IsChecked = _session.ReplLineNumbers;
            if (_wordWrapItem is not null)
                _wordWrapItem.IsChecked = _session.ReplWordWrap;
            ReplInput.ApplyOptions(
                _session.ReplUseVirtualSpace,
                _session.ReplHorizontalScrollBar,
                _session.ReplVerticalScrollBar,
                _session.ReplDisplayUrlsAsHyperlinks,
                _session.ReplLineSeparators,
                _session.ReplShowBlockStructure,
                _session.ReplBlockStructureLineKind,
                _session.ReplSelectionMargin,
                _session.ReplGlyphMargin,
                _session.ReplWordWrapVisualGlyphs,
                _session.ReplHighlightReferences,
                _session.ReplHighlightRelatedKeywords,
                _session.ReplBraceMatching,
                _session.ReplCompressEmptyOrWhitespaceLines,
                _session.ReplCompressNonLetterLines,
                _session.ReplMinimumLineSpacing);
            ReplInput.CutOrCopyBlankLineIfNoSelection = _session.ReplCutOrCopyBlankLineIfNoSelection;
            ReplInput.ForceClearTypeIfNeeded = _session.ReplForceClearTypeIfNeeded;
        }
        ApplyOutputScrollBars();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReplSessionViewModel.ReplHorizontalScrollBar) or nameof(ReplSessionViewModel.ReplVerticalScrollBar))
            ApplyOutputScrollBars();
    }

    private void ApplyOutputScrollBars()
    {
        if (_session is null || OutputScroll is null)
            return;
        OutputScroll.HorizontalScrollBarVisibility = _session.ReplHorizontalScrollBar
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        OutputScroll.VerticalScrollBarVisibility = _session.ReplVerticalScrollBar
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
    }

    private void OnOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try { OutputScroll.ScrollToEnd(); } catch { }
        }, DispatcherPriority.Background);
    }

    private void OnReplPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_session is null || (e.KeyModifiers & KeyModifiers.Control) == 0 || !_session.ReplMouseWheelZoom)
            return;
        if (e.Delta.Y > 0)
            _session.ReplZoom = DnSpy.App.Controls.CodeView.GetNextZoomInLevel(_session.ReplZoom);
        else if (e.Delta.Y < 0)
            _session.ReplZoom = DnSpy.App.Controls.CodeView.GetNextZoomOutLevel(_session.ReplZoom);
        e.Handled = true;
    }

    public DnSpy.App.Controls.ReplEditorView Editor => ReplInput;
    public ReplSessionViewModel? Session => _session;

    /// <summary>The REPL context menu (tests/automation).</summary>
    public ContextMenu? ReplContextMenu => _contextMenu;

    public bool ContainsFocus()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
            return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused) || ReferenceEquals(focused, ReplInput);
        return false;
    }

    public bool IsEditorFocused() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
        (ReferenceEquals(focused, ReplInput) || ReplInput.IsVisualAncestorOf(focused));

    private void BuildContextMenu()
    {
        MenuItem Item(string header, Action action, KeyGesture? gesture = null)
        {
            var item = new MenuItem { Header = Localization.T(header) };
            if (gesture is not null)
                item.InputGesture = gesture;
            item.Click += (_, _) => action();
            return item;
        }

        var menu = new ContextMenu();
        menu.Items.Add(Item("Reset", () =>
        {
            if (_session?.ResetScriptCommand.CanExecute(null) == true)
                _session.ResetScriptCommand.Execute(null);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Cut", () => ReplInput.Cut(), new KeyGesture(Key.X, KeyModifiers.Control)));
        menu.Items.Add(Item("Copy", () => ReplInput.Copy(), new KeyGesture(Key.C, KeyModifiers.Control)));
        menu.Items.Add(Item("Copy Code", () => _ = (_session?.CopyCodeAsync() ?? Task.CompletedTask), new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift)));
        menu.Items.Add(Item("Paste", () => ReplInput.Paste(), new KeyGesture(Key.V, KeyModifiers.Control)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save", () => _ = (_session?.SaveTextAsync() ?? Task.CompletedTask), new KeyGesture(Key.S, KeyModifiers.Control)));
        menu.Items.Add(Item("Save Code", () => _ = (_session?.SaveCodeAsync() ?? Task.CompletedTask), new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Shift)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Clear Screen", () =>
        {
            _session?.ClearScriptScreen();
            ReplInput.FocusEditor();
        }, new KeyGesture(Key.L, KeyModifiers.Control)));
        menu.Items.Add(new Separator());
        _lineNumbersItem = Item("Show Line Numbers", () => _session?.ToggleLineNumbers());
        _lineNumbersItem.ToggleType = MenuItemToggleType.CheckBox;
        menu.Items.Add(_lineNumbersItem);
        _wordWrapItem = Item("Word Wrap", () => _session?.ToggleWordWrap());
        _wordWrapItem.ToggleType = MenuItemToggleType.CheckBox;
        ChordGesture.TryAttach(_wordWrapItem, "Ctrl+E, Ctrl+W");
        menu.Items.Add(_wordWrapItem);
        menu.Opening += (_, _) =>
        {
            if (_session is null)
                return;
            if (_lineNumbersItem is not null)
                _lineNumbersItem.IsChecked = _session.ReplLineNumbers;
            if (_wordWrapItem is not null)
                _wordWrapItem.IsChecked = _session.ReplWordWrap;
        };
        _contextMenu = menu;
    }

    private async Task SubmitInputAsync()
    {
        if (_session is null || _session.IsScriptRunning)
            return;
        _session.ScriptCode = ReplInput.Text ?? "";
        if (!string.IsNullOrWhiteSpace(_session.ScriptCode))
            await _session.RunScriptAsync();
        ReplInput.FocusEditor();
    }

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_session is null)
            return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (e.Key == Key.Enter && !alt)
        {
            if (shift)
                return;
            var text = ReplInput.Text ?? _session.ScriptCode;
            if (!ctrl && !_session.IsCompleteSubmission(text))
                return;
            e.Handled = true;
            await SubmitInputAsync();
            return;
        }
        if (e.Key == Key.Escape && !ctrl && !shift && !alt)
        {
            _session.ClearInput();
            e.Handled = true;
            ReplInput.FocusEditor();
            return;
        }
        if (e.Key == Key.Up && alt)
        {
            e.Handled = true;
            if (ctrl)
                _session.ReplHistorySearchPrevious();
            else
                _session.ReplHistoryPrevious();
            ReplInput.SetCaretToEnd();
            return;
        }
        if (e.Key == Key.Down && alt)
        {
            e.Handled = true;
            if (ctrl)
                _session.ReplHistorySearchNext();
            else
                _session.ReplHistoryNext();
            ReplInput.SetCaretToEnd();
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.C)
        {
            e.Handled = true;
            await _session.CopyCodeAsync();
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.L)
        {
            e.Handled = true;
            _session.ClearScriptScreen();
            ReplInput.FocusEditor();
            return;
        }
        if (ctrl && !alt && e.Key == Key.S)
        {
            e.Handled = true;
            if (shift)
                await _session.SaveCodeAsync();
            else
                await _session.SaveTextAsync();
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.W)
        {
            e.Handled = true;
            ReplInput.SelectCurrentWord();
            return;
        }
    }

    private void WordWrap_Click(object? sender, RoutedEventArgs e)
    {
        _session?.SetWordWrap(WordWrapCheck.IsChecked == true);
    }

    private void LineNumbers_Click(object? sender, RoutedEventArgs e)
    {
        _session?.SetLineNumbers(LineNumbersCheck.IsChecked == true);
    }

    private async void SaveRepl_Click(object? sender, RoutedEventArgs e)
    {
        if (_session is not null)
            await _session.SaveTextAsync();
    }

    private async void SaveCode_Click(object? sender, RoutedEventArgs e)
    {
        if (_session is not null)
            await _session.SaveCodeAsync();
    }
}

/// <summary>Displays a multi-chord gesture label (e.g. Ctrl+E, Ctrl+W) on a menu item.</summary>
internal static class ChordGesture
{
    public static void TryAttach(MenuItem item, string text)
    {
        item.InputGesture = null;
        var header = item.Header?.ToString() ?? "";
        item.Header = new ChordMenuHeader(header, text);
    }
}

/// <summary>Header control that renders a label plus a multi-chord shortcut text while keeping
/// Header.ToString() equal to the plain label for automation and menu lookup.</summary>
internal sealed class ChordMenuHeader : StackPanel
{
    private readonly string _label;
    public ChordMenuHeader(string label, string gesture)
    {
        _label = label;
        Orientation = Avalonia.Layout.Orientation.Horizontal;
        Spacing = 18;
        Children.Add(new TextBlock { Text = label });
        Children.Add(new TextBlock
        {
            Text = gesture,
            Opacity = 0.65,
            FontSize = 11,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        });
    }
    public override string ToString() => _label;
}
