using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>Message box dialog supporting classic dnSpy MsgBoxButton flag combinations.</summary>
public sealed class ChoiceMessageDialog : Window
{
    private readonly dnSpy.Contracts.App.MsgBoxButton _buttons;

    public dnSpy.Contracts.App.MsgBoxButton DefaultButton =>
        _buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.OK) ? dnSpy.Contracts.App.MsgBoxButton.OK :
        _buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.Yes) ? dnSpy.Contracts.App.MsgBoxButton.Yes :
        _buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.No) ? dnSpy.Contracts.App.MsgBoxButton.No :
        dnSpy.Contracts.App.MsgBoxButton.Cancel;

    public ChoiceMessageDialog() : this("dnSpy Next", "", dnSpy.Contracts.App.MsgBoxButton.OK) { }

    public ChoiceMessageDialog(string title, string message, dnSpy.Contracts.App.MsgBoxButton buttons)
    {
        _buttons = buttons;
        Title = title;
        Width = 480;
        MinHeight = 190;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(ThemeManager.Current.PanelBackground);
        var foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary);
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = foreground });
        panel.Children.Add(new ScrollViewer { MaxHeight = 240, Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = foreground } });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        if (buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.OK))
            row.Children.Add(CreateButton("OK", dnSpy.Contracts.App.MsgBoxButton.OK));
        if (buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.Yes))
            row.Children.Add(CreateButton("Yes", dnSpy.Contracts.App.MsgBoxButton.Yes));
        if (buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.No))
            row.Children.Add(CreateButton("No", dnSpy.Contracts.App.MsgBoxButton.No));
        if (buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.Cancel))
            row.Children.Add(CreateButton("Cancel", dnSpy.Contracts.App.MsgBoxButton.Cancel));
        if (row.Children.Count == 0)
            row.Children.Add(CreateButton("OK", dnSpy.Contracts.App.MsgBoxButton.OK));
        panel.Children.Add(row);
        Opened += (_, _) =>
        {
            foreach (var button in row.Children.OfType<Button>())
                button.IsDefault = string.Equals(button.Content?.ToString(), DefaultButton == dnSpy.Contracts.App.MsgBoxButton.OK ? "OK" : DefaultButton == dnSpy.Contracts.App.MsgBoxButton.Yes ? "Yes" : DefaultButton == dnSpy.Contracts.App.MsgBoxButton.No ? "No" : "Cancel", StringComparison.Ordinal);
        };
        Content = panel;
    }

    private Button CreateButton(string text, dnSpy.Contracts.App.MsgBoxButton result)
    {
        var button = new Button { Content = text, MinWidth = 78 };
        button.Click += (_, _) => Close(result);
        return button;
    }
}
