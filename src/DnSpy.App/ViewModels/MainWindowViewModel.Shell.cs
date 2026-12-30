using System.Collections.ObjectModel;
using System.Windows.Input;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.Extensions;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>Top-of-window information bar (update notices, extension load errors, warnings).</summary>
public sealed class InfoBarItem : ObservableObject
{
    private bool _isVisible = true;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string IconHint { get; init; } = "StatusInformation";
    public bool IsError { get; init; }
    public string? ActionText { get; init; }
    public ICommand? ActionCommand { get; init; }
    public object? ActionParameter { get; init; }
    public string? SecondaryActionText { get; init; }
    public ICommand? SecondaryActionCommand { get; init; }
    public object? SecondaryActionParameter { get; init; }
    public string? WarningId { get; init; }
    public ICommand? CloseCommand { get; init; }
    public bool HasAction => ActionCommand is not null && !string.IsNullOrWhiteSpace(ActionText);
    public Avalonia.Media.Imaging.Bitmap? Icon => Services.IconProvider.Get(IconHint);
    public bool HasSecondaryAction => SecondaryActionCommand is not null && !string.IsNullOrWhiteSpace(SecondaryActionText);
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}

public enum ToolWindowSide
{
    Left,
    Right,
    Bottom,
    Top,
}

/// <summary>One dockable tool window in the shell layout.</summary>
public sealed class ToolWindowItem : ObservableObject
{
    private ToolWindowSide _side;
    private bool _isVisible = true;
    private double _size;
    private int _order;
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string IconHint { get; init; } = "ModuleFile";
    public string[] Aliases { get; init; } = Array.Empty<string>();
    public string? Guid { get; init; }

    public ToolWindowSide Side
    {
        get => _side;
        set
        {
            if (SetProperty(ref _side, value))
                OnPropertyChanged(nameof(SideName));
        }
    }

    public string SideName => Side.ToString();
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
    public double Size
    {
        get => _size;
        set => SetProperty(ref _size, value);
    }
    public int Order
    {
        get => _order;
        set => SetProperty(ref _order, value);
    }
}

/// <summary>Stable window/tool-window ids for merge-time panel wiring (including feats adding panels).</summary>
public static class WindowToolWindowIds
{
    public const string Explorer = "Explorer";
    public const string Output = "Output";
    public const string Search = "Search";
    public const string Analyzer = "Analyzer";
    public const string Repl = "Repl";
    public const string Bookmarks = "Bookmarks";
    public const string Debug = "Debug";
    public const string StringReferences = "StringReferences";
}

public sealed partial class MainWindowViewModel
{
    public static class ToolWindowIds
    {
        public const string Explorer = "Explorer";
        public const string Output = "Output";
        public const string Search = "Search";
        public const string Analyzer = "Analyzer";
        public const string Repl = "Repl";
        public const string Bookmarks = "Bookmarks";
        public const string Debug = "Debug";
        public const string StringReferences = "StringReferences";
    }

    private static readonly Dictionary<string, string> ToolWindowGuidMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Baseline tool window GUIDs (where known) mapped to rebuilt tool windows.
        ["6C6DF6A3-2681-4A17-B81C-7EF8ABAC845C"] = ToolWindowIds.Explorer,
        ["0DD9693D-DA25-40A0-A9AC-4393D5819969"] = ToolWindowIds.Output,
        ["D2699C68-1A08-4522-9A2D-C5DF6002F5FC"] = ToolWindowIds.Search,
        ["6C62342D-8CBE-4EC4-9E05-828DDCCFE934"] = ToolWindowIds.Analyzer,
        ["8DBB0C94-6B10-4AC3-A715-CC4D478F7B67"] = ToolWindowIds.Repl,
        ["0222FABA-6344-4DAE-966F-3FA5EA19598F"] = ToolWindowIds.Bookmarks,
        ["00EC8F82-086C-4305-A07D-CC43CB035905"] = ToolWindowIds.Debug,
    };

    private bool _explorerVisible = true;
    private bool _searchTabVisible = true;
    private bool _analyzerTabVisible = true;
    private bool _outputTabVisible = true;
    private bool _scriptingTabVisible = true;
    private bool _debugTabVisible = true;
    private bool _bookmarksTabVisible = true;
    private bool _stringReferencesTabVisible = true;
    private bool _startupReported;

    public ObservableCollection<InfoBarItem> InfoBars { get; } = new();
    public ObservableCollection<ToolWindowItem> ToolWindows { get; } = new();
    public ObservableCollection<string> AutoLoadedDependencyPaths { get; } = new();

    public InfoBarItem? LatestUpdateInfoBar { get; private set; }
    public UpdateInfo? LatestAvailableUpdate { get; private set; }

    public RelayCommand ToggleToolWindowCommand { get; private set; } = null!;
    public RelayCommand ShowToolWindowCommand { get; private set; } = null!;
    public RelayCommand HideToolWindowCommand { get; private set; } = null!;
    public RelayCommand HideAllToolWindowsCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowCommand { get; private set; } = null!;
    public RelayCommand DismissInfoBarCommand { get; private set; } = null!;
    public AsyncRelayCommand CheckForUpdatesCommand { get; private set; } = null!;
    public AsyncRelayCommand OpenLatestReleaseCommand { get; private set; } = null!;
    public RelayCommand IgnoreUpdateCommand { get; private set; } = null!;
    public RelayCommand ClearAllWarningsCommand { get; private set; } = null!;
    public RelayCommand ResetIgnoredUpdatesCommand { get; private set; } = null!;
    public RelayCommand SetCultureCommand { get; private set; } = null!;

    public event EventHandler<string>? RequestOpenUrl;
    public event EventHandler<string>? ToolWindowShown;
    public event EventHandler<string>? ToolWindowHidden;
    /// <summary>
    /// Optional merge-time content activator: return true when a registered panel handled showing
    /// the tool window id (e.g. WindowToolWindowIds.StringReferences); otherwise the default
    /// fallback runs (dialog for String References).
    /// </summary>
    public Func<string, bool>? ToolWindowContentActivator { get; set; }
    public event EventHandler<(int? Pid, string? ProcessName)>? DebugAttachRequested;
    public event EventHandler? ToolWindowLayoutChanged;
    public event EventHandler? RestartAsAdministratorStarted;
    public RelayCommand RestartAsAdministratorCommand { get; private set; } = null!;
    public bool IsRestartAsAdministratorVisible => WindowsElevationService.IsCommandVisible;

    public bool ExplorerVisible
    {
        get => _explorerVisible;
        set
        {
            if (!SetProperty(ref _explorerVisible, value))
                return;
            var item = FindToolWindow(ToolWindowIds.Explorer);
            if (item is not null && item.IsVisible != value)
                item.IsVisible = value;
            ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsSearchTabVisible
    {
        get => _searchTabVisible;
        set { if (SetProperty(ref _searchTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Search, value); }
    }

    public bool IsAnalyzerTabVisible
    {
        get => _analyzerTabVisible;
        set { if (SetProperty(ref _analyzerTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Analyzer, value); }
    }

    public bool IsOutputTabVisible
    {
        get => _outputTabVisible;
        set { if (SetProperty(ref _outputTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Output, value); }
    }

    public bool IsScriptingTabVisible
    {
        get => _scriptingTabVisible;
        set { if (SetProperty(ref _scriptingTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Repl, value); }
    }

    public bool IsDebugTabVisible
    {
        get => _debugTabVisible;
        set { if (SetProperty(ref _debugTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Debug, value); }
    }

    public bool IsBookmarksTabVisible
    {
        get => _bookmarksTabVisible;
        set { if (SetProperty(ref _bookmarksTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.Bookmarks, value); }
    }

    public bool IsStringReferencesTabVisible
    {
        get => _stringReferencesTabVisible;
        set { if (SetProperty(ref _stringReferencesTabVisible, value)) SyncToolWindowVisibility(ToolWindowIds.StringReferences, value); }
    }

    private void SyncToolWindowVisibility(string id, bool visible)
    {
        var item = FindToolWindow(id);
        if (item is not null && item.IsVisible != visible)
            item.IsVisible = visible;
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InitializeShellFeatures()
    {
        ToolWindows.Clear();
        void Add(string id, string title, string icon, ToolWindowSide side, params string[] aliases)
            => ToolWindows.Add(new ToolWindowItem
            {
                Id = id,
                Title = title,
                IconHint = icon,
                Side = side,
                IsVisible = true,
                Aliases = aliases,
            });
        Add(ToolWindowIds.Explorer, "Assembly Explorer", "Assembly", ToolWindowSide.Left, "explorer", "assembly explorer");
        Add(ToolWindowIds.Search, "Search Results", "Search", ToolWindowSide.Bottom, "search", "search results");
        Add(ToolWindowIds.Analyzer, "Analyzer", "ClassPublic", ToolWindowSide.Bottom, "analyzer");
        Add(ToolWindowIds.Output, "Output", "Output", ToolWindowSide.Bottom, "output");
        Add(ToolWindowIds.Repl, "C# Interactive", "CSInteractiveWindow", ToolWindowSide.Bottom, "repl", "c# interactive", "scripting");
        Add(ToolWindowIds.Debug, "Debug & Diagnostics", "Run", ToolWindowSide.Bottom, "debug", "debug & diagnostics");
        Add(ToolWindowIds.Bookmarks, "Bookmarks", "Bookmark", ToolWindowSide.Bottom, "bookmarks");
        Add(ToolWindowIds.StringReferences, "String References", "Search", ToolWindowSide.Bottom, "string references", "stringrefs");

        ToggleToolWindowCommand = new RelayCommand(p => ToggleToolWindow(p as string));
        ShowToolWindowCommand = new RelayCommand(p => ShowToolWindow(p as string));
        HideToolWindowCommand = new RelayCommand(p => HideToolWindow(p as string));
        HideAllToolWindowsCommand = new RelayCommand(HideAllToolWindows);
        MoveToolWindowCommand = new RelayCommand(p =>
        {
            if (p is string spec)
            {
                var parts = spec.Split(':', 2);
                if (parts.Length == 2 && Enum.TryParse<ToolWindowSide>(parts[1], true, out var side))
                    MoveToolWindow(parts[0], side);
            }
        });
        DismissInfoBarCommand = new RelayCommand(p =>
        {
            if (p is InfoBarItem item)
                DismissInfoBar(item);
            else if (p is string id)
                DismissInfoBar(id);
        });
        CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(manual: true));
        OpenLatestReleaseCommand = new AsyncRelayCommand(p => OpenUrlAsync(p as string ?? UpdateService.LatestReleaseUrl));
        IgnoreUpdateCommand = new RelayCommand(p => IgnoreUpdate(p as string));
        ClearAllWarningsCommand = new RelayCommand(ClearAllWarnings);
        ResetIgnoredUpdatesCommand = new RelayCommand(ResetIgnoredUpdates);
        SetCultureCommand = new RelayCommand(p => SetCulture(p as string));
        RestartAsAdministratorCommand = new RelayCommand(() =>
        {
            var result = WindowsElevationService.RestartElevated();
            if (!result.Success)
            {
                if (!result.Canceled)
                {
                    StatusMessage = result.Message;
                    Output.Add(result.Message, OutputLevel.Warning, "Application");
                }
                else
                {
                    StatusMessage = result.Message;
                }
                return;
            }
            if (result.Started)
            {
                StatusMessage = result.Message;
                RestartAsAdministratorStarted?.Invoke(this, EventArgs.Empty);
            }
        });

        InfoBars.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasInfoBars));
    }

    public bool HasInfoBars => InfoBars.Any(b => b.IsVisible);

    private void LoadToolWindowStates(AppSettings settings)
    {
        if (ToolWindows.Count == 0)
            return;
        // Defaults: persist sizes from settings.
        foreach (var item in ToolWindows)
        {
            item.IsVisible = true;
            item.Side = item.Id == ToolWindowIds.Explorer ? ToolWindowSide.Left : ToolWindowSide.Bottom;
            item.Size = item.Id == ToolWindowIds.Explorer ? settings.ExplorerWidth : settings.BottomDockHeight;
        }
        foreach (var saved in settings.ToolWindows ?? new List<SavedToolWindowState>())
        {
            var item = FindToolWindow(saved.Id);
            if (item is null)
                continue;
            item.Side = Enum.TryParse<ToolWindowSide>(saved.Side, true, out var side) ? side : item.Side;
            item.IsVisible = saved.Visible;
            if (saved.Size > 0)
                item.Size = saved.Size;
            item.Order = saved.Order;
        }
        ApplyToolWindowStatesFromItems();
    }

    private void ApplyToolWindowStatesFromItems()
    {
        var explorer = FindToolWindow(ToolWindowIds.Explorer);
        _explorerVisible = explorer?.IsVisible ?? true;
        OnPropertyChanged(nameof(ExplorerVisible));
        bool Get(string id) => FindToolWindow(id)?.IsVisible ?? true;
        _searchTabVisible = Get(ToolWindowIds.Search);
        _analyzerTabVisible = Get(ToolWindowIds.Analyzer);
        _outputTabVisible = Get(ToolWindowIds.Output);
        _scriptingTabVisible = Get(ToolWindowIds.Repl);
        _debugTabVisible = Get(ToolWindowIds.Debug);
        _bookmarksTabVisible = Get(ToolWindowIds.Bookmarks);
        _stringReferencesTabVisible = Get(ToolWindowIds.StringReferences);
        OnPropertyChanged(nameof(IsSearchTabVisible));
        OnPropertyChanged(nameof(IsAnalyzerTabVisible));
        OnPropertyChanged(nameof(IsOutputTabVisible));
        OnPropertyChanged(nameof(IsScriptingTabVisible));
        OnPropertyChanged(nameof(IsDebugTabVisible));
        OnPropertyChanged(nameof(IsBookmarksTabVisible));
        OnPropertyChanged(nameof(IsStringReferencesTabVisible));
        if (IsBottomDockVisible && !IsBottomTabVisible(SelectedBottomTab))
            SelectNextVisibleBottomTab();
    }

    public ToolWindowItem? FindToolWindow(string? idOrAlias)
    {
        if (string.IsNullOrWhiteSpace(idOrAlias))
            return null;
        var key = idOrAlias.Trim();
        if (ToolWindowGuidMap.TryGetValue(key, out var mapped))
            key = mapped;
        return ToolWindows.FirstOrDefault(t =>
            string.Equals(t.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Title, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Guid, key, StringComparison.OrdinalIgnoreCase) ||
            t.Aliases.Any(a => string.Equals(a, key, StringComparison.OrdinalIgnoreCase)));
    }

    private bool IsBottomTabVisible(BottomDockTab tab) => tab switch
    {
        BottomDockTab.Search => IsSearchTabVisible,
        BottomDockTab.Analyzer => IsAnalyzerTabVisible,
        BottomDockTab.Output => IsOutputTabVisible,
        BottomDockTab.Scripting => IsScriptingTabVisible,
        BottomDockTab.Debug => IsDebugTabVisible,
        BottomDockTab.Bookmarks => IsBookmarksTabVisible,
        _ => false,
    };

    private static string ToolWindowIdFor(BottomDockTab tab) => tab switch
    {
        BottomDockTab.Search => ToolWindowIds.Search,
        BottomDockTab.Analyzer => ToolWindowIds.Analyzer,
        BottomDockTab.Output => ToolWindowIds.Output,
        BottomDockTab.Scripting => ToolWindowIds.Repl,
        BottomDockTab.Debug => ToolWindowIds.Debug,
        BottomDockTab.Bookmarks => ToolWindowIds.Bookmarks,
        _ => ToolWindowIds.Output,
    };

    private static BottomDockTab? BottomTabForId(string id) => id switch
    {
        ToolWindowIds.Search => BottomDockTab.Search,
        ToolWindowIds.Analyzer => BottomDockTab.Analyzer,
        ToolWindowIds.Output => BottomDockTab.Output,
        ToolWindowIds.Repl => BottomDockTab.Scripting,
        ToolWindowIds.Debug => BottomDockTab.Debug,
        ToolWindowIds.Bookmarks => BottomDockTab.Bookmarks,
        _ => null,
    };

    public void ShowToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null)
        {
            StatusMessage = $"Unknown tool window: {id}";
            return;
        }
        item.IsVisible = true;
        ApplyToolWindowStatesFromItems();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        if (ToolWindowContentActivator?.Invoke(item.Id) == true)
        {
            ToolWindowShown?.Invoke(this, item.Id);
            return;
        }
        if (item.Id == ToolWindowIds.Explorer)
        {
            ExplorerVisible = true;
        }
        else if (item.Id == ToolWindowIds.StringReferences)
        {
            if (CurrentAssembly is { } assembly)
                RequestFindStringReferences(assembly.Tree);
            else
                StatusMessage = "Load an assembly before opening String References.";
        }
        else if (BottomTabForId(item.Id) is { } tab)
        {
            ShowBottomDock(tab);
        }
        ToolWindowShown?.Invoke(this, item.Id);
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void HideToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        item.IsVisible = false;
        ApplyToolWindowStatesFromItems();
        if (item.Id == ToolWindowIds.Explorer)
            _explorerVisible = false;
        if (IsBottomDockVisible && !IsBottomTabVisible(SelectedBottomTab))
            SelectNextVisibleBottomTab();
        ToolWindowHidden?.Invoke(this, item.Id);
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        if (item.IsVisible)
            HideToolWindow(id);
        else
            ShowToolWindow(id);
    }

    public void HideAllToolWindows()
    {
        foreach (var item in ToolWindows)
            item.IsVisible = false;
        ApplyToolWindowStatesFromItems();
        _explorerVisible = false;
        OnPropertyChanged(nameof(ExplorerVisible));
        IsBottomDockVisible = false;
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveToolWindow(string? id, ToolWindowSide side)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        item.Side = side;
        if (item.Id == ToolWindowIds.Explorer && side == ToolWindowSide.Bottom)
        {
            // Explorer in the bottom dock group remains visible as the explorer dock row.
        }
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = $"Moved {item.Title} to {side}.";
    }

    private void SelectNextVisibleBottomTab()
    {
        foreach (var tab in Enum.GetValues<BottomDockTab>())
        {
            if (!IsBottomTabVisible(tab))
                continue;
            SelectedBottomTab = tab;
            IsBottomDockVisible = true;
            return;
        }
        IsBottomDockVisible = false;
    }

    private List<SavedToolWindowState> CaptureToolWindowLayout()
    {
        var list = new List<SavedToolWindowState>();
        int order = 0;
        foreach (var item in ToolWindows)
        {
            var size = item.Id == ToolWindowIds.Explorer ? _settingsService.Current.ExplorerWidth
                : item.Id is ToolWindowIds.Search or ToolWindowIds.Analyzer or ToolWindowIds.Output or ToolWindowIds.Repl or ToolWindowIds.Debug or ToolWindowIds.Bookmarks or ToolWindowIds.StringReferences
                    ? _settingsService.Current.BottomDockHeight
                    : item.Size;
            list.Add(new SavedToolWindowState
            {
                Id = item.Id,
                Side = item.Side.ToString(),
                Visible = item.IsVisible,
                Size = size,
                Order = order++,
            });
        }
        return list;
    }

    public void SaveToolWindowLayout()
    {
        _settingsService.Current.ToolWindows = CaptureToolWindowLayout();
    }

    /// <summary>Applies command line options received on startup or forwarded by another instance.</summary>
    public async Task ApplyCommandLineOptionsAsync(AppOptions options)
    {
        if (options is null)
            return;
        if (!string.IsNullOrWhiteSpace(options.Culture))
        {
            if (CultureService.Apply(options.Culture))
            {
                _settingsService.Current.UICulture = CultureService.CurrentCode;
                OnPropertyChanged(nameof(CurrentCultureCode));
            }
            else
            {
                StatusMessage = $"Unknown culture: {options.Culture}";
                Output.Add($"Unknown culture: {options.Culture}", OutputLevel.Warning, "Application");
            }
        }
        if (!string.IsNullOrWhiteSpace(options.Theme))
        {
            if (!ApplyTheme(options.Theme))
            {
                StatusMessage = $"Unknown theme: {options.Theme}";
                Output.Add($"Unknown theme: {options.Theme}", OutputLevel.Warning, "Application");
            }
        }
        if (!string.IsNullOrWhiteSpace(options.Language))
        {
            if (DecompilerLanguageUi.TryParseLanguage(options.Language, out var parsedLanguage))
            {
                SelectedLanguageIndex = parsedLanguage.ToLanguageIndex();
                _settingsService.Current.Language = parsedLanguage.ToString();
            }
            else
            {
                StatusMessage = $"Unknown language: {options.Language}";
                Output.Add($"Unknown language: {options.Language}", OutputLevel.Warning, "Application");
            }
        }
        if (options.FullScreen is { } fullScreen)
            SetFullScreen(fullScreen);
        if (options.LoadFiles && options.Files.Count > 0)
            await OpenAssemblyPathsAsync(options.Files);
        if (options.NewTab)
            NewTab();
        foreach (var spec in options.ShowToolWindows)
            ApplyToolWindowCliSpec(spec, show: true);
        foreach (var spec in options.HideToolWindows)
            ApplyToolWindowCliSpec(spec, show: false);
        if (options.SearchFor is { Length: > 0 } searchFor)
        {
            Search.Query = searchFor;
            if (!string.IsNullOrWhiteSpace(options.SearchIn))
            {
                var scope = options.SearchIn.Trim().ToLowerInvariant() switch
                {
                    "selected" or "current" or "currentassembly" or "files" => 1,
                    "samefolder" or "folder" or "same-folder" => 2,
                    "type" or "selectedtype" => 3,
                    _ => 0,
                };
                Search.ScopeIndex = scope;
            }
            ShowBottomDock(BottomDockTab.Search);
            if (Search.SearchCommand.CanExecute(null))
                Search.SearchCommand.Execute(null);
        }
        if (options.Search is { Length: > 0 } search)
            Search.Query = search;
        if (options.Select is { Length: > 0 } select)
            await SelectByCliTextAsync(select);
        if (options.MetadataAssembly is not null)
            await OpenMetadataFromCliAsync(options.MetadataAssembly);
        if (options.ModuleAssembly is not null)
            await OpenModuleFromCliAsync(options.ModuleAssembly);
        if (options.Analyze is { Length: > 0 } analyze)
        {
            var target = FindCliNode(analyze);
            if (target is not null)
                await AnalyzeNodeAsync(target);
            else
                StatusMessage = $"Analyze target not found: {analyze}";
        }
        if (options.Find is { Length: > 0 } find)
        {
            if (ActiveDocument is { } doc)
            {
                doc.FindQuery = find;
                doc.OpenFind();
            }
            else
                StatusMessage = "Open a document before using --find.";
        }
        if (options.ExportDirectory is { Length: > 0 } export)
            await ExportToDirectoryAsync(export);
        if (options.ShowSettings)
        {
            SettingsRequestedPageKey = options.SettingsPageKey;
            SettingsRequested?.Invoke(this, EventArgs.Empty);
        }
        if (options.HasWindowsJitArguments)
        {
            var jitResult = JitDebugService.Process(options);
            foreach (var jitWarning in jitResult.Warnings)
                Output.Add(jitWarning, OutputLevel.Warning, "Application");
            foreach (var jitMessage in jitResult.Messages)
                Output.Add(jitMessage, OutputLevel.Info, "Application");
            if (jitResult.Warnings.Count > 0)
                StatusMessage = jitResult.Warnings[0];
            else if (jitResult.Messages.Count > 0)
                StatusMessage = jitResult.Messages[^1];
        }
        if (options.DebugAttachPid is { } pid || !string.IsNullOrWhiteSpace(options.DebugAttachProcess))
        {
            if (FindExtension<IDebuggerExtension>() is null)
            {
                var message = options.DebugAttachPid is { } p
                    ? $"Cannot attach to process {p}: the Debugger extension is not available."
                    : $"Cannot attach to process '{options.DebugAttachProcess}': the Debugger extension is not available.";
                StatusMessage = message;
                Output.Add(message, OutputLevel.Warning, "Application");
            }
            else
            {
                DebugAttachRequested?.Invoke(this, (options.DebugAttachPid, options.DebugAttachProcess));
            }
        }
        if (options.ShowStartupTime)
            ReportStartupTime();
        OnPropertyChanged(nameof(HasRecentFiles));
        OnPropertyChanged(nameof(HasNoRecentFiles));
    }

    private T? FindExtension<T>() where T : class, IDnSpyExtension => _extensionHost.Registry.Get<T>();

    private void ApplyToolWindowCliSpec(string spec, bool show)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return;
        var parts = spec.Split('!', 2);
        var id = parts[0].Trim();
        var item = FindToolWindow(id);
        if (item is null)
        {
            StatusMessage = $"Unknown tool window: {id}";
            return;
        }
        if (parts.Length == 2)
        {
            var loc = parts[1].Trim().ToLowerInvariant();
            var side = loc switch
            {
                "l" or "left" => ToolWindowSide.Left,
                "r" or "right" => ToolWindowSide.Right,
                "t" or "top" => ToolWindowSide.Top,
                "b" or "bottom" => ToolWindowSide.Bottom,
                _ => item.Side,
            };
            item.Side = side;
        }
        if (show)
            ShowToolWindow(item.Id);
        else
            HideToolWindow(item.Id);
    }

    private async Task SelectByCliTextAsync(string text)
    {
        var node = FindCliNode(text);
        if (node is null)
        {
            StatusMessage = $"Target not found: {text}";
            Output.Add($"Target not found: {text}", OutputLevel.Warning, "Application");
            return;
        }
        if (IsEntityNode(node))
            await OpenEntityAsync(node.Assembly, node, SelectedLanguage);
        else
            await OpenNodeAsync(node);
    }

    private AssemblyTreeNode? FindCliNode(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var normalized = text.Trim();
        foreach (var assembly in Workspace.Assemblies)
        {
            var node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                string.Equals(n.FullName, normalized, StringComparison.Ordinal) ||
                string.Equals(n.FullName, normalized.Replace("::", "."), StringComparison.Ordinal) ||
                string.Equals(n.Name, normalized, StringComparison.Ordinal));
            if (node is not null)
                return node;
            if (normalized.Contains("::", StringComparison.Ordinal))
            {
                var parts = normalized.Split("::", 2);
                var type = assembly.FindTypeNode(parts[0]);
                if (type is not null)
                {
                    var member = type.GetChildren().FirstOrDefault(c =>
                        string.Equals(c.Name, parts[1], StringComparison.Ordinal) ||
                        string.Equals(c.DisplayName, parts[1], StringComparison.Ordinal) ||
                        (c.FullName ?? "").EndsWith("::" + parts[1], StringComparison.Ordinal));
                    if (member is not null)
                        return member;
                }
            }
        }
        return null;
    }

    private async Task OpenMetadataFromCliAsync(string nameOrPath)
    {
        LoadedAssembly? assembly = null;
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            if (File.Exists(nameOrPath))
            {
                await OpenAssemblyAsync(nameOrPath, showErrors: false);
                assembly = Workspace.FindByPath(nameOrPath);
            }
            else
            {
                assembly = Workspace.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.Name, nameOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.FileName, nameOrPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        assembly ??= CurrentAssembly;
        if (assembly is not null)
            await OpenMetadataAsync(assembly);
    }

    private async Task OpenModuleFromCliAsync(string nameOrPath)
    {
        LoadedAssembly? assembly = null;
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            if (File.Exists(nameOrPath))
            {
                await OpenAssemblyAsync(nameOrPath, showErrors: false);
                assembly = Workspace.FindByPath(nameOrPath);
            }
            else
            {
                assembly = Workspace.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.Name, nameOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.FileName, nameOrPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        assembly ??= CurrentAssembly;
        if (assembly is not null)
            await OpenModuleAsync(assembly, SelectedLanguage);
    }

    public void ReportStartupTime()
    {
        if (_startupReported)
            return;
        _startupReported = true;
        var elapsed = StartupProfiler.Elapsed;
        var message = $"Startup time: {elapsed.TotalMilliseconds:0} ms";
        StatusMessage = message;
        Output.Add(message, OutputLevel.Info, "Application");
    }

    // ---------------------------------------------------------------------
    // Info bars / updates / culture / warnings
    // ---------------------------------------------------------------------

    public InfoBarItem AddInfoBar(string title, string message, string? actionText = null, ICommand? action = null,
        object? actionParameter = null, string? warningId = null, bool isError = false,
        string? secondaryActionText = null, ICommand? secondaryAction = null, object? secondaryActionParameter = null)
    {
        if (!string.IsNullOrWhiteSpace(warningId) &&
            _settingsService.Current.IgnoredUpdateWarnings.Contains(warningId, StringComparer.OrdinalIgnoreCase))
            return new InfoBarItem { IsVisible = false };
        var item = new InfoBarItem
        {
            Title = title,
            Message = message,
            ActionText = actionText,
            ActionCommand = action,
            ActionParameter = actionParameter,
            SecondaryActionText = secondaryActionText,
            SecondaryActionCommand = secondaryAction,
            SecondaryActionParameter = secondaryActionParameter,
            WarningId = warningId,
            IsError = isError,
            IconHint = isError ? "StatusError" : "StatusInformation",
            CloseCommand = DismissInfoBarCommand,
        };
        InfoBars.Add(item);
        OnPropertyChanged(nameof(HasInfoBars));
        return item;
    }

    public void DismissInfoBar(InfoBarItem? item)
    {
        if (item is null)
            return;
        InfoBars.Remove(item);
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void DismissInfoBar(string? id)
    {
        var item = InfoBars.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.Ordinal));
        if (item is not null)
            DismissInfoBar(item);
    }

    public void IgnoreUpdate(string? version)
    {
        var v = string.IsNullOrWhiteSpace(version) ? LatestAvailableUpdate?.Version : version;
        if (!string.IsNullOrWhiteSpace(v))
        {
            _settingsService.Current.IgnoredUpdateVersion = v;
            SaveSettings();
        }
        if (LatestUpdateInfoBar is not null)
        {
            InfoBars.Remove(LatestUpdateInfoBar);
            LatestUpdateInfoBar = null;
        }
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void ClearAllWarnings()
    {
        _settingsService.Current.IgnoredUpdateWarnings.Clear();
        _settingsService.Current.IgnoredUpdateVersion = "";
        foreach (var item in InfoBars.Where(b => b.WarningId is not null).ToList())
            InfoBars.Remove(item);
        SaveSettings();
        StatusMessage = "Cleared all ignored warnings.";
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void ResetIgnoredUpdates()
    {
        _settingsService.Current.IgnoredUpdateVersion = "";
        _settingsService.Current.IgnoredUpdateWarnings.Clear();
        SaveSettings();
        StatusMessage = "Reset ignored updates and warnings.";
    }

    public async Task CheckForUpdatesAsync(bool manual)
    {
        var result = await new UpdateService().CheckForUpdatesAsync();
        if (!result.Success)
        {
            var msg = $"Update check failed: {result.Error}";
            StatusMessage = msg;
            Output.Add(msg, OutputLevel.Warning, "Application");
            if (manual)
                await _dialogs.ShowMessageAsync("Check for Updates", msg, isError: true);
            return;
        }
        var info = result.Info!;
        if (!result.IsNewer)
        {
            StatusMessage = $"dnSpy Next is up to date (v{UpdateService.CurrentVersion}).";
            if (manual)
                await _dialogs.ShowMessageAsync("Check for Updates", $"You are running the latest version (v{UpdateService.CurrentVersion}).");
            return;
        }
        LatestAvailableUpdate = info;
        if (string.Equals(_settingsService.Current.IgnoredUpdateVersion, info.Version, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = $"Update v{info.Version} is available (ignored).";
            if (manual)
                await _dialogs.ShowMessageAsync("Check for Updates", $"A newer version v{info.Version} is available.\n{info.HtmlUrl}");
            return;
        }
        ShowUpdateInfoBar(info);
        if (manual)
            StatusMessage = $"Update v{info.Version} is available.";
    }

    private void ShowUpdateInfoBar(UpdateInfo info)
    {
        if (LatestUpdateInfoBar is not null)
            InfoBars.Remove(LatestUpdateInfoBar);
        LatestUpdateInfoBar = AddInfoBar(
            $"Update available: v{info.Version}",
            string.IsNullOrWhiteSpace(info.ReleaseName) ? $"A new dnSpyEx release is available ({info.TagName})." : info.ReleaseName,
            actionText: "Open Release",
            action: OpenLatestReleaseCommand,
            actionParameter: info.HtmlUrl,
            warningId: null,
            secondaryActionText: "Ignore",
            secondaryAction: IgnoreUpdateCommand,
            secondaryActionParameter: info.Version);
    }

    public void SetCulture(string? code)
    {
        var normalized = (code ?? "").Trim();
        if (CultureService.Apply(normalized))
        {
            _settingsService.Current.UICulture = CultureService.CurrentCode;
            SaveSettings();
            OnPropertyChanged(nameof(CurrentCultureCode));
            StatusMessage = string.IsNullOrEmpty(CultureService.CurrentCode)
                ? "UI language set to operating system default."
                : $"UI language set to {CultureService.CurrentCulture.NativeName}.";
        }
    }

    public Task OpenUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Task.CompletedTask;
        RequestOpenUrl?.Invoke(this, url);
        return Task.CompletedTask;
    }

    private async Task StartupTasksAsync()
    {
        if (_settingsService.Current.ShowStartupTime)
            ReportStartupTime();
        // Extension load errors surface as dismissible info bars.
        foreach (var error in _extensionHost.LoadErrors.Take(5))
        {
            AddInfoBar("Extension load error", error.Replace('\n', ' '), warningId: "extension-load:" + error.GetHashCode().ToString("X8"),
                isError: true);
        }
        if (_settingsService.Current.CheckForUpdatesOnStartup)
        {
            try { await CheckForUpdatesAsync(manual: false); }
            catch { }
        }
    }
}
