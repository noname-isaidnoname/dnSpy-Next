using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.Extensions;
using Wpf = System.Windows.Controls;
using WpfControls = System.Windows.Controls;
using WpfFoundation = System.Windows;
using WpfFrameworkElement = System.Windows.FrameworkElement;
using AvaloniaControl = Avalonia.Controls.Control;

namespace DnSpy.App.Services;

/// <summary>
/// Adapts classic extension UI objects (Avalonia controls, lightweight WPF shim controls/programmatic
/// control trees and plain view-model objects) to interactive Avalonia controls. Unsupported objects
/// produce a visible diagnostic control and a host warning instead of a silent placeholder.
/// </summary>
internal sealed class LegacyUiObjectAdapter
{
    private readonly ExtensionHost _host;

    public LegacyUiObjectAdapter(ExtensionHost host) => _host = host;

    public AvaloniaControl CreateControl(object? ui, string? title = null)
    {
        if (ui is AvaloniaControl existing)
            return existing;
        if (ui is string text)
            return BuildStringControl(text, title);
        if (ui is null)
            return BuildWarning(Localization.T("This classic extension did not supply a UI object."), title);
        try
        {
            var control = TryAdapt(ui, 0);
            if (control is not null)
                return control;
            if (ui is INotifyPropertyChanged || ui.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => p.CanRead && p.GetIndexParameters().Length == 0))
                return CreatePropertyGrid(ui, title);
            return BuildWarning(string.Format(Localization.T("Classic UI object '{0}' is not an Avalonia control or a supported WPF control. {1}"), ui.GetType().FullName, ui.ToString() ?? ""), title);
        }
        catch (Exception ex)
        {
            _host.WriteOutput(string.Format(Localization.T("Could not adapt classic UI object '{0}': {1}"), ui.GetType().FullName, ex.Message), ExtensionLogLevel.Warning, "Extensions");
            return BuildWarning(string.Format(Localization.T("Classic UI object '{0}' could not be adapted: {1}"), ui.GetType().FullName, ex.Message), title);
        }
    }

    private AvaloniaControl BuildStringControl(string text, string? title)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) });
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) });
        return panel;
    }

    private AvaloniaControl BuildWarning(string message, string? title)
    {
        _host.WriteOutput(message, ExtensionLogLevel.Warning, "Extensions");
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) });
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.Warning) });
        return panel;
    }

    private AvaloniaControl? TryAdapt(object ui, int depth)
    {
        if (depth > 8)
            return new TextBlock { Text = Localization.T("(nested UI depth limit reached)") };
        switch (ui)
        {
            case Wpf.TextBlock text:
                return new TextBlock
                {
                    Text = text.Text ?? "",
                    TextWrapping = text.TextWrapping == WpfFoundation.TextWrapping.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    Foreground = ToBrush(text.Foreground) ?? new SolidColorBrush(ThemeManager.Current.TextPrimary),
                    FontWeight = text.FontWeight.Weight >= 600 ? FontWeight.SemiBold : FontWeight.Normal,
                    FontSize = text.FontSize > 0 ? text.FontSize : 12,
                };
            case Wpf.Label label:
                return AdaptContent(label.Content, depth + 1) ?? new TextBlock { Text = label.Content?.ToString() ?? "", Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) };
            case Wpf.TextBox textBox:
                return AdaptTextBox(textBox, depth);
            case Wpf.Button button:
                return AdaptButton(button, depth);
            case Wpf.CheckBox checkBox:
                return AdaptCheckBox(checkBox, depth);
            case Wpf.ComboBox comboBox:
                return AdaptComboBox(comboBox);
            case Wpf.ListBox listBox:
                return AdaptListBox(listBox);
            case Wpf.StackPanel stack:
                return AdaptPanelChildren(stack.Children, stack.Orientation == Wpf.Orientation.Horizontal ? Orientation.Horizontal : Orientation.Vertical, stack, depth);
            case Wpf.Grid grid:
            {
                var avGrid = new Grid();
                foreach (var child in grid.Children)
                {
                    var adapted = AdaptContent(child, depth + 1);
                    if (adapted is null) continue;
                    var row = Wpf.Grid.GetRow(child);
                    var col = Wpf.Grid.GetColumn(child);
                    if (row > 0) Avalonia.Controls.Grid.SetRow(adapted, row);
                    if (col > 0) Avalonia.Controls.Grid.SetColumn(adapted, col);
                    avGrid.Children.Add(adapted);
                }
                return avGrid;
            }
            case Wpf.Panel panel:
                return AdaptPanelChildren(panel.Children, Orientation.Vertical, panel, depth);
            case Wpf.ItemsControl itemsControl:
            {
                var avList = new ItemsControl { ItemsSource = itemsControl.Items };
                return avList;
            }
            case Wpf.ScrollViewer scroll:
            {
                var avScroll = new ScrollViewer();
                var inner = AdaptContent(scroll.Content, depth + 1) ?? AdaptDataContext(scroll, depth);
                if (inner is not null) avScroll.Content = inner;
                return avScroll;
            }
            case Wpf.Border border:
            {
                var avBorder = new Border { BorderThickness = new Thickness(border.BorderThickness.Left, border.BorderThickness.Top, border.BorderThickness.Right, border.BorderThickness.Bottom) };
                var inner = AdaptContent(border.Content, depth + 1) ?? AdaptDataContext(border, depth);
                if (inner is not null) avBorder.Child = inner;
                return avBorder;
            }
            case WpfFoundation.FrameworkElement framework:
            {
                var inner = framework is Wpf.ContentControl cc ? AdaptContent(cc.Content, depth + 1) : null;
                inner ??= AdaptDataContext(framework, depth);
                if (inner is not null)
                    return inner;
                // Custom WPF control with its own properties: expose an interactive property grid.
                return CreatePropertyGrid(framework, null);
            }
            case INotifyPropertyChanged:
                return CreatePropertyGrid(ui, null);
        }
        return null;
    }

    private AvaloniaControl? AdaptContent(object? content, int depth)
    {
        if (content is null) return null;
        if (content is AvaloniaControl control) return control;
        return TryAdapt(content, depth) ?? (content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) } : null);
    }

    private AvaloniaControl? AdaptDataContext(WpfFrameworkElement element, int depth)
    {
        if (element.DataContext is null)
            return null;
        var content = AdaptContent(element.DataContext, depth + 1);
        if (content is AvaloniaControl control)
            return control;
        return CreatePropertyGrid(element.DataContext, null);
    }

    private AvaloniaControl AdaptTextBox(Wpf.TextBox textBox, int depth)
    {
        var box = new TextBox
        {
            Text = textBox.Text ?? "",
            IsReadOnly = textBox.IsReadOnly,
            AcceptsReturn = textBox.AcceptsReturn,
            TextWrapping = textBox.TextWrapping == WpfFoundation.TextWrapping.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        if (double.IsFinite(textBox.Width) && textBox.Width > 0)
            box.Width = textBox.Width;
        box.TextChanged += (_, _) => { if (textBox.Text != (box.Text ?? "")) textBox.Text = box.Text ?? ""; };
        textBox.TextChanged += (_, _) => { if ((box.Text ?? "") != textBox.Text) box.Text = textBox.Text ?? ""; };
        return box;
    }

    private AvaloniaControl AdaptButton(Wpf.Button button, int depth)
    {
        var content = button.Content;
        object header;
        if (content is AvaloniaControl or WpfFoundation.FrameworkElement)
            header = (object?)AdaptContent(content, depth + 1) ?? "";
        else
            header = content?.ToString() ?? "";
        var avButton = new Button { Content = header, IsEnabled = button.IsEnabled };
        avButton.Click += (_, _) =>
        {
            try { button.PerformClick(); }
            catch (Exception ex) { _host.WriteOutput(string.Format(Localization.T("Classic button click failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Extensions"); }
        };
        return avButton;
    }

    private AvaloniaControl AdaptCheckBox(Wpf.CheckBox checkBox, int depth)
    {
        var content = checkBox.Content;
        var header = content is WpfFoundation.FrameworkElement ? AdaptContent(content, depth + 1) : (object?)(content?.ToString() ?? "");
        var avCheck = new Avalonia.Controls.CheckBox
        {
            Content = header,
            IsChecked = checkBox.IsChecked == true,
            IsEnabled = checkBox.IsEnabled,
        };
        avCheck.IsCheckedChanged += (_, _) =>
        {
            var value = avCheck.IsChecked == true;
            if (checkBox.IsChecked != value)
                checkBox.IsChecked = value;
        };
        return avCheck;
    }

    private AvaloniaControl AdaptComboBox(Wpf.ComboBox comboBox)
    {
        var avCombo = new Avalonia.Controls.ComboBox
        {
            ItemsSource = comboBox.Items,
            SelectedIndex = comboBox.SelectedIndex,
            IsEnabled = comboBox.IsEnabled,
        };
        if (double.IsFinite(comboBox.Width) && comboBox.Width > 0)
            avCombo.Width = comboBox.Width;
        avCombo.SelectionChanged += (_, _) =>
        {
            if (comboBox.SelectedIndex != avCombo.SelectedIndex)
                comboBox.SelectedIndex = avCombo.SelectedIndex;
        };
        comboBox.SelectionChanged += (_, _) =>
        {
            if (avCombo.SelectedIndex != comboBox.SelectedIndex)
                avCombo.SelectedIndex = comboBox.SelectedIndex;
        };
        return avCombo;
    }

    private AvaloniaControl AdaptListBox(Wpf.ListBox listBox)
    {
        var avList = new Avalonia.Controls.ListBox
        {
            ItemsSource = listBox.Items,
            SelectedIndex = listBox.SelectedIndex,
            IsEnabled = listBox.IsEnabled,
        };
        avList.SelectionChanged += (_, _) =>
        {
            if (listBox.SelectedIndex != avList.SelectedIndex)
                listBox.SelectedIndex = avList.SelectedIndex;
        };
        return avList;
    }

    private AvaloniaControl AdaptPanelChildren(IEnumerable<System.Windows.UIElement> children, Orientation orientation, WpfControls.Panel panel, int depth)
    {
        var sp = new StackPanel { Orientation = orientation };
        if (double.IsFinite(panel.Width) && panel.Width > 0) sp.Width = panel.Width;
        foreach (var child in children)
        {
            if (AdaptContent(child, depth + 1) is { } adapted)
                sp.Children.Add(adapted);
        }
        return sp;
    }

    private static IBrush? ToBrush(System.Windows.Media.Brush? brush)
    {
        if (brush?.Color is not { } color)
            return null;
        return new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
    }

    public AvaloniaControl CreatePropertyGrid(object model, string? title = null)
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold });
        var refreshers = new List<Action>();
        var added = 0;
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.DeclaringType != typeof(object))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (property.GetCustomAttribute<BrowsableAttribute>()?.Browsable == false)
                continue;
            var type = property.PropertyType;
            var label = new TextBlock { Text = SplitWords(property.Name), Width = 190, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) };
            AvaloniaControl editor;
            if (type == typeof(bool) || type == typeof(bool?))
            {
                var check = new Avalonia.Controls.CheckBox { IsChecked = property.GetValue(model) as bool? == true, IsEnabled = property.CanWrite };
                if (property.CanWrite)
                {
                    var captured = property;
                    check.IsCheckedChanged += (_, _) =>
                    {
                        try { captured.SetValue(model, check.IsChecked == true); } catch { }
                    };
                }
                refreshers.Add(() => { if (property.CanRead) check.IsChecked = property.GetValue(model) as bool? == true; });
                editor = check;
            }
            else if (type == typeof(string))
            {
                var box = new TextBox { Text = property.GetValue(model) as string ?? "", IsReadOnly = !property.CanWrite, Width = 340 };
                if (property.CanWrite)
                {
                    var captured = property;
                    box.TextChanged += (_, _) => { try { captured.SetValue(model, box.Text ?? ""); } catch { } };
                }
                refreshers.Add(() => { if (property.CanRead) box.Text = property.GetValue(model) as string ?? ""; });
                editor = box;
            }
            else if (type.IsEnum)
            {
                var names = Enum.GetNames(type);
                var combo = new Avalonia.Controls.ComboBox { ItemsSource = names, SelectedIndex = Math.Max(0, Array.IndexOf(names, property.GetValue(model)?.ToString())), IsEnabled = property.CanWrite, Width = 220 };
                if (property.CanWrite)
                {
                    var captured = property;
                    combo.SelectionChanged += (_, _) =>
                    {
                        if (combo.SelectedIndex < 0 || combo.SelectedIndex >= names.Length) return;
                        try { captured.SetValue(model, Enum.Parse(type, names[combo.SelectedIndex])); } catch { }
                    };
                }
                refreshers.Add(() => { var names2 = Enum.GetNames(type); combo.SelectedIndex = Math.Max(0, Array.IndexOf(names2, property.GetValue(model)?.ToString())); });
                editor = combo;
            }
            else if (type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(float) || type == typeof(decimal))
            {
                var numeric = new NumericUpDown { Value = TryToDecimal(property.GetValue(model)), Minimum = -1000000, Maximum = 1000000, Increment = 1, FormatString = type == typeof(int) || type == typeof(long) ? "0" : "0.##", IsEnabled = property.CanWrite, Width = 150 };
                if (property.CanWrite)
                {
                    var captured = property;
                    numeric.ValueChanged += (_, _) =>
                    {
                        if (numeric.Value is not { } value) return;
                        try
                        {
                            object converted = type == typeof(int) ? (int)value : type == typeof(long) ? (long)value : type == typeof(double) ? (double)value : type == typeof(float) ? (float)value : (decimal)value;
                            captured.SetValue(model, converted);
                        }
                        catch { }
                    };
                }
                Refrefreshers(refreshers, property, model, numeric);
                editor = numeric;
            }
            else if (typeof(System.Windows.Input.ICommand).IsAssignableFrom(type))
            {
                var button = new Button { Content = SplitWords(property.Name.Replace("Command", "")), MinWidth = 90 };
                button.Click += (_, _) =>
                {
                    try
                    {
                        if (property.GetValue(model) is System.Windows.Input.ICommand command && command.CanExecute(null))
                            command.Execute(null);
                        foreach (var refresh in refreshers) refresh();
                    }
                    catch (Exception ex) { _host.WriteOutput(string.Format(Localization.T("Classic model command failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Extensions"); }
                };
                panel.Children.Add(button);
                added++;
                continue;
            }
            else if (type != typeof(object) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var list = new Avalonia.Controls.ListBox { ItemsSource = property.GetValue(model) as IEnumerable, MaxHeight = 140, Width = 340 };
                refreshers.Add(() => { if (property.CanRead) list.ItemsSource = property.GetValue(model) as IEnumerable; });
                editor = list;
            }
            else
            {
                var value = SafeToString(property.GetValue(model));
                var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) };
                refreshers.Add(() => { if (property.CanRead) text.Text = SafeToString(property.GetValue(model)); });
                editor = text;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(label);
            row.Children.Add(editor);
            panel.Children.Add(row);
            added++;
        }
        if (added == 0)
            panel.Children.Add(new TextBlock { Text = Localization.T("(no editable properties)"), Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary) });
        if (model is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged += (_, _) =>
            {
                foreach (var refresh in refreshers)
                {
                    try { refresh(); } catch { }
                }
            };
        }
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    private static void Refrefreshers(List<Action> refreshers, PropertyInfo property, object model, NumericUpDown numeric)
        => refreshers.Add(() => { if (property.CanRead) numeric.Value = TryToDecimal(property.GetValue(model)); });

    private static decimal? TryToDecimal(object? value)
    {
        try { return value is null ? null : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture); }
        catch { return null; }
    }

    private static string SafeToString(object? value)
    {
        try { return value?.ToString() ?? ""; }
        catch (Exception ex) { return "<" + ex.GetType().Name + ">"; }
    }

    public static string SplitWords(string name)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
