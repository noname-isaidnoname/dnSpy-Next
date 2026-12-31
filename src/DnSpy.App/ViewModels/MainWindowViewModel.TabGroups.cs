using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>Layout orientation of split tab groups. Horizontal stacks groups top/bottom; vertical side-by-side.</summary>
public enum TabGroupOrientation
{
    Horizontal,
    Vertical,
}

/// <summary>
/// One tab group inside the document area. Each group owns its tab list, active document and
/// navigation history so split views operate independently while sharing document state.
/// </summary>
public sealed class TabGroupViewModel : ObservableObject
{
    private CodeDocumentViewModel? _activeDocument;
    private bool _isActive;

    public ObservableCollection<CodeDocumentViewModel> Documents { get; } = new();
    public CodeDocumentViewModel? ActiveDocument => _activeDocument;
    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }
    public bool IsWelcomeVisible => _activeDocument is null;
    public bool IsDocumentVisible => _activeDocument is not null;
    public string ActiveDocumentInfo => _activeDocument is null
        ? ""
        : $"{_activeDocument.Assembly.FileName}  ›  {_activeDocument.Breadcrumb}";

    internal List<NavigationEntry> BackStack { get; } = new();
    internal List<NavigationEntry> ForwardStack { get; } = new();
    internal Dictionary<CodeDocumentViewModel, (List<NavigationEntry> Back, List<NavigationEntry> Forward)> TabHistories { get; } = new();

    internal void SetActiveDocumentCore(CodeDocumentViewModel? doc)
    {
        _activeDocument = doc;
        if (doc is not null)
            doc.IsActive = true;
    }

    internal void RaiseActiveDocumentChanged()
    {
        OnPropertyChanged(nameof(ActiveDocument));
        OnPropertyChanged(nameof(IsWelcomeVisible));
        OnPropertyChanged(nameof(IsDocumentVisible));
        OnPropertyChanged(nameof(ActiveDocumentInfo));
    }

    internal void RaiseStatusChanged() => OnPropertyChanged(nameof(ActiveDocumentInfo));
}

public sealed partial class MainWindowViewModel
{
    private TabGroupViewModel _activeTabGroup = null!;
    private TabGroupOrientation _tabGroupOrientation = TabGroupOrientation.Horizontal;

    public ObservableCollection<TabGroupViewModel> TabGroups { get; } = new();
    public TabGroupViewModel? PrimaryTabGroup => TabGroups.Count > 0 ? TabGroups[0] : null;
    public TabGroupViewModel? SecondaryTabGroup => TabGroups.Count > 1 ? TabGroups[1] : null;
    public bool HasSecondaryTabGroup => TabGroups.Count > 1;
    public TabGroupViewModel ActiveTabGroup => _activeTabGroup;
    public TabGroupOrientation TabGroupOrientation => _tabGroupOrientation;
    public bool IsHorizontalTabGroups => _tabGroupOrientation == TabGroupOrientation.Horizontal;

    public RelayCommand NewHorizontalTabGroupCommand { get; private set; } = null!;
    public RelayCommand NewVerticalTabGroupCommand { get; private set; } = null!;
    public RelayCommand MoveToNextTabGroupCommand { get; private set; } = null!;
    public RelayCommand MoveToPreviousTabGroupCommand { get; private set; } = null!;
    public RelayCommand MoveAllTabsToNextTabGroupCommand { get; private set; } = null!;
    public AsyncRelayCommand CloseTabGroupCommand { get; private set; } = null!;
    public RelayCommand MergeAllTabGroupsCommand { get; private set; } = null!;
    public RelayCommand UseHorizontalTabGroupsCommand { get; private set; } = null!;
    public RelayCommand UseVerticalTabGroupsCommand { get; private set; } = null!;
    public AsyncRelayCommand CloseAllTabsCommand { get; private set; } = null!;
    public RelayCommand MoveAllTabsToPreviousTabGroupCommand { get; private set; } = null!;
    public AsyncRelayCommand CloseAllGroupsButThisCommand { get; private set; } = null!;
    public RelayCommand MoveGroupAfterCommand { get; private set; } = null!;
    public RelayCommand MoveGroupBeforeCommand { get; private set; } = null!;
    public AsyncRelayCommand CloseAllTabsButThisCommand { get; private set; } = null!;

    private List<NavigationEntry> _backStack => ActiveTabGroup.BackStack;
    private List<NavigationEntry> _forwardStack => ActiveTabGroup.ForwardStack;
    private Dictionary<CodeDocumentViewModel, (List<NavigationEntry> Back, List<NavigationEntry> Forward)> _tabHistories => ActiveTabGroup.TabHistories;

    private void InitializeTabGroups()
    {
        var initial = new TabGroupViewModel { IsActive = true };
        TabGroups.Add(initial);
        _activeTabGroup = initial;
        TabGroups.CollectionChanged += OnTabGroupsCollectionChanged;
    }

    private void InitializeTabGroupCommands()
    {
        NewHorizontalTabGroupCommand = new RelayCommand(NewHorizontalTabGroup, CanCreateTabGroup);
        NewVerticalTabGroupCommand = new RelayCommand(NewVerticalTabGroup, CanCreateTabGroup);
        MoveToNextTabGroupCommand = new RelayCommand(MoveToNextTabGroup, CanMoveToNextTabGroup);
        MoveToPreviousTabGroupCommand = new RelayCommand(MoveToPreviousTabGroup, CanMoveToPreviousTabGroup);
        MoveAllTabsToNextTabGroupCommand = new RelayCommand(MoveAllTabsToNextTabGroup, CanMoveAllToNextTabGroup);
        CloseTabGroupCommand = new AsyncRelayCommand(async () => await CloseTabGroupAsync(ActiveTabGroup), () => TabGroups.Count > 1);
        MergeAllTabGroupsCommand = new RelayCommand(MergeAllTabGroups, () => TabGroups.Count > 1);
        UseHorizontalTabGroupsCommand = new RelayCommand(() => SetTabGroupOrientation(TabGroupOrientation.Horizontal),
            () => HasSecondaryTabGroup && _tabGroupOrientation == TabGroupOrientation.Vertical);
        UseVerticalTabGroupsCommand = new RelayCommand(() => SetTabGroupOrientation(TabGroupOrientation.Vertical),
            () => HasSecondaryTabGroup && _tabGroupOrientation == TabGroupOrientation.Horizontal);
        CloseAllTabsCommand = new AsyncRelayCommand(async () => await CloseAllDocumentsAsync(), () => AllDocuments.Any());
        MoveAllTabsToPreviousTabGroupCommand = new RelayCommand(MoveAllTabsToPreviousTabGroup, CanMoveAllToPreviousTabGroup);
        CloseAllGroupsButThisCommand = new AsyncRelayCommand(CloseAllTabGroupsButThisAsync, () => TabGroups.Count > 1);
        MoveGroupAfterCommand = new RelayCommand(p => MoveActiveGroup(p as TabGroupViewModel, after: true), _ => TabGroups.Count > 1);
        MoveGroupBeforeCommand = new RelayCommand(p => MoveActiveGroup(p as TabGroupViewModel, after: false), _ => TabGroups.Count > 1);
        CloseAllTabsButThisCommand = new AsyncRelayCommand(p => CloseAllTabsButThisAsync(p as CodeDocumentViewModel), _ => ActiveTabGroup.Documents.Count > 1);
    }

    private List<SavedTabGroup> CaptureTabGroups()
    {
        var list = new List<SavedTabGroup>();
        var sizes = TabGroupSizes;
        for (int i = 0; i < TabGroups.Count; i++)
        {
            var group = TabGroups[i];
            double size = i < sizes.Count && sizes[i] > 0 ? sizes[i] : 1;
            list.Add(new SavedTabGroup
            {
                Orientation = _tabGroupOrientation.ToString(),
                Sizes = new List<double> { size },
                ActiveTabIndex = group.ActiveDocument is null ? 0 : Math.Max(0, group.Documents.IndexOf(group.ActiveDocument)),
            });
        }
        return list;
    }

    /// <summary>Per-group splitter sizes captured by the window layout (persisted with the session).</summary>
    public List<double> TabGroupSizes { get; } = new();

    private bool CanMoveAllToPreviousTabGroup()
    {
        int index = ActiveTabGroupIndex;
        return index > 0 && ActiveTabGroup.Documents.Count > 0;
    }

    public void MoveAllTabsToPreviousTabGroup()
    {
        if (!CanMoveAllToPreviousTabGroup())
            return;
        var source = ActiveTabGroup;
        var target = TabGroups[ActiveTabGroupIndex - 1];
        var docs = source.Documents.ToList();
        foreach (var doc in docs)
            MoveDocumentToTabGroup(doc, target, insertIndex: -1, activate: ReferenceEquals(doc, source.ActiveDocument), removeEmptySource: false);
        if (source.Documents.Count == 0 && TabGroups.Count > 1)
            RemoveTabGroupCore(source);
        StatusMessage = Localization.T("Moved all tabs to the previous tab group.");
        RaiseTabGroupCommandStates();
    }

    /// <summary>Prompts for every document in the other groups, then closes those groups; Cancel aborts.</summary>
    public async Task<bool> CloseAllTabGroupsButThisAsync()
    {
        var groups = TabGroups.Where(g => !ReferenceEquals(g, ActiveTabGroup)).ToList();
        var docs = groups.SelectMany(g => g.Documents).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
            return false;
        foreach (var group in groups)
        {
            if (TabGroups.Contains(group))
                CloseTabGroup(group);
        }
        StatusMessage = Localization.T("Closed all tab groups except the active group.");
        return true;
    }

    public void MoveActiveGroup(TabGroupViewModel? target, bool after)
    {
        if (target is null || ReferenceEquals(target, ActiveTabGroup) || !TabGroups.Contains(target))
            return;
        var moving = ActiveTabGroup;
        int oldIndex = TabGroups.IndexOf(moving);
        TabGroups.RemoveAt(oldIndex);
        int targetIndex = TabGroups.IndexOf(target);
        if (targetIndex < 0)
            targetIndex = TabGroups.Count - 1;
        int newIndex = after ? targetIndex + 1 : targetIndex;
        newIndex = Math.Clamp(newIndex, 0, TabGroups.Count);
        TabGroups.Insert(newIndex, moving);
        NotifyTabGroupLayoutChanged();
        StatusMessage = after ? Localization.T("Moved tab group after target group.") : Localization.T("Moved tab group before target group.");
    }

    /// <summary>Prompts for the other tabs in the target group, then closes them; Cancel aborts.</summary>
    public async Task<bool> CloseAllTabsButThisAsync(CodeDocumentViewModel? keep)
    {
        var group = keep is not null ? FindTabGroupForDocument(keep) ?? ActiveTabGroup : ActiveTabGroup;
        var docs = group.Documents.Where(d => !ReferenceEquals(d, keep)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
            return false;
        foreach (var doc in docs)
            CloseDocument(doc);
        StatusMessage = Localization.T("Closed all tabs except the active tab.");
        return true;
    }

    /// <summary>Prompts for every other tab in every group, then closes them; Cancel aborts.</summary>
    public async Task<bool> CloseAllTabsEverywhereButThisAsync(CodeDocumentViewModel? keep)
    {
        var docs = AllDocuments.Where(d => !ReferenceEquals(d, keep)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
            return false;
        foreach (var doc in docs)
            CloseDocument(doc);
        return true;
    }

    private void OnTabGroupsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        NotifyTabGroupLayoutChanged();

    private void NotifyTabGroupLayoutChanged()
    {
        OnPropertyChanged(nameof(PrimaryTabGroup));
        OnPropertyChanged(nameof(SecondaryTabGroup));
        OnPropertyChanged(nameof(HasSecondaryTabGroup));
        OnPropertyChanged(nameof(TabGroups));
        OnPropertyChanged(nameof(TabGroupOrientation));
        OnPropertyChanged(nameof(IsHorizontalTabGroups));
        RaiseTabGroupCommandStates();
    }

    private void SetTabGroupOrientation(TabGroupOrientation orientation)
    {
        if (_tabGroupOrientation == orientation)
            return;
        _tabGroupOrientation = orientation;
        OnPropertyChanged(nameof(TabGroupOrientation));
        OnPropertyChanged(nameof(IsHorizontalTabGroups));
        RaiseTabGroupCommandStates();
    }

    private bool CanCreateTabGroup() =>
        ActiveTabGroup.ActiveDocument is not null;

    private int ActiveTabGroupIndex => TabGroups.IndexOf(ActiveTabGroup);

    private bool CanMoveToNextTabGroup()
    {
        int index = ActiveTabGroupIndex;
        return index >= 0 && index + 1 < TabGroups.Count && ActiveTabGroup.ActiveDocument is not null;
    }

    private bool CanMoveToPreviousTabGroup()
    {
        int index = ActiveTabGroupIndex;
        return index > 0 && ActiveTabGroup.ActiveDocument is not null;
    }

    private bool CanMoveAllToNextTabGroup()
    {
        int index = ActiveTabGroupIndex;
        return index >= 0 && index + 1 < TabGroups.Count && ActiveTabGroup.Documents.Count > 0;
    }

    private void RaiseTabGroupCommandStates()
    {
        NewHorizontalTabGroupCommand?.RaiseCanExecuteChanged();
        NewVerticalTabGroupCommand?.RaiseCanExecuteChanged();
        MoveToNextTabGroupCommand?.RaiseCanExecuteChanged();
        MoveToPreviousTabGroupCommand?.RaiseCanExecuteChanged();
        MoveAllTabsToNextTabGroupCommand?.RaiseCanExecuteChanged();
        CloseTabGroupCommand?.RaiseCanExecuteChanged();
        MergeAllTabGroupsCommand?.RaiseCanExecuteChanged();
        UseHorizontalTabGroupsCommand?.RaiseCanExecuteChanged();
        UseVerticalTabGroupsCommand?.RaiseCanExecuteChanged();
        CloseAllTabsCommand?.RaiseCanExecuteChanged();
        CloseAllGroupsButThisCommand?.RaiseCanExecuteChanged();
        CloseAllTabsButThisCommand?.RaiseCanExecuteChanged();
        CloseAllDocumentsCommand?.RaiseCanExecuteChanged();
    }

    public IEnumerable<CodeDocumentViewModel> AllDocuments => TabGroups.SelectMany(g => g.Documents);

    public bool IsDocumentOpen(CodeDocumentViewModel doc) =>
        TabGroups.Any(g => g.Documents.Contains(doc));

    public TabGroupViewModel? FindTabGroupForDocument(CodeDocumentViewModel? doc)
    {
        if (doc is null)
            return null;
        return TabGroups.FirstOrDefault(g => g.Documents.Contains(doc));
    }

    // ---------------------------------------------------------------------
    // Tab group creation / activation
    // ---------------------------------------------------------------------

    public void NewHorizontalTabGroup() => CreateNewTabGroup(TabGroupOrientation.Horizontal);

    public void NewVerticalTabGroup() => CreateNewTabGroup(TabGroupOrientation.Vertical);

    private void CreateNewTabGroup(TabGroupOrientation orientation)
    {
        if (!CanCreateTabGroup())
            return;
        var source = ActiveTabGroup;
        var doc = source.ActiveDocument;
        if (doc is null)
            return;

        SetTabGroupOrientation(orientation);
        var newGroup = new TabGroupViewModel();
        int insertIndex = TabGroups.IndexOf(source) + 1;
        if (insertIndex < 0 || insertIndex > TabGroups.Count)
            insertIndex = TabGroups.Count;
        TabGroups.Insert(insertIndex, newGroup);
        NotifyTabGroupLayoutChanged();

        MoveDocumentToTabGroup(doc, newGroup, insertIndex: 0, activate: true, removeEmptySource: false);
        StatusMessage = orientation == TabGroupOrientation.Horizontal
            ? Localization.T("Created a new horizontal tab group.")
            : Localization.T("Created a new vertical tab group.");
        RaiseCommandStates();
    }

    public void ActivateTabGroup(TabGroupViewModel? group)
    {
        if (group is null || !TabGroups.Contains(group))
            return;
        if (ReferenceEquals(group, _activeTabGroup))
            return;
        _activeTabGroup.IsActive = false;
        _activeTabGroup = group;
        group.IsActive = true;
        NotifyActiveTabGroupChanged(group, syncExplorer: true);
    }

    private void NotifyActiveTabGroupChanged(TabGroupViewModel group, bool syncExplorer)
    {
        if (group.ActiveDocument?.Language is { } lang)
            SetSelectedLanguageSilently(lang);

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
        RaiseCommandStates();
        if (ReferenceEquals(group, _activeTabGroup))
            SyncZoomToActiveDocument();
        if (syncExplorer && group.ActiveDocument is { } doc)
            SyncExplorerToDocument(doc);
    }

    private void SyncExplorerToDocument(CodeDocumentViewModel doc)
    {
        var explorerNode = doc.Node;
        if (doc.RevealToken != 0)
            explorerNode = doc.Assembly.FindNodeByToken(doc.RevealToken)
                ?? AssemblyTreeLookup.FindNodeByToken(doc.Assembly, doc.RevealToken)
                ?? explorerNode;
        if (explorerNode is not null)
            Explorer.SelectNodeIfLoaded(explorerNode);
    }

    // ---------------------------------------------------------------------
    // Group-aware document activation / removal
    // ---------------------------------------------------------------------

    internal void ActivateDocumentInGroup(TabGroupViewModel group, CodeDocumentViewModel? doc, bool activateGroup, bool syncExplorer = true)
    {
        if (!TabGroups.Contains(group))
            return;
        if (doc is not null && !group.Documents.Contains(doc))
            return;

        bool changed = !ReferenceEquals(group.ActiveDocument, doc);
        if (changed)
        {
            var old = group.ActiveDocument;
            if (old is not null)
            {
                old.IsActive = false;
                group.TabHistories[old] = (group.BackStack.ToList(), group.ForwardStack.ToList());
            }
            group.SetActiveDocumentCore(doc);
            group.BackStack.Clear();
            group.ForwardStack.Clear();
            if (doc is not null)
            {
                if (group.TabHistories.TryGetValue(doc, out var saved))
                {
                    group.BackStack.AddRange(saved.Back);
                    group.ForwardStack.AddRange(saved.Forward);
                    group.TabHistories.Remove(doc);
                }
            }
            group.RaiseActiveDocumentChanged();
        }
        else if (doc is not null)
        {
            doc.IsActive = true;
        }

        if (activateGroup && !ReferenceEquals(group, _activeTabGroup))
        {
            _activeTabGroup.IsActive = false;
            _activeTabGroup = group;
            group.IsActive = true;
            NotifyActiveTabGroupChanged(group, syncExplorer);
        }
        else if (ReferenceEquals(group, _activeTabGroup))
        {
            NotifyActiveTabGroupChanged(group, syncExplorer);
        }
        else if (syncExplorer && doc is not null)
        {
            // Inactive group activation updates its own state only.
        }
    }

    /// <summary>Moves a document to another tab group without recreating it or its history.</summary>
    public bool MoveDocumentToTabGroup(
        CodeDocumentViewModel doc,
        TabGroupViewModel targetGroup,
        int insertIndex = -1,
        bool? activate = null,
        bool removeEmptySource = true)
    {
        var source = FindTabGroupForDocument(doc);
        if (source is null || ReferenceEquals(source, targetGroup) || !TabGroups.Contains(targetGroup))
            return false;

        bool wasSourceActiveDoc = ReferenceEquals(source.ActiveDocument, doc);
        bool shouldActivate = activate ?? wasSourceActiveDoc;
        int savedCaretLine = doc.CaretLine;
        int savedCaretColumn = doc.CaretColumn;
        double savedScrollOffset = doc.ScrollOffset;

        // Capture/transfer navigation history before touching the collections.
        List<NavigationEntry> back;
        List<NavigationEntry> forward;
        if (wasSourceActiveDoc)
        {
            back = source.BackStack.ToList();
            forward = source.ForwardStack.ToList();
            source.BackStack.Clear();
            source.ForwardStack.Clear();
        }
        else if (source.TabHistories.TryGetValue(doc, out var saved))
        {
            back = saved.Back.ToList();
            forward = saved.Forward.ToList();
        }
        else
        {
            back = new List<NavigationEntry>();
            forward = new List<NavigationEntry>();
        }
        source.TabHistories.Remove(doc);

        int sourceIndex = source.Documents.IndexOf(doc);
        if (shouldActivate) // activating later clears IsActive; avoid double state
            doc.IsActive = false;
        source.Documents.RemoveAt(sourceIndex);

        CodeDocumentViewModel? nextSourceActive = null;
        if (wasSourceActiveDoc)
        {
            if (source.Documents.Count > 0)
                nextSourceActive = source.Documents[Math.Min(sourceIndex, source.Documents.Count - 1)];
            source.SetActiveDocumentCore(null);
            if (nextSourceActive is not null)
                ActivateDocumentInGroup(source, nextSourceActive, activateGroup: false, syncExplorer: false);
            else
                source.RaiseActiveDocumentChanged();
        }

        // Detaching the old view can write its reset caret/scroll back to the document; restore the
        // document's own saved view state before the destination group attaches a view.
        doc.CaretLine = savedCaretLine;
        doc.CaretColumn = savedCaretColumn;
        doc.ScrollOffset = savedScrollOffset;

        if (insertIndex < 0 || insertIndex > targetGroup.Documents.Count)
            insertIndex = targetGroup.Documents.Count;
        targetGroup.TabHistories[doc] = (back, forward);
        targetGroup.Documents.Insert(insertIndex, doc);
        if (ReferenceEquals(targetGroup.ActiveDocument, null) && !shouldActivate && targetGroup.Documents.Count == 1)
        {
            // Empty target receives a tab; make it the group's active document but keep group focus unchanged.
            ActivateDocumentInGroup(targetGroup, doc, activateGroup: false, syncExplorer: false);
            shouldActivate = false;
        }
        if (shouldActivate)
            ActivateDocumentInGroup(targetGroup, doc, activateGroup: true, syncExplorer: true);
        else
        {
            if (ReferenceEquals(targetGroup, _activeTabGroup))
                NotifyActiveTabGroupChanged(targetGroup, syncExplorer: false);
            else
                targetGroup.RaiseStatusChanged();
        }

        if (removeEmptySource && source.Documents.Count == 0 && TabGroups.Count > 1)
            RemoveTabGroupCore(source);

        NotifyTabGroupLayoutChanged();
        RaiseCommandStates();
        return true;
    }

    public void MoveToNextTabGroup()
    {
        if (!CanMoveToNextTabGroup())
            return;
        var doc = ActiveTabGroup.ActiveDocument;
        if (doc is null)
            return;
        var target = TabGroups[ActiveTabGroupIndex + 1];
        if (MoveDocumentToTabGroup(doc, target, insertIndex: 0, activate: true))
            StatusMessage = Localization.T("Moved the active tab to the next tab group.");
    }

    public void MoveToPreviousTabGroup()
    {
        if (!CanMoveToPreviousTabGroup())
            return;
        var doc = ActiveTabGroup.ActiveDocument;
        if (doc is null)
            return;
        var target = TabGroups[ActiveTabGroupIndex - 1];
        if (MoveDocumentToTabGroup(doc, target, insertIndex: 0, activate: true))
            StatusMessage = Localization.T("Moved the active tab to the previous tab group.");
    }

    public void MoveAllTabsToNextTabGroup()
    {
        if (!CanMoveAllToNextTabGroup())
            return;
        var source = ActiveTabGroup;
        var target = TabGroups[ActiveTabGroupIndex + 1];
        var docs = source.Documents.ToList();
        foreach (var doc in docs)
            MoveDocumentToTabGroup(doc, target, insertIndex: -1, activate: ReferenceEquals(doc, source.ActiveDocument), removeEmptySource: false);
        if (source.Documents.Count == 0 && TabGroups.Count > 1)
            RemoveTabGroupCore(source);
        StatusMessage = Localization.T("Moved all tabs to the next tab group.");
    }

    public bool ReorderDocument(CodeDocumentViewModel doc, int newIndex, TabGroupViewModel? group = null)
    {
        group ??= FindTabGroupForDocument(doc);
        if (group is null)
            return false;
        if (group.Documents.Count == 0)
            return false;
        int oldIndex = group.Documents.IndexOf(doc);
        if (oldIndex < 0)
            return false;
        newIndex = Math.Clamp(newIndex, 0, group.Documents.Count - 1);
        if (oldIndex == newIndex)
            return true;
        group.Documents.Move(oldIndex, newIndex);
        return true;
    }

    // ---------------------------------------------------------------------
    // Group closing / merging
    // ---------------------------------------------------------------------

    public void MergeAllTabGroups()
    {
        if (TabGroups.Count <= 1)
            return;
        var destination = ActiveTabGroup;
        foreach (var other in TabGroups.Where(g => !ReferenceEquals(g, destination)).ToList())
        {
            foreach (var doc in other.Documents.ToList())
                MoveDocumentToTabGroup(doc, destination, insertIndex: -1, activate: false, removeEmptySource: false);
            if (other.Documents.Count == 0)
                RemoveTabGroupCore(other);
        }
        if (destination.ActiveDocument is null && destination.Documents.Count > 0)
            ActivateDocumentInGroup(destination, destination.Documents[0], activateGroup: true, syncExplorer: true);
        else if (ReferenceEquals(destination, _activeTabGroup))
            NotifyActiveTabGroupChanged(destination, syncExplorer: false);
        StatusMessage = Localization.T("Merged all tab groups.");
        RaiseCommandStates();
    }

    public async Task<bool> CloseTabGroupAsync(TabGroupViewModel? group = null)
    {
        group ??= ActiveTabGroup;
        if (!TabGroups.Contains(group))
            return true;
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(group.Documents.ToList(), Array.Empty<LoadedAssembly>()))
            return false;
        CloseTabGroup(group);
        return true;
    }

    public void CloseTabGroup(TabGroupViewModel? group = null)
    {
        group ??= ActiveTabGroup;
        if (!TabGroups.Contains(group))
            return;
        bool wasActiveGroup = ReferenceEquals(group, _activeTabGroup);
        foreach (var doc in group.Documents.ToList())
        {
            RemoveDocumentFromCollections(doc, addToClosed: true, activateNext: false);
            group.TabHistories.Remove(doc);
        }
        group.BackStack.Clear();
        group.ForwardStack.Clear();
        group.SetActiveDocumentCore(null);
        group.RaiseActiveDocumentChanged();
        if (group.Documents.Count == 0 && TabGroups.Count > 1)
            RemoveTabGroupCore(group);
        else if (wasActiveGroup)
            NotifyActiveTabGroupChanged(group, syncExplorer: false);
        RaiseCommandStates();
    }

    private void RemoveTabGroupCore(TabGroupViewModel group)
    {
        if (!TabGroups.Contains(group))
            return;
        int index = TabGroups.IndexOf(group);
        if (TabGroups.Count <= 1)
            return;
        bool wasActiveGroup = ReferenceEquals(group, _activeTabGroup);
        TabGroupViewModel? nextActive = null;
        if (wasActiveGroup)
        {
            int nextIndex = index == 0 ? 1 : index - 1;
            nextActive = TabGroups[nextIndex];
        }
        group.IsActive = false;
        TabGroups.RemoveAt(index);
        if (wasActiveGroup && nextActive is not null)
        {
            _activeTabGroup = nextActive;
            nextActive.IsActive = true;
            NotifyActiveTabGroupChanged(nextActive, syncExplorer: true);
        }
        NotifyTabGroupLayoutChanged();
    }

    // ---------------------------------------------------------------------
    // Collection helpers used by document lifecycle
    // ---------------------------------------------------------------------

    private void ClearAllNavigationHistories()
    {
        foreach (var group in TabGroups)
        {
            group.BackStack.Clear();
            group.ForwardStack.Clear();
        }
        RaiseCommandStates();
    }

    private void RemoveAssemblyFromNavigationHistory(LoadedAssembly assembly)
    {
        foreach (var group in TabGroups)
        {
            group.BackStack.RemoveAll(e => ReferenceEquals(e.Assembly, assembly));
            group.ForwardStack.RemoveAll(e => ReferenceEquals(e.Assembly, assembly));
            foreach (var key in group.TabHistories.Keys.ToList())
            {
                var history = group.TabHistories[key];
                history.Back.RemoveAll(e => ReferenceEquals(e.Assembly, assembly));
                history.Forward.RemoveAll(e => ReferenceEquals(e.Assembly, assembly));
                group.TabHistories[key] = history;
            }
        }
        RaiseCommandStates();
    }

    private void NotifyDocumentCollectionChanged(TabGroupViewModel group)
    {
        if (ReferenceEquals(group, _activeTabGroup))
        {
            OnPropertyChanged(nameof(Documents));
            OnPropertyChanged(nameof(IsWelcomeVisible));
            OnPropertyChanged(nameof(IsDocumentVisible));
        }
        NotifyTabGroupLayoutChanged();
        CloseAllDocumentsCommand?.RaiseCanExecuteChanged();
        CloseOtherDocumentsCommand?.RaiseCanExecuteChanged();
        CloseAllTabsCommand?.RaiseCanExecuteChanged();
    }
}
