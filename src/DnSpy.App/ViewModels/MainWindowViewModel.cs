using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using System.Windows.Input;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

public enum BottomDockTab
{
    Search,
    Analyzer,
    Output,
    Scripting,
    Debug,
    Bookmarks,
    StringSearcher,
}

public sealed record NavigationEntry(
    LoadedAssembly Assembly,
    AssemblyTreeNode Node,
    DecompilerLanguage Language,
    int RevealToken = 0,
    CodeDocumentKind DocumentKind = CodeDocumentKind.CSharp,
    int EntityToken = 0,
    int CaretLine = 1,
    int CaretColumn = 1,
    double ScrollOffset = 0);

/// <summary>Persisted session snapshot used by reload operations (preserves tabs/history/caret).</summary>
public sealed class SessionSnapshot
{
    public List<SavedTab> Tabs { get; } = new();
    public List<SavedTabGroup> Groups { get; } = new();
    public int ActiveGroupIndex { get; set; }
    public HashSet<string> Assemblies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ActiveDocumentAssemblies { get; } = new();
    public bool HadModifiedDocuments { get; set; }
    public bool HadEditableIl { get; set; }
}

/// <summary>How an explorer/navigation open treats the active document tab.</summary>
public enum DocumentOpenMode
{
    ReplaceActive,
    NewTab,
}

/// <summary>Main application view model: owns the workspace, documents, explorer and tool panels.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private IFileDialogService _dialogs;
    private readonly AssemblyEditor _assemblyEditor = new();
    private readonly ProjectExporter _exporter = new();
    private readonly ExtensionHost _extensionHost;
    private readonly SemaphoreSlim _searchGate = new(1, 1);
    private readonly Dictionary<string, CodeDocumentViewModel> _documentKeys = new();
    private readonly Stack<CodeDocumentViewModel> _closedDocuments = new();
    private CancellationTokenSource? _analysisCts;
    private CancellationTokenSource? _openCts;
    private int _openGeneration;

    /// <summary>Invalidates any in-flight entity open so its completion cannot re-select/scroll the explorer.</summary>
    internal void CancelPendingEntityOpen()
    {
        _openGeneration++;
        try { _openCts?.Cancel(); } catch { }
    }

    private bool _isBottomDockVisible;
    private BottomDockTab _selectedBottomTab = BottomDockTab.Search;
    private string _statusMessage = Localization.T("Ready");
    private string _caretText = "";
    private string _windowTitle = "dnSpy Next";
    private string _activeDocumentInfo = "";
    private int _selectedLanguageIndex;
    private int _selectedThemeIndex;
    private bool _suppressLanguageChange;
    private bool _isBusy;
    private string _busyText = "";
    private readonly bool _suppressStartupRestore;

    public MainWindowViewModel(SettingsService settingsService, IFileDialogService? dialogs = null, IReadOnlyList<string>? extraExtensionDirectories = null, bool suppressStartupRestore = false, IWindowsElevationService? elevationService = null)
    {
        _settingsService = settingsService;
        _dialogs = dialogs ?? new HeadlessDialogService();
        ElevationService = elevationService ?? new DefaultWindowsElevationService();
        DocumentSaver = new DocumentSaver(this);
        _suppressStartupRestore = suppressStartupRestore;
        InitializeBookmarks();
        InitializeTabGroups();
        InitializeShellFeatures();
        InitializeInfoBars();
        Explorer = new ExplorerViewModel();
        Search = new SearchPanelViewModel(this);
        Analyzer = new AnalyzerPanelViewModel(this);
        Output = new OutputPanelViewModel();
        _extensionHost = new ExtensionHost((message, level) => Output.Add(message, level, "Extensions"));
        _extensionHost.SetProfileDirectory(_settingsService.ProfileDirectory);
        _extensionHost.Configure(
            Workspace,
            _dialogs,
            () => CurrentAssembly,
            () => Explorer.SelectedNode?.Node,
            (message, level, source) => Output.Add(message, level, source),
            text => CopyTextToClipboardAsync(text),
            viewModel: this);
        if (extraExtensionDirectories is not null)
        {
            foreach (var dir in extraExtensionDirectories)
                _extensionHost.AddExtraDirectory(dir);
        }
        _extensionHost.AttachOwner(this);
        Output.OptionsChanged += (_, _) => SyncOutputOptionsToSettings();

        OpenAssemblyCommand = new AsyncRelayCommand(OpenAssemblyFromDialogAsync);
        InitializeCreateAssemblyCommands();
        OpenRecentCommand = new AsyncRelayCommand(p => OpenRecentAsync(p as string), p => p is string s && !string.IsNullOrWhiteSpace(s));
        ExportCommand = new AsyncRelayCommand(ExportWithDialogAsync, _ => CurrentAssembly is not null);
        ReloadCommand = new AsyncRelayCommand(ReloadCurrentAssemblyAsync, _ => CurrentAssembly is not null);
        CloseDocumentCommand = new AsyncRelayCommand(p => CloseDocumentWithPromptAsync(p as CodeDocumentViewModel), p => p is CodeDocumentViewModel);
        CloseAllDocumentsCommand = new AsyncRelayCommand(async () => await CloseAllDocumentsAsync(), () => AllDocuments.Any());
        CloseOtherDocumentsCommand = new AsyncRelayCommand(async p => await CloseOtherDocumentsAsync(p as CodeDocumentViewModel), p => p is CodeDocumentViewModel);
        ActivateDocumentCommand = new RelayCommand(p => ActivateDocument(p as CodeDocumentViewModel), p => p is CodeDocumentViewModel);
        OpenSelectedNodeCommand = new AsyncRelayCommand(OpenSelectedNodeAsync, () => Explorer.SelectedNode is { IsPlaceholder: false });
        ViewILCommand = new AsyncRelayCommand(() => SwitchLanguageAsync(DecompilerLanguage.IL), () => CanSwitchActiveLanguage(DecompilerLanguage.IL));
        ViewCSharpCommand = new AsyncRelayCommand(() => SwitchLanguageAsync(DecompilerLanguage.CSharp), () => CanSwitchActiveLanguage(DecompilerLanguage.CSharp));
        ViewVisualBasicCommand = new AsyncRelayCommand(() => SwitchLanguageAsync(DecompilerLanguage.VisualBasic), () => CanSwitchActiveLanguage(DecompilerLanguage.VisualBasic));
        ViewMixedCommand = new AsyncRelayCommand(() => SwitchLanguageAsync(DecompilerLanguage.Mixed), () => CanSwitchActiveLanguage(DecompilerLanguage.Mixed));
        ViewMetadataCommand = new AsyncRelayCommand(OpenMetadataForSelectionAsync, () => CurrentAssembly is not null);
        DecompileModuleCommand = new AsyncRelayCommand(() => OpenModuleForSelectionAsync(SelectedLanguage), () => CurrentAssembly is not null);
        AnalyzeSelectedCommand = new AsyncRelayCommand(AnalyzeSelectionAsync, () => AnalyzeTargetNode is not null || Analyzer.SelectedItem is not null || Search.SelectedItem is not null);
        GoBackCommand = new RelayCommand(GoBack, () => _backStack.Count > 0);
        GoForwardCommand = new RelayCommand(GoForward, () => _forwardStack.Count > 0);
        SetThemeCommand = new RelayCommand(p => ApplyThemeFromParameter(p));
        ShowSearchDockCommand = new RelayCommand(() => RequestSearchFocus());
        ShowAnalyzerDockCommand = new RelayCommand(() => ShowBottomDock(BottomDockTab.Analyzer));
        ShowOutputDockCommand = new RelayCommand(() => ShowBottomDock(BottomDockTab.Output));
        InitializePanelExtensions();
        CloseBottomDockCommand = new RelayCommand(() => IsBottomDockVisible = false);
        SelectDockTabCommand = new RelayCommand(p => SelectDockTab(p));
        ClearOutputCommand = new RelayCommand(() => Output.Clear(), () => Output.HasEntries);
        OpenWelcomeAssemblyCommand = new AsyncRelayCommand(OpenAssemblyFromDialogAsync);
        FindInDocumentCommand = new RelayCommand(OpenFindInActiveDocument, () => ActiveDocument is not null);
        ReplaceInDocumentCommand = new RelayCommand(OpenReplaceInActiveDocument, () => ActiveDocument is not null);
        IncrementalSearchInDocumentCommand = new RelayCommand(OpenIncrementalSearchInActiveDocument, () => ActiveDocument is not null);
        FindNextCommand = new RelayCommand(() => StepFind(forward: true), CanStepFind);
        FindPreviousCommand = new RelayCommand(() => StepFind(forward: false), CanStepFind);
        CloseFindCommand = new RelayCommand(() => ActiveDocument?.CloseFind(), () => ActiveDocument is { IsFindVisible: true });
        ExportToDirectoryCommand = new AsyncRelayCommand(p => ExportToDirectoryAsync(p as string), p => p is string s && !string.IsNullOrWhiteSpace(s) && CurrentAssembly is not null);
        RenameSelectedCommand = new AsyncRelayCommand(RenameSelectedAsync, () => SelectedRenameNode is not null && _assemblyEditor.CanRename(SelectedRenameNode!));
        RenameNodeWithNameCommand = new AsyncRelayCommand(p => RenameNodeWithNameAsync(SelectedRenameNode, p as string), p => p is string s && !string.IsNullOrWhiteSpace(s));
        SaveAssemblyAsCommand = new AsyncRelayCommand(SaveAssemblyAsDialogAsync, () => CurrentAssembly is not null);
        SaveModuleCommand = new AsyncRelayCommand(SaveModuleDialogAsync, () => CurrentAssembly is not null);
        SaveAssemblyToPathCommand = new AsyncRelayCommand(p => SaveAssemblyToPathAsync(CurrentAssembly, p as string), p => CurrentAssembly is not null && p is string s && !string.IsNullOrWhiteSpace(s));
        SettingsCommand = new RelayCommand(() => _ = ShowSettingsAsync());
        ExtensionsInfoCommand = new RelayCommand(() => _ = ShowExtensionsAsync());
        InitializeReplCommands();
        RefreshProcessesCommand = new RelayCommand(RefreshProcesses);
        LaunchDebugTargetCommand = new AsyncRelayCommand(() => LaunchDebugTargetAsync(null, null), () => _extensionHost.Get<IDebuggerExtension>() is not null && !IsDebugBusy);
        LaunchDebugTargetWithArgsCommand = new AsyncRelayCommand(p => LaunchDebugTargetWithArgsAsync(p as string), p => p is string s && !string.IsNullOrWhiteSpace(s) && _extensionHost.Get<IDebuggerExtension>() is not null);
        CaptureDiagnosticsCommand = new AsyncRelayCommand(p => CaptureDiagnosticsAsync(p), p => !IsDebugBusy && (p is int || _extensionHost.Get<IDebuggerExtension>() is not null));
        StopDebugSessionCommand = new AsyncRelayCommand(p => StopDebugSessionAsync(p as string), p => p is string s && _extensionHost.Get<IDebuggerExtension>() is not null);
        RefreshDebugSessionsCommand = new RelayCommand(RefreshProcesses);
        OpenProcessExplorerCommand = new RelayCommand(OpenProcessExplorerDocument, () => _extensionHost.Get<IDebuggerExtension>() is not null);
        EditAssemblyIlCommand = new AsyncRelayCommand(() => OpenAssemblyIlEditorAsync(null), () => CurrentAssembly is not null);
        SaveAssemblyIlCommand = new AsyncRelayCommand(SaveAssemblyIlAsync, () => ActiveDocument is { IsEditableIl: true, IsModified: true } && !IsBusy);
        EditClassCSharpCommand = new AsyncRelayCommand(EditClassCSharpAsync, () => ResolveCodeEditTarget(requireMember: false) is not null);
        EditMethodCSharpCommand = new AsyncRelayCommand(EditMethodCSharpAsync, () => ResolveCodeEditTarget(requireMember: true) is not null);
        AddClassMembersCSharpCommand = new AsyncRelayCommand(AddClassMembersCSharpAsync, () => ResolveCodeEditTarget(requireMember: false) is not null);
        AddClassCSharpCommand = new AsyncRelayCommand(AddClassCSharpAsync, () => CurrentAssembly is not null);
        EditClassVBCommand = new AsyncRelayCommand(EditClassVBAsync, () => ResolveCodeEditTarget(requireMember: false) is not null);
        EditMethodVBCommand = new AsyncRelayCommand(EditMethodVBAsync, () => ResolveCodeEditTarget(requireMember: true) is not null);
        AddClassMembersVBCommand = new AsyncRelayCommand(AddClassMembersVBAsync, () => ResolveCodeEditTarget(requireMember: false) is not null);
        AddClassVBCommand = new AsyncRelayCommand(AddClassVBAsync, () => CurrentAssembly is not null);
        OpenDebuggerCommand = new RelayCommand(() => DebuggerWindowRequested?.Invoke(this, EventArgs.Empty));
        SaveCodeCommand = new AsyncRelayCommand(SaveActiveCodeAsync, () => ActiveDocument is not null);
        SaveAllCommand = new AsyncRelayCommand(SaveAllAsync, () => HasModifiedDocumentsOrAssemblies);
        OpenRuntimeAssemblyCommand = new RelayCommand(() => OpenRuntimeDialogRequested?.Invoke(this, EventArgs.Empty));
        OpenListCommand = new RelayCommand(() => OpenListDialogRequested?.Invoke(this, EventArgs.Empty));
        ReloadAllAssembliesCommand = new AsyncRelayCommand(ReloadAllAssembliesAsync, () => Workspace.Assemblies.Count > 0);
        CloseAllAssembliesCommand = new AsyncRelayCommand(CloseAllAssembliesAsync, () => Workspace.Assemblies.Count > 0);
        CloseOldInMemoryModulesCommand = new AsyncRelayCommand(CloseOldInMemoryModulesAsync, () => Workspace.Assemblies.Any(IsOldInMemoryModule));
        CloseFrameworkAssembliesCommand = new AsyncRelayCommand(CloseFrameworkAssembliesAsync, HasFrameworkAssemblies);
        CloseMissingFilesCommand = new AsyncRelayCommand(CloseMissingFilesAsync, () => Workspace.Assemblies.Any(a => !File.Exists(a.Path)));
        SortAssembliesCommand = new RelayCommand(SortAssemblies, () => Explorer.Roots.Count > 1);
        WindowsDialogCommand = new RelayCommand(() => WindowsDialogRequested?.Invoke(this, EventArgs.Empty));
        NewWindowCommand = new RelayCommand(() => NewWindowRequested?.Invoke(this, EventArgs.Empty));
        NewTabCommand = new RelayCommand(NewTab);
        InitializeTabGroupCommands();
        ToggleFullScreenCommand = new RelayCommand(() => SetFullScreen(!IsFullScreen));
        CollapseTreeViewNodesCommand = new RelayCommand(() => Explorer.CollapseUnused(), () => Explorer.Roots.Count > 0);
        FocusCodeViewCommand = new RelayCommand(() => CodeFocusRequested?.Invoke(this, EventArgs.Empty), () => ActiveDocument is not null);
        FocusAssemblyExplorerCommand = new RelayCommand(() => ExplorerFocusRequested?.Invoke(this, EventArgs.Empty));
        FindStringReferencesCommand = new AsyncRelayCommand(FindStringReferencesInModuleAsync, () => CurrentAssembly is not null);
        LoadDependenciesCommand = new AsyncRelayCommand(() => LoadDependenciesAsync(recursive: false), () => (Explorer.SelectedNode is { IsPlaceholder: false } n ? n.Node.Assembly : CurrentAssembly) is not null);
        LoadDependenciesRecursiveCommand = new AsyncRelayCommand(() => LoadDependenciesAsync(recursive: true), () => (Explorer.SelectedNode is { IsPlaceholder: false } n ? n.Node.Assembly : CurrentAssembly) is not null);
        AboutCommand = new RelayCommand(() => _ = ShowAboutAsync());
        InitSettingsCommands();
        InitializeMetadataEditingCommands();
        InitializeBookmarkCommands();

        Explorer.SelectionChanged += (_, node) =>
        {
            if (node is not null && !node.IsPlaceholder)
                StatusMessage = node.Detail;
            OnPropertyChanged(nameof(AnalyzeTargetNode));
            OnPropertyChanged(nameof(SelectedRenameNode));
            RaiseCommandStates();
            OnPropertyChanged(nameof(CurrentAssembly));
            AnalyzeSelectedCommand?.RaiseCanExecuteChanged();
        };

        Output.Entries.CollectionChanged += (_, _) =>
        {
            ClearOutputCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(OutputBadge));
        };
        Search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchPanelViewModel.SelectedItem))
                AnalyzeSelectedCommand?.RaiseCanExecuteChanged();
        };
        Analyzer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnalyzerPanelViewModel.SelectedItem))
                AnalyzeSelectedCommand?.RaiseCanExecuteChanged();
        };

        LoadSettings();
        StatusMessage = Localization.T("Ready");
        StartupProfiler.Mark("vm: settings loaded");
        Output.Add(Localization.T("dnSpy Next started. Open an assembly to begin."), OutputLevel.Info);
        Output.Add(string.Format(Localization.T("Decompiler engine: {0}"), DecompilerService.Version), OutputLevel.Info);
        _extensionHost.Discover();
        StartupProfiler.Mark("vm: extensions discovered");
        ApplyMcpSettings();
        _ = StartupTasksAsync();
        ApplyOwnedDecompilerSettings(_settingsService.Current);
        OnPropertyChanged(nameof(Extensions));
        OnPropertyChanged(nameof(HasExtensions));
        OnPropertyChanged(nameof(IsScriptingAvailable));
        OnPropertyChanged(nameof(IsDebuggerAvailable));
        StartupProfiler.Mark("vm: properties raised");
        InitializeDebugger();
        StartupProfiler.Mark("vm: debugger initialized");
        RaiseCommandStates();
        StartupProfiler.Mark("vm: command states raised");
        if (_settingsService.Current.RestoreLastAssemblyOnStartup && !_suppressStartupRestore)
        {
            // Defer restoration until after the window has had a chance to render its first frame.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => _ = RestoreSessionOnStartupAsync(),
                Avalonia.Threading.DispatcherPriority.Background);
        }
        StartupProfiler.Mark("vm: constructor finished");
    }

    public AssemblyWorkspace Workspace { get; } = new();
    public ExplorerViewModel Explorer { get; }
    public SearchPanelViewModel Search { get; }
    public AnalyzerPanelViewModel Analyzer { get; }
    public OutputPanelViewModel Output { get; }
    public ObservableCollection<CodeDocumentViewModel> Documents => ActiveTabGroup.Documents;
    public ObservableCollection<string> RecentFiles { get; } = new();
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public bool HasNoRecentFiles => RecentFiles.Count == 0;

    public IFileDialogService Dialogs
    {
        get => _dialogs;
        set => _dialogs = value;
    }

    public string AppName => "dnSpy Next";
    public string VersionText => $"v{ProductInfo.Version}";
    public string PlatformText => ".NET 11 · Avalonia 12.2.2";
    public string DecompilerVersionText => DecompilerService.Version;

    public CodeDocumentViewModel? ActiveDocument => ActiveTabGroup.ActiveDocument;
    public bool IsWelcomeVisible => ActiveDocument is null;
    public bool IsDocumentVisible => ActiveDocument is not null;

    public string WindowTitle
    {
        get => _windowTitle;
        private set => SetProperty(ref _windowTitle, value);
    }

    public string ActiveDocumentInfo
    {
        get => _activeDocumentInfo;
        private set => SetProperty(ref _activeDocumentInfo, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value ?? "");
    }

    public string CaretText
    {
        get => _caretText;
        private set => SetProperty(ref _caretText, value);
    }

    public string StatusRightText => ActiveDocument is null
        ? Localization.T("No document")
        : $"{ActiveDocument.DisplayLanguage}  ·  UTF-8  ·  {TextViewerZoom:0}%";

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public bool IsBottomDockVisible
    {
        get => ToolWindows.Any(t => t.IsVisible && t.Side == ToolWindowSide.Bottom);
        set
        {
            if (value == IsBottomDockVisible)
                return;
            if (value)
            {
                ShowBottomDock(_selectedBottomTab);
                return;
            }
            var bottomItems = ToolWindows.Where(t => t.IsVisible && t.Side == ToolWindowSide.Bottom).ToList();
            foreach (var item in bottomItems)
                HideToolWindow(item.Id);
            _isBottomDockVisible = false;
            OnPropertyChanged(nameof(IsBottomDockVisible));
            OnPropertyChanged(nameof(DockHeaderTitle));
        }
    }

    public BottomDockTab SelectedBottomTab
    {
        get => _selectedBottomTab;
        set
        {
            if (SetProperty(ref _selectedBottomTab, value))
                RaiseBottomTabProperties();
        }
    }

    public bool IsSearchTabActive => SelectedBottomTab == BottomDockTab.Search;
    public bool IsAnalyzerTabActive => SelectedBottomTab == BottomDockTab.Analyzer;
    public bool IsOutputTabActive => SelectedBottomTab == BottomDockTab.Output;
    public bool IsScriptingTabActive => SelectedBottomTab == BottomDockTab.Scripting;
    public bool IsDebugTabActive => SelectedBottomTab == BottomDockTab.Debug;
    public bool IsBookmarksTabActive => SelectedBottomTab == BottomDockTab.Bookmarks;
    public bool IsStringSearcherTabActive => SelectedBottomTab == BottomDockTab.StringSearcher;
    public string DockHeaderTitle => Localization.T(SelectedBottomTab switch
    {
        BottomDockTab.Search => "Search Results",
        BottomDockTab.Analyzer => "Analyzer",
        BottomDockTab.Output => "Output",
        BottomDockTab.Scripting => "C# Interactive",
        BottomDockTab.Bookmarks => "Bookmarks",
        BottomDockTab.StringSearcher => "String References",
        _ => "Debug & Diagnostics",
    });
    public string OutputBadge => Output.Entries.Count > 0 ? Output.Entries.Count.ToString() : "";

    public int SelectedLanguageIndex
    {
        get => _selectedLanguageIndex;
        set
        {
            if (value < 0 || value > 2)
                return;
            if (!SetProperty(ref _selectedLanguageIndex, value))
                return;
            if (_suppressLanguageChange)
                return;
            var language = DecompilerLanguageUi.FromLanguageIndex(value);
            UpdateAssemblyTreeOptions(refresh: true);
            if (ActiveDocument is { CanSwitchLanguage: true } doc && doc.Language != language)
                _ = SwitchLanguageAsync(language);
        }
    }

    public DecompilerLanguage SelectedLanguage => DecompilerLanguageUi.FromLanguageIndex(SelectedLanguageIndex);

    public int SelectedThemeIndex
    {
        get => _selectedThemeIndex;
        set
        {
            if (value < 0 || value >= ThemeManager.SelectableThemes.Count)
                return;
            SetProperty(ref _selectedThemeIndex, value);
            var palette = ThemeManager.SelectableThemes[value];
            ThemeManager.Apply(palette.ThemeId);
            _settingsService.Current.Theme = ThemeManager.CurrentThemeId;
        }
    }

    private void SyncSelectedThemeIndex()
    {
        var themes = ThemeManager.SelectableThemes;
        var id = ThemeManager.CurrentThemeId;
        var idx = themes.ToList().FindIndex(t => string.Equals(t.ThemeId, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            idx = themes.ToList().FindIndex(t => string.Equals(t.ThemeGuid, ThemeManager.Current.ThemeGuid, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            idx = 0;
        if (_selectedThemeIndex != idx)
        {
            _selectedThemeIndex = idx;
            OnPropertyChanged(nameof(SelectedThemeIndex));
        }
    }

    public LoadedAssembly? CurrentAssembly
    {
        get
        {
            if (ActiveDocument is not null)
                return ActiveDocument.Assembly;
            if (Explorer.SelectedNode is { IsPlaceholder: false } node)
                return node.Node.Assembly;
            if (Explorer.Roots.Count > 0)
                return Explorer.Roots[0].Node.Assembly;
            return Workspace.Assemblies.LastOrDefault();
        }
    }

    public AssemblyTreeNode? AnalyzeTargetNode
    {
        get
        {
            if (Explorer.SelectedNode is { IsPlaceholder: false } selected)
                return selected.Node;
            if (ActiveDocument?.Node is not null)
                return ActiveDocument.Node;
            if (ActiveDocument is not null && ActiveDocument.EntityToken != 0)
                return ActiveDocument.Assembly.FindNodeByToken(ActiveDocument.EntityToken);
            return null;
        }
    }

    // Commands
    public AsyncRelayCommand OpenAssemblyCommand { get; }
    public AsyncRelayCommand OpenRecentCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public AsyncRelayCommand SaveModuleCommand { get; private set; } = null!;
    public AsyncRelayCommand ExportToDirectoryCommand { get; }
    public AsyncRelayCommand ReloadCommand { get; }
    public AsyncRelayCommand CloseDocumentCommand { get; }
    public AsyncRelayCommand CloseAllDocumentsCommand { get; }
    public AsyncRelayCommand CloseOtherDocumentsCommand { get; }
    public DocumentSaver DocumentSaver { get; }
    public RelayCommand ActivateDocumentCommand { get; }
    public AsyncRelayCommand OpenSelectedNodeCommand { get; }
    public AsyncRelayCommand ViewILCommand { get; }
    public AsyncRelayCommand ViewCSharpCommand { get; }
    public AsyncRelayCommand ViewVisualBasicCommand { get; }
    public AsyncRelayCommand ViewMixedCommand { get; }
    public AsyncRelayCommand ViewMetadataCommand { get; }
    public AsyncRelayCommand DecompileModuleCommand { get; }
    public AsyncRelayCommand AnalyzeSelectedCommand { get; }
    public RelayCommand GoBackCommand { get; }
    public RelayCommand GoForwardCommand { get; }
    public RelayCommand SetThemeCommand { get; }
    public RelayCommand ShowSearchDockCommand { get; }
    public RelayCommand ShowAnalyzerDockCommand { get; }
    public RelayCommand ShowOutputDockCommand { get; }
    public RelayCommand CloseBottomDockCommand { get; }
    public RelayCommand SelectDockTabCommand { get; }
    public RelayCommand ClearOutputCommand { get; }
    public RelayCommand AboutCommand { get; }
    public AsyncRelayCommand OpenWelcomeAssemblyCommand { get; }
    public RelayCommand FindInDocumentCommand { get; }
    public RelayCommand FindNextCommand { get; }
    public RelayCommand ReplaceInDocumentCommand { get; }
    public RelayCommand IncrementalSearchInDocumentCommand { get; }
    public RelayCommand FindPreviousCommand { get; }
    public RelayCommand CloseFindCommand { get; }
    public AsyncRelayCommand SaveCodeCommand { get; }
    public AsyncRelayCommand SaveAllCommand { get; }
    public RelayCommand OpenRuntimeAssemblyCommand { get; }
    public RelayCommand OpenListCommand { get; }
    public AsyncRelayCommand ReloadAllAssembliesCommand { get; }
    public AsyncRelayCommand CloseAllAssembliesCommand { get; }
    public AsyncRelayCommand CloseOldInMemoryModulesCommand { get; }
    public AsyncRelayCommand CloseFrameworkAssembliesCommand { get; }
    public AsyncRelayCommand CloseMissingFilesCommand { get; }
    public RelayCommand SortAssembliesCommand { get; }
    public RelayCommand WindowsDialogCommand { get; }
    public RelayCommand NewWindowCommand { get; }
    public RelayCommand NewTabCommand { get; }
    public RelayCommand ToggleFullScreenCommand { get; }
    public RelayCommand CollapseTreeViewNodesCommand { get; }
    public RelayCommand FocusCodeViewCommand { get; }
    public RelayCommand FocusAssemblyExplorerCommand { get; }
    public AsyncRelayCommand FindStringReferencesCommand { get; }
    public AsyncRelayCommand LoadDependenciesCommand { get; }
    public AsyncRelayCommand LoadDependenciesRecursiveCommand { get; }

    public SettingsService SettingsService => _settingsService;
    public string? SettingsRequestedPageKey { get; set; }
    public bool HasModifiedDocumentsOrAssemblies =>
        AllDocuments.Any(d => d.IsModified) || Workspace.Assemblies.Any(a => a.IsDirty || a.HasInMemoryEdits);

    private bool _isFullScreen;
    public bool IsFullScreen
    {
        get => _isFullScreen;
        private set
        {
            if (SetProperty(ref _isFullScreen, value))
                FullScreenChanged?.Invoke(this, value);
        }
    }

    public void SetFullScreen(bool value)
    {
        IsFullScreen = value;
        OnPropertyChanged(nameof(FullScreenButtonToolTip));
    }

    public string FullScreenButtonToolTip => IsFullScreen ? Localization.T("Exit Full Screen (Shift+Alt+Enter)") : Localization.T("Full Screen (Shift+Alt+Enter)");

    public event EventHandler? SearchFocusRequested;
    public event EventHandler? WindowsDialogRequested;
    public event EventHandler? OpenRuntimeDialogRequested;
    public event EventHandler? OpenListDialogRequested;
    public event EventHandler? AboutDialogRequested;
    public event EventHandler? NewWindowRequested;
    public event EventHandler? CodeFocusRequested;
    public event EventHandler? ExplorerFocusRequested;
    public event EventHandler<bool>? FullScreenChanged;
    public event EventHandler<LoadedAssembly>? StringReferencesDialogRequested;
    public event EventHandler<string>? OpenUrlRequested;

    /// <summary>Clipboard sink supplied by the hosting window (headless tests can leave it unset).</summary>
    public Func<string, Task>? ClipboardWriter { get; set; }

    // ---------------------------------------------------------------------
    // Settings & theme
    // ---------------------------------------------------------------------

    private bool _updatingAssemblyTreeOptions;

    private void UpdateAssemblyTreeOptions(bool refresh)
    {
        if (_updatingAssemblyTreeOptions)
            return;
        _updatingAssemblyTreeOptions = true;
        try
        {
            var settings = _settingsService.Current;
            var orderValues = _explorerMemberOrder;
            if (orderValues is null || orderValues.Length != 5 || orderValues.Distinct().Count() != 5 ||
                orderValues.Any(v => v < 0 || v > 4))
            {
                orderValues = [4, 3, 2, 1, 0];
            }
            var order = orderValues.Select(v => (TreeMemberKind)v).ToArray();
            var previous = AssemblyTreeSettings.Current;
            bool changed =
                previous.ShowAssemblyVersion != ExplorerShowAssemblyVersion ||
                previous.ShowAssemblyPublicKeyToken != ExplorerShowAssemblyPublicKeyToken ||
                previous.ShowCompilerGeneratedMembers != ExplorerShowCompilerGeneratedMembers ||
                previous.IsIL != (SelectedLanguage == DecompilerLanguage.IL) ||
                !previous.MemberOrder.SequenceEqual(order);
            var next = new AssemblyTreeOptions
            {
                ShowAssemblyVersion = ExplorerShowAssemblyVersion,
                ShowAssemblyPublicKeyToken = ExplorerShowAssemblyPublicKeyToken,
                ShowCompilerGeneratedMembers = ExplorerShowCompilerGeneratedMembers,
                IsIL = SelectedLanguage == DecompilerLanguage.IL,
                MemberOrder = order,
                GetLoadedAssemblies = () => Workspace.Assemblies,
            };
            AssemblyTreeSettings.Current = next;
            Explorer.SyntaxHighlight = ExplorerSyntaxHighlight;
            if (changed && refresh && Workspace.Assemblies.Count > 0)
                RefreshExplorerTrees();
            else if (refresh && Workspace.Assemblies.Count > 0)
                Explorer.ApplyAppearance();
        }
        finally
        {
            _updatingAssemblyTreeOptions = false;
        }
    }

    /// <summary>Rebuilds loaded assembly trees after explorer/tree settings or language visibility changes.</summary>
    public void RefreshExplorerTrees()
    {
        foreach (var assembly in Workspace.Assemblies)
        {
            try { assembly.RefreshTree(); }
            catch { }
        }
        Explorer.RefreshFromWorkspace(Workspace.Assemblies);
        OnPropertyChanged(nameof(CurrentAssembly));
        OnPropertyChanged(nameof(AnalyzeTargetNode));
        OnPropertyChanged(nameof(SelectedRenameNode));
        RaiseCommandStates();
    }

    private void LoadSettings()
    {
        var settings = _settingsService.Load();
        CodeDocumentViewModel.SetFindSettingsPersistence((matchCase, wholeWord, useRegex, query, replaceText) =>
        {
            var current = _settingsService.Current;
            current.FindMatchCase = matchCase;
            current.FindWholeWord = wholeWord;
            current.FindUseRegex = useRegex;
            current.FindText = query;
            current.ReplaceText = replaceText;
        });
        CodeDocumentViewModel.ConfigureSharedSearchState(settings.FindText, settings.ReplaceText, settings.FindMatchCase, settings.FindWholeWord, settings.FindUseRegex);
        ThemeManager.LoadThemes(_settingsService.ProfileDirectory);
        settings.Changed -= OnAppSettingsChanged;
        settings.Changed += OnAppSettingsChanged;
        if (!ThemeManager.ApplyConfiguredTheme(settings.Theme, settings.ShowAllThemes))
        {
            if (Enum.TryParse<ThemeKind>(settings.Theme, ignoreCase: true, out var legacyTheme))
                ThemeManager.Apply(legacyTheme);
            else
                ThemeManager.Apply(ThemeKind.Dark);
        }
        SyncSelectedThemeIndex();
        CultureService.Apply(settings.UICulture);
        _selectedLanguageIndex = AppSettings.LanguageIndexFromSetting(settings.Language);
        RecentFiles.Clear();
        var limit = Math.Clamp(settings.MaxRecentFiles, 1, 30);
        foreach (var file in settings.RecentFiles.Distinct(StringComparer.OrdinalIgnoreCase).Take(limit))
            RecentFiles.Add(file);
        InitializeBookmarkState(settings);
        ApplySettings(settings);
        LoadToolWindowStates(settings);
        ApplyOwnedDecompilerSettings(settings);
        try { Search.LoadFromSettings(settings); } catch { }
    }

    private void OnAppSettingsChanged(object? sender, EventArgs e)
    {
        if (sender is AppSettings settings)
            ApplyOwnedDecompilerSettings(settings);
    }

    /// <summary>Maps decompiler preferences added by this change that do not live in MainWindowViewModel.Editing.cs.</summary>
    private void ApplyOwnedDecompilerSettings(AppSettings settings)
    {
        var prefs = Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = settings.ShowTokenAndRvaComments;
        prefs.ILShowTokenAndRvaComments = settings.ILShowTokenAndRvaComments;
        prefs.Deconstruction = settings.CSharpDeconstruction;
        prefs.SortMembers = settings.CSharpSortMembers;
        prefs.SortSystemUsingStatementsFirst = settings.CSharpSortSystemUsingStatementsFirst;
        prefs.AllowFieldInitializers = settings.CSharpAllowFieldInitializers;
        prefs.EmitCalliAsInvocationExpression = settings.CSharpEmitCalliAsInvocationExpression;
        prefs.RemoveEmptyDefaultConstructors = settings.CSharpRemoveEmptyDefaultConstructors;
        prefs.TypeAddInternalModifier = settings.CSharpTypeAddInternalModifier;
        prefs.MemberAddPrivateModifier = settings.CSharpMemberAddPrivateModifier;
        prefs.ILShowXmlDocumentation = settings.ILShowXmlDocumentation;
        prefs.ILShowInstructionBytes = settings.ILShowInstructionBytes;
        prefs.ILShowOpCodeComments = settings.ILShowOpCodeComments;
        prefs.ILSortMembers = settings.ILSortMembers;
        prefs.ILShowLineNumbersAndFilenames = settings.ILShowLineNumbersAndFilenames;
        prefs.ILHexadecimalNumbers = settings.ILHexadecimalNumbers;
        prefs.ILShowILComments = settings.ILShowILComments;
        prefs.ILMaxStringLength = settings.ILMaxStringLength;
        prefs.ObjectOrCollectionInitializers = settings.CSharpObjectOrCollectionInitializers;
        prefs.IntroduceIncrementAndDecrement = settings.CSharpIntroduceIncrementAndDecrement;
        prefs.MakeAssignmentExpressions = settings.CSharpMakeAssignmentExpressions;
        prefs.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject;
        prefs.RemoveNewDelegateClass = settings.CSharpRemoveNewDelegateClass;
        prefs.MaxArrayElements = settings.CSharpMaxArrayElements;
        prefs.MaxStringLength = settings.CSharpMaxStringLength;
        var asmEditor = _extensionHost.Get<IAsmEditorExtension>();
        var editor = asmEditor?.CSharpEditor;
        if (editor is not null)
            editor.DecompilerPreferences = prefs;
        var vbEditor = asmEditor?.VisualBasicEditor;
        if (vbEditor is not null)
            vbEditor.DecompilerPreferences = prefs;
        if (Bookmarks is not null)
        {
            Bookmarks.SyntaxHighlight = settings.BookmarksSyntaxHighlight;
            Bookmarks.ApplyDisplaySettings(settings);
        }
        ApplyBamlExtensionOptions(settings);
    }

    /// <summary>Builds BAML decompiler options from the persisted settings model.</summary>
    public DnSpy.Extension.BamlDecompiler.BamlDecompilationOptions BuildBamlDecompilationOptions()
    {
        var s = _settingsService.Current;
        return new DnSpy.Extension.BamlDecompiler.BamlDecompilationOptions
        {
            DisassembleBaml = s.BamlDisassembleBaml,
            UseTabs = s.BamlUseTabs,
            NewLineOnAttributes = s.BamlOneAttributePerLine,
            EmitErrorComments = s.BamlEmitErrorComments,
        };
    }

    private void ApplyBamlExtensionOptions(AppSettings settings)
    {
        var extension = _extensionHost.Get<IBamlDecompilerExtension>();
        if (extension is null)
            return;
        var optionsProperty = extension.GetType().GetProperty("Options");
        var options = optionsProperty?.GetValue(extension);
        if (options is null)
            return;
        void Set(string name, object value)
        {
            try
            {
                var prop = options.GetType().GetProperty(name);
                if (prop is not null && prop.CanWrite)
                    prop.SetValue(options, value);
            }
            catch { }
        }
        Set("DisassembleBaml", settings.BamlDisassembleBaml);
        Set("UseTabs", settings.BamlUseTabs);
        Set("NewLineOnAttributes", settings.BamlOneAttributePerLine);
        Set("EmitErrorComments", settings.BamlEmitErrorComments);
    }

    public void SaveSettings()
    {
        var settings = _settingsService.Current;
        settings.Theme = ThemeManager.ConfiguredThemeId;
        settings.Language = SelectedLanguage.ToString();
        settings.UICulture = CultureService.CurrentCode;
        settings.RecentFiles = RecentFiles.ToList();
        settings.SavedAssemblies = Workspace.Assemblies
            .Select(a => a.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.SavedTabs = CaptureOpenTabs();
        settings.SavedTabGroups = CaptureTabGroups();
        settings.SavedActiveTabGroupIndex = Math.Max(0, TabGroups.IndexOf(ActiveTabGroup));
        settings.ToolWindows = CaptureToolWindowLayout();
        settings.ToolWindowSideOrientations = CaptureToolWindowSideOrientations();
        SyncDockSizesToSettings();
        settings.AutoLoadedDependencyPaths = AutoLoadedDependencyPaths.ToList();
        Bookmarks.SyncToSettings();
        _settingsService.Save();
    }

    private List<SavedTab> CaptureOpenTabs()
    {
        var tabs = new List<SavedTab>();
        foreach (var doc in AllDocuments)
        {
            int groupIndex = Math.Max(0, TabGroups.IndexOf(FindTabGroupForDocument(doc) ?? ActiveTabGroup));
            if (doc.IsEditableIl && doc.IsModified)
                continue;
            if (doc.Kind == CodeDocumentKind.Hex && doc.HexDocument is null)
                continue;
            var group = FindTabGroupForDocument(doc);
            bool isActive = group is not null && ReferenceEquals(group.ActiveDocument, doc);
            var tab = new SavedTab
            {
                AssemblyPath = doc.Assembly.Path,
                NodeToken = doc.Node?.Token ?? doc.EntityToken,
                NodeFullName = doc.Node?.FullName ?? doc.Node?.Name ?? "",
                NodeKind = doc.Node?.Kind.ToString() ?? "",
                DocumentKind = doc.Kind.ToString(),
                Language = doc.Language?.ToString() ?? "",
                CaretLine = doc.CaretLine,
                CaretColumn = doc.CaretColumn,
                ScrollOffset = doc.ScrollOffset,
                IsActive = isActive,
                GroupIndex = groupIndex,
                ZoomLevel = doc.ZoomLevel > 0 ? doc.ZoomLevel : TextViewerZoom,
                SelectionAnchorLine = doc.SelectionAnchorLine,
                SelectionAnchorColumn = doc.SelectionAnchorColumn,
                EditText = doc.IsEditableIl ? "\u0001editable" : "",
            };
            if (doc.IsEditableIl && !doc.IsModified)
                tab.DocumentKind = nameof(CodeDocumentKind.IL);
            if (!doc.IsEditableIl && !doc.IsHex && doc.Node is null &&
                doc.Kind is not (CodeDocumentKind.Metadata or CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed))
                continue;
            if (doc.IsHex)
                tab.Language = "";
            // Persist per-tab navigation history with caret/scroll UI state.
            List<NavigationEntry> back;
            List<NavigationEntry> forward;
            if (group is not null && ReferenceEquals(group.ActiveDocument, doc))
            {
                back = group.BackStack.ToList();
                forward = group.ForwardStack.ToList();
            }
            else if (group is not null && group.TabHistories.TryGetValue(doc, out var hist))
            {
                back = hist.Back.ToList();
                forward = hist.Forward.ToList();
            }
            else
            {
                back = new List<NavigationEntry>();
                forward = new List<NavigationEntry>();
            }
            tab.BackHistory = back.Select(ToSavedNavigation).ToList();
            tab.ForwardHistory = forward.Select(ToSavedNavigation).ToList();
            tabs.Add(tab);
        }
        return tabs;
    }

    private static SavedNavigationEntry ToSavedNavigation(NavigationEntry entry) => new()
    {
        AssemblyPath = entry.Assembly.Path,
        NodeToken = entry.Node?.Token ?? 0,
        RevealToken = entry.RevealToken,
        EntityToken = entry.EntityToken,
        NodeFullName = entry.Node?.FullName ?? entry.Node?.Name ?? "",
        NodeKind = entry.Node?.Kind.ToString() ?? "",
        Language = entry.Language.ToString(),
        DocumentKind = entry.DocumentKind.ToString(),
        CaretLine = entry.CaretLine,
        CaretColumn = entry.CaretColumn,
        ScrollOffset = entry.ScrollOffset,
    };

    private NavigationEntry? FromSavedNavigation(SavedNavigationEntry saved)
    {
        if (string.IsNullOrWhiteSpace(saved.AssemblyPath))
            return null;
        var assembly = Workspace.FindByPath(saved.AssemblyPath);
        if (assembly is null)
            return null;
        AssemblyTreeNode? node = null;
        if (saved.NodeToken != 0)
            node = assembly.FindNodeByToken(saved.NodeToken) ?? AssemblyTreeLookup.FindNodeByToken(assembly, saved.NodeToken);
        if (node is null && !string.IsNullOrWhiteSpace(saved.NodeFullName))
        {
            node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                (string.IsNullOrEmpty(saved.NodeKind) || string.Equals(n.Kind.ToString(), saved.NodeKind, StringComparison.Ordinal)) &&
                (string.Equals(n.FullName, saved.NodeFullName, StringComparison.Ordinal) ||
                 string.Equals(n.Name, saved.NodeFullName, StringComparison.Ordinal)));
        }
        node ??= assembly.Tree;
        var language = DecompilerLanguageUi.TryParseLanguage(saved.Language, out var parsed)
            ? parsed
            : DecompilerLanguage.CSharp;
        var kind = Enum.TryParse<CodeDocumentKind>(saved.DocumentKind, true, out var parsedKind) ? parsedKind : CodeDocumentKind.CSharp;
        return new NavigationEntry(assembly, node, language, saved.RevealToken, kind, saved.EntityToken,
            saved.CaretLine, saved.CaretColumn, saved.ScrollOffset);
    }

    private async Task RefreshOpenBamlDocumentsAsync()
    {
        var open = AllDocuments.Where(d => d.Kind == CodeDocumentKind.Baml && d.Node is not null).ToList();
        var previouslyActive = ActiveDocument;
        CodeDocumentViewModel? reopenedActive = null;
        foreach (var doc in open)
        {
            var assembly = doc.Assembly;
            var node = doc.Node!;
            var wasActive = ReferenceEquals(doc, previouslyActive);
            CloseDocumentInternal(doc, removeEmptyGroup: false);
            try
            {
                var reopened = await OpenResourceAsync(assembly, node, recordHistory: false);
                if (wasActive)
                    reopenedActive = reopened;
            }
            catch { }
        }
        if (reopenedActive is not null && IsDocumentOpen(reopenedActive))
            ActivateDocument(reopenedActive);
        else if (previouslyActive is not null && !open.Contains(previouslyActive) && IsDocumentOpen(previouslyActive))
            ActivateDocument(previouslyActive);
    }

    private async Task RestoreSessionOnStartupAsync()
    {
        // The restore is posted at Background priority. If the user (or a test/automation)
        // already opened an assembly or document before it runs, do not reset that workspace
        // or its explorer selection with stale startup state.
        if (Workspace.Assemblies.Count > 0 || AllDocuments.Any())
            return;
        var settings = _settingsService.Current;
        var assemblyPaths = settings.SavedAssemblies
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (assemblyPaths.Count == 0 && RecentFiles.Count > 0 && File.Exists(RecentFiles[0]))
            assemblyPaths.Add(RecentFiles[0]);
        foreach (var path in assemblyPaths)
            await OpenAssemblyAsync(path, showErrors: false);
        foreach (var dep in settings.AutoLoadedDependencyPaths.Where(File.Exists).ToList())
        {
            if (Workspace.FindByPath(dep) is null)
                await OpenAssemblyAsync(dep, showErrors: false, autoLoaded: true);
            if (!AutoLoadedDependencyPaths.Contains(dep, StringComparer.OrdinalIgnoreCase))
                AutoLoadedDependencyPaths.Add(dep);
        }
        if (!settings.RestoreTabsOnStartup)
            return;
        await RestoreTabsSnapshotAsync(settings.SavedTabs.ToList(), settings.SavedTabGroups?.ToList() ?? new List<SavedTabGroup>(), settings.SavedActiveTabGroupIndex);
    }

    private async Task RestoreTabsSnapshotAsync(List<SavedTab> savedTabs, List<SavedTabGroup> savedGroups, int activeGroupIndexSetting)
    {
        // Reset to the saved group layout when snapshot creation was not the startup state.
        while (TabGroups.Count > 1)
        {
            var extra = TabGroups[^1];
            extra.IsActive = false;
            TabGroups.RemoveAt(TabGroups.Count - 1);
        }
        if (TabGroups.Count == 0)
        {
            TabGroups.Add(new TabGroupViewModel { IsActive = true });
            _activeTabGroup = TabGroups[0];
        }
        _activeTabGroup = TabGroups[0];
        _activeTabGroup.IsActive = true;
        int groupCount = Math.Max(1, Math.Max(savedGroups.Count, savedTabs.Count == 0 ? 1 : savedTabs.Max(t => t.GroupIndex) + 1));
        while (TabGroups.Count < groupCount)
            TabGroups.Add(new TabGroupViewModel());
        if (savedGroups.Count > 0 && Enum.TryParse<TabGroupOrientation>(savedGroups[0].Orientation, true, out var restoredOrientation))
            SetTabGroupOrientation(restoredOrientation);
        TabGroupSizes.Clear();
        for (int i = 0; i < TabGroups.Count; i++)
        {
            var size = i < savedGroups.Count && savedGroups[i].Sizes is { Count: > 0 } ? savedGroups[i].Sizes[0] : 1;
            TabGroupSizes.Add(size > 0 ? size : 1);
        }
        NotifyTabGroupLayoutChanged();
        CodeDocumentViewModel? restoredActive = null;
        int activeGroupIndex = Math.Clamp(activeGroupIndexSetting, 0, TabGroups.Count - 1);
        foreach (var tab in savedTabs)
        {
            if (string.IsNullOrWhiteSpace(tab.AssemblyPath) || !File.Exists(tab.AssemblyPath))
                continue;
            var assembly = Workspace.FindByPath(tab.AssemblyPath);
            if (assembly is null)
            {
                if (!await OpenAssemblyAsync(tab.AssemblyPath, showErrors: false))
                    continue;
                assembly = Workspace.FindByPath(tab.AssemblyPath);
                if (assembly is null)
                    continue;
            }
            var targetGroup = TabGroups[Math.Clamp(tab.GroupIndex, 0, TabGroups.Count - 1)];
            if (!ReferenceEquals(targetGroup, _activeTabGroup))
                ActivateTabGroup(targetGroup);
            var openedDoc = await RestoreSavedTabAsync(assembly, tab);
            if (openedDoc is null)
                continue;
            openedDoc.ZoomLevel = tab.ZoomLevel > 0 ? tab.ZoomLevel : 0;
            openedDoc.SelectionAnchorLine = tab.SelectionAnchorLine;
            openedDoc.SelectionAnchorColumn = tab.SelectionAnchorColumn;
            openedDoc.CaretLine = Math.Clamp(tab.CaretLine, 1, Math.Max(1, openedDoc.LineCount));
            openedDoc.CaretColumn = Math.Max(1, tab.CaretColumn);
            openedDoc.ScrollOffset = Math.Max(0, tab.ScrollOffset);
            if (tab.CaretCharOffset is { } caretCharOffset)
            {
                var (line, column) = GetLegacyLineColumn(openedDoc.Text, caretCharOffset);
                openedDoc.CaretLine = Math.Clamp(line, 1, Math.Max(1, openedDoc.LineCount));
                openedDoc.CaretColumn = column;
            }
            if (tab.TopLineCharOffset is { } topLineCharOffset)
            {
                var (topLine, _) = GetLegacyLineColumn(openedDoc.Text, topLineCharOffset);
                openedDoc.ScrollOffset = Math.Max(0, topLine - 1) * 18.0;
            }
            var finalGroup = FindTabGroupForDocument(openedDoc);
            if (finalGroup is not null)
            {
                var back = (tab.BackHistory ?? new List<SavedNavigationEntry>()).Select(FromSavedNavigation).Where(n => n is not null).Select(n => n!).ToList();
                var forward = (tab.ForwardHistory ?? new List<SavedNavigationEntry>()).Select(FromSavedNavigation).Where(n => n is not null).Select(n => n!).ToList();
                if (back.Count > 0 || forward.Count > 0)
                    finalGroup.TabHistories[openedDoc] = (back, forward);
                if (ReferenceEquals(finalGroup, TabGroups[Math.Clamp(tab.GroupIndex, 0, TabGroups.Count - 1)]) == false)
                {
                    // ensure the document ends up in the saved group
                    MoveDocumentToTabGroup(openedDoc, TabGroups[Math.Clamp(tab.GroupIndex, 0, TabGroups.Count - 1)], insertIndex: -1, activate: false, removeEmptySource: false);
                }
            }
            if (tab.IsActive && openedDoc is not null)
                restoredActive = openedDoc;
        }
        for (int i = 0; i < TabGroups.Count; i++)
        {
            var group = TabGroups[i];
            if (group.ActiveDocument is null && group.Documents.Count > 0)
            {
                int activeIndex = i < savedGroups.Count ? Math.Clamp(savedGroups[i].ActiveTabIndex, 0, group.Documents.Count - 1) : 0;
                ActivateDocumentInGroup(group, group.Documents[activeIndex], activateGroup: false, syncExplorer: false);
            }
        }
        activeGroupIndex = Math.Clamp(activeGroupIndex, 0, TabGroups.Count - 1);
        ActivateTabGroup(TabGroups[activeGroupIndex]);
        if (restoredActive is not null && IsDocumentOpen(restoredActive))
            ActivateDocument(restoredActive);
        else if (ActiveTabGroup.ActiveDocument is not null)
            SyncZoomToActiveDocument();
    }

    private static (int Line, int Column) GetLegacyLineColumn(string text, int charOffset)
    {
        if (string.IsNullOrEmpty(text) || charOffset <= 0)
            return (1, 1);
        var offset = Math.Clamp(charOffset, 0, text.Length);
        int line = 1, column = 1;
        for (int i = 0; i < offset; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                column = 1;
            }
            else if (text[i] != '\r')
            {
                column++;
            }
        }
        return (line, column);
    }

    private async Task<CodeDocumentViewModel?> RestoreSavedTabAsync(LoadedAssembly assembly, SavedTab tab)
    {
        AssemblyTreeNode? node = null;
        if (tab.NodeToken != 0)
            node = assembly.FindNodeByToken(tab.NodeToken) ?? AssemblyTreeLookup.FindNodeByToken(assembly, tab.NodeToken);
        if (node is null && !string.IsNullOrWhiteSpace(tab.NodeFullName))
        {
            node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                (string.IsNullOrEmpty(tab.NodeKind) || string.Equals(n.Kind.ToString(), tab.NodeKind, StringComparison.Ordinal)) &&
                (string.Equals(n.FullName, tab.NodeFullName, StringComparison.Ordinal) ||
                 string.Equals(n.Name, tab.NodeFullName, StringComparison.Ordinal)));
        }
        var language = DecompilerLanguageUi.TryParseLanguage(tab.Language, out var parsedTabLanguage)
            ? parsedTabLanguage
            : DecompilerLanguage.CSharp;
        CodeDocumentViewModel? openedDoc = null;
        if (string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.Hex), StringComparison.Ordinal))
        {
            openedDoc = await OpenHexAsync(assembly, forceNewTab: true, recordHistory: false);
            if (openedDoc?.HexDocument is not null && tab.HexCaretOffset > 0 &&
                tab.HexCaretOffset < openedDoc.HexDocument.Length)
            {
                // caret offset restored via document metadata where consumed by the hex view
                openedDoc.SelectionAnchorLine = (int)Math.Min(int.MaxValue, tab.HexCaretOffset);
            }
        }
        else if (string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.Metadata), StringComparison.Ordinal))
        {
            openedDoc = await OpenMetadataAsync(assembly);
        }
        else if (tab.EditText == "\u0001editable")
        {
            openedDoc = await OpenAssemblyIlEditorAsync(assembly);
        }
        else if (node is not null && node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Namespace or AssemblyNodeKind.Folder)
        {
            openedDoc = await OpenSummaryAsync(assembly, node, forceNewTab: true, recordHistory: false);
        }
        else if ((string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.Resource), StringComparison.Ordinal) ||
                  string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.Baml), StringComparison.Ordinal)) && node is not null)
        {
            openedDoc = await OpenResourceAsync(assembly, node, recordHistory: false, forceNewTab: true);
        }
        else if (node is not null)
        {
            openedDoc = await OpenEntityAsync(assembly, node, language, recordHistory: false, forceNewTab: true);
        }
        else if (string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.CSharp), StringComparison.Ordinal) ||
                 string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.IL), StringComparison.Ordinal) ||
                 string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.Mixed), StringComparison.Ordinal) ||
                 string.Equals(tab.DocumentKind, nameof(CodeDocumentKind.VisualBasic), StringComparison.Ordinal))
        {
            openedDoc = await OpenModuleAsync(assembly, language);
        }
        return openedDoc;
    }

    public void ApplyTheme(ThemeKind kind)
    {
        ThemeManager.Apply(kind);
        SyncSelectedThemeIndex();
    }

    /// <summary>Applies a theme by name, GUID or built-in kind name.</summary>
    public bool ApplyTheme(string? nameOrGuid)
    {
        if (Enum.TryParse<ThemeKind>(nameOrGuid, ignoreCase: true, out var kind))
        {
            ApplyTheme(kind);
            return true;
        }
        if (ThemeManager.Apply(nameOrGuid))
        {
            SyncSelectedThemeIndex();
            _settingsService.Current.Theme = ThemeManager.CurrentThemeId;
            return true;
        }
        return false;
    }

    private void ApplyThemeFromParameter(object? parameter)
    {
        if (parameter is ThemeKind kind)
        {
            ApplyTheme(kind);
            return;
        }
        if (parameter is string text)
        {
            if (Enum.TryParse<ThemeKind>(text, ignoreCase: true, out var parsed))
                ApplyTheme(parsed);
            else
                ApplyTheme(text);
        }
    }

    private void AddRecentFile(string path)
    {
        var existing = RecentFiles.FirstOrDefault(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            RecentFiles.Remove(existing);
        RecentFiles.Insert(0, path);
        var limit = Math.Clamp(_settingsService.Current.MaxRecentFiles, 1, 30);
        while (RecentFiles.Count > limit)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
        OnPropertyChanged(nameof(HasRecentFiles));
        OnPropertyChanged(nameof(HasNoRecentFiles));
    }

    private void RemoveRecentFile(string path)
    {
        var existing = RecentFiles.FirstOrDefault(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            RecentFiles.Remove(existing);
        OnPropertyChanged(nameof(HasRecentFiles));
        OnPropertyChanged(nameof(HasNoRecentFiles));
    }

    public async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (!File.Exists(path))
        {
            RemoveRecentFile(path);
            StatusMessage = string.Format(Localization.T("File no longer exists: {0}"), path);
            Output.Add(string.Format(Localization.T("Recent file not found: {0}"), path), OutputLevel.Warning);
            return;
        }
        await OpenAssemblyAsync(path);
    }

    // ---------------------------------------------------------------------
    // Opening assemblies
    // ---------------------------------------------------------------------

    private async Task OpenAssemblyFromDialogAsync()
    {
        var files = await _dialogs.OpenAssembliesAsync();
        if (files is null)
            return;
        foreach (var file in files)
            await OpenAssemblyAsync(file);
    }

    public async Task<bool> OpenAssemblyAsync(string path, bool showErrors = true, bool autoLoaded = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        path = Path.GetFullPath(path);
        var existing = Workspace.FindByPath(path);
        if (existing is not null)
        {
            Explorer.SelectNode(existing.Tree);
            StatusMessage = string.Format(Localization.T("{0} is already loaded."), existing.DisplayName);
            return true;
        }

        SetBusy(true, string.Format(Localization.T("Loading {0}…"), Path.GetFileName(path)));
        StatusMessage = string.Format(Localization.T("Loading {0}…"), Path.GetFileName(path));
        try
        {
            SetAssemblyAutoLoaded(path, autoLoaded);
            var loadOptions = CreateAssemblyLoadOptions();
            var assembly = await Task.Run(() => Workspace.LoadAssembly(path, loadOptions));
            Explorer.AddAssembly(assembly);
            RestoreBookmarksForAssembly(assembly);
            AddRecentFile(path);
            Output.Add(string.Format(Localization.T("Loaded {0} from {1}"), assembly.DisplayName, assembly.Path), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Loaded {0} — {1} types"), assembly.DisplayName, assembly.Module.GetTypes().Count());
            Explorer.SelectedNode = Explorer.Roots.LastOrDefault();
            if (showErrors && Explorer.Roots.Count == 1 && !AllDocuments.Any())
                OnPropertyChanged(nameof(CurrentAssembly));
            RaiseCommandStates();
            return true;
        }
        catch (Exception ex)
        {
            var message = string.Format(Localization.T("Failed to load '{0}': {1}"), path, ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            if (showErrors)
                await _dialogs.ShowMessageAsync(Localization.T("Open Assembly"), message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    // ---------------------------------------------------------------------
    // Documents
    // ---------------------------------------------------------------------

    private static string KeyForEntity(LoadedAssembly assembly, AssemblyTreeNode node, CodeDocumentKind kind) =>
        $"{assembly.Id}|{node.Module?.Name}|{node.Kind}|{node.Token}|{kind}";

    public async Task OpenNodeAsync(AssemblyTreeNode node, DecompilerLanguage? language = null, bool recordHistory = true, bool newTab = false)
    {
        if (node.MetadataObject is IExtensionTreeNodeContent legacyNodeContent)
        {
            await OpenLegacyTreeNodeAsync(node, legacyNodeContent, newTab);
            return;
        }
        switch (node.Kind)
        {
            case AssemblyNodeKind.Type:
            case AssemblyNodeKind.Method:
            case AssemblyNodeKind.Property:
            case AssemblyNodeKind.Event:
            case AssemblyNodeKind.Field:
                await OpenEntityAsync(node.Assembly, node, language ?? SelectedLanguage, recordHistory, forceNewTab: newTab);
                break;
            case AssemblyNodeKind.Resource:
                await OpenResourceAsync(node.Assembly, node, recordHistory, forceNewTab: newTab);
                break;
            case AssemblyNodeKind.Assembly:
            case AssemblyNodeKind.Namespace:
            case AssemblyNodeKind.Folder:
                await OpenSummaryAsync(node.Assembly, node, newTab);
                break;
            case AssemblyNodeKind.Reference:
                if (node.Category is AssemblyNodeCategory.BaseType or AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.TypeReference)
                    await OpenTypeReferenceNodeAsync(node, language ?? SelectedLanguage, newTab);
                else
                    await SelectReferenceTargetAsync(node);
                break;
        }
    }

    private async Task OpenTypeReferenceNodeAsync(AssemblyTreeNode node, DecompilerLanguage language, bool newTab = false)
    {
        TypeDef? definition = null;
        try
        {
            definition = node.MetadataObject switch
            {
                TypeDef td => td,
                ITypeDefOrRef it => it.ResolveTypeDef(),
                _ => null,
            };
        }
        catch
        {
            definition = null;
        }
        if (definition is null)
        {
            var resolvedNode = await ResolveTypeRefWithLoadAsync(node);
            if (resolvedNode is not null)
            {
                Explorer.SelectNode(resolvedNode);
                if (IsEntityNode(resolvedNode))
                {
                    await OpenEntityAsync(resolvedNode.Assembly, resolvedNode, language, forceNewTab: newTab);
                    return;
                }
            }
        }
        if (definition is null)
        {
            StatusMessage = node.Detail ?? node.DisplayName;
            return;
        }
        var module = definition.Module;
        var targetAssembly = Workspace.Assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, module))
            ?? Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.ModuleName, module?.Name?.String, StringComparison.OrdinalIgnoreCase))
            ?? (node.Category is AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.BaseType ? node.Assembly : null);
        if (targetAssembly is null)
        {
            StatusMessage = string.Format(Localization.T("Type reference: {0} (target assembly is not loaded)"), node.FullName ?? node.DisplayName);
            return;
        }
        var targetNode = targetAssembly.FindNodeByToken((int)definition.MDToken.Raw, definition.Module)
            ?? AssemblyTreeLookup.FindNodeByToken(targetAssembly, (int)definition.MDToken.Raw);
        if (targetNode is null)
        {
            StatusMessage = string.Format(Localization.T("Type reference: {0}"), node.FullName ?? node.DisplayName);
            return;
        }
        Explorer.SelectNode(targetNode);
        await OpenEntityAsync(targetAssembly, targetNode, language, forceNewTab: newTab);
    }

    public async Task<bool> OpenSelectedNodeAsync()
    {
        if (Explorer.SelectedNode is not { IsPlaceholder: false } vm)
            return false;
        await OpenNodeAsync(vm.Node);
        return true;
    }

    private async Task<AssemblyTreeNode?> ResolveEntityTargetNodeAsync(LoadedAssembly assembly, AssemblyTreeNode node)
    {
        if (!_settingsService.Current.DecompileFullType)
            return node;
        if (node.Kind is not (AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field))
            return node;
        var declaringType = (node.MetadataObject as IMemberDef)?.DeclaringType;
        if (declaringType is null)
            return node;
        var typeNode = assembly.FindNodeByToken(unchecked((int)declaringType.MDToken.Raw), declaringType.Module)
            ?? AssemblyTreeLookup.FindNodeByToken(assembly, unchecked((int)declaringType.MDToken.Raw));
        return typeNode ?? node;
    }

    private static bool IsEntityNode(AssemblyTreeNode node) =>
        node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or
        AssemblyNodeKind.Event or AssemblyNodeKind.Field;

    private CodeDocumentViewModel? FindOpenDocumentByCanonicalKey(string canonicalKey)
    {
        CodeDocumentViewModel? found = null;
        CodeDocumentViewModel? activeInGroup = null;
        foreach (var pair in _documentKeys)
        {
            if (pair.Key != canonicalKey &&
                !pair.Key.StartsWith(canonicalKey + "|newtab|", StringComparison.Ordinal))
                continue;
            var doc = pair.Value;
            var group = FindTabGroupForDocument(doc);
            if (group is null)
                continue;
            if (ReferenceEquals(doc, group.ActiveDocument) && ReferenceEquals(group, ActiveTabGroup))
                return doc;
            if (ReferenceEquals(doc, group.ActiveDocument))
                activeInGroup ??= doc;
            found ??= doc;
        }
        return activeInGroup ?? found;
    }

    private static bool IsReplaceableDocument(CodeDocumentViewModel doc) => !doc.IsModified && !doc.IsEditableIl;

    private void RemoveDocumentFromCollections(CodeDocumentViewModel doc, bool addToClosed, bool activateNext)
    {
        var group = FindTabGroupForDocument(doc);
        if (group is null)
            return;
        int index = group.Documents.IndexOf(doc);
        if (index < 0)
            return;
        var key = _documentKeys.FirstOrDefault(kv => ReferenceEquals(kv.Value, doc)).Key;
        if (key is not null)
            _documentKeys.Remove(key);
        bool wasActive = ReferenceEquals(doc, group.ActiveDocument);
        if (wasActive)
            group.TabHistories[doc] = (group.BackStack.ToList(), group.ForwardStack.ToList());
        group.Documents.RemoveAt(index);
        doc.PropertyChanged -= OnActiveDocumentPropertyChanged;
        OnDocumentClosingForBookmarks(doc);
        if (doc.IsHex)
            doc.HexDocument?.Dispose();
        if (addToClosed)
            _closedDocuments.Push(doc);
        else if (!wasActive)
            group.TabHistories.Remove(doc);
        if (wasActive)
        {
            doc.IsActive = false;
            group.SetActiveDocumentCore(null);
            if (activateNext)
            {
                var next = group.Documents.Count == 0 ? null : group.Documents[Math.Min(index, group.Documents.Count - 1)];
                ActivateDocumentInGroup(group, next, activateGroup: false, syncExplorer: false);
            }
            else
            {
                group.RaiseActiveDocumentChanged();
            }
        }
        NotifyDocumentCollectionChanged(group);
    }

    public async Task<CodeDocumentViewModel?> OpenEntityAsync(
        LoadedAssembly assembly,
        AssemblyTreeNode node,
        DecompilerLanguage language,
        bool recordHistory = true,
        bool forceNewTab = false,
        int revealTokenOverride = 0)
    {
        if (!IsEntityNode(node))
            return null;

        var kind = language.ToDocumentKind();
        var targetNode = await ResolveEntityTargetNodeAsync(assembly, node) ?? node;
        int revealToken = revealTokenOverride != 0
            ? revealTokenOverride
            : (targetNode.Token != node.Token ? node.Token : (node.Kind == AssemblyNodeKind.Type ? 0 : node.Token));
        var key = KeyForEntity(assembly, targetNode, kind);

        if (!forceNewTab)
        {
            if (FindOpenDocumentByCanonicalKey(key) is { } existing)
            {
                var previousExisting = CaptureNavigation();
                ActivateDocument(existing);
                // ActivateDocument syncs the explorer to the document's previous reveal token;
                // apply the requested reveal and then select the clicked node so a click never
                // reverts the highlight to the previously revealed member.
                ApplyMemberReveal(existing, assembly, language, revealToken);
                Explorer.SelectNodeIfLoaded(node);
                if (recordHistory)
                    PushNavigation(previousExisting, existing);
                return existing;
            }
        }

        var previous = CaptureNavigation();
        int requestGeneration = ++_openGeneration;
        var cancellation = new CancellationTokenSource();
        if (!forceNewTab)
        {
            _openCts?.Cancel();
            _openCts = cancellation;
        }
        SetBusy(true, string.Format(Localization.T("Decompiling {0}…"), targetNode.DisplayName));
        StatusMessage = string.Format(Localization.T("Decompiling {0} ({1})…"), targetNode.DisplayName, language);
        try
        {
            var typeToken = targetNode.Token;
            var token = cancellation.Token;
            var (result, highlighted) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var r = Workspace.Decompiler.Decompile(assembly, typeToken, language, targetNode.Module, token);
                token.ThrowIfCancellationRequested();
                var h = HighlightedDocument.Create(r.Text, language.ToCodeLanguage());
                return (r, h);
            }, token);

            // Another request may have opened the same entity while this decompilation ran.
            if (!forceNewTab && FindOpenDocumentByCanonicalKey(key) is { } concurrentExisting)
            {
                if (requestGeneration == _openGeneration)
                {
                    ActivateDocument(concurrentExisting);
                    ApplyMemberReveal(concurrentExisting, assembly, language, revealToken);
                    Explorer.SelectNodeIfLoaded(node);
                }
                return concurrentExisting;
            }
            bool isLatestRequest = requestGeneration == _openGeneration;
            if (!forceNewTab && !isLatestRequest)
                return null;

            var title = BuildEntityTitle(assembly, targetNode, language);
            var iconHint = language.ToIconHint();
            var doc = new CodeDocumentViewModel(assembly, targetNode, targetNode.Token, kind, title, iconHint, highlighted, result.Elapsed, result.Error, node.Detail ?? title)
            {
                TokenLines = result.TokenLines,
                RevealToken = revealToken,
            };

            int replaceIndex = -1;
            CodeDocumentViewModel? replacedActive = null;
            var targetGroup = ActiveTabGroup;
            if (!forceNewTab && ActiveDocument is { } active && IsReplaceableDocument(active))
            {
                replaceIndex = targetGroup.Documents.IndexOf(active);
                if (replaceIndex >= 0)
                {
                    replacedActive = active;
                    RemoveDocumentFromCollections(active, addToClosed: false, activateNext: false);
                }
                else
                    replaceIndex = -1;
            }

            var uniqueKey = forceNewTab ? key + $"|newtab|{Guid.NewGuid():N}" : key;
            if (replaceIndex >= 0 && replaceIndex <= targetGroup.Documents.Count)
                InsertDocument(doc, uniqueKey, replaceIndex, targetGroup);
            else
                InsertDocument(doc, uniqueKey, targetGroup.Documents.Count, targetGroup);

            SeedHistoryForNewDocument(doc, previous, recordHistory, replacedActive, isLatestRequest);
            if (isLatestRequest)
            {
                ActivateDocument(doc);
                ApplyMemberReveal(doc, assembly, language, revealToken);
                Explorer.SelectNodeIfLoaded(node);
            }
            if (result.Error is not null)
            {
                Output.Add(string.Format(Localization.T("Decompile error in {0}: {1}"), targetNode.DisplayName, result.Error), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Decompile error: {0}"), result.Error);
            }
            else if (revealToken != 0 && targetNode.Token != node.Token)
            {
                StatusMessage = string.Format(Localization.T("Opened {0} — decompiled in {1:0} ms"), targetNode.DisplayName, result.Elapsed.TotalMilliseconds);
            }
            else
            {
                StatusMessage = string.Format(Localization.T("Opened {0} — decompiled in {1:0} ms"), targetNode.DisplayName, result.Elapsed.TotalMilliseconds);
            }
            return doc;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Failed to decompile {0}: {1}"), targetNode.DisplayName, ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Failed to decompile: {0}"), ex.Message);
            return null;
        }
        finally
        {
            if (ReferenceEquals(_openCts, cancellation))
                _openCts = null;
            cancellation.Dispose();
            if (requestGeneration == _openGeneration)
                SetBusy(false, "");
        }
    }

    /// <summary>Moves the caret/scroll to a member token's declaration inside an already decompiled document.</summary>
    public void ApplyMemberReveal(CodeDocumentViewModel doc, LoadedAssembly assembly, DecompilerLanguage language, int token)
    {
        if (token == 0)
            return;
        int? line = doc.GetTokenLine(token)
            ?? DecompiledMemberLocator.FindDeclarationLine(doc.Text, assembly, token, language);
        if (line is not > 0 || line.Value > doc.LineCount)
            return;
        int lineNumber = line.Value;
        int column = 1;
        var lines = doc.Highlighted.Lines;
        if (lineNumber - 1 < lines.Count)
        {
            var textLine = lines[lineNumber - 1] ?? "";
            int leading = 0;
            while (leading < textLine.Length && char.IsWhiteSpace(textLine[leading]))
                leading++;
            column = leading + 1;
        }
        doc.RevealToken = token;
        doc.CaretLine = lineNumber;
        doc.CaretColumn = column;
        doc.RequestCaretMove(lineNumber, column);
    }

    public async Task<CodeDocumentViewModel?> OpenTokenAsync(LoadedAssembly assembly, int token, DecompilerLanguage? language = null, bool recordHistory = true)
    {
        var node = AssemblyTreeLookup.FindNodeByToken(assembly, token);
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Token 0x{0:X8} was not found in {1}."), token, assembly.Name), OutputLevel.Warning);
            return null;
        }
        await OpenEntityAsync(assembly, node, language ?? SelectedLanguage, recordHistory);
        return ActiveDocument;
    }

    private AssemblyTreeNode ResolveReferenceTargetNode(LoadedAssembly assembly, AssemblyTreeNode node)
    {
        if (!_settingsService.Current.DecompileFullType)
            return node;
        if (node.Kind is not (AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field))
            return node;
        TypeDef? declaringType = null;
        try
        {
            declaringType = node.MetadataObject switch
            {
                IMemberDef member => member.DeclaringType,
                _ => null,
            };
        }
        catch
        {
            declaringType = null;
        }
        if (declaringType is null)
            return node;
        var typeToken = unchecked((int)declaringType.MDToken.Raw);
        var typeNode = assembly.FindNodeByToken(typeToken, declaringType.Module) ?? AssemblyTreeLookup.FindNodeByToken(assembly, typeToken);
        return typeNode ?? node;
    }

    public Task<CodeDocumentViewModel> OpenMetadataAsync(LoadedAssembly assembly) => OpenMetadataAsync(assembly, null);

    public async Task<CodeDocumentViewModel> OpenMetadataAsync(LoadedAssembly assembly, ModuleDef? module)
    {
        var targetModule = module is not null && assembly.GetModuleIndex(module) >= 0 ? module : assembly.Module;
        var moduleKey = targetModule.Name?.String ?? assembly.ModuleName;
        var key = $"{assembly.Id}|metadata|{moduleKey}";
        if (_documentKeys.TryGetValue(key, out var existing))
        {
            ActivateDocument(existing);
            return existing;
        }

        SetBusy(true, string.Format(Localization.T("Reading metadata for {0}…"), moduleKey));
        try
        {
            var text = await Task.Run(() => Workspace.Metadata.FormatAssembly(assembly, targetModule));
            var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text));
            var doc = new CodeDocumentViewModel(
                assembly, null, 0, CodeDocumentKind.Metadata,
                $"{moduleKey}.metadata", "ModuleFile", highlighted, TimeSpan.Zero,
                toolTip: string.Format(Localization.T("Metadata overview — {0}"), assembly.GetModulePath(targetModule)));
            AddDocument(doc, key);
            ActivateDocument(doc);
            StatusMessage = string.Format(Localization.T("Metadata for {0} ({1})"), assembly.DisplayName, moduleKey);
            return doc;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    public Task<CodeDocumentViewModel> OpenModuleAsync(LoadedAssembly assembly, DecompilerLanguage language) =>
        OpenModuleAsync(assembly, null, language);

    public async Task<CodeDocumentViewModel> OpenModuleAsync(LoadedAssembly assembly, ModuleDef? module, DecompilerLanguage language)
    {
        var targetModule = module is not null && assembly.GetModuleIndex(module) >= 0 ? module : assembly.Module;
        var moduleKey = targetModule.Name?.String ?? assembly.ModuleName;
        var kind = language.ToDocumentKind();
        var key = $"{assembly.Id}|module|{moduleKey}|{kind}";
        if (_documentKeys.TryGetValue(key, out var existing))
        {
            ActivateDocument(existing);
            return existing;
        }

        SetBusy(true, string.Format(Localization.T("Decompiling {0}…"), moduleKey));
        try
        {
            var (result, highlighted) = await Task.Run(() =>
            {
                var r = Workspace.Decompiler.DecompileAssembly(assembly, targetModule, language);
                var h = HighlightedDocument.Create(r.Text, language.ToCodeLanguage());
                return (r, h);
            });
            var ext = language.ToFileExtension();
            var title = $"{moduleKey}.{ext}";
            var iconHint = language.ToIconHint();
            var doc = new CodeDocumentViewModel(
                assembly, null, 0, kind, title, iconHint, highlighted, result.Elapsed, result.Error,
                string.Format(Localization.T("Whole module — {0}"), assembly.GetModulePath(targetModule)));
            AddDocument(doc, key);
            ActivateDocument(doc);
            if (result.Error is not null)
            {
                Output.Add(string.Format(Localization.T("Decompile error in module {0}: {1}"), assembly.Name, result.Error), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Decompile error: {0}"), result.Error);
            }
            else
            {
                StatusMessage = string.Format(Localization.T("Decompiled whole module {0} in {1:0} ms"), assembly.Name, result.Elapsed.TotalMilliseconds);
            }
            return doc;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    private async Task<CodeDocumentViewModel> OpenResourceAsync(LoadedAssembly assembly, AssemblyTreeNode node, bool recordHistory, bool forceNewTab = false)
    {
        var resourceModule = assembly.GetModuleForNode(node);
        var key = $"{assembly.Id}|resource|{resourceModule?.Name}|{node.FullName}";
        if (forceNewTab)
            key += $"|newtab|{Guid.NewGuid():N}";
        if (_documentKeys.TryGetValue(key, out var existing))
        {
            ActivateDocument(existing);
            return existing;
        }

        var previous = CaptureNavigation();
        SetBusy(true, string.Format(Localization.T("Reading resource {0}…"), node.Name));
        try
        {
            var elementRef = node.MetadataObject as ResourceElementRef;
            var name = elementRef?.ResourceName ?? node.Name;
            var elementName = elementRef?.ElementName;
            var baml = _extensionHost.Get<IBamlDecompilerExtension>();
            ApplyBamlExtensionOptions(_settingsService.Current);
            var bamlOptions = BuildBamlDecompilationOptions();
            var disassembleBaml = bamlOptions.DisassembleBaml;
            var bamlConcrete = baml as DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension;
            var isBamlCandidate = elementRef is null || elementRef.IsBaml;
            string? detectedEntry = null;
            var isBamlResource = baml is not null && (bamlConcrete is not null
                ? bamlConcrete.IsBamlResourceInModule(assembly, resourceModule, name, out detectedEntry)
                : baml.IsBamlResource(assembly, name, out detectedEntry));
            if (isBamlCandidate && BamlAutoDecompileResources && baml is not null && isBamlResource)
            {
                try
                {
                    var targetEntry = elementName ?? detectedEntry;
                    var bamlResult = await Task.Run(() => bamlConcrete is not null
                        ? bamlConcrete.DecompileInModule(assembly, resourceModule, name, targetEntry, bamlOptions)
                        : baml.Decompile(assembly, name, targetEntry));
                    if (bamlResult.Success && !string.IsNullOrWhiteSpace(bamlResult.Xaml))
                    {
                        var xamlText = bamlResult.Xaml!;
                        var language = disassembleBaml ? CodeLanguage.Text : CodeLanguage.Xml;
                        var highlightedXaml = await Task.Run(() => HighlightedDocument.Create(xamlText, language));
                        var effectiveEntry = bamlResult.EntryName ?? targetEntry ?? name;
                        var xamlName = effectiveEntry.Replace('/', '.').Replace('\\', '.');
                        var outputExt = disassembleBaml ? ".baml" : ".xaml";
                        if (!xamlName.EndsWith(outputExt, StringComparison.OrdinalIgnoreCase))
                            xamlName += outputExt;
                        byte[]? rawBytes = null;
                        IReadOnlyList<BamlTooltipSpan>? tooltipSpans = null;
                        if (bamlConcrete is not null &&
                            bamlConcrete.TryGetBamlEntryBytesInModule(assembly, resourceModule, name, effectiveEntry, out var entryBytes, out _))
                        {
                            rawBytes = entryBytes;
                            tooltipSpans = await Task.Run(() =>
                                bamlConcrete.GetTooltipReferencesForModule(assembly, resourceModule, entryBytes, xamlText, disassembleBaml)
                                    .Select(r => new BamlTooltipSpan(r.Line, r.Column, r.Length, r.Kind, r.Text))
                                    .ToList());
                        }
                        var bamlDoc = new CodeDocumentViewModel(
                            assembly, node, 0, CodeDocumentKind.Baml, xamlName, "XMLFile", highlightedXaml,
                            TimeSpan.Zero, toolTip: string.Format(Localization.T("BAML decompiled to XAML — {0} / {1}"), assembly.Name, name) + (effectiveEntry is null ? "" : $" / {effectiveEntry}"))
                        {
                            BamlResourceName = name,
                            BamlEntryName = effectiveEntry,
                            BamlRawBytes = rawBytes,
                            BamlTypeName = bamlResult.TypeName,
                            BamlReferencedAssemblies = bamlResult.ReferencedAssemblies,
                            BamlDisassemble = disassembleBaml,
                            BamlTooltips = tooltipSpans,
                        };
                        AddDocument(bamlDoc, key);
                        if (recordHistory)
                            PushNavigation(previous, bamlDoc);
                        ActivateDocument(bamlDoc);
                        StatusMessage = disassembleBaml
                            ? string.Format(Localization.T("Disassembling BAML {0}"), effectiveEntry ?? name)
                            : string.Format(Localization.T("Decompiled BAML resource {0} to XAML ({1:N0} lines)"), name, highlightedXaml.Lines.Count);
                        if (bamlResult.Warnings is { Count: > 0 })
                            Output.Add(string.Format(Localization.T("BAML decompiler warnings for {0}: {1}"), name, string.Join("; ", bamlResult.Warnings.Take(5))), OutputLevel.Warning);
                        return bamlDoc;
                    }
                    if (bamlResult.Error is not null)
                        Output.Add(string.Format(Localization.T("BAML decompile failed for {0}, showing raw resource preview: {1}"), name, bamlResult.Error), OutputLevel.Warning);
                }
                catch (Exception ex)
                {
                    Output.Add(string.Format(Localization.T("BAML decompile threw for {0}, showing raw resource preview: {1}"), name, ex.Message), OutputLevel.Warning);
                }
            }
            string text;
            var previewImages = new List<Bitmap>();
            string previewSummary = string.Empty;
            CodeLanguage previewLanguage = CodeLanguage.Text;
            if (elementRef is not null)
            {
                BuildResourceElementPreview(elementRef, previewImages, out text, out previewSummary, out previewLanguage);
            }
            else
            {
                var resource = (resourceModule ?? assembly.Module).Resources.FirstOrDefault(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal));
                if (resource is EmbeddedResource embedded)
                {
                    byte[] bytes;
                    try { bytes = embedded.CreateReader().ToArray(); }
                    catch { bytes = Array.Empty<byte>(); }
                    if (ResourceOperations.IsImageResourceName(name) || SimpleImageCodec.IsRecognizedImage(bytes, out _))
                    {
                        var bitmap = TryCreateImagePreview(bytes);
                        if (bitmap is not null)
                        {
                            previewImages.Add(bitmap);
                            text = string.Format(Localization.T("// Resource: {0}\n// Type: {1}, {2} bytes\n// Format: image\n"), name, resource.ResourceType, bytes.Length);
                            previewSummary = string.Format(Localization.T("{0} — image, {1} bytes"), name, bytes.Length);
                            previewLanguage = CodeLanguage.Text;
                        }
                        else
                            text = await Task.Run(() => Workspace.Metadata.ReadResource(assembly, name, resourceModule)) ?? string.Format(Localization.T("// Resource not found: {0}"), name);
                    }
                    else if (!ResourceElementCodec.IsResourcesContainer(bytes) && TryDecodeTextResource(bytes, name, out var decodedText, out var isXml))
                    {
                        text = decodedText;
                        previewLanguage = isXml ? CodeLanguage.Xml : CodeLanguage.Text;
                        previewSummary = string.Format(Localization.T("{0} — text, {1} bytes"), name, bytes.Length);
                    }
                    else
                        text = await Task.Run(() => Workspace.Metadata.ReadResource(assembly, name, resourceModule)) ?? string.Format(Localization.T("// Resource not found: {0}"), name);
                }
                else
                    text = await Task.Run(() => Workspace.Metadata.ReadResource(assembly, name, resourceModule)) ?? string.Format(Localization.T("// Resource not found: {0}"), name);
            }
            var highlighted = await Task.Run(() => HighlightedDocument.Create(text, previewLanguage));
            var doc = new CodeDocumentViewModel(
                assembly, node, 0, CodeDocumentKind.Resource, node.Name == name ? name : name + " / " + node.Name, "TextFile", highlighted,
                TimeSpan.Zero, toolTip: string.Format(Localization.T("Resource — {0} / {1}"), assembly.Name, node.FullName))
            {
                ResourcePreviewImages = previewImages,
                ResourcePreviewSummary = previewSummary,
            };
            AddDocument(doc, key);
            if (recordHistory)
                PushNavigation(previous, doc);
            ActivateDocument(doc);
            StatusMessage = string.Format(Localization.T("Opened resource {0}"), node.FullName);
            return doc;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    private static void BuildResourceElementPreview(ResourceElementRef elementRef, List<Bitmap> images,
        out string text, out string summary, out CodeLanguage language)
    {
        var opt = elementRef.Options;
        language = CodeLanguage.Text;
        summary = string.Empty;
        var header = new System.Text.StringBuilder();
        header.AppendLine(string.Format(Localization.T("// Resource: {0}"), elementRef.ResourceName));
        header.AppendLine(string.Format(Localization.T("// Element: {0}"), elementRef.ElementName));
        header.AppendLine(string.Format(Localization.T("// Type: {0}"), opt.Type));
        if (opt.Type == ResourceElementType.String)
        {
            text = opt.StringValue ?? string.Empty;
            summary = string.Format(Localization.T("{0} — string, {1} chars"), elementRef.ElementName, (opt.StringValue?.Length ?? 0));
            return;
        }
        if (opt.Type is ResourceElementType.ByteArray or ResourceElementType.Stream)
        {
            var data = opt.Data ?? Array.Empty<byte>();
            if (ResourceOperations.IsImageResourceName(elementRef.ElementName) || SimpleImageCodec.IsRecognizedImage(data, out _))
            {
                var bitmap = TryCreateImagePreview(data);
                if (bitmap is not null)
                {
                    images.Add(bitmap);
                    header.AppendLine(string.Format(Localization.T("// Size: {0} bytes"), data.Length));
                    header.AppendLine(Localization.T("// Format: image"));
                    text = header.ToString();
                    summary = string.Format(Localization.T("{0} — image, {1} bytes"), elementRef.ElementName, data.Length);
                    return;
                }
            }
            if (TryDecodeTextResource(data, elementRef.ElementName, out var decodedText, out var isXml))
            {
                text = header.ToString() + decodedText;
                language = isXml ? CodeLanguage.Xml : CodeLanguage.Text;
                summary = string.Format(Localization.T("{0} — text, {1} bytes"), elementRef.ElementName, data.Length);
                return;
            }
            header.AppendLine(string.Format(Localization.T("// Size: {0} bytes"), data.Length));
            header.AppendLine(Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 4096))));
            if (data.Length > 4096)
                header.AppendLine(Localization.T("// ... (truncated)"));
            text = header.ToString();
            summary = string.Format(Localization.T("{0} — binary, {1} bytes"), elementRef.ElementName, data.Length);
            return;
        }
        if (opt.Type == ResourceElementType.SerializedType)
        {
            var data = opt.Data ?? Array.Empty<byte>();
            header.AppendLine(string.Format(Localization.T("// Serialized type: {0}"), opt.TypeName));
            header.AppendLine(string.Format(Localization.T("// Format: {0}"), opt.Format));
            header.AppendLine(string.Format(Localization.T("// Size: {0} bytes"), data.Length));
            if (ResourceOperations.IsImageListStreamerElement(opt))
            {
                if (ImageListStreamerCodec.TryParse(data, out var doc, out var parseError) && doc is not null)
                {
                    foreach (var frame in doc.Frames)
                    {
                        var bitmap = ResourceElementRowViewModel.CreateBitmapFromBgra(frame.Bgra, frame.Width, frame.Height);
                        if (bitmap is not null)
                            images.Add(bitmap);
                    }
                    header.AppendLine(string.Format(Localization.T("// ImageListStreamer: {0} image(s), {1}x{2}, {3}-bit"), doc.FrameCount, doc.ImageWidth, doc.ImageHeight, doc.ColorDepth));
                    summary = string.Format(Localization.T("{0} — ImageListStreamer, {1} image(s), {2}x{3}"), elementRef.ElementName, doc.FrameCount, doc.ImageWidth, doc.ImageHeight);
                    if (!string.IsNullOrEmpty(parseError))
                        header.AppendLine(string.Format(Localization.T("// Parse error: {0}"), parseError));
                    text = header.ToString();
                    return;
                }
                header.AppendLine("// " + ImageListStreamerSupport.ParseErrorReason);
            }
            else if (ResourceOperations.IsSerializedImageElement(opt))
            {
                if (SerializedImageUtilities.TryGetImageData(opt.TypeName, data, opt.Format, out var imageBytes, out var imageError) && imageBytes is not null)
                {
                    var bitmap = TryCreateImagePreview(imageBytes);
                    if (bitmap is not null)
                        images.Add(bitmap);
                    header.AppendLine(string.Format(Localization.T("// Deserialized image: {0} bytes"), imageBytes.Length));
                    summary = string.Format(Localization.T("{0} — serialized image, {1} bytes"), elementRef.ElementName, imageBytes.Length);
                    if (bitmap is null)
                        header.AppendLine(string.Format(Localization.T("// Image preview unavailable: {0}"), imageError ?? Localization.T("unsupported image stream")));
                    text = header.ToString();
                    return;
                }
                header.AppendLine(string.Format(Localization.T("// Serialized image parse error: {0}"), imageError ?? Localization.T("unsupported data")));
            }
            header.AppendLine(Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 4096))));
            if (data.Length > 4096)
                header.AppendLine(Localization.T("// ... (truncated)"));
            text = header.ToString();
            summary = elementRef.ElementName;
            return;
        }
        if (opt.Type == ResourceElementType.Null)
        {
            text = header.ToString() + Localization.T("// (null)\n");
            summary = string.Format(Localization.T("{0} — null"), elementRef.ElementName);
            return;
        }
        text = header.ToString() + ResourceElementCodec.FormatValueText(opt) + "\n";
        summary = string.Format(Localization.T("{0} — {1}"), elementRef.ElementName, opt.Type);
    }

    private static Bitmap? TryCreateImagePreview(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return null;
        try { return new Bitmap(new MemoryStream(bytes, writable: false)); }
        catch { return null; }
    }

    private static bool TryDecodeTextResource(byte[] data, string? name, out string text, out bool isXml)
    {
        text = string.Empty;
        isXml = false;
        if (data is null || data.Length == 0)
            return false;
        if (data.Length > 2 * 1024 * 1024)
            return false;
        int offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
            return false;
        for (int i = offset; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == 0)
                return false;
            if (b < 0x09 || (b > 0x0D && b < 0x20))
                return false;
        }
        try
        {
            var encoding = new System.Text.UTF8Encoding(false, true);
            text = encoding.GetString(data, offset, data.Length - offset);
        }
        catch
        {
            return false;
        }
        var trimmed = text.TrimStart();
        bool xmlExt = (name ?? string.Empty).EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
            (name ?? string.Empty).EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
            (name ?? string.Empty).EndsWith(".xsd", StringComparison.OrdinalIgnoreCase) ||
            (name ?? string.Empty).EndsWith(".config", StringComparison.OrdinalIgnoreCase);
        isXml = trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
            (xmlExt && trimmed.StartsWith("<", StringComparison.Ordinal));
        return true;
    }

    /// <summary>Re-decompiles an open BAML document as XAML or as a record disassembly.</summary>
    public async Task<bool> ToggleBamlDisassembleAsync(CodeDocumentViewModel? doc = null)
    {
        doc ??= ActiveDocument;
        if (doc is null || doc.Kind != CodeDocumentKind.Baml || doc.BamlRawBytes is null)
            return false;
        var baml = _extensionHost.Get<IBamlDecompilerExtension>();
        if (baml is null)
            return false;
        var options = BuildBamlDecompilationOptions();
        options.DisassembleBaml = !doc.BamlDisassemble;
        var documentModule = doc.Node?.Module ?? doc.Assembly.GetModuleForNode(doc.Node);
        try
        {
            var result = await Task.Run(() => baml is DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension concrete
                ? concrete.DecompileBytesForModule(doc.BamlRawBytes, doc.Assembly, documentModule, options)
                : baml.DecompileBytes(doc.BamlRawBytes, doc.Assembly));
            if (!result.Success || string.IsNullOrWhiteSpace(result.Xaml))
            {
                Output.Add(string.Format(Localization.T("BAML decompile failed: {0}"), result.Error ?? Localization.T("no output")), OutputLevel.Warning);
                return false;
            }
            var language = options.DisassembleBaml ? CodeLanguage.Text : CodeLanguage.Xml;
            var highlighted = await Task.Run(() => HighlightedDocument.Create(result.Xaml!, language));
            doc.BamlDisassemble = options.DisassembleBaml;
            doc.ReplaceDecompiledContent(highlighted, null);
            if (baml is DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension concrete)
            {
                var spans = await Task.Run(() =>
                    concrete.GetTooltipReferencesForModule(doc.Assembly, documentModule, doc.BamlRawBytes, result.Xaml, options.DisassembleBaml)
                        .Select(r => new BamlTooltipSpan(r.Line, r.Column, r.Length, r.Kind, r.Text))
                        .ToList());
                doc.BamlTooltips = spans;
            }
            StatusMessage = options.DisassembleBaml
                ? string.Format(Localization.T("Disassembling BAML {0}"), doc.BamlEntryName ?? doc.BamlResourceName)
                : string.Format(Localization.T("Decompiled BAML {0} to XAML"), doc.BamlEntryName ?? doc.BamlResourceName);
            return true;
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("BAML decompile failed: {0}"), ex.Message), OutputLevel.Warning);
            return false;
        }
    }

    private static string BuildEntityTitle(LoadedAssembly assembly, AssemblyTreeNode node, DecompilerLanguage language)
    {
        var ext = language.ToFileExtension();
        var metadata = node.MetadataObject;
        switch (node.Kind)
        {
            case AssemblyNodeKind.Type when metadata is dnlib.DotNet.TypeDef type:
                return $"{DisplayFormatter.FormatTypeDefName(type)}.{ext}";
            case AssemblyNodeKind.Method when metadata is dnlib.DotNet.MethodDef method:
            {
                var declaring = typeNameOf(method.DeclaringType);
                return $"{declaring}.{DisplayFormatter.FormatMethodSignature(method)}.{ext}";
            }
            default:
            {
                var declaring = metadata is dnlib.DotNet.IMemberDef member ? typeNameOf(member.DeclaringType) : "";
                return string.IsNullOrEmpty(declaring) ? $"{node.DisplayName}.{ext}" : $"{declaring}.{node.DisplayName}.{ext}";
            }
        }

        static string typeNameOf(dnlib.DotNet.TypeDef? type) => type is null ? "" : DisplayFormatter.FormatTypeDefName(type);
    }

    private void AddDocument(CodeDocumentViewModel doc, string key) => InsertDocument(doc, key, TabGroups.Count > 0 ? ActiveTabGroup.Documents.Count : 0, ActiveTabGroup);

    private void InsertDocument(CodeDocumentViewModel doc, string key, int index, TabGroupViewModel? group = null)
    {
        var targetGroup = group ?? ActiveTabGroup;
        doc.WordWrap = TextViewerWordWrap;
        _documentKeys[key] = doc;
        index = Math.Clamp(index, 0, targetGroup.Documents.Count);
        targetGroup.Documents.Insert(index, doc);
        doc.PropertyChanged += OnActiveDocumentPropertyChanged;
        OnDocumentOpenedForBookmarks(doc);
        NotifyDocumentCollectionChanged(targetGroup);
        RaiseCommandStates();
    }

    private void OnActiveDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not CodeDocumentViewModel doc)
            return;
        var group = FindTabGroupForDocument(doc);
        if (group is null || !ReferenceEquals(group.ActiveDocument, doc))
            return;
        group.RaiseStatusChanged();
        if (e.PropertyName is nameof(CodeDocumentViewModel.CaretLine) or nameof(CodeDocumentViewModel.CaretColumn))
        {
            if (ReferenceEquals(group, ActiveTabGroup))
                UpdateCaretText();
            // Edit/IL command enablement depends on the member at the caret in whole-type documents.
            EditMethodCSharpCommand?.RaiseCanExecuteChanged();
            EditClassCSharpCommand?.RaiseCanExecuteChanged();
            AddClassMembersCSharpCommand?.RaiseCanExecuteChanged();
            EditMethodVBCommand?.RaiseCanExecuteChanged();
            EditClassVBCommand?.RaiseCanExecuteChanged();
            AddClassMembersVBCommand?.RaiseCanExecuteChanged();
            EditIlInstructionsCommand?.RaiseCanExecuteChanged();
            ReplaceMethodBodyWithStubCommand?.RaiseCanExecuteChanged();
        }
        if (e.PropertyName is nameof(CodeDocumentViewModel.IsModified))
        {
            SaveAssemblyIlCommand?.RaiseCanExecuteChanged();
            SaveAllCommand?.RaiseCanExecuteChanged();
        }
    }

    public void ActivateDocument(CodeDocumentViewModel? doc)
    {
        if (doc is null)
        {
            ActivateDocumentInGroup(ActiveTabGroup, null, activateGroup: true, syncExplorer: false);
            return;
        }
        var group = FindTabGroupForDocument(doc);
        if (group is null)
            return;
        ActivateDocumentInGroup(group, doc, activateGroup: true, syncExplorer: true);
    }

    public void CloseDocument(CodeDocumentViewModel? doc) => CloseDocumentInternal(doc, removeEmptyGroup: true);

    /// <summary>Prompts through DocumentSaver before closing a document; Cancel or a failed save aborts the close.</summary>
    public async Task<bool> CloseDocumentWithPromptAsync(CodeDocumentViewModel? doc)
    {
        if (doc is null)
            return false;
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(new[] { doc }, Array.Empty<LoadedAssembly>()))
            return false;
        CloseDocumentInternal(doc, removeEmptyGroup: true);
        return true;
    }

    private void CloseDocumentInternal(CodeDocumentViewModel? doc, bool removeEmptyGroup)
    {
        if (doc is null)
            return;
        var group = FindTabGroupForDocument(doc);
        if (group is null)
            return;
        RemoveDocumentFromCollections(doc, addToClosed: true, activateNext: true);
        group.TabHistories.Remove(doc);
        if (removeEmptyGroup && group.Documents.Count == 0 && TabGroups.Count > 1)
            RemoveTabGroupCore(group);
        CloseAllDocumentsCommand?.RaiseCanExecuteChanged();
        CloseOtherDocumentsCommand?.RaiseCanExecuteChanged();
        CloseAllTabsCommand?.RaiseCanExecuteChanged();
        SaveAllCommand?.RaiseCanExecuteChanged();
        SaveCodeCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(ActiveDocument));
        OnPropertyChanged(nameof(IsWelcomeVisible));
        OnPropertyChanged(nameof(IsDocumentVisible));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        UpdateCaretText();
        RaiseCommandStates();
    }

    public async Task<bool> CloseOtherDocumentsAsync(CodeDocumentViewModel? keep)
    {
        var group = keep is not null ? FindTabGroupForDocument(keep) ?? ActiveTabGroup : ActiveTabGroup;
        var docs = group.Documents.Where(d => !ReferenceEquals(d, keep)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
            return false;
        foreach (var doc in docs)
            CloseDocument(doc);
        return true;
    }

    public void CloseOtherDocuments(CodeDocumentViewModel? keep)
    {
        var group = keep is not null ? FindTabGroupForDocument(keep) ?? ActiveTabGroup : ActiveTabGroup;
        var docs = group.Documents.Where(d => !ReferenceEquals(d, keep)).ToList();
        if (docs.Any(d => d.IsModified))
        {
            _ = CloseOtherDocumentsAsync(keep);
            return;
        }
        foreach (var doc in docs)
            CloseDocument(doc);
    }

    /// <summary>Prompts to save modified documents before closing all tabs (baseline DocumentSaver).</summary>
    public async Task<bool> CloseAllDocumentsAsync(IEnumerable<CodeDocumentViewModel>? scope = null)
    {
        var docs = (scope ?? AllDocuments).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
            return false;
        CloseAllDocumentsCore();
        return true;
    }

    public void CloseAllDocuments()
    {
        if (AllDocuments.Any(d => d.IsModified))
        {
            _ = CloseAllDocumentsAsync();
            return;
        }
        CloseAllDocumentsCore();
    }

    public void CloseAllDocumentsCore()
    {
        foreach (var group in TabGroups.ToList())
        {
            foreach (var doc in group.Documents.ToList())
            {
                doc.PropertyChanged -= OnActiveDocumentPropertyChanged;
                OnDocumentClosingForBookmarks(doc);
                doc.IsActive = false;
            }
            group.Documents.Clear();
            group.TabHistories.Clear();
            group.BackStack.Clear();
            group.ForwardStack.Clear();
            group.SetActiveDocumentCore(null);
            group.RaiseActiveDocumentChanged();
        }
        _documentKeys.Clear();
        while (TabGroups.Count > 1)
            TabGroups.RemoveAt(TabGroups.Count - 1);
        if (TabGroups.Count == 1)
        {
            var only = TabGroups[0];
            if (!ReferenceEquals(only, _activeTabGroup))
            {
                _activeTabGroup.IsActive = false;
                _activeTabGroup = only;
            }
            only.IsActive = true;
        }
        OnPropertyChanged(nameof(ActiveTabGroup));
        OnPropertyChanged(nameof(ActiveDocument));
        OnPropertyChanged(nameof(Documents));
        OnPropertyChanged(nameof(IsWelcomeVisible));
        OnPropertyChanged(nameof(IsDocumentVisible));
        OnPropertyChanged(nameof(ActiveDocumentInfo));
        OnPropertyChanged(nameof(StatusRightText));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        UpdateCaretText();
        NotifyTabGroupLayoutChanged();
        RaiseCommandStates();
    }

    public bool ReopenLastClosedDocument()
    {
        if (_closedDocuments.Count == 0)
            return false;
        var doc = _closedDocuments.Pop();
        if (IsDocumentOpen(doc))
            return ReopenLastClosedDocument();
        // Re-decompile from the entity so the tab uses fresh content, or reinsert documents without entities.
        if (doc.Node is not null && doc.CanSwitchLanguage && doc.Language is { } lang)
        {
            _ = OpenEntityAsync(doc.Assembly, doc.Node, lang);
            return true;
        }
        _ = ReopenDocumentFromSourceAsync(doc);
        return true;
    }

    private async Task ReopenDocumentFromSourceAsync(CodeDocumentViewModel doc)
    {
        if (doc.Kind == CodeDocumentKind.Metadata)
            await OpenMetadataAsync(doc.Assembly);
        else if (doc.Kind == CodeDocumentKind.Resource && doc.Node is not null)
            await OpenResourceAsync(doc.Assembly, doc.Node, true);
        else if (doc.EntityToken == 0 && doc.CanSwitchLanguage && doc.Language is { } lang)
            await OpenModuleAsync(doc.Assembly, lang);
    }

    private void UpdateWindowTitle()
    {
        var suffix = "";
        if (ActiveDocument is not null)
            suffix = $" — {ActiveDocument.Title}";
        else if (CurrentAssembly is { } assembly)
            suffix = $" — {assembly.FileName}";
        WindowTitle = $"dnSpy Next{suffix}";
    }

    private void UpdateDocumentInfo()
    {
        ActiveDocumentInfo = ActiveDocument is null
            ? ""
            : $"{ActiveDocument.Assembly.FileName}  ›  {ActiveDocument.Breadcrumb}";
    }

    private void UpdateCaretText()
    {
        CaretText = ActiveDocument is null
            ? ""
            : string.Format(Localization.T("Ln {0}, Col {1}"), ActiveDocument.CaretLine, ActiveDocument.CaretColumn);
    }

    // ---------------------------------------------------------------------
    // Language switching
    // ---------------------------------------------------------------------

    private bool CanSwitchActiveLanguage(DecompilerLanguage language) =>
        ActiveDocument is { CanSwitchLanguage: true } doc && doc.Language != language;

    public async Task SwitchLanguageAsync(DecompilerLanguage language)
    {
        var doc = ActiveDocument;
        if (doc is null)
        {
            SetSelectedLanguageSilently(language);
            return;
        }
        SetSelectedLanguageSilently(language);
        if (!doc.CanSwitchLanguage || doc.Language == language)
            return;

        var index = Documents.IndexOf(doc);
        var savedCaretLine = doc.CaretLine;
        var savedCaretColumn = doc.CaretColumn;
        var savedScroll = doc.ScrollOffset;
        var savedRevealToken = doc.RevealToken;
        var savedHistory = (_backStack.ToList(), _forwardStack.ToList());
        if (doc.Node is not null)
        {
            CloseDocumentInternal(doc, removeEmptyGroup: false);
            var reopened = await OpenEntityAsync(doc.Assembly, doc.Node, language, recordHistory: false, forceNewTab: true, revealTokenOverride: savedRevealToken);
            if (reopened is not null)
            {
                reopened.CaretLine = savedCaretLine;
                reopened.CaretColumn = savedCaretColumn;
                reopened.ScrollOffset = savedScroll;
                reopened.RevealToken = savedRevealToken;
                _tabHistories[reopened] = savedHistory;
                if (index >= 0 && Documents.Count > 0)
                    Documents.Move(Documents.IndexOf(reopened), Math.Min(index, Documents.Count - 1));
                if (savedRevealToken != 0)
                    ApplyMemberReveal(reopened, doc.Assembly, language, savedRevealToken);
                ActivateDocument(reopened);
            }
        }
        else if (doc.EntityToken == 0 && doc.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed)
        {
            CloseDocumentInternal(doc, removeEmptyGroup: false);
            var opened = await OpenModuleAsync(doc.Assembly, language);
            if (index >= 0 && index < Documents.Count)
                Documents.Move(Documents.IndexOf(opened), Math.Min(index, Documents.Count - 1));
        }
    }

    private void SetSelectedLanguageSilently(DecompilerLanguage language)
    {
        var index = language.ToLanguageIndex();
        if (_selectedLanguageIndex == index)
            return;
        _suppressLanguageChange = true;
        SelectedLanguageIndex = index;
        _suppressLanguageChange = false;
        // Keep the explorer's compiler-generated/IL filter in sync with the active document language.
        if (Workspace.Assemblies.Count > 0 && AssemblyTreeSettings.Current.IsIL != (SelectedLanguage == DecompilerLanguage.IL))
            UpdateAssemblyTreeOptions(refresh: true);
    }

    // ---------------------------------------------------------------------
    // History
    // ---------------------------------------------------------------------

    private NavigationEntry? CaptureNavigation()
    {
        var doc = ActiveDocument;
        if (doc is null)
            return null;
        NavigationEntry Entry(LoadedAssembly assembly, AssemblyTreeNode node, DecompilerLanguage language, int reveal, CodeDocumentKind kind, int entity) =>
            new(assembly, node, language, reveal, kind, entity, doc.CaretLine, doc.CaretColumn, doc.ScrollOffset);
        if (doc.Node is not null && doc.CanSwitchLanguage && doc.Language is { } lang)
            return Entry(doc.Assembly, doc.Node, lang, doc.RevealToken, doc.Kind, doc.EntityToken);
        if (doc.Node is not null && doc.Kind is CodeDocumentKind.Resource or CodeDocumentKind.Baml)
            return Entry(doc.Assembly, doc.Node, DecompilerLanguage.CSharp, 0, doc.Kind, doc.EntityToken);
        if (doc.Kind == CodeDocumentKind.Metadata)
            return Entry(doc.Assembly, doc.Assembly.Tree, SelectedLanguage, 0, doc.Kind, 0);
        if (doc.Kind == CodeDocumentKind.Hex)
            return Entry(doc.Assembly, doc.Assembly.Tree, SelectedLanguage, 0, doc.Kind, 0);
        if (doc.Node is null && doc.EntityToken == 0 && !doc.IsEditableIl &&
            doc.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic &&
            doc.Language is { } moduleLang)
            return Entry(doc.Assembly, doc.Assembly.Tree, moduleLang, 0, doc.Kind, 0);
        return null;
    }

    private async Task NavigateToEntryAsync(NavigationEntry entry)
    {
        switch (entry.DocumentKind)
        {
            case CodeDocumentKind.Metadata:
                await OpenMetadataAsync(entry.Assembly);
                break;
            case CodeDocumentKind.Hex:
                await OpenHexAsync(entry.Assembly, recordHistory: false);
                break;
            case CodeDocumentKind.Resource:
            case CodeDocumentKind.Baml:
                if (entry.Node is not null)
                {
                    if (entry.Node.Kind == AssemblyNodeKind.Resource)
                        await OpenResourceAsync(entry.Assembly, entry.Node, recordHistory: false);
                    else if (entry.Node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Namespace or AssemblyNodeKind.Folder)
                        await OpenSummaryAsync(entry.Assembly, entry.Node, recordHistory: false);
                }
                break;
            default:
                if (entry.EntityToken == 0 && entry.Node.Kind == AssemblyNodeKind.Assembly)
                {
                    await OpenModuleAsync(entry.Assembly, entry.Language);
                    break;
                }
                await OpenEntityAsync(entry.Assembly, entry.Node, entry.Language, recordHistory: false, revealTokenOverride: entry.RevealToken);
                break;
        }
        if (ActiveDocument is { } doc && (entry.CaretLine > 1 || entry.CaretColumn > 1 || entry.ScrollOffset > 0))
        {
            int line = Math.Clamp(entry.CaretLine, 1, Math.Max(1, doc.LineCount));
            doc.CaretLine = line;
            doc.CaretColumn = Math.Max(1, entry.CaretColumn);
            doc.ScrollOffset = Math.Max(0, entry.ScrollOffset);
            doc.RequestCaretMove(line, doc.CaretColumn);
        }
    }

    private void SeedHistoryForNewDocument(
        CodeDocumentViewModel doc,
        NavigationEntry? previous,
        bool recordHistory,
        CodeDocumentViewModel? replacedActive,
        bool isLatestRequest)
    {
        List<NavigationEntry> back;
        List<NavigationEntry> forward;
        if (replacedActive is not null && _tabHistories.TryGetValue(replacedActive, out var inherited))
        {
            back = inherited.Back.ToList();
            forward = inherited.Forward.ToList();
        }
        else
        {
            back = _backStack.ToList();
            forward = _forwardStack.ToList();
        }
        if (recordHistory && previous is not null)
        {
            bool same = doc.Node is not null && doc.Language is { } lang &&
                        ReferenceEquals(previous.Assembly, doc.Assembly) &&
                        previous.Node.Token == doc.Node.Token &&
                        previous.Language == lang &&
                        previous.RevealToken == doc.RevealToken;
            if (!same)
            {
                back.Add(previous);
                forward.Clear();
                if (back.Count > 100)
                    back.RemoveAt(0);
            }
        }
        _tabHistories[doc] = (back, forward);
        if (replacedActive is not null)
            _tabHistories.Remove(replacedActive);
    }

    private void PushNavigation(NavigationEntry? previous, CodeDocumentViewModel? currentDoc)
    {
        if (previous is null)
            return;
        if (currentDoc?.Node is not null && currentDoc.Language is { } lang &&
            ReferenceEquals(previous.Assembly, currentDoc.Assembly) && previous.Node.Token == currentDoc.Node.Token &&
            previous.Language == lang && previous.RevealToken == currentDoc.RevealToken)
            return;
        _backStack.Add(previous);
        _forwardStack.Clear();
        if (_backStack.Count > 100)
            _backStack.RemoveAt(0);
        RaiseCommandStates();
    }

    private void GoBack()
    {
        if (_backStack.Count == 0)
            return;
        var current = CaptureNavigation();
        if (current is not null)
            _forwardStack.Add(current);
        var entry = _backStack[^1];
        _backStack.RemoveAt(_backStack.Count - 1);
        _ = NavigateToEntryAsync(entry);
        RaiseCommandStates();
    }

    private void GoForward()
    {
        if (_forwardStack.Count == 0)
            return;
        var current = CaptureNavigation();
        if (current is not null)
            _backStack.Add(current);
        var entry = _forwardStack[^1];
        _forwardStack.RemoveAt(_forwardStack.Count - 1);
        _ = NavigateToEntryAsync(entry);
        RaiseCommandStates();
    }

    // ---------------------------------------------------------------------
    // Metadata / module helpers
    // ---------------------------------------------------------------------

    private async Task OpenMetadataForSelectionAsync()
    {
        var assembly = (ActiveDocument?.EntityToken != 0 ? ActiveDocument?.Assembly : null) ?? CurrentAssembly;
        if (assembly is not null)
            await OpenMetadataAsync(assembly);
    }

    private async Task OpenModuleForSelectionAsync(DecompilerLanguage language)
    {
        if (CurrentAssembly is { } assembly)
            await OpenModuleAsync(assembly, language);
    }

    // ---------------------------------------------------------------------
    // Search
    // ---------------------------------------------------------------------

    public void RequestSearchFocus()
    {
        ShowBottomDock(BottomDockTab.Search);
        SearchFocusRequested?.Invoke(this, EventArgs.Empty);
        if (!string.IsNullOrWhiteSpace(Search.Query) && !Search.IsSearching)
            _ = RunSearchAsync();
    }

    public async Task RunSearchAsync(bool activatePanel = true)
    {
        var query = Search.Query.Trim();
        if (query.Length == 0)
            return;
        await _searchGate.WaitAsync();
        try
        {
        int searchGeneration = BeginSearchGeneration();
        Search.SetSearching();
        if (activatePanel)
            ShowBottomDock(BottomDockTab.Search);
        StatusMessage = string.Format(Localization.T("Searching for \"{0}\"…"), query);

        LoadedAssembly? scopeAssembly = null;
        IReadOnlyList<LoadedAssembly>? scopeAssemblies = null;
        int typeScopeToken = 0;
        LoadedAssembly? typeScopeAssembly = null;

        switch (Search.SelectedScope)
        {
            case SearchScope.CurrentAssembly:
            {
                scopeAssembly = ResolveSelectedSearchAssembly();
                if (scopeAssembly is null)
                {
                    var message = Localization.T("No current/selected assembly for scoped search.");
                    Search.SetError(message);
                    StatusMessage = message;
                    return;
                }
                scopeAssemblies = new[] { scopeAssembly };
                break;
            }
            case SearchScope.SameFolder:
            {
                scopeAssembly = ResolveSelectedSearchAssembly();
                if (scopeAssembly is null)
                {
                    var message = Localization.T("No current/selected assembly for same-folder search.");
                    Search.SetError(message);
                    StatusMessage = message;
                    return;
                }
                var directory = scopeAssembly.Directory;
                scopeAssemblies = Workspace.Assemblies
                    .Where(a => string.Equals(a.Directory, directory, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                break;
            }
            case SearchScope.SelectedType:
            {
                var typeNode = FindSelectedTypeNode();
                if (typeNode is null)
                {
                    var message = Localization.T("No selected type for scoped search.");
                    Search.SetError(message);
                    StatusMessage = message;
                    return;
                }
                typeScopeToken = typeNode.Token;
                typeScopeAssembly = typeNode.Assembly;
                scopeAssembly = typeNode.Assembly;
                scopeAssemblies = new[] { typeNode.Assembly };
                break;
            }
        }

        Func<LoadedAssembly, string, string?, byte[], CancellationToken, string?>? resourceDecompiler = null;
        var bamlExtension = _extensionHost.Get<IBamlDecompilerExtension>();
        if (bamlExtension is not null)
        {
            ApplyBamlExtensionOptions(_settingsService.Current);
            var bamlOptions = BuildBamlDecompilationOptions();
            resourceDecompiler = (assembly, resourceName, elementName, data, ct) =>
            {
                try
                {
                    var result = bamlExtension is DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension concrete
                        ? concrete.DecompileBytes(data, assembly, bamlOptions, ct)
                        : bamlExtension.DecompileBytes(data, assembly, ct);
                    return result.Success ? result.Xaml : null;
                }
                catch (OperationCanceledException) { throw; }
                catch { return null; }
            };
        }
        var options = new AdvancedSearchOptions
        {
            Query = query,
            Target = Search.SelectedTarget,
            MatchCase = Search.MatchCase,
            UseRegex = Search.UseRegex,
            WholeWord = Search.WholeWord,
            MatchAnyTerm = Search.MatchAnyTerm,
            DecompileResources = Search.DecompileResources,
            SearchFrameworkAssemblies = Search.SearchFrameworkAssemblies,
            SearchCompilerGeneratedMembers = Search.SearchCompilerGeneratedMembers,
            MaxResults = Search.MaxResults > 0 ? Search.MaxResults : SearchPanelViewModel.DefaultMaxResults,
            Assembly = scopeAssembly,
            Assemblies = scopeAssemblies,
            TypeScopeToken = typeScopeToken,
            TypeScopeAssembly = typeScopeAssembly,
            ResourceDecompiler = resourceDecompiler,
        };
        try
        {
            var response = await Task.Run(() => CoreExtensionFallbacks.Search.SearchAdvanced(Workspace, options));
            if (!IsSearchGenerationCurrent(searchGeneration))
                return;
            Search.SetResults(response, options.Target);
            var message = response.Error is not null
                ? string.Format(Localization.T("Search \"{0}\": error — {1}"), query, response.Error)
                : response.Truncated
                    ? string.Format(Localization.T("Search \"{0}\": limit reached ({1:N0} matches shown) in {2:0} ms"), query, response.Limit, response.Elapsed.TotalMilliseconds)
                    : string.Format(Localization.T("Search \"{0}\": {1} result(s) in {2:0} ms"), query, response.TotalCount, response.Elapsed.TotalMilliseconds);
            Output.Add(message, response.Error is not null ? OutputLevel.Error : response.Truncated ? OutputLevel.Warning : OutputLevel.Info);
            StatusMessage = message;
        }
        catch (Exception ex)
        {
            if (!IsSearchGenerationCurrent(searchGeneration))
                return;
            Search.SetError(string.Format(Localization.T("Search failed: {0}"), ex.Message));
            Output.Add(string.Format(Localization.T("Search failed: {0}"), ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Search failed: {0}"), ex.Message);
        }
        }
        finally
        {
            _searchGate.Release();
        }
    }

    private LoadedAssembly? ResolveSelectedSearchAssembly()
    {
        if (Explorer.SelectedNode is { IsPlaceholder: false } selected)
            return selected.Node.Assembly;
        return CurrentAssembly;
    }

    private AssemblyTreeNode? FindSelectedTypeNode()
    {
        AssemblyTreeNode? start = Explorer.SelectedNode is { IsPlaceholder: false } selected ? selected.Node : null;
        start ??= ActiveDocument?.Node;
        if (start is null && ActiveDocument is { EntityToken: not 0 } doc)
            start = AssemblyTreeLookup.FindNodeByToken(doc.Assembly, doc.EntityToken);
        for (var node = start; node is not null; node = node.Parent)
        {
            if (node.Kind == AssemblyNodeKind.Type || node.MetadataObject is TypeDef)
                return node;
        }
        return null;
    }

    public async Task OpenSearchResultAsync(SearchResultItemViewModel item, bool newTab = false)
    {
        var hit = item.Hit;
        switch (hit.Kind)
        {
            case AdvancedSearchResultKind.Resource:
            {
                var resourceNode = hit.Assembly.EnumerateAllNodes().FirstOrDefault(n =>
                    n.Kind == AssemblyNodeKind.Resource &&
                    (string.Equals(n.Name, hit.ResourceName ?? hit.Title, StringComparison.Ordinal) ||
                     string.Equals(n.FullName, hit.ResourceName ?? hit.Title, StringComparison.Ordinal)));
                if (resourceNode is null)
                {
                    Output.Add(string.Format(Localization.T("Search result resource '{0}' no longer exists."), (hit.ResourceName ?? hit.Title)), OutputLevel.Warning);
                    return;
                }
                try
                {
                    var doc = await OpenResourceAsync(hit.Assembly, resourceNode, recordHistory: true, forceNewTab: newTab);
                    if (doc is not null && !string.IsNullOrWhiteSpace(hit.FindText))
                        doc.OpenFind(hit.FindText);
                }
                catch (Exception ex)
                {
                    Output.Add(string.Format(Localization.T("Could not open resource '{0}': {1}"), hit.ResourceName ?? hit.Title, ex.Message), OutputLevel.Error);
                }
                return;
            }
            case AdvancedSearchResultKind.Assembly:
            case AdvancedSearchResultKind.Module:
                await OpenModuleAsync(hit.Assembly, SelectedLanguage);
                return;
            case AdvancedSearchResultKind.Namespace:
                StatusMessage = string.Format(Localization.T("Namespace {0}"), hit.Title);
                return;
            case AdvancedSearchResultKind.AssemblyReference:
            case AdvancedSearchResultKind.ModuleReference:
                StatusMessage = string.Format(Localization.T("{0}: {1}"), hit.KindLabel, hit.Title);
                return;
        }

        var node = hit.Token != 0 ? AssemblyTreeLookup.FindNodeByToken(hit.Assembly, hit.Token) : null;
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Search result target 0x{0:X8} no longer exists."), hit.Token), OutputLevel.Warning);
            return;
        }

        if (hit.Kind is AdvancedSearchResultKind.String or AdvancedSearchResultKind.Literal)
        {
            var language = hit.Kind == AdvancedSearchResultKind.String ? DecompilerLanguage.IL : SelectedLanguage;
            var doc = await OpenEntityAsync(hit.Assembly, node, language, forceNewTab: newTab);
            if (doc is not null && !string.IsNullOrWhiteSpace(hit.FindText))
                doc.OpenFind(hit.FindText);
            return;
        }
        if (hit.Kind is AdvancedSearchResultKind.Parameter or AdvancedSearchResultKind.Local)
        {
            var doc = await OpenEntityAsync(hit.Assembly, node, SelectedLanguage, forceNewTab: newTab);
            if (doc is not null && !string.IsNullOrWhiteSpace(hit.FindText))
                doc.OpenFind(hit.FindText);
            return;
        }
        await OpenEntityAsync(hit.Assembly, node, SelectedLanguage, forceNewTab: newTab);
    }

    public async Task CopySearchResultTextAsync(SearchResultItemViewModel item, string text)
    {
        await CopyTextToClipboardAsync(text);
        StatusMessage = string.Format(Localization.T("Copied: {0}"), text);
    }

    public async Task CopySearchResultFullNameAsync(SearchResultItemViewModel item)
    {
        var hit = item.Hit;
        var node = hit.Token != 0 ? AssemblyTreeLookup.FindNodeByToken(hit.Assembly, hit.Token) : null;
        var text = node?.FullName ?? node?.Detail ?? hit.Title;
        await CopyTextToClipboardAsync(text);
        StatusMessage = string.Format(Localization.T("Copied full name: {0}"), text);
    }

    public Task SearchMsdnForSearchResultAsync(SearchResultItemViewModel item)
    {
        var query = item.Hit.Kind is AdvancedSearchResultKind.Method or AdvancedSearchResultKind.Type
            ? item.Hit.Title
            : $"{item.Hit.Title} {item.Hit.Subtitle}";
        var url = "https://learn.microsoft.com/search/?terms=" + Uri.EscapeDataString(query);
        if (OpenUrlRequested is not null)
            OpenUrlRequested.Invoke(this, url);
        else
            StatusMessage = url;
        return Task.CompletedTask;
    }

    public async Task AnalyzeSearchResultAsync(SearchResultItemViewModel item)
    {
        var hit = item.Hit;
        if (hit.Token == 0)
            return;
        var node = AssemblyTreeLookup.FindNodeByToken(hit.Assembly, hit.Token);
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Search result target 0x{0:X8} was not found in {1}."), hit.Token, hit.Assembly.Name), OutputLevel.Warning);
            return;
        }
        await AnalyzeNodeAsync(node);
    }

    // ---------------------------------------------------------------------
    // Analysis
    // ---------------------------------------------------------------------

    private async Task AnalyzeSelectionAsync()
    {
        if (SelectedBottomTab == BottomDockTab.Analyzer && Analyzer.SelectedItem is { } selectedAnalyzerItem)
        {
            await AnalyzeAnalysisItemAsync(selectedAnalyzerItem);
            return;
        }
        if (SelectedBottomTab == BottomDockTab.Search && Search.SelectedItem is { } selectedSearchItem)
        {
            await AnalyzeSearchResultAsync(selectedSearchItem);
            return;
        }
        var selectedNodes = Explorer.SelectedNodes
            .Where(v => v is not null && !v.IsPlaceholder)
            .Select(v => v.Node)
            .Where(n => n is not null)
            .Distinct()
            .ToList();
        if (selectedNodes.Count > 1)
        {
            await AnalyzeNodesAsync(selectedNodes);
            return;
        }
        var node = AnalyzeTargetNode;
        if (node is not null)
            await AnalyzeNodeAsync(node);
    }

    public async Task AnalyzeNodeAsync(AssemblyTreeNode node)
    {
        _analysisCts?.Cancel();
        _analysisCts = new CancellationTokenSource();
        var ct = _analysisCts.Token;
        ShowBottomDock(BottomDockTab.Analyzer);
        Analyzer.SetAnalyzing(node.FullName ?? node.DisplayName);
        StatusMessage = string.Format(Localization.T("Analyzing {0}…"), node.DisplayName);
        try
        {
            var report = await Task.Run(() => AnalyzeReport(node, ct), ct);
            if (ct.IsCancellationRequested)
                return;
            Analyzer.AddReport(report, BuildAnalysisKey(node), node);
            var message = string.Format(Localization.T("Analyzed {0}: {1}"), report.TargetTitle, report.Summary);
            Output.Add(message, OutputLevel.Info);
            StatusMessage = report.Summary;
        }
        catch (OperationCanceledException)
        {
            // A newer analysis replaced this one.
        }
        catch (Exception ex)
        {
            Analyzer.SetError(string.Format(Localization.T("Analysis failed: {0}"), ex.Message));
            Output.Add(string.Format(Localization.T("Analysis failed for {0}: {1}"), node.DisplayName, ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Analysis failed: {0}"), ex.Message);
        }
    }

    private static string BuildAnalysisKey(AssemblyTreeNode node)
    {
        var token = node.Token;
        if (token != 0)
            return $"{node.Assembly.Id}|{node.Kind}|0x{token:X8}";
        return $"{node.Assembly.Id}|{node.Kind}|{node.FullName ?? node.DisplayName}";
    }

    public async Task AnalyzeAnalysisItemAsync(AnalysisItemViewModel itemVm)
    {
        var item = itemVm.Item;
        if (!item.IsLocal || item.Token == 0)
            return;
        var node = AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token);
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Analysis target 0x{0:X8} was not found in {1}."), item.Token, item.Assembly.Name), OutputLevel.Warning);
            return;
        }
        await AnalyzeNodeAsync(node);
    }

    public async Task CopyAnalysisItemAsTextAsync(AnalysisItemViewModel? itemVm)
    {
        if (itemVm is not null && !ReferenceEquals(Analyzer.SelectedItem, itemVm))
            Analyzer.SelectItem(itemVm);
        var text = Analyzer.BuildCopyText();
        if (string.IsNullOrEmpty(text))
            return;
        await CopyTextToClipboardAsync(text);
        StatusMessage = Localization.T("Copied analyzer result(s) as tab-indented text.");
    }

    public async Task OpenAnalysisItemAsync(AnalysisItem item, bool newTab = false)
    {
        if (!item.IsLocal || item.Token == 0)
            return;
        var node = AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token);
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Analysis target 0x{0:X8} was not found in {1}."), item.Token, item.Assembly.Name), OutputLevel.Warning);
            return;
        }
        if (node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field)
            await OpenEntityAsync(item.Assembly, node, SelectedLanguage, forceNewTab: newTab);
    }

    public async Task CopyAnalysisItemTokenAsync(AnalysisItemViewModel? itemVm)
    {
        var item = itemVm?.Item;
        if (item is null || item.Token == 0)
            return;
        if (!ReferenceEquals(Analyzer.SelectedItem, itemVm))
            Analyzer.SelectItem(itemVm);
        var text = $"0x{item.Token:X8}";
        await CopyTextToClipboardAsync(text);
        StatusMessage = string.Format(Localization.T("Copied MD token {0}."), text);
    }

    public async Task CopyAnalysisItemFullNameAsync(AnalysisItemViewModel? itemVm)
    {
        var item = itemVm?.Item;
        if (item is null)
            return;
        if (!ReferenceEquals(Analyzer.SelectedItem, itemVm))
            Analyzer.SelectItem(itemVm);
        var node = item.Token != 0 ? AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token) : null;
        var text = node?.FullName ?? node?.DisplayName ?? BuildAnalysisFullName(item);
        if (string.IsNullOrWhiteSpace(text))
            return;
        await CopyTextToClipboardAsync(text!);
        StatusMessage = string.Format(Localization.T("Copied full name: {0}"), text);
    }

    public Task SearchMsdnForAnalysisItemAsync(AnalysisItemViewModel? itemVm)
    {
        var item = itemVm?.Item;
        if (item is null)
            return Task.CompletedTask;
        if (!ReferenceEquals(Analyzer.SelectedItem, itemVm))
            Analyzer.SelectItem(itemVm);
        var node = item.Token != 0 ? AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token) : null;
        var query = node?.FullName ?? node?.DisplayName ?? BuildAnalysisFullName(item) ?? item.Title;
        return OpenAnalysisMsdnAsync(query, item.Subtitle);
    }

    public async Task CopyAnalysisRootTokenAsync(AnalysisRootViewModel root)
    {
        if (root.Token == 0)
            return;
        var text = $"0x{root.Token:X8}";
        await CopyTextToClipboardAsync(text);
        StatusMessage = string.Format(Localization.T("Copied MD token {0}."), text);
    }

    public async Task CopyAnalysisRootFullNameAsync(AnalysisRootViewModel root)
    {
        var node = ResolveAnalysisRootNode(root);
        var text = node?.FullName ?? node?.DisplayName ?? root.TargetTitle;
        if (string.IsNullOrWhiteSpace(text))
            return;
        await CopyTextToClipboardAsync(text!);
        StatusMessage = string.Format(Localization.T("Copied full name: {0}"), text);
    }

    public Task SearchMsdnForAnalysisRootAsync(AnalysisRootViewModel root)
    {
        var node = ResolveAnalysisRootNode(root);
        var query = node?.FullName ?? node?.DisplayName ?? root.TargetTitle;
        return OpenAnalysisMsdnAsync(query, root.Summary);
    }

    private AssemblyTreeNode? ResolveAnalysisRootNode(AnalysisRootViewModel root)
    {
        if (root is null || string.IsNullOrEmpty(root.AssemblyId) || root.Token == 0)
            return null;
        var assembly = Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Id, root.AssemblyId, StringComparison.Ordinal));
        return assembly is null ? null : AssemblyTreeLookup.FindNodeByToken(assembly, root.Token);
    }

    private static string BuildAnalysisFullName(AnalysisItem item)
    {
        var title = (item.Title ?? "").Trim();
        var subtitle = (item.Subtitle ?? "").Trim();
        return string.IsNullOrWhiteSpace(subtitle) ? title : title + " " + subtitle;
    }

    private Task OpenAnalysisMsdnAsync(string? query, string? secondary = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Task.CompletedTask;
        var text = string.IsNullOrWhiteSpace(secondary) ? query! : $"{query} {secondary}";
        var url = "https://learn.microsoft.com/search/?q=" + Uri.EscapeDataString(text);
        if (OpenUrlRequested is not null)
            OpenUrlRequested.Invoke(this, url);
        else
            StatusMessage = url;
        return Task.CompletedTask;
    }

    public async Task CopyTextToClipboardAsync(string text)
    {
        if (ClipboardWriter is not null)
            await ClipboardWriter(text);
    }

    // ---------------------------------------------------------------------
    // Export / reload
    // ---------------------------------------------------------------------

    public async Task ExportWithDialogAsync()
    {
        var assembly = CurrentAssembly;
        if (assembly is null)
            return;
        if (ExportToProjectDialogRequested is not null)
        {
            ExportToProjectDialogRequested.Invoke(this, EventArgs.Empty);
            return;
        }
        var folder = await _dialogs.PickFolderAsync(Localization.T("Select a folder for the decompiled project"));
        if (string.IsNullOrWhiteSpace(folder))
            return;
        var target = GetUniqueExportDirectory(folder, assembly.Name + "-decompiled");
        await ExportAssemblyAsync(assembly, Explorer.SelectedNode?.Node.Module, target);
    }

    /// <summary>Creates the Export to Project view model wired to workspace decompiler preferences and persisted settings.</summary>
    public ExportToProjectViewModel CreateExportToProjectViewModel(LoadedAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var settings = _settingsService.Current;
        var initialLanguage = SelectedLanguage == DecompilerLanguage.VisualBasic
            ? ProjectExportLanguage.VisualBasic
            : ProjectExportLanguage.CSharp;
        var vm = new ExportToProjectViewModel(
            new[] { assembly },
            _dialogs,
            BamlDecompiler,
            initialProjectVersion: AppSettings.ParseExportToProjectVersion(settings.ExportToProjectVersion),
            preferences: Workspace.Decompiler.Preferences,
            numberOfThreads: Math.Max(1, Environment.ProcessorCount),
            initialLanguage: initialLanguage);
        vm.ExportCompleted += (_, _) => PersistExportToProjectSettings(vm.ProjectVersion);
        return vm;
    }

    /// <summary>Persists the Export to Project project version (baseline ExportToProjectSettings).</summary>
    public void PersistExportToProjectSettings(ProjectVersion projectVersion)
    {
        _settingsService.Current.ExportToProjectVersion = projectVersion.ToString();
        try
        {
            _settingsService.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Output.Add($"Could not save export settings: {ex.Message}", OutputLevel.Warning, "Export");
        }
    }

    private static string GetUniqueExportDirectory(string parent, string baseName)
    {
        var candidate = Path.Combine(parent, baseName);
        var suffix = 2;
        while (Directory.Exists(candidate) && Directory.EnumerateFileSystemEntries(candidate).Any())
        {
            candidate = Path.Combine(parent, $"{baseName}-{suffix}");
            suffix++;
        }
        return candidate;
    }

    public async Task<bool> ExportToDirectoryAsync(string? directory, bool includeResources = true)
    {
        if (string.IsNullOrWhiteSpace(directory) || CurrentAssembly is null)
            return false;
        return await ExportAssemblyAsync(CurrentAssembly, Explorer.SelectedNode?.Node.Module, Path.GetFullPath(directory), includeResources);
    }

    public Task<bool> ExportAssemblyAsync(LoadedAssembly assembly, string targetDirectory, bool includeResources = true) =>
        ExportAssemblyAsync(assembly, null, targetDirectory, includeResources);

    public async Task<bool> ExportAssemblyAsync(LoadedAssembly assembly, ModuleDef? module, string targetDirectory, bool includeResources = true)
    {
        var targetModule = module is not null && assembly.GetModuleIndex(module) >= 0 ? module : assembly.Module;
        var moduleLabel = targetModule.Name?.String ?? assembly.Name;
        ShowBottomDock(BottomDockTab.Output);
        SetBusy(true, string.Format(Localization.T("Exporting {0}…"), moduleLabel));
        StatusMessage = string.Format(Localization.T("Exporting {0} to {1}…"), moduleLabel, targetDirectory);
        try
        {
            var result = await Task.Run(() => _exporter.Export(assembly, targetModule, new ExportOptions(targetDirectory, includeResources)));
            foreach (var error in result.Errors)
                Output.Add(string.Format(Localization.T("Export: {0}"), error), OutputLevel.Error);
            Output.Add(string.Format(Localization.T("Exported {0} to {1} — {2} file(s) in {3:0} ms"), assembly.Name, result.ProjectDirectory, result.Files.Count, result.Elapsed.TotalMilliseconds) +
                       (result.ProjectFile.Length > 0 ? string.Format(Localization.T(" (project: {0})"), Path.GetFileName(result.ProjectFile)) : ""),
                result.Success ? OutputLevel.Success : OutputLevel.Warning);
            StatusMessage = result.Success
                ? string.Format(Localization.T("Exported {0} — {1} files to {2}"), assembly.Name, result.Files.Count, result.ProjectDirectory)
                : string.Format(Localization.T("Export finished with {0} error(s). See Output."), result.Errors.Count);
            if (!result.Success)
                await _dialogs.ShowMessageAsync(Localization.T("Export to Project"), string.Format(Localization.T("Export finished with {0} error(s).\n{1}"), result.Errors.Count, string.Join("\n", result.Errors.Take(5))), isError: true);
            return result.Success;
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Export failed: {0}"), ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Export failed: {0}"), ex.Message);
            await _dialogs.ShowMessageAsync(Localization.T("Export to Project"), string.Format(Localization.T("Export failed: {0}"), ex.Message), isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    private async Task ReloadCurrentAssemblyAsync()
    {
        if (CurrentAssembly is { } assembly)
            await ReloadAssemblyAsync(assembly);
    }

    public async Task<bool> ReloadAssemblyAsync(LoadedAssembly assembly)
    {
        var reloaded = await ReloadAssemblyCoreAsync(assembly, promptToSave: true);
        if (reloaded is null)
            return false;
        Output.Add(string.Format(Localization.T("Reloaded {0}"), Path.GetFileName(reloaded.Path)), OutputLevel.Success);
        return true;
    }

    // ---------------------------------------------------------------------
    // Bottom dock
    // ---------------------------------------------------------------------

    public void ShowBottomDock(BottomDockTab tab)
    {
        SelectedBottomTab = tab;
        var id = SelectedBottomTabToId(tab);
        var item = FindToolWindow(id);
        if (item is not null)
        {
            if (!item.IsVisible)
                ShowToolWindow(id);
            else
                ActivateToolWindow(id);
        }
        _isBottomDockVisible = IsBottomDockVisible;
        OnPropertyChanged(nameof(IsBottomDockVisible));
        OnPropertyChanged(nameof(DockHeaderTitle));
        if (tab == BottomDockTab.Debug && DebugProcesses.Count == 0)
            RefreshProcesses();
        if (tab == BottomDockTab.Scripting)
            EnsureReplFirstRun();
        if (tab == BottomDockTab.StringSearcher)
        {
            StringSearcher.SetScopeFromSelection();
            if (!StringSearcher.HasSearched)
                _ = StringSearcher.StartSearchIfNotStartedAsync();
        }
    }

    private void SelectDockTab(object? parameter)
    {
        if (parameter is BottomDockTab tab)
        {
            ShowBottomDock(tab);
        }
        else if (parameter is string text)
        {
            if (string.Equals(text, ToolWindowIds.ReplVb, StringComparison.OrdinalIgnoreCase))
            {
                ShowToolWindow(ToolWindowIds.ReplVb);
                return;
            }
            if (Enum.TryParse<BottomDockTab>(text, ignoreCase: true, out var parsed))
                ShowBottomDock(parsed);
        }
    }

    // ---------------------------------------------------------------------
    // Misc
    // ---------------------------------------------------------------------

    private void SetBusy(bool busy, string text)
    {
        IsBusy = busy;
        BusyText = text;
        OnPropertyChanged(nameof(StatusRightText));
    }

    private void RaiseCommandStates()
    {
        OpenSelectedNodeCommand.RaiseCanExecuteChanged();
        ViewILCommand.RaiseCanExecuteChanged();
        ViewCSharpCommand.RaiseCanExecuteChanged();
        ViewVisualBasicCommand.RaiseCanExecuteChanged();
        ViewMixedCommand.RaiseCanExecuteChanged();
        ViewMetadataCommand.RaiseCanExecuteChanged();
        DecompileModuleCommand.RaiseCanExecuteChanged();
        AnalyzeSelectedCommand.RaiseCanExecuteChanged();
        GoBackCommand.RaiseCanExecuteChanged();
        GoForwardCommand.RaiseCanExecuteChanged();
        ExportCommand.RaiseCanExecuteChanged();
        ReloadCommand.RaiseCanExecuteChanged();
        ExportToDirectoryCommand.RaiseCanExecuteChanged();
        FindInDocumentCommand.RaiseCanExecuteChanged();
        FindNextCommand.RaiseCanExecuteChanged();
        FindPreviousCommand.RaiseCanExecuteChanged();
        CloseFindCommand.RaiseCanExecuteChanged();
        SaveCodeCommand?.RaiseCanExecuteChanged();
        SaveAllCommand?.RaiseCanExecuteChanged();
        ReloadAllAssembliesCommand?.RaiseCanExecuteChanged();
        CloseAllAssembliesCommand?.RaiseCanExecuteChanged();
        CloseOldInMemoryModulesCommand?.RaiseCanExecuteChanged();
        CloseFrameworkAssembliesCommand?.RaiseCanExecuteChanged();
        CloseMissingFilesCommand?.RaiseCanExecuteChanged();
        EditResourceCommand?.RaiseCanExecuteChanged();
        DeleteResourceCommand?.RaiseCanExecuteChanged();
        CreateBitmapResourceCommand?.RaiseCanExecuteChanged();
        CreateIconResourceCommand?.RaiseCanExecuteChanged();
        CreateImageListStreamerResourceCommand?.RaiseCanExecuteChanged();
        SortAssembliesCommand?.RaiseCanExecuteChanged();
        CollapseTreeViewNodesCommand?.RaiseCanExecuteChanged();
        FocusCodeViewCommand?.RaiseCanExecuteChanged();
        FindStringReferencesCommand?.RaiseCanExecuteChanged();
        LoadDependenciesCommand?.RaiseCanExecuteChanged();
        LoadDependenciesRecursiveCommand?.RaiseCanExecuteChanged();
        RaiseExtensionCommandStates();
        RaiseTabGroupCommandStates();
        RaiseBookmarkCommandStates();
        OnPropertyChanged(nameof(SaveModuleMenuHeader));
    }

    private void OpenFindInActiveDocument()
    {
        ActiveDocument?.OpenFind();
    }

    private void OpenReplaceInActiveDocument()
    {
        ActiveDocument?.OpenReplace();
    }

    private void OpenIncrementalSearchInActiveDocument()
    {
        ActiveDocument?.OpenIncrementalSearch();
    }

    private bool CanStepFind() =>
        ActiveDocument is { IsEditableIl: false } doc &&
        (doc.IsFindVisible || doc.IsIncrementalSearchActive || !string.IsNullOrEmpty(doc.FindQuery));

    private void StepFind(bool forward)
    {
        var doc = ActiveDocument;
        if (doc is null || doc.IsEditableIl)
            return;
        if (doc.IsIncrementalSearchActive)
        {
            doc.AcceptIncrementalSearch(forward);
            return;
        }
        if (doc.IsFindVisible)
        {
            if (forward)
                doc.FindNext();
            else
                doc.FindPrevious();
            return;
        }
        if (!string.IsNullOrEmpty(doc.FindQuery))
        {
            // Re-open find only if no matches are cached, otherwise step directly.
            if (forward)
                doc.FindNext();
            else
                doc.FindPrevious();
        }
    }

    // ---------------------------------------------------------------------
    // Shell / File / Window / View helpers
    // ---------------------------------------------------------------------

    private static string GetBamlSaveFilename(CodeDocumentViewModel doc)
    {
        const string xamlExt = ".xaml";
        const string bamlExt = ".baml";
        var name = Path.GetFileName(doc.BamlEntryName ?? doc.BamlResourceName ?? doc.Title);
        if (string.IsNullOrWhiteSpace(name))
            name = doc.Title;
        var otherExt = doc.BamlDisassemble ? xamlExt : bamlExt;
        var targetExt = doc.BamlDisassemble ? bamlExt : xamlExt;
        if (name.EndsWith(otherExt, StringComparison.OrdinalIgnoreCase))
            return name[..^otherExt.Length] + targetExt;
        if (name.EndsWith(targetExt, StringComparison.OrdinalIgnoreCase))
            return name;
        return name + targetExt;
    }

    public Task SaveActiveCodeAsync() => SaveCodeDocumentAsync(ActiveDocument);

    public async Task SaveCodeDocumentAsync(CodeDocumentViewModel? doc)
    {
        await SaveCodeDocumentInteractiveAsync(doc);
    }

    /// <summary>Saves one code/IL/hex document; returns false when the user cancels or saving fails.</summary>
    public async Task<bool> SaveCodeDocumentInteractiveAsync(CodeDocumentViewModel? doc)
    {
        if (doc is null)
            return false;
        if (doc.IsEditableIl)
        {
            if (!ReferenceEquals(doc, ActiveDocument))
                ActivateDocument(doc);
            return await SaveAssemblyIlAsync();
        }
        if (doc.IsHex)
            return await SaveHexDocumentInteractiveAsync(doc);
        if (doc.Kind == CodeDocumentKind.Baml && doc.BamlDisassemble)
        {
            if (!TryGetRawBamlDocumentBytes(doc, out var rawBytes))
            {
                await _dialogs.ShowMessageAsync(Localization.T("Save BAML"), Localization.T("BAML decompilation failed."), isError: true);
                StatusMessage = Localization.T("BAML decompilation failed.");
                return false;
            }
            var rawTitle = GetBamlSaveFilename(doc);
            var rawExt = Path.GetExtension(rawTitle);
            var rawPath = await _dialogs.PickSaveFileAsync(Localization.T("Save BAML"), rawTitle, string.IsNullOrEmpty(rawExt) ? ".baml" : rawExt);
            if (string.IsNullOrWhiteSpace(rawPath))
                return false;
            try
            {
                await File.WriteAllBytesAsync(rawPath, rawBytes);
                Output.Add(string.Format(Localization.T("Saved code to {0}"), rawPath), OutputLevel.Success);
                StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), rawTitle, rawPath);
                return true;
            }
            catch (Exception ex)
            {
                await _dialogs.ShowMessageAsync(Localization.T("Save BAML"), string.Format(Localization.T("Failed to save '{0}': {1}"), rawPath, ex.Message), isError: true);
                StatusMessage = string.Format(Localization.T("Save BAML failed: {0}"), ex.Message);
                return false;
            }
        }
        var saveTitle = doc.Title;
        var extension = Path.GetExtension(doc.Title);
        if (doc.Kind == CodeDocumentKind.Baml)
        {
            saveTitle = GetBamlSaveFilename(doc);
            extension = Path.GetExtension(saveTitle);
        }
        else if (string.IsNullOrWhiteSpace(extension))
        {
            extension = doc.CodeLanguage switch
            {
                CodeLanguage.CSharp => ".cs",
                CodeLanguage.IL => ".il",
                CodeLanguage.VisualBasic => ".vb",
                CodeLanguage.Xml => ".xaml",
                _ => ".txt",
            };
        }
        var path = await _dialogs.PickSaveFileAsync(Localization.T("Save Code"), saveTitle, extension);
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            await File.WriteAllTextAsync(path, doc.Text);
            doc.MarkCodeSaved();
            Output.Add(string.Format(Localization.T("Saved code to {0}"), path), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), doc.Title, path);
            return true;
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(Localization.T("Save Code"), string.Format(Localization.T("Failed to save '{0}': {1}"), path, ex.Message), isError: true);
            StatusMessage = string.Format(Localization.T("Save code failed: {0}"), ex.Message);
            return false;
        }
    }

    /// <summary>Response from the Save Module dialog host; set by MainWindow.</summary>
    public Func<LoadedAssembly, Task<bool>>? SaveModuleDialogAsyncHandler { get; set; }
    /// <summary>Response from the Save Multi-Module dialog host; set by MainWindow.</summary>
    public Func<IReadOnlyList<LoadedAssembly>, Task<bool>>? SaveMultiModuleDialogAsyncHandler { get; set; }

    /// <summary>Saves one assembly through the baseline Save Module options dialog.</summary>
    public async Task<bool> SaveAssemblyInteractiveAsync(LoadedAssembly assembly)
    {
        if (SaveModuleDialogAsyncHandler is not null)
            return await SaveModuleDialogAsyncHandler(assembly);
        return await SaveAssemblyWithOptionsAsync(assembly, assembly.Path, ModuleSaveOptions.CreateDefault(assembly));
    }

    /// <summary>Saves assemblies through Save Module (single) or Save Multi-Module (multiple) options dialogs.</summary>
    public async Task<bool> SaveAssembliesInteractiveAsync(IReadOnlyList<LoadedAssembly> assemblies)
    {
        if (assemblies.Count == 0)
            return true;
        if (assemblies.Count == 1)
            return await SaveAssemblyInteractiveAsync(assemblies[0]);
        if (SaveMultiModuleDialogAsyncHandler is not null)
            return await SaveMultiModuleDialogAsyncHandler(assemblies);
        var allOk = true;
        foreach (var assembly in assemblies)
        {
            if (!await SaveAssemblyInteractiveAsync(assembly))
                allOk = false;
        }
        return allOk;
    }

    public async Task SaveAllAsync()
    {
        int saved = 0;
        bool allOk = true;
        foreach (var doc in AllDocuments.Where(d => d.IsModified).ToList())
        {
            if (await SaveCodeDocumentInteractiveAsync(doc))
                saved++;
            else
            {
                allOk = false;
                break;
            }
        }
        var dirtyAssemblies = allOk
            ? Workspace.Assemblies.Where(a => a.IsDirty || a.HasInMemoryEdits).ToList()
            : new List<LoadedAssembly>();
        if (dirtyAssemblies.Count > 0)
        {
            if (await SaveAssembliesInteractiveAsync(dirtyAssemblies))
                saved += dirtyAssemblies.Count;
            else
                allOk = false;
        }
        StatusMessage = saved == 0 && allOk ? Localization.T("Nothing to save.") : allOk ? string.Format(Localization.T("Saved {0} item(s)."), saved) : string.Format(Localization.T("Save did not complete ({0} item(s) saved)."), saved);
        RaiseCommandStates();
    }

    public async Task<int> OpenAssemblyPathsAsync(IEnumerable<string>? paths)
    {
        if (paths is null)
            return 0;
        int opened = 0;
        foreach (var raw in paths.ToList())
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var path = raw.Trim();
            if (!File.Exists(path))
            {
                Output.Add(string.Format(Localization.T("Assembly/file not found: {0}"), path), OutputLevel.Warning);
                continue;
            }
            if (await OpenAssemblyAsync(path, showErrors: false))
                opened++;
        }
        if (opened > 0)
            StatusMessage = string.Format(Localization.T("Opened {0} assembly(s)."), opened);
        return opened;
    }

    private static bool IsOldInMemoryModule(LoadedAssembly assembly) =>
        assembly.HasInMemoryEdits && !assembly.IsDirty;

    private static bool IsFrameworkAssembly(LoadedAssembly assembly)
    {
        try
        {
            var runtimeDir = Path.GetFullPath(Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "");
            var dir = Path.GetFullPath(assembly.Directory);
            if (!string.IsNullOrEmpty(runtimeDir) && dir.StartsWith(runtimeDir, StringComparison.OrdinalIgnoreCase))
                return true;
            return assembly.Path.Contains("/shared/Microsoft.NETCore.App/", StringComparison.OrdinalIgnoreCase) ||
                   assembly.Path.Contains("\\shared\\Microsoft.NETCore.App\\", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private bool HasFrameworkAssemblies() => Workspace.Assemblies.Any(IsFrameworkAssembly);

    /// <summary>Returns true when the assembly or any of its documents has unsaved changes.</summary>
    public bool IsAssemblyModified(LoadedAssembly assembly) =>
        assembly.IsDirty || assembly.HasInMemoryEdits ||
        AllDocuments.Any(d => ReferenceEquals(d.Assembly, assembly) && d.IsModified);

    /// <summary>Closes a loaded assembly after prompting to save modified documents/assembly.</summary>
    public async Task<bool> CloseAssemblyAsync(LoadedAssembly assembly)
    {
        if (!Workspace.Assemblies.Contains(assembly))
            return true;
        var docs = AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, new[] { assembly }))
            return false;
        if (Workspace.Assemblies.Contains(assembly))
            UnloadAssembly(assembly);
        return true;
    }

    /// <summary>Closes a loaded assembly (and its documents) from the workspace.</summary>
    public void CloseAssembly(LoadedAssembly assembly)
    {
        if (!Workspace.Assemblies.Contains(assembly))
            return;
        if (!IsAssemblyModified(assembly))
        {
            UnloadAssembly(assembly);
            return;
        }
        _ = CloseAssemblyAsync(assembly);
    }

    private void UnloadAssembly(LoadedAssembly assembly)
    {
        CloseDocumentsForAssembly(assembly);
        Explorer.RemoveAssembly(assembly);
        Workspace.UnloadAssembly(assembly);
        RemoveAssemblyFromNavigationHistory(assembly);
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        RaiseCommandStates();
    }

    private async Task CloseOldInMemoryModulesAsync()
    {
        var assemblies = Workspace.Assemblies.Where(IsOldInMemoryModule).ToList();
        var docs = AllDocuments.Where(d => assemblies.Contains(d.Assembly)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return;
        foreach (var assembly in assemblies)
            UnloadAssembly(assembly);
        StatusMessage = Localization.T("Closed old in-memory modules.");
        RaiseCommandStates();
    }

    private async Task CloseFrameworkAssembliesAsync()
    {
        var assemblies = Workspace.Assemblies.Where(IsFrameworkAssembly).ToList();
        var docs = AllDocuments.Where(d => assemblies.Contains(d.Assembly)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return;
        foreach (var assembly in assemblies)
            UnloadAssembly(assembly);
        StatusMessage = Localization.T("Closed framework assemblies.");
        RaiseCommandStates();
    }

    private async Task CloseMissingFilesAsync()
    {
        var assemblies = Workspace.Assemblies.Where(a => !File.Exists(a.Path)).ToList();
        var docs = AllDocuments.Where(d => assemblies.Contains(d.Assembly)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return;
        foreach (var assembly in assemblies)
            UnloadAssembly(assembly);
        StatusMessage = Localization.T("Closed missing files.");
        RaiseCommandStates();
    }

    public async Task<bool> CloseAllAssembliesAsync()
    {
        var assemblies = Workspace.Assemblies.ToList();
        var docs = AllDocuments.ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return false;
        CloseAllAssembliesCore();
        return true;
    }

    private void CloseAllAssembliesCore()
    {
        CloseAllDocumentsCore();
        OnSearchWorkspaceCleared();
        Explorer.Clear();
        Workspace.Clear();
        _backStack.Clear();
        _forwardStack.Clear();
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        StatusMessage = Localization.T("Closed all assemblies.");
        RaiseCommandStates();
    }

    private async Task ReloadAllAssembliesAsync()
    {
        var paths = Workspace.Assemblies.Select(a => a.Path).ToList();
        if (paths.Count == 0)
            return;
        var assemblies = Workspace.Assemblies.ToList();
        var docs = AllDocuments.ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return;
        var snapshotTabs = CaptureOpenTabs();
        var snapshotGroups = CaptureTabGroups();
        int snapshotActiveGroup = Math.Max(0, TabGroups.IndexOf(ActiveTabGroup));
        CloseAllDocumentsCore();
        OnSearchWorkspaceCleared();
        Explorer.Clear();
        Workspace.Clear();
        _backStack.Clear();
        _forwardStack.Clear();
        RaiseCommandStates();
        int reloaded = 0;
        foreach (var path in paths)
        {
            if (!File.Exists(path))
                continue;
            if (await OpenAssemblyAsync(path, showErrors: false))
                reloaded++;
        }
        await RestoreTabsSnapshotAsync(snapshotTabs, snapshotGroups, snapshotActiveGroup);
        Output.Add(string.Format(Localization.T("Reloaded {0} assembly(s)."), reloaded), OutputLevel.Info);
        StatusMessage = string.Format(Localization.T("Reloaded {0} assembly(s)."), reloaded);
        RaiseCommandStates();
    }

    private void SortAssemblies()
    {
        var sorted = Explorer.Roots.OrderBy(r => r.Node.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Node.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        Explorer.Roots.Clear();
        foreach (var root in sorted)
            Explorer.Roots.Add(root);
        StatusMessage = Localization.T("Sorted assemblies.");
    }

    public void NewTab()
    {
        var active = ActiveDocument;
        if (active is not null && !active.IsEditableIl)
        {
            var clone = new CodeDocumentViewModel(
                active.Assembly, active.Node, active.EntityToken, active.Kind, active.Title, active.IconHint,
                active.Highlighted, active.Elapsed, active.Error, active.ToolTip)
            {
                TokenLines = active.TokenLines,
                RevealToken = active.RevealToken,
                CaretLine = active.CaretLine,
                CaretColumn = active.CaretColumn,
                ScrollOffset = active.ScrollOffset,
            };
            var key = $"{active.Assembly.Id}|clone|{Guid.NewGuid():N}";
            AddDocument(clone, key);
            ActivateDocument(clone);
            StatusMessage = string.Format(Localization.T("Opened a new tab with {0}."), active.Title);
            return;
        }
        var assembly = CurrentAssembly ?? Workspace.Assemblies.LastOrDefault();
        if (assembly is null)
        {
            ActivateDocument(null);
            StatusMessage = Localization.T("New tab — open an assembly to edit or browse code.");
            return;
        }
        var highlighted = HighlightedDocument.Create("", CodeLanguage.Text);
        var emptyKey = $"{assembly.Id}|newtab|{Guid.NewGuid():N}";
        var doc = new CodeDocumentViewModel(
            assembly, null, 0, CodeDocumentKind.Resource, "Untitled.txt", "TextFile",
            highlighted, TimeSpan.Zero, toolTip: Localization.T("New tab"));
        AddDocument(doc, emptyKey);
        ActivateDocument(doc);
        StatusMessage = Localization.T("Opened a new tab.");
    }

    public async Task<bool> OpenNodeInNewTabAsync(AssemblyTreeNode? node)
    {
        if (node is null)
            return false;
        if (node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field)
        {
            var doc = await OpenEntityAsync(node.Assembly, node, SelectedLanguage, recordHistory: true, forceNewTab: true);
            return doc is not null;
        }
        if (node.Kind == AssemblyNodeKind.Resource)
        {
            try
            {
                var doc = await OpenResourceAsync(node.Assembly, node, recordHistory: true, forceNewTab: true);
                return doc is not null;
            }
            catch
            {
                return false;
            }
        }
        if (node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Namespace or AssemblyNodeKind.Folder)
        {
            var doc = await OpenSummaryAsync(node.Assembly, node, forceNewTab: true);
            return doc is not null;
        }
        return false;
    }

    public async Task<bool> NavigateToTokenAsync(LoadedAssembly assembly, uint token)
    {
        var others = Workspace.Assemblies.Where(a => !ReferenceEquals(a, assembly)).ToList();
        if (!MetadataTokenResolver.TryResolve(assembly, token, others, out var info, out var error) || info is null)
        {
            StatusMessage = error ?? string.Format(Localization.T("Invalid token: {0}"), MetadataTokenParser.FormatToken(token));
            return false;
        }
        if (info.Node is null)
        {
            StatusMessage = string.Format(Localization.T("Token {0} resolves to {1} (no loaded definition)."), info.TokenText, info.Description);
            return false;
        }
        Explorer.SelectNode(info.Node);
        var opened = await OpenEntityAsync(info.Assembly, info.Node, SelectedLanguage);
        if (opened is not null)
        {
            Explorer.SelectNodeIfLoaded(info.Node);
            StatusMessage = string.Format(Localization.T("Opened {0}"), info.Description);
            return true;
        }
        StatusMessage = string.Format(Localization.T("Token {0} resolves to {1}, but it could not be opened."), info.TokenText, info.Description);
        return false;
    }

    /// <summary>Selects and opens the explorer node for a manifest resource.</summary>
    public async Task<bool> NavigateToResourceAsync(LoadedAssembly assembly, string resourceName, bool recordHistory = true)
    {
        var node = FindResourceTreeNode(assembly, resourceName);
        if (node is null)
        {
            StatusMessage = string.Format(Localization.T("Resource '{0}' was not found in {1}."), resourceName, assembly.Name);
            return false;
        }
        Explorer.SelectNode(node);
        var opened = await OpenResourceAsync(assembly, node, recordHistory);
        if (opened is not null)
        {
            Explorer.SelectNodeIfLoaded(node);
            StatusMessage = string.Format(Localization.T("Opened resource {0}"), resourceName);
            return true;
        }
        return false;
    }

    public static AssemblyTreeNode? FindResourceTreeNode(LoadedAssembly assembly, string resourceName)
    {
        if (assembly is null || string.IsNullOrEmpty(resourceName))
            return null;
        var moduleNode = assembly.Tree.GetChildren().FirstOrDefault(c => c.Category == AssemblyNodeCategory.Module);
        if (moduleNode is null)
            return null;
        var resourcesFolder = moduleNode.GetChildren().FirstOrDefault(c => string.Equals(c.FullName, "Resources", StringComparison.Ordinal));
        if (resourcesFolder is null)
            return null;
        return resourcesFolder.GetChildren().FirstOrDefault(n =>
            n.Kind == AssemblyNodeKind.Resource &&
            n.MetadataObject is Resource r &&
            string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal));
    }

    public async Task<int> LoadDependenciesAsync(bool recursive)
    {
        var rootAssembly = Explorer.SelectedNode is { IsPlaceholder: false } nested ? nested.Node.Assembly : CurrentAssembly;
        if (rootAssembly is null)
            return 0;
        var queue = new Queue<LoadedAssembly>();
        queue.Enqueue(rootAssembly);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootAssembly.Path };
        int loaded = 0;
        var tpaPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            {
                foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrEmpty(name) && !tpaPaths.ContainsKey(name))
                        tpaPaths[name] = path;
                }
            }
        }
        catch
        {
            // best effort
        }

        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            foreach (var reference in assembly.Module.GetAssemblyRefs())
            {
                var name = reference.Name?.String;
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var existing = Workspace.FindByName(name!);
                if (existing is not null)
                {
                    if (recursive && visited.Add(existing.Path))
                        queue.Enqueue(existing);
                    continue;
                }
                string? found = null;
                foreach (var dir in assembly.SearchDirectories)
                {
                    var candidate = Path.Combine(dir, name + ".dll");
                    if (File.Exists(candidate))
                    {
                        found = candidate;
                        break;
                    }
                    candidate = Path.Combine(dir, name + ".exe");
                    if (File.Exists(candidate))
                    {
                        found = candidate;
                        break;
                    }
                }
                if (found is null && tpaPaths.TryGetValue(name!, out var tpaPath) && File.Exists(tpaPath))
                    found = tpaPath;
                if (found is null)
                    continue;
                if (!visited.Add(Path.GetFullPath(found)))
                    continue;
                if (await OpenAssemblyAsync(found, showErrors: false))
                {
                    loaded++;
                    if (recursive)
                    {
                        var loadedAssembly = Workspace.FindByPath(found);
                        if (loadedAssembly is not null)
                            queue.Enqueue(loadedAssembly);
                    }
                }
            }
        }
        StatusMessage = string.Format(Localization.T("Loaded {0} dependency assembly(s)."), loaded);
        Output.Add(StatusMessage, OutputLevel.Info);
        RaiseCommandStates();
        return loaded;
    }

    private Task FindStringReferencesInModuleAsync()
    {
        var selected = Explorer.SelectedNode is { IsPlaceholder: false } n ? n.Node : null;
        var assembly = selected?.Assembly ?? CurrentAssembly;
        if (assembly is null)
            return Task.CompletedTask;
        ShowBottomDock(BottomDockTab.StringSearcher);
        StringSearcher.SetScopeFromNode(selected);
        if (StringSearcher.ScopeAssemblies.Count == 0)
            StringSearcher.SetScope(assembly);
        _ = StringSearcher.StartSearchIfNotStartedAsync();
        if (StringReferencesDialogRequested is not null)
            StringReferencesDialogRequested.Invoke(this, assembly);
        return Task.CompletedTask;
    }

    public void RequestFindStringReferences(AssemblyTreeNode? node = null)
    {
        var assembly = node?.Assembly ?? CurrentAssembly;
        if (assembly is null)
            return;
        ShowBottomDock(BottomDockTab.StringSearcher);
        StringSearcher.SetScopeFromNode(node);
        if (StringSearcher.ScopeAssemblies.Count == 0)
            StringSearcher.SetScope(assembly);
        _ = StringSearcher.StartSearchIfNotStartedAsync();
        if (StringReferencesDialogRequested is not null)
            StringReferencesDialogRequested.Invoke(this, assembly);
    }

    private async Task ShowAboutAsync()
    {
        if (AboutDialogRequested is not null)
        {
            AboutDialogRequested.Invoke(this, EventArgs.Empty);
            return;
        }
        var message =
            $"dnSpy Next {ProductInfo.Version}\n" +
            Localization.T("Cross-platform .NET assembly explorer, decompiler and workspace.\n\n") +
            string.Format(Localization.T("Runtime: .NET {0}\n"), Environment.Version) +
            Localization.T("UI: Avalonia 12.2.2\n") +
            string.Format(Localization.T("Decompiler: {0}\n"), DecompilerService.Version) +
            Localization.T("Metadata reader: dnlib 4.5.0\n") +
            string.Format(Localization.T("Extensions: {0} loaded\n\n"), _extensionHost.Extensions.Count) +
            Localization.T("Inspired by dnSpy / dnSpyEx (GPLv3). This is an independent cross-platform rebuild.");
        await _dialogs.ShowMessageAsync(Localization.T("About dnSpy Next"), message);
    }
}
