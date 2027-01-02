using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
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

    public LegacyUiObjectAdapter(ExtensionHost host)
    {
        _host = host;
        WpfXamlCompatLoader.Install(host);
    }

    public AvaloniaControl CreateControl(object? ui, string? title = null)
    {
        if (ui is AvaloniaControl existing)
            return existing;
        if (ui is string text)
            return BuildStringControl(text, title);
        if (ui is null)
            return BuildWarning(Localization.T("This classic extension did not supply a UI object."), title);
        if (ui is WpfFrameworkElement { Tag: string tag } && tag.StartsWith("load-error:", StringComparison.Ordinal))
            return BuildWarning(tag["load-error:".Length..], title);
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
        if (ui is not WpfFrameworkElement && ui is not AvaloniaControl &&
            WpfXamlCompatLoader.TryInstantiateDataTemplate(ui, out var templated) && templated is not null)
            return TryAdapt(templated, depth + 1);
        switch (ui)
        {
            case Wpf.TextBlock text:
            {
                var avBlock = new TextBlock
                {
                    Text = text.Text ?? "",
                    TextWrapping = text.TextWrapping == WpfFoundation.TextWrapping.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    Foreground = ToBrush(text.Foreground) ?? new SolidColorBrush(ThemeManager.Current.TextPrimary),
                    FontWeight = text.FontWeight.Weight >= 600 ? FontWeight.SemiBold : FontWeight.Normal,
                    FontSize = text.FontSize > 0 ? text.FontSize : 12,
                };
                var link = CreateBinding(text, "Text");
                if (link is not null)
                {
                    link.ApplyTo(value =>
                    {
                        var s = value?.ToString() ?? "";
                        text.Text = s;
                        avBlock.Text = s;
                    });
                }
                return avBlock;
            }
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
                if (grid.RowDefinitions.Count > 0)
                {
                    foreach (var rowDef in grid.RowDefinitions)
                        avGrid.RowDefinitions.Add(new Avalonia.Controls.RowDefinition(ToGridLength(rowDef.Height)));
                }
                if (grid.ColumnDefinitions.Count > 0)
                {
                    foreach (var colDef in grid.ColumnDefinitions)
                        avGrid.ColumnDefinitions.Add(new Avalonia.Controls.ColumnDefinition(ToGridLength(colDef.Width)));
                }
                foreach (var child in grid.Children)
                {
                    var adapted = AdaptContent(child, depth + 1);
                    if (adapted is null) continue;
                    var row = Wpf.Grid.GetRow(child);
                    var col = Wpf.Grid.GetColumn(child);
                    if (row > 0) Avalonia.Controls.Grid.SetRow(adapted, row);
                    if (col > 0) Avalonia.Controls.Grid.SetColumn(adapted, col);
                    var rowSpan = Wpf.Grid.GetRowSpan(child);
                    var colSpan = Wpf.Grid.GetColumnSpan(child);
                    if (rowSpan > 1) Avalonia.Controls.Grid.SetRowSpan(adapted, rowSpan);
                    if (colSpan > 1) Avalonia.Controls.Grid.SetColumnSpan(adapted, colSpan);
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
            case Wpf.Decorator decorator:
            {
                var inner = AdaptContent(decorator.Child, depth + 1) ?? AdaptDataContext(decorator, depth);
                if (inner is not null)
                    return inner;
                return CreatePropertyGrid(decorator, null);
            }
            case Wpf.HeaderedContentControl headered:
            {
                var panel = new StackPanel { Spacing = 4 };
                if (headered.Header is not null)
                {
                    var header = AdaptContent(headered.Header, depth + 1)
                        ?? new TextBlock { Text = headered.Header.ToString() ?? "", FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary) };
                    panel.Children.Add(header);
                }
                var content = AdaptContent(headered.Content, depth + 1) ?? AdaptDataContext(headered, depth);
                if (content is not null)
                    panel.Children.Add(content);
                return panel.Children.Count == 0 ? CreatePropertyGrid(headered, null) : panel;
            }
            case Wpf.Slider slider:
            {
                var avSlider = new Avalonia.Controls.Slider { Minimum = slider.Minimum, Maximum = slider.Maximum, Value = slider.Value };
                var link = CreateBinding(slider, "Value");
                if (link is not null)
                    link.ApplyTo(v =>
                    {
                        if (v is IConvertible)
                        {
                            try
                            {
                                var d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                                slider.Value = d;
                                avSlider.Value = d;
                            }
                            catch { }
                        }
                    });
                return avSlider;
            }
            case Wpf.ProgressBar progress:
            {
                return new Avalonia.Controls.ProgressBar
                {
                    Minimum = progress.Minimum,
                    Maximum = progress.Maximum,
                    Value = progress.Value,
                    IsIndeterminate = progress.IsIndeterminate,
                };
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
        var syncing = false;
        var link = CreateBinding(textBox, "Text");
        box.TextChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if (textBox.Text != (box.Text ?? "")) textBox.Text = box.Text ?? "";
                link?.TrySetSource(box.Text ?? "");
            }
            finally { syncing = false; }
        };
        textBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if ((box.Text ?? "") != textBox.Text) box.Text = textBox.Text ?? "";
                link?.TrySetSource(textBox.Text ?? "");
            }
            finally { syncing = false; }
        };
        if (link is not null)
        {
            link.ApplyTo(value =>
            {
                if (syncing) return;
                syncing = true;
                try
                {
                    var s = value?.ToString() ?? "";
                    textBox.Text = s;
                    box.Text = s;
                }
                finally { syncing = false; }
            });
        }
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
        var contentLink = CreateBinding(button, "Content");
        if (contentLink is not null)
        {
            contentLink.ApplyTo(value =>
            {
                var s = value?.ToString() ?? "";
                button.Content = s;
                avButton.Content = s;
            });
        }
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
        var syncing = false;
        var link = CreateBinding(checkBox, "IsChecked");
        avCheck.IsCheckedChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                var value = avCheck.IsChecked == true;
                if (checkBox.IsChecked != value)
                    checkBox.IsChecked = value;
                link?.TrySetSource(value);
            }
            finally { syncing = false; }
        };
        WpfFoundation.RoutedEventHandler syncFromWpf = (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                avCheck.IsChecked = checkBox.IsChecked == true;
                link?.TrySetSource(checkBox.IsChecked == true);
            }
            finally { syncing = false; }
        };
        checkBox.Checked += syncFromWpf;
        checkBox.Unchecked += syncFromWpf;
        if (link is not null)
        {
            link.ApplyTo(value =>
            {
                if (syncing) return;
                syncing = true;
                try
                {
                    var b = ToBool(value);
                    checkBox.IsChecked = b;
                    avCheck.IsChecked = b;
                }
                finally { syncing = false; }
            });
        }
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
        var syncing = false;
        var link = CreateBinding(comboBox, "SelectedItem", "SelectedIndex", "Text");
        avCombo.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if (comboBox.SelectedIndex != avCombo.SelectedIndex)
                    comboBox.SelectedIndex = avCombo.SelectedIndex;
                var targetProperty = comboBox.DataBindingTargetProperty;
                if (string.Equals(targetProperty, "SelectedIndex", StringComparison.OrdinalIgnoreCase))
                    link?.TrySetSource(avCombo.SelectedIndex);
                else if (string.Equals(targetProperty, "SelectedItem", StringComparison.OrdinalIgnoreCase))
                    link?.TrySetSource(avCombo.SelectedItem);
            }
            finally { syncing = false; }
        };
        comboBox.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if (avCombo.SelectedIndex != comboBox.SelectedIndex)
                    avCombo.SelectedIndex = comboBox.SelectedIndex;
            }
            finally { syncing = false; }
        };
        if (link is not null)
        {
            link.ApplyTo(value =>
            {
                if (syncing) return;
                syncing = true;
                try
                {
                    var targetProperty = comboBox.DataBindingTargetProperty;
                    if (string.Equals(targetProperty, "SelectedIndex", StringComparison.OrdinalIgnoreCase))
                    {
                        comboBox.SelectedIndex = TryToInt(value);
                        avCombo.SelectedIndex = comboBox.SelectedIndex;
                    }
                    else
                    {
                        comboBox.SelectedItem = value;
                        avCombo.SelectedItem = value;
                    }
                }
                finally { syncing = false; }
            });
        }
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
        var syncing = false;
        var link = CreateBinding(listBox, "SelectedItem", "SelectedIndex");
        avList.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if (listBox.SelectedIndex != avList.SelectedIndex)
                    listBox.SelectedIndex = avList.SelectedIndex;
                var targetProperty = listBox.DataBindingTargetProperty;
                if (string.Equals(targetProperty, "SelectedIndex", StringComparison.OrdinalIgnoreCase))
                    link?.TrySetSource(avList.SelectedIndex);
                else if (string.Equals(targetProperty, "SelectedItem", StringComparison.OrdinalIgnoreCase))
                    link?.TrySetSource(avList.SelectedItem);
            }
            finally { syncing = false; }
        };
        listBox.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                if (avList.SelectedIndex != listBox.SelectedIndex)
                    avList.SelectedIndex = listBox.SelectedIndex;
            }
            finally { syncing = false; }
        };
        if (link is not null)
        {
            link.ApplyTo(value =>
            {
                if (syncing) return;
                syncing = true;
                try
                {
                    var targetProperty = listBox.DataBindingTargetProperty;
                    if (string.Equals(targetProperty, "SelectedIndex", StringComparison.OrdinalIgnoreCase))
                    {
                        listBox.SelectedIndex = TryToInt(value);
                        avList.SelectedIndex = listBox.SelectedIndex;
                    }
                    else
                    {
                        listBox.SelectedItem = value;
                        avList.SelectedItem = value;
                    }
                }
                finally { syncing = false; }
            });
        }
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

    private static bool ToBool(object? value) => value switch
    {
        bool b => b,
        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
        int i => i != 0,
        _ => false,
    };

    private static int TryToInt(object? value)
    {
        if (value is int i) return i;
        if (value is null) return -1;
        return int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : -1;
    }

    private static GridLength ToGridLength(WpfFoundation.GridLength value)
    {
        if (value.IsAuto)
            return new GridLength(0, GridUnitType.Auto);
        if (value.IsStar)
            return new GridLength(value.Value <= 0 ? 1 : value.Value, GridUnitType.Star);
        return new GridLength(value.Value, GridUnitType.Pixel);
    }

    private object? ResolveBindingSource(WpfFoundation.UIElement element)
    {
        if (element.DataBindingSource is not null)
            return element.DataBindingSource;
        if (!string.IsNullOrWhiteSpace(element.DataBindingElementName))
        {
            WpfFoundation.FrameworkElement? root = element as WpfFoundation.FrameworkElement;
            for (var parent = (element as WpfFoundation.FrameworkElement)?.Parent as WpfFoundation.FrameworkElement; parent is not null; parent = parent.Parent as WpfFoundation.FrameworkElement)
                root = parent;
            if (root?.FindName(element.DataBindingElementName!) is WpfFoundation.FrameworkElement named)
                return named.DataContext ?? named;
        }
        return (element as WpfFoundation.FrameworkElement)?.DataContext;
    }

    private BindingLink? CreateBinding(WpfFoundation.UIElement element, params string[] supportedTargetProperties)
    {
        if (string.IsNullOrWhiteSpace(element.DataBindingPath))
            return null;
        var targetProperty = element.DataBindingTargetProperty;
        if (!string.IsNullOrWhiteSpace(targetProperty) && supportedTargetProperties.Length > 0 &&
            !supportedTargetProperties.Any(p => string.Equals(p, targetProperty, StringComparison.OrdinalIgnoreCase)))
            return null;
        var source = ResolveBindingSource(element);
        if (source is null)
            return null;
        var path = element.DataBindingPath!.Trim();
        if (path.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
            path = path["Path=".Length..];
        if (path.Length == 0 || path == ".")
            return null;
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;
        try
        {
            // Verify the path resolves and has a readable final property.
            var current = source;
            PropertyInfo? leaf = null;
            foreach (var part in parts)
            {
                if (current is null)
                    break;
                leaf = FindProperty(current.GetType(), part);
                if (leaf is null || !leaf.CanRead)
                    break;
                current = leaf.GetValue(current);
            }
            var link = new BindingLink(this, element, source, parts);
            // Initial read verifies all intermediate values.
            if (!link.CanRead)
            {
                _host.WriteOutput(string.Format(Localization.T("Classic XAML binding '{0}' could not be resolved on '{1}'."), path, source.GetType().FullName), ExtensionLogLevel.Warning, "Extensions");
                return null;
            }
            return link;
        }
        catch (Exception ex)
        {
            _host.WriteOutput(string.Format(Localization.T("Classic XAML binding '{0}' failed: {1}"), path, ex.Message), ExtensionLogLevel.Warning, "Extensions");
            return null;
        }
    }

    private static PropertyInfo? FindProperty(Type type, string name)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            var property = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase | BindingFlags.DeclaredOnly);
            if (property is not null)
                return property;
        }
        return type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
    }

    private sealed class BindingLink
    {
        private readonly LegacyUiObjectAdapter _adapter;
        private readonly WpfFoundation.UIElement _element;
        private readonly object _source;
        private readonly string[] _parts;
        private readonly string _firstPropertyName;
        private Action<object?>? _apply;
        private bool _subscribed;

        public BindingLink(LegacyUiObjectAdapter adapter, WpfFoundation.UIElement element, object source, string[] parts)
        {
            _adapter = adapter;
            _element = element;
            _source = source;
            _parts = parts;
            _firstPropertyName = parts[0];
        }

        public bool CanRead => TryRead(out _);

        public bool TryRead(out object? value)
        {
            value = null;
            object? current = _source;
            foreach (var part in _parts)
            {
                if (current is null)
                    return false;
                var property = FindProperty(current.GetType(), part);
                if (property is null || !property.CanRead)
                    return false;
                try { current = property.GetValue(current); }
                catch { return false; }
            }
            value = current;
            return true;
        }

        public void ApplyTo(Action<object?> apply)
        {
            _apply = apply;
            if (TryRead(out var initial))
                apply(initial);
            if (!_subscribed && _source is INotifyPropertyChanged notifier)
            {
                _subscribed = true;
                notifier.PropertyChanged += OnSourcePropertyChanged;
            }
        }

        private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName) &&
                !string.Equals(e.PropertyName, _firstPropertyName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e.PropertyName, _parts[^1], StringComparison.OrdinalIgnoreCase))
                return;
            var apply = _apply;
            if (apply is not null && TryRead(out var value))
            {
                try { apply(value); }
                catch { }
            }
        }

        public void TrySetSource(object? value)
        {
            object? current = _source;
            for (var i = 0; i < _parts.Length - 1; i++)
            {
                if (current is null) return;
                var property = FindProperty(current.GetType(), _parts[i]);
                if (property is null || !property.CanRead) return;
                try { current = property.GetValue(current); } catch { return; }
            }
            if (current is null) return;
            var leaf = FindProperty(current.GetType(), _parts[^1]);
            if (leaf is null || !leaf.CanWrite) return;
            try
            {
                var targetType = Nullable.GetUnderlyingType(leaf.PropertyType) ?? leaf.PropertyType;
                object? converted;
                if (value is null)
                {
                    if (leaf.PropertyType.IsValueType && Nullable.GetUnderlyingType(leaf.PropertyType) is null)
                        return;
                    converted = null;
                }
                else if (leaf.PropertyType.IsInstanceOfType(value))
                    converted = value;
                else if (targetType == typeof(string))
                    converted = value.ToString() ?? "";
                else if (targetType == typeof(bool))
                    converted = ToBool(value);
                else if (targetType.IsEnum)
                    converted = Enum.Parse(targetType, value.ToString() ?? "", ignoreCase: true);
                else
                    converted = Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
                leaf.SetValue(current, converted);
            }
            catch { }
        }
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
