using System.Collections.ObjectModel;
using System.Windows.Input;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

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
    private bool _isActive;
    private double _size;
    private int _order;
    private ToolWindowGroupViewModel? _group;

    private string _title = "";

    public string Id { get; init; } = "";
    /// <summary>Localization key used to refresh <see cref="Title"/> when the UI culture changes.</summary>
    public string TitleKey { get; init; } = "";
    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }
    public string IconHint { get; init; } = "ModuleFile";
    public string[] Aliases { get; init; } = Array.Empty<string>();
    public string? Guid { get; init; }

    public void RefreshLocalization()
    {
        if (!string.IsNullOrWhiteSpace(TitleKey))
            Title = Localization.T(TitleKey);
    }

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

    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }

    public ToolWindowGroupViewModel? Group
    {
        get => _group;
        internal set
        {
            if (SetProperty(ref _group, value))
                OnPropertyChanged(nameof(IsTabbed));
        }
    }

    public bool IsTabbed => _group is { Items.Count: > 1 };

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

/// <summary>
/// One tool-window tab group inside a dock side. A side can host multiple split groups; every
/// group owns its own tab strip and active tool window, matching dnSpy's tool-window groups.
/// </summary>
public sealed class ToolWindowGroupViewModel : ObservableObject
{
    private ToolWindowItem? _activeItem;
    private bool _isActive;

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public ToolWindowSide Side { get; internal set; }
    public int Order { get; internal set; }
    public ObservableCollection<ToolWindowItem> Items { get; } = new();
    private double _size = 1;
    /// <summary>Relative star weight of this group inside its dock side (defaults to 1).</summary>
    public double Size
    {
        get => _size;
        set => SetProperty(ref _size, double.IsFinite(value) && value > 0 ? Math.Max(0.05, value) : 1);
    }

    public ToolWindowItem? ActiveItem
    {
        get => _activeItem;
        set
        {
            if (ReferenceEquals(_activeItem, value))
                return;
            _activeItem = value;
            foreach (var item in Items)
                item.IsActive = ReferenceEquals(item, value);
            OnPropertyChanged(nameof(ActiveItem));
            OnPropertyChanged(nameof(ActiveTitle));
            OnPropertyChanged(nameof(ActiveIconHint));
        }
    }

    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }

    public bool IsVisible => Items.Count > 0;
    public string ActiveTitle => ActiveItem?.Title ?? "";
    public string ActiveIconHint => ActiveItem?.IconHint ?? "ModuleFile";

    public void RefreshLocalization()
    {
        foreach (var item in Items)
            item.RefreshLocalization();
        OnPropertyChanged(nameof(ActiveTitle));
        OnPropertyChanged(nameof(ActiveIconHint));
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
    public const string ReplVb = "ReplVb";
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
        public const string ReplVb = "ReplVb";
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
        ["FFD1F456-DC69-46D7-8C96-858B36C57BC3"] = ToolWindowIds.Repl,
        ["C0D88168-7750-4B15-AE72-215BFE214DA5"] = ToolWindowIds.ReplVb,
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
    private bool _replVbTabVisible;
    private bool _syncingLegacyToolWindowState;

    public ObservableCollection<ToolWindowItem> ToolWindows { get; } = new();
    public ObservableCollection<ToolWindowGroupViewModel> ToolWindowGroups { get; } = new();
    public ToolWindowGroupViewModel? ActiveToolWindowGroup { get; private set; }

    public RelayCommand ToggleToolWindowCommand { get; private set; } = null!;
    public RelayCommand ShowToolWindowCommand { get; private set; } = null!;
    public RelayCommand HideToolWindowCommand { get; private set; } = null!;
    public RelayCommand HideAllToolWindowsCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowCommand { get; private set; } = null!;
    public RelayCommand NewHorizontalToolWindowGroupCommand { get; private set; } = null!;
    public RelayCommand NewVerticalToolWindowGroupCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowToNextGroupCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowToPreviousGroupCommand { get; private set; } = null!;
    public RelayCommand MoveAllToolWindowTabsToNextGroupCommand { get; private set; } = null!;
    public RelayCommand MoveAllToolWindowTabsToPreviousGroupCommand { get; private set; } = null!;
    public RelayCommand CloseToolWindowGroupCommand { get; private set; } = null!;
    public RelayCommand CloseAllToolWindowGroupsButThisCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowGroupAfterNextCommand { get; private set; } = null!;
    public RelayCommand MoveToolWindowGroupBeforePreviousCommand { get; private set; } = null!;
    public RelayCommand MergeAllToolWindowGroupsCommand { get; private set; } = null!;
    public RelayCommand UseHorizontalToolWindowGroupsCommand { get; private set; } = null!;
    public RelayCommand UseVerticalToolWindowGroupsCommand { get; private set; } = null!;

    public event EventHandler<string>? ToolWindowShown;
    public event EventHandler<string>? ToolWindowHidden;
    /// <summary>
    /// Optional merge-time content activator: return true when a registered panel handled showing
    /// the tool window id; otherwise the shell renders its built-in content.
    /// </summary>
    public Func<string, bool>? ToolWindowContentActivator { get; set; }
    public event EventHandler? ToolWindowLayoutChanged;

    private readonly Dictionary<ToolWindowSide, TabGroupOrientation> _toolWindowSideOrientations = new()
    {
        [ToolWindowSide.Left] = TabGroupOrientation.Horizontal,
        [ToolWindowSide.Right] = TabGroupOrientation.Horizontal,
        [ToolWindowSide.Top] = TabGroupOrientation.Horizontal,
        [ToolWindowSide.Bottom] = TabGroupOrientation.Horizontal,
    };

    private readonly Dictionary<ToolWindowSide, double> _toolWindowSideSizes = new()
    {
        [ToolWindowSide.Left] = 300,
        [ToolWindowSide.Right] = 300,
        [ToolWindowSide.Top] = 220,
        [ToolWindowSide.Bottom] = 300,
    };

    public bool ExplorerVisible
    {
        get => _explorerVisible;
        set
        {
            if (_explorerVisible == value)
                return;
            if (value)
                ShowToolWindow(ToolWindowIds.Explorer);
            else
                HideToolWindow(ToolWindowIds.Explorer);
        }
    }

    public bool IsSearchTabVisible
    {
        get => _searchTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Search, value);
    }

    public bool IsAnalyzerTabVisible
    {
        get => _analyzerTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Analyzer, value);
    }

    public bool IsOutputTabVisible
    {
        get => _outputTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Output, value);
    }

    public bool IsScriptingTabVisible
    {
        get => _scriptingTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Repl, value);
    }

    public bool IsDebugTabVisible
    {
        get => _debugTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Debug, value);
    }

    public bool IsBookmarksTabVisible
    {
        get => _bookmarksTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.Bookmarks, value);
    }

    public bool IsStringReferencesTabVisible
    {
        get => _stringReferencesTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.StringReferences, value);
    }

    public bool IsVisualBasicReplTabVisible
    {
        get => _replVbTabVisible;
        set => SetLegacyToolWindowVisible(ToolWindowIds.ReplVb, value);
    }

    private void SetLegacyToolWindowVisible(string id, bool visible)
    {
        if (_syncingLegacyToolWindowState)
            return;
        var item = FindToolWindow(id);
        if (item is null)
            return;
        if (item.IsVisible == visible)
        {
            SyncLegacyToolWindowProperties();
            return;
        }
        if (visible)
            ShowToolWindow(id);
        else
            HideToolWindow(id);
    }

    private static string LocalizedSideName(ToolWindowSide side) => side switch
    {
        ToolWindowSide.Left => Localization.T("Left"),
        ToolWindowSide.Right => Localization.T("Right"),
        ToolWindowSide.Top => Localization.T("Top"),
        _ => Localization.T("Bottom"),
    };

    private void InitializeShellFeatures()
    {
        ToolWindows.Clear();
        ToolWindowGroups.Clear();
        void Add(string id, string titleKey, string icon, ToolWindowSide side, int order, bool visible, params string[] aliases)
            => ToolWindows.Add(new ToolWindowItem
            {
                Id = id,
                TitleKey = titleKey,
                Title = Localization.T(titleKey),
                IconHint = icon,
                Side = side,
                IsVisible = visible,
                Order = order,
                Aliases = aliases,
            });
        Add(ToolWindowIds.Explorer, "Assembly Explorer", "Assembly", ToolWindowSide.Left, 0, true, "explorer", "assembly explorer");
        Add(ToolWindowIds.Search, "Search Results", "Search", ToolWindowSide.Bottom, 0, true, "search", "search results");
        Add(ToolWindowIds.Analyzer, "Analyzer", "ClassPublic", ToolWindowSide.Bottom, 1, true, "analyzer");
        Add(ToolWindowIds.Output, "Output", "Output", ToolWindowSide.Bottom, 2, true, "output");
        Add(ToolWindowIds.Repl, "C# Interactive", "CSInteractiveWindow", ToolWindowSide.Bottom, 3, true, "repl", "c# interactive", "scripting", "csharp interactive");
        Add(ToolWindowIds.ReplVb, "Visual Basic Interactive", "VBInteractiveWindow", ToolWindowSide.Bottom, 4, false, "repl vb", "vb interactive", "visual basic interactive", "visualbasic interactive");
        Add(ToolWindowIds.Debug, "Debug & Diagnostics", "Run", ToolWindowSide.Bottom, 5, true, "debug", "debug & diagnostics");
        Add(ToolWindowIds.Bookmarks, "Bookmarks", "Bookmark", ToolWindowSide.Bottom, 6, true, "bookmarks");
        Add(ToolWindowIds.StringReferences, "String References", "Search", ToolWindowSide.Bottom, 7, true, "string references", "stringrefs");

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
        NewHorizontalToolWindowGroupCommand = new RelayCommand(() => NewToolWindowGroup(TabGroupOrientation.Horizontal));
        NewVerticalToolWindowGroupCommand = new RelayCommand(() => NewToolWindowGroup(TabGroupOrientation.Vertical));
        MoveToolWindowToNextGroupCommand = new RelayCommand(() => MoveActiveToolWindowToAdjacentGroup(1, allTabs: false));
        MoveToolWindowToPreviousGroupCommand = new RelayCommand(() => MoveActiveToolWindowToAdjacentGroup(-1, allTabs: false));
        MoveAllToolWindowTabsToNextGroupCommand = new RelayCommand(() => MoveActiveToolWindowToAdjacentGroup(1, allTabs: true));
        MoveAllToolWindowTabsToPreviousGroupCommand = new RelayCommand(() => MoveActiveToolWindowToAdjacentGroup(-1, allTabs: true));
        CloseToolWindowGroupCommand = new RelayCommand(() => CloseToolWindowGroup(ActiveToolWindowGroup));
        CloseAllToolWindowGroupsButThisCommand = new RelayCommand(CloseAllToolWindowGroupsButThis);
        MoveToolWindowGroupAfterNextCommand = new RelayCommand(() => MoveActiveToolWindowGroupByOffset(1));
        MoveToolWindowGroupBeforePreviousCommand = new RelayCommand(() => MoveActiveToolWindowGroupByOffset(-1));
        MergeAllToolWindowGroupsCommand = new RelayCommand(MergeAllToolWindowGroups);
        UseHorizontalToolWindowGroupsCommand = new RelayCommand(() => SetToolWindowGroupOrientation(TabGroupOrientation.Horizontal));
        UseVerticalToolWindowGroupsCommand = new RelayCommand(() => SetToolWindowGroupOrientation(TabGroupOrientation.Vertical));

        RebuildToolWindowGroupsFromItems();
    }

    private void LoadToolWindowStates(AppSettings settings)
    {
        if (ToolWindows.Count == 0)
            return;
        var savedById = (settings.ToolWindows ?? new List<SavedToolWindowState>())
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Id))
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int defaultOrder = 0;
        foreach (var item in ToolWindows)
        {
            item.Side = item.Id == ToolWindowIds.Explorer ? ToolWindowSide.Left : ToolWindowSide.Bottom;
            item.IsVisible = item.Id != ToolWindowIds.ReplVb;
            item.Order = defaultOrder++;
            item.Size = 0;
            item.Group = null;
            item.IsActive = false;
            if (savedById.TryGetValue(item.Id, out var saved))
            {
                item.Side = Enum.TryParse<ToolWindowSide>(saved.Side, true, out var side) ? side : item.Side;
                item.IsVisible = saved.Visible;
                if (saved.Size > 0)
                    item.Size = saved.Size;
                item.Order = saved.Order;
            }
        }

        var savedSideOrientations = settings.ToolWindowSideOrientations ?? new Dictionary<string, string>();
        foreach (var side in new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom })
        {
            _toolWindowSideOrientations[side] = TabGroupOrientation.Horizontal;
            if (savedSideOrientations.TryGetValue(side.ToString(), out var explicitOrientation) &&
                Enum.TryParse<TabGroupOrientation>(explicitOrientation, true, out var parsedExplicit))
            {
                _toolWindowSideOrientations[side] = parsedExplicit;
                continue;
            }
            var savedOrientation = savedById.Values
                .Where(s => !string.IsNullOrWhiteSpace(s.Orientation))
                .Where(s => Enum.TryParse<ToolWindowSide>(s.Side, true, out var parsedSide) && parsedSide == side)
                .Select(s => s.Orientation)
                .FirstOrDefault(o => Enum.TryParse<TabGroupOrientation>(o, true, out _));
            if (savedOrientation is not null && Enum.TryParse<TabGroupOrientation>(savedOrientation, true, out var orientation))
                _toolWindowSideOrientations[side] = orientation;
        }

        // Left/right dock widths are independent settings. Older profiles only persisted
        // ExplorerWidth; when the new left width is still at its default, migrate that value.
        var leftWidth = settings.LeftDockWidth > 0 ? settings.LeftDockWidth : 300;
        if (Math.Abs(settings.LeftDockWidth - 300) < 0.01 &&
            settings.ExplorerWidth > 0 && Math.Abs(settings.ExplorerWidth - 280) > 0.01)
        {
            leftWidth = settings.ExplorerWidth;
        }
        var rightWidth = settings.RightDockWidth > 0 ? settings.RightDockWidth : 280;
        _toolWindowSideSizes[ToolWindowSide.Left] = Math.Max(60, leftWidth);
        _toolWindowSideSizes[ToolWindowSide.Right] = Math.Max(60, rightWidth);
        _toolWindowSideSizes[ToolWindowSide.Top] = settings.TopDockHeight > 0 ? settings.TopDockHeight : 220;
        _toolWindowSideSizes[ToolWindowSide.Bottom] = settings.BottomDockHeight > 0 ? settings.BottomDockHeight : 300;
        foreach (var side in new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom })
        {
            var sized = ToolWindows
                .Where(t => t.Side == side && savedById.TryGetValue(t.Id, out var savedState) && savedState.Size > 0)
                .ToList();
            if (sized.Count == 0)
                continue;
            var chosen = sized.FirstOrDefault(t => t.IsVisible) ?? sized[0];
            _toolWindowSideSizes[side] = Math.Max(60, chosen.Size);
        }
        foreach (var item in ToolWindows)
            item.Size = GetToolWindowSideSize(item.Side);

        RebuildToolWindowGroupsFromItems(savedById);
        SyncLegacyToolWindowProperties();
        NotifyToolWindowLayoutChanged();
    }

    private void RebuildToolWindowGroupsFromItems(Dictionary<string, SavedToolWindowState>? savedById = null)
    {
        ToolWindowGroups.Clear();
        ActiveToolWindowGroup = null;
        var visibleItems = ToolWindows.Where(t => t.IsVisible).ToList();
        bool hasSavedGroups = savedById is not null &&
            savedById.Values.Any(s => s is not null &&
                (s.GroupIndex > 0 || s.GroupOrder > 0 || s.IsActive || s.GroupActive || Math.Abs(s.GroupSize - 1) > 0.001));
        ToolWindowGroupViewModel? savedActiveGroup = null;
        ToolWindowGroupViewModel? fallbackBottomGroup = null;
        foreach (var side in new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom })
        {
            var sideItems = visibleItems.Where(t => t.Side == side).OrderBy(t => t.Order).ToList();
            if (sideItems.Count == 0)
                continue;

            ToolWindowGroupViewModel CreateGroup(int order, double size)
            {
                var g = new ToolWindowGroupViewModel { Side = side, Order = order, Size = size };
                ToolWindowGroups.Add(g);
                return g;
            }

            if (hasSavedGroups && savedById is not null)
            {
                var indexed = sideItems.Select(item =>
                {
                    savedById.TryGetValue(item.Id, out var saved);
                    int groupIndex = saved is not null ? Math.Max(0, saved.GroupIndex) : 0;
                    int groupOrder = saved is not null && saved.GroupOrder >= 0 ? saved.GroupOrder : groupIndex;
                    return (Item: item, GroupIndex: groupIndex, GroupOrder: groupOrder, Saved: saved);
                }).ToList();
                var groupKeys = indexed
                    .GroupBy(x => x.GroupIndex)
                    .Select(g => (
                        GroupIndex: g.Key,
                        GroupOrder: g.Min(x => x.GroupOrder),
                        GroupSize: g.Select(x => x.Saved?.GroupSize ?? 1).FirstOrDefault(size => size > 0)))
                    .OrderBy(x => x.GroupOrder)
                    .ThenBy(x => x.GroupIndex)
                    .ToList();
                int order = 0;
                foreach (var key in groupKeys)
                {
                    var group = CreateGroup(order++, key.GroupSize > 0 ? key.GroupSize : 1);
                    foreach (var entry in indexed.Where(x => x.GroupIndex == key.GroupIndex))
                    {
                        group.Items.Add(entry.Item);
                        entry.Item.Group = group;
                    }
                    var activeItem = group.Items.FirstOrDefault(i => savedById.TryGetValue(i.Id, out var state) && state.IsActive)
                        ?? group.Items.FirstOrDefault();
                    group.ActiveItem = activeItem;
                    if (activeItem is not null)
                        activeItem.IsActive = true;
                    if (group.Items.Any(i => savedById.TryGetValue(i.Id, out var state) && state.GroupActive))
                        savedActiveGroup = group;
                    if (side == ToolWindowSide.Bottom)
                        fallbackBottomGroup ??= group;
                }
            }
            else
            {
                var group = CreateGroup(0, 1);
                foreach (var item in sideItems)
                {
                    group.Items.Add(item);
                    item.Group = group;
                }
                group.ActiveItem = group.Items.FirstOrDefault();
                if (side == ToolWindowSide.Bottom)
                    fallbackBottomGroup ??= group;
            }
        }
        ActiveToolWindowGroup = savedActiveGroup ?? fallbackBottomGroup ?? ToolWindowGroups.FirstOrDefault();
        NormalizeToolWindowOrders();
        UpdateGroupActivation();
    }

    /// <summary>Renumbers group and item Order values so saved item order matches the current group order.</summary>
    private void NormalizeToolWindowOrders()
    {
        foreach (var side in new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom })
        {
            int next = 0;
            var groups = ToolWindowGroups.Where(g => g.Side == side && g.Items.Count > 0).OrderBy(g => g.Order).ToList();
            for (int i = 0; i < groups.Count; i++)
            {
                groups[i].Order = i;
                foreach (var item in groups[i].Items)
                    item.Order = next++;
            }
            var grouped = new HashSet<ToolWindowItem>(groups.SelectMany(g => g.Items));
            foreach (var item in ToolWindows.Where(t => t.Side == side && !grouped.Contains(t)).OrderBy(t => t.Order))
                item.Order = next++;
        }
    }

    private void UpdateGroupActivation()
    {
        foreach (var group in ToolWindowGroups)
        {
            group.IsActive = ReferenceEquals(group, ActiveToolWindowGroup);
            if (group.ActiveItem is null || !group.Items.Contains(group.ActiveItem))
                group.ActiveItem = group.Items.FirstOrDefault();
            foreach (var item in group.Items)
                item.IsActive = ReferenceEquals(item, group.ActiveItem);
        }
        foreach (var item in ToolWindows.Where(t => t.Group is null))
            item.IsActive = false;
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

    public IReadOnlyList<ToolWindowGroupViewModel> GetToolWindowGroups(ToolWindowSide side) =>
        ToolWindowGroups.Where(g => g.Side == side && g.Items.Count > 0).OrderBy(g => g.Order).ToList();

    public TabGroupOrientation GetToolWindowSideOrientation(ToolWindowSide side) =>
        _toolWindowSideOrientations.TryGetValue(side, out var orientation) ? orientation : TabGroupOrientation.Horizontal;

    public double GetToolWindowSideSize(ToolWindowSide side) =>
        _toolWindowSideSizes.TryGetValue(side, out var size) ? size : 300;

    public void SetToolWindowSideSize(ToolWindowSide side, double size, bool notifyLayout = true)
    {
        if (!double.IsFinite(size) || size <= 0)
            return;
        double clamped = Math.Max(60, size);
        if (_toolWindowSideSizes.TryGetValue(side, out var existing) && Math.Abs(existing - clamped) < 0.01)
            return;
        _toolWindowSideSizes[side] = clamped;
        if (notifyLayout)
            NotifyToolWindowLayoutChanged();
    }

    /// <summary>Sets the relative star weight of one tool-window group inside its dock side.</summary>
    public void SetToolWindowGroupSize(ToolWindowGroupViewModel? group, double size)
    {
        if (group is null || !ToolWindowGroups.Contains(group) || !double.IsFinite(size) || size <= 0)
            return;
        group.Size = size;
    }

    /// <summary>Refreshes localized tool-window titles and group headers after a UI culture change.</summary>
    public void RefreshToolWindowLocalization()
    {
        foreach (var item in ToolWindows)
            item.RefreshLocalization();
        foreach (var group in ToolWindowGroups)
            group.RefreshLocalization();
        OnPropertyChanged(nameof(DockHeaderTitle));
        OnPropertyChanged(nameof(ActiveToolWindowGroup));
    }

    /// <summary>Copies the live dock side sizes into persisted settings (ExplorerWidth mirrors the left dock).</summary>
    public void SyncDockSizesToSettings()
    {
        var settings = _settingsService.Current;
        var left = GetToolWindowSideSize(ToolWindowSide.Left);
        var right = GetToolWindowSideSize(ToolWindowSide.Right);
        var bottom = GetToolWindowSideSize(ToolWindowSide.Bottom);
        var top = GetToolWindowSideSize(ToolWindowSide.Top);
        if (double.IsFinite(left) && left >= 60)
        {
            settings.LeftDockWidth = left;
            settings.ExplorerWidth = left;
        }
        if (double.IsFinite(right) && right >= 60)
            settings.RightDockWidth = right;
        if (double.IsFinite(bottom) && bottom >= 60)
            settings.BottomDockHeight = bottom;
        if (double.IsFinite(top) && top >= 60)
            settings.TopDockHeight = top;
    }

    public ToolWindowItem? ActiveToolWindow
    {
        get
        {
            if (ActiveToolWindowGroup?.ActiveItem is { IsVisible: true } active)
                return active;
            var fallback = FindToolWindow(SelectedBottomTabToId(SelectedBottomTab));
            return fallback is { IsVisible: true } ? fallback : null;
        }
    }

    private static string SelectedBottomTabToId(BottomDockTab tab) => tab switch
    {
        BottomDockTab.Search => ToolWindowIds.Search,
        BottomDockTab.Analyzer => ToolWindowIds.Analyzer,
        BottomDockTab.Output => ToolWindowIds.Output,
        BottomDockTab.Scripting => ToolWindowIds.Repl,
        BottomDockTab.Debug => ToolWindowIds.Debug,
        BottomDockTab.Bookmarks => ToolWindowIds.Bookmarks,
        BottomDockTab.StringSearcher => ToolWindowIds.StringReferences,
        _ => ToolWindowIds.Output,
    };

    private bool IsBottomTabVisible(BottomDockTab tab)
    {
        var item = FindToolWindow(SelectedBottomTabToId(tab));
        return item?.IsVisible == true && item.Side == ToolWindowSide.Bottom;
    }

    private static BottomDockTab? BottomTabForId(string id) => id switch
    {
        ToolWindowIds.Search => BottomDockTab.Search,
        ToolWindowIds.Analyzer => BottomDockTab.Analyzer,
        ToolWindowIds.Output => BottomDockTab.Output,
        ToolWindowIds.Repl => BottomDockTab.Scripting,
        ToolWindowIds.Debug => BottomDockTab.Debug,
        ToolWindowIds.Bookmarks => BottomDockTab.Bookmarks,
        ToolWindowIds.StringReferences => BottomDockTab.StringSearcher,
        _ => null,
    };

    private ToolWindowGroupViewModel GetOrCreateToolWindowGroup(ToolWindowSide side)
    {
        var existing = ActiveToolWindowGroup is { } active && active.Side == side && active.Items.Count > 0
            ? active
            : GetToolWindowGroups(side).FirstOrDefault();
        if (existing is not null)
            return existing;
        var groups = GetToolWindowGroups(side);
        var group = new ToolWindowGroupViewModel { Side = side, Order = groups.Count == 0 ? 0 : groups.Max(g => g.Order) + 1 };
        ToolWindowGroups.Add(group);
        return group;
    }

    private void AddToolWindowToGroup(ToolWindowGroupViewModel group, ToolWindowItem item, int? insertIndex = null)
    {
        if (ReferenceEquals(item.Group, group))
            return;
        if (item.Group is { } oldGroup)
            RemoveItemFromGroupCore(oldGroup, item);
        item.Group = group;
        int index = insertIndex ?? group.Items.Count;
        index = Math.Clamp(index, 0, group.Items.Count);
        group.Items.Insert(index, item);
        item.IsVisible = true;
        OnPropertyChanged(nameof(ToolWindowGroups));
    }

    private void RemoveItemFromGroupCore(ToolWindowGroupViewModel group, ToolWindowItem item)
    {
        group.Items.Remove(item);
        if (!ReferenceEquals(item.Group, group))
            return;
        item.Group = null;
        if (ReferenceEquals(group.ActiveItem, item))
            group.ActiveItem = group.Items.FirstOrDefault();
        if (group.Items.Count == 0 && ToolWindowGroups.Contains(group))
        {
            bool wasActive = ReferenceEquals(ActiveToolWindowGroup, group);
            ToolWindowGroups.Remove(group);
            if (wasActive)
                ActiveToolWindowGroup = GetToolWindowGroups(group.Side).FirstOrDefault() ?? ToolWindowGroups.FirstOrDefault();
        }
    }

    public void ShowToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null)
        {
            StatusMessage = string.Format(Localization.T("Unknown tool window: {0}"), id);
            return;
        }
        var group = item.Group ?? GetOrCreateToolWindowGroup(item.Side);
        if (item.Group is null)
            AddToolWindowToGroup(group, item);
        item.IsVisible = true;
        group.ActiveItem = item;
        ActiveToolWindowGroup = group;
        NormalizeToolWindowOrders();
        SyncLegacyToolWindowProperties();
        if (item.Id == ToolWindowIds.Repl)
            SendToCSharpRepl();
        else if (item.Id == ToolWindowIds.ReplVb)
            SendToVisualBasicRepl();
        if (item.Id == ToolWindowIds.Debug && DebugProcesses.Count == 0)
            RefreshProcesses();
        if (item.Id == ToolWindowIds.StringReferences)
        {
            StringSearcher.SetScopeFromSelection();
            if (!StringSearcher.HasSearched)
                _ = StringSearcher.StartSearchIfNotStartedAsync();
        }
        ToolWindowShown?.Invoke(this, item.Id);
        NotifyToolWindowLayoutChanged();
    }

    public void HideToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null || !item.IsVisible)
            return;
        var group = item.Group;
        if (group is not null)
            RemoveItemFromGroupCore(group, item);
        item.IsVisible = false;
        item.IsActive = false;
        if (item.Id == ToolWindowIds.Search)
            Search.OnToolWindowHidden();
        if (ActiveToolWindowGroup is null)
            ActiveToolWindowGroup = ToolWindowGroups.FirstOrDefault();
        NormalizeToolWindowOrders();
        UpdateGroupActivation();
        SyncLegacyToolWindowProperties();
        ToolWindowHidden?.Invoke(this, item.Id);
        NotifyToolWindowLayoutChanged();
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
        bool hadSearchVisible = FindToolWindow(ToolWindowIds.Search)?.IsVisible == true;
        foreach (var item in ToolWindows)
        {
            item.IsVisible = false;
            item.Group = null;
            item.IsActive = false;
        }
        if (hadSearchVisible)
            Search.OnToolWindowHidden();
        ToolWindowGroups.Clear();
        ActiveToolWindowGroup = null;
        SyncLegacyToolWindowProperties();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveToolWindow(string? id, ToolWindowSide side)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        bool wasVisible = item.IsVisible;
        var oldGroup = item.Group;
        if (oldGroup is not null)
            RemoveItemFromGroupCore(oldGroup, item);
        if (oldGroup is not null && oldGroup.Items.Count == 0)
            ToolWindowGroups.Remove(oldGroup);
        item.Side = side;
        item.Order = ToolWindows.Where(t => t.Side == side).Select(t => t.Order).DefaultIfEmpty(-1).Max() + 1;
        if (wasVisible || item.IsVisible)
        {
            var target = GetOrCreateToolWindowGroup(side);
            AddToolWindowToGroup(target, item);
            target.ActiveItem = item;
            ActiveToolWindowGroup = target;
            item.IsVisible = true;
        }
        NormalizeToolWindowOrders();
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = string.Format(Localization.T("Moved {0} to {1}."), item.Title, LocalizedSideName(side));
    }

    public void MoveToolWindowGroup(ToolWindowGroupViewModel? group, ToolWindowSide side)
    {
        if (group is null || !ToolWindowGroups.Contains(group) || group.Side == side)
            return;
        var items = group.Items.ToList();
        if (items.Count == 0)
            return;
        var active = group.ActiveItem ?? items[0];
        var target = GetOrCreateToolWindowGroup(side);
        foreach (var item in items)
        {
            RemoveItemFromGroupCore(group, item);
            item.Side = side;
            item.Order = ToolWindows.Where(t => t.Side == side).Select(t => t.Order).DefaultIfEmpty(-1).Max() + 1;
            AddToolWindowToGroup(target, item);
        }
        if (ToolWindowGroups.Contains(group))
            ToolWindowGroups.Remove(group);
        target.ActiveItem = active;
        ActiveToolWindowGroup = target;
        NormalizeToolWindowOrders();
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = string.Format(Localization.T("Moved tool window group to {0}."), LocalizedSideName(side));
    }

    public void ActivateToolWindow(string? id)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        if (!item.IsVisible || item.Group is null)
        {
            ShowToolWindow(id);
            return;
        }
        ActivateToolWindowItem(item);
    }

    public void ActivateToolWindowItem(ToolWindowItem item)
    {
        if (item.Group is not { } group)
            return;
        group.ActiveItem = item;
        ActiveToolWindowGroup = group;
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        if (item.Id == ToolWindowIds.Repl)
            SendToCSharpRepl();
        else if (item.Id == ToolWindowIds.ReplVb)
            SendToVisualBasicRepl();
        if (item.Id == ToolWindowIds.Debug && DebugProcesses.Count == 0)
            RefreshProcesses();
        if (item.Id == ToolWindowIds.StringReferences)
        {
            StringSearcher.SetScopeFromSelection();
            if (!StringSearcher.HasSearched)
                _ = StringSearcher.StartSearchIfNotStartedAsync();
        }
        NoteActiveToolWindow(item);
        NotifyToolWindowLayoutChanged();
    }

    public void ActivateToolWindowGroup(ToolWindowGroupViewModel? group)
    {
        if (group is null || !ToolWindowGroups.Contains(group))
            return;
        ActiveToolWindowGroup = group;
        UpdateGroupActivation();
        SyncLegacyToolWindowProperties();
        NotifyToolWindowLayoutChanged();
    }

    private void NoteActiveToolWindow(ToolWindowItem item)
    {
        if (item.Side == ToolWindowSide.Bottom && BottomTabForId(item.Id) is { } tab && _selectedBottomTab != tab)
        {
            _selectedBottomTab = tab;
            RaiseBottomTabProperties();
        }
    }

    public void NewToolWindowGroup(TabGroupOrientation orientation)
    {
        var group = ActiveToolWindowGroup;
        var item = group?.ActiveItem;
        if (group is null || item is null || !ToolWindowGroups.Contains(group))
            return;
        var side = group.Side;
        _toolWindowSideOrientations[side] = orientation;
        RemoveItemFromGroupCore(group, item);
        var sideGroups = GetToolWindowGroups(side);
        int order = sideGroups.Count == 0 ? 0 : sideGroups.Max(g => g.Order) + 1;
        var newGroup = new ToolWindowGroupViewModel { Side = side, Order = order };
        ToolWindowGroups.Add(newGroup);
        AddToolWindowToGroup(newGroup, item);
        newGroup.ActiveItem = item;
        ActiveToolWindowGroup = newGroup;
        NormalizeToolWindowOrders();
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = orientation == TabGroupOrientation.Vertical
            ? Localization.T("Created a new vertical tool window tab group.")
            : Localization.T("Created a new horizontal tool window tab group.");
    }

    private void MoveActiveToolWindowToAdjacentGroup(int offset, bool allTabs)
    {
        var group = ActiveToolWindowGroup;
        if (group is null || !ToolWindowGroups.Contains(group))
            return;
        var side = group.Side;
        var groups = GetToolWindowGroups(side).ToList();
        int index = groups.IndexOf(group);
        int targetIndex = index + offset;
        if (index < 0 || targetIndex < 0 || targetIndex >= groups.Count)
            return;
        var target = groups[targetIndex];
        if (allTabs)
        {
            var items = group.Items.ToList();
            var active = group.ActiveItem ?? items.FirstOrDefault();
            foreach (var item in items)
            {
                RemoveItemFromGroupCore(group, item);
                AddToolWindowToGroup(target, item);
            }
            if (ToolWindowGroups.Contains(group))
                ToolWindowGroups.Remove(group);
            target.ActiveItem = active;
            ActiveToolWindowGroup = target;
        }
        else
        {
            var item = group.ActiveItem;
            if (item is null)
                return;
            RemoveItemFromGroupCore(group, item);
            AddToolWindowToGroup(target, item);
            target.ActiveItem = item;
            ActiveToolWindowGroup = target;
        }
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = allTabs ? Localization.T("Moved all tool window tabs to the adjacent tab group.") : Localization.T("Moved tool window to the adjacent tab group.");
    }

    private void MoveActiveToolWindowGroupByOffset(int offset)
    {
        var group = ActiveToolWindowGroup;
        if (group is null || !ToolWindowGroups.Contains(group))
            return;
        var groups = GetToolWindowGroups(group.Side).ToList();
        int index = groups.IndexOf(group);
        int targetIndex = index + offset;
        if (index < 0 || targetIndex < 0 || targetIndex >= groups.Count)
            return;
        var target = groups[targetIndex];
        MoveToolWindowGroupRelative(target, after: offset > 0);
    }

    public void MoveToolWindowGroupRelative(ToolWindowGroupViewModel? target, bool after)
    {
        var moving = ActiveToolWindowGroup;
        if (target is null || moving is null || ReferenceEquals(target, moving) ||
            !ToolWindowGroups.Contains(target) || !ToolWindowGroups.Contains(moving) || target.Side != moving.Side)
            return;
        var groups = GetToolWindowGroups(moving.Side).ToList();
        groups.Remove(moving);
        int targetIndex = groups.IndexOf(target);
        if (targetIndex < 0)
            return;
        int newIndex = after ? targetIndex + 1 : targetIndex;
        groups.Insert(Math.Clamp(newIndex, 0, groups.Count), moving);
        for (int i = 0; i < groups.Count; i++)
            groups[i].Order = i;
        NormalizeToolWindowOrders();
        OnPropertyChanged(nameof(ToolWindowGroups));
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = after ? Localization.T("Moved tool window group after target group.") : Localization.T("Moved tool window group before target group.");
    }

    public void CloseToolWindowGroup(ToolWindowGroupViewModel? group)
    {
        group ??= ActiveToolWindowGroup;
        if (group is null || !ToolWindowGroups.Contains(group))
            return;
        var items = group.Items.ToList();
        bool hadSearchVisible = items.Any(i => i.Id == ToolWindowIds.Search && i.IsVisible);
        foreach (var item in items)
        {
            RemoveItemFromGroupCore(group, item);
            item.IsVisible = false;
            item.IsActive = false;
        }
        if (hadSearchVisible)
            Search.OnToolWindowHidden();
        if (ToolWindowGroups.Contains(group))
            ToolWindowGroups.Remove(group);
        if (ReferenceEquals(ActiveToolWindowGroup, group))
            ActiveToolWindowGroup = ToolWindowGroups.FirstOrDefault();
        NormalizeToolWindowOrders();
        UpdateGroupActivation();
        SyncLegacyToolWindowProperties();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = Localization.T("Closed tool window group.");
    }

    public void CloseAllToolWindowGroupsButThis()
    {
        var active = ActiveToolWindowGroup;
        if (active is null)
            return;
        foreach (var group in ToolWindowGroups.Where(g => !ReferenceEquals(g, active)).ToList())
            CloseToolWindowGroup(group);
        ActiveToolWindowGroup = active;
        UpdateGroupActivation();
        SyncLegacyToolWindowProperties();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = Localization.T("Closed all other tool window groups.");
    }

    public void MergeAllToolWindowGroups()
    {
        var active = ActiveToolWindowGroup;
        if (active is null)
            return;
        var side = active.Side;
        var others = ToolWindowGroups.Where(g => g.Side == side && !ReferenceEquals(g, active)).ToList();
        if (others.Count == 0)
            return;
        var activeItem = active.ActiveItem;
        foreach (var other in others)
        {
            foreach (var item in other.Items.ToList())
            {
                RemoveItemFromGroupCore(other, item);
                AddToolWindowToGroup(active, item);
            }
            if (ToolWindowGroups.Contains(other))
                ToolWindowGroups.Remove(other);
        }
        active.ActiveItem = activeItem ?? active.Items.FirstOrDefault();
        ActiveToolWindowGroup = active;
        NormalizeToolWindowOrders();
        UpdateGroupActivation();
        SyncLegacyToolWindowProperties();
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = Localization.T("Merged all tool window tab groups.");
    }

    public void SetToolWindowGroupOrientation(TabGroupOrientation orientation)
    {
        var side = ActiveToolWindowGroup?.Side ?? ToolWindowSide.Bottom;
        if (_toolWindowSideOrientations[side] == orientation)
            return;
        _toolWindowSideOrientations[side] = orientation;
        NotifyToolWindowLayoutChanged();
        StatusMessage = orientation == TabGroupOrientation.Vertical
            ? Localization.T("Using vertical tool window tab groups.")
            : Localization.T("Using horizontal tool window tab groups.");
    }

    /// <summary>
    /// Moves a tool-window tab into <paramref name="targetGroup"/> (optionally inserting it before
    /// <paramref name="insertBefore"/>). Used by tab drag-and-drop and keeps the same invariants as
    /// the docking context-menu commands.
    /// </summary>
    public bool MoveToolWindowTab(ToolWindowItem? item, ToolWindowGroupViewModel? targetGroup, ToolWindowItem? insertBefore = null, bool activate = true)
    {
        if (item is null || targetGroup is null)
            return false;
        if (!ToolWindows.Contains(item) || !ToolWindowGroups.Contains(targetGroup))
            return false;
        var sourceGroup = item.Group;
        if (sourceGroup is null || !ToolWindowGroups.Contains(sourceGroup))
            return false;
        if (insertBefore is not null && ReferenceEquals(insertBefore, item))
            return false;
        bool sameGroup = ReferenceEquals(sourceGroup, targetGroup);
        if (sameGroup && insertBefore is null)
            return false;
        if (insertBefore is not null && !targetGroup.Items.Contains(insertBefore))
            insertBefore = null;

        if (sameGroup)
        {
            int oldIndex = sourceGroup.Items.IndexOf(item);
            int targetIndex = insertBefore is not null ? sourceGroup.Items.IndexOf(insertBefore) : sourceGroup.Items.Count;
            if (oldIndex < 0)
                return false;
            sourceGroup.Items.RemoveAt(oldIndex);
            if (targetIndex > oldIndex)
                targetIndex--;
            targetIndex = Math.Clamp(targetIndex, 0, sourceGroup.Items.Count);
            sourceGroup.Items.Insert(targetIndex, item);
            if (activate)
            {
                sourceGroup.ActiveItem = item;
                ActiveToolWindowGroup = sourceGroup;
            }
            NormalizeToolWindowOrders();
            SyncLegacyToolWindowProperties();
            UpdateGroupActivation();
            NotifyToolWindowLayoutChanged();
            StatusMessage = Localization.T("Reordered tool window tab.");
            return true;
        }

        int insertIndex = insertBefore is not null ? targetGroup.Items.IndexOf(insertBefore) : targetGroup.Items.Count;
        if (insertIndex < 0)
            insertIndex = targetGroup.Items.Count;
        RemoveItemFromGroupCore(sourceGroup, item);
        item.Side = targetGroup.Side;
        AddToolWindowToGroup(targetGroup, item, insertIndex);
        if (activate)
        {
            targetGroup.ActiveItem = item;
            ActiveToolWindowGroup = targetGroup;
        }
        NormalizeToolWindowOrders();
        SyncLegacyToolWindowProperties();
        UpdateGroupActivation();
        NoteActiveToolWindow(item);
        NotifyToolWindowLayoutChanged();
        StatusMessage = Localization.T("Moved tool window tab.");
        return true;
    }

    public void SelectNextVisibleBottomTab()
    {
        foreach (var tab in Enum.GetValues<BottomDockTab>())
        {
            if (!IsBottomTabVisible(tab))
                continue;
            SelectedBottomTab = tab;
            IsBottomDockVisible = true;
            return;
        }
    }

    private void ReconcileBottomTabSelection()
    {
        if (IsBottomTabVisible(SelectedBottomTab))
            return;
        foreach (var tab in Enum.GetValues<BottomDockTab>())
        {
            if (!IsBottomTabVisible(tab))
                continue;
            _selectedBottomTab = tab;
            RaiseBottomTabProperties();
            return;
        }
    }

    private void SyncLegacyToolWindowProperties()
    {
        _syncingLegacyToolWindowState = true;
        try
        {
            bool Get(string id) => FindToolWindow(id)?.IsVisible ?? false;
            _explorerVisible = Get(ToolWindowIds.Explorer);
            _searchTabVisible = Get(ToolWindowIds.Search);
            _analyzerTabVisible = Get(ToolWindowIds.Analyzer);
            _outputTabVisible = Get(ToolWindowIds.Output);
            _scriptingTabVisible = Get(ToolWindowIds.Repl);
            _replVbTabVisible = Get(ToolWindowIds.ReplVb);
            _debugTabVisible = Get(ToolWindowIds.Debug);
            _bookmarksTabVisible = Get(ToolWindowIds.Bookmarks);
            _stringReferencesTabVisible = Get(ToolWindowIds.StringReferences);
            OnPropertyChanged(nameof(ExplorerVisible));
            OnPropertyChanged(nameof(IsSearchTabVisible));
            OnPropertyChanged(nameof(IsAnalyzerTabVisible));
            OnPropertyChanged(nameof(IsOutputTabVisible));
            OnPropertyChanged(nameof(IsScriptingTabVisible));
            OnPropertyChanged(nameof(IsVisualBasicReplTabVisible));
            OnPropertyChanged(nameof(IsDebugTabVisible));
            OnPropertyChanged(nameof(IsBookmarksTabVisible));
            OnPropertyChanged(nameof(IsStringReferencesTabVisible));
            if (!IsBottomTabVisible(SelectedBottomTab))
            {
                foreach (var tab in Enum.GetValues<BottomDockTab>())
                {
                    if (!IsBottomTabVisible(tab))
                        continue;
                    _selectedBottomTab = tab;
                    RaiseBottomTabProperties();
                    break;
                }
            }
            OnPropertyChanged(nameof(IsBottomDockVisible));
            OnPropertyChanged(nameof(DockHeaderTitle));
            OnPropertyChanged(nameof(ActiveToolWindowGroup));
        }
        finally
        {
            _syncingLegacyToolWindowState = false;
        }
    }

    private void RaiseBottomTabProperties()
    {
        OnPropertyChanged(nameof(SelectedBottomTab));
        OnPropertyChanged(nameof(IsSearchTabActive));
        OnPropertyChanged(nameof(IsAnalyzerTabActive));
        OnPropertyChanged(nameof(IsOutputTabActive));
        OnPropertyChanged(nameof(IsScriptingTabActive));
        OnPropertyChanged(nameof(IsDebugTabActive));
        OnPropertyChanged(nameof(IsBookmarksTabActive));
        OnPropertyChanged(nameof(IsStringSearcherTabActive));
        OnPropertyChanged(nameof(DockHeaderTitle));
    }

    private void NotifyToolWindowLayoutChanged()
    {
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<SavedToolWindowState> CaptureToolWindowLayout()
    {
        var list = new List<SavedToolWindowState>();
        var typOrder = ToolWindows.Select((item, index) => (item, index)).ToDictionary(p => p.item, p => p.index);
        foreach (var item in ToolWindows.OrderBy(t => typOrder[t]))
        {
            var side = item.Side;
            var sideGroups = GetToolWindowGroups(side);
            var group = item.Group is not null && ToolWindowGroups.Contains(item.Group) ? item.Group : null;
            var sameSideAll = ToolWindowGroups.Where(g => g.Side == side).OrderBy(g => g.Order).ToList();
            int groupIndex = group is not null ? Math.Max(0, sameSideAll.IndexOf(group)) : 0;
            var size = GetToolWindowSideSize(side);
            list.Add(new SavedToolWindowState
            {
                Id = item.Id,
                Side = side.ToString(),
                Visible = item.IsVisible,
                Size = size,
                Order = item.Order,
                GroupIndex = groupIndex,
                GroupOrder = group is not null ? group.Order : 0,
                Orientation = GetToolWindowSideOrientation(side).ToString(),
                GroupSize = group is not null && group.Size > 0 ? group.Size : 1,
                IsActive = group is not null && ReferenceEquals(group.ActiveItem, item),
                GroupActive = group is not null && ReferenceEquals(ActiveToolWindowGroup, group),
            });
        }
        return list;
    }

    public void SaveToolWindowLayout()
    {
        _settingsService.Current.ToolWindows = CaptureToolWindowLayout();
        _settingsService.Current.ToolWindowSideOrientations = CaptureToolWindowSideOrientations();
        SyncDockSizesToSettings();
    }

    public Dictionary<string, string> CaptureToolWindowSideOrientations() =>
        new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom }
            .ToDictionary(side => side.ToString(), side => GetToolWindowSideOrientation(side).ToString());

    /// <summary>Registers an extension-provided tool window/panel in the docking model (hidden until shown).</summary>
    public ToolWindowItem EnsureExtensionToolWindow(string id, string title, string location, string? iconHint = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Tool window id is required.", nameof(id));
        var existing = FindToolWindow(id);
        if (existing is not null)
            return existing;
        var side = Enum.TryParse<ToolWindowSide>(location, true, out var parsed) ? parsed : ToolWindowSide.Bottom;
        var item = new ToolWindowItem
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(title) ? id : title,
            IconHint = string.IsNullOrWhiteSpace(iconHint) ? "ModuleFile" : iconHint!,
            Side = side,
            IsVisible = false,
            Order = ToolWindows.Where(t => t.Side == side).Select(t => t.Order).DefaultIfEmpty(-1).Max() + 1,
            Size = GetToolWindowSideSize(side),
        };
        ToolWindows.Add(item);
        return item;
    }

    public void RemoveExtensionToolWindow(string id)
    {
        var item = FindToolWindow(id);
        if (item is null)
            return;
        if (item.IsVisible)
            HideToolWindow(id);
        ToolWindows.Remove(item);
        ToolWindowLayoutChanged?.Invoke(this, EventArgs.Empty);
    }
}
