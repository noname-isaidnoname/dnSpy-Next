// GPLv3-compatible lightweight WPF control/model shim for classic dnSpy extensions.
// The Avalonia rebuild cannot host real WPF controls; LegacyUiObjectAdapter maps these
// objects to interactive Avalonia controls.
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;

namespace System.Windows
{
    public interface IInputElement { }

    public class DependencyObject { }

    public class UIElement : DependencyObject, IInputElement
    {
        public bool IsEnabled { get; set; } = true;
        public bool Focusable { get; set; }
        public bool AllowDrop { get; set; }
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public object? Tag { get; set; }
        public object? DataContext { get; set; }
        public object? ToolTip { get; set; }
        public void Focus() { }
    }

    public class FrameworkElement : UIElement
    {
        public double Width { get; set; } = double.NaN;
        public double Height { get; set; } = double.NaN;
        public double MinWidth { get; set; }
        public double MinHeight { get; set; }
        public double MaxWidth { get; set; } = double.PositiveInfinity;
        public double MaxHeight { get; set; } = double.PositiveInfinity;
        public Thickness Margin { get; set; }
        public HorizontalAlignment HorizontalAlignment { get; set; }
        public VerticalAlignment VerticalAlignment { get; set; }
        public string? Name { get; set; }
        public event EventHandler? Loaded;
        public event EventHandler? Unloaded;
        internal void RaiseLoaded() => Loaded?.Invoke(this, EventArgs.Empty);
        internal void RaiseUnloaded() => Unloaded?.Invoke(this, EventArgs.Empty);
    }

    public struct Thickness : IEquatable<Thickness>
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Right { get; set; }
        public double Bottom { get; set; }
        public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }
        public Thickness(double left, double top, double right, double bottom)
        {
            Left = left; Top = top; Right = right; Bottom = bottom;
        }
        public bool Equals(Thickness other) => Left.Equals(other.Left) && Top.Equals(other.Top) && Right.Equals(other.Right) && Bottom.Equals(other.Bottom);
        public override bool Equals(object? obj) => obj is Thickness other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
        public static bool operator ==(Thickness a, Thickness b) => a.Equals(b);
        public static bool operator !=(Thickness a, Thickness b) => !a.Equals(b);
    }

    public enum Visibility { Visible, Hidden, Collapsed }
    public enum HorizontalAlignment { Left, Center, Right, Stretch }
    public enum VerticalAlignment { Top, Center, Bottom, Stretch }
    public enum TextWrapping { NoWrap, Wrap, WrapWithOverflow }
    public enum FontWeights { Normal, Bold, SemiBold }

    public readonly struct FontWeight
    {
        public int Weight { get; }
        public FontWeight(int weight) => Weight = weight;
        public static FontWeight Normal => new(400);
        public static FontWeight Bold => new(700);
        public static FontWeight SemiBold => new(600);
    }

    public readonly struct FontStyle
    {
        public static readonly FontStyle Normal = new(0);
        public static readonly FontStyle Italic = new(1);
        private FontStyle(int value) => Value = value;
        public int Value { get; }
    }

    public class RoutedEvent
    {
        public string Name { get; }
        public RoutedEvent(string name) => Name = name;
    }

    public class RoutedEventArgs : EventArgs
    {
        public RoutedEvent? RoutedEvent { get; set; }
        public object? Source { get; set; }
        public bool Handled { get; set; }
    }

    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);

    public class Window : Controls.ContentControl
    {
        public string? Title { get; set; }
        public bool ShowInTaskbar { get; set; } = true;
        public event EventHandler? Closed;
        public event EventHandler<CancelEventArgs>? Closing;
        public object? DialogResult { get; set; }
        public bool IsVisible { get; private set; }
        public bool Show()
        {
            IsVisible = true;
            RaiseLoaded();
            return true;
        }
        public bool? ShowDialog() => Show();
        public void Close()
        {
            var args = new CancelEventArgs();
            Closing?.Invoke(this, args);
            if (args.Cancel)
                return;
            IsVisible = false;
            Closed?.Invoke(this, EventArgs.Empty);
            RaiseUnloaded();
        }
    }

    public class Application
    {
        public static Application Current { get; } = new();
        public object? MainWindow { get; set; }
        public static void LoadComponent(object component, Uri resourceLocator) =>
            throw new NotSupportedException("Classic XAML/BAML resource loading is not portable to Avalonia; build the UI in code or port it to Avalonia.");
    }

    public static class MessageBox
    {
        public static Controls.MessageBoxResult Show(string messageBoxText, string? caption = null, Controls.MessageBoxButton button = Controls.MessageBoxButton.OK)
        {
            Application.Current.MainWindow?.ToString();
            throw new NotSupportedException("Use dnSpy.Contracts.App.MsgBox.Instance instead of System.Windows.MessageBox.");
        }
    }
}

namespace System.Windows.Media
{
    public readonly struct Color
    {
        public byte A { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public Color(byte a, byte r, byte g, byte b) { A = a; R = r; G = g; B = b; }
        public static Color FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    }
    public class Brush { public Color? Color { get; set; } }
    public class SolidColorBrush : Brush
    {
        public SolidColorBrush() { }
        public SolidColorBrush(Color color) => Color = color;
    }
    public static class Brushes
    {
        public static Brush Black => new SolidColorBrush(Colors.Black);
        public static Brush White => new SolidColorBrush(Colors.White);
        public static Brush Gray => new SolidColorBrush(Colors.Gray);
        public static Brush Red => new SolidColorBrush(Colors.Red);
        public static Brush Green => new SolidColorBrush(Colors.Green);
        public static Brush Blue => new SolidColorBrush(Colors.Blue);
    }
    public static class Colors
    {
        public static Color Black => new(255, 0, 0, 0);
        public static Color White => new(255, 255, 255, 255);
        public static Color Gray => new(255, 128, 128, 128);
        public static Color Red => new(255, 255, 0, 0);
        public static Color Green => new(255, 0, 128, 0);
        public static Color Blue => new(255, 0, 0, 255);
    }
}

namespace System.Windows.Input
{
    [Flags]
    public enum ModifierKeys { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }

    public enum Key
    {
        None = 0, Back = 2, Tab = 3, Enter = 6, Return = 6, Escape = 13, Space = 18,
        PageUp = 21, PageDown = 22, End = 23, Home = 24, Left = 25, Up = 26, Right = 27, Down = 28,
        Delete = 127, D0 = 34, D1 = 35, D2 = 36, D3 = 37, D4 = 38, D5 = 39, D6 = 40, D7 = 41, D8 = 42, D9 = 43,
        A = 44, B = 45, C = 46, D = 47, E = 48, F = 49, G = 50, H = 51, I = 52, J = 53, K = 54, L = 55, M = 56,
        N = 57, O = 58, P = 59, Q = 60, R = 61, S = 62, T = 63, U = 64, V = 65, W = 66, X = 67, Y = 68, Z = 69,
        F1 = 90, F2 = 91, F3 = 92, F4 = 93, F5 = 94, F6 = 95, F7 = 96, F8 = 97, F9 = 98, F10 = 99, F11 = 100, F12 = 101,
    }

    public class ExecutedRoutedEventArgs : RoutedEventArgs
    {
        public ICommand? Command { get; set; }
        public object? Parameter { get; set; }
    }

    public class CanExecuteRoutedEventArgs : RoutedEventArgs
    {
        public ICommand? Command { get; set; }
        public object? Parameter { get; set; }
        public bool CanExecute { get; set; } = true;
        public bool ContinueRouting { get; set; }
    }

    public delegate void ExecutedRoutedEventHandler(object sender, ExecutedRoutedEventArgs e);
    public delegate void CanExecuteRoutedEventHandler(object sender, CanExecuteRoutedEventArgs e);

    public class RoutedCommand : ICommand
    {
        public string? Name { get; }
        public Type? OwnerType { get; }
        public InputGestureCollection InputGestures { get; } = new();
        public event ExecutedRoutedEventHandler? Executed;
        public event CanExecuteRoutedEventHandler? CanExecuteHandler;
        public event EventHandler? CanExecuteChanged;
        public RoutedCommand() { }
        public RoutedCommand(string name, Type ownerType) { Name = name; OwnerType = ownerType; }
        public bool CanExecute(object? parameter)
        {
            var args = new CanExecuteRoutedEventArgs { Command = this, Parameter = parameter, CanExecute = true };
            CanExecuteHandler?.Invoke(this, args);
            return args.CanExecute;
        }
        public void Execute(object? parameter)
        {
            var args = new ExecutedRoutedEventArgs { Command = this, Parameter = parameter };
            Executed?.Invoke(this, args);
        }
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class InputGestureCollection : Collection<object> { }
}

namespace System.Windows.Controls
{
    public enum Orientation { Horizontal, Vertical }
    public enum SelectionMode { Single = 0, Multiple = 1, Extended = 2 }
    public enum VirtualizationMode { Standard, Recycling }
    public enum MessageBoxButton { OK = 0, OKCancel = 1, YesNo = 2, YesNoCancel = 3 }
    public enum MessageBoxResult { None = 0, OK = 1, Cancel = 2, Yes = 6, No = 7 }

    public class Control : FrameworkElement
    {
        public double FontSize { get; set; } = 12;
        public Media.Brush? Foreground { get; set; }
        public Media.Brush? Background { get; set; }
        public FontWeight FontWeight { get; set; }
        public bool IsTabStop { get; set; } = true;
        public int TabIndex { get; set; }
    }

    public class ContentControl : Control
    {
        public object? Content { get; set; }
    }

    public class UserControl : ContentControl { }

    public class TextBlock : Control
    {
        public string? Text { get; set; }
        public TextWrapping TextWrapping { get; set; }
        public override string ToString() => Text ?? "";
    }

    public class Label : ContentControl { }

    public class TextBox : Control
    {
        private string _text = "";
        public string Text
        {
            get => _text;
            set
            {
                value ??= "";
                if (_text == value) return;
                _text = value;
                TextChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public bool IsReadOnly { get; set; }
        public bool AcceptsReturn { get; set; }
        public bool AcceptsTab { get; set; }
        public TextWrapping TextWrapping { get; set; }
        public int MaxLength { get; set; }
        public event EventHandler? TextChanged;
    }

    public class Button : ContentControl
    {
        public event RoutedEventHandler? Click;
        public ICommand? Command { get; set; }
        public object? CommandParameter { get; set; }
        public bool IsDefault { get; set; }
        public bool IsCancel { get; set; }
        public void RaiseClick()
        {
            Click?.Invoke(this, new RoutedEventArgs());
            if (Command is not null && Command.CanExecute(CommandParameter))
                Command.Execute(CommandParameter);
        }
        public virtual void PerformClick() => RaiseClick();
    }

    public class CheckBox : ContentControl
    {
        private bool? _isChecked;
        public bool? IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                if (value == true) Checked?.Invoke(this, new RoutedEventArgs());
                else if (value == false) Unchecked?.Invoke(this, new RoutedEventArgs());
            }
        }
        public event RoutedEventHandler? Checked;
        public event RoutedEventHandler? Unchecked;
        public event RoutedEventHandler? Click;
        public void RaiseClick()
        {
            IsChecked = !(IsChecked == true);
            Click?.Invoke(this, new RoutedEventArgs());
        }
    }

    public class RadioButton : CheckBox { }

    public class ItemsControl : Control
    {
        public ItemCollection Items { get; } = new();
    }

    public class ItemCollection : ObservableCollection<object>
    {
        public void Add(string text) => Add((object)text);
    }

    public class ComboBox : ItemsControl
    {
        private int _selectedIndex = -1;
        private object? _selectedItem;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_selectedIndex == value) return;
                _selectedIndex = value;
                _selectedItem = value >= 0 && value < Items.Count ? Items[value] : null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public object? SelectedItem
        {
            get => _selectedItem;
            set
            {
                var index = value is null ? -1 : Items.IndexOf(value);
                if (_selectedItem == value && _selectedIndex == index) return;
                _selectedItem = value;
                _selectedIndex = index;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public bool IsEditable { get; set; }
        public event EventHandler? SelectionChanged;
    }

    public class ListBox : ItemsControl
    {
        private int _selectedIndex = -1;
        private object? _selectedItem;
        public SelectionMode SelectionMode { get; set; } = SelectionMode.Single;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_selectedIndex == value) return;
                _selectedIndex = value;
                _selectedItem = value >= 0 && value < Items.Count ? Items[value] : null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public object? SelectedItem
        {
            get => _selectedItem;
            set
            {
                var index = value is null ? -1 : Items.IndexOf(value);
                if (_selectedItem == value && _selectedIndex == index) return;
                _selectedItem = value;
                _selectedIndex = index;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public ObservableCollection<object> SelectedItems { get; } = new();
        public event EventHandler? SelectionChanged;
    }

    public class Panel : FrameworkElement
    {
        public UIElementCollection Children { get; } = new();
    }

    public class UIElementCollection : ObservableCollection<UIElement>
    {
        public void Add(object? element)
        {
            if (element is UIElement ui)
                base.Add(ui);
            else if (element is string text)
                base.Add(new TextBlock { Text = text });
        }
        public void AddRange(IEnumerable<UIElement> elements)
        {
            foreach (var element in elements)
                base.Add(element);
        }
        public void Insert(int index, object? element)
        {
            if (element is UIElement ui)
                base.Insert(index, ui);
        }
    }

    public class StackPanel : Panel
    {
        public Orientation Orientation { get; set; } = Orientation.Vertical;
    }

    public class Grid : Panel
    {
        public ColumnDefinitionCollection ColumnDefinitions { get; } = new();
        public RowDefinitionCollection RowDefinitions { get; } = new();
        private readonly Dictionary<UIElement, (int Row, int Column)> _positions = new();
        public static int GetRow(UIElement element)
        {
            var grid = FindOwner(element);
            return grid is not null && grid._positions.TryGetValue(element, out var pos) ? pos.Row : 0;
        }
        public static void SetRow(UIElement element, int value)
        {
            var grid = FindOwner(element);
            if (grid is null) return;
            grid._positions.TryGetValue(element, out var pos);
            grid._positions[element] = (value, pos.Column);
        }
        public static int GetColumn(UIElement element)
        {
            var grid = FindOwner(element);
            return grid is not null && grid._positions.TryGetValue(element, out var pos) ? pos.Column : 0;
        }
        public static void SetColumn(UIElement element, int value)
        {
            var grid = FindOwner(element);
            if (grid is null) return;
            grid._positions.TryGetValue(element, out var pos);
            grid._positions[element] = (pos.Row, value);
        }
        public static int GetRowSpan(UIElement element) => 1;
        public static void SetRowSpan(UIElement element, int value) { }
        public static int GetColumnSpan(UIElement element) => 1;
        public static void SetColumnSpan(UIElement element, int value) { }
        private static Grid? FindOwner(UIElement element)
        {
            if (element is null) return null;
            foreach (var grid in AllGrids)
                if (grid.Children.Contains(element)) return grid;
            return null;
        }
        internal static readonly List<Grid> AllGrids = new();
        public Grid() => AllGrids.Add(this);
    }

    public sealed class ColumnDefinitionCollection : ObservableCollection<ColumnDefinition> { }
    public sealed class RowDefinitionCollection : ObservableCollection<RowDefinition> { }
    public class ColumnDefinition { public double Width { get; set; } = 1; }
    public class RowDefinition { public double Height { get; set; } = 1; }

    public class DockPanel : Panel { }
    public class Border : ContentControl
    {
        public Thickness BorderThickness { get; set; }
        public Media.Brush? BorderBrush { get; set; }
        public Thickness Padding { get; set; }
        public double CornerRadius { get; set; }
    }
    public class ScrollViewer : ContentControl
    {
        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
        public void ScrollToVerticalOffset(double offset) => VerticalOffset = offset;
        public void ScrollToHorizontalOffset(double offset) => HorizontalOffset = offset;
    }
    public class Separator : Control { }
    public class Slider : Control
    {
        public double Minimum { get; set; }
        public double Maximum { get; set; } = 100;
        public double Value { get; set; }
    }
    public class ProgressBar : Control
    {
        public double Minimum { get; set; }
        public double Maximum { get; set; } = 100;
        public double Value { get; set; }
    }
    public class Image : FrameworkElement { public object? Source { get; set; } }
    public class ToolBar : ItemsControl { }
    public class TreeView : ItemsControl
    {
        public object? SelectedItem { get; set; }
#pragma warning disable CS0067
        public event EventHandler? SelectedItemChanged;
#pragma warning restore CS0067
    }
    public class TreeViewItem : ItemsControl { public bool IsExpanded { get; set; } public bool IsSelected { get; set; } public object? Header { get; set; } }
}
