// GPLv3-compatible lightweight WPF control/model shim for classic dnSpy extensions.
// The Avalonia rebuild cannot host real WPF controls; LegacyUiObjectAdapter maps these
// objects to interactive Avalonia controls.
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;

namespace System.Windows
{
    public interface IInputElement
    {
        bool IsEnabled { get; set; }
        bool Focus();
        event Input.KeyboardFocusChangedEventHandler LostKeyboardFocus;
    }

    public class DependencyObject : System.Windows.Threading.DispatcherObject
    {
        private readonly Dictionary<DependencyProperty, object?> _values = new();
        public object? GetValue(DependencyProperty dp)
        {
            ArgumentNullException.ThrowIfNull(dp);
            return _values.TryGetValue(dp, out var value) ? value : dp.DefaultValue;
        }
        public void SetValue(DependencyProperty dp, object? value)
        {
            ArgumentNullException.ThrowIfNull(dp);
            _values.TryGetValue(dp, out var oldValue);
            if (!_values.ContainsKey(dp))
                oldValue = dp.DefaultValue;
            _values[dp] = value;
            dp.RaiseChanged(this, oldValue, value);
        }
        public void SetValue(DependencyPropertyKey key, object? value)
        {
            ArgumentNullException.ThrowIfNull(key);
            SetValue(key.DependencyProperty, value);
        }
        public void ClearValue(DependencyProperty dp)
        {
            ArgumentNullException.ThrowIfNull(dp);
            _values.TryGetValue(dp, out var oldValue);
            if (_values.Remove(dp))
                dp.RaiseChanged(this, oldValue, dp.DefaultValue);
        }
    }

    public class UIElement : DependencyObject, IInputElement
    {
        public bool IsEnabled { get; set; } = true;
        public bool Focusable { get; set; }
        public bool AllowDrop { get; set; }
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public double Opacity { get; set; } = 1;
        public object? Tag { get; set; }
        public object? ToolTip { get; set; }
        public bool IsVisible => Visibility == Visibility.Visible;
        public bool IsFocused { get; set; }
        public bool IsKeyboardFocusWithin { get; set; }
        public bool IsMouseOver { get; set; }
        public Input.InputBindingCollection InputBindings { get; } = new();
        public Input.CommandBindingCollection CommandBindings { get; } = new();
#pragma warning disable CS0067 // WPF shim events are declared for API parity; the host does not raise all of them.
        public event Input.KeyboardFocusChangedEventHandler? LostKeyboardFocus;
        public event Input.KeyboardFocusChangedEventHandler? GotKeyboardFocus;
        public event Input.KeyEventHandler? KeyDown;
        public event Input.KeyEventHandler? PreviewKeyDown;
        public event Input.TextCompositionEventHandler? PreviewTextInput;
        public event Input.MouseEventHandler? MouseEnter;
        public event Input.MouseEventHandler? MouseLeave;
        public event DependencyPropertyChangedEventHandler? IsVisibleChanged;
#pragma warning restore CS0067
        // XAML {Binding ...} compatibility metadata consumed by LegacyUiObjectAdapter.
        public string? DataBindingPath { get; set; }
        public string? DataBindingTargetProperty { get; set; }
        public Data.BindingMode DataBindingMode { get; set; } = Data.BindingMode.Default;
        public object? DataBindingSource { get; set; }
        public string? DataBindingElementName { get; set; }
        internal (int Row, int Column, int RowSpan, int ColumnSpan)? AttachedGrid { get; private set; }
        internal void SetAttachedGrid(int row, int column, int rowSpan, int columnSpan) =>
            AttachedGrid = (row, column, rowSpan, columnSpan);
        public bool Focus()
        {
            IsFocused = true;
            GotKeyboardFocus?.Invoke(this, new Input.KeyboardFocusChangedEventArgs());
            return true;
        }
        event Input.KeyboardFocusChangedEventHandler IInputElement.LostKeyboardFocus
        {
            add => LostKeyboardFocus += value;
            remove => LostKeyboardFocus -= value;
        }
        public void AddHandler(RoutedEvent routedEvent, Delegate handler) { }
        public void RaiseEvent(RoutedEventArgs e)
        {
            if (e is not null)
                e.Source ??= this;
        }
        public void InvalidateMeasure() { }
        public void BeginAnimation(DependencyProperty dp, Media.Animation.AnimationTimeline? animation) { }
        protected virtual void OnMouseEnter(Input.MouseEventArgs e) => MouseEnter?.Invoke(this, e);
        protected virtual void OnMouseLeave(Input.MouseEventArgs e) => MouseLeave?.Invoke(this, e);
        protected virtual void OnMouseLeftButtonUp(Input.MouseButtonEventArgs e) { }
        public static readonly DependencyProperty OpacityProperty = DependencyProperty.Register(nameof(Opacity), typeof(double), typeof(UIElement), new PropertyMetadata(1.0));
    }

    public class FrameworkElement : UIElement
    {
        public DependencyObject? Parent { get; set; }
        public bool IsLoaded { get; private set; }
        public FlowDirection FlowDirection { get; set; }
        public Controls.ContextMenu? ContextMenu { get; set; }
#pragma warning disable CS0067 // WPF shim events are declared for API parity; the host does not raise all of them.
        public event Controls.ContextMenuEventHandler? ContextMenuOpening;
        public event DependencyPropertyChangedEventHandler? DataContextChanged;
        public event SizeChangedEventHandler? SizeChanged;
#pragma warning restore CS0067
        public Style? Style { get; set; }
        public object? DefaultStyleKey { get; set; }
        public Media.Transform? LayoutTransform { get; set; }
        public static readonly DependencyProperty StyleProperty = DependencyProperty.Register(nameof(Style), typeof(Style), typeof(FrameworkElement));
        public static readonly DependencyProperty DefaultStyleKeyProperty = DependencyProperty.Register(nameof(DefaultStyleKey), typeof(object), typeof(FrameworkElement));
        public static readonly DependencyProperty LayoutTransformProperty = DependencyProperty.Register(nameof(LayoutTransform), typeof(Media.Transform), typeof(FrameworkElement));
        public object? FindResource(object key) => Application.Current.Resources.TryGetValue(key, out var value) ? value : null;
        public Data.BindingExpressionBase SetBinding(DependencyProperty dp, Data.BindingBase binding) => new Data.BindingExpression(binding as Data.Binding, DataContext);
        public void SetResourceReference(DependencyProperty dp, object name) { SetValue(dp, Application.Current.Resources.TryGetValue(name, out var value) ? value : null); }
        public virtual Size MeasureOverride(Size availableSize) => availableSize;
        private object? _dataContext;
        public object? DataContext
        {
            get => _dataContext ?? (Parent as FrameworkElement)?.DataContext;
            set
            {
                if (ReferenceEquals(_dataContext, value)) return;
                var old = _dataContext;
                _dataContext = value;
                DataContextChanged?.Invoke(this, new DependencyPropertyChangedEventArgs(null, old, value));
            }
        }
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
        public string? StyleKey { get; set; }
        public Dictionary<string, object> NamedElements { get; } = new(StringComparer.Ordinal);
        public event RoutedEventHandler? Loaded;
        public event RoutedEventHandler? Unloaded;
        internal void RaiseLoaded()
        {
            IsLoaded = true;
            Loaded?.Invoke(this, new RoutedEventArgs());
        }
        internal void RaiseUnloaded()
        {
            IsLoaded = false;
            Unloaded?.Invoke(this, new RoutedEventArgs());
        }
        public object? FindName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            if (NamedElements.TryGetValue(name, out var direct))
                return direct;
            if (string.Equals(Name, name, StringComparison.Ordinal))
                return this;
            foreach (var child in EnumerateLogicalChildren())
            {
                if (child is FrameworkElement fe)
                {
                    var found = fe.FindName(name);
                    if (found is not null)
                        return found;
                }
            }
            return null;
        }
        private IEnumerable<object> EnumerateLogicalChildren()
        {
            if (this is Controls.ContentControl cc && cc.Content is not null)
                yield return cc.Content;
            if (this is Controls.Panel panel)
                foreach (var child in panel.Children)
                    yield return child;
            if (this is Controls.ItemsControl items)
                foreach (var item in items.Items)
                    yield return item;
        }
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
    public static class FontWeights
    {
        public static FontWeight Thin => new(100);
        public static FontWeight ExtraLight => new(200);
        public static FontWeight UltraLight => new(200);
        public static FontWeight Light => new(300);
        public static FontWeight Normal => new(400);
        public static FontWeight Regular => new(400);
        public static FontWeight Medium => new(500);
        public static FontWeight DemiBold => new(600);
        public static FontWeight SemiBold => new(600);
        public static FontWeight Bold => new(700);
        public static FontWeight ExtraBold => new(800);
        public static FontWeight UltraBold => new(800);
        public static FontWeight Black => new(900);
        public static FontWeight Heavy => new(900);
        public static FontWeight ExtraBlack => new(950);
        public static FontWeight UltraBlack => new(950);
    }

    public readonly struct FontWeight : IEquatable<FontWeight>
    {
        public int Weight { get; }
        public FontWeight(int weight) => Weight = weight;
        public static FontWeight Normal => new(400);
        public static FontWeight Bold => new(700);
        public static FontWeight SemiBold => new(600);
        public bool Equals(FontWeight other) => Weight == other.Weight;
        public override bool Equals(object? obj) => obj is FontWeight other && Equals(other);
        public override int GetHashCode() => Weight;
        public static bool operator ==(FontWeight a, FontWeight b) => a.Equals(b);
        public static bool operator !=(FontWeight a, FontWeight b) => !a.Equals(b);
    }

    public readonly struct FontStyle : IEquatable<FontStyle>
    {
        public static readonly FontStyle Normal = new(0);
        public static readonly FontStyle Italic = new(1);
        internal FontStyle(int value) => Value = value;
        public int Value { get; }
        public bool Equals(FontStyle other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is FontStyle other && Equals(other);
        public override int GetHashCode() => Value;
        public static bool operator ==(FontStyle a, FontStyle b) => a.Equals(b);
        public static bool operator !=(FontStyle a, FontStyle b) => !a.Equals(b);
    }

    public static class FontStyles
    {
        public static FontStyle Normal => FontStyle.Normal;
        public static FontStyle Italic => FontStyle.Italic;
        public static FontStyle Oblique => new(2);
    }

    public readonly struct FontStretch : IEquatable<FontStretch>
    {
        public int Stretch { get; }
        public FontStretch(int stretch) => Stretch = stretch;
        public static FontStretch Normal => new(5);
        public bool Equals(FontStretch other) => Stretch == other.Stretch;
        public override bool Equals(object? obj) => obj is FontStretch other && Equals(other);
        public override int GetHashCode() => Stretch;
        public static bool operator ==(FontStretch a, FontStretch b) => a.Equals(b);
        public static bool operator !=(FontStretch a, FontStretch b) => !a.Equals(b);
    }

    public static class FontStretches
    {
        public static FontStretch Condensed => new(3);
        public static FontStretch Expanded => new(7);
        public static FontStretch ExtraCondensed => new(2);
        public static FontStretch ExtraExpanded => new(8);
        public static FontStretch Medium => new(4);
        public static FontStretch Normal => new(5);
        public static FontStretch SemiCondensed => new(4);
        public static FontStretch SemiExpanded => new(6);
        public static FontStretch UltraCondensed => new(1);
        public static FontStretch UltraExpanded => new(9);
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
        public object? OriginalSource { get => Source; set => Source = value; }
        public bool Handled { get; set; }
        public RoutedEventArgs() { }
        public RoutedEventArgs(RoutedEvent routedEvent, object? source)
        {
            RoutedEvent = routedEvent;
            Source = source;
            OriginalSource = source;
        }
    }

    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);

    public enum WindowStartupLocation { Manual = 0, CenterScreen = 1, CenterOwner = 2 }
    public enum WindowState { Normal = 0, Minimized = 1, Maximized = 2 }
    public enum ResizeMode { NoResize = 0, CanMinimize = 1, CanResize = 2, CanResizeWithGrip = 3 }

    public class Window : Controls.ContentControl
    {
        private bool? _dialogResult;
        public string? Title { get; set; }
        public bool ShowInTaskbar { get; set; } = true;
        public Window? Owner { get; set; }
        public WindowStartupLocation WindowStartupLocation { get; set; }
        public WindowState WindowState
        {
            get => _windowState;
            set
            {
                if (_windowState == value) return;
                _windowState = value;
                StateChanged?.Invoke(this, EventArgs.Empty);
                OnStateChanged(EventArgs.Empty);
            }
        }
        private WindowState _windowState;
        public ResizeMode ResizeMode
        {
            get => ResizeModeCanResize ? ResizeMode.CanResize : ResizeMode.NoResize;
            set => ResizeModeCanResize = value is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        }
        public static readonly DependencyProperty WindowStateProperty = DependencyProperty.Register(nameof(WindowState), typeof(WindowState), typeof(Window));
        public event EventHandler? StateChanged;
        public bool Activate() => true;
        protected virtual void OnClosed(EventArgs e) { }
        protected virtual void OnClosing(CancelEventArgs e) { }
        protected virtual void OnSourceInitialized(EventArgs e) { }
        protected virtual void OnStateChanged(EventArgs e) { }
        public static Window? GetWindow(DependencyObject dependencyObject)
        {
            for (var current = dependencyObject; current is not null; current = (current as FrameworkElement)?.Parent)
            {
                if (current is Window window)
                    return window;
            }
            return null;
        }
        public bool Topmost { get; set; }
        public bool ResizeModeCanResize { get; set; } = true;
        public event EventHandler? Closed;
        public event EventHandler<CancelEventArgs>? Closing;
        public event EventHandler? LoadedWindow;
        public bool? DialogResult
        {
            get => _dialogResult;
            set
            {
                _dialogResult = value;
                if (value.HasValue && IsVisible && !_closing)
                    Close();
            }
        }
        public new bool IsVisible { get; private set; }
        private bool _closing;
        /// <summary>Optional host hook that shows the window in the real shell (set by LegacyUiObjectAdapter).</summary>
        public static Action<Window>? ShowHandler { get; set; }
        /// <summary>Optional host hook that shows a modal window and returns the DialogResult (true/false/null).</summary>
        public static Func<Window, Window?, bool?>? ShowDialogHandler { get; set; }
        /// <summary>Optional host hook notified before Closing is raised.</summary>
        public Action<Window>? ClosingHandler { get; set; }
        public bool Show()
        {
            if (IsVisible)
                return true;
            IsVisible = true;
            RaiseLoaded();
            LoadedWindow?.Invoke(this, EventArgs.Empty);
            var handler = ShowHandler;
            if (handler is not null)
            {
                try { handler(this); } catch { }
            }
            else
            {
                Owner?.ToString();
            }
            return true;
        }
        public bool? ShowDialog() => ShowDialog(Owner);
        public bool? ShowDialog(Window? owner)
        {
            if (owner is not null)
                Owner = owner;
            var handler = ShowDialogHandler;
            if (handler is not null)
            {
                try { return handler(this, owner); }
                finally
                {
                    if (IsVisible)
                        CloseInternal(skipClosingHandler: true);
                }
            }
            Show();
            return _dialogResult as bool?;
        }
        public void Close()
        {
            if (_closing)
                return;
            var args = new CancelEventArgs();
            try { ClosingHandler?.Invoke(this); } catch { }
            Closing?.Invoke(this, args);
            if (args.Cancel)
                return;
            CloseInternal(skipClosingHandler: true);
        }
        private void CloseInternal(bool skipClosingHandler)
        {
            if (_closing)
                return;
            _closing = true;
            try
            {
                IsVisible = false;
                OnClosed(EventArgs.Empty);
                Closed?.Invoke(this, EventArgs.Empty);
                RaiseUnloaded();
            }
            finally
            {
                _closing = false;
            }
        }
    }

    public class Application
    {
        public static Application Current { get; } = new();
        public Window? MainWindow { get; set; }
        public ResourceDictionary Resources { get; } = new();
        /// <summary>Host hook that loads classic XAML/BAML into the given component (set by LegacyUiObjectAdapter).</summary>
        public static Func<object, Uri, bool>? LoadComponentHandler { get; set; }
        public static string? LastLoadComponentError { get; set; }
        public static void LoadComponent(object component, Uri resourceLocator)
        {
            ArgumentNullException.ThrowIfNull(component);
            ArgumentNullException.ThrowIfNull(resourceLocator);
            var handler = LoadComponentHandler;
            if (handler is not null)
            {
                LastLoadComponentError = null;
                try
                {
                    if (handler(component, resourceLocator))
                        return;
                    LastLoadComponentError ??= "The classic XAML/BAML loader could not resolve or parse " + resourceLocator.OriginalString + ".";
                }
                catch (Exception ex)
                {
                    LastLoadComponentError = ex.Message;
                }
                if (component is FrameworkElement fe && !string.IsNullOrEmpty(LastLoadComponentError))
                    fe.Tag = "load-error:" + LastLoadComponentError;
                return;
            }
            if (component is FrameworkElement element)
            {
                LastLoadComponentError = "Classic XAML loading is unavailable because no host loader is registered.";
                element.Tag = "load-error:" + LastLoadComponentError;
                return;
            }
            throw new InvalidOperationException("Classic XAML loading is unavailable because no host loader is registered.");
        }
    }

    public enum MessageBoxButton { OK = 0, OKCancel = 1, YesNo = 2, YesNoCancel = 3 }
    public enum MessageBoxResult { None = 0, OK = 1, Cancel = 2, Yes = 6, No = 7 }
    public enum MessageBoxImage { None = 0, Hand = 16, Question = 32, Exclamation = 48, Asterisk = 64, Stop = 16, Error = 16, Warning = 48, Information = 64 }

    public static class MessageBox
    {
        /// <summary>Host hook (or MsgBox fallback) used by System.Windows.MessageBox compatibility calls.</summary>
        public static Func<string, string?, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult>? ShowHandler { get; set; }

        public static MessageBoxResult Show(string messageBoxText) => Show(messageBoxText, null, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        public static MessageBoxResult Show(string messageBoxText, string? caption) => Show(messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        public static MessageBoxResult Show(string messageBoxText, string? caption, MessageBoxButton button) => Show(messageBoxText, caption, button, MessageBoxImage.None, MessageBoxResult.None);
        public static MessageBoxResult Show(string messageBoxText, string? caption, MessageBoxButton button, MessageBoxImage icon) => Show(messageBoxText, caption, button, icon, MessageBoxResult.None);
        public static MessageBoxResult Show(string messageBoxText, string? caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) => Show(messageBoxText, caption, button, icon, defaultResult, Controls.MessageBoxOptions.None);
        public static MessageBoxResult Show(string messageBoxText, string? caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult, Controls.MessageBoxOptions options)
        {
            var handler = ShowHandler;
            if (handler is not null)
            {
                try { return handler(messageBoxText ?? "", caption, button, icon, defaultResult); }
                catch { }
            }
            // Fall back to the dnSpy compatibility MsgBox service via reflection so classic extensions
            // get the host dialog implementation without PresentationFramework depending on contracts.
            try
            {
                var msgBoxType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("dnSpy.Contracts.App.MsgBox", throwOnError: false))
                    .FirstOrDefault(t => t is not null);
                var instanceProp = msgBoxType?.GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                var availableProp = msgBoxType?.GetProperty("IsAvailable", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (instanceProp is not null && availableProp?.GetValue(null) is true)
                {
                    var service = instanceProp.GetValue(null);
                    var show = service?.GetType().GetMethod("Show", new[] { typeof(string), msgBoxType!.Assembly.GetType("dnSpy.Contracts.App.MsgBoxButton")!, typeof(Window) });
                    if (show is not null)
                    {
                        var contractsButtonType = show.GetParameters()[1].ParameterType;
                        var flagNames = new List<string>();
                        if (button == MessageBoxButton.OK || button == MessageBoxButton.OKCancel) flagNames.Add("OK");
                        if (button == MessageBoxButton.YesNo || button == MessageBoxButton.YesNoCancel) { flagNames.Add("Yes"); flagNames.Add("No"); }
                        if (button == MessageBoxButton.OKCancel || button == MessageBoxButton.YesNoCancel) flagNames.Add("Cancel");
                        if (flagNames.Count == 0) flagNames.Add("OK");
                        var contractButtons = Enum.Parse(contractsButtonType, string.Join(", ", flagNames.Distinct()));
                        var chosen = show.Invoke(service, new object?[] { messageBoxText ?? "", contractButtons, null });
                        var chosenText = chosen?.ToString() ?? "OK";
                        if (chosenText.Contains("Yes", StringComparison.Ordinal)) return MessageBoxResult.Yes;
                        if (chosenText.Contains("No", StringComparison.Ordinal)) return MessageBoxResult.No;
                        if (chosenText.Contains("Cancel", StringComparison.Ordinal)) return MessageBoxResult.Cancel;
                        return MessageBoxResult.OK;
                    }
                }
            }
            catch { }
            if (defaultResult != MessageBoxResult.None)
                return defaultResult;
            return button == MessageBoxButton.YesNo ? MessageBoxResult.Yes : MessageBoxResult.OK;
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
    public class Brush : Freezable
    {
        public Color? Color { get; set; }
        public double Opacity { get; set; } = 1;
        public Transform? Transform { get; set; }
    }
    public class SolidColorBrush : Brush
    {
        public SolidColorBrush() { }
        public SolidColorBrush(Color color) => Color = color;
    }
    public class FontFamily
    {
        public string Source { get; set; } = "";
        public string Name => Source;
        public LanguageSpecificStringDictionary FamilyNames { get; } = new();
        public FontFamily() { }
        public FontFamily(string familyName) => Source = familyName ?? "";
        public ICollection<Typeface> GetTypefaces() => new List<Typeface>();
        public override string ToString() => Source;
    }

    public class Matrix
    {
        public double M11 { get; set; } = 1;
        public double M12 { get; set; }
        public double M21 { get; set; }
        public double M22 { get; set; } = 1;
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public Matrix() { }
        public Matrix(double m11, double m12, double m21, double m22, double offsetX, double offsetY)
        {
            M11 = m11; M12 = m12; M21 = m21; M22 = m22; OffsetX = offsetX; OffsetY = offsetY;
        }
        public static Matrix Identity => new();
    }

    public class Transform : Freezable
    {
        public static Transform Identity { get; } = new();
    }
    public class ScaleTransform : Transform
    {
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public ScaleTransform() { }
        public ScaleTransform(double scaleX, double scaleY) { ScaleX = scaleX; ScaleY = scaleY; }
    }
    public class Geometry : Freezable { }
    public class DrawingContext { }
    public class HitTestResult { public object? VisualHit { get; set; } }
    public class ImageSource : Freezable { }
    public class TextEffectCollection : System.Collections.ObjectModel.Collection<object> { }
    public class LanguageSpecificStringDictionary : Dictionary<Markup.XmlLanguage, string> { }
    public enum Stretch { None = 0, Fill = 1, Uniform = 2, UniformToFill = 3 }
    public enum TextFormattingMode { Ideal = 0, Display = 1 }
    public static class TextOptions
    {
        public static readonly DependencyProperty TextFormattingModeProperty = DependencyProperty.RegisterAttached("TextFormattingMode", typeof(TextFormattingMode), typeof(TextOptions));
        public static TextFormattingMode GetTextFormattingMode(DependencyObject element) => (TextFormattingMode)(element?.GetValue(TextFormattingModeProperty) ?? TextFormattingMode.Ideal);
        public static void SetTextFormattingMode(DependencyObject element, TextFormattingMode mode) => element?.SetValue(TextFormattingModeProperty, mode);
    }
    public class Visual : DependencyObject
    {
        public Point PointFromScreen(Point point) => point;
        public Point PointToScreen(Point point) => point;
    }
    public class Typeface
    {
        public FontFamily FontFamily { get; }
        public FontStyle Style { get; }
        public FontWeight Weight { get; }
        public FontStretch Stretch { get; }
        public Typeface() : this(new FontFamily(), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal) { }
        public Typeface(FontFamily fontFamily, FontStyle style, FontWeight weight, FontStretch stretch, FontFamily? fallback = null)
        {
            FontFamily = fontFamily;
            Style = style;
            Weight = weight;
            Stretch = stretch;
        }
        public bool TryGetGlyphTypeface(out GlyphTypeface glyphTypeface)
        {
            glyphTypeface = new GlyphTypeface();
            return false;
        }
    }
    public class GlyphTypeface
    {
        public IDictionary<ushort, double> AdvanceHeights { get; } = new Dictionary<ushort, double>();
        public IDictionary<ushort, double> AdvanceWidths { get; } = new Dictionary<ushort, double>();
        public IDictionary<int, ushort> CharacterToGlyphMap { get; } = new Dictionary<int, ushort>();
        public bool Symbol { get; set; }
    }
    public static class Fonts
    {
        public static ICollection<FontFamily> SystemFontFamilies { get; } = new List<FontFamily> { new("Segoe UI"), new("Arial") };
    }
    public class CompositionTarget : DependencyObject
    {
        public static Matrix TransformToDevice => new();
    }
    public class TextEffect : Freezable { }
    public static class Brushes
    {
        public static SolidColorBrush Transparent => new SolidColorBrush(Colors.Transparent);
        public static SolidColorBrush Black => new SolidColorBrush(Colors.Black);
        public static SolidColorBrush White => new SolidColorBrush(Colors.White);
        public static SolidColorBrush Gray => new SolidColorBrush(Colors.Gray);
        public static SolidColorBrush DarkGray => new SolidColorBrush(Colors.DarkGray);
        public static SolidColorBrush LightGray => new SolidColorBrush(Colors.LightGray);
        public static SolidColorBrush LightGreen => new SolidColorBrush(Colors.LightGreen);
        public static SolidColorBrush Red => new SolidColorBrush(Colors.Red);
        public static SolidColorBrush Green => new SolidColorBrush(Colors.Green);
        public static SolidColorBrush Blue => new SolidColorBrush(Colors.Blue);
        public static SolidColorBrush Yellow => new SolidColorBrush(Colors.Yellow);
        public static SolidColorBrush Orange => new SolidColorBrush(Colors.Orange);
        public static SolidColorBrush Purple => new SolidColorBrush(Colors.Purple);
        public static SolidColorBrush Cyan => new SolidColorBrush(Colors.Cyan);
        public static SolidColorBrush Magenta => new SolidColorBrush(Colors.Magenta);
        public static SolidColorBrush DarkBlue => new SolidColorBrush(Colors.DarkBlue);
        public static SolidColorBrush DarkGreen => new SolidColorBrush(Colors.DarkGreen);
        public static SolidColorBrush DarkRed => new SolidColorBrush(Colors.DarkRed);
        public static SolidColorBrush WhiteSmoke => new SolidColorBrush(Colors.WhiteSmoke);
    }
    public static class Colors
    {
        public static Color Transparent => new(0, 255, 255, 255);
        public static Color Black => new(255, 0, 0, 0);
        public static Color White => new(255, 255, 255, 255);
        public static Color Gray => new(255, 128, 128, 128);
        public static Color DarkGray => new(255, 169, 169, 169);
        public static Color LightGray => new(255, 211, 211, 211);
        public static Color LightGreen => new(255, 144, 238, 144);
        public static Color Red => new(255, 255, 0, 0);
        public static Color Green => new(255, 0, 128, 0);
        public static Color Blue => new(255, 0, 0, 255);
        public static Color Yellow => new(255, 255, 255, 0);
        public static Color Orange => new(255, 255, 165, 0);
        public static Color Purple => new(255, 128, 0, 128);
        public static Color Cyan => new(255, 0, 255, 255);
        public static Color Magenta => new(255, 255, 0, 255);
        public static Color DarkBlue => new(255, 0, 0, 139);
        public static Color DarkGreen => new(255, 0, 100, 0);
        public static Color DarkRed => new(255, 139, 0, 0);
        public static Color WhiteSmoke => new(255, 245, 245, 245);
    }
}

namespace System.Windows.Data
{
    public enum BindingMode { Default = 0, OneWay = 1, OneTime = 2, OneWayToSource = 3, TwoWay = 4 }

    public interface IValueConverter
    {
        object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture);
        object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture);
    }

    public interface IMultiValueConverter
    {
        object? Convert(object?[] values, Type targetType, object? parameter, System.Globalization.CultureInfo culture);
        object?[] ConvertBack(object? value, Type[] targetTypes, object? parameter, System.Globalization.CultureInfo culture);
    }

    public class BindingBase
    {
        public BindingMode Mode { get; set; } = BindingMode.Default;
        public string? StringFormat { get; set; }
        public object? FallbackValue { get; set; }
        public object? TargetNullValue { get; set; }
        public System.Windows.Data.UpdateSourceTrigger UpdateSourceTrigger { get; set; }
        public bool NotifyOnValidationError { get; set; }
        public bool ValidatesOnDataErrors { get; set; }
        public bool ValidatesOnExceptions { get; set; }
        public object? Converter { get; set; }
        public object? ConverterParameter { get; set; }
        public System.Globalization.CultureInfo? ConverterCulture { get; set; }
    }

    public enum UpdateSourceTrigger { Default = 0, PropertyChanged = 1, LostFocus = 2, Explicit = 3 }

    public class Binding : BindingBase
    {
        public static readonly object DoNothing = new();
        public System.Windows.PropertyPath? Path { get; set; }
        public object? Source { get; set; }
        public string? ElementName { get; set; }
        public string? XPath { get; set; }
        public System.Windows.Markup.RelativeSource? RelativeSource { get; set; }
        public Binding() { }
        public Binding(string path) => Path = new PropertyPath(path);
        public Binding(PropertyPath path) => Path = path;
    }

    public class BindingExpressionBase { }

    public class BindingExpression : BindingExpressionBase
    {
        public Binding? ParentBinding { get; }
        public object? DataItem { get; }
        public BindingExpression(Binding? binding, object? dataItem) { ParentBinding = binding; DataItem = dataItem; }
        public void UpdateSource() { }
        public void UpdateTarget() { }
    }

    public class CollectionView : System.ComponentModel.ICollectionView
    {
        private System.Collections.IList _items = new List<object>();
        public CollectionView() { }
        public CollectionView(System.Collections.IList list) => _items = list;
        public System.Globalization.CultureInfo Culture { get; set; } = System.Globalization.CultureInfo.CurrentCulture;
        public System.Collections.IEnumerable SourceCollection => _items;
        public int Count => _items.Count;
        public object? CurrentItem { get; set; }
        public int CurrentPosition { get; set; }
        public bool IsCurrentAfterLast => false;
        public bool IsCurrentBeforeFirst => false;
        public bool IsEmpty => _items.Count == 0;
        public Predicate<object>? Filter { get; set; }
        public System.ComponentModel.SortDescriptionCollection SortDescriptions { get; } = new();
        public bool CanGroup => false;
        public bool CanFilter => true;
        public bool CanSort => true;
        public System.Collections.ObjectModel.ObservableCollection<System.ComponentModel.GroupDescription> GroupDescriptions { get; } = new();
        public System.Collections.ObjectModel.ReadOnlyObservableCollection<object>? Groups => null;
#pragma warning disable CS0067 // WPF shim events are declared for API parity; the host does not raise all of them.
        public event System.ComponentModel.CurrentChangedEventHandler? CurrentChanged;
        public event System.ComponentModel.CurrentChangingEventHandler? CurrentChanging;
        public event System.Collections.Specialized.NotifyCollectionChangedEventHandler? CollectionChanged;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067
        public bool Contains(object item) => _items.Contains(item);
        public virtual void Refresh() { }
        public IDisposable DeferRefresh() => new NoOpDisposable();
        public bool MoveCurrentTo(object item) { CurrentItem = item; return true; }
        public bool MoveCurrentToFirst() => true;
        public bool MoveCurrentToLast() => true;
        public bool MoveCurrentToNext() => true;
        public bool MoveCurrentToPrevious() => true;
        public bool MoveCurrentToPosition(int position) { CurrentPosition = position; return true; }
        public System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();
        private sealed class NoOpDisposable : IDisposable { public void Dispose() { } }
    }

    public class ListCollectionView : CollectionView
    {
        public ListCollectionView() { }
        public ListCollectionView(System.Collections.IList list) : base(list) { }
        public System.Collections.IComparer? CustomSort { get; set; }
        public bool IsGrouping => false;
    }

    public class CollectionViewSource : DependencyObject
    {
        public System.ComponentModel.ICollectionView? View { get; set; }
        public object? Source { get; set; }
        public static System.ComponentModel.ICollectionView GetDefaultView(object source) => new CollectionView(source as System.Collections.IList ?? new List<object>());
    }
}

namespace System.Windows.Markup
{
    /// <summary>Classic WPF generated-code interface implemented by compiled XAML classes.</summary>
    public interface IComponentConnector
    {
        void Connect(int connectionId, object target);
    }

    public interface IStyleConnector
    {
        void Connect(int connectionId, object target);
    }

    public abstract class InternalTypeHelper
    {
        protected InternalTypeHelper() { }
        protected abstract object? CreateInstance(Type type, System.Globalization.CultureInfo culture);
        protected abstract object? GetPropertyValue(System.Reflection.PropertyInfo propertyInfo, object target, System.Globalization.CultureInfo culture);
        protected abstract void SetPropertyValue(System.Reflection.PropertyInfo propertyInfo, object target, object? value, System.Globalization.CultureInfo culture);
        protected abstract Delegate? CreateDelegate(Type delegateType, object target, string handler);
        protected abstract void AddEventHandler(System.Reflection.EventInfo eventInfo, object target, Delegate handler);
    }

    public class RelativeSource
    {
        public object? AncestorType { get; set; }
        public int AncestorLevel { get; set; } = 1;
        public object? Mode { get; set; }
        public RelativeSource() { }
        public RelativeSource(object? mode) => Mode = mode;
        public RelativeSource(object? mode, object? ancestorType) { Mode = mode; AncestorType = ancestorType; }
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
        public bool CanExecute(object? parameter, IInputElement? target)
        {
            var args = new CanExecuteRoutedEventArgs { Command = this, Parameter = parameter, CanExecute = true };
            CanExecuteHandler?.Invoke(target ?? (object)this, args);
            return args.CanExecute;
        }
        public void Execute(object? parameter)
        {
            var args = new ExecutedRoutedEventArgs { Command = this, Parameter = parameter };
            Executed?.Invoke(this, args);
        }
        public void Execute(object? parameter, IInputElement? target)
        {
            var args = new ExecutedRoutedEventArgs { Command = this, Parameter = parameter };
            Executed?.Invoke(target ?? (object)this, args);
        }
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class InputGestureCollection : Collection<InputGesture>
    {
        public InputGestureCollection() { }
        public InputGestureCollection(System.Collections.IList list)
        {
            if (list is not null)
                foreach (var item in list)
                    if (item is InputGesture gesture)
                        Add(gesture);
        }
        public new int Add(InputGesture item)
        {
            base.Add(item);
            return Count - 1;
        }
    }

    public class RoutedUICommand : RoutedCommand
    {
        public string? Text { get; set; }
        public RoutedUICommand() { }
        public RoutedUICommand(string text, string name, Type ownerType) : base(name, ownerType) { Text = text; }
        public RoutedUICommand(string text, string name, Type ownerType, InputGestureCollection inputGestures) : this(text, name, ownerType)
        {
            if (inputGestures is not null)
                foreach (var gesture in inputGestures)
                    InputGestures.Add(gesture);
        }
    }

    public static class ApplicationCommands
    {
        public static RoutedUICommand Cut { get; } = new("Cut", "Cut", typeof(ApplicationCommands));
        public static RoutedUICommand Copy { get; } = new("Copy", "Copy", typeof(ApplicationCommands));
        public static RoutedUICommand Paste { get; } = new("Paste", "Paste", typeof(ApplicationCommands));
        public static RoutedUICommand Delete { get; } = new("Delete", "Delete", typeof(ApplicationCommands));
        public static RoutedUICommand Undo { get; } = new("Undo", "Undo", typeof(ApplicationCommands));
        public static RoutedUICommand Redo { get; } = new("Redo", "Redo", typeof(ApplicationCommands));
        public static RoutedUICommand SelectAll { get; } = new("Select All", "SelectAll", typeof(ApplicationCommands));
        public static RoutedUICommand Find { get; } = new("Find", "Find", typeof(ApplicationCommands));
        public static RoutedUICommand Replace { get; } = new("Replace", "Replace", typeof(ApplicationCommands));
        public static RoutedUICommand Open { get; } = new("Open", "Open", typeof(ApplicationCommands));
        public static RoutedUICommand Save { get; } = new("Save", "Save", typeof(ApplicationCommands));
        public static RoutedUICommand Close { get; } = new("Close", "Close", typeof(ApplicationCommands));
        public static RoutedUICommand Print { get; } = new("Print", "Print", typeof(ApplicationCommands));
        public static RoutedUICommand Help { get; } = new("Help", "Help", typeof(ApplicationCommands));
    }

    public static class Keyboard
    {
        public static ModifierKeys Modifiers { get; set; } = ModifierKeys.None;
        public static IInputElement? FocusedElement { get; set; }
        public static bool IsKeyDown(Key key) => false;
        public static bool IsKeyUp(Key key) => true;
    }
}

namespace System.Windows.Controls
{
    public enum Orientation { Horizontal, Vertical }
    public enum SelectionMode { Single = 0, Multiple = 1, Extended = 2 }
    public enum VirtualizationMode { Standard, Recycling }
    [Flags]
    public enum MessageBoxOptions { None = 0, ServiceNotification = 0x00200000, DefaultDesktopOnly = 0x00020000, RtlReading = 0x00001000, RightAlign = 0x00008000 }

    public class Control : FrameworkElement
    {
        public double FontSize { get; set; } = 12;
        public Media.FontFamily FontFamily { get; set; } = new();
        public Media.Brush? Foreground { get; set; }
        public Media.Brush? Background { get; set; }
        public Thickness Padding { get; set; }
        public Thickness BorderThickness { get; set; }
        public Media.Brush? BorderBrush { get; set; }
        public FontWeight FontWeight { get; set; }
        public FontStyle FontStyle { get; set; }
        public bool IsTabStop { get; set; } = true;
        public int TabIndex { get; set; }
        public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(nameof(BorderBrush), typeof(Media.Brush), typeof(Control));
        public event Input.MouseButtonEventHandler? MouseDoubleClick;
        protected virtual void OnMouseDoubleClick(Input.MouseButtonEventArgs e) => MouseDoubleClick?.Invoke(this, e);
    }

    public class ContentControl : Control
    {
        public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(nameof(Content), typeof(object), typeof(ContentControl));
        private object? _content;
        public object? Content
        {
            get => _content;
            set
            {
                if (ReferenceEquals(_content, value))
                    return;
                if (_content is FrameworkElement oldParent && ReferenceEquals(oldParent.Parent, this))
                    oldParent.Parent = null;
                _content = value;
                if (value is FrameworkElement child)
                    child.Parent = this;
            }
        }
    }

    public class UserControl : ContentControl { }

    public class TextBlock : Control
    {
        private readonly Documents.InlineCollection _inlines = new();
        public string? Text
        {
            get => _text;
            set
            {
                _text = value;
                _inlines.Clear();
                if (!string.IsNullOrEmpty(value))
                    _inlines.Add(new Documents.Run(value));
            }
        }
        private string? _text;
        public TextWrapping TextWrapping { get; set; }
        public TextTrimming TextTrimming { get; set; }
        public TextAlignment TextAlignment { get; set; }
        public Documents.InlineCollection Inlines => _inlines;
        public TextDecorationCollection? TextDecorations { get; set; }
        public Media.TextEffectCollection? TextEffects { get; set; }
        public new Media.Brush? Background { get => base.Background; set => base.Background = value; }
        public new Media.FontFamily FontFamily { get => base.FontFamily; set => base.FontFamily = value; }
        public new double FontSize { get => base.FontSize; set => base.FontSize = value; }
        public new FontStyle FontStyle { get => base.FontStyle; set => base.FontStyle = value; }
        public new FontWeight FontWeight { get => base.FontWeight; set => base.FontWeight = value; }
        public new Media.Brush? Foreground { get => base.Foreground; set => base.Foreground = value; }
        public static readonly DependencyProperty TextTrimmingProperty = DependencyProperty.Register(nameof(TextTrimming), typeof(TextTrimming), typeof(TextBlock));
        public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(nameof(TextWrapping), typeof(TextWrapping), typeof(TextBlock));
        public override string ToString() => Text ?? "";
    }

    public class Label : ContentControl { }

    public enum ScrollBarVisibility { Disabled = 0, Auto = 1, Hidden = 2, Visible = 3 }

    public class TextBox : Primitives.TextBoxBase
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
                TextChanged?.Invoke(this, new TextChangedEventArgs());
            }
        }
        public int MaxLength { get; set; }
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(TextBox));
        public event TextChangedEventHandler? TextChanged;
    }
    public delegate void TextChangedEventHandler(object sender, TextChangedEventArgs e);
    public class TextChangedEventArgs : RoutedEventArgs { }
    public delegate void SelectionChangedEventHandler(object sender, SelectionChangedEventArgs e);
    public class SelectionChangedEventArgs : RoutedEventArgs
    {
        public System.Collections.IList AddedItems { get; }
        public System.Collections.IList RemovedItems { get; }
        public SelectionChangedEventArgs() { AddedItems = new List<object>(); RemovedItems = new List<object>(); }
        public SelectionChangedEventArgs(object source, System.Collections.IList removedItems, System.Collections.IList addedItems) : this()
        {
            Source = source;
            RemovedItems = removedItems;
            AddedItems = addedItems;
        }
    }

    public class Button : Primitives.ButtonBase
    {
        public bool IsDefault { get; set; }
        public bool IsCancel { get; set; }
        protected override void OnClick() => base.OnClick();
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
        public object? ItemsSource { get; set; }
        public DataTemplate? ItemTemplate { get; set; }
        public ItemContainerGenerator ItemContainerGenerator { get; } = new();
        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(object), typeof(ItemsControl));
        public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(nameof(ItemTemplate), typeof(DataTemplate), typeof(ItemsControl));
    }

    public class ItemCollection : ObservableCollection<object>
    {
        public new int Add(object newItem)
        {
            base.Add(newItem);
            return base.Count - 1;
        }
    }

    public class ContentPresenter : ContentControl { public ContentPresenter() { } }

    public class ComboBox : Primitives.Selector
    {
        public bool IsEditable { get; set; }
    }

    public class HeaderedContentControl : ContentControl { public object? Header { get; set; } }
    public class HeaderedItemsControl : ItemsControl { public object? Header { get; set; } }
    public class GroupBox : HeaderedContentControl { }
    public class Expander : HeaderedContentControl { public bool IsExpanded { get; set; } }
    public class Viewbox : ContentControl { public double Stretch { get; set; } }
    public class TabItem : HeaderedContentControl { public bool IsSelected { get; set; } }
    public class TabControl : Primitives.Selector { }
    public class Menu : ItemsControl { }
    public class MenuItem : HeaderedItemsControl
    {
        public string? InputGestureText { get; set; }
        public bool IsCheckable { get; set; }
        public bool IsChecked { get; set; }
        public object? Icon { get; set; }
        public ICommand? Command { get; set; }
        public object? CommandParameter { get; set; }
        public event RoutedEventHandler? Click;
        public void RaiseClick() => Click?.Invoke(this, new RoutedEventArgs());
    }
    public class StatusBar : ItemsControl { }
    public class StatusBarItem : ContentControl { }
    public class ContextMenu : ItemsControl
    {
        public bool IsOpen { get; set; }
        public Primitives.PlacementMode Placement { get; set; }
        public UIElement? PlacementTarget { get; set; }
    }
    public class ToolTip : ContentControl { }
    public class Decorator : FrameworkElement
    {
        private UIElement? _child;
        public UIElement? Child
        {
            get => _child;
            set
            {
                if (ReferenceEquals(_child, value)) return;
                if (_child is FrameworkElement oldFe && ReferenceEquals(oldFe.Parent, this))
                    oldFe.Parent = null;
                _child = value;
                if (value is FrameworkElement fe)
                    fe.Parent = this;
            }
        }
    }
    public class ControlTemplate : FrameworkElement { }
    public class ViewBase : DependencyObject { }
    public class GridView : ViewBase
    {
        public GridViewColumnCollection Columns { get; } = new();
    }
    public class GridViewColumn : DependencyObject
    {
        public object? Header { get; set; }
        public double Width { get; set; } = double.NaN;
        public DataTemplate? CellTemplate { get; set; }
    }
    public class GridViewColumnCollection : ObservableCollection<GridViewColumn> { }
    public class GridViewColumnHeader : Primitives.ButtonBase
    {
        public GridViewColumn? Column { get; set; }
        public object? Role { get; set; }
    }
    public class ListView : ListBox
    {
        public ViewBase? View { get; set; }
    }
    public class ListViewItem : ListBoxItem { }
    public class ItemContainerGenerator
    {
#pragma warning disable CS0067 // WPF shim event is declared for API parity; the host does not raise it.
        public event Primitives.ItemsChangedEventHandler? ItemsChanged;
#pragma warning restore CS0067
        public DependencyObject? ContainerFromItem(object item) => null;
        public DependencyObject? ContainerFromIndex(int index) => null;
        public int IndexFromContainer(DependencyObject container) => -1;
        public object? ItemFromContainer(DependencyObject container) => null;
    }
    public class ContextMenuEventArgs : RoutedEventArgs
    {
        public object? TargetElement { get; set; }
        public ContextMenuEventArgs() { }
        public ContextMenuEventArgs(object source, bool opening, object? targetElement = null)
        {
            Source = source;
            TargetElement = targetElement;
        }
    }
    public delegate void ContextMenuEventHandler(object sender, ContextMenuEventArgs e);

    public static class Validation
    {
        public static readonly DependencyProperty ErrorTemplateProperty = DependencyProperty.RegisterAttached("ErrorTemplate", typeof(ControlTemplate), typeof(Validation));
        public static void SetErrorTemplate(DependencyObject element, ControlTemplate? value) => element?.SetValue(ErrorTemplateProperty, value);
        public static ControlTemplate? GetErrorTemplate(DependencyObject element) => (ControlTemplate?)element?.GetValue(ErrorTemplateProperty);
    }

    public enum StretchDirection { UpOnly = 0, DownOnly = 1, Both = 2 }
    public class Canvas : Panel
    {
        public static double GetLeft(UIElement element) => element is null ? 0 : (element.Tag is CanvasPosition p ? p.Left : 0);
        public static void SetLeft(UIElement element, double value) { if (element is null) return; var p = element.Tag as CanvasPosition ?? new CanvasPosition(); p.Left = value; element.Tag = p; }
        public static double GetTop(UIElement element) => element is null ? 0 : (element.Tag is CanvasPosition p ? p.Top : 0);
        public static void SetTop(UIElement element, double value) { if (element is null) return; var p = element.Tag as CanvasPosition ?? new CanvasPosition(); p.Top = value; element.Tag = p; }
        private sealed class CanvasPosition { public double Left; public double Top; }
    }
    public class ComboBoxItem : ContentControl { public bool IsSelected { get; set; } }
    public class ListBoxItem : ContentControl { public bool IsSelected { get; set; } }
    public class ListBox : Primitives.Selector
    {
        private readonly System.Collections.ArrayList _selectedItems = new();
        public SelectionMode SelectionMode { get; set; } = SelectionMode.Single;
        public System.Collections.IList SelectedItems => _selectedItems;
        public void ScrollIntoView(object item) { }
        public void UnselectAll() => _selectedItems.Clear();
        public void SelectAll() { _selectedItems.Clear(); foreach (var item in Items) _selectedItems.Add(item); }
    }

    public class Panel : FrameworkElement
    {
        public UIElementCollection Children { get; }
        public Panel() => Children = new UIElementCollection(this);
    }

    public class UIElementCollection : ObservableCollection<UIElement>
    {
        private readonly Panel? _owner;
        public UIElementCollection() { }
        public UIElementCollection(Panel owner) => _owner = owner;
        public void Add(object? element)
        {
            if (element is UIElement ui)
                AddOwned(ui);
            else if (element is string text)
                AddOwned(new TextBlock { Text = text });
        }
        public new int Add(UIElement item)
        {
            AddOwned(item);
            return Count - 1;
        }
        public void AddRange(IEnumerable<UIElement> elements)
        {
            foreach (var element in elements)
                AddOwned(element);
        }
        public void Insert(int index, object? element)
        {
            if (element is UIElement ui)
            {
                SetOwner(ui, _owner);
                base.Insert(index, ui);
            }
        }
        private static void SetOwner(UIElement element, Panel? owner)
        {
            if (element is FrameworkElement fe)
                fe.Parent = owner;
        }
        private void AddOwned(UIElement ui)
        {
            SetOwner(ui, _owner);
            base.Add(ui);
        }

        protected override void InsertItem(int index, UIElement item)
        {
            if (item is not null)
                SetOwner(item, _owner);
            base.InsertItem(index, item!);
        }
        protected override void SetItem(int index, UIElement item)
        {
            if (item is not null)
                SetOwner(item, _owner);
            base.SetItem(index, item!);
        }
        protected override void RemoveItem(int index)
        {
            var old = this[index];
            base.RemoveItem(index);
            if (old is FrameworkElement oldFe && ReferenceEquals(oldFe.Parent, _owner))
                oldFe.Parent = null;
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
        private readonly Dictionary<UIElement, (int Row, int Column, int RowSpan, int ColumnSpan)> _positions = new();
        public static int GetRow(UIElement element) => GetPosition(element).Row;
        public static void SetRow(UIElement element, int value)
        {
            if (element is null) return;
            var pos = GetPosition(element);
            element.SetAttachedGrid(value, pos.Column, pos.RowSpan, pos.ColumnSpan);
        }
        public static int GetColumn(UIElement element) => GetPosition(element).Column;
        public static void SetColumn(UIElement element, int value)
        {
            if (element is null) return;
            var pos = GetPosition(element);
            element.SetAttachedGrid(pos.Row, value, pos.RowSpan, pos.ColumnSpan);
        }
        public static int GetRowSpan(UIElement element) => GetPosition(element).RowSpan;
        public static void SetRowSpan(UIElement element, int value)
        {
            if (element is null) return;
            var pos = GetPosition(element);
            element.SetAttachedGrid(pos.Row, pos.Column, value, pos.ColumnSpan);
        }
        public static int GetColumnSpan(UIElement element) => GetPosition(element).ColumnSpan;
        public static void SetColumnSpan(UIElement element, int value)
        {
            if (element is null) return;
            var pos = GetPosition(element);
            element.SetAttachedGrid(pos.Row, pos.Column, pos.RowSpan, value);
        }
        private static (int Row, int Column, int RowSpan, int ColumnSpan) GetPosition(UIElement? element)
        {
            if (element is null) return (0, 0, 1, 1);
            if (element.AttachedGrid is { } attached) return attached;
            foreach (var grid in AllGrids)
                if (grid._positions.TryGetValue(element, out var pos)) return pos;
            return (0, 0, 1, 1);
        }
        internal static readonly List<Grid> AllGrids = new();
        public Grid() => AllGrids.Add(this);
    }

    public sealed class ColumnDefinitionCollection : ObservableCollection<ColumnDefinition>
    {
        public new void Add(ColumnDefinition item) => base.Add(item);
    }
    public sealed class RowDefinitionCollection : ObservableCollection<RowDefinition>
    {
        public new void Add(RowDefinition item) => base.Add(item);
    }
    public class ColumnDefinition { public GridLength Width { get; set; } = new(1, GridUnitType.Star); }
    public class RowDefinition { public GridLength Height { get; set; } = new(1, GridUnitType.Star); }

    public class DockPanel : Panel { }
    public class Border : ContentControl
    {
        public new Thickness BorderThickness { get; set; }
        public new Media.Brush? BorderBrush { get; set; }
        public new Thickness Padding { get; set; }
        public double CornerRadius { get; set; }
        public static new readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(nameof(BorderBrush), typeof(Media.Brush), typeof(Border));
        public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(nameof(Padding), typeof(Thickness), typeof(Border));
    }
    public class ScrollViewer : ContentControl
    {
        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
        public bool CanContentScroll { get; set; }
        public ScrollBarVisibility HorizontalScrollBarVisibility { get; set; } = ScrollBarVisibility.Auto;
        public ScrollBarVisibility VerticalScrollBarVisibility { get; set; } = ScrollBarVisibility.Auto;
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
        public bool IsIndeterminate { get; set; }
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
    public class TreeViewItem : HeaderedItemsControl { public bool IsExpanded { get; set; } public bool IsSelected { get; set; } }
}

namespace System.Windows
{
    public class PropertyPath
    {
        public string Path { get; set; } = "";
        public PropertyPath() { }
        public PropertyPath(string? path) => Path = path ?? "";
        public PropertyPath(object? source) => Path = source?.ToString() ?? "";
        public PropertyPath(string? path, params object?[] pathParameters) => Path = path ?? "";
        public override string ToString() => Path;
        public static implicit operator PropertyPath(string path) => new(path);
        public static implicit operator string(PropertyPath path) => path.Path;
    }
    public class Style : DependencyObject
    {
        public object? TargetType { get; set; }
        public SetterBaseCollection Setters { get; } = new();
        public object? BasedOn { get; set; }
    }
    public class SetterBase : DependencyObject { }
    public class SetterBaseCollection : ObservableCollection<SetterBase> { }
    public class Setter : SetterBase
    {
        public DependencyProperty? Property { get; set; }
        public object? Value { get; set; }
    }
    public class ResourceDictionary : Dictionary<object, object>
    {
        public new object this[object key]
        {
            get => TryGetValue(key, out var value) ? value : null!;
            set => base[key] = value;
        }
        public new void Add(object key, object value) => base[key] = value;
        public void Add(string key, object value) => base[key] = value;
        public Collection<ResourceDictionary> MergedDictionaries { get; } = new();
    }
    public class DataTemplate : DependencyObject { public object? Content { get; set; } }
}

namespace System.Windows.Controls.Primitives
{
    public class ButtonBase : System.Windows.Controls.ContentControl
    {
        public static readonly System.Windows.RoutedEvent ClickEvent = new("Click");
        public static readonly System.Windows.DependencyProperty CommandProperty = System.Windows.DependencyProperty.Register(nameof(Command), typeof(System.Windows.Input.ICommand), typeof(ButtonBase));
        public event System.Windows.RoutedEventHandler? Click;
        public System.Windows.Input.ICommand? Command { get; set; }
        public object? CommandParameter { get; set; }
        public void RaiseClick() => OnClick();
        protected virtual void OnClick()
        {
            Click?.Invoke(this, new System.Windows.RoutedEventArgs());
            if (Command is not null && Command.CanExecute(CommandParameter))
                Command.Execute(CommandParameter);
        }
        public virtual void PerformClick() => RaiseClick();
    }

    public class TextBoxBase : System.Windows.Controls.Control
    {
        public bool IsReadOnly { get; set; }
        public bool AcceptsReturn { get; set; }
        public bool AcceptsTab { get; set; }
        public System.Windows.TextWrapping TextWrapping { get; set; }
        public System.Windows.Controls.ScrollBarVisibility HorizontalScrollBarVisibility { get; set; }
        public System.Windows.Controls.ScrollBarVisibility VerticalScrollBarVisibility { get; set; }
        public void SelectAll() { }
        public void Copy() { }
        public void Cut() { }
        public void Paste() { }
        public void Undo() { }
        public void Redo() { }
        public int CaretIndex { get; set; }
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }
        public void Select(int start, int length) { SelectionStart = start; SelectionLength = length; }
    }

    public class Selector : System.Windows.Controls.ItemsControl
    {
        private int _selectedIndex = -1;
        private object? _selectedItem;
        public static readonly System.Windows.DependencyProperty SelectedIndexProperty = System.Windows.DependencyProperty.Register(nameof(SelectedIndex), typeof(int), typeof(Selector));
        public static readonly System.Windows.DependencyProperty SelectedItemProperty = System.Windows.DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(Selector));
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_selectedIndex == value) return;
                _selectedIndex = value;
                _selectedItem = value >= 0 && value < Items.Count ? Items[value] : null;
                SelectionChanged?.Invoke(this, new System.Windows.Controls.SelectionChangedEventArgs(this, new System.Collections.Generic.List<object>(), new System.Collections.Generic.List<object>()));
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
                SelectionChanged?.Invoke(this, new System.Windows.Controls.SelectionChangedEventArgs(this, new System.Collections.Generic.List<object>(), new System.Collections.Generic.List<object>()));
            }
        }
        public event System.Windows.Controls.SelectionChangedEventHandler? SelectionChanged;
    }
}

namespace System.Windows
{
    public class TextDecorationCollection : System.Collections.ObjectModel.Collection<object> { }

    public static class TextDecorations
    {
        public static TextDecorationCollection Underline { get; } = new();
        public static TextDecorationCollection Strikethrough { get; } = new();
        public static TextDecorationCollection Baseline { get; } = new();
        public static TextDecorationCollection OverLine { get; } = new();
    }

    public static class Clipboard
    {
        public static void SetText(string text) { CurrentText = text ?? ""; }
        public static void SetText(string text, TextDataFormat format) { CurrentText = text ?? ""; }
        public static void SetDataObject(object data) { CurrentDataObject = data; if (data is string s) CurrentText = s; }
        public static bool ContainsData(string format) => CurrentDataObject is not null;
        public static object? GetData(string format) => CurrentDataObject;
        public static void SetDataObject(object data, bool copy) { CurrentDataObject = data; if (data is string s) CurrentText = s; }
        public static object? GetDataObject() => CurrentDataObject;
        public static string GetText() => CurrentText;
        public static bool ContainsText() => !string.IsNullOrEmpty(CurrentText);
        public static string CurrentText { get; private set; } = "";
        public static object? CurrentDataObject { get; private set; }
    }

    public enum GridUnitType { Auto = 0, Pixel = 1, Star = 2 }

    public readonly struct GridLength : IEquatable<GridLength>
    {
        public double Value { get; }
        public GridUnitType GridUnitType { get; }
        public bool IsAuto => GridUnitType == GridUnitType.Auto;
        public bool IsAbsolute => GridUnitType == GridUnitType.Pixel;
        public bool IsStar => GridUnitType == GridUnitType.Star;
        public GridLength(double value) : this(value, GridUnitType.Pixel) { }
        public GridLength(double value, GridUnitType type)
        {
            Value = type == GridUnitType.Auto ? 0 : value;
            GridUnitType = type;
        }
        public static GridLength Auto => new(0, GridUnitType.Auto);
        public bool Equals(GridLength other) => Value.Equals(other.Value) && GridUnitType == other.GridUnitType;
        public override bool Equals(object? obj) => obj is GridLength other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Value, GridUnitType);
        public static bool operator ==(GridLength a, GridLength b) => a.Equals(b);
        public static bool operator !=(GridLength a, GridLength b) => !a.Equals(b);
    }
}

namespace System.Windows.Threading
{
    public class DispatcherOperation
    {
        public bool IsCompleted { get; internal set; }
        public void Wait() { }
    }

    public class Dispatcher
    {
        public static Dispatcher CurrentDispatcher { get; } = new();
        public bool HasShutdownStarted => false;
        public bool HasShutdownFinished => false;
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        public void Invoke(Action callback) => callback();
        public T Invoke<T>(Func<T> callback) => callback();
        public void Invoke(Action callback, DispatcherPriority priority) => callback();
        public T Invoke<T>(Func<T> callback, DispatcherPriority priority) => callback();
        public DispatcherOperation BeginInvoke(Action callback)
        {
            callback();
            return new DispatcherOperation { IsCompleted = true };
        }
        public DispatcherOperation BeginInvoke(DispatcherPriority priority, Delegate method)
        {
            method?.DynamicInvoke();
            return new DispatcherOperation { IsCompleted = true };
        }
        public DispatcherOperation BeginInvoke(Delegate method, params object?[]? args)
        {
            method?.DynamicInvoke(args);
            return new DispatcherOperation { IsCompleted = true };
        }
        public DispatcherOperation BeginInvoke(DispatcherPriority priority, Delegate method, params object?[]? args)
        {
            method?.DynamicInvoke(args);
            return new DispatcherOperation { IsCompleted = true };
        }
        public object? Invoke(DispatcherPriority priority, Delegate method) => method?.DynamicInvoke();
        public object? Invoke(Delegate method, params object?[]? args) => method?.DynamicInvoke(args);
        public DispatcherOperation InvokeAsync(Action callback)
        {
            callback();
            return new DispatcherOperation { IsCompleted = true };
        }
        public static void Run() { }
    }

    public enum DispatcherPriority { Invalid = -1, Inactive = 0, SystemIdle = 1, ApplicationIdle = 2, ContextIdle = 3, Background = 4, Input = 5, Loaded = 6, Render = 7, DataBind = 8, Normal = 9, Send = 10 }

    public class DispatcherObject
    {
        public Dispatcher Dispatcher => Dispatcher.CurrentDispatcher;
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
    }
}
