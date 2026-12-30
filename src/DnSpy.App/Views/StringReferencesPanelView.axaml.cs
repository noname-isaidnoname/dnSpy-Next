using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>String Searcher bottom-dock panel view with client-side filtering, sorting and colored runs.</summary>
public partial class StringReferencesPanelView : UserControl
{
    private StringSearcherPanelViewModel? _vm;
    private ContextMenu? _contextMenu;

    public StringReferencesPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _vm = DataContext as StringSearcherPanelViewModel;
        BuildContextMenu();
        ResultsList.ContextMenu = _contextMenu;
    }

    public ContextMenu? ResultsContextMenu => _contextMenu;
    public ListBox ResultsBox => ResultsList;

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
        menu.Items.Add(Item("Copy Formatted", () => _ = _vm?.CopyFormattedAsync(), new KeyGesture(Key.C, KeyModifiers.Control)));
        menu.Items.Add(Item("Copy Raw", () => _ = _vm?.CopyRawAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Go to Reference in Code", () => _ = (_vm?.OpenSelectedAsync(false) ?? Task.FromResult(false)), new KeyGesture(Key.Enter)));
        menu.Items.Add(Item("Go to Reference in Code (New Tab)", () => _ = (_vm?.OpenSelectedAsync(true) ?? Task.FromResult(false))));
        _contextMenu = menu;
    }

    private async void QueryBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            e.Handled = true;
            await _vm.RunSearchAsync();
        }
    }

    private async void ResultsList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is not null && await _vm.OpenSelectedAsync(false))
            e.Handled = true;
    }

    private async void ResultsList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Enter) { e.Handled = true; await _vm.OpenSelectedAsync(ctrl || shift); }
        else if (e.Key == Key.C && ctrl && !shift) { e.Handled = true; await _vm.CopyFormattedAsync(); }
        else if (e.Key == Key.F5) { e.Handled = true; await _vm.RefreshAsync(); }
    }

    private void SortKind_Click(object? sender, RoutedEventArgs e) => _vm?.SortBy("Kind");
    private void SortLiteral_Click(object? sender, RoutedEventArgs e) => _vm?.SortBy("Literal");
    private void SortReferrer_Click(object? sender, RoutedEventArgs e) => _vm?.SortBy("Referrer");
    private void SortModule_Click(object? sender, RoutedEventArgs e) => _vm?.SortBy("Module");
}
