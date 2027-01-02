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
    private readonly List<Control> _extensionToolBarButtons = new();
    private bool _windowGeometryRestored;
    private bool _bookmarkChordB;
    private bool _updatingDebugToolbar;
    private DispatcherTimer? _explorerSelectionTimer;
    private TreeNodeViewModel? _explorerKeyboardTarget;
    private TreeNodeViewModel? _explorerDragRoot;
    private Point _explorerDragStart;
    private int _explorerDragOriginalIndex = -1;
    private bool _explorerDragActive;
    private bool _explorerSuppressOpen;
    private bool _explorerSyncingSelection;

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

    /// <summary>The most recently opened Add New NetModule options dialog (used by tests).</summary>
    public NetModuleOptionsDialog? ActiveNetModuleOptionsDialog { get; private set; }

    /// <summary>The most recently opened metadata editor dialog (used by automation and tests).</summary>
    public MetadataEditorDialog? ActiveMetadataDialog { get; private set; }

    /// <summary>The most recently opened Export to Project dialog (used by automation and tests).</summary>
    public ExportToProjectDialog? ActiveExportToProjectDialog { get; private set; }

    /// <summary>The most recently opened Save Module dialog (used by automation and tests).</summary>
    public SaveModuleDialog? ActiveSaveModuleDialog { get; private set; }

    /// <summary>The most recently opened Save Multi-Module dialog (used by automation and tests).</summary>
    public SaveMultiModuleDialog? ActiveSaveMultiModuleDialog { get; private set; }

    /// <summary>The most recently opened Save Hex Options dialog (used by automation and tests).</summary>
    public SaveHexOptionsDialog? ActiveSaveHexOptionsDialog { get; private set; }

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
    /// <summary>When true, CLI --width/--height take precedence over persisted bounds.</summary>
    public bool HasExplicitWindowSize { get; set; }

    public bool ConfirmAddType() => ActiveAddTypeDialog?.Accept() == true;

    public void CancelAddType() => ActiveAddTypeDialog?.Cancel();

    public MainWindow()
    {
        StartupProfiler.Mark("window: InitializeComponent started");
        Localization.EnsureResources();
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
        ExplorerTree.AddHandler(PointerMovedEvent, ExplorerTree_PointerMovedRootDrag, RoutingStrategies.Tunnel, handledEventsToo: true);
        ExplorerTree.AddHandler(PointerReleasedEvent, ExplorerTree_PointerReleasedRootDrag, RoutingStrategies.Tunnel, handledEventsToo: true);
        Closing += OnWindowClosing;
        Opened += OnWindowOpened;
        Opened += (_, _) =>
        {
            try { _vm?.NotifyAppLoadedExtensions(); } catch { }
        };
        Closed += (_, _) =>
        {
            CultureService.Changed -= OnCultureChanged;
            SaveWindowGeometry();
            try { _vm?.Extensions.RaiseMainWindowClosed(); } catch { }
            try { _vm?.ShutdownExtensions(); } catch { }
            try { DebugIntegration?.Dispose(); } catch { }
            DebugIntegration = null;
            _vm?.Workspace.Dispose();
        };
        PropertyChanged += OnWindowPropertyChanged;
        CultureService.Changed += OnCultureChanged;
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        SaveWindowGeometry();
        if (_vm is not null && !_forceClose)
        {
            var legacyArgs = new System.ComponentModel.CancelEventArgs();
            if (_vm.Extensions.RaiseMainWindowClosing(legacyArgs) || legacyArgs.Cancel)
            {
                e.Cancel = true;
                return;
            }
        }
        if (!_forceClose && _vm?.HasModifiedDocumentsOrAssemblies == true)
        {
            e.Cancel = true;
            if (_confirmingClose || _vm is null)
                return;
            _confirmingClose = true;
            try
            {
                bool close = await _vm.DocumentSaver.AskUserToSaveIfModifiedAsync(
                    _vm.AllDocuments.ToList(),
                    _vm.Workspace.Assemblies.ToList());
                if (close)
                {
                    SaveWindowGeometry();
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
            _vm.NetModuleOptionsDialogRequested -= OnNetModuleOptionsDialogRequested;
            _vm.DebuggerWindowRequested -= OnDebuggerWindowRequested;
            _vm.CodeEditRequested -= OnCodeEditRequested;
            _vm.AddTypeDialogRequested -= OnAddTypeDialogRequested;
            _vm.MetadataDialogRequested -= OnMetadataDialogRequested;
            _vm.IlInstructionsDialogRequested -= OnIlInstructionsDialogRequested;
            _vm.ExportToProjectDialogRequested -= OnExportToProjectDialogRequested;
            _vm.SaveModuleDialogRequested -= OnSaveModuleDialogRequested;
            _vm.SaveMultiModuleDialogRequested -= OnSaveMultiModuleDialogRequested;
            _vm.EditResourceElementDialogHandler = null;
            _vm.CreateImageListResourceDialogHandler = null;
            _vm.SaveModuleDialogAsyncHandler = null;
            _vm.SaveMultiModuleDialogAsyncHandler = null;
            _vm.SaveHexDialogAsyncHandler = null;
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
            _vm.ToolWindowLayoutChanged -= OnToolWindowLayoutChanged;
            _vm.RequestOpenUrl -= OnRequestOpenUrl;
            _vm.DebugAttachRequested -= OnDebugAttachRequested;
            _vm.RestartAsAdministratorStarted -= OnRestartAsAdministratorStarted;
            _vm.Extensions.ContributionsChanged -= OnExtensionContributionsChanged;
            _vm.Extensions.ToolWindowOpenRequested -= OnExtensionToolWindowOpenRequested;
            _vm.Extensions.ToolWindowCloseRequested -= OnExtensionToolWindowCloseRequested;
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
            _vm.NetModuleOptionsDialogRequested += OnNetModuleOptionsDialogRequested;
            _vm.DebuggerWindowRequested += OnDebuggerWindowRequested;
            _vm.CodeEditRequested += OnCodeEditRequested;
            _vm.AddTypeDialogRequested += OnAddTypeDialogRequested;
            _vm.MetadataDialogRequested += OnMetadataDialogRequested;
            _vm.IlInstructionsDialogRequested += OnIlInstructionsDialogRequested;
            _vm.ExportToProjectDialogRequested += OnExportToProjectDialogRequested;
            _vm.SaveModuleDialogRequested += OnSaveModuleDialogRequested;
            _vm.SaveMultiModuleDialogRequested += OnSaveMultiModuleDialogRequested;
            _vm.EditResourceElementDialogHandler = OnEditResourceElementRequestedAsync;
            _vm.CreateImageListResourceDialogHandler = OnCreateImageListResourceRequestedAsync;
            _vm.SaveModuleDialogAsyncHandler = ShowSaveModuleDialogAsync;
            _vm.SaveMultiModuleDialogAsyncHandler = ShowSaveMultiModuleDialogAsync;
            _vm.SaveHexDialogAsyncHandler = ShowSaveHexOptionsDialogAsync;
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
            _vm.ToolWindowLayoutChanged += OnToolWindowLayoutChanged;
            _vm.RequestOpenUrl += OnRequestOpenUrl;
            _vm.DebugAttachRequested += OnDebugAttachRequested;
            _vm.RestartAsAdministratorStarted += OnRestartAsAdministratorStarted;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.Extensions.ContributionsChanged += OnExtensionContributionsChanged;
            _vm.Extensions.ToolWindowOpenRequested += OnExtensionToolWindowOpenRequested;
            _vm.Extensions.ToolWindowCloseRequested += OnExtensionToolWindowCloseRequested;
        }
        SyncExtensionContributions();
        UpdateTabGroupLayout();
        ApplyToolWindowLayout();
        UpdateDynamicMenuHeaders();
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
        if (e.PropertyName is nameof(MainWindowViewModel.ActiveDocument)
            or nameof(MainWindowViewModel.IsDocumentVisible)
            or nameof(MainWindowViewModel.CurrentAssembly)
            or nameof(MainWindowViewModel.HasModifiedDocumentsOrAssemblies)
            or nameof(MainWindowViewModel.ExplorerVisible)
            or nameof(MainWindowViewModel.ToolWindows))
        {
            UpdateDynamicMenuHeaders();
        }
        if (e.PropertyName is nameof(MainWindowViewModel.ExplorerVisible)
            or nameof(MainWindowViewModel.IsBottomDockVisible))
        {
            ApplyToolWindowLayout();
        }
        UpdateDebugToolbarState();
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
                _vm.StatusMessage = Localization.T("Finish or close the open IL Instructions dialog before editing another method.");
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
                _vm.StatusMessage = Localization.T("Finish or close the open metadata dialog before editing another entity.");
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
        var viewModel = _vm.CreateExportToProjectViewModel(assembly);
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

    private async Task<bool> OnEditResourceElementRequestedAsync(AssemblyTreeNode node)
    {
        if (_vm is null || node.MetadataObject is not ResourceElementRef element)
            return false;
        var options = element.Options;
        if (ResourceOperations.IsImageListStreamerElement(options))
        {
            var vm = new ImageListSettingsViewModel(options.Name, options);
            var dialog = new ImageListDialog(vm, v => v.BuildOptions(out _), Localization.T("Edit Resource"));
            if (!await dialog.ShowDialog<bool>(this))
                return false;
            return _vm.ApplyImageListResourceEdit(node, vm);
        }
        if (ResourceOperations.IsSerializedImageElement(options) || ResourceOperations.IsRawImageElement(options))
        {
            var vm = new ImageResourceElementSettingsViewModel(options);
            var dialog = new ImageResourceElementSettingsDialog(vm, v => v.BuildOptions(out _));
            if (!await dialog.ShowDialog<bool>(this))
                return false;
            var updated = vm.BuildOptions(out var error);
            if (updated is not null)
                return _vm.ApplyResourceElementSettings(node, updated);
            if (error is not null)
                _vm.StatusMessage = error;
            return false;
        }
        {
            var vm = new ResourceElementSettingsViewModel(options);
            var dialog = new ResourceElementSettingsDialog(vm, v => v.BuildOptions(out _));
            if (!await dialog.ShowDialog<bool>(this))
                return false;
            var updated = vm.BuildOptions(out var error);
            if (updated is not null)
                return _vm.ApplyResourceElementSettings(node, updated);
            if (error is not null)
                _vm.StatusMessage = error;
            return false;
        }
    }

    private async Task<bool> OnCreateImageListResourceRequestedAsync(AssemblyTreeNode? node)
    {
        if (_vm is null)
            return false;
        var target = node ?? _vm.Explorer.SelectedNode?.Node ?? _vm.CurrentAssembly?.Tree;
        if (target is null)
            return false;
        var vm = new ImageListSettingsViewModel("my.ImageStream");
        var dialog = new ImageListDialog(vm, v => v.BuildOptions(out _), Localization.T("Create System.Windows.Forms.ImageListStreamer Resource"));
        if (!await dialog.ShowDialog<bool>(this))
            return false;
        var options = vm.BuildOptions(out var error);
        if (options is not null)
            return _vm.ApplyImageListResource(vm, target);
        if (error is not null)
        {
            _vm.StatusMessage = error;
            await _vm.Dialogs.ShowMessageAsync(Localization.T("Create ImageListStreamer Resource"), error, isError: true);
        }
        return false;
    }

    private async Task<bool> ShowSaveModuleDialogAsync(LoadedAssembly assembly)
    {
        if (_vm is null)
            return false;
        var dialog = new SaveModuleDialog(assembly, _vm.Dialogs,
            saveAsync: (asm, path, options) => _vm.SaveAssemblyWithOptionsAsync(asm, path, options));
        ActiveSaveModuleDialog = dialog;
        try
        {
            return await dialog.ShowDialog<bool>(this);
        }
        finally
        {
            if (ReferenceEquals(ActiveSaveModuleDialog, dialog))
                ActiveSaveModuleDialog = null;
        }
    }

    private async Task<bool> ShowSaveMultiModuleDialogAsync(IReadOnlyList<LoadedAssembly> assemblies)
    {
        if (_vm is null || assemblies.Count == 0)
            return false;
        var dialog = new SaveMultiModuleDialog(assemblies,
            saveAsync: (asm, path, options) => _vm.SaveAssemblyWithOptionsAsync(asm, path, options),
            dialogs: _vm.Dialogs);
        ActiveSaveMultiModuleDialog = dialog;
        try
        {
            return await dialog.ShowDialog<bool>(this);
        }
        finally
        {
            if (ReferenceEquals(ActiveSaveMultiModuleDialog, dialog))
                ActiveSaveMultiModuleDialog = null;
        }
    }

    private async Task<bool> ShowSaveHexOptionsDialogAsync(CodeDocumentViewModel doc)
    {
        if (_vm is null)
            return false;
        var model = new SaveHexOptionsViewModel(doc, _vm.Dialogs);
        var dialog = new SaveHexOptionsDialog(model);
        ActiveSaveHexOptionsDialog = dialog;
        try
        {
            var ok = await dialog.ShowDialog<bool>(this);
            if (!ok)
                return false;
            return await _vm.SaveHexDocumentToPathAsync(doc, model.FileName);
        }
        finally
        {
            if (ReferenceEquals(ActiveSaveHexOptionsDialog, dialog))
                ActiveSaveHexOptionsDialog = null;
        }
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
            saveAsync: (asm, path, options) => _vm.SaveAssemblyWithOptionsAsync(asm, path, options),
            dialogs: _vm.Dialogs);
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

    private void OnRequestOpenUrl(object? sender, string url) => _ = OpenUrlAsync(url);

    private void OnRestartAsAdministratorStarted(object? sender, EventArgs e)
    {
        // Saving/confirmation already ran before the elevated process was launched; force-close so the
        // unsaved-changes prompt isn't shown a second time and a canceled prompt can't leave a duplicate instance.
        _forceClose = true;
        Close();
    }

    private async void OnDebugAttachRequested(object? sender, (int? Pid, string? ProcessName) request)
    {
        if (_vm is null)
            return;
        try
        {
            int? pid = request.Pid;
            if (pid is null && !string.IsNullOrWhiteSpace(request.ProcessName))
            {
                var ext = _vm.Extensions.Get<IDebuggerExtension>();
                var process = ext?.GetProcesses().FirstOrDefault(p =>
                    string.Equals(p.Name, request.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileNameWithoutExtension(p.Name), request.ProcessName, StringComparison.OrdinalIgnoreCase));
                if (process is not null)
                    pid = process.Id;
            }
            if (pid is null)
            {
                _vm.StatusMessage = string.Format(Localization.T("Attach target '{0}' was not found."), request.ProcessName);
                return;
            }
            var window = EnsureDebuggerWindow();
            if (window is null)
            {
                _vm.StatusMessage = Localization.T("Debugger window could not be opened.");
                return;
            }
            window.Activate();
            await window.AttachAsync(pid.Value);
        }
        catch (Exception ex)
        {
            if (_vm is not null)
                _vm.StatusMessage = string.Format(Localization.T("Attach failed: {0}"), ex.Message);
        }
    }

    private void UpdateDebugToolbarState()
    {
        if (_updatingDebugToolbar)
            return;
        _updatingDebugToolbar = true;
        try
        {
            var vm = ActiveDebuggerWindow?.ViewModel;
            bool active = vm is not null && vm.IsActive;
            DebugContinueButton.IsEnabled = active && vm is not null && vm.CanContinue;
            DebugPauseButton.IsEnabled = active && vm is not null && vm.CanPause;
            DebugStopButton.IsEnabled = active && vm is not null && vm.CanStop;
            DebugRestartButton.IsEnabled = vm is not null && vm.CanRestart;
            DebugStepOverButton.IsEnabled = active && vm is not null && vm.CanStep;
            DebugStepIntoButton.IsEnabled = active && vm is not null && vm.CanStep;
            DebugStepOutButton.IsEnabled = active && vm is not null && vm.CanStep;
        }
        finally
        {
            _updatingDebugToolbar = false;
        }
    }

    private void UpdateDynamicMenuHeaders()
    {
        if (_vm is null)
            return;
        try
        {
            var doc = _vm.ActiveDocument;
            if (this.FindControl<MenuItem>("FileSaveCodeMenuItem") is { } saveCode)
            {
                saveCode.Header = doc is { IsModified: true }
                    ? string.Format(Localization.T("_Save {0}…"), doc.Title)
                    : Localization.T("_Save Code…");
                saveCode.IsEnabled = doc is not null;
            }
            if (this.FindControl<MenuItem>("FileSaveModuleMenuItem") is { } saveModule)
            {
                saveModule.Header = _vm.CurrentAssembly is { } assembly
                    ? string.Format(Localization.T("Save _Module ({0})…"), assembly.FileName)
                    : Localization.T("Save _Module…");
                saveModule.IsEnabled = _vm.SaveModuleCommand.CanExecute(null);
            }
            if (this.FindControl<MenuItem>("FileCloseAllMenuItem") is { } closeAll)
                closeAll.IsEnabled = _vm.AllDocuments.Any();
        }
        catch
        {
            // dynamic menu header update is best effort
        }
    }

    private void ThemesMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || _vm is null)
            return;
        menu.Items.Clear();
        var themes = ThemeManager.AllSelectableThemes
            .Where(t => !t.IsHighContrast || ThemeManager.ShowAllThemes || ThemeManager.IsHighContrast || ReferenceEquals(t, ThemeManager.Current))
            .ToList();
        if (themes.Count == 0)
            themes = ThemeManager.All.ToList();
        var current = ThemeManager.Current;
        foreach (var theme in themes)
        {
            var item = new MenuItem
            {
                Header = Localization.T(string.IsNullOrWhiteSpace(theme.MenuName) ? theme.DisplayName : theme.MenuName),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = ReferenceEquals(theme, current) ||
                            string.Equals(theme.ThemeId, ThemeManager.CurrentThemeId, StringComparison.OrdinalIgnoreCase),
            };
            var id = theme.ThemeId;
            item.Click += (_, _) => _vm?.ApplyTheme(id);
            menu.Items.Add(item);
        }
    }

    private void UiLanguageMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || _vm is null)
            return;
        menu.Items.Clear();
        foreach (var option in CultureService.AvailableCultures)
        {
            var item = new MenuItem
            {
                Header = Localization.T(string.IsNullOrEmpty(option.Code) ? option.DisplayName : option.DisplayName.Replace("_", "__")),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = string.Equals(CultureService.CurrentCode, option.Code, StringComparison.OrdinalIgnoreCase),
            };
            var code = option.Code;
            item.Click += (_, _) => _vm?.SetCulture(code);
            menu.Items.Add(item);
        }
    }

    private void MoveGroupAfterMenu_SubmenuOpened(object? sender, RoutedEventArgs e) => PopulateMoveGroupMenu(sender as MenuItem, after: true);

    private void MoveGroupBeforeMenu_SubmenuOpened(object? sender, RoutedEventArgs e) => PopulateMoveGroupMenu(sender as MenuItem, after: false);

    private void PopulateMoveGroupMenu(MenuItem? menu, bool after)
    {
        if (menu is null || _vm is null)
            return;
        menu.Items.Clear();
        var active = _vm.ActiveTabGroup;
        foreach (var group in _vm.TabGroups)
        {
            if (ReferenceEquals(group, active))
                continue;
            var first = group.ActiveDocument?.Title ?? group.Documents.FirstOrDefault()?.Title ?? Localization.T("(empty)");
            var header = string.Format(Localization.T("_{0} tab(s) — {1}"), group.Documents.Count, first);
            var item = new MenuItem { Header = header };
            var target = group;
            item.Click += (_, _) => _vm.MoveActiveGroup(target, after);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = Localization.T("(No other tab groups)"), IsEnabled = false });
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        ApplyLocalization();
        RestoreWindowGeometry();
        ApplyToolWindowLayout();
        UpdateDebugToolbarState();
        UpdateDynamicMenuHeaders();
    }

    /// <summary>Keeps shell chrome resources synchronized; XAML binds via DynamicResource.</summary>
    private void ApplyLocalization()
    {
        Localization.EnsureResources();
        foreach (var button in this.GetVisualDescendants().OfType<Button>())
        {
            if (button.ContextMenu is { } menu)
                LocalizeTabContextMenu(menu);
        }
        UpdateDynamicMenuHeaders();
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyCultureChange();
        else
            Dispatcher.UIThread.Post(ApplyCultureChange);
    }

    private void ApplyCultureChange()
    {
        ApplyLocalization();
        _vm?.RefreshCultureDependentStrings();
        if (IsVisible)
            ApplyToolWindowLayout();
    }

    private void TabButton_Loaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu })
            LocalizeTabContextMenu(menu);
    }

    private static void LocalizeTabContextMenu(ContextMenu menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is string key && key.Length > 0)
                item.Header = CultureService.GetString(key, Localization.KeyText(key, key));
        }
    }

    private void RestoreWindowGeometry()
    {
        if (_windowGeometryRestored || _vm is null)
            return;
        _windowGeometryRestored = true;
        try
        {
            var settings = _vm.SettingsService.Current;
            double width = settings.WindowWidth > 0 ? settings.WindowWidth : Width;
            double height = settings.WindowHeight > 0 ? settings.WindowHeight : Height;
            width = Math.Max(MinWidth, width);
            height = Math.Max(MinHeight, height);
            PixelRect? workArea = null;
            try
            {
                workArea = Screens?.Primary?.WorkingArea;
            }
            catch { }
            double left = settings.WindowLeft ?? double.NaN;
            double top = settings.WindowTop ?? double.NaN;
            if (workArea is { } wa)
            {
                double scale = 1.0;
                try { scale = Screens?.Primary?.Scaling ?? 1.0; } catch { }
                if (scale <= 0) scale = 1.0;
                double maxWidth = wa.Width / scale;
                double maxHeight = wa.Height / scale;
                width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, maxWidth));
                height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, maxHeight));
                double minLeft = wa.X / scale;
                double maxLeft = (wa.X + wa.Width) / scale - width;
                double minTop = wa.Y / scale;
                double maxTop = (wa.Y + wa.Height) / scale - height;
                if (!double.IsNaN(left))
                    left = Math.Clamp(left, minLeft, Math.Max(minLeft, maxLeft));
                if (!double.IsNaN(top))
                    top = Math.Clamp(top, minTop, Math.Max(minTop, maxTop));
            }
            if (!HasExplicitWindowSize)
            {
                Width = width;
                Height = height;
            }
            if (!double.IsNaN(left) && !double.IsNaN(top))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint((int)Math.Round(left), (int)Math.Round(top));
            }
            if (settings.WindowFullScreen)
                WindowState = WindowState.FullScreen;
            else if (settings.WindowMaximized)
                WindowState = WindowState.Maximized;
        }
        catch
        {
            // geometry restore is best effort (headless screens may be unavailable)
        }
    }

    private void SaveWindowGeometry()
    {
        if (_vm is null)
            return;
        try
        {
            var settings = _vm.SettingsService.Current;
            var bounds = Bounds;
            if (bounds.Width >= 400 && bounds.Height >= 300)
            {
                settings.WindowWidth = bounds.Width;
                settings.WindowHeight = bounds.Height;
            }
            if (WindowState != WindowState.FullScreen)
            {
                settings.WindowLeft = Position.X;
                settings.WindowTop = Position.Y;
            }
            settings.WindowMaximized = WindowState == WindowState.Maximized;
            settings.WindowFullScreen = WindowState == WindowState.FullScreen;
            CaptureToolDockSizesFromLayout();
            _vm.SaveToolWindowLayout();
        }
        catch
        {
            // geometry persistence is best effort
        }
    }

    private void OnToolWindowLayoutChanged(object? sender, EventArgs e) => ApplyToolWindowLayout();

    private void ApplyToolWindowLayout()
    {
        ApplyToolWindowDocks();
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
        // Baseline New Window creates a tab in the same window/workspace cloning the active
        // document, keeping a single settings writer and shared workspace.
        _vm.NewTab();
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

    private void OnNetModuleOptionsDialogRequested(object? sender, MainWindowViewModel.NetModuleOptionsDialogRequest request)
    {
        if (_vm is null)
            return;
        if (ActiveNetModuleOptionsDialog is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = new NetModuleOptionsDialog(_vm, request.Assembly);
        ActiveNetModuleOptionsDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveNetModuleOptionsDialog, dialog))
                ActiveNetModuleOptionsDialog = null;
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
        _vm.ActiveDebuggerWindowProvider ??= () => ActiveDebuggerWindow?.ViewModel;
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
        window.ViewModel.PropertyChanged += (_, _) => UpdateDebugToolbarState();
        DebugIntegration?.AttachDebuggerWindow(window, syncStoreToViewModel: true);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActiveDebuggerWindow, window))
                ActiveDebuggerWindow = null;
            UpdateDebugToolbarState();
        };
        window.Show(this);
        UpdateDebugToolbarState();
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
                _vm.StatusMessage = string.Format(Localization.T("Creating {0} {1}{2}{3}…"),
                    dialog.ViewModel.KindName, dialog.ViewModel.Namespace,
                    string.IsNullOrEmpty(dialog.ViewModel.Namespace) ? "" : ".",
                    dialog.ViewModel.Name);
            _vm?.OpenAddTypeEditor(request.Assembly, dialog.ViewModel.GetOptions(), request.Language);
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
                              existingVm.Language == request.Language &&
                              existingVm.IsAddType == (request.NewTypeOptions is not null || request.IsAddType) &&
                              sameAddType;
            if (!sameTarget && !existingVm.IsModified)
            {
                existing.CloseWindow();
            }
            else
            {
                if (!sameTarget)
                    _vm.StatusMessage = Localization.T("Finish or close the open Edit Code window before editing another target.");
                return;
            }
        }
        var window = request.NewTypeOptions is not null
            ? new EditCodeWindow(_vm, request.Assembly, request.NewTypeOptions, request.Language)
            : request.EditAssembly
                ? new EditCodeWindow(_vm, request.Assembly, CompilationKind.EditAssembly, request.Language)
                : request.IsAddType
                    ? new EditCodeWindow(_vm, request.Assembly, request.Namespace ?? "", request.SuggestedName, request.Language)
                    : new EditCodeWindow(_vm, request.Assembly, request.TypeToken, request.MemberToken, request.AddMembersOnly, request.MemberLineOffset, request.Language);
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

    private ReplSessionViewModel? FocusedReplSession()
    {
        if (_vm is null)
            return null;
        if (ReplPanelHost is { IsVisible: true } csharp && csharp.ContainsFocus())
            return csharp.Session;
        if (ReplVbPanelHost is { IsVisible: true } vb && vb.ContainsFocus())
            return vb.Session;
        if (ReplVbPanelHost is { IsVisible: true } vbVisible &&
            string.Equals(_vm.ActiveToolWindow?.Id, MainWindowViewModel.ToolWindowIds.ReplVb, StringComparison.OrdinalIgnoreCase))
            return vbVisible.Session;
        if (ReplPanelHost is { IsVisible: true } csharpVisible)
            return csharpVisible.Session;
        return _vm.ActiveRepl;
    }

    private bool IsPanelContextActive(BottomDockTab tab, Control? panel)
    {
        if (_vm is null)
            return false;
        if (tab == BottomDockTab.Scripting)
        {
            if (ReplPanelHost is { IsVisible: true } csharpRepl && csharpRepl.ContainsFocus())
                return true;
            if (ReplVbPanelHost is { IsVisible: true } vbRepl && vbRepl.ContainsFocus())
                return true;
        }
        if (!_vm.IsBottomDockVisible || _vm.SelectedBottomTab != tab)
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
        if (_vm.Extensions.TryExecuteLegacyKeyBinding(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }
        var ctrl = IsCtrl(e);
        var shift = IsShift(e);
        var alt = IsAlt(e);

        // Search panel owns its baseline Ctrl+letter type/location shortcuts while focused.
        if (SearchPanelHost is not null && SearchPanelHost.ContainsFocus() && SearchPanelHost.HandleSearchShortcut(e))
            return;

        // Bookmarks panel owns its baseline list/filter shortcuts while focused.
        if (BookmarksPanelHost is not null && BookmarksPanelHost.ContainsFocus() && BookmarksPanelHost.HandleBookmarkShortcut(e))
            return;

        // Bookmark chords: Ctrl+K and Ctrl+B followed by a command key (second Ctrl optional).
        if (_bookmarkChordPending)
        {
            var wasB = _bookmarkChordB;
            _bookmarkChordPending = false;
            _bookmarkChordB = false;
            _bookmarkChordTimer?.Stop();
            bool noAlt = !alt;
            bool allowedMods = e.KeyModifiers is KeyModifiers.None or KeyModifiers.Control or KeyModifiers.Shift or (KeyModifiers.Control | KeyModifiers.Shift);
            bool handled = false;
            if (noAlt && allowedMods)
            {
                switch (e.Key)
                {
                    case Key.N:
                        Execute(shift ? _vm.NextBookmarkWithSameLabelCommand : _vm.NextBookmarkCommand, null);
                        handled = true;
                        break;
                    case Key.I:
                        Execute(shift ? _vm.PreviousBookmarkInDocumentCommand : _vm.NextBookmarkInDocumentCommand, null);
                        handled = true;
                        break;
                    case Key.P:
                        Execute(shift ? _vm.PreviousBookmarkWithSameLabelCommand : _vm.PreviousBookmarkCommand, null);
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
                    case Key.D:
                    case Key.X:
                        Execute(_vm.ClearDocumentBookmarksCommand, null);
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
                    case Key.A:
                        Execute(shift ? _vm.DisableAllBookmarksCommand : _vm.EnableAllBookmarksCommand, null);
                        handled = true;
                        break;
                }
            }
            if (handled)
            {
                e.Handled = true;
                return;
            }
            if (wasB && noAlt)
            {
                // Ctrl+B alone falls back to Copy IL Bytes.
                _ = CopySelectedIlBytesAsync();
                e.Handled = true;
                return;
            }
        }
        if (ctrl && !shift && !alt && (e.Key == Key.K || e.Key == Key.B) && !IsTextEditingFocused())
        {
            _bookmarkChordPending = true;
            _bookmarkChordB = e.Key == Key.B;
            EnsureBookmarkChordTimer();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && !alt && e.Key == Key.F2)
        {
            Execute(_vm.RemoveAllBookmarksCommand, null);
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

        if (!ctrl && !shift && !alt && e.Key is Key.F7 or Key.NumPad0)
        {
            FocusActiveCodeView();
            e.Handled = true;
            return;
        }
        if (shift && !ctrl && !alt && e.Key == Key.Escape)
        {
            _vm.HideAllToolWindows();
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
            if (_vm.Explorer.SelectedNode is { IsPlaceholder: false } selectedT && IsExplorerActionable(selectedT.Node))
                _ = _vm.OpenNodeInNewTabAsync(selectedT.Node);
            else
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
            var activeCodeView = FindActiveCodeView();
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            if (activeCodeView is not null && focused is not null &&
                (ReferenceEquals(focused, activeCodeView.Viewer) || activeCodeView.Viewer.IsVisualAncestorOf(focused)))
                Execute(_vm.ResetZoomCommand, null);
            else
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
            _vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.Repl);
            e.Handled = true;
            return;
        }
        if (ctrl && alt && !shift && e.Key == Key.I)
        {
            _vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.ReplVb);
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
                    (FocusedReplSession() ?? _vm.ActiveRepl).ToggleWordWrap();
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
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost) ||
                (ReplVbPanelHost is { IsVisible: true } vbClear && vbClear.ContainsFocus()))
            {
                (FocusedReplSession() ?? _vm.ActiveRepl).ClearScriptScreen();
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
            if (!explorerFocused && _vm.ActiveDocument is not null &&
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
            var focusedForToken = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            bool explorerFocused = focusedForToken is not null &&
                (ReferenceEquals(focusedForToken, ExplorerTree) || ExplorerTree.IsVisualAncestorOf(focusedForToken));
            if (explorerFocused && _vm.Explorer.SelectedNode is { IsPlaceholder: false } selectedTokenNode)
            {
                if (shift)
                    OpenGoToTableRowForNode(selectedTokenNode.Node);
                else
                    OpenGoToTokenForNode(selectedTokenNode.Node);
                e.Handled = true;
                return;
            }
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
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost) ||
                (ReplVbPanelHost is { IsVisible: true } vbSaveCode && vbSaveCode.ContainsFocus()))
            {
                _ = (FocusedReplSession() ?? _vm.ActiveRepl).SaveCodeAsync();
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
            if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost) ||
                (ReplVbPanelHost is { IsVisible: true } vbSaveText && vbSaveText.ContainsFocus()))
            {
                _ = (FocusedReplSession() ?? _vm.ActiveRepl).SaveTextAsync();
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
                _vm.StatusMessage = Localization.T("No IL changes to assemble. Edit the IL first.");
                e.Handled = true;
            }
            else if (_vm.ActiveDocument is not null)
            {
                _ = _vm.SaveActiveCodeAsync();
                e.Handled = true;
            }
            else
            {
                _vm.StatusMessage = Localization.T("Open a document to save code.");
                e.Handled = true;
            }
            return;
        }

        if (ctrl && !shift && !alt && e.Key == Key.O)
        {
            Execute(_vm.OpenAssemblyCommand, null);
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.W)
        {
            // Text editors/viewers own Ctrl+W (Select Current Word); only close the document
            // when focus is outside a text surface.
            if (IsEditableTextEditorFocused() || IsCodeViewerFocused())
                return;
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
            else if (!shift && !ctrl && !alt && !IsTextEditingFocused() &&
                     !IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost) &&
                     !IsPanelContextActive(BottomDockTab.Output, OutputPanelHost) &&
                     !IsPanelContextActive(BottomDockTab.Search, SearchPanelHost) &&
                     !IsPanelContextActive(BottomDockTab.Analyzer, AnalyzerPanelHost) &&
                     !IsPanelContextActive(BottomDockTab.Bookmarks, BookmarksPanelHost))
            {
                FocusActiveCodeView();
                e.Handled = true;
            }
        }
    }

    private void HideFocusedToolWindow()
    {
        if (_vm is null)
            return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is not null && (ReferenceEquals(focused, ExplorerTree) || ExplorerTree.IsVisualAncestorOf(focused)))
        {
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Explorer);
            return;
        }
        if (IsPanelContextActive(BottomDockTab.Search, SearchPanelHost))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Search);
        else if (IsPanelContextActive(BottomDockTab.Analyzer, AnalyzerPanelHost))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Analyzer);
        else if (IsPanelContextActive(BottomDockTab.Output, OutputPanelHost))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Output);
        else if (IsPanelContextActive(BottomDockTab.Scripting, ReplPanelHost))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Repl);
        else if (IsPanelContextActive(BottomDockTab.Bookmarks, BookmarksPanelHost))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks);
        else if (IsPanelContextActive(BottomDockTab.Debug, null))
            _vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Debug);
        else if (_vm.ActiveDocument is not null)
            FocusActiveCodeView();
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
                bool wasB = _bookmarkChordB;
                _bookmarkChordPending = false;
                _bookmarkChordB = false;
                if (wasB)
                    _ = CopySelectedIlBytesAsync();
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

    private bool IsCodeViewerFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is null)
            return false;
        if (focused is DnSpy.App.Controls.CodeView)
            return true;
        return focused.FindAncestorOfType<DnSpy.App.Controls.CodeView>() is not null;
    }

    private bool IsEditableTextEditorFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is null)
            return false;
        if (focused is TextBox or DnSpy.App.Controls.EditableCodeView)
            return true;
        if (focused is Visual v)
        {
            if (v.FindAncestorOfType<DnSpy.App.Controls.EditableCodeView>() is not null)
                return true;
            if (v.FindAncestorOfType<DnSpy.App.Controls.ReplEditorView>() is not null)
                return true;
        }
        return false;
    }

    private bool IsTextEditingFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is null)
            return false;
        if (focused is TextBox or DnSpy.App.Controls.EditableCodeView)
            return true;
        if (focused.FindAncestorOfType<DnSpy.App.Controls.EditableCodeView>() is not null)
            return true;
        if (focused.FindAncestorOfType<DnSpy.App.Controls.ReplEditorView>() is not null)
            return true;
        return false;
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
        var input = await _vm.Dialogs.PromptAsync(Localization.T("Go to Metadata Token"), Localization.T("Metadata token (hex or decimal, e.g. 0x06000021):"), "0x", "0x06000021");
        if (string.IsNullOrWhiteSpace(input))
            return;
        input = input.Trim();
        int token;
        var ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out token)
            : int.TryParse(input, out token) || int.TryParse(input, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out token);
        if (!ok || token == 0)
        {
            _vm.StatusMessage = string.Format(Localization.T("Invalid metadata token: {0}"), input);
            return;
        }
        var node = doc.Assembly.FindNodeByToken(token);
        if (node is null)
        {
            _vm.StatusMessage = string.Format(Localization.T("Token 0x{0:X8} was not found in {1}."), token, doc.Assembly.Name);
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
            if (_vm.Explorer.GetSelectedNodes().Count > 1)
                await _vm.OpenSelectedNodesAsync(newTab: e.KeyModifiers.HasFlag(KeyModifiers.Control));
            else if (_vm.Explorer.SelectedNode is { IsPlaceholder: false } selected)
                await _vm.OpenNodeAsync(selected.Node, newTab: e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            if (_vm.Explorer.GetSelectedNodes().Count > 1)
                _ = _vm.DeleteSelectedNodesAsync();
            else if (_vm.Explorer.SelectedNode is { IsPlaceholder: false } selected)
                _ = _vm.DeleteMetadataNodeForNodeAsync(selected.Node);
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
        {
            // Let the TreeView move selection, then debounce-open the newly selected node.
            ScheduleKeyboardSelectionOpen();
        }
    }

    private void ScheduleKeyboardSelectionOpen()
    {
        if (_vm is null)
            return;
        _explorerKeyboardTarget = _vm.Explorer.SelectedNode;
        if (_explorerKeyboardTarget is null || _explorerKeyboardTarget.IsPlaceholder || !IsExplorerActionable(_explorerKeyboardTarget.Node))
            return;
        if (_explorerSelectionTimer is null)
        {
            _explorerSelectionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _explorerSelectionTimer.Tick += async (_, _) =>
            {
                _explorerSelectionTimer?.Stop();
                var target = _explorerKeyboardTarget;
                _explorerKeyboardTarget = null;
                if (_vm is null || target is null || target.IsPlaceholder)
                    return;
                if (!ReferenceEquals(_vm.Explorer.SelectedNode, target))
                    return;
                if (!IsExplorerActionable(target.Node))
                    return;
                // Preserve the baseline ordering: select first, then open; the open path keeps
                // the final selection on the clicked/selected row (trap 35).
                _vm.Explorer.SelectedNode = target;
                _lastExplorerActivatedKey = null;
                await _vm.OpenNodeAsync(target.Node, newTab: false);
            };
        }
        _explorerSelectionTimer.Stop();
        _explorerSelectionTimer.Start();
    }

    private void ExplorerTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || _explorerSyncingSelection)
            return;
        try
        {
            var selected = new List<TreeNodeViewModel>();
            if (ExplorerTree.SelectedItems is { } items)
            {
                foreach (var item in items)
                    if (item is TreeNodeViewModel node)
                        selected.Add(node);
            }
            if (selected.Count == 0 && ExplorerTree.SelectedItem is TreeNodeViewModel single)
                selected.Add(single);
            if (selected.Count > 0)
            {
                _explorerSyncingSelection = true;
                try { _vm.Explorer.SetSelectedNodes(selected); }
                finally { _explorerSyncingSelection = false; }
            }
        }
        catch
        {
            _explorerSyncingSelection = false;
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
        // Shift+click extends the multi-selection without opening a new tab; Ctrl+click keeps
        // the baseline "open in new tab" behavior.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            var current = _vm.Explorer.GetSelectedNodes().ToList();
            if (!current.Contains(nodeVm))
                current.Add(nodeVm);
            _vm.Explorer.SetSelectedNodes(current);
            _explorerSuppressOpen = true;
            e.Handled = true;
            return;
        }
        // Highlight the pressed row immediately; native TreeView selection alone can lag
        // behind the async open that follows.
        _vm.Explorer.SelectedNode = nodeVm;
        _vm.CancelPendingEntityOpen();
        _explorerClickNewTab = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (nodeVm.Parent is null && nodeVm.Node.Kind == AssemblyNodeKind.Assembly)
        {
            _explorerDragRoot = nodeVm;
            _explorerDragStart = point.Position;
            _explorerDragOriginalIndex = _vm.Explorer.Roots.IndexOf(nodeVm);
            _explorerDragActive = false;
        }
        if (_vm.ExplorerSingleClickExpand && nodeVm.HasChildren && !nodeVm.IsExpanded)
            nodeVm.BeginExpand();
    }

    private void ExplorerTree_PointerMovedRootDrag(object? sender, PointerEventArgs e)
    {
        if (_explorerDragRoot is null || _vm is null)
            return;
        var point = e.GetCurrentPoint(ExplorerTree);
        if (!point.Properties.IsLeftButtonPressed)
        {
            _explorerDragRoot = null;
            return;
        }
        if (!_explorerDragActive)
        {
            var delta = point.Position - _explorerDragStart;
            if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5)
                return;
            _explorerDragActive = true;
            _explorerSuppressOpen = true;
        }
        var targetIndex = GetTopLevelDropIndex(point.Position, forDrag: true);
        if (targetIndex < 0)
            return;
        var currentIndex = _vm.Explorer.Roots.IndexOf(_explorerDragRoot);
        if (currentIndex < 0)
            return;
        targetIndex = Math.Clamp(targetIndex, 0, _vm.Explorer.Roots.Count - 1);
        if (targetIndex != currentIndex)
        {
            _vm.Explorer.Roots.Move(currentIndex, targetIndex);
            _vm.StatusMessage = string.Format(Localization.T("Reordered assemblies (position {0} of {1})."), targetIndex + 1, _vm.Explorer.Roots.Count);
        }
        e.Handled = true;
    }

    private void ExplorerTree_PointerReleasedRootDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (_explorerDragRoot is not null && _explorerDragActive && _vm is not null)
        {
            _vm.SortAssembliesCommand?.CanExecute(null);
            _vm.StatusMessage = string.Format(Localization.T("Reordered assemblies: {0} is now at position {1}."), _explorerDragRoot.Node.DisplayName, _vm.Explorer.Roots.IndexOf(_explorerDragRoot) + 1);
            e.Handled = true;
        }
        _explorerDragRoot = null;
        _explorerDragActive = false;
        _explorerDragOriginalIndex = -1;
    }

    private int GetTopLevelDropIndex(Point position, bool forDrag)
    {
        if (_vm is null)
            return -1;
        var roots = _vm.Explorer.Roots;
        if (roots.Count == 0)
            return 0;
        TreeNodeViewModel? target = null;
        double targetTop = 0, targetBottom = 0;
        foreach (var item in ExplorerTree.GetVisualDescendants().OfType<TreeViewItem>())
        {
            if (item.DataContext is not TreeNodeViewModel node || node.Parent is not null || node.IsPlaceholder)
                continue;
            var bounds = item.Bounds;
            var topLeft = item.TranslatePoint(new Point(0, 0), ExplorerTree);
            if (topLeft is null)
                continue;
            var itemTop = topLeft.Value.Y;
            var itemBottom = itemTop + bounds.Height;
            if (position.Y >= itemTop && position.Y <= itemBottom)
            {
                target = node;
                targetTop = itemTop;
                targetBottom = itemBottom;
                break;
            }
        }
        if (target is null)
        {
            var index = roots.Count;
            foreach (var item in ExplorerTree.GetVisualDescendants().OfType<TreeViewItem>())
            {
                if (item.DataContext is not TreeNodeViewModel node || node.Parent is not null || node.IsPlaceholder)
                    continue;
                var topLeft = item.TranslatePoint(new Point(0, 0), ExplorerTree);
                if (topLeft is null)
                    continue;
                if (topLeft.Value.Y > position.Y)
                {
                    index = Math.Min(index, roots.IndexOf(node));
                }
            }
            return Math.Max(0, index);
        }
        var targetIndex = roots.IndexOf(target);
        if (targetIndex < 0)
            return -1;
        bool after = position.Y > (targetTop + targetBottom) / 2;
        if (forDrag)
            return after ? targetIndex : targetIndex;
        return after ? targetIndex + 1 : targetIndex;
    }

    private async void ExplorerTree_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null)
            return;
        if (_explorerSuppressOpen)
        {
            _explorerSuppressOpen = false;
            e.Handled = true;
            return;
        }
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
        if (node.Kind == AssemblyNodeKind.Reference)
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
        {
            var treeSelected = ExplorerTree.SelectedItems?.OfType<TreeNodeViewModel>().Where(n => !n.IsPlaceholder).ToList()
                ?? new List<TreeNodeViewModel>();
            if (treeSelected.Count > 1 && treeSelected.Contains(nodeVm))
                _vm.Explorer.SetSelectedNodes(treeSelected);
            else
                _vm.Explorer.SelectedNode = nodeVm;
        }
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
            var insertionIndex = GetTopLevelDropIndex(e.GetPosition(ExplorerTree), forDrag: false);
            var beforeRoots = _vm.Explorer.Roots.ToList();
            var rawPaths = new List<string>();
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(path))
                    rawPaths.Add(path);
            }
            var paths = CollectDroppedAssemblies(rawPaths, out int filteredOut);
            if (paths.Count == 0)
            {
                if (filteredOut > 0)
                {
                    var filterName = FilterName(_vm.SettingsService.Current.ExplorerFilterDraggedItems);
                    var message = string.Format(Localization.T("All dropped item(s) were filtered out by the dragged-items filter ({0})."), filterName);
                    _vm.StatusMessage = message;
                    _vm.Output.Add(message, OutputLevel.Warning, "Application");
                }
                e.Handled = true;
                return;
            }
            await _vm.OpenAssemblyPathsAsync(paths);
            if (insertionIndex >= 0)
            {
                var added = _vm.Explorer.Roots.Except(beforeRoots).ToList();
                if (added.Count > 0)
                {
                    int index = Math.Clamp(insertionIndex, 0, Math.Max(0, _vm.Explorer.Roots.Count - added.Count));
                    foreach (var root in added)
                    {
                        var current = _vm.Explorer.Roots.IndexOf(root);
                        if (current >= 0)
                        {
                            _vm.Explorer.Roots.Move(current, Math.Clamp(index, 0, _vm.Explorer.Roots.Count - 1));
                            index++;
                        }
                    }
                    _vm.StatusMessage = string.Format(Localization.T("Inserted {0} assembly(s) at position {1}."), added.Count, insertionIndex + 1);
                }
            }
            if (filteredOut > 0)
                _vm.Output.Add(string.Format(Localization.T("{0} dropped item(s) skipped by the dragged-items filter ({1})."), filteredOut, FilterName(_vm.SettingsService.Current.ExplorerFilterDraggedItems)), OutputLevel.Info, "Application");
        }
        e.Handled = true;
    }

    private static string FilterName(int filter) => filter switch
    {
        0 => Localization.T("All"),
        2 => Localization.T(".NET only"),
        _ => Localization.T("All supported"),
    };

    private static bool IsSupportedAssemblyFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".winmd", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".netmodule", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDotNetAssemblyFile(string path)
    {
        if (!IsSupportedAssemblyFile(path))
            return false;
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            return pe.HasMetadata && pe.PEHeaders.CorHeader is not null;
        }
        catch
        {
            return false;
        }
    }

    private bool AcceptDroppedFile(string path, int mode)
    {
        return mode switch
        {
            2 => IsDotNetAssemblyFile(path),
            1 => IsSupportedAssemblyFile(path),
            _ => true,
        };
    }

    private static string? ResolveInternetShortcut(string path)
    {
        try
        {
            if (!Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase))
                return path;
            var lines = File.ReadAllLines(path);
            string? url = null;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    url = trimmed[4..].Trim();
                    break;
                }
            }
            if (string.IsNullOrWhiteSpace(url))
                return null;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                if (uri.IsFile)
                    return uri.LocalPath;
                // Relative/other URL forms: try to resolve a local path segment.
                var candidate = Uri.UnescapeDataString(uri.AbsolutePath);
                if (File.Exists(candidate))
                    return candidate;
                return null;
            }
            if (File.Exists(url))
                return Path.GetFullPath(url);
            return null;
        }
        catch
        {
            return null;
        }
    }

    private List<string> CollectDroppedAssemblies(IEnumerable<string> rawPaths, out int filteredOut)
    {
        int filtered = 0;
        filteredOut = 0;
        var accepted = new List<string>();
        if (_vm is null)
            return accepted;
        int mode = Math.Clamp(_vm.SettingsService.Current.ExplorerFilterDraggedItems, 0, 2);
        void AddFile(string path)
        {
            var resolved = ResolveInternetShortcut(path);
            if (resolved is null)
            {
                filtered++;
                return;
            }
            if (!File.Exists(resolved))
            {
                if (Directory.Exists(resolved))
                {
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(resolved, "*.*", SearchOption.AllDirectories))
                        {
                            if (AcceptDroppedFile(file, mode))
                                accepted.Add(file);
                            else
                                filtered++;
                        }
                    }
                    catch { }
                    return;
                }
                filtered++;
                return;
            }
            if (_vm.Workspace.FindByPath(resolved) is not null)
            {
                filtered++;
                return;
            }
            if (AcceptDroppedFile(resolved, mode))
                accepted.Add(resolved);
            else
                filtered++;
        }
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            if (Directory.Exists(raw))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(raw, "*.*", SearchOption.AllDirectories))
                        AddFile(file);
                }
                catch { }
            }
            else
                AddFile(raw);
        }
        return accepted.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
            _vm.StatusMessage = string.Format(Localization.T("Copied: {0}"), text);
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
        var item = sender as MenuItem;
        var header = item?.Header as string ?? "";
        var command = item?.Command;
        if (command is null)
            return;
        if (command.CanExecute(null))
            command.Execute(null);
        else
            _vm.StatusMessage = string.Format(Localization.T("{0}: select an appropriate node in Assembly Explorer first."), header);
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
            _vm.StatusMessage = Localization.T("Select a method with a CIL body to copy its IL bytes.");
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(hex);
        _vm.StatusMessage = string.Format(Localization.T("Copied {0} IL byte(s) as hex."), hex.Length / 2);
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
            _vm.StatusMessage = string.Format(Localization.T("Copied: {0}"), text);
            e.Handled = true;
        }
    }

    private async void ContextCopyToken_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Explorer.SelectedNode is { IsPlaceholder: false } vm)
        {
            var text = vm.Node.Token != 0 ? $"0x{vm.Node.Token:X8}" : Localization.T("(no metadata token)");
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
            _vm.StatusMessage = string.Format(Localization.T("Copied: {0}"), text);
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
            _vm.StatusMessage = Localization.T("Select a type or member to copy its decompiled C#.");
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
                _vm.StatusMessage = Localization.T("This node has no decompilable content.");
                return;
            }
            await clipboard.SetTextAsync(text);
            _vm.StatusMessage = string.Format(Localization.T("Copied decompiled C# for {0} ({1:N0} chars)."), node.DisplayName, text.Length);
            _vm.Output.Add(string.Format(Localization.T("Copied decompiled C# for {0} to the clipboard."), node.FullName ?? node.DisplayName), OutputLevel.Info);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = string.Format(Localization.T("Copy decompiled C# failed: {0}"), ex.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Tabs & search
    // ---------------------------------------------------------------------

    private async Task<bool> ConfirmCloseDocumentAsync(CodeDocumentViewModel? doc)
    {
        if (_vm is null || doc is null)
            return false;
        return await _vm.CloseDocumentWithPromptAsync(doc);
    }

    private async Task<bool> ConfirmCloseManyAsync(IEnumerable<CodeDocumentViewModel> documents)
    {
        if (_vm is null)
            return false;
        var list = documents.ToList();
        if (!await _vm.DocumentSaver.AskUserToSaveIfModifiedAsync(list, Array.Empty<LoadedAssembly>()))
            return false;
        foreach (var doc in list)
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
        var rawPaths = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                rawPaths.Add(path);
        }
        var paths = CollectDroppedAssemblies(rawPaths, out int filteredOut);
        if (paths.Count == 0 && filteredOut > 0)
        {
            var message = string.Format(Localization.T("All dropped item(s) were filtered out by the dragged-items filter ({0})."), FilterName(_vm.SettingsService.Current.ExplorerFilterDraggedItems));
            _vm.StatusMessage = message;
            _vm.Output.Add(message, OutputLevel.Warning, "Application");
        }
        else if (paths.Count > 0)
        {
            await _vm.OpenAssemblyPathsAsync(paths);
            if (filteredOut > 0)
                _vm.Output.Add(string.Format(Localization.T("{0} dropped item(s) skipped by the dragged-items filter."), filteredOut), OutputLevel.Info, "Application");
        }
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
            _vm.StatusMessage = Localization.T("Select an embedded .resources resource to edit its elements.");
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
                _vm.StatusMessage = Localization.T("Clipboard does not contain method body hex bytes.");
                return;
            }
            await _vm.PasteMethodBodyAsync(text, node);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = string.Format(Localization.T("Paste method body failed: {0}"), ex.Message);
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
            var item = new MenuItem { Header = Localization.T(header), IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void AddCommand(string header, System.Windows.Input.ICommand command, object? parameter = null)
        {
            var item = new MenuItem { Header = Localization.T(header), Command = command, CommandParameter = parameter, IsEnabled = command.CanExecute(parameter) };
            menu.Items.Add(item);
        }
        void Sep()
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
                menu.Items.Add(new Separator());
        }
        static void AddMenuItem(MenuItem parent, string header, Action action)
        {
            var item = new MenuItem { Header = Localization.T(header) };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }
        void AddResourceVariantMenu(MenuItem parent, AssemblyTreeNode target)
        {
            AddMenuItem(parent, "Create Bitmap Resource…", () => _ = vm.CreateBitmapResourceAsync(target));
            AddMenuItem(parent, "Create Icon Resource…", () => _ = vm.CreateIconResourceAsync(target));
            AddMenuItem(parent, "Create System.Windows.Forms.ImageListStreamer Resource…", () => _ = vm.CreateImageListStreamerResourceAsync(target));
            AddMenuItem(parent, "Create ByteArray Element…", () => _ = vm.CreateByteArrayResourceElementAsync(target));
            AddMenuItem(parent, "Create Stream Element…", () => _ = vm.CreateStreamResourceElementAsync(target));
            AddMenuItem(parent, "Create Multi-File Resource…", () => _ = vm.CreateMultiFileResourceAsync(target));
        }
        if (node is null)
        {
            AddCommand("Create Assembly…", vm.CreateAssemblyCommand);
            AddCommand("Create NetModule…", vm.CreateNetModuleCommand);
            Sep();
            Add("Sort Assemblies", () => Execute(vm.SortAssembliesCommand, null), vm.SortAssembliesCommand.CanExecute(null));
            Add("Reload All Assemblies", () => Execute(vm.ReloadAllAssembliesCommand, null), vm.ReloadAllAssembliesCommand.CanExecute(null));
            Add("Close All Assemblies", () => Execute(vm.CloseAllAssembliesCommand, null), vm.CloseAllAssembliesCommand.CanExecute(null));
            return menu;
        }
        var selectedNodeVms = vm.Explorer.GetSelectedNodes();
        if (selectedNodeVms.Count > 1)
        {
            var selectedNodes = selectedNodeVms.Select(n => n.Node).ToList();
            Add(string.Format(Localization.T("Open Selected ({0})"), selectedNodes.Count), () => _ = vm.OpenSelectedNodesAsync(newTab: false));
            Add(string.Format(Localization.T("Open Selected in New Tabs ({0})"), selectedNodes.Count), () => _ = vm.OpenSelectedNodesAsync(newTab: true));
            if (selectedNodes.All(n => n.Kind == AssemblyNodeKind.Resource))
                Add(string.Format(Localization.T("Save Selected Resources… ({0})"), selectedNodes.Count), () => _ = vm.SaveResourcesAsync(selectedNodes));
            if (selectedNodes.Any(n => n.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Resource))
                Add(string.Format(Localization.T("Delete Selected ({0})"), selectedNodes.Count), () => _ = vm.DeleteSelectedNodesAsync());
            if (selectedNodes.Any(n => n.Kind == AssemblyNodeKind.Assembly))
                Add("Close Selected Assemblies", () => _ = vm.CloseSelectedAssembliesAsync());
            Sep();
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
        if (node.Kind == AssemblyNodeKind.Reference && !isTypeReferenceLink)
        {
            Add("Go To Reference", () => _ = vm.ResolveReferenceNodeAsync(node));
            Add("Resolve and Load Reference", () => _ = vm.ResolveReferenceNodeAsync(node));
        }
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
            AddCommand("Edit Class (VB)…", vm.EditClassVBCommand);
            AddCommand("Add Class Members (VB)…", vm.AddClassMembersVBCommand);
            AddCommand("Add Class (VB)…", vm.AddClassVBCommand);
            Add("Add Class Breakpoint", () => _ = AddClassBreakpointFromExplorerAsync(node, tracepoint: false), DebugIntegration is not null);
            Add("Add Class Tracepoint", () => _ = AddClassBreakpointFromExplorerAsync(node, tracepoint: true), DebugIntegration is not null);
            Add("Break When Exception Thrown", () => _ = BreakWhenExceptionFromExplorerAsync(node), DebugIntegration is not null);
            Sep();
        }
        else if (isMember)
        {
            var kindName = node.Kind switch
            {
                AssemblyNodeKind.Method => Localization.T("Method"),
                AssemblyNodeKind.Field => Localization.T("Field"),
                AssemblyNodeKind.Property => Localization.T("Property"),
                _ => Localization.T("Event"),
            };
            AddCommand(string.Format(Localization.T("Edit {0}… (Metadata)"), kindName), node.Kind switch
            {
                AssemblyNodeKind.Method => vm.EditMethodMetadataCommand,
                AssemblyNodeKind.Field => vm.EditFieldCommand,
                AssemblyNodeKind.Property => vm.EditPropertyCommand,
                _ => vm.EditEventCommand,
            });
            AddCommand(string.Format(Localization.T("Duplicate {0}…"), kindName), node.Kind switch
            {
                AssemblyNodeKind.Method => vm.DuplicateMethodCommand,
                AssemblyNodeKind.Field => vm.DuplicateFieldCommand,
                AssemblyNodeKind.Property => vm.DuplicatePropertyCommand,
                _ => vm.DuplicateEventCommand,
            });
            AddCommand(string.Format(Localization.T("Delete {0}"), kindName), node.Kind switch
            {
                AssemblyNodeKind.Method => vm.DeleteMethodCommand,
                AssemblyNodeKind.Field => vm.DeleteFieldCommand,
                AssemblyNodeKind.Property => vm.DeletePropertyCommand,
                _ => vm.DeleteEventCommand,
            });
            if (node.Kind == AssemblyNodeKind.Method)
            {
                AddCommand("Edit Method (C#)…", vm.EditMethodCSharpCommand);
                AddCommand("Edit Method (VB)…", vm.EditMethodVBCommand);
                Add("Add Method Breakpoint", () => _ = AddMethodBreakpointFromExplorerAsync(node), DebugIntegration is not null);
            }
            if (isMember)
                Add("Break When Exception Thrown", () => _ = BreakWhenExceptionFromExplorerAsync(node), DebugIntegration is not null);
            AddCommand("Edit Class (C#)…", vm.EditClassCSharpCommand);
            AddCommand("Add Class Members (C#)…", vm.AddClassMembersCSharpCommand);
            AddCommand("Edit Class (VB)…", vm.EditClassVBCommand);
            AddCommand("Add Class Members (VB)…", vm.AddClassMembersVBCommand);
            if (node.Kind == AssemblyNodeKind.Method)
            {
                AddCommand("Edit IL Instructions…", vm.EditIlInstructionsCommand);
                var stubMenu = new MenuItem { Header = Localization.T("Replace Method Body with Stub") };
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
                    var item = new MenuItem { Header = Localization.T(label) };
                    item.Click += async (_, _) => await vm.ReplaceMethodBodyWithStubAsync(node, kind);
                    stubMenu.Items.Add(item);
                }
                menu.Items.Add(stubMenu);
                Add("Copy IL Bytes", () => _ = CopySelectedIlBytesAsync());
                var hexBodyMenu = new MenuItem { Header = Localization.T("Hex Method Body") };
                void AddHexBody(string label, Func<Task> action)
                {
                    var hi = new MenuItem { Header = Localization.T(label) };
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
            var resourceMenu = new MenuItem { Header = Localization.T("Create Resource") };
            foreach (var (label, command) in new (string, System.Windows.Input.ICommand)[]
            {
                ("Create Resource…", vm.CreateEmbeddedResourceCommand),
                ("Create File Resource…", vm.CreateFileResourceCommand),
                ("Create Assembly Linked Resource…", vm.CreateAssemblyLinkedResourceCommand),
                ("Create File Linked Resource…", vm.CreateFileLinkedResourceCommand),
            })
            {
                resourceMenu.Items.Add(new MenuItem { Header = Localization.T(label), Command = command, IsEnabled = command.CanExecute(null) });
            }
            AddResourceVariantMenu(resourceMenu, node);
            menu.Items.Add(resourceMenu);
            AddCommand("Edit Assembly…", vm.EditAssemblyCommand);
            AddCommand("Edit Assembly Attributes (C#)…", vm.EditAssemblyAttributesCodeCommand);
            AddCommand("Edit Assembly Attributes (VB)…", vm.EditAssemblyAttributesVBCommand);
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
            Add("Go to Entry Point", () => _ = vm.GoToEntryPointAsync(assembly));
            Add("Go to Global Cctor", () => _ = vm.GoToGlobalCctorAsync(assembly));
            Add("Go to Resource…", () => _ = vm.GoToResourceAsync(assembly));
            AddCommand("Create Assembly…", vm.CreateAssemblyCommand);
            AddCommand("Create NetModule…", vm.CreateNetModuleCommand);
            AddCommand("Load Dependencies", vm.LoadDependenciesCommand);
            AddCommand("Load Dependencies Recursively", vm.LoadDependenciesRecursiveCommand);
            if (node.Kind == AssemblyNodeKind.Assembly)
                Add("Remove Assembly", () => _ = vm.CloseAssemblyAsync(assembly), true);
            Add("Reload Assembly", () => _ = vm.ReloadAssemblyAsync(assembly), File.Exists(assembly.Path));
            var reloadAllMethodBodiesVm = ActiveDebuggerWindow?.ViewModel;
            Add("Reload All Method Bodies", () =>
            {
                if (reloadAllMethodBodiesVm?.CanReloadAllMethodBodies == true)
                    _ = reloadAllMethodBodiesVm.ReloadAllMethodBodiesAsync(assembly.Path);
                else if (reloadAllMethodBodiesVm is not null)
                    vm.StatusMessage = reloadAllMethodBodiesVm.ReloadAllMethodBodiesSupportText;
                else
                    vm.StatusMessage = Localization.T("Reload All Method Bodies requires a running debugger session.");
            }, reloadAllMethodBodiesVm?.CanReloadAllMethodBodies == true);
            Sep();
        }
        else if (isNamespace)
        {
            AddCommand("Create Type…", vm.CreateTypeCommand);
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
            if (node.MetadataObject is ResourceElementRef or Resource)
            {
                var elementMenu = new MenuItem { Header = Localization.T("Create Resource Element") };
                AddMenuItem(elementMenu, "Create Bitmap Resource…", () => _ = vm.CreateBitmapResourceAsync(node));
                AddMenuItem(elementMenu, "Create Icon Resource…", () => _ = vm.CreateIconResourceAsync(node));
                AddMenuItem(elementMenu, "Create System.Windows.Forms.ImageListStreamer Resource…", () => _ = vm.CreateImageListStreamerResourceAsync(node));
                AddMenuItem(elementMenu, "Create ByteArray Element…", () => _ = vm.CreateByteArrayResourceElementAsync(node));
                AddMenuItem(elementMenu, "Create Stream Element…", () => _ = vm.CreateStreamResourceElementAsync(node));
                menu.Items.Add(elementMenu);
            }
            var saveMenu = new MenuItem { Header = Localization.T("Save") };
            AddMenuItem(saveMenu, "Save Resource…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: true));
            AddMenuItem(saveMenu, "Save Raw…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Raw (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: true));
            menu.Items.Add(saveMenu);
            Add("Save All Resources in Module to Folder…", () => _ = vm.SaveResourcesAsync(assembly.EnumerateAllNodes().Where(n => n.Kind == AssemblyNodeKind.Resource && n.MetadataObject is Resource)));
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
            var resourceMenu = new MenuItem { Header = Localization.T("Create Resource") };
            AddResourceVariantMenu(resourceMenu, node);
            foreach (var (label, command) in new (string, System.Windows.Input.ICommand)[]
            {
                ("Create Resource…", vm.CreateEmbeddedResourceCommand),
                ("Create File Resource…", vm.CreateFileResourceCommand),
                ("Create Assembly Linked Resource…", vm.CreateAssemblyLinkedResourceCommand),
                ("Create File Linked Resource…", vm.CreateFileLinkedResourceCommand),
            })
                resourceMenu.Items.Add(new MenuItem { Header = Localization.T(label), Command = command, IsEnabled = command.CanExecute(null) });
            menu.Items.Add(resourceMenu);
            Add("Create Resource Elements…", () => OpenNewResourceElementEditor(node));
            var saveMenu = new MenuItem { Header = Localization.T("Save") };
            AddMenuItem(saveMenu, "Save Resources…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: false, useSubDirectories: true));
            AddMenuItem(saveMenu, "Save Raw Resources…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: false));
            AddMenuItem(saveMenu, "Save Raw Resources (subdirectories)…", () => _ = vm.SaveResourcesAsync(node, raw: true, useSubDirectories: true));
            menu.Items.Add(saveMenu);
            Sep();
        }

        var accessorTarget = ResourceAccessorResolver.TryResolve(node.MetadataObject);
        if (accessorTarget is not null)
            Add("Go to Resource", () => _ = vm.GoToResourceAsync(assembly, accessorTarget));

        var effectiveToken = GetEffectiveToken(node);
        if (effectiveToken != 0 && node.Category != AssemblyNodeCategory.PeField)
        {
            Add("Go to MD Table Row…", () => OpenGoToTableRowForNode(node));
            Add(string.Format(Localization.T("Go to MD Table Row ({0})"), effectiveToken.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)), () => _ = vm.NavigateToTokenAsync(assembly, effectiveToken));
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
        }
    }

    private async Task<CodeDocumentViewModel?> EnsureNodeDocumentAsync(AssemblyTreeNode node)
    {
        if (_vm is null)
            return null;
        var existing = _vm.AllDocuments.FirstOrDefault(d =>
            ReferenceEquals(d.Assembly, node.Assembly) &&
            (d.EntityToken == node.Token || d.Node?.Token == node.Token));
        if (existing is not null)
        {
            _vm.ActivateDocument(existing);
            return existing;
        }
        var opened = await _vm.OpenEntityAsync(node.Assembly, node, _vm.SelectedLanguage, recordHistory: false);
        return opened;
    }

    private async Task AddClassBreakpointFromExplorerAsync(AssemblyTreeNode node, bool tracepoint)
    {
        if (_vm is null || DebugIntegration is null)
            return;
        var doc = await EnsureNodeDocumentAsync(node);
        if (doc is null)
            return;
        var type = node.MetadataObject switch
        {
            dnlib.DotNet.TypeDef td => td,
            dnlib.DotNet.IMemberDef member => member.DeclaringType,
            _ => DebugIntegration.ResolveDocumentType(doc),
        };
        if (type is null)
        {
            _vm.StatusMessage = Localization.T("Select a type or member with source-mapped methods for a class breakpoint.");
            return;
        }
        var spec = tracepoint ? new DnSpy.Extensions.DapBreakpointSpec(1, LogMessage: string.Format(Localization.T("Class tracepoint: {0}"), type.Name)) : null;
        int added = await DebugIntegration.AddClassBreakpointsAsync(doc, spec, type);
        if (added > 0)
            _vm.StatusMessage = tracepoint
                ? string.Format(Localization.T("Added {0} class tracepoint(s) for {1}."), added, type.Name)
                : string.Format(Localization.T("Added {0} class breakpoint(s) for {1}."), added, type.Name);
    }

    private async Task AddMethodBreakpointFromExplorerAsync(AssemblyTreeNode node)
    {
        if (_vm is null || DebugIntegration is null)
            return;
        var doc = await EnsureNodeDocumentAsync(node);
        if (doc is null)
            return;
        int line = doc.GetTokenLine(node.Token) ?? 0;
        if (line <= 0)
        {
            try { line = DecompiledMemberLocator.FindDeclarationLine(doc.Text, node.Assembly, node.Token, doc.Language ?? DecompilerLanguage.CSharp) ?? 0; }
            catch { line = 0; }
        }
        if (line <= 0)
        {
            _vm.StatusMessage = string.Format(Localization.T("Could not find the source-mapped declaration line for {0}."), node.DisplayName);
            return;
        }
        bool ok = await DebugIntegration.AddBreakpointAtDocumentLineAsync(doc, line, null);
        if (ok)
            _vm.StatusMessage = string.Format(Localization.T("Added method breakpoint at {0}."), node.DisplayName);
    }

    private async Task BreakWhenExceptionFromExplorerAsync(AssemblyTreeNode node)
    {
        if (_vm is null || DebugIntegration is null)
            return;
        var doc = await EnsureNodeDocumentAsync(node);
        if (doc is null)
            return;
        DebugIntegration.ShowExceptionSettings(doc);
    }

    private async Task CopyTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
        if (_vm is not null)
            _vm.StatusMessage = string.Format(Localization.T("Copied: {0}"), text);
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
        CopyTextAsync(token != 0 ? $"0x{token:X8}" : Localization.T("(no metadata token)"));

    private Task CopyNodeFullNameAsync(AssemblyTreeNode node) =>
        CopyTextAsync(node.FullName ?? node.Detail ?? node.DisplayName);

    private void OpenContainingFolder(LoadedAssembly assembly)
    {
        try
        {
            var directory = Path.GetDirectoryName(assembly.Path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                var psi = OperatingSystem.IsLinux()
                    ? new System.Diagnostics.ProcessStartInfo("xdg-open", directory) { UseShellExecute = false }
                    : new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true };
                System.Diagnostics.Process.Start(psi);
                if (_vm is not null)
                    _vm.StatusMessage = string.Format(Localization.T("Opened folder: {0}"), directory);
            }
        }
        catch (Exception ex)
        {
            if (_vm is not null)
                _vm.StatusMessage = string.Format(Localization.T("Could not open folder: {0}"), ex.Message);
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
            _vm.StatusMessage = Localization.T("Open a code document to go to a line.");
    }

    private static AssemblyTreeNode vmNodeForAssembly(LoadedAssembly assembly) => assembly.Tree;

    private void RecentFilesMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || _vm is null)
            return;
        menu.Items.Clear();
        if (_vm.RecentFiles.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Localization.T("(No recent files)"), IsEnabled = false });
            return;
        }
        int index = 1;
        foreach (var path in _vm.RecentFiles.Take(Math.Clamp(_vm.SettingsService.Current.MaxRecentFiles, 1, 30)))
        {
            var display = path.Length > 100 ? "[...]" + path[^100..] : path;
            var mnemonic = index <= 9 ? index.ToString() : index == 10 ? "0" : "";
            var item = new MenuItem { Header = string.IsNullOrEmpty(mnemonic) ? display : $"_{mnemonic} {display}" };
            var captured = path;
            item.Click += (_, _) => _ = _vm.OpenRecentAsync(captured);
            menu.Items.Add(item);
            index++;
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
            menu.Items.Add(new MenuItem { Header = Localization.T("(No open tabs)"), IsEnabled = false });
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
                _vm.StatusMessage = string.Format(Localization.T("Moved tab {0} to another tab group."), doc.Title);
        }
        else if (targetGroup is not null && targetIndex >= 0 && targetIndex != group.Documents.IndexOf(doc))
        {
            if (_vm.ReorderDocument(doc, targetIndex, group))
                _vm.StatusMessage = string.Format(Localization.T("Reordered tab {0}."), doc.Title);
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

    private TabGroupViewModel? ActivateGroupForMenuDocument(object? sender)
    {
        if (_vm is null)
            return null;
        var doc = GetTabMenuDocument(sender);
        var group = _vm.FindTabGroupForDocument(doc) ?? _vm.ActiveTabGroup;
        if (!ReferenceEquals(group, _vm.ActiveTabGroup))
            _vm.ActivateTabGroup(group);
        if (doc is not null)
            _vm.ActivateDocumentInGroup(group, doc, activateGroup: true, syncExplorer: false);
        return group;
    }

    private void TabContextCloseAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var group = ActivateGroupForMenuDocument(sender) ?? _vm.ActiveTabGroup;
        _ = ConfirmCloseManyAsync(group.Documents);
    }

    private void TabContextCloseOthers_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var keep = GetTabMenuDocument(sender);
        var group = ActivateGroupForMenuDocument(sender) ?? _vm.ActiveTabGroup;
        _ = ConfirmCloseManyAsync(group.Documents.Where(d => !ReferenceEquals(d, keep)));
    }

    private async void TabContextCloseAllTabsButThis_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        await _vm.CloseAllTabsEverywhereButThisAsync(GetTabMenuDocument(sender));
    }

    private async void TabContextCloseAllGroupsButThis_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var doc = GetTabMenuDocument(sender);
        var group = _vm.FindTabGroupForDocument(doc);
        if (group is not null)
            _vm.ActivateTabGroup(group);
        await _vm.CloseAllTabGroupsButThisAsync();
    }

    private void TabContextNewTab_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            Execute(_vm.NewTabCommand, null);
    }

    private void TabContextNewHorizontalGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
        {
            ActivateGroupForMenuDocument(sender);
            Execute(_vm.NewHorizontalTabGroupCommand, null);
        }
    }

    private void TabContextNewVerticalGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
        {
            ActivateGroupForMenuDocument(sender);
            Execute(_vm.NewVerticalTabGroupCommand, null);
        }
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

    private void TabContextMoveAllNextGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        ActivateGroupForMenuDocument(sender);
        Execute(_vm.MoveAllTabsToNextTabGroupCommand, null);
    }

    private void TabContextMoveAllPreviousGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        ActivateGroupForMenuDocument(sender);
        Execute(_vm.MoveAllTabsToPreviousTabGroupCommand, null);
    }

    private void TabContextMoveGroupAfter_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        ActivateGroupForMenuDocument(sender);
        PopulateMoveGroupMenu(sender as MenuItem, after: true);
    }

    private void TabContextMoveGroupBefore_SubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        ActivateGroupForMenuDocument(sender);
        PopulateMoveGroupMenu(sender as MenuItem, after: false);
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
        var group = ActivateGroupForMenuDocument(sender) ?? _vm.ActiveTabGroup;
        await _vm.CloseTabGroupAsync(group);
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

    private async Task DebugContinueAllAsync() { if (ActiveDebuggerWindow is { } window) await window.ViewModel.ContinueAllAsync(); }
    private async Task DebugBreakAllAsync() { if (ActiveDebuggerWindow is { } window) await window.ViewModel.BreakAllAsync(); }
    private async Task DebugDetachAllAsync() { if (ActiveDebuggerWindow is { } window) await window.ViewModel.DetachAllAsync(); }
    private async Task DebugTerminateAllAsync() { if (ActiveDebuggerWindow is { } window) await window.ViewModel.TerminateAllAsync(); }
    private void DebugContinueAll_Click(object? sender, RoutedEventArgs e) => _ = DebugContinueAllAsync();
    private void DebugBreakAll_Click(object? sender, RoutedEventArgs e) => _ = DebugBreakAllAsync();
    private void DebugDetachAll_Click(object? sender, RoutedEventArgs e) => _ = DebugDetachAllAsync();
    private void DebugTerminateAll_Click(object? sender, RoutedEventArgs e) => _ = DebugTerminateAllAsync();
    private async void DebugStepIntoCurrentProcess_Click(object? sender, RoutedEventArgs e) { if (ActiveDebuggerWindow is { } window) await window.ViewModel.StepIntoCurrentProcessAsync(); }
    private async void DebugStepOverCurrentProcess_Click(object? sender, RoutedEventArgs e) { if (ActiveDebuggerWindow is { } window) await window.ViewModel.StepOverCurrentProcessAsync(); }
    private async void DebugStepOutCurrentProcess_Click(object? sender, RoutedEventArgs e) { if (ActiveDebuggerWindow is { } window) await window.ViewModel.StepOutCurrentProcessAsync(); }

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
        _vm.StatusMessage = Localization.T("Open a source-mapped C# or IL document to toggle a breakpoint.");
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
        _vm.StatusMessage = Localization.T("There is no breakpoint at the current line to enable or disable.");
    }

    private void DebugToggleEnableBreakpoint_Click(object? sender, RoutedEventArgs e) =>
        _ = ToggleEnableBreakpointAtCaretAsync();

    private async Task DebugDeleteAllBreakpointsAsync()
    {
        if (_vm is null || DebugIntegration is null)
            return;
        await DebugIntegration.ClearAllBreakpointsAsync();
        _vm.StatusMessage = Localization.T("All breakpoints deleted.");
    }

    private void DebugDeleteAllBreakpoints_Click(object? sender, RoutedEventArgs e) =>
        _ = DebugDeleteAllBreakpointsAsync();

    private async Task DebugSetAllBreakpointsEnabledAsync(bool enabled)
    {
        if (_vm is null || DebugIntegration is null)
            return;
        int count = await DebugIntegration.SetAllBreakpointsEnabledAsync(enabled);
        if (count > 0)
            _vm.StatusMessage = enabled ? string.Format(Localization.T("Enabled {0} breakpoint(s)."), count) : string.Format(Localization.T("Disabled {0} breakpoint(s)."), count);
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

    private void HelpLatestRelease_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/dnSpyEx/dnSpy/releases/latest");
    private void HelpIssues_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/dnSpyEx/dnSpy/issues");
    private void HelpWiki_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/dnSpyEx/dnSpy/wiki");
    private void HelpSourceCode_Click(object? sender, RoutedEventArgs e) => _ = OpenUrlAsync("https://github.com/dnSpyEx/dnSpy");


    private void OnExtensionContributionsChanged(object? sender, EventArgs e) => SyncExtensionContributions();

    private void SyncExtensionContributions()
    {
        if (MainMenu is null)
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
    private void OnExtensionToolWindowCloseRequested(object? sender, string id) => _vm?.HideToolWindow(id);

    /// <summary>Shows an extension dock-panel/tool-window contribution by id.</summary>
    public bool ShowExtensionPanelById(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || _vm is null)
            return false;
        if (_vm.FindToolWindow(id) is null)
        {
            var contribution = _vm.Extensions.Panels.FirstOrDefault(p =>
                string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            if (contribution is null)
                return false;
            Control? view = null;
            try { view = CreateExtensionPanelView(contribution); } catch { }
            if (view is null)
                return false;
            var sideName = contribution.Location;
            _vm.EnsureExtensionToolWindow(contribution.Id, contribution.Title, sideName, contribution.IconHint);
            RegisterToolWindowContent(contribution.Id, view);
        }
        _vm.ShowToolWindow(id);
        return true;
    }

    private void BuildExtensionToolBarItems()
    {
        if (_vm is null || MainToolBarPanel is null)
            return;
        var commands = _vm.Extensions.Commands.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var item in _vm.Extensions.ToolBarItems.OrderBy(t => t.Order))
        {
            Control? control = null;
            if (item.CreateView is not null)
            {
                try
                {
                    var created = item.CreateView();
                    control = created as Control ?? new TextBlock { Text = created?.ToString() ?? item.Title, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                }
                catch (Exception ex)
                {
                    control = new TextBlock { Text = string.Format(Localization.T("Classic toolbar object failed: {0}"), ex.Message), Foreground = Brushes.OrangeRed, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                }
                ToolTip.SetTip(control, item.ToolTip ?? item.Title);
            }
            else if (commands.TryGetValue(item.CommandId, out var command))
            {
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
                control = button;
            }
            if (control is null)
                continue;
            MainToolBarPanel.Children.Add(control);
            _extensionToolBarButtons.Add(control);
        }
    }

    private void BuildExtensionToolWindows()
    {
        if (_vm is null || MainMenu is null)
            return;
        var viewRoot = MainMenu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(m.Name, "ViewMenu", StringComparison.Ordinal));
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
        if (_vm is null)
            return;
        var host = _vm;
        var currentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var contribution in host.Extensions.Panels)
        {
            if (string.IsNullOrWhiteSpace(contribution.Id))
                continue;
            currentIds.Add(contribution.Id);
            Control? view = null;
            if (_toolWindowContent.TryGetValue(contribution.Id, out var existing))
                view = existing;
            else
            {
                try { view = CreateExtensionPanelView(contribution); } catch { }
                if (view is null)
                    continue;
            }
            host.EnsureExtensionToolWindow(contribution.Id, contribution.Title,
                string.IsNullOrWhiteSpace(contribution.Location) ? "Bottom" : contribution.Location,
                contribution.IconHint);
            RegisterToolWindowContent(contribution.Id, view);
        }
        foreach (var id in _extensionRegisteredPanelIds.Where(id => !currentIds.Contains(id)).ToList())
        {
            RemoveToolWindowContent(id);
            _extensionRegisteredPanelIds.Remove(id);
        }
        foreach (var id in currentIds)
            _extensionRegisteredPanelIds.Add(id);
    }

    private readonly HashSet<string> _extensionRegisteredPanelIds = new(StringComparer.OrdinalIgnoreCase);

    private static Control? CreateExtensionPanelView(ExtensionPanelContribution contribution)
    {
        var obj = contribution.CreateView();
        if (obj is Control control)
            return control;
        var panel = new StackPanel { Margin = new Avalonia.Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = contribution.Title, FontSize = 15, FontWeight = FontWeight.SemiBold });
        if (obj is null)
        {
            panel.Children.Add(new TextBlock { Text = Localization.T("Extension panel has no view."), Foreground = Brushes.Gray });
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
