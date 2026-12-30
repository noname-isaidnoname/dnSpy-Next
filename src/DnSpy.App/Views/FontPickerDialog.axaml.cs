using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>System font picker with search and monospaced-only filtering.</summary>
public partial class FontPickerDialog : Window
{
    private readonly string? _preferred;
    public string? SelectedFont { get; private set; }
    public bool MonospacedOnly => MonospacedCheckBox.IsChecked == true;

    public FontPickerDialog() : this(null) { }

    public FontPickerDialog(string? currentFamily)
    {
        _preferred = currentFamily;
        Localization.EnsureResources();
        InitializeComponent();
        SearchBox.TextChanged += (_, _) => RefreshFonts();
        MonospacedCheckBox.IsCheckedChanged += (_, _) => RefreshFonts();
        Opened += (_, _) =>
        {
            RefreshFonts();
            if (!string.IsNullOrWhiteSpace(_preferred))
            {
                var match = FontsList.Items.OfType<string>().FirstOrDefault(f =>
                    string.Equals(f, _preferred, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    FontsList.SelectedItem = match;
            }
            SearchBox.Focus();
        };
    }

    public IReadOnlyList<string> VisibleFonts => FontsList.Items.OfType<string>().ToList();

    public void SetMonospacedOnly(bool value) => MonospacedCheckBox.IsChecked = value;

    public void RefreshFonts()
    {
        var fonts = FontCatalog.Filter(MonospacedOnly, SearchBox.Text);
        var selected = FontsList.SelectedItem as string;
        FontsList.ItemsSource = fonts;
        if (selected is not null && fonts.Contains(selected, StringComparer.OrdinalIgnoreCase))
            FontsList.SelectedItem = selected;
        else if (fonts.Count > 0)
            FontsList.SelectedIndex = 0;
        CountText.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} font(s)"), fonts.Count);
    }

    public bool Confirm()
    {
        if (FontsList.SelectedItem is not string font)
            return false;
        SelectedFont = font;
        Close(true);
        return true;
    }

    private void FontsList_DoubleTapped(object? sender, TappedEventArgs e) => Confirm();
    private void Select_Click(object? sender, RoutedEventArgs e) => Confirm();
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
