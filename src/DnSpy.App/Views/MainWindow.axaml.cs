using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;

namespace DnSpy.App.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _wordWrapChordPending;
    private WordWrapChordTarget _wordWrapChordTarget = WordWrapChordTarget.Document;
    private DispatcherTimer? _wordWrapChordTimer;
    private bool _bookmarkChordPending;
    private DispatcherTimer? _bookmarkChordTimer;
    private bool _syncingFullScreen;
    private bool _explorerClickNewTab;
    private string? _lastExplorerActivatedKey;
    private long _lastExplorerActivatedAt;
    private bool _confirmingClose;
    private bool _forceClose;
    private CodeDocumentViewModel? _tabDragDocument;
    private TabGroupViewModel? _tabDragGroup;
    private TabGroupViewModel? _tabDragTargetGroup;
    private Point _tabDragStartPoint;
    private int _tabDragTargetIndex = -1;
    private bool _tabDragArmed;
    private bool _tabDragInProgress;
    private readonly List<MenuItem> _extensionMenuItems = new();
    private readonly List<Control> _extensionPanelControls = new();
    private readonly List<Button> _extensionPanelButtons = new();
    private readonly List<Button> _extensionToolBarButtons = new();

    private enum WordWrapChordTarget
    {
        Document,
        Repl,
        Output,
    }

    /// <summary>The most recently opened top-level Edit Code window (used by automation and tests).</summary>
    public EditCodeWindow? ActiveEditCodeWindow { get; private set; }

    /// <summary>The most recently opened Save Assembly dialog (used by automation and tests).</summary>
    public SaveAssemblyDialog? ActiveSaveAssemblyDialog { get; private set; }

    /// <summary>The most recently opened Create Assembly / Create NetModule dialog (used by tests).</summary>
    public CreateAssemblyDialog? ActiveCreateAssemblyDialog { get; private set; }

    /// <summary>The most recently opened metadata editor dialog (used by automation and tests).</summary>
    public MetadataEditorDialog? ActiveMetadataDialog { get; private set; }

    /// <summary>The most recently opened Export to Project dialog (used by automation and tests).</summary>
    public ExportToProjectDialog? ActiveExportToProjectDialog { get; private set; }

    /// <summary>The most recently opened Save Module dialog (used by automation and tests).</summary>
    public SaveModuleDialog? ActiveSaveModuleDialog { get; private set; }

    /// <summary>The most recently opened Save Multi-Module dialog (used by automation and tests).</summary>
    public SaveMultiModuleDialog? ActiveSaveMultiModuleDialog { get; private set; }

    /// <summary>The most recently opened interactive Debugger window (used by automation and tests).</summary>
    public DebuggerWindow? ActiveDebuggerWindow { get; private set; }

    /// <summary>The Debug Program dialog opened by Start Without Debugging, if any.</summary>
    public DebugProgramDialog? ActiveDebugProgramDialog { get; private set; }

    /// <summary>The Add Type dialog opened by Add Class (C#) (used by automation and tests).</summary>
    public AddTypeDialog? ActiveAddTypeDialog { get; private set; }

    /// <summary>The most recently opened IL Instructions dialog (used by automation and tests).</summary>
    public IlInstructionsDialog? ActiveIlInstructionsDialog { get; private set; }

    /// <summary>Shared debugger/code-viewer integration service for this window.</summary>
    public DebugCodeIntegrationService? DebugIntegration { get; private set; }

    /// <summary>The main view model currently bound as DataContext (if any).</summary>
    public MainWindowViewModel? ViewModel => _vm;

    public AddTypeDialogViewModel? ActiveAddTypeViewModel => ActiveAddTypeDialog?.ViewModel;

    public WindowsDialog? ActiveWindowsDialog { get; private set; }
    public AboutDialog? ActiveAboutDialog { get; private set; }
    public OpenListDialog? ActiveOpenListDialog { get; private set; }
    public RuntimeAssemblyPickerDialog? ActiveRuntimePickerDialog { get; private set; }
    public StringReferencesDialog? ActiveStringReferencesDialog { get; private set; }

    /// <summary>Accepts the open Add Type dialog (validating its fields) and opens the Edit Code window.</summary>
    public bool ConfirmAddType() => ActiveAddTypeDialog?.Accept() == true;

    public void CancelAddType() => ActiveAddTypeDialog?.Cancel();

    public MainWindow()
    {
        StartupProfiler.Mark("window: InitializeComponent started");
        InitializeComponent();
        StartupProfiler.Mark("window: InitializeComponent finished");
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnTabDragPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnTabDragPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnTabDragPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        ExplorerTree.AddHandler(DragDrop.DragOverEvent, ExplorerTree_DragOver);
        ExplorerTree.AddHandler(DragDrop.DropEvent, ExplorerTree_Drop);
        // TreeViewItem may handle pointer events while completing selection; still open on tap.
        ExplorerTree.AddHandler(TappedEvent, ExplorerTree_Tapped, RoutingStrategies.Bubble, handledEventsToo: true);
        // Row presses are handled by TreeViewItem (selection) and can mark the event handled before
        // it bubbles to the TreeView; tunnel through so selection/expansion happen on press.
        ExplorerTree.AddHandler(PointerPressedEvent, ExplorerTree_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Closing += OnWindowClosing;
        Opened += (_, _) =>
        {
            try { _vm?.NotifyAppLoadedExtensions(); } catch { }
        };
        Closed += (_, _) =>
        {
            try { _vm?.ShutdownExtensions(); } catch { }
            try { DebugIntegration?.Dispose(); } catch { }
            DebugIntegration = null;
            _vm?.Workspace.Dispose();
        };
        PropertyChanged += OnWindowPropertyChanged;
    }

    private void ExplorerTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null)
            return;
        try
        {
            var selected = ExplorerTree.SelectedItems?.OfType<TreeNodeViewModel>().ToList() ?? new List<TreeNodeViewModel>();
            _vm.Explorer.SetSelectedNodes(selected);
        }
        catch { }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClose && _vm?.HasModifiedDocumentsOrAssemblies == true)
        {
            e.Cancel = true;
            if (_confirmingClose || _vm is null)
                return;
            _confirmingClose = true;
            try
            {
                bool close = await _vm.Dialogs.ConfirmAsync(
                    "Close dnSpy",
                    "There are unsaved changes. Close anyway?");
                if (close)
                {
                    _vm.SaveSettings();
                    _forceClose = true;
                    Close();
                }
            }
            finally
            {
                _confirmingClose = false;
            }
            return;
        }
        _vm?.SaveSettings();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.SearchFocusRequested -= OnSearchFocusRequested;
            _vm.SettingsRequested -= OnSettingsRequested;
            _vm.SaveAssemblyAsRequested -= OnSaveAssemblyAsRequested;
            _vm.CreateAssemblyDialogRequested -= OnCreateAssemblyDialogRequested;
            _vm.DebuggerWindowRequested -= OnDebuggerWindowRequested;
            _vm.CodeEditRequested -= OnCodeEditRequested;
            _vm.AddTypeDialogRequested -= OnAddTypeDialogRequested;
            _vm.MetadataDialogRequested -= OnMetadataDialogRequested;
            _vm.IlInstructionsDialogRequested -= OnIlInstructionsDialogRequested;
            _vm.ExportToProjectDialogRequested -= OnExportToProjectDialogRequested;
            _vm.SaveModuleDialogRequested -= OnSaveModuleDialogRequested;
            _vm.SaveMultiModuleDialogRequested -= OnSaveMultiModuleDialogRequested;
            _vm.WindowsDialogRequested -= OnWindowsDialogRequested;
            _vm.AboutDialogRequested -= OnAboutDialogRequested;
            _vm.OpenRuntimeDialogRequested -= OnOpenRuntimeDialogRequested;
            _vm.OpenListDialogRequested -= OnOpenListDialogRequested;
            _vm.StringReferencesDialogRequested -= OnStringReferencesDialogRequested;
            _vm.OpenUrlRequested -= OnOpenUrlRequested;
            _vm.NewWindowRequested -= OnNewWindowRequested;
            _vm.CodeFocusRequested -= OnCodeFocusRequested;
            _vm.ExplorerFocusRequested -= OnExplorerFocusRequested;
            _vm.FullScreenChanged -= OnFullScreenChanged;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
            _vm.ClipboardWriter = null;
        try { DebugIntegration?.Dispose(); } catch { }
        DebugIntegration = null;
        if (_vm is not null)
        {
            DebugIntegration = new DebugCodeIntegrationService(this, _vm);
            _vm.SearchFocusRequested += OnSearchFocusRequested;
            _vm.SettingsRequested += OnSettingsRequested;
            _vm.SaveAssemblyAsRequested += OnSaveAssemblyAsRequested;
            _vm.CreateAssemblyDialogRequested += OnCreateAssemblyDialogRequested;
            _vm.DebuggerWindowRequested += OnDebuggerWindowRequested;
            _vm.CodeEditRequested += OnCodeEditRequested;
            _vm.AddTypeDialogRequested += OnAddTypeDialogRequested;
            _vm.MetadataDialogRequested += OnMetadataDialogRequested;
            _vm.IlInstructionsDialogRequested += OnIlInstructionsDialogRequested;
            _vm.ExportToProjectDialogRequested += OnExportToProjectDialogRequested;
            _vm.SaveModuleDialogRequested += OnSaveModuleDialogRequested;
            _vm.SaveMultiModuleDialogRequested += OnSaveMultiModuleDialogRequested;
            _vm.WindowsDialogRequested += OnWindowsDialogRequested;
            _vm.AboutDialogRequested += OnAboutDialogRequested;
            _vm.OpenRuntimeDialogRequested += OnOpenRuntimeDialogRequested;
            _vm.OpenListDialogRequested += OnOpenListDialogRequested;
            _vm.StringReferencesDialogRequested += OnStringReferencesDialogRequested;
            _vm.OpenUrlRequested += OnOpenUrlRequested;
            _vm.ClipboardWriter = WriteClipboardTextAsync;
            _vm.NewWindowRequested += OnNewWindowRequested;
            _vm.CodeFocusRequested += OnCodeFocusRequested;
            _vm.ExplorerFocusRequested += OnExplorerFocusRequested;
            _vm.FullScreenChanged += OnFullScreenChanged;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.Extensions.ContributionsChanged += OnExtensionContributionsChanged;
            _vm.Extensions.ToolWindowOpenRequested += OnExtensionToolWindowOpenRequested;
        }
        SyncExtensionContributions();
        UpdateTabGroupLayout();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.HasSecondaryTabGroup)
            or nameof(MainWindowViewModel.PrimaryTabGroup)
            or nameof(MainWindowViewModel.SecondaryTabGroup)
            or nameof(MainWindowViewModel.TabGroupOrientation)
            or nameof(MainWindowViewModel.TabGroups))
        {
            UpdateTabGroupLayout();
        }
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedBottomTab))
        {
            foreach (var panel in _extensionPanelControls)
                panel.IsVisible = false;
        }
    }

    private void UpdateTabGroupLayout()
    {
        if (TabGroupGrid is null)
            return;
        TabGroupGrid.Children.Clear();
        TabGroupGrid.RowDefinitions = new RowDefinitions("*");
        TabGroupGrid.ColumnDefinitions = new ColumnDefinitions("*");
        var groups = _vm?.TabGroups;
        if (groups is null || groups.Count == 0)
            return;

        if (groups.Count == 1)
        {
            var single = CreateTabGroupHost(groups[0]);
            Grid.SetRow(single, 0);
            Grid.SetColumn(single, 0);
            TabGroupGrid.Children.Add(single);
            return;
        }

        bool stacked = _vm?.IsHorizontalTabGroups != false;
        var splitterBrush = this.TryFindResource("BorderBrushX", out var brush) ? brush as IBrush : null;
        if (stacked)
        {
            TabGroupGrid.RowDefinitions = new RowDefinitions();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                    TabGroupGrid.RowDefinitions.Add(new RowDefinition(new GridLength(4, GridUnitType.Pixel)));
                TabGroupGrid.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            }
            TabGroupGrid.ColumnDefinitions = new ColumnDefinitions("*");
            for (int i = 0; i < groups.Count; i++)
            {
                int row = i * 2;
                var host = CreateTabGroupHost(groups[i]);
                Grid.SetRow(host, row);
                TabGroupGrid.Children.Add(host);
                if (i < groups.Count - 1)
                {
                    var splitter = CreateTabGroupSplitter(GridResizeDirection.Rows, splitterBrush, i == 0);
                    Grid.SetRow(splitter, row + 1);
                    TabGroupGrid.Children.Add(splitter);
                }
            }
        }
        else
        {
            TabGroupGrid.ColumnDefinitions = new ColumnDefinitions();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                    TabGroupGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(4, GridUnitType.Pixel)));
                TabGroupGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            }
            TabGroupGrid.RowDefinitions = new RowDefinitions("*");
            for (int i = 0; i < groups.Count; i++)
            {
                int column = i * 2;
                var host = CreateTabGroupHost(groups[i]);
                Grid.SetColumn(host, column);
                TabGroupGrid.Children.Add(host);
                if (i < groups.Count - 1)
                {
                    var splitter = CreateTabGroupSplitter(GridResizeDirection.Columns, splitterBrush, i == 0);
                    Grid.SetColumn(splitter, column + 1);
                    TabGroupGrid.Children.Add(splitter);
                }
            }
        }
    }

    private static ContentControl CreateTabGroupHost(TabGroupViewModel group) => new()
    {
        Content = group,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
    };

    private static GridSplitter CreateTabGroupSplitter(GridResizeDirection direction, IBrush? background, bool primary)
    {
        var splitter = new GridSplitter
        {
            ResizeDirection = direction,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            Background = background ?? Brushes.Transparent,
        };
        if (primary)
            splitter.Name = "TabGroupSplitter";
        return splitter;
    }

    private void OnIlInstructionsDialogRequested(object? sender, MainWindowViewModel.IlInstructionsDialogRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveIlInstructionsDialog is { } existing && existing.IsVisible)
        {
            existing.Activate();
            if (!ReferenceEquals(existing.ViewModel.Assembly, request.Assembly) ||
                existing.ViewModel.MethodToken != request.MethodToken)
                _vm.StatusMessage = "Finish or close the open IL Instructions dialog before editing another method.";
            return;
        }
        var dialog = new IlInstructionsDialog(_vm, request.Assembly, request.MethodToken, lineOffset: request.LineOffset);
        dialog.OnAppliedAsync = result => _vm.CompleteIlBodyEditAsync(request, result);
        ActiveIlInstructionsDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveIlInstructionsDialog, dialog))
                ActiveIlInstructionsDialog = null;
        };
        dialog.Show(this);
    }

    private void OnMetadataDialogRequested(object? sender, MainWindowViewModel.MetadataDialogRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveMetadataDialog is { } existing && existing.IsVisible)
        {
            existing.Activate();
            bool sameEntity = ReferenceEquals(existing.ViewModel.Assembly, request.ViewModel.Assembly) &&
                              existing.ViewModel.TargetToken == request.ViewModel.TargetToken &&
                              string.Equals(existing.ViewModel.Title, request.ViewModel.Title, StringComparison.Ordinal);
            if (!sameEntity)
                _vm.StatusMessage = "Finish or close the open metadata dialog before editing another entity.";
            return;
        }
        var dialog = new MetadataEditorDialog(_vm, request.Assembly, request.ViewModel);
        ActiveMetadataDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveMetadataDialog, dialog))
                ActiveMetadataDialog = null;
            _vm?.NotifyMetadataDialogClosed(request.ViewModel);
        };
        dialog.Show(this);
    }

    private void OnExportToProjectDialogRequested(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.CurrentAssembly is not { } assembly)
            return;
        if (ActiveExportToProjectDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var viewModel = new ExportToProjectViewModel(new[] { assembly }, _vm.Dialogs, _vm.BamlDecompiler);
        var dialog = new ExportToProjectDialog(viewModel);
        ActiveExportToProjectDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveExportToProjectDialog, dialog))
                ActiveExportToProjectDialog = null;
        };
        dialog.Show(this);
    }

    private void OnSaveModuleDialogRequested(object? sender, EventArgs e)
    {
        if (_vm?.CurrentAssembly is not { } assembly)
            return;
        if (ActiveSaveModuleDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new SaveModuleDialog(assembly, _vm.Dialogs,
            saveAsync: (asm, path, options) => _vm.SaveAssemblyWithOptionsAsync(asm, path, options));
        ActiveSaveModuleDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveSaveModuleDialog, dialog))
                ActiveSaveModuleDialog = null;
        };
        dialog.Show(this);
    }

    private void OnSaveMultiModuleDialogRequested(object? sender, MainWindowViewModel.SaveMultiModuleRequest request)
    {
        if (_vm is null || request.Assemblies.Count == 0)
            return;
        if (ActiveSaveMultiModuleDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new SaveMultiModuleDialog(request.Assemblies,
            saveAsync: (asm, path, options) => _vm.SaveAssemblyWithOptionsAsync(asm, path, options));
        ActiveSaveMultiModuleDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveSaveMultiModuleDialog, dialog))
                ActiveSaveMultiModuleDialog = null;
        };
        dialog.Show(this);
    }

    private async void OnSettingsRequested(object? sender, EventArgs e)
    {
        if (_vm is null)
            return;
        var dialog = new SettingsDialog(_vm);
        var pageKey = _vm.SettingsRequestedPageKey;
        _vm.SettingsRequestedPageKey = null;
        if (!string.IsNullOrWhiteSpace(pageKey))
            dialog.SelectCategoryByKey(pageKey!);
        await dialog.ShowDialog(this);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || _syncingFullScreen || _vm is null)
            return;
        _syncingFullScreen = true;
        try { _vm.SetFullScreen(WindowState == WindowState.FullScreen); }
        finally { _syncingFullScreen = false; }
    }

    private void OnFullScreenChanged(object? sender, bool fullScreen)
    {
        if (_syncingFullScreen)
            return;
        _syncingFullScreen = true;
        try
        {
            WindowState = fullScreen ? WindowState.FullScreen : WindowState.Normal;
        }
        finally
        {
            _syncingFullScreen = false;
        }
    }

    private void OnWindowsDialogRequested(object? sender, EventArgs e) => ShowWindowsDialog();

    private void OnAboutDialogRequested(object? sender, EventArgs e) => ShowAboutDialog();

    private void OnOpenRuntimeDialogRequested(object? sender, EventArgs e) => ShowRuntimePickerDialog();

    private void OnOpenListDialogRequested(object? sender, EventArgs e) => ShowOpenListDialog();

    private void OnStringReferencesDialogRequested(object? sender, LoadedAssembly assembly) => ShowStringReferencesDialog(assembly);

    private void OnNewWindowRequested(object? sender, EventArgs e)
    {
        if (_vm is null)
            return;
        var newVm = new MainWindowViewModel(_vm.SettingsService);
        var window = new MainWindow { DataContext = newVm };
        newVm.Dialogs = new AvaloniaFileDialogService(window);
        window.Show();
    }

    private void OnCodeFocusRequested(object? sender, EventArgs e) => FocusActiveCodeView();

    private void OnExplorerFocusRequested(object? sender, EventArgs e)
    {
        ExplorerTree.Focus();
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } node)
            node.IsSelected = true;
    }

    private void ShowWindowsDialog()
    {
        if (_vm is null)
            return;
        if (ActiveWindowsDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            existing.RefreshEntries();
            return;
        }
        var dialog = new WindowsDialog(_vm);
        ActiveWindowsDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveWindowsDialog, dialog))
                ActiveWindowsDialog = null;
        };
        dialog.Show(this);
    }

    private void ShowAboutDialog()
    {
        if (_vm is null)
            return;
        if (ActiveAboutDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new AboutDialog(_vm);
        ActiveAboutDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveAboutDialog, dialog))
                ActiveAboutDialog = null;
        };
        dialog.Show(this);
    }

    private void ShowRuntimePickerDialog()
    {
        if (_vm is null)
            return;
        if (ActiveRuntimePickerDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new RuntimeAssemblyPickerDialog();
        ActiveRuntimePickerDialog = dialog;
        dialog.Accepted += paths => _ = _vm.OpenAssemblyPathsAsync(paths);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveRuntimePickerDialog, dialog))
                ActiveRuntimePickerDialog = null;
        };
        dialog.Show(this);
    }

    private void ShowOpenListDialog()
    {
        if (_vm is null)
            return;
        if (ActiveOpenListDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new OpenListDialog(_vm, _vm.Dialogs);
        ActiveOpenListDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveOpenListDialog, dialog))
                ActiveOpenListDialog = null;
        };
        dialog.Show(this);
    }

    private void ShowStringReferencesDialog(LoadedAssembly assembly)
    {
        if (_vm is null)
            return;
        if (ActiveStringReferencesDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new StringReferencesDialog(_vm, assembly);
        ActiveStringReferencesDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveStringReferencesDialog, dialog))
                ActiveStringReferencesDialog = null;
        };
        dialog.Show(this);
    }

    private void OnCreateAssemblyDialogRequested(object? sender, MainWindowViewModel.CreateAssemblyDialogRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveCreateAssemblyDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new CreateAssemblyDialog(_vm, request.NetModule);
        ActiveCreateAssemblyDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveCreateAssemblyDialog, dialog))
                ActiveCreateAssemblyDialog = null;
        };
        dialog.Show(this);
    }

    private async void OnSaveAssemblyAsRequested(object? sender, EventArgs e)
    {
        if (_vm?.CurrentAssembly is not { } assembly)
            return;
        var dialog = new SaveAssemblyDialog(_vm, assembly);
        ActiveSaveAssemblyDialog = dialog;
        try
        {
            await dialog.ShowDialog(this);
        }
        finally
        {
            if (ReferenceEquals(ActiveSaveAssemblyDialog, dialog))
                ActiveSaveAssemblyDialog = null;
        }
    }

    private void OnDebuggerWindowRequested(object? sender, EventArgs e)
    {
        if (_vm is null)
            return;
        if (ActiveDebuggerWindow is { } existing)
        {
            DebugIntegration?.AttachDebuggerWindow(existing, syncStoreToViewModel: true);
            existing.Activate();
            return;
        }
        var debuggerSettings = _vm.BuildDebuggerSettingsOptions();
        var options = new DnSpy.Extensions.DebuggerWindowOptions(debuggerSettings)
        {
            StopAtEntryDefault = _vm.DebuggerStopAtEntryDefault,
        };
        var window = new DebuggerWindow(_vm, _vm.CurrentAssembly, options);
        window.ViewModel.StopAtEntry = _vm.DebuggerStopAtEntryDefault;
        ActiveDebuggerWindow = window;
        DebugIntegration?.AttachDebuggerWindow(window, syncStoreToViewModel: true);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveDebuggerWindow, window))
                ActiveDebuggerWindow = null;
        };
        window.Show(this);
    }

    private void OnAddTypeDialogRequested(object? sender, MainWindowViewModel.AddTypeDialogRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveAddTypeDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new AddTypeDialog(new AddTypeDialogViewModel(
            request.Namespaces, request.DefaultNamespace, request.SuggestedName ?? ""));
        ActiveAddTypeDialog = dialog;
        dialog.Accepted += (_, _) =>
        {
            if (_vm is not null && !string.IsNullOrEmpty(_vm.StatusMessage))
                _vm.StatusMessage = $"Creating {dialog.ViewModel.KindName} {dialog.ViewModel.Namespace}{(string.IsNullOrEmpty(dialog.ViewModel.Namespace) ? "" : ".")}{dialog.ViewModel.Name}…";
            _vm?.OpenAddTypeEditor(request.Assembly, dialog.ViewModel.GetOptions());
        };
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveAddTypeDialog, dialog))
                ActiveAddTypeDialog = null;
        };
        dialog.Show(this);
    }

    private void OnCodeEditRequested(object? sender, MainWindowViewModel.CodeEditRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveEditCodeWindow is { IsVisible: true } existing)
        {
            // A second request must not stack another editor behind the open one (which reads
            // as "nothing happened"). Reuse the open window for the same target; for a
            // different target, surface the open editor instead of silently ignoring the click.
            existing.Activate();
            var existingVm = existing.ViewModel;
            bool sameAddType = !existingVm.IsAddType || (request.NewTypeOptions is not null
                ? Equals(existingVm.AddTypeOptions, request.NewTypeOptions)
                : existingVm.AddTypeOptions is { } existingOptions &&
                  existingOptions.Namespace == (request.Namespace ?? "") &&
                  existingOptions.Name == (request.SuggestedName ?? "NewClass"));
            bool sameTarget = ReferenceEquals(existingVm.Assembly, request.Assembly) &&
                              existingVm.TypeToken == request.TypeToken &&
                              existingVm.MemberToken == request.MemberToken &&
                              existingVm.SourceLineOffset == request.MemberLineOffset &&
                              existingVm.IsAddMembers == request.AddMembersOnly &&
                              existingVm.IsEditAssembly == request.EditAssembly &&
                              existingVm.IsAddType == (request.NewTypeOptions is not null || request.IsAddType) &&
                              sameAddType;
            if (!sameTarget && !existingVm.IsModified)
            {
                existing.CloseWindow();
            }
            else
            {
                if (!sameTarget)
                    _vm.StatusMessage = "Finish or close the open Edit Code window before editing another target.";
                return;
            }
        }
        var window = request.NewTypeOptions is not null
            ? new EditCodeWindow(_vm, request.Assembly, request.NewTypeOptions)
            : request.EditAssembly
                ? new EditCodeWindow(_vm, request.Assembly, CompilationKind.EditAssembly)
                : request.IsAddType
                    ? new EditCodeWindow(_vm, request.Assembly, request.Namespace, request.SuggestedName)
                    : new EditCodeWindow(_vm, request.Assembly, request.TypeToken, request.MemberToken, request.AddMembersOnly, request.MemberLineOffset);
        ActiveEditCodeWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveEditCodeWindow, window))
                ActiveEditCodeWindow = null;
        };
        window.Show(this);
    }

    private async Task WriteClipboardTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    private void OnOpenUrlRequested(object? sender, string url) => _ = OpenUrlAsync(url);

    private void OnSearchFocusRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => SearchPanelHost.FocusSearchBox(), DispatcherPriority.Input);
    }

    private bool IsPanelContextActive(BottomDockTab tab, Control? panel)
    {
        if (_vm is null || !_vm.IsBottomDockVisible || _vm.SelectedBottomTab != tab)
            return false;
        if (panel is ReplPanelView repl && repl.ContainsFocus())
            return true;
        if (panel is OutputPanelView output && output.ContainsFocus())
            return true;
        if (panel is SearchPanelView search && search.ContainsFocus())
            return true;
        if (panel is AnalyzerPanelView analyzer && analyzer.ContainsFocus())
            return true;
        if (panel is BookmarksPanelView bookmarks && bookmarks.ContainsFocus())
            return true;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is Control control)
        {
            if (control is TextBox || control.FindAncestorOfType<CodeDocumentView>() is not null ||
                control.FindAncestorOfType<DnSpy.App.Controls.EditableCodeView>() is not null ||
                control.FindAncestorOfType<Window>() is not null)
                return false;
        }
        return true;
    }

    private static bool IsCtrl(KeyEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Control);
    private static bool IsShift(KeyEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Shift);
    private static bool IsAlt(KeyEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Alt);

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        var ctrl = IsCtrl(e);
        var shift = IsShift(e);
        var alt = IsAlt(e);

        // Bookmark Ctrl+K chords: Ctrl+K, Ctrl+N/P/K/T/L/W/E (also accepted without the second Ctrl).
        if (_bookmarkChordPending)
        {
            _bookmarkChordPending = false;
            _bookmarkChordTimer?.Stop();
            bool noAlt = !alt;
            bool secondCtrlOrNone = e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control;
            bool handled = false;
            if (noAlt && secondCtrlOrNone)
            {
                switch (e.Key)
                {
                    case Key.N:
                        Execute(_vm.NextBookmarkCommand, null);
                        handled = true;
                        break;
                    case Key.P:
                        Execute(_vm.PreviousBookmarkCommand, null);
                        handled = true;
                        break;
                    case Key.K:
                    case Key.T:
                        Execute(_vm.ToggleBookmarkCommand, null);
                        handled = true;
                        break;
                    case Key.L:
                    case Key.C:
                        Execute(_vm.RemoveAllBookmarksCommand, null);
                        handled = true;
                        break;
                    case Key.W:
                        _vm.ShowBottomDock(BottomDockTab.Bookmarks);
                        handled = true;
                        break;
                    case Key.E:
                        Execute(_vm.ToggleEnableBookmarkCommand, null);
                        handled = true;
                        break;
                }
            }
            if (handled)
            {
                e.Handled = true;
                return;
            }
        }
        if (ctrl && !shift && !alt && e.Key == Key.K && !IsTextEditingFocused())
        {
            _bookmarkChordPending = true;
            EnsureBookmarkChordTimer();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.F2)
        {
            var focusedElement = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            bool explorerFocused = focusedElement is not null &&
                (ReferenceEquals(focusedElement, ExplorerTree) || ExplorerTree.IsVisualAncestorOf(focusedElement));
            if (explorerFocused)
                _vm.ToggleBookmarkAtSelectedExplorerNode();
            else
                Execute(_vm.ToggleBookmarkCommand, null);
            e.Handled = true;
            return;
        }
        if (!ctrl && shift && !alt && e.Key == Key.F2)
        {
            Execute(_vm.PreviousBookmarkCommand, null);
            e.Handled = true;
            return;
        }

        if (ctrl && shift && !alt && e.Key == Key.O)
        {
            Execute(_vm.OpenRuntimeAssemblyCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.T)
        {
            Execute(_vm.NewTabCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.F4)
        {
            _ = ConfirmCloseDocumentAsync(_vm.ActiveDocument);
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.P)
        {
            _vm.Explorer.CollapseAll();
            e.Handled = true;
            return;
        }
        if (shift && alt && !ctrl && e.Key == Key.Enter)
        {
            Execute(_vm.ToggleFullScreenCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.D0)
        {
            Execute(_vm.FocusCodeViewCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.L)
        {
            Execute(_vm.FocusAssemblyExplorerCommand, null);
            e.Handled = true;
            return;
        }
        if (!ctrl && alt && !shift && e.Key == Key.D2)
        {
            _vm.ShowBottomDock(BottomDockTab.Output);
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.N)
        {
            _vm.ShowBottomDock(BottomDockTab.Scripting);
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.R)
        {
            Execute(_vm.AnalyzeSelectedCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.E)
        {
            _ = ShowExceptionSettingsDialogAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.U)
        {
            _ = ShowModulesDialogAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.P)
        {
            _ = ShowAttachToProcessDialogAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.B)
        {
            EnsureDebuggerWindow()?.Activate();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.F5)
        {
            _ = StartWithoutDebuggingAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.F9)
        {
            _ = DebugDeleteAllBreakpointsAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.F9)
        {
            _ = ToggleEnableBreakpointAtCaretAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F9)
        {
            _ = ToggleBreakpointAtCaretAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && shift && !alt && e.Key == Key.F9)
        {
            _ = DebugDeleteAllBreakpointsAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F10)
        {
            _ = DebugStepOverAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F11)
        {
            _ = DebugStepIntoAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && shift && !alt && e.Key == Key.F11)
        {
            _ = DebugStepOutAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && shift && !alt && e.Key == Key.F5)
        {
            _ = DebugStopAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.F5)
        {
            _ = DebugRestartAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && alt && e.Key is Key.Pause or Key.Cancel)
        {
            _ = DebugPauseAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && alt && e.Key == Key.Multiply)
        {
            _ = ShowNextStatementAsync();
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.Back && !IsTextEditingFocused() && _vm.GoBackCommand.CanExecute(null))
        {
            Execute(_vm.GoBackCommand, null);
            e.Handled = true;
            return;
        }

        if (_wordWrapChordPending)
        {
            _wordWrapChordPending = false;
            _wordWrapChordTimer?.Stop();
            if (ctrl && !shift && !alt && e.Key == Key.W)
            {
                if (_wordWrapChordTarget == WordWrapChordTarget.Repl)
                {
                    _vm.ToggleReplWordWrap();
                    e.Handled = true;
                    return;
                }
                if (_wordWrapChordTarget == WordWrapChordTarget.Output)
                {
                    _vm.Output.WordWrap = !_vm.Output.WordWrap;
                    e.Handled = true;
                    return;
                }
                if (_vm.ActiveDocument is { IsEditableIl: false })
                {
                    _vm.ToggleWordWrapCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
            }
            _wordWrapChordTarget = WordWrapChordTarget.Document;
        }

        if (ctrl && !shift && !alt && e.Key == Key.L)
        {
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            {
                _vm.ClearScriptScreen();
                e.Handled = true;
                return;
            }
            if (IsPanelContextActive(BottomDockTab.Output, OutputPanelHost))
            {
                if (_vm.ClearOutputCommand.CanExecute(null))
                    _vm.ClearOutputCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (ctrl && !alt && e.Key == Key.Z && !IsTextEditingFocused())
        {
            var activeDoc = _vm.ActiveDocument;
            if (shift)
            {
                if (activeDoc is { IsEditableIl: false } && activeDoc.CanRedoTextEdit)
                {
                    activeDoc.RedoTextEdit();
                    e.Handled = true;
                    return;
                }
                if (_vm.RedoMetadataEditCommand.CanExecute(null))
                {
                    _vm.RedoMetadataEditCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
            }
            else
            {
                if (activeDoc is { IsEditableIl: false } && activeDoc.CanUndoTextEdit)
                {
                    activeDoc.UndoTextEdit();
                    e.Handled = true;
                    return;
                }
                if (_vm.UndoMetadataEditCommand.CanExecute(null))
                {
                    _vm.UndoMetadataEditCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
            }
        }
        if (ctrl && !shift && !alt && e.Key == Key.Y && !IsTextEditingFocused())
        {
            var activeDoc = _vm.ActiveDocument;
            if (activeDoc is { IsEditableIl: false } && activeDoc.CanRedoTextEdit)
            {
                activeDoc.RedoTextEdit();
                e.Handled = true;
                return;
            }
            if (_vm.RedoMetadataEditCommand.CanExecute(null))
            {
                _vm.RedoMetadataEditCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (!ctrl && !shift && alt && e.Key == Key.Enter && !IsTextEditingFocused())
        {
            var metadataNode = _vm.ResolveMetadataShortcutNode();
            if (_vm.RequestEditMetadataForNode(metadataNode))
            {
                e.Handled = true;
                return;
            }
        }
        if (!ctrl && !shift && !alt && e.Key == Key.Delete && !IsTextEditingFocused() &&
            !IsPanelContextActive(BottomDockTab.Analyzer, AnalyzerPanelHost) &&
            !IsPanelContextActive(BottomDockTab.Bookmarks, BookmarksPanelHost))
        {
            var deleteNode = _vm.ResolveMetadataShortcutNode();
            if (deleteNode is not null && deleteNode.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or
                AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event or
                AssemblyNodeKind.Resource or AssemblyNodeKind.Namespace)
            {
                _ = _vm.DeleteMetadataNodeForNodeAsync(deleteNode);
                e.Handled = true;
                return;
            }
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F2)
        {
            var focusedElement = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            bool explorerFocused = focusedElement is not null &&
                (ReferenceEquals(focusedElement, ExplorerTree) || ExplorerTree.IsVisualAncestorOf(focusedElement));
            if (!explorerFocused && _vm.ActiveDocument is not null && !IsTextEditingFocused() &&
                _vm.NextBookmarkCommand.CanExecute(null))
            {
                Execute(_vm.NextBookmarkCommand, null);
                e.Handled = true;
                return;
            }
            Execute(_vm.RenameSelectedCommand, null);
            e.Handled = true;
            return;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F6)
        {
            Execute(_vm.EditAssemblyIlCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.E)
        {
            // Prefer the member at the caret in the active code view (whole-type documents
            // store the type node, so the document node alone would open Edit Class instead);
            // fall back to Edit Class when no member context is available.
            var command = _vm.EditMethodCSharpCommand.CanExecute(null)
                ? _vm.EditMethodCSharpCommand
                : _vm.EditClassCSharpCommand;
            if (command.CanExecute(null))
                Execute(command, null);
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && e.Key == Key.D)
        {
            if (_vm.ActiveDocument is { IsEditableIl: false } && FindActiveCodeView() is { } codeView)
            {
                if (shift)
                    codeView.OpenGoToMetadataTableRowDialog();
                else
                    codeView.OpenGoToTokenDialog();
                e.Handled = true;
                return;
            }
        }
        if (ctrl && !shift && !alt && e.Key == Key.H)
        {
            if (_vm.ActiveDocument is { IsEditableIl: false } docReplace)
            {
                docReplace.OpenReplace();
                e.Handled = true;
                return;
            }
        }
        if (ctrl && !shift && !alt && e.Key == Key.I)
        {
            if (_vm.ActiveDocument is { IsEditableIl: false } docIncremental)
            {
                docIncremental.OpenIncrementalSearch();
                e.Handled = true;
                return;
            }
        }
        if (ctrl && shift && !alt && e.Key == Key.S)
        {
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            {
                _ = _vm.SaveReplCodeAsync();
                e.Handled = true;
                return;
            }
            if (_vm.SaveAllCommand.CanExecute(null))
                Execute(_vm.SaveAllCommand, null);
            else
                Execute(_vm.SaveAssemblyAsCommand, null);
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.S)
        {
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            {
                _ = _vm.SaveReplTextAsync();
                e.Handled = true;
                return;
            }
            if (IsPanelContextActive(BottomDockTab.Output, OutputPanelHost))
            {
                _ = _vm.SaveOutputAsync();
                e.Handled = true;
                return;
            }
            if (_vm.SaveAssemblyIlCommand.CanExecute(null))
            {
                _vm.SaveAssemblyIlCommand.Execute(null);
                e.Handled = true;
            }
            else if (_vm.ActiveDocument is { IsEditableIl: true })
            {
                _vm.StatusMessage = "No IL changes to assemble. Edit the IL first.";
                e.Handled = true;
            }
            else if (_vm.ActiveDocument is not null)
            {
                _ = _vm.SaveActiveCodeAsync();
                e.Handled = true;
            }
            else
            {
                _vm.StatusMessage = "Open a document to save code.";
                e.Handled = true;
            }
            return;
        }

        if (ctrl && !shift && !alt && e.Key == Key.B && !IsTextEditingFocused())
        {
            _ = CopySelectedIlBytesAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift && !alt && e.Key == Key.O)
        {
            Execute(_vm.OpenAssemblyCommand, null);
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.W)
        {
            _ = ConfirmCloseDocumentAsync(_vm.ActiveDocument);
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.R)
        {
            Execute(_vm.ReloadCommand, null);
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.E)
        {
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            {
                _wordWrapChordTarget = WordWrapChordTarget.Repl;
                _wordWrapChordPending = true;
                EnsureWordWrapChordTimer();
                e.Handled = true;
            }
            else if (IsPanelContextActive(BottomDockTab.Output, OutputPanelHost))
            {
                _wordWrapChordTarget = WordWrapChordTarget.Output;
                _wordWrapChordPending = true;
                EnsureWordWrapChordTimer();
                e.Handled = true;
            }
            else if (_vm.ActiveDocument is { IsEditableIl: false })
            {
                // Baseline Word Wrap chord: Ctrl+E, Ctrl+W. Defer the Ctrl+E Export shortcut briefly
                // so the chord can complete; timeout runs Export as before.
                _wordWrapChordTarget = WordWrapChordTarget.Document;
                _wordWrapChordPending = true;
                EnsureWordWrapChordTimer();
            }
            else
            {
                Execute(_vm.ExportCommand, null);
            }
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.F)
        {
            if (_vm.ActiveDocument is not null)
            {
                _vm.ActiveDocument.OpenFind();
                e.Handled = true;
            }
        }
        else if (ctrl && shift && !alt && (e.Key == Key.F || e.Key == Key.K))
        {
            _vm.RequestSearchFocus();
            e.Handled = true;
        }
        else if (!ctrl && alt && e.Key == Key.Left)
        {
            Execute(_vm.GoBackCommand, null);
            e.Handled = true;
        }
        else if (!ctrl && alt && e.Key == Key.Right)
        {
            Execute(_vm.GoForwardCommand, null);
            e.Handled = true;
        }
        else if (!ctrl && !alt && e.Key == Key.F3)
        {
            if (shift)
                _vm.FindPreviousCommand.Execute(null);
            else
                _vm.FindNextCommand.Execute(null);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.F5)
        {
            if (ActiveDebuggerWindow?.ViewModel.CanContinue == true)
                _ = ActiveDebuggerWindow.ViewModel.ContinueAsync();
            else
                StartDebugging();
            e.Handled = true;
        }
        else if (ctrl && !alt && e.Key == Key.Tab && _vm.Documents.Count > 0)
        {
            var index = _vm.ActiveDocument is null ? -1 : _vm.Documents.IndexOf(_vm.ActiveDocument);
            index = shift
                ? (index <= 0 ? _vm.Documents.Count - 1 : index - 1)
                : (index + 1) % _vm.Documents.Count;
            _vm.ActivateDocument(_vm.Documents[index]);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.Escape)
        {
            if (_vm.ActiveDocument is { IsFindVisible: true })
            {
                _vm.ActiveDocument.CloseFind();
                e.Handled = true;
            }
            else if (_vm.IsBottomDockVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox &&
                     !IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            {
                _vm.IsBottomDockVisible = false;
                e.Handled = true;
            }
        }
    }

    private void EnsureWordWrapChordTimer()
    {
        if (_wordWrapChordTimer is null)
        {
            _wordWrapChordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _wordWrapChordTimer.Tick += OnWordWrapChordTimeout;
        }
        _wordWrapChordTimer.Stop();
        _wordWrapChordTimer.Start();
    }

    private void EnsureBookmarkChordTimer()
    {
        if (_bookmarkChordTimer is null)
        {
            _bookmarkChordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _bookmarkChordTimer.Tick += (_, _) =>
            {
                _bookmarkChordTimer?.Stop();
                _bookmarkChordPending = false;
            };
        }
        _bookmarkChordTimer.Stop();
        _bookmarkChordTimer.Start();
    }

    private void OnWordWrapChordTimeout(object? sender, EventArgs e)
    {
        _wordWrapChordTimer?.Stop();
        if (!_wordWrapChordPending)
            return;
        _wordWrapChordPending = false;
        if (_wordWrapChordTarget != WordWrapChordTarget.Document)
        {
            _wordWrapChordTarget = WordWrapChordTarget.Document;
            return;
        }
        if (_vm is not null)
            Execute(_vm.ExportCommand, null);
    }

    private CodeDocumentView? FindActiveCodeView()
    {
        if (_vm?.ActiveDocument is not { } doc)
            return null;
        return this.GetVisualDescendants()
            .OfType<CodeDocumentView>()
            .FirstOrDefault(v => ReferenceEquals(v.DataContext, doc));
    }

    private bool IsTextEditingFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        return focused is TextBox or DnSpy.App.Controls.EditableCodeView;
    }

    private static void Execute(System.Windows.Input.ICommand command, object? parameter)
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    }

    private async Task GoToMetadataTokenAsync()
    {
        if (_vm?.ActiveDocument is not { } doc)
            return;
        var input = await _vm.Dialogs.PromptAsync("Go to Metadata Token", "Metadata token (hex or decimal, e.g. 0x06000021):", "0x", "0x06000021");
        if (string.IsNullOrWhiteSpace(input))
            return;
        input = input.Trim();
        int token;
        var ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out token)
            : int.TryParse(input, out token) || int.TryParse(input, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out token);
        if (!ok || token == 0)
        {
            _vm.StatusMessage = $"Invalid metadata token: {input}";
            return;
        }
        var node = doc.Assembly.FindNodeByToken(token);
        if (node is null)
        {
            _vm.StatusMessage = $"Token 0x{token:X8} was not found in {doc.Assembly.Name}.";
            return;
        }
        await _vm.OpenEntityAsync(doc.Assembly, node, _vm.SelectedLanguage);
    }

    // ---------------------------------------------------------------------
    // Explorer
    // ---------------------------------------------------------------------

    private void ExplorerTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        // Single click (PointerReleased) opens; double-click must not trigger a second open/new tab.
        e.Handled = true;
    }

    private async void ExplorerTree_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.Key == Key.Enter)
        {
            if (_vm.Explorer.SelectedNode is { IsPlaceholder: false } selected)
                await _vm.OpenNodeAsync(selected.Node, newTab: e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            if (_vm.Explorer.SelectedNode is { IsPlaceholder: false } selected)
                _ = _vm.DeleteMetadataNodeForNodeAsync(selected.Node);
            e.Handled = true;
        }
    }

    private void ExplorerTree_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null)
            return;
        var point = e.GetCurrentPoint(this);
        var source = e.Source as Visual;
        var item = source?.FindAncestorOfType<TreeViewItem>();
        var nodeVm = item?.DataContext as TreeNodeViewModel;
        if (point.Properties.IsRightButtonPressed)
        {
            if (nodeVm is not null && !nodeVm.IsPlaceholder)
                _vm.Explorer.SelectedNode = nodeVm;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed || nodeVm is null || nodeVm.IsPlaceholder)
            return;
        if (source?.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>() is not null)
            return;
        // Highlight the pressed row immediately; native TreeView selection alone can lag
        // behind the async open that follows.
        _vm.Explorer.SelectedNode = nodeVm;
        _vm.CancelPendingEntityOpen();
        _explorerClickNewTab = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (_vm.ExplorerSingleClickExpand && nodeVm.HasChildren && !nodeVm.IsExpanded)
            nodeVm.BeginExpand();
    }

    private async void ExplorerTree_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null)
            return;
        var source = e.Source as Visual;
        var item = source?.FindAncestorOfType<TreeViewItem>();
        if (item?.DataContext is not TreeNodeViewModel nodeVm || nodeVm.IsPlaceholder)
            return;
        if (source?.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>() is not null)
            return;
        // Selection and expansion happen on the row itself (not only via the expander arrow).
        _vm.Explorer.SelectedNode = nodeVm;
        if (_vm.ExplorerSingleClickExpand && nodeVm.HasChildren && !nodeVm.IsExpanded)
            nodeVm.BeginExpand();
        if (!IsExplorerActionable(nodeVm.Node))
            return;
        bool newTab = _explorerClickNewTab || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        long now = Environment.TickCount64;
        string key = nodeVm.Node.Key + (newTab ? "|newtab" : "");
        if (string.Equals(_lastExplorerActivatedKey, key, StringComparison.Ordinal) && now - _lastExplorerActivatedAt < 350)
            return;
        _lastExplorerActivatedKey = key;
        _lastExplorerActivatedAt = now;
        await _vm.OpenNodeAsync(nodeVm.Node, newTab: newTab);
    }

    private static bool IsExplorerActionable(AssemblyTreeNode node)
    {
        if (node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Namespace or AssemblyNodeKind.Folder or
            AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or
            AssemblyNodeKind.Event or AssemblyNodeKind.Field or AssemblyNodeKind.Resource)
            return true;
        if (node.Kind == AssemblyNodeKind.Reference &&
            node.Category is AssemblyNodeCategory.BaseType or AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.TypeReference)
            return true;
        return false;
    }

    private void ExplorerTree_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is null)
            return;
        TreeNodeViewModel? nodeVm = null;
        if (e.Source is Visual source)
        {
            var item = source.FindAncestorOfType<TreeViewItem>();
            if (item?.DataContext is TreeNodeViewModel itemVm && !itemVm.IsPlaceholder)
                nodeVm = itemVm;
        }
        if (nodeVm is not null)
            _vm.Explorer.SelectedNode = nodeVm;
        var menu = BuildExplorerContextMenu(nodeVm);
        menu.Placement = PlacementMode.Pointer;
        ExplorerTree.ContextMenu = menu;
        menu.Open(ExplorerTree);
        e.Handled = true;
    }

    private void ExplorerTree_DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void ExplorerTree_Drop(object? sender, DragEventArgs e)
    {
        if (_vm is null)
            return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is not null)
        {
            var paths = new List<string>();
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (string.IsNullOrEmpty(path))
                    continue;
                AddDroppedPath(path, paths);
            }
            await _vm.OpenAssemblyPathsAsync(paths);
        }
        e.Handled = true;
    }

    private void CollapseExplorer_Click(object? sender, RoutedEventArgs e) => _vm?.Explorer.CollapseAll();

    private async void ContextOpen_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.OpenSelectedNodeAsync();
    }

    private async void ContextViewIL_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm &&
            vm.Node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            await _vm.OpenEntityAsync(vm.Node.Assembly, vm.Node, DecompilerLanguage.IL);
    }

    private async void ContextViewCSharp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm &&
            vm.Node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            await _vm.OpenEntityAsync(vm.Node.Assembly, vm.Node, DecompilerLanguage.CSharp);
    }

    private async void ContextViewVisualBasic_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm &&
            vm.Node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            await _vm.OpenEntityAsync(vm.Node.Assembly, vm.Node, DecompilerLanguage.VisualBasic);
    }

    private async void ContextAnalyze_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            await _vm.AnalyzeNodeAsync(vm.Node);
    }

    private async void ContextMetadata_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            await _vm.OpenMetadataAsync(vm.Node.Assembly, vm.Node.Module);
    }

    private async void ContextDecompileModule_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            await _vm.OpenModuleAsync(vm.Node.Assembly, vm.Node.Module, _vm.SelectedLanguage);
    }

    private async void OpenHexEditor_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.CurrentAssembly is { } assembly)
            await _vm.OpenHexAsync(assembly);
    }

    private async void ContextCopyFullName_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
        {
            var text = vm.Node.FullName ?? vm.Node.Detail ?? vm.Node.DisplayName;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
            _vm.StatusMessage = $"Copied: {text}";
        }
    }

    private void ContextEditClassCSharp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            _vm.RequestCodeEdit(vm.Node, methodContext: false);
    }

    private void ContextEditMethodCSharp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            _vm.RequestCodeEdit(vm.Node, methodContext: true);
    }

    private void ContextAddClassMembersCSharp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            _vm.RequestAddClassMembers(vm.Node);
    }

    private void ContextAddClassCSharp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && _vm.AddClassCSharpCommand.CanExecute(null))
            _vm.AddClassCSharpCommand.Execute(null);
    }

    private void ContextRename_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.RenameSelectedCommand, null);
    }

    private void ContextMetadataEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var header = (sender as MenuItem)?.Header as string ?? "";
        System.Windows.Input.ICommand? command = header switch
        {
            "Create Type…" => _vm.CreateTypeCommand,
            "Create Nested Type…" => _vm.CreateNestedTypeCommand,
            "Edit Type…" => _vm.EditTypeCommand,
            "Delete Type" => _vm.DeleteTypeCommand,
            "Duplicate Type…" => _vm.DuplicateTypeCommand,
            "Create Method…" => _vm.CreateMethodCommand,
            "Edit Method… (Metadata)" => _vm.EditMethodMetadataCommand,
            "Delete Method" => _vm.DeleteMethodCommand,
            "Duplicate Method…" => _vm.DuplicateMethodCommand,
            "Create Field…" => _vm.CreateFieldCommand,
            "Edit Field… (Metadata)" => _vm.EditFieldCommand,
            "Delete Field" => _vm.DeleteFieldCommand,
            "Duplicate Field…" => _vm.DuplicateFieldCommand,
            "Create Property…" => _vm.CreatePropertyCommand,
            "Edit Property… (Metadata)" => _vm.EditPropertyCommand,
            "Delete Property" => _vm.DeletePropertyCommand,
            "Duplicate Property…" => _vm.DuplicatePropertyCommand,
            "Create Event…" => _vm.CreateEventCommand,
            "Edit Event… (Metadata)" => _vm.EditEventCommand,
            "Delete Event" => _vm.DeleteEventCommand,
            "Duplicate Event…" => _vm.DuplicateEventCommand,
            "Edit Assembly…" => _vm.EditAssemblyCommand,
            "Edit Module…" => _vm.EditModuleCommand,
            "Create Resource…" => _vm.CreateEmbeddedResourceCommand,
            "Create File Resource…" => _vm.CreateFileResourceCommand,
            "Create Assembly Linked Resource…" => _vm.CreateAssemblyLinkedResourceCommand,
            "Create File Linked Resource…" => _vm.CreateFileLinkedResourceCommand,
            "Edit Resource…" => _vm.EditResourceCommand,
            "Delete Resource" => _vm.DeleteResourceCommand,
            "Rename Namespace…" => _vm.RenameNamespaceCommand,
            "Move Types to Empty Namespace" => _vm.MoveNamespaceTypesToEmptyCommand,
            "Delete Namespace" => _vm.DeleteNamespaceCommand,
            _ => null,
        };
        if (command is null)
            return;
        if (command.CanExecute(null))
            command.Execute(null);
        else
            _vm.StatusMessage = $"{header}: select an appropriate node in Assembly Explorer first.";
    }

    private async void ContextEditIl_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            await _vm.OpenAssemblyIlEditorAsync(vm.Node.Assembly);
    }

    private void ContextIlInstructions_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
            _vm.RequestIlInstructions(vm.Node);
    }

    private async void ContextReplaceStub_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var kind = IlStubKind.Default;
        var tag = (sender as MenuItem)?.Tag as string;
        if (!string.IsNullOrEmpty(tag) && Enum.TryParse<IlStubKind>(tag, out var parsed))
            kind = parsed;
        await _vm.ReplaceMethodBodyWithStubAsync(kind);
    }

    private async void ContextCopyIlBytes_Click(object? sender, RoutedEventArgs e) => await CopySelectedIlBytesAsync();

    private async Task CopySelectedIlBytesAsync()
    {
        if (_vm is null)
            return;
        var node = (_vm.Explorer.SelectedNode is { IsPlaceholder: false } vm ? vm.Node : null) ?? _vm.ActiveDocument?.Node;
        var hex = _vm.TryGetIlBytesHex(node);
        if (hex is null)
        {
            _vm.StatusMessage = "Select a method with a CIL body to copy its IL bytes.";
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(hex);
        _vm.StatusMessage = $"Copied {hex.Length / 2} IL byte(s) as hex.";
    }

    private void ContextSaveAs_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.SaveAssemblyAsCommand, null);
    }

    private async void ContextCopyDisplayName_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
        {
            var text = vm.Node.DisplayName;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
            _vm.StatusMessage = $"Copied: {text}";
            e.Handled = true;
        }
    }

    private async void ContextCopyToken_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
        {
            var text = vm.Node.Token != 0 ? $"0x{vm.Node.Token:X8}" : "(no metadata token)";
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
            _vm.StatusMessage = $"Copied: {text}";
            e.Handled = true;
        }
    }

    private async void ContextCopyDecompiled_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is not { IsPlaceholder: false } vm)
            return;
        var node = vm.Node;
        if (node.Kind == AssemblyNodeKind.Assembly)
        {
            _vm.StatusMessage = "Select a type or member to copy its decompiled C#.";
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;
        try
        {
            var assembly = node.Assembly;
            var token = node.Token;
            string text;
            if (node.Kind == AssemblyNodeKind.Namespace)
            {
                text = string.Empty;
                var types = node.GetChildren().Where(c => c.Kind == AssemblyNodeKind.Type).ToList();
                var parts = new List<string>();
                foreach (var type in types)
                {
                    var r = await Task.Run(() => _vm.Workspace.Decompiler.Decompile(assembly, type.Token, DecompilerLanguage.CSharp, type.Module));
                    parts.Add(r.Text);
                }
                text = string.Join("\n\n", parts);
            }
            else if (token != 0)
            {
                var r = await Task.Run(() => _vm.Workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp, node.Module));
                text = r.Text;
            }
            else
            {
                _vm.StatusMessage = "This node has no decompilable content.";
                return;
            }
            await clipboard.SetTextAsync(text);
            _vm.StatusMessage = $"Copied decompiled C# for {node.DisplayName} ({text.Length:N0} chars).";
            _vm.Output.Add($"Copied decompiled C# for {node.FullName ?? node.DisplayName} to the clipboard.", OutputLevel.Info);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Copy decompiled C# failed: {ex.Message}";
        }
    }

    // ---------------------------------------------------------------------
    // Tabs & search
    // ---------------------------------------------------------------------

    private async Task<bool> ConfirmCloseDocumentAsync(CodeDocumentViewModel? doc)
    {
        if (_vm is null || doc is null)
            return false;
        if (doc.IsModified)
        {
            bool close = await _vm.Dialogs.ConfirmAsync("Close document", $"'{doc.Title}' has unsaved changes. Close anyway?");
            if (!close)
                return false;
        }
        _vm.CloseDocument(doc);
        return true;
    }

    private async Task<bool> ConfirmCloseManyAsync(IEnumerable<CodeDocumentViewModel> documents)
    {
        if (_vm is null)
            return false;
        var modified = documents.Where(d => d.IsModified).ToList();
        if (modified.Count > 0)
        {
            string message = modified.Count == 1
                ? $"'{modified[0].Title}' has unsaved changes. Close anyway?"
                : $"{modified.Count} documents have unsaved changes. Close anyway?";
            if (!await _vm.Dialogs.ConfirmAsync("Close documents", message))
                return false;
        }
        foreach (var doc in documents.ToList())
            _vm.CloseDocument(doc);
        return true;
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        if (sender is Control { DataContext: CodeDocumentViewModel doc })
            _ = ConfirmCloseDocumentAsync(doc);
        e.Handled = true;
    }

    private void ToolbarSearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
            return;
        if (e.Key == Key.Enter)
        {
            _vm.Search.Query = ToolbarSearchBox.Text ?? "";
            _vm.ShowBottomDock(BottomDockTab.Search);
            if (_vm.Search.SearchCommand.CanExecute(null))
                _vm.Search.SearchCommand.Execute(null);
            Dispatcher.UIThread.Post(() => SearchPanelHost.FocusSearchBox(), DispatcherPriority.Input);
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------------
    // Window events / drag-drop
    // ---------------------------------------------------------------------

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_vm is null)
            return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return;
        var paths = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                AddDroppedPath(path, paths);
        }
        await _vm.OpenAssemblyPathsAsync(paths);
        e.Handled = true;
    }

    private static void AddDroppedPath(string path, List<string> paths)
    {
        try
        {
            if (File.Exists(path))
            {
                paths.Add(path);
                return;
            }
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".winmd", StringComparison.OrdinalIgnoreCase))
                        paths.Add(file);
                }
            }
        }
        catch
        {
            // Ignore inaccessible dropped paths.
        }
    }

    // ---------------------------------------------------------------------
    // Explorer context menu / shell dialogs / tabs / debug shortcuts
    // ---------------------------------------------------------------------

    private void OpenResourceElementEditor(AssemblyTreeNode node)
    {
        if (_vm is null)
            return;
        var model = _vm.CreateResourceElementEditorModel(node);
        if (model is null)
        {
            _vm.StatusMessage = "Select an embedded .resources resource to edit its elements.";
            return;
        }
        var dialog = new ResourceElementEditorDialog(model, vmModel => _vm.ApplyResourceElementEditor(vmModel));
        dialog.Show(this);
    }

    private void OpenNewResourceElementEditor(AssemblyTreeNode node)
    {
        if (_vm is null)
            return;
        var model = _vm.CreateNewResourceElementEditorModel(node);
        if (model is null)
            return;
        var dialog = new ResourceElementEditorDialog(model, vmModel => _vm.ApplyResourceElementEditor(vmModel));
        dialog.Show(this);
    }

    private async Task PasteMethodBodyFromClipboardAsync(AssemblyTreeNode node)
    {
        if (_vm is null)
            return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            var text = clipboard is null ? null : await clipboard.TryGetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                _vm.StatusMessage = "Clipboard does not contain method body hex bytes.";
                return;
            }
            await _vm.PasteMethodBodyAsync(text, node);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Paste method body failed: {ex.Message}";
        }
    }

    private ContextMenu BuildExplorerContextMenu(TreeNodeViewModel? nodeVm)
    {
        var menu = new ContextMenu();
        if (_vm is null)
            return menu;
        var vm = _vm;
        var node = nodeVm?.Node;
        void Add(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void AddCommand(string header, System.Windows.Input.ICommand command, object? parameter = null)
        {
            var item = new MenuItem { Header = header, Command = command, CommandParameter = parameter, IsEnabled = command.CanExecute(parameter) };
            menu.Items.Add(item);
        }
        void Sep()
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
                menu.Items.Add(new Separator());
        }
        static void AddMenuItem(MenuItem parent, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }
        void AddResourceVariantMenu(MenuItem parent, AssemblyTreeNode target)
        {
            AddMenuItem(parent, "Create Bitmap Resource…", () => _ = vm.CreateBitmapResourceAsync(target));
            AddMenuItem(parent, "Create Icon Resource…", () => _ = vm.CreateIconResourceAsync(target));
            AddMenuItem(parent, "Create ByteArray Element…", () => _ = vm.CreateByteArrayResourceElementAsync(target));
            AddMenuItem(parent, "Create Stream Element…", () => _ = vm.CreateStreamResourceElementAsync(target));
            AddMenuItem(parent, "Create Multi-File Resource…", () => _ = vm.CreateMultiFileResourceAsync(target));
        }
        if (node is null)
        {
            Add("Sort Assemblies", () => Execute(vm.SortAssembliesCommand, null), vm.SortAssembliesCommand.CanExecute(null));
            Add("Reload All Assemblies", () => Execute(vm.ReloadAllAssembliesCommand, null), vm.ReloadAllAssembliesCommand.CanExecute(null));
            Add("Close All Assemblies", () => Execute(vm.CloseAllAssembliesCommand, null), vm.CloseAllAssembliesCommand.CanExecute(null));
            return menu;
        }

        var isEntity = node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field;
        var isMember = node.Kind is AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field;
        var isResource = node.Kind == AssemblyNodeKind.Resource;
        var isNamespace = node.Kind == AssemblyNodeKind.Namespace;
        var isReference = node.Kind == AssemblyNodeKind.Reference || node.Category is AssemblyNodeCategory.TypeReference or AssemblyNodeCategory.TypeReferenceScope or AssemblyNodeCategory.PeField or AssemblyNodeCategory.BaseType or AssemblyNodeCategory.DerivedType;
        var isContainer = node.Category is AssemblyNodeCategory.Module or AssemblyNodeCategory.Pe or AssemblyNodeCategory.PeHeader or AssemblyNodeCategory.TypeReferences or AssemblyNodeCategory.BaseTypesFolder or AssemblyNodeCategory.DerivedTypesFolder;
        var isAssemblyNode = node.Kind == AssemblyNodeKind.Assembly;
        var assembly = node.Assembly;

        var isTypeReferenceLink = node.Category is AssemblyNodeCategory.BaseType or AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.TypeReference;
        if (isEntity || isResource || isNamespace || isTypeReferenceLink)
            Add("Open", () => _ = vm.OpenNodeAsync(node));
        if (isEntity || isResource)
            Add("Open in New Tab", () => _ = vm.OpenNodeInNewTabAsync(node));
        if (isEntity)
        {
            Add("Open in C#", () => _ = vm.OpenEntityAsync(assembly, node, DecompilerLanguage.CSharp));
            Add("Open in IL", () => _ = vm.OpenEntityAsync(assembly, node, DecompilerLanguage.IL));
            Add("Open in VB", () => _ = vm.OpenEntityAsync(assembly, node, DecompilerLanguage.VisualBasic));
        }
        Add("Open Hex Editor", () => _ = vm.OpenHexAsync(assembly));
        Add("Open Hex Editor in New Tab", () => _ = vm.OpenHexAsync(assembly, forceNewTab: true));
        Add("Show in Hex Editor", () => _ = vm.ShowInHexEditorAsync(node));
        Sep();

        if (node.Kind == AssemblyNodeKind.Type)
        {
            AddCommand("Create Nested Type…", vm.CreateNestedTypeCommand);
            AddCommand("Create Method…", vm.CreateMethodCommand);
            AddCommand("Create Field…", vm.CreateFieldCommand);
            AddCommand("Create Property…", vm.CreatePropertyCommand);
            AddCommand("Create Event…", vm.CreateEventCommand);
            AddCommand("Duplicate Type…", vm.DuplicateTypeCommand);
            AddCommand("Edit Type…", vm.EditTypeCommand);
            AddCommand("Delete Type", vm.DeleteTypeCommand);
            AddCommand("Edit Class (C#)…", vm.EditClassCSharpCommand);
            AddCommand("Add Class Members (C#)…", vm.AddClassMembersCSharpCommand);
            AddCommand("Add Class (C#)…", vm.AddClassCSharpCommand);
            Sep();
        }
        else if (isMember)
        {
            var kindName = node.Kind switch
            {
                AssemblyNodeKind.Method => "Method",
                AssemblyNodeKind.Field => "Field",
                AssemblyNodeKind.Property => "Property",
                _ => "Event",
            };
            AddCommand($"Edit {kindName}… (Metadata)", node.Kind switch
            {
                AssemblyNodeKind.Method => vm.EditMethodMetadataCommand,
                AssemblyNodeKind.Field => vm.EditFieldCommand,
                AssemblyNodeKind.Property => vm.EditPropertyCommand,
                _ => vm.EditEventCommand,
            });
            AddCommand($"Duplicate {kindName}…", node.Kind switch
            {
                AssemblyNodeKind.Method => vm.DuplicateMethodCommand,
                AssemblyNodeKind.Field => vm.DuplicateFieldCommand,
                AssemblyNodeKind.Property => vm.DuplicatePropertyCommand,
                _ => vm.DuplicateEventCommand,
            });
            AddCommand($"Delete {kindName}", node.Kind switch
            {
                AssemblyNodeKind.Method => vm.DeleteMethodCommand,
                AssemblyNodeKind.Field => vm.DeleteFieldCommand,
                AssemblyNodeKind.Property => vm.DeletePropertyCommand,
                _ => vm.DeleteEventCommand,
            });
            if (node.Kind == AssemblyNodeKind.Method)
                AddCommand("Edit Method (C#)…", vm.EditMethodCSharpCommand);
            AddCommand("Edit Class (C#)…", vm.EditClassCSharpCommand);
            AddCommand("Add Class Members (C#)…", vm.AddClassMembersCSharpCommand);
            if (node.Kind == AssemblyNodeKind.Method)
            {
                AddCommand("Edit IL Instructions…", vm.EditIlInstructionsCommand);
                var stubMenu = new MenuItem { Header = "Replace Method Body with Stub" };
                foreach (var (label, kind) in new[]
                {
                    ("Replace Method Body with Stub", IlStubKind.Default),
                    ("Return Default Value", IlStubKind.ReturnDefault),
                    ("Return True", IlStubKind.ReturnTrue),
                    ("Return False", IlStubKind.ReturnFalse),
                    ("Return Null", IlStubKind.ReturnNull),
                    ("Throw Null", IlStubKind.ThrowNull),
                })
                {
                    var item = new MenuItem { Header = label };
                    item.Click += async (_, _) => await vm.ReplaceMethodBodyWithStubAsync(node, kind);
                    stubMenu.Items.Add(item);
                }
                menu.Items.Add(stubMenu);
                Add("Copy IL Bytes", () => _ = CopySelectedIlBytesAsync());
                var hexBodyMenu = new MenuItem { Header = "Hex Method Body" };
                void AddHexBody(string label, Func<Task> action)
                {
                    var hi = new MenuItem { Header = label };
                    hi.Click += async (_, _) => await action();
                    hexBodyMenu.Items.Add(hi);
                }
                AddHexBody("Write Return True Body", () => vm.HexWriteReturnTrueBodyAsync(node));
                AddHexBody("Write Return False Body", () => vm.HexWriteReturnFalseBodyAsync(node));
                AddHexBody("Write Empty Body", () => vm.HexWriteEmptyBodyAsync(node));
                AddHexBody("Copy Method Body", () => vm.CopyMethodBodyHexAsync(node));
                AddHexBody("Paste Method Body", () => PasteMethodBodyFromClipboardAsync(node));
                menu.Items.Add(hexBodyMenu);
            }
            Sep();
        }
        else if (node.Kind == AssemblyNodeKind.Assembly || node.Category == AssemblyNodeCategory.Module)
        {
            AddCommand("Create Type…", vm.CreateTypeCommand);
            var resourceMenu = new MenuItem { Header = "Create Resource" };
            foreach (var (label, command) in new (string, System.Windows.Input.ICommand)[]
            {
                ("Create Resource…", vm.CreateEmbeddedResourceCommand),
                ("Create File Resource…", vm.CreateFileResourceCommand),
                ("Create Assembly Linked Resource…", vm.CreateAssemblyLinkedResourceCommand),
                ("Create File Linked Resource…", vm.CreateFileLinkedResourceCommand),
            })
            {
                resourceMenu.Items.Add(new MenuItem { Header = label, Command = command, IsEnabled = command.CanExecute(null) });
            }
            AddResourceVariantMenu(resourceMenu, node);
            menu.Items.Add(resourceMenu);
            AddCommand("Edit Assembly…", vm.EditAssemblyCommand);
            AddCommand("Edit Assembly Attributes (C#)…", vm.EditAssemblyAttributesCodeCommand);
            AddCommand("Edit Module…", vm.EditModuleCommand);
            AddCommand("Convert NetModule to Assembly", vm.ConvertNetModuleToAssemblyCommand);
            AddCommand("Convert Assembly to NetModule", vm.ConvertAssemblyToNetModuleCommand);
            AddCommand("Merge with Assembly…", vm.MergeWithAssemblyCommand);
            if (vm.AddNewNetModuleToAssemblyCommand.CanExecute(null))
                AddCommand("Add New NetModule to Assembly…", vm.AddNewNetModuleToAssemblyCommand);
            if (vm.AddExistingNetModuleToAssemblyCommand.CanExecute(null))
                AddCommand("Add Existing NetModule to Assembly…", vm.AddExistingNetModuleToAssemblyCommand);
            if (vm.RemoveNetModuleFromAssemblyCommand.CanExecute(null))
                AddCommand("Remove NetModule", vm.RemoveNetModuleFromAssemblyCommand);
            AddCommand("Load Dependencies", vm.LoadDependenciesCommand);
            AddCommand("Load Dependencies Recursively", vm.LoadDependenciesRecursiveCommand);
            Add("Remove Assembly", () => vm.CloseAssembly(assembly), true);
            Sep();
        }
        else if (isNamespace)
        {
            AddCommand("Rename Namespace…", vm.RenameNamespaceCommand);
            AddCommand("Move Types to Empty Namespace", vm.MoveNamespaceTypesToEmptyCommand);
            AddCommand("Delete Namespace", vm.DeleteNamespaceCommand);
            Sep();
        }
        else if (isResource)
        {
            AddCommand("Edit Resource…", vm.EditResourceCommand);
            if (node.MetadataObject is ResourceElementRef)
                Add("Delete Resource Element", () => _ = vm.DeleteResourceElementAsync(node));
            Add("Edit Resource Elements…", () => OpenResourceElementEditor(node));
            var saveMenu = new MenuItem { Header = "Save" };
            AddMenuItem(saveMenu, "Save Resource…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: true));
            AddMenuItem(saveMenu, "Save Raw…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Raw (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: true));
            menu.Items.Add(saveMenu);
            if (node.Parent is { Kind: AssemblyNodeKind.Folder } || node.Kind == AssemblyNodeKind.Folder)
            {
                Add("Create Resource Elements…", () => OpenNewResourceElementEditor(node));
                Add("Create Multi-File Resource…", () => _ = vm.CreateMultiFileResourceAsync(node));
            }
            AddCommand("Delete Resource", vm.DeleteResourceCommand);
            Sep();
        }
        else if (node.FullName == "Resources")
        {
            var resourceMenu = new MenuItem { Header = "Create Resource" };
            AddResourceVariantMenu(resourceMenu, node);
            foreach (var (label, command) in new (string, System.Windows.Input.ICommand)[]
            {
                ("Create Resource…", vm.CreateEmbeddedResourceCommand),
                ("Create File Resource…", vm.CreateFileResourceCommand),
                ("Create Assembly Linked Resource…", vm.CreateAssemblyLinkedResourceCommand),
                ("Create File Linked Resource…", vm.CreateFileLinkedResourceCommand),
            })
                resourceMenu.Items.Add(new MenuItem { Header = label, Command = command, IsEnabled = command.CanExecute(null) });
            menu.Items.Add(resourceMenu);
            Add("Create Resource Elements…", () => OpenNewResourceElementEditor(node));
            var saveMenu = new MenuItem { Header = "Save" };
            AddMenuItem(saveMenu, "Save Resources…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: true));
            AddMenuItem(saveMenu, "Save Raw Resources…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Raw Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: true));
            menu.Items.Add(saveMenu);
            Sep();
        }

        var effectiveToken = GetEffectiveToken(node);
        if (effectiveToken != 0 && node.Category != AssemblyNodeCategory.PeField)
        {
            Add("Go to MD Table Row…", () => OpenGoToTableRowForNode(node));
            Add($"Go to MD Table Row ({effectiveToken:X8})", () => _ = vm.NavigateToTokenAsync(assembly, effectiveToken));
            Add("Go to MD Token…", () => OpenGoToTokenForNode(node));
            Sep();
        }

        if (isEntity || isNamespace || isResource || isTypeReferenceLink)
        {
            Add("Copy MD Token", async () => await CopyNodeTokenAsync(node, effectiveToken), effectiveToken != 0);
            Add("Copy Full Name", async () => await CopyNodeFullNameAsync(node));
        }
        else if (node.Category == AssemblyNodeCategory.PeField && node.MetadataObject is PeFieldInfo peField)
        {
            Add("Copy Full Name", async () => await CopyTextAsync($"{peField.Name}: {peField.Value}"));
        }
        else
        {
            Add("Copy Full Name", async () => await CopyNodeFullNameAsync(node));
        }
        Add("Copy Display Name", async () => await CopyTextAsync(node.DisplayName));
        Add("Open Containing Folder", () => OpenContainingFolder(assembly), File.Exists(assembly.Path));
        Sep();

        if (isEntity || isNamespace || node.Kind == AssemblyNodeKind.Assembly)
        {
            Add("Analyze", () => _ = vm.AnalyzeNodeAsync(node));
            Add("Find String References in Module", () => vm.RequestFindStringReferences(node));
            Add("Search MSDN", () => _ = SearchMsdnForNodeAsync(node));
        }
        else if (node.Category is AssemblyNodeCategory.Module or AssemblyNodeCategory.Pe or AssemblyNodeCategory.TypeReferences)
        {
            Add("Find String References in Module", () => vm.RequestFindStringReferences(node));
        }

        Sep();
        Add("Sort Assemblies", () => Execute(vm.SortAssembliesCommand, null), vm.SortAssembliesCommand.CanExecute(null));
        Add("Close All Assemblies", () => Execute(vm.CloseAllAssembliesCommand, null), vm.CloseAllAssembliesCommand.CanExecute(null));
        // Trim trailing separators.
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator)
            menu.Items.RemoveAt(menu.Items.Count - 1);
        var ctx = new ExtensionContextMenuContext(
            ExtensionContextMenuTarget.ExplorerTree,
            assembly,
            node,
            unchecked((int)effectiveToken),
            DocumentKind: null,
            IsDocumentModified: false,
            IsEditable: false);
        AppendExtensionContextMenuItems(menu, ctx);
        return menu;
    }

    private void AppendExtensionContextMenuItems(ContextMenu menu, ExtensionContextMenuContext context)
    {
        if (_vm is null)
            return;
        var commands = _vm.Extensions.Commands.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var entries = _vm.Extensions.ContextMenuItems
            .Where(e => e.Target == context.Target)
            .Where(e => e.Predicate?.Invoke(context) != false)
            .OrderBy(e => e.Order)
            .ToList();
        if (entries.Count == 0)
            return;
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
            menu.Items.Add(new Separator());
        foreach (var entry in entries)
        {
            if (!commands.TryGetValue(entry.CommandId, out var command))
                continue;
            var segments = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length == 0)
                segments = new[] { command.Title };
            ItemsControl current = menu;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                var title = segments[i];
                var next = current.Items.OfType<MenuItem>()
                    .FirstOrDefault(m => string.Equals(MenuHeaderText(m.Header), title, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    next = new MenuItem { Header = title };
                    current.Items.Add(next);
                }
                current = next;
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
                    if (captured.CanExecute?.Invoke() != false)
                        captured.Execute();
                }
                catch { }
            };
            current.Items.Add(leaf);
        }
    }

    private async Task CopyTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
        if (_vm is not null)
            _vm.StatusMessage = $"Copied: {text}";
    }

    private static uint GetEffectiveToken(AssemblyTreeNode node)
    {
        if (node.Token != 0)
            return (uint)node.Token;
        try
        {
            if (node.MetadataObject is IMDTokenProvider provider && provider.MDToken.Raw != 0)
                return provider.MDToken.Raw;
        }
        catch
        {
            // ignore malformed metadata
        }
        return 0;
    }

    private Task CopyNodeTokenAsync(AssemblyTreeNode node, uint token) =>
        CopyTextAsync(token != 0 ? $"0x{token:X8}" : "(no metadata token)");

    private Task CopyNodeFullNameAsync(AssemblyTreeNode node) =>
        CopyTextAsync(node.FullName ?? node.Detail ?? node.DisplayName);

    private void OpenContainingFolder(LoadedAssembly assembly)
    {
        try
        {
            var directory = Path.GetDirectoryName(assembly.Path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", directory) { UseShellExecute = false });
                if (_vm is not null)
                    _vm.StatusMessage = $"Opened folder: {directory}";
            }
        }
        catch (Exception ex)
        {
            if (_vm is not null)
                _vm.StatusMessage = $"Could not open folder: {ex.Message}";
        }
    }

    private async Task SearchMsdnForNodeAsync(AssemblyTreeNode node)
    {
        var query = node.FullName ?? node.Name;
        var url = "https://learn.microsoft.com/search/?terms=" + Uri.EscapeDataString(query);
        await OpenUrlAsync(url);
    }

    private async Task OpenUrlAsync(string url)
    {
        try
        {
            var launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                await launcher.LaunchUriAsync(uri);
        }
        catch
        {
            // best effort
        }
    }

    private void OpenGoToTokenForNode(AssemblyTreeNode node)
    {
        if (_vm is null)
            return;
        var token = GetEffectiveToken(node);
        var initial = token != 0 ? $"0x{token:X8}" : "";
        var dialog = new GoToTokenDialog(node.Assembly, _vm.Workspace.Assemblies.Where(a => !ReferenceEquals(a, node.Assembly)), initial);
        dialog.Closed += async (_, _) =>
        {
            if (dialog.Accepted && dialog.ResultToken is uint token)
                await _vm.NavigateToTokenAsync(node.Assembly, token);
        };
        dialog.Show(this);
    }

    private void OpenGoToTableRowForNode(AssemblyTreeNode node)
    {
        if (_vm is null)
            return;
        var token = GetEffectiveToken(node);
        var initial = token != 0 ? $"0x{token:X8}" : "";
        var dialog = new GoToMetadataTableRowDialog(node.Assembly, _vm.Workspace.Assemblies.Where(a => !ReferenceEquals(a, node.Assembly)), initial);
        dialog.Closed += async (_, _) =>
        {
            if (dialog.Accepted && dialog.ResultToken is uint token)
                await _vm.NavigateToTokenAsync(node.Assembly, token);
        };
        dialog.Show(this);
    }

    private void GoToMetadataToken_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        if (FindActiveCodeView() is { } view)
        {
            view.OpenGoToTokenDialog();
            return;
        }
        if (_vm.CurrentAssembly is { } assembly)
            OpenGoToTokenForNode(vmNodeForAssembly(assembly));
    }

    private void GoToMetadataTableRow_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        if (FindActiveCodeView() is { } view)
        {
            view.OpenGoToMetadataTableRowDialog();
            return;
        }
        if (_vm.CurrentAssembly is { } assembly)
            OpenGoToTableRowForNode(vmNodeForAssembly(assembly));
    }

    private void GoToLine_Click(object? sender, RoutedEventArgs e)
    {
        if (FindActiveCodeView() is { } view)
            view.OpenGoToLineDialog();
        else if (_vm is not null)
            _vm.StatusMessage = "Open a code document to go to a line.";
    }

    private static AssemblyTreeNode vmNodeForAssembly(LoadedAssembly assembly) => assembly.Tree;

    private void RecentFilesMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || _vm is null)
            return;
        menu.Items.Clear();
        if (_vm.RecentFiles.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(No recent files)", IsEnabled = false });
            return;
        }
        foreach (var path in _vm.RecentFiles.Take(10))
        {
            var display = path.Length > 100 ? path[..99] + "…" : path;
            var item = new MenuItem { Header = display };
            var captured = path;
            item.Click += (_, _) => _ = _vm.OpenRecentAsync(captured);
            menu.Items.Add(item);
        }
    }

    private void WindowTabsMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || _vm is null)
            return;
        menu.Items.Clear();
        var docs = _vm.AllDocuments.ToList();
        if (docs.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(No open tabs)", IsEnabled = false });
            return;
        }
        var index = 1;
        foreach (var doc in docs.Take(10))
        {
            var captured = doc;
            var group = _vm.FindTabGroupForDocument(doc);
            var isActive = group is not null && ReferenceEquals(group.ActiveDocument, doc);
            var item = new MenuItem
            {
                Header = $"_{index} {captured.TabTitle}",
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = isActive,
            };
            item.Click += (_, _) => _vm.ActivateDocument(captured);
            menu.Items.Add(item);
            index++;
        }
    }

    private async void TabButton_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null)
            return;
        if (sender is not Control { DataContext: CodeDocumentViewModel doc })
            return;
        var point = e.GetCurrentPoint(this);
        var group = _vm.FindTabGroupForDocument(doc);
        if (point.Properties.IsMiddleButtonPressed)
        {
            e.Handled = true;
            await ConfirmCloseDocumentAsync(doc);
            return;
        }
        if (point.Properties.IsRightButtonPressed)
        {
            if (!ReferenceEquals(_vm.ActiveDocument, doc))
                _vm.ActivateDocument(doc);
            else if (group is not null)
                _vm.ActivateTabGroup(group);
            return;
        }
        if (point.Properties.IsLeftButtonPressed && group is not null)
        {
            _tabDragDocument = doc;
            _tabDragGroup = group;
            _tabDragStartPoint = e.GetPosition(this);
            _tabDragTargetIndex = group.Documents.IndexOf(doc);
            _tabDragArmed = true;
            _tabDragInProgress = false;
        }
    }

    private void TabGroup_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || sender is not Control { DataContext: TabGroupViewModel group })
            return;
        if (!ReferenceEquals(_vm.ActiveTabGroup, group))
            _vm.ActivateTabGroup(group);
    }

    private void ResetTabDrag()
    {
        _tabDragDocument = null;
        _tabDragGroup = null;
        _tabDragTargetGroup = null;
        _tabDragTargetIndex = -1;
        _tabDragArmed = false;
        _tabDragInProgress = false;
    }

    private static Button? FindTabButton(object? source)
    {
        if (source is not Visual visual)
            return null;
        for (Visual? current = visual; current is not null; current = current.GetVisualParent())
        {
            if (current is Button button && button.Classes.Contains("tab"))
                return button;
        }
        return null;
    }

    private void OnTabDragPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null)
            return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;
        var button = FindTabButton(e.Source);
        if (button?.DataContext is not CodeDocumentViewModel doc)
            return;
        var group = _vm.FindTabGroupForDocument(doc);
        if (group is null)
            return;
        _tabDragDocument = doc;
        _tabDragGroup = group;
        _tabDragTargetGroup = group;
        _tabDragStartPoint = point.Position;
        _tabDragTargetIndex = group.Documents.IndexOf(doc);
        _tabDragArmed = true;
        _tabDragInProgress = false;
    }

    private void OnTabDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_tabDragArmed || _tabDragDocument is null || _tabDragGroup is null)
            return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            ResetTabDrag();
            return;
        }
        if (!_tabDragInProgress)
        {
            var delta = point.Position - _tabDragStartPoint;
            if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5)
                return;
            _tabDragInProgress = true;
        }
        if (_vm is null || _tabDragDocument is null || _tabDragGroup is null)
            return;

        Button? best = null;
        double bestDistance = double.MaxValue;
        foreach (var button in this.GetVisualDescendants().OfType<Button>())
        {
            if (!button.IsVisible || !button.Classes.Contains("tab"))
                continue;
            if (button.DataContext is not CodeDocumentViewModel tabDoc)
                continue;
            var owner = _vm.FindTabGroupForDocument(tabDoc);
            if (owner is null)
                continue;
            var origin = button.TranslatePoint(new Point(0, 0), this);
            if (origin is null)
                continue;
            // Prefer tabs under the pointer (any group); otherwise nearest tab horizontally.
            var rect = new Rect(origin.Value, button.Bounds.Size);
            double distance = rect.Contains(point.Position)
                ? 0
                : Math.Abs(point.Position.X - (origin.Value.X + button.Bounds.Width / 2)) +
                  Math.Abs(point.Position.Y - (origin.Value.Y + button.Bounds.Height / 2)) * 0.25;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = button;
            }
        }
        if (best?.DataContext is CodeDocumentViewModel targetDoc)
        {
            var owner = _vm.FindTabGroupForDocument(targetDoc);
            if (owner is not null)
            {
                _tabDragTargetGroup = owner;
                _tabDragTargetIndex = owner.Documents.IndexOf(targetDoc);
                return;
            }
        }

        // Dropping over a group's body (including an empty group) appends to that group.
        foreach (var host in this.GetVisualDescendants().OfType<ContentControl>())
        {
            if (host.Content is not TabGroupViewModel group || !host.IsVisible)
                continue;
            var origin = host.TranslatePoint(new Point(0, 0), this);
            if (origin is null)
                continue;
            if (new Rect(origin.Value, host.Bounds.Size).Contains(point.Position))
            {
                _tabDragTargetGroup = group;
                _tabDragTargetIndex = group.Documents.Count;
                return;
            }
        }
    }

    private void OnTabDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_tabDragArmed)
            return;
        var doc = _tabDragDocument;
        var group = _tabDragGroup;
        var targetGroup = _tabDragTargetGroup;
        bool dragging = _tabDragInProgress;
        int targetIndex = _tabDragTargetIndex;
        ResetTabDrag();
        if (!dragging || doc is null || group is null || _vm is null)
            return;
        if (targetGroup is not null && !ReferenceEquals(targetGroup, group))
        {
            int insertIndex = targetIndex < 0 ? targetGroup.Documents.Count : Math.Clamp(targetIndex, 0, targetGroup.Documents.Count);
            if (_vm.MoveDocumentToTabGroup(doc, targetGroup, insertIndex, activate: true, removeEmptySource: true))
                _vm.StatusMessage = $"Moved tab {doc.Title} to another tab group.";
        }
        else if (targetGroup is not null && targetIndex >= 0 && targetIndex != group.Documents.IndexOf(doc))
        {
            if (_vm.ReorderDocument(doc, targetIndex, group))
                _vm.StatusMessage = $"Reordered tab {doc.Title}.";
        }
        // Suppress the tab button click that would otherwise activate the dragged tab.
        e.Handled = true;
    }

    private CodeDocumentViewModel? GetTabMenuDocument(object? sender) =>
        (sender as Control)?.DataContext as CodeDocumentViewModel ?? _vm?.ActiveDocument;

    private async void TabContextSave_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        await _vm.SaveCodeDocumentAsync(GetTabMenuDocument(sender));
    }

    private void TabContextClose_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        _ = ConfirmCloseDocumentAsync(GetTabMenuDocument(sender));
    }

    private void TabContextCloseAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var doc = GetTabMenuDocument(sender);
        var group = _vm.FindTabGroupForDocument(doc) ?? _vm.ActiveTabGroup;
        _ = ConfirmCloseManyAsync(group.Documents);
    }

    private void TabContextCloseOthers_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var keep = GetTabMenuDocument(sender);
        var group = _vm.FindTabGroupForDocument(keep) ?? _vm.ActiveTabGroup;
        _ = ConfirmCloseManyAsync(group.Documents.Where(d => !ReferenceEquals(d, keep)));
    }

    private void TabContextNewTab_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.NewTabCommand, null);
    }

    private void TabContextNewHorizontalGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.NewHorizontalTabGroupCommand, null);
    }

    private void TabContextNewVerticalGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.NewVerticalTabGroupCommand, null);
    }

    private void TabContextMoveNextGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.MoveToNextTabGroupCommand, null);
    }

    private void TabContextMovePreviousGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.MoveToPreviousTabGroupCommand, null);
    }

    private void TabContextUseHorizontalGroups_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.UseHorizontalTabGroupsCommand, null);
    }

    private void TabContextUseVerticalGroups_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.UseVerticalTabGroupsCommand, null);
    }

    private async void TabContextCloseGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var group = _vm.ActiveTabGroup;
        var modified = group.Documents.Where(d => d.IsModified).ToList();
        if (modified.Count > 0)
        {
            string message = modified.Count == 1
                ? $"'{modified[0].Title}' has unsaved changes. Close anyway?"
                : $"{modified.Count} documents have unsaved changes. Close anyway?";
            if (!await _vm.Dialogs.ConfirmAsync("Close tab group", message))
                return;
        }
        _vm.CloseTabGroup(group);
    }

    private void TabContextMergeAllGroups_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.MergeAllTabGroupsCommand, null);
    }

    private void ToggleFullScreen_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.ToggleFullScreenCommand, null);
    }

    private void FocusActiveCodeView()
    {
        var view = FindActiveCodeView();
        if (view is not null)
            view.Viewer.Focus();
    }

    // ---------------------------------------------------------------------
    // Debug menu wiring
    // ---------------------------------------------------------------------

    private DebuggerWindow? EnsureDebuggerWindow()
    {
        if (ActiveDebuggerWindow is { IsVisible: true } existing)
            return existing;
        _vm?.OpenDebuggerCommand.Execute(null);
        return ActiveDebuggerWindow;
    }

    private void StartDebugging()
    {
        _ = StartDebuggingAsync();
    }

    private async Task StartDebuggingAsync()
    {
        var window = EnsureDebuggerWindow();
        if (window is null)
            return;
        await window.ShowStartDebuggingDialogAsync();
    }

    private async void StartDebugging_Click(object? sender, RoutedEventArgs e) => await StartDebuggingAsync();

    private async Task StartWithoutDebuggingAsync()
    {
        if (_vm is null)
            return;
        try
        {
            var program = _vm.CurrentAssembly?.Path ?? "";
            var vm = new DebugProgramDialogViewModel(
                program, null, null, _vm.DebuggerStopAtEntryDefault, null,
                runtimeVersions: null, optionsCache: _vm.DebuggerProgramOptionsCache);
            var dialog = new DebugProgramDialog(vm, _vm.Dialogs);
            ActiveDebugProgramDialog = dialog;
            bool accepted;
            try
            {
                accepted = await dialog.ShowDialog<bool>(this);
            }
            finally
            {
                if (ReferenceEquals(ActiveDebugProgramDialog, dialog))
                    ActiveDebugProgramDialog = null;
            }
            if (accepted && dialog.ResultRequest is { } request)
            {
                var window = EnsureDebuggerWindow();
                if (window is not null)
                {
                    await window.StartWithoutDebuggingAsync(request.ProgramPath, request.Arguments,
                        request.WorkingDirectory, request.EnvironmentVariables);
                }
            }
        }
        catch
        {
            // best effort
        }
    }

    private async void StartWithoutDebugging_Click(object? sender, RoutedEventArgs e) => await StartWithoutDebuggingAsync();

    private async Task ShowAttachToProcessDialogAsync()
    {
        var window = EnsureDebuggerWindow();
        if (window is not null)
            await window.ShowAttachToProcessDialogAsync();
    }

    private async void AttachToProcess_Click(object? sender, RoutedEventArgs e) => await ShowAttachToProcessDialogAsync();

    private async Task ShowExceptionSettingsDialogAsync()
    {
        var window = EnsureDebuggerWindow();
        if (window is not null)
            await window.ShowExceptionSettingsDialogAsync();
    }

    private async void DebugExceptionSettings_Click(object? sender, RoutedEventArgs e) => await ShowExceptionSettingsDialogAsync();

    private async Task ShowModulesDialogAsync()
    {
        var window = EnsureDebuggerWindow();
        if (window is not null)
            await window.ShowModulesDialogAsync();
    }

    private async void DebugModules_Click(object? sender, RoutedEventArgs e) => await ShowModulesDialogAsync();

    private void DebugBreakpoints_Click(object? sender, RoutedEventArgs e)
    {
        var window = EnsureDebuggerWindow();
        window?.Activate();
    }

    private void DebugOutput_Click(object? sender, RoutedEventArgs e) => _vm?.ShowBottomDock(BottomDockTab.Output);

    private async Task DebugContinueAsync()
    {
        if (ActiveDebuggerWindow is { ViewModel.CanContinue: true } window)
            await window.ContinueAsync();
        else
            StartDebugging();
    }

    private void DebugContinue_Click(object? sender, RoutedEventArgs e) => _ = DebugContinueAsync();

    private async Task DebugPauseAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.PauseAsync();
    }

    private void DebugPause_Click(object? sender, RoutedEventArgs e) => _ = DebugPauseAsync();

    private async Task DebugStopAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.StopAsync();
    }

    private void DebugStop_Click(object? sender, RoutedEventArgs e) => _ = DebugStopAsync();

    private async Task DebugRestartAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.RestartAsync();
    }

    private void DebugRestart_Click(object? sender, RoutedEventArgs e) => _ = DebugRestartAsync();

    private async Task DebugStepOverAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.StepOverAsync();
    }

    private void DebugStepOver_Click(object? sender, RoutedEventArgs e) => _ = DebugStepOverAsync();

    private async Task DebugStepIntoAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.StepIntoAsync();
    }

    private void DebugStepInto_Click(object? sender, RoutedEventArgs e) => _ = DebugStepIntoAsync();

    private async Task DebugStepOutAsync()
    {
        if (ActiveDebuggerWindow is { } window)
            await window.StepOutAsync();
    }

    private void DebugStepOut_Click(object? sender, RoutedEventArgs e) => _ = DebugStepOutAsync();

    private async Task ToggleBreakpointAtCaretAsync()
    {
        if (_vm is null)
            return;
        var doc = _vm.ActiveDocument;
        if (doc is { IsEditableIl: false, Kind: CodeDocumentKind.CSharp or CodeDocumentKind.IL } &&
            DebugIntegration is { } integration)
        {
            await integration.ToggleBreakpointAtDocumentLineAsync(doc, doc.CaretLine, doc.CaretColumn);
            return;
        }
        if (ActiveDebuggerWindow is { } window)
        {
            var file = window.ViewModel.SourceFilePath;
            var line = _vm.ActiveDocument?.CaretLine ?? 1;
            if (!string.IsNullOrWhiteSpace(file))
            {
                await window.ToggleBreakpointAsync(file, line);
                return;
            }
        }
        _vm.StatusMessage = "Open a source-mapped C# or IL document to toggle a breakpoint.";
    }

    private void ToggleBreakpoint_Click(object? sender, RoutedEventArgs e) => _ = ToggleBreakpointAtCaretAsync();

    private async Task ToggleEnableBreakpointAtCaretAsync()
    {
        if (_vm is null || DebugIntegration is null)
            return;
        var doc = _vm.ActiveDocument;
        if (doc is { IsEditableIl: false, Kind: CodeDocumentKind.CSharp or CodeDocumentKind.IL })
        {
            await DebugIntegration.SetBreakpointEnabledAtDocumentLineAsync(doc, doc.CaretLine, null, doc.CaretColumn);
            return;
        }
        if (ActiveDebuggerWindow is { } window && !string.IsNullOrWhiteSpace(window.ViewModel.SourceFilePath))
        {
            var file = window.ViewModel.SourceFilePath;
            var line = _vm.ActiveDocument?.CaretLine ?? 1;
            var existing = DebugIntegration.FindBreakpointForSource(file, line);
            if (existing is not null)
            {
                await DebugIntegration.SetBreakpointEnabledAtSourceAsync(existing.FilePath, existing.Line, !existing.Enabled);
                return;
            }
        }
        _vm.StatusMessage = "There is no breakpoint at the current line to enable or disable.";
    }

    private void DebugToggleEnableBreakpoint_Click(object? sender, RoutedEventArgs e) =>
        _ = ToggleEnableBreakpointAtCaretAsync();

    private async Task DebugDeleteAllBreakpointsAsync()
    {
        if (_vm is null || DebugIntegration is null)
            return;
        await DebugIntegration.ClearAllBreakpointsAsync();
        _vm.StatusMessage = "All breakpoints deleted.";
    }

    private void DebugDeleteAllBreakpoints_Click(object? sender, RoutedEventArgs e) =>
        _ = DebugDeleteAllBreakpointsAsync();

    private async Task DebugSetAllBreakpointsEnabledAsync(bool enabled)
    {
        if (_vm is null || DebugIntegration is null)
            return;
        int count = await DebugIntegration.SetAllBreakpointsEnabledAsync(enabled);
        if (count > 0)
            _vm.StatusMessage = enabled ? $"Enabled {count} breakpoint(s)." : $"Disabled {count} breakpoint(s).";
    }

    private void DebugEnableAllBreakpoints_Click(object? sender, RoutedEventArgs e) =>
        _ = DebugSetAllBreakpointsEnabledAsync(true);

    private void DebugDisableAllBreakpoints_Click(object? sender, RoutedEventArgs e) =>
        _ = DebugSetAllBreakpointsEnabledAsync(false);

    private async Task ShowNextStatementAsync()
    {
        if (DebugIntegration is not null)
            await DebugIntegration.ShowNextStatementAsync();
    }

    private void DebugShowNextStatement_Click(object? sender, RoutedEventArgs e) =>
        _ = ShowNextStatementAsync();

    private async Task GoToDisassemblyAsync()
    {
        if (_vm?.ActiveDocument is not { } doc || DebugIntegration is null)
            return;
        await DebugIntegration.GoToDisassemblyAsync(doc, doc.CaretLine, doc.CaretColumn);
    }

    private void DebugGoToDisassembly_Click(object? sender, RoutedEventArgs e) =>
        _ = GoToDisassemblyAsync();

    private void DebugOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        _vm.SettingsRequestedPageKey = "debugger.general";
        Execute(_vm.SettingsCommand, null);
    }

    private void HelpLatestRelease_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/0xd4d/dnSpy/releases");
    private void HelpIssues_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/0xd4d/dnSpy/issues");
    private void HelpWiki_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/0xd4d/dnSpy/wiki");
    private void HelpSourceCode_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/0xd4d/dnSpy");


    private void OnExtensionContributionsChanged(object? sender, EventArgs e) => SyncExtensionContributions();

    private void SyncExtensionContributions()
    {
        if (MainMenu is null || DockTabButtons is null || DockContentGrid is null)
            return;
        foreach (var item in _extensionMenuItems)
        {
            if (item.Parent is ItemsControl owner && owner.Items is System.Collections.IList list)
            {
                try { list.Remove(item); } catch { }
            }
            else if (item.Parent is MenuItem parentMenu)
            {
                try { parentMenu.Items.Remove(item); } catch { }
            }
        }
        _extensionMenuItems.Clear();
        foreach (var button in _extensionPanelButtons)
        {
            try { DockTabButtons.Children.Remove(button); } catch { }
        }
        _extensionPanelButtons.Clear();
        foreach (var control in _extensionPanelControls)
        {
            try { DockContentGrid.Children.Remove(control); } catch { }
        }
        _extensionPanelControls.Clear();
        foreach (var button in _extensionToolBarButtons)
        {
            try { MainToolBarPanel.Children.Remove(button); } catch { }
        }
        _extensionToolBarButtons.Clear();
        if (_vm is null)
            return;
        try
        {
            BuildExtensionMenuItems();
            BuildExtensionPanels();
            BuildExtensionToolWindows();
            BuildExtensionToolBarItems();
        }
        catch
        {
            // Extension contribution rendering must never break the shell.
        }
    }

    private static string MenuHeaderText(object? header) =>
        (header?.ToString() ?? "").Replace("_", "").Trim();

    private void BuildExtensionMenuItems()
    {
        if (_vm is null || MainMenu is null)
            return;
        var commands = _vm.Extensions.Commands.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var contribution in _vm.Extensions.MenuItems.OrderBy(m => m.Order))
        {
            if (!commands.TryGetValue(contribution.CommandId, out var command))
                continue;
            var segments = contribution.Path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length == 0)
                segments = new[] { "Extensions", command.Title };
            var rootTitle = segments[0];
            MenuItem? root = MainMenu.Items.OfType<MenuItem>()
                .FirstOrDefault(m => string.Equals(MenuHeaderText(m.Header), rootTitle, StringComparison.OrdinalIgnoreCase));
            if (root is null)
            {
                root = new MenuItem { Header = "_" + rootTitle };
                MainMenu.Items.Add(root);
                _extensionMenuItems.Add(root);
            }
            var current = root;
            for (int i = 1; i < segments.Length - 1; i++)
            {
                var title = segments[i];
                var next = current.Items.OfType<MenuItem>()
                    .FirstOrDefault(m => string.Equals(MenuHeaderText(m.Header), title, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    next = new MenuItem { Header = title };
                    current.Items.Add(next);
                    _extensionMenuItems.Add(next);
                }
                current = next;
            }
            var leafTitle = segments.Length == 1 ? command.Title : segments[^1];
            var leaf = new MenuItem { Header = leafTitle };
            var gesture = contribution.KeyGesture ?? command.KeyGesture;
            if (!string.IsNullOrWhiteSpace(gesture))
            {
                try { leaf.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            leaf.Click += (_, _) =>
            {
                try
                {
                    if (command.CanExecute?.Invoke() != false)
                        command.Execute();
                }
                catch { }
            };
            current.Items.Add(leaf);
            _extensionMenuItems.Add(leaf);
        }
    }

    private void OnExtensionToolWindowOpenRequested(object? sender, string id) => ShowExtensionPanelById(id);

    /// <summary>Shows an extension dock-panel/tool-window contribution by id.</summary>
    public bool ShowExtensionPanelById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        var index = -1;
        for (int i = 0; i < _extensionPanelButtons.Count; i++)
        {
            if (string.Equals(_extensionPanelButtons[i].Tag as string, id, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        if (index < 0 || index >= _extensionPanelControls.Count)
            return false;
        if (_vm is not null)
            _vm.IsBottomDockVisible = true;
        foreach (var child in DockContentGrid.Children.OfType<Control>())
            child.IsVisible = false;
        for (int i = 0; i < _extensionPanelControls.Count; i++)
            _extensionPanelControls[i].IsVisible = i == index;
        for (int i = 0; i < _extensionPanelButtons.Count; i++)
        {
            _extensionPanelButtons[i].Classes.Set("active", i == index);
        }
        return true;
    }

    private void BuildExtensionToolBarItems()
    {
        if (_vm is null || MainToolBarPanel is null)
            return;
        var commands = _vm.Extensions.Commands.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var item in _vm.Extensions.ToolBarItems.OrderBy(t => t.Order))
        {
            if (!commands.TryGetValue(item.CommandId, out var command))
                continue;
            var button = new Button { Content = item.Title };
            button.Classes.Add("toolbar");
            ToolTip.SetTip(button, item.ToolTip ?? command.Title);
            button.Click += (_, _) =>
            {
                try
                {
                    if (command.CanExecute?.Invoke() != false)
                        command.Execute();
                }
                catch { }
            };
            MainToolBarPanel.Children.Add(button);
            _extensionToolBarButtons.Add(button);
        }
    }

    private void BuildExtensionToolWindows()
    {
        if (_vm is null || MainMenu is null)
            return;
        var viewRoot = MainMenu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(MenuHeaderText(m.Header), "View", StringComparison.OrdinalIgnoreCase));
        if (viewRoot is null)
            return;
        foreach (var toolWindow in _vm.Extensions.ToolWindows)
        {
            var tw = toolWindow;
            var item = new MenuItem { Header = tw.Title };
            item.Click += (_, _) =>
            {
                try { _vm?.Extensions.OpenToolWindow(tw.Id); }
                catch { }
            };
            viewRoot.Items.Add(item);
            _extensionMenuItems.Add(item);
        }
    }

    private void BuildExtensionPanels()
    {
        if (_vm is null || DockTabButtons is null || DockContentGrid is null)
            return;
        var host = _vm;
        foreach (var contribution in host.Extensions.Panels)
        {
            Control? view = null;
            try
            {
                view = CreateExtensionPanelView(contribution);
            }
            catch { }
            if (view is null)
                continue;
            view.IsVisible = false;
            if (view is Control c)
                Grid.SetRow(c, 0);
            DockContentGrid.Children.Add(view);
            _extensionPanelControls.Add(view);
            var button = new Button { Content = contribution.Title, Tag = contribution.Id };
            button.Classes.Add("dock-tab");
            button.Click += (_, _) =>
            {
                host.IsBottomDockVisible = true;
                foreach (var child in DockContentGrid.Children.OfType<Control>())
                {
                    if (child == view)
                        continue;
                    child.IsVisible = false;
                }
                foreach (var panel in _extensionPanelControls)
                    panel.IsVisible = ReferenceEquals(panel, view);
            };
            DockTabButtons.Children.Add(button);
            _extensionPanelButtons.Add(button);
        }
    }

    private static Control? CreateExtensionPanelView(ExtensionPanelContribution contribution)
    {
        var obj = contribution.CreateView();
        if (obj is Control control)
            return control;
        var panel = new StackPanel { Margin = new Avalonia.Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = contribution.Title, FontSize = 15, FontWeight = FontWeight.SemiBold });
        if (obj is null)
        {
            panel.Children.Add(new TextBlock { Text = "Extension panel has no view.", Foreground = Brushes.Gray });
            return panel;
        }
        var textBlocks = new List<(System.Reflection.PropertyInfo Property, TextBlock Text)>();
        foreach (var property in obj.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
                continue;
            if (property.PropertyType == typeof(string) && property.CanRead)
            {
                var tb = new TextBlock { Text = property.GetValue(obj) as string ?? "" };
                panel.Children.Add(tb);
                textBlocks.Add((property, tb));
            }
            else if (typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType) && property.CanRead)
            {
                if (property.GetValue(obj) is System.Windows.Input.ICommand command)
                {
                    var button = new Button { Content = SplitWords(property.Name.Replace("Command", "")) };
                    button.Click += (_, _) =>
                    {
                        try { if (command.CanExecute(null)) command.Execute(null); } catch { }
                        foreach (var (p, tb) in textBlocks)
                            tb.Text = p.GetValue(obj) as string ?? "";
                    };
                    panel.Children.Add(button);
                }
            }
        }
        return panel;
    }

    private static string SplitWords(string name)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
