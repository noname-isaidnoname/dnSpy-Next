using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
        if (Vm?.Bookmarks.SelectedItem is not { } entry)
            return false;
        return Vm.Bookmarks.Remove(entry);
    }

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
            return new MenuItem { Header = header, Command = command };
        }

        var menu = new ContextMenu();
        menu.Items.Add(Item("Go To", entry.GoToCommand));
        menu.Items.Add(Item(entry.Enabled ? "Disable" : "Enable", entry.ToggleEnabledCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remove Bookmark", entry.RemoveCommand));
        return menu;
    }
}
