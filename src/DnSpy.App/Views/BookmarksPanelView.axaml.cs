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
        // Tunnel so Enter/Delete reach the bookmark row actions before the ListBox consumes them.
        BookmarkList.AddHandler(KeyDownEvent, BookmarkList_KeyDown, RoutingStrategies.Tunnel);
    }

    private MainWindowViewModel? Vm => _vm ??= DataContext as MainWindowViewModel;

    public ListBox ListControl => BookmarkList;
    public BookmarkEntry? SelectedBookmark => Vm?.Bookmarks.SelectedItem;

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
        await Vm.Dialogs.ShowMessageAsync("Bookmark Search Help", Vm.Bookmarks.FilterHelpText);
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
        if (Vm is null)
            return;
        if (e.Key == Key.Enter)
        {
            if (ActivateSelectedBookmark())
                e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            if (RemoveSelectedBookmark())
                e.Handled = true;
        }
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
        MenuItem Item(string header, System.Windows.Input.ICommand command)
        {
            return new MenuItem { Header = Localization.T(header), Command = command };
        }

        var menu = new ContextMenu();
        menu.Items.Add(Item("Go To", entry.GoToCommand));
        menu.Items.Add(Item(entry.Enabled ? "Disable" : "Enable", entry.ToggleEnabledCommand));
        if (Vm is not null)
        {
            menu.Items.Add(Item("Remove Selected Bookmark(s)", Vm.RemoveSelectedBookmarksCommand));
            menu.Items.Add(Item("Copy Formatted", Vm.CopyFormattedBookmarksCommand));
            menu.Items.Add(Item("Export Selected/Matching…", Vm.ExportBookmarksCommand));
            menu.Items.Add(Item("Import Bookmarks…", Vm.ImportBookmarksCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove Matching Bookmarks", Vm.RemoveMatchingBookmarksCommand));
            menu.Items.Add(Item("Toggle Matching Bookmarks", Vm.ToggleMatchingBookmarksCommand));
            menu.Items.Add(Item("Enable All Bookmarks", Vm.EnableAllBookmarksCommand));
            menu.Items.Add(Item("Disable All Bookmarks", Vm.DisableAllBookmarksCommand));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remove Bookmark", entry.RemoveCommand));
        return menu;
    }
}
