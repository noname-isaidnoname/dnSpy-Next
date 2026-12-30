using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Bookmarks tool window: list, edit, enable/disable, remove and activate bookmarks.</summary>
public partial class BookmarksPanelView : UserControl
{
    private MainWindowViewModel? _vm;

    public BookmarksPanelView()
    {
        InitializeComponent();
        _vm = DataContext as MainWindowViewModel;
        DataContextChanged += (_, _) => _vm = DataContext as MainWindowViewModel;
        // Tunnel so Enter/Delete and list shortcuts reach the bookmark row actions before the ListBox consumes them.
        BookmarkList.AddHandler(KeyDownEvent, BookmarkList_KeyDown, RoutingStrategies.Tunnel);
    }

    private MainWindowViewModel? Vm => _vm ??= DataContext as MainWindowViewModel;

    public ListBox ListControl => BookmarkList;
    public BookmarkEntry? SelectedBookmark => Vm?.Bookmarks.SelectedItem;
    public TextBox FilterInput => FilterBox;

    public bool ContainsFocus()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
            return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused);
        return false;
    }

    public void FocusList()
    {
        BookmarkList.Focus();
        if (Vm?.Bookmarks.SelectedItem is { } selected)
            BookmarkList.ScrollIntoView(selected);
    }

    public void FocusFilter()
    {
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    public bool FocusCell(BookmarkEntry? entry, string cellTag)
    {
        if (entry is null)
            return false;
        BookmarkList.ScrollIntoView(entry);
        var container = BookmarkList.GetVisualDescendants().OfType<ListBoxItem>()
            .FirstOrDefault(c => ReferenceEquals(c.DataContext, entry));
        if (container is null)
            return false;
        var textBox = container.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(tb => string.Equals(tb.Tag as string, cellTag, StringComparison.Ordinal));
        if (textBox is null)
            return false;
        textBox.Focus();
        textBox.SelectAll();
        return true;
    }

    /// <summary>Handles baseline Bookmarks shortcuts; called from the list and the Window tunnel.</summary>
    public bool HandleBookmarkShortcut(KeyEventArgs e)
    {
        if (Vm is null)
            return false;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        bool filterFocused = focused is not null &&
            (ReferenceEquals(focused, FilterBox) || FilterBox.IsVisualAncestorOf(focused));
        bool cellEditorFocused = focused is TextBox && !filterFocused;

        if (ctrl && !shift && !alt && (e.Key == Key.F || e.Key == Key.E))
        {
            FocusFilter();
            e.Handled = true;
            return true;
        }
        if (ctrl && !shift && !alt && e.Key is Key.D1 or Key.NumPad1)
        {
            FocusCell(Vm.Bookmarks.SelectedItem, "Name");
            e.Handled = true;
            return true;
        }
        if (ctrl && !shift && !alt && e.Key is Key.D2 or Key.NumPad2)
        {
            _ = EditLabelsAsync();
            e.Handled = true;
            return true;
        }
        if (!ctrl && !shift && !alt && e.Key == Key.F2)
        {
            FocusCell(Vm.Bookmarks.SelectedItem, "Name");
            e.Handled = true;
            return true;
        }
        if (cellEditorFocused)
            return false;
        if ((ctrl && !shift && !alt && e.Key == Key.C) ||
            (ctrl && !shift && !alt && e.Key == Key.Insert))
        {
            if (Vm.CopyBookmarksCommand.CanExecute(null))
                Vm.CopyBookmarksCommand.Execute(null);
            e.Handled = true;
            return true;
        }
        if (ctrl && !shift && !alt && e.Key == Key.A)
        {
            SelectAllBookmarks();
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Enter && !ctrl && !shift && !alt)
        {
            if (ActivateSelectedBookmark())
                e.Handled = true;
            return e.Handled;
        }
        if (e.Key == Key.Delete && !ctrl && !shift && !alt)
        {
            if (RemoveSelectedBookmark())
                e.Handled = true;
            return e.Handled;
        }
        return false;
    }

    public void SelectAllBookmarks()
    {
        if (Vm is null)
            return;
        BookmarkList.SelectAll();
        if (BookmarkList.SelectedItems is { Count: > 0 } selected)
            Vm.Bookmarks.SetFilteredSelection(selected.OfType<BookmarkEntry>());
    }

    public async Task EditLabelsAsync()
    {
        if (Vm is null)
            return;
        var selected = GetSelectedBookmarks();
        if (selected.Count == 0)
            return;
        if (selected.Count == 1)
        {
            FocusCell(selected[0], "Labels");
            return;
        }
        var initial = selected[0].LabelsText;
        var result = await Vm.Dialogs.PromptAsync(Localization.T("Edit Labels"), Localization.T("Labels (comma separated):"), initial, Localization.T("label1, label2"));
        if (result is null)
            return;
        Vm.ApplyBookmarkLabels(selected, result);
    }

    /// <summary>Activates the selected bookmark (double-click / Enter / context Go To).</summary>
    public bool ActivateSelectedBookmark()
    {
        if (Vm?.Bookmarks.SelectedItem is not { } entry)
            return false;
        _ = Vm.GoToBookmarkAsync(entry);
        return true;
    }

    public bool RemoveSelectedBookmark()
    {
        var bookmarks = Vm?.Bookmarks;
        if (bookmarks is null)
            return false;
        if (bookmarks.SelectedItems.Count > 1)
        {
            foreach (var entry in bookmarks.SelectedItems.ToList())
                bookmarks.Remove(entry);
            return true;
        }
        if (bookmarks.SelectedItem is not { } single)
            return false;
        return bookmarks.Remove(single);
    }

    public void SortByColumn(string column) => Vm?.Bookmarks.SortBy(column);

    public async Task ShowSearchHelpAsync()
    {
        if (Vm is null)
            return;
        await Vm.Dialogs.ShowMessageAsync(Localization.T("Bookmark Search Help"), Vm.Bookmarks.FilterHelpText);
    }

    public IReadOnlyList<BookmarkEntry> GetSelectedBookmarks()
    {
        if (Vm is null)
            return Array.Empty<BookmarkEntry>();
        if (Vm.Bookmarks.SelectedItems.Count > 0)
            return Vm.Bookmarks.SelectedItems.ToList();
        return Vm.Bookmarks.SelectedItem is { } single ? new[] { single } : Array.Empty<BookmarkEntry>();
    }

    private void BookmarkList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || BookmarkList is null)
            return;
        var selected = BookmarkList.SelectedItems?.OfType<BookmarkEntry>().ToList() ?? new List<BookmarkEntry>();
        Vm.Bookmarks.SetFilteredSelection(selected);
    }

    private void SortName_Click(object? sender, RoutedEventArgs e) => SortByColumn("Name");
    private void SortLabels_Click(object? sender, RoutedEventArgs e) => SortByColumn("Labels");
    private void SortLocation_Click(object? sender, RoutedEventArgs e) => SortByColumn("Location");
    private void SortModule_Click(object? sender, RoutedEventArgs e) => SortByColumn("Module");
    private async void SearchHelp_Click(object? sender, RoutedEventArgs e) => await ShowSearchHelpAsync();

    private static BookmarkEntry? EntryFromSource(object? source)
    {
        if (source is not Visual visual)
            return null;
        return visual.DataContext as BookmarkEntry ??
            visual.GetVisualAncestors().Select(a => a.DataContext).OfType<BookmarkEntry>().FirstOrDefault();
    }

    private void BookmarkList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var vm = Vm;
        if (vm is null)
            return;
        if (EntryFromSource(e.Source) is { } entry)
            vm.Bookmarks.SelectedItem = entry;
    }

    private void BookmarkList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        var vm = Vm;
        if (vm is null)
            return;
        // Editing a Name/Labels text box should not navigate away on double-click.
        if (e.Source is Visual v && (v is TextBox || v.FindAncestorOfType<TextBox>() is not null))
            return;
        if (EntryFromSource(e.Source) is { } entry)
        {
            vm.Bookmarks.SelectedItem = entry;
            _ = vm.GoToBookmarkAsync(entry);
            e.Handled = true;
        }
    }

    private void BookmarkList_KeyDown(object? sender, KeyEventArgs e)
    {
        HandleBookmarkShortcut(e);
    }

    private void BookmarkList_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var vm = Vm;
        if (vm is null)
            return;
        var entry = EntryFromSource(e.Source) ?? vm.Bookmarks.SelectedItem;
        if (entry is null)
            return;
        vm.Bookmarks.SelectedItem = entry;
        var menu = BuildBookmarkContextMenu(entry);
        menu.Placement = PlacementMode.Pointer;
        BookmarkList.ContextMenu = menu;
        menu.Open(BookmarkList);
        e.Handled = true;
    }

    /// <summary>Builds the bookmark row context menu (also used by tests).</summary>
    public ContextMenu BuildBookmarkContextMenu(BookmarkEntry entry)
    {
        MenuItem Item(string header, System.Windows.Input.ICommand command, KeyGesture? gesture = null)
        {
            var mi = new MenuItem { Header = Localization.T(header), Command = command };
            if (gesture is not null)
                mi.InputGesture = gesture;
            return mi;
        }
        MenuItem ToggleItem(string header, Func<bool> get, Action<bool> set)
        {
            var mi = new MenuItem
            {
                Header = Localization.T(header),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = get(),
            };
            mi.Click += (_, _) =>
            {
                set(!get());
                mi.IsChecked = get();
            };
            return mi;
        }

        var vm = Vm;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Go To", entry.GoToCommand, new KeyGesture(Key.Enter)));
        if (vm is not null)
        {
            menu.Items.Add(Item("Copy", vm.CopyBookmarksCommand, new KeyGesture(Key.C, KeyModifiers.Control)));
            var selectAll = new MenuItem { Header = Localization.T("Select All"), InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
            selectAll.Click += (_, _) => SelectAllBookmarks();
            menu.Items.Add(selectAll);
            menu.Items.Add(new Separator());
            var rename = new MenuItem { Header = Localization.T("Rename"), InputGesture = new KeyGesture(Key.F2) };
            rename.Click += (_, _) => FocusCell(entry, "Name");
            menu.Items.Add(rename);
            var editLabels = new MenuItem { Header = Localization.T("Edit Labels") };
            try { ChordGesture.TryAttach(editLabels, "Ctrl+2"); } catch { }
            editLabels.Click += (_, _) => _ = EditLabelsAsync();
            menu.Items.Add(editLabels);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(entry.Enabled ? "Disable" : "Enable", entry.ToggleEnabledCommand));
            menu.Items.Add(Item("Enable Bookmark", vm.EnableSelectedBookmarksCommand));
            menu.Items.Add(Item("Disable Bookmark", vm.DisableSelectedBookmarksCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove Selected Bookmark(s)", vm.RemoveSelectedBookmarksCommand));
            menu.Items.Add(Item("Export Selected…", vm.ExportBookmarksCommand));
            menu.Items.Add(Item("Copy Formatted", vm.CopyFormattedBookmarksCommand));
            menu.Items.Add(Item("Import Bookmarks…", vm.ImportBookmarksCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove Matching Bookmarks", vm.RemoveMatchingBookmarksCommand));
            menu.Items.Add(Item("Toggle Matching Bookmarks", vm.ToggleMatchingBookmarksCommand));
            menu.Items.Add(Item("Enable All Bookmarks", vm.EnableAllBookmarksCommand));
            menu.Items.Add(Item("Disable All Bookmarks", vm.DisableAllBookmarksCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove Bookmark", entry.RemoveCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(ToggleItem("Show Tokens", () => vm.Bookmarks.ShowTokens, v => vm.Bookmarks.ShowTokens = v));
            menu.Items.Add(ToggleItem("Show Module Names", () => vm.Bookmarks.ShowModuleNames, v => vm.Bookmarks.ShowModuleNames = v));
            menu.Items.Add(ToggleItem("Show Parameter Types", () => vm.Bookmarks.ShowParameterTypes, v => vm.Bookmarks.ShowParameterTypes = v));
            menu.Items.Add(ToggleItem("Show Parameter Names", () => vm.Bookmarks.ShowParameterNames, v => vm.Bookmarks.ShowParameterNames = v));
            menu.Items.Add(ToggleItem("Show Declaring Types", () => vm.Bookmarks.ShowDeclaringTypes, v => vm.Bookmarks.ShowDeclaringTypes = v));
            menu.Items.Add(ToggleItem("Show Namespaces", () => vm.Bookmarks.ShowNamespaces, v => vm.Bookmarks.ShowNamespaces = v));
            menu.Items.Add(ToggleItem("Show Return Types", () => vm.Bookmarks.ShowReturnTypes, v => vm.Bookmarks.ShowReturnTypes = v));
            menu.Items.Add(ToggleItem("Show Intrinsic Type Keywords", () => vm.Bookmarks.ShowIntrinsicTypeKeywords, v => vm.Bookmarks.ShowIntrinsicTypeKeywords = v));
        }
        else
        {
            menu.Items.Add(Item("Disable", entry.ToggleEnabledCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove Bookmark", entry.RemoveCommand));
        }
        return menu;
    }
}
