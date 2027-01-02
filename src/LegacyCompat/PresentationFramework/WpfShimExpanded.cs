// Expanded WPF compatibility contracts referenced by real classic dnSpy extensions.
// All PresentationFramework/PresentationCore/WindowsBase types live in this one shim assembly.
using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;

namespace System.Windows
{
    public class Freezable : DependencyObject
    {
        public bool IsFrozen { get; private set; }
        public void Freeze() => IsFrozen = true;
        public bool CanFreeze => true;
    }

    public enum FlowDirection { LeftToRight = 0, RightToLeft = 1 }
    public enum TextAlignment { Left = 0, Right = 1, Center = 2, Justify = 3 }
    public enum TextTrimming { None = 0, CharacterEllipsis = 1, WordEllipsis = 2 }
    public enum TextDataFormat { Text = 0, UnicodeText = 1, Rtf = 2, Html = 3, CommaSeparatedValue = 4 }

    public class DependencyProperty
    {
        public string Name { get; }
        public Type OwnerType { get; }
        public Type PropertyType { get; }
        public PropertyMetadata Metadata { get; }
        public object? DefaultValue => Metadata.DefaultValue;
        private DependencyProperty(string name, Type propertyType, Type ownerType, PropertyMetadata? metadata)
        {
            Name = name;
            PropertyType = propertyType;
            OwnerType = ownerType;
            Metadata = metadata ?? new PropertyMetadata();
        }
        public static DependencyProperty Register(string name, Type propertyType, Type ownerType) =>
            new(name, propertyType, ownerType, null);
        public static DependencyProperty Register(string name, Type propertyType, Type ownerType, PropertyMetadata typeMetadata) =>
            new(name, propertyType, ownerType, typeMetadata);
        public static DependencyProperty RegisterAttached(string name, Type propertyType, Type ownerType) =>
            new(name, propertyType, ownerType, null);
        public static DependencyProperty RegisterAttached(string name, Type propertyType, Type ownerType, PropertyMetadata defaultMetadata) =>
            new(name, propertyType, ownerType, defaultMetadata);
        public static DependencyPropertyKey RegisterReadOnly(string name, Type propertyType, Type ownerType, PropertyMetadata typeMetadata) =>
            new DependencyPropertyKey(new DependencyProperty(name, propertyType, ownerType, typeMetadata));
        public static DependencyPropertyKey RegisterAttachedReadOnly(string name, Type propertyType, Type ownerType, PropertyMetadata defaultMetadata) =>
            new DependencyPropertyKey(new DependencyProperty(name, propertyType, ownerType, defaultMetadata));
        public DependencyProperty AddOwner(Type ownerType) => this;
        public DependencyProperty AddOwner(Type ownerType, PropertyMetadata typeMetadata) => this;
        public void OverrideMetadata(Type forType, PropertyMetadata typeMetadata) { }
        internal void RaiseChanged(DependencyObject target, object? oldValue, object? newValue)
        {
            Metadata.PropertyChangedCallback?.Invoke(target, new DependencyPropertyChangedEventArgs(this, oldValue, newValue));
        }
    }

    public class DependencyPropertyKey
    {
        public DependencyProperty DependencyProperty { get; }
        internal DependencyPropertyKey(DependencyProperty property) => DependencyProperty = property;
    }

    public class PropertyMetadata
    {
        public object? DefaultValue { get; set; }
        public PropertyChangedCallback? PropertyChangedCallback { get; set; }
        public PropertyMetadata() { }
        public PropertyMetadata(object? defaultValue) => DefaultValue = defaultValue;
        public PropertyMetadata(PropertyChangedCallback? propertyChangedCallback) => PropertyChangedCallback = propertyChangedCallback;
        public PropertyMetadata(object? defaultValue, PropertyChangedCallback? propertyChangedCallback)
        {
            DefaultValue = defaultValue;
            PropertyChangedCallback = propertyChangedCallback;
        }
    }

    [Flags]
    public enum FrameworkPropertyMetadataOptions
    {
        None = 0, AffectsMeasure = 1, AffectsArrange = 2, AffectsParentMeasure = 4, AffectsParentArrange = 8,
        AffectsRender = 16, Inherits = 32, OverridesInheritanceBehavior = 64, NotDataBindable = 128,
        BindsTwoWayByDefault = 256, Journal = 1024, SubPropertiesDoNotAffectRender = 2048,
    }

    public class FrameworkPropertyMetadata : PropertyMetadata
    {
        public FrameworkPropertyMetadataOptions Options { get; set; }
        public FrameworkPropertyMetadata() { }
        public FrameworkPropertyMetadata(object? defaultValue) : base(defaultValue) { }
        public FrameworkPropertyMetadata(object? defaultValue, FrameworkPropertyMetadataOptions options) : base(defaultValue) => Options = options;
        public FrameworkPropertyMetadata(object? defaultValue, PropertyChangedCallback? callback) : base(defaultValue, callback) { }
        public FrameworkPropertyMetadata(object? defaultValue, FrameworkPropertyMetadataOptions options, PropertyChangedCallback? callback) : base(defaultValue, callback) => Options = options;
        public FrameworkPropertyMetadata(PropertyChangedCallback? callback) : base(callback) { }
    }

    public class UIPropertyMetadata : PropertyMetadata
    {
        public UIPropertyMetadata() { }
        public UIPropertyMetadata(object? defaultValue) : base(defaultValue) { }
        public UIPropertyMetadata(PropertyChangedCallback? callback) : base(callback) { }
        public UIPropertyMetadata(object? defaultValue, PropertyChangedCallback? callback) : base(defaultValue, callback) { }
    }

    public delegate void PropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e);
    public delegate void DependencyPropertyChangedEventHandler(object sender, DependencyPropertyChangedEventArgs e);

    public readonly struct DependencyPropertyChangedEventArgs
    {
        public DependencyProperty? Property { get; }
        public object? OldValue { get; }
        public object? NewValue { get; }
        public DependencyPropertyChangedEventArgs(DependencyProperty? property, object? oldValue, object? newValue)
        {
            Property = property;
            OldValue = oldValue;
            NewValue = newValue;
        }
    }

    public readonly struct Duration
    {
        public TimeSpan TimeSpan { get; }
        public bool HasTimeSpan { get; }
        public bool IsAutomatic => !HasTimeSpan;
        public Duration(TimeSpan timeSpan)
        {
            TimeSpan = timeSpan;
            HasTimeSpan = true;
        }
        private Duration(bool automatic) { TimeSpan = TimeSpan.Zero; HasTimeSpan = false; }
        public static Duration Automatic => new(true);
        public static Duration Forever => new(TimeSpan.MaxValue);
        public static implicit operator Duration(TimeSpan timeSpan) => new(timeSpan);
    }

    public readonly struct Point : IEquatable<Point>
    {
        public double X { get; }
        public double Y { get; }
        public Point(double x, double y) { X = x; Y = y; }
        public bool Equals(Point other) => X.Equals(other.X) && Y.Equals(other.Y);
        public override bool Equals(object? obj) => obj is Point p && Equals(p);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(Point a, Point b) => a.Equals(b);
        public static bool operator !=(Point a, Point b) => !a.Equals(b);
        public static Point operator +(Point a, Size b) => new(a.X + b.Width, a.Y + b.Height);
    }

    public struct Size : IEquatable<Size>
    {
        public double Width { get; set; }
        public double Height { get; set; }
        public Size(double width, double height) { Width = width; Height = height; }
        public bool IsEmpty => Width <= 0 || Height <= 0;
        public static Size Empty => new(0, 0);
        public bool Equals(Size other) => Width.Equals(other.Width) && Height.Equals(other.Height);
        public override bool Equals(object? obj) => obj is Size s && Equals(s);
        public override int GetHashCode() => HashCode.Combine(Width, Height);
        public static bool operator ==(Size a, Size b) => a.Equals(b);
        public static bool operator !=(Size a, Size b) => !a.Equals(b);
    }

    public struct Rect : IEquatable<Rect>
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public Rect(double x, double y, double width, double height) { X = x; Y = y; Width = width; Height = height; }
        public Rect(Point location, Size size) : this(location.X, location.Y, size.Width, size.Height) { }
        public double Left => X;
        public double Top => Y;
        public double Right => X + Width;
        public double Bottom => Y + Height;
        public bool Equals(Rect other) => X.Equals(other.X) && Y.Equals(other.Y) && Width.Equals(other.Width) && Height.Equals(other.Height);
        public override bool Equals(object? obj) => obj is Rect r && Equals(r);
        public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height);
        public static bool operator ==(Rect a, Rect b) => a.Equals(b);
        public static bool operator !=(Rect a, Rect b) => !a.Equals(b);
    }

    public struct CornerRadius : IEquatable<CornerRadius>
    {
        public double TopLeft { get; set; }
        public double TopRight { get; set; }
        public double BottomRight { get; set; }
        public double BottomLeft { get; set; }
        public CornerRadius(double uniform) : this(uniform, uniform, uniform, uniform) { }
        public CornerRadius(double topLeft, double topRight, double bottomRight, double bottomLeft)
        {
            TopLeft = topLeft; TopRight = topRight; BottomRight = bottomRight; BottomLeft = bottomLeft;
        }
        public bool Equals(CornerRadius other) => TopLeft.Equals(other.TopLeft) && TopRight.Equals(other.TopRight) && BottomRight.Equals(other.BottomRight) && BottomLeft.Equals(other.BottomLeft);
        public override bool Equals(object? obj) => obj is CornerRadius c && Equals(c);
        public override int GetHashCode() => HashCode.Combine(TopLeft, TopRight, BottomRight, BottomLeft);
        public static bool operator ==(CornerRadius a, CornerRadius b) => a.Equals(b);
        public static bool operator !=(CornerRadius a, CornerRadius b) => !a.Equals(b);
    }

    public interface IDataObject
    {
        object? GetData(Type format);
        object? GetData(string format);
        object? GetData(string format, bool autoConvert);
        bool GetDataPresent(Type format);
        bool GetDataPresent(string format);
        bool GetDataPresent(string format, bool autoConvert);
        string[] GetFormats();
        string[] GetFormats(bool autoConvert);
        void SetData(object? data);
        void SetData(Type format, object? data);
        void SetData(string format, object? data);
        void SetData(string format, object? data, bool autoConvert);
    }

    public class DataObject : IDataObject
    {
        private readonly Dictionary<string, object?> _data = new(StringComparer.OrdinalIgnoreCase);
        public DataObject() { }
        public DataObject(object? data) => SetData(data);
        public DataObject(string format, object? data) => SetData(format, data);
        public object? GetData(Type format) => GetData(format.FullName ?? format.Name);
        public object? GetData(string format) => _data.TryGetValue(format, out var value) ? value : null;
        public object? GetData(string format, bool autoConvert) => GetData(format);
        public bool GetDataPresent(Type format) => _data.ContainsKey(format.FullName ?? format.Name);
        public bool GetDataPresent(string format) => _data.ContainsKey(format);
        public bool GetDataPresent(string format, bool autoConvert) => GetDataPresent(format);
        public string[] GetFormats() => _data.Keys.ToArray();
        public string[] GetFormats(bool autoConvert) => GetFormats();
        public void SetData(object? data)
        {
            if (data is not null)
                _data[data.GetType().FullName ?? data.GetType().Name] = data;
        }
        public void SetData(Type format, object? data) => _data[format.FullName ?? format.Name] = data;
        public void SetData(string format, object? data) => _data[format] = data;
        public void SetData(string format, object? data, bool autoConvert) => _data[format] = data;
        public void SetText(string text) => _data[DataFormats.UnicodeText] = text;
        public string GetText() => GetData(DataFormats.UnicodeText) as string ?? "";
        public bool ContainsText() => _data.ContainsKey(DataFormats.UnicodeText);
    }

    public static class DataFormats
    {
        public const string Text = "Text";
        public const string UnicodeText = "UnicodeText";
        public const string Rtf = "Rich Text Format";
        public const string Html = "HTML Format";
        public const string FileDrop = "FileDrop";
        public const string Bitmap = "Bitmap";
    }

    public enum DragDropEffects { None = 0, Copy = 1, Move = 2, Link = 4, Scroll = int.MinValue, All = Copy | Move | Link | Scroll }

    public static class DragDrop
    {
        public static DragDropEffects DoDragDrop(DependencyObject dragSource, object data, DragDropEffects allowedEffects) => DragDropEffects.None;
    }

    public class DragEventArgs : RoutedEventArgs
    {
        public IDataObject? Data { get; set; }
        public DragDropEffects AllowedEffects { get; set; }
        public DragDropEffects Effects { get; set; }
    }
    public class GiveFeedbackEventArgs : RoutedEventArgs
    {
        public DragDropEffects Effects { get; set; }
        public bool UseDefaultCursors { get; set; } = true;
    }
    public class QueryContinueDragEventArgs : RoutedEventArgs
    {
        public bool EscapePressed { get; set; }
        public DragAction Action { get; set; }
    }
    public enum DragAction { Continue = 0, Drop = 1, Cancel = 2 }

    public delegate void SourceChangedEventHandler(object sender, SourceChangedEventArgs e);
    public class SourceChangedEventArgs : RoutedEventArgs
    {
        public PresentationSource? NewSource { get; set; }
    }

    public class PresentationSource : DependencyObject
    {
        public static PresentationSource? FromVisual(Media.Visual visual) => null;
        public static void AddSourceChangedHandler(IInputElement element, SourceChangedEventHandler handler) { }
        public static void RemoveSourceChangedHandler(IInputElement element, SourceChangedEventHandler handler) { }
    }

    public static class SystemParameters
    {
        public static double BorderWidth => 1;
        public static double ResizeFrameHorizontalBorderHeight => 4;
        public static double ResizeFrameVerticalBorderWidth => 4;
    }

    public class SizeChangedEventArgs : RoutedEventArgs
    {
        public Size NewSize { get; set; }
        public Size PreviousSize { get; set; }
        public bool WidthChanged { get; set; }
        public bool HeightChanged { get; set; }
    }
    public delegate void SizeChangedEventHandler(object sender, SizeChangedEventArgs e);
}

namespace System.Windows.Input
{
    public interface ICommandSource
    {
        ICommand? Command { get; }
        object? CommandParameter { get; }
        IInputElement? CommandTarget { get; }
    }

    public class Cursor
    {
        public static Cursor Arrow { get; } = new();
        public static Cursor Hand { get; } = new();
        public static Cursor IBeam { get; } = new();
        public static Cursor Wait { get; } = new();
        public static Cursor SizeNS { get; } = new();
        public static Cursor SizeWE { get; } = new();
    }

    public class CommandBinding
    {
        public ICommand? Command { get; set; }
        public CommandBinding() { }
        public CommandBinding(ICommand command) => Command = command;
        public CommandBinding(ICommand command, ExecutedRoutedEventHandler executed, CanExecuteRoutedEventHandler canExecute)
        {
            Command = command;
            if (executed is not null) Executed += executed;
            if (canExecute is not null) CanExecute += canExecute;
        }
#pragma warning disable CS0067 // WPF shim events are declared for API parity; the host attaches handlers but never raises them.
        public event ExecutedRoutedEventHandler? Executed;
        public event CanExecuteRoutedEventHandler? CanExecute;
#pragma warning restore CS0067
    }

    public class CommandBindingCollection : Collection<CommandBinding>
    {
        public new int Add(CommandBinding item)
        {
            base.Add(item);
            return Count - 1;
        }
        public void AddRange(CommandBinding[] items) { foreach (var item in items) Add(item); }
    }

    public static class CommandManager
    {
        public static event EventHandler? RequerySuggested;
        public static void InvalidateRequerySuggested() => RequerySuggested?.Invoke(null, EventArgs.Empty);
    }

    public abstract class InputGesture
    {
        public virtual bool Matches(object targetElement, InputEventArgs inputEventArgs) => false;
    }

    public class KeyGesture : InputGesture
    {
        public Key Key { get; }
        public ModifierKeys Modifiers { get; }
        public KeyGesture(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            Key = key;
            Modifiers = modifiers;
        }
        public string DisplayString => Modifiers == ModifierKeys.None ? Key.ToString() : Modifiers + "+" + Key;
    }

    public class InputBinding : Freezable, ICommandSource
    {
        public ICommand? Command { get; set; }
        public object? CommandParameter { get; set; }
        public IInputElement? CommandTarget { get; set; }
        public InputGesture? Gesture { get; set; }
        public InputBinding() { }
        public InputBinding(ICommand command, InputGesture gesture)
        {
            Command = command;
            Gesture = gesture;
        }
    }

    public class KeyBinding : InputBinding
    {
        public Key Key { get; set; }
        public ModifierKeys Modifiers { get; set; }
        public KeyBinding() { }
        public KeyBinding(ICommand command, Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            Command = command;
            Key = key;
            Modifiers = modifiers;
            Gesture = new KeyGesture(key, modifiers);
        }
    }

    public class InputBindingCollection : Collection<InputBinding>
    {
        public new int Add(InputBinding item)
        {
            base.Add(item);
            return Count - 1;
        }
        public void AddRange(InputBinding[] items) { foreach (var item in items) Add(item); }
    }

    public class KeyboardDevice : DependencyObject
    {
        public ModifierKeys Modifiers => Keyboard.Modifiers;
        public IInputElement? FocusedElement => Keyboard.FocusedElement;
        public bool IsKeyDown(Key key) => false;
    }

    public class InputDevice : System.Windows.DependencyObject { }

    public class InputEventArgs : RoutedEventArgs
    {
        public InputDevice? Device { get; set; }
        public int Timestamp { get; set; }
    }

    public class KeyboardEventArgs : InputEventArgs
    {
        public KeyboardDevice KeyboardDevice { get; } = new();
    }

    public class KeyEventArgs : KeyboardEventArgs
    {
        public Key Key { get; set; }
        public Key SystemKey { get; set; }
        public bool IsDown { get; set; }
        public bool IsRepeat { get; set; }
        public new bool Handled { get; set; }
    }

    public class KeyboardFocusChangedEventArgs : KeyboardEventArgs
    {
        public IInputElement? OldFocus { get; set; }
        public IInputElement? NewFocus { get; set; }
    }

    public class MouseEventArgs : InputEventArgs
    {
        public IInputElement? OriginalSourceElement => OriginalSource as IInputElement;
        public MouseButtonState LeftButton { get; set; }
        public MouseButtonState RightButton { get; set; }
        public MouseButtonState MiddleButton { get; set; }
        public Point GetPosition(IInputElement relativeTo) => default;
    }

    public class MouseButtonEventArgs : MouseEventArgs
    {
        public MouseButton ChangedButton { get; set; }
        public MouseButtonState ButtonState { get; set; }
        public int ClickCount { get; set; } = 1;
    }

    public class MouseWheelEventArgs : MouseEventArgs
    {
        public int Delta { get; set; }
    }

    public class TextCompositionEventArgs : InputEventArgs
    {
        public string Text { get; set; } = "";
        public TextComposition? TextComposition { get; set; }
    }

    public class TextComposition
    {
        public string Text { get; set; } = "";
    }

    public enum MouseButton { Left = 0, Middle = 1, Right = 2, XButton1 = 3, XButton2 = 4 }
    [Flags]
    public enum MouseButtonState { Released = 0, Pressed = 1 }

    public delegate void KeyEventHandler(object sender, KeyEventArgs e);
    public delegate void KeyboardFocusChangedEventHandler(object sender, KeyboardFocusChangedEventArgs e);
    public delegate void MouseEventHandler(object sender, MouseEventArgs e);
    public delegate void MouseButtonEventHandler(object sender, MouseButtonEventArgs e);
    public delegate void TextCompositionEventHandler(object sender, TextCompositionEventArgs e);
    public delegate void MouseWheelEventHandler(object sender, MouseWheelEventArgs e);
    public delegate void ManipulationStartingEventHandler(object sender, ManipulationStartingEventArgs e);
    public delegate void ManipulationDeltaEventHandler(object sender, ManipulationDeltaEventArgs e);
    public delegate void ManipulationInertiaStartingEventHandler(object sender, ManipulationInertiaStartingEventArgs e);
    public delegate void ManipulationCompletedEventHandler(object sender, ManipulationCompletedEventArgs e);

    public class ManipulationStartingEventArgs : InputEventArgs { }
    public class ManipulationDeltaEventArgs : InputEventArgs { }
    public class ManipulationInertiaStartingEventArgs : InputEventArgs { }
    public class ManipulationCompletedEventArgs : InputEventArgs { }
    public class StylusSystemGestureEventArgs : InputEventArgs { }
    public class TouchEventArgs : InputEventArgs { }

    public static class Mouse
    {
        public static IInputElement? DirectlyOver { get; set; }
        public static Point GetPosition(IInputElement relativeTo) => default;
    }
}

namespace System.Windows.Controls.Primitives
{
    public enum PlacementMode
    {
        Absolute = 0, Relative = 1, Bottom = 2, Center = 3, Right = 4, Left = 5,
        Mouse = 6, MousePoint = 7, Custom = 8,
    }

    public class Popup : System.Windows.FrameworkElement
    {
        public bool IsOpen { get; set; }
        public System.Windows.UIElement? Child { get; set; }
        public PlacementMode Placement { get; set; }
        public System.Windows.UIElement? PlacementTarget { get; set; }
        public bool StaysOpen { get; set; } = true;
    }

    public class ItemsChangedEventArgs : EventArgs
    {
        public System.Collections.Specialized.NotifyCollectionChangedAction Action { get; set; }
        public int ItemCount { get; set; }
    }
    public delegate void ItemsChangedEventHandler(object sender, ItemsChangedEventArgs e);
}

namespace System.Windows.Documents
{
    public class TextElement : System.Windows.FrameworkContentElement
    {
        public static readonly System.Windows.DependencyProperty BackgroundProperty = System.Windows.DependencyProperty.Register(nameof(Background), typeof(System.Windows.Media.Brush), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty FontFamilyProperty = System.Windows.DependencyProperty.Register(nameof(FontFamily), typeof(System.Windows.Media.FontFamily), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty FontSizeProperty = System.Windows.DependencyProperty.Register(nameof(FontSize), typeof(double), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty FontStretchProperty = System.Windows.DependencyProperty.Register(nameof(FontStretch), typeof(System.Windows.FontStretch), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty FontStyleProperty = System.Windows.DependencyProperty.Register(nameof(FontStyle), typeof(System.Windows.FontStyle), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty FontWeightProperty = System.Windows.DependencyProperty.Register(nameof(FontWeight), typeof(System.Windows.FontWeight), typeof(TextElement));
        public static readonly System.Windows.DependencyProperty ForegroundProperty = System.Windows.DependencyProperty.Register(nameof(Foreground), typeof(System.Windows.Media.Brush), typeof(TextElement));
        public System.Windows.Media.Brush? Background { get; set; }
        public System.Windows.Media.FontFamily FontFamily { get; set; } = new();
        public double FontSize { get; set; } = 12;
        public System.Windows.FontStretch FontStretch { get; set; }
        public System.Windows.FontStyle FontStyle { get; set; }
        public System.Windows.FontWeight FontWeight { get; set; }
        public System.Windows.Media.Brush? Foreground { get; set; }
        public System.Windows.Media.TextEffectCollection TextEffects { get; set; } = new();
        public System.Windows.TextDecorationCollection? TextDecorations { get; set; }
    }

    public class Inline : TextElement { }

    public class Run : Inline
    {
        public string Text { get; set; } = "";
        public Run() { }
        public Run(string text) => Text = text ?? "";
    }

    public class InlineCollection : TextElementCollection<Inline>
    {
        public void Add(string text) => Add(new Run(text));
        public new void Add(Inline inline) => base.Add(inline);
        protected override void InsertItem(int index, Inline item) => base.InsertItem(index, item);
    }

    public class TextElementCollection<T> : System.Collections.ObjectModel.ObservableCollection<T> where T : TextElement
    {
    }

    public static class EditingCommands
    {
        public static System.Windows.Input.RoutedUICommand Delete { get; } = new("Delete", "Delete", typeof(EditingCommands));
        public static System.Windows.Input.RoutedUICommand Copy { get; } = new("Copy", "Copy", typeof(EditingCommands));
        public static System.Windows.Input.RoutedUICommand Cut { get; } = new("Cut", "Cut", typeof(EditingCommands));
        public static System.Windows.Input.RoutedUICommand Paste { get; } = new("Paste", "Paste", typeof(EditingCommands));
        public static System.Windows.Input.RoutedUICommand Undo { get; } = new("Undo", "Undo", typeof(EditingCommands));
        public static System.Windows.Input.RoutedUICommand Redo { get; } = new("Redo", "Redo", typeof(EditingCommands));
    }
}

namespace System.Windows
{
    // FrameworkContentElement is referenced by TextElement/documents contracts.
    public class FrameworkContentElement : DependencyObject
    {
        public DependencyObject? Parent { get; set; }
        public object? DataContext { get; set; }
    }
}

namespace System.Windows.Automation.Peers
{
    public class AutomationPeer
    {
        public void InvalidatePeer() { }
    }
    public class UIElementAutomationPeer : AutomationPeer
    {
        public static AutomationPeer? FromElement(System.Windows.UIElement element) => element is null ? null : new UIElementAutomationPeer();
        public static AutomationPeer? CreatePeerForElement(System.Windows.UIElement element) => FromElement(element);
    }
    public class ItemsControlAutomationPeer : UIElementAutomationPeer { }
}

namespace System.Windows.Interop
{
    public class WindowInteropHelper
    {
        public System.Windows.Window Window { get; }
        public WindowInteropHelper(System.Windows.Window window) => Window = window;
        public IntPtr Handle { get; set; }
        public IntPtr Owner { get; set; }
        public IntPtr EnsureHandle() => Handle;
    }

    public delegate IntPtr HwndSourceHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled);

    public class HwndTarget { }

    public class HwndSource : System.Windows.PresentationSource
    {
        public IntPtr Handle { get; set; }
        public HwndTarget CompositionTarget { get; } = new();
        public void AddHook(HwndSourceHook hook) { }
        public void RemoveHook(HwndSourceHook hook) { }
    }
}

namespace System.Windows.Markup
{
    public class XmlLanguage
    {
        public string IetfLanguageTag { get; }
        private XmlLanguage(string tag) => IetfLanguageTag = tag;
        public static XmlLanguage GetLanguage(string ietfLanguageTag) => new(ietfLanguageTag ?? "");
        public static XmlLanguage Empty { get; } = new("");
        public override string ToString() => IetfLanguageTag;
    }
}

namespace System.Windows.Shell
{
    [Flags]
    public enum NonClientFrameEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    public class WindowChrome : System.Windows.Freezable
    {
        public static readonly System.Windows.DependencyProperty WindowChromeProperty = System.Windows.DependencyProperty.RegisterAttached("WindowChrome", typeof(WindowChrome), typeof(WindowChrome));
        public double CaptionHeight { get; set; }
        public System.Windows.CornerRadius CornerRadius { get; set; }
        public System.Windows.Thickness GlassFrameThickness { get; set; }
        public NonClientFrameEdges NonClientFrameEdges { get; set; }
        public System.Windows.Thickness ResizeBorderThickness { get; set; }
        public bool UseAeroCaptionButtons { get; set; }
        public static WindowChrome GetWindowChrome(System.Windows.Window window) => new();
        public static void SetWindowChrome(System.Windows.Window window, WindowChrome value) { }
    }
}

namespace System.Windows.Media.Animation
{
    public enum FillBehavior { HoldEnd = 0, Stop = 1 }

    public class Timeline : System.Windows.Freezable
    {
        public event EventHandler? Completed;
        public System.Windows.Duration Duration { get; set; }
        public void Begin() { }
        public void Stop() { }
        public void Pause() { }
        public void Resume() { }
        protected void RaiseCompleted() => Completed?.Invoke(this, EventArgs.Empty);
    }

    public class TimelineCollection : Collection<Timeline>
    {
        public new void Add(Timeline item) => base.Add(item);
    }

    public class TimelineGroup : Timeline
    {
        public TimelineCollection Children { get; } = new();
    }

    public class AnimationTimeline : Timeline { }

    public class DoubleAnimation : AnimationTimeline
    {
        public double From { get; set; }
        public double To { get; set; }
        public DoubleAnimation() { }
        public DoubleAnimation(double from, double to, System.Windows.Duration duration)
        {
            From = from;
            To = to;
            Duration = duration;
        }
        public DoubleAnimation(double from, double to, System.Windows.Duration duration, FillBehavior fillBehavior) : this(from, to, duration) { }
    }
}

namespace System.Windows.Media.Animation
{
    public class Storyboard : TimelineGroup
    {
        public Storyboard() { }
        public new void Begin() { }
        public new void Stop() { }
        public new void Pause() { }
        public new void Resume() { }
        public static void SetTarget(Timeline element, System.Windows.DependencyObject target) { }
        public static void SetTargetProperty(Timeline element, System.Windows.PropertyPath path) { }
        public static void SetTargetName(Timeline element, string name) { }
        public static void Begin(System.Windows.FrameworkElement containingObject, bool isControllable) { }
        public static void Stop(System.Windows.FrameworkElement containingObject) { }
        public static void SetTarget(System.Windows.DependencyObject timeline, System.Windows.DependencyObject target) { }
        public static void SetTargetProperty(System.Windows.DependencyObject timeline, System.Windows.PropertyPath path) { }
    }
}

namespace System.Windows.Media.Imaging
{
    public class BitmapSource : ImageSource { }
    public class BitmapImage : BitmapSource
    {
        public System.IO.Stream? StreamSource { get; set; }
        public Uri? UriSource { get; set; }
        public void BeginInit() { }
        public void EndInit() { }
    }

    public abstract class BitmapEncoder
    {
        public IList<BitmapFrame> Frames { get; } = new List<BitmapFrame>();
        public void Save(System.IO.Stream stream) { }
    }

    public class BitmapFrame : ImageSource
    {
        public static BitmapFrame Create(ImageSource source) => new();
        public static BitmapFrame Create(BitmapSource source) => new();
    }

    public class BmpBitmapEncoder : BitmapEncoder
    {
        public BmpBitmapEncoder() { }
    }
}

namespace System.Windows.Media.Media3D
{
    public class Visual3D : System.Windows.DependencyObject { }
}

namespace System.Windows.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetChild(DependencyObject reference, int childIndex)
        {
            if (reference is Controls.Panel panel)
                return childIndex >= 0 && childIndex < panel.Children.Count ? panel.Children[childIndex] : null;
            if (reference is Controls.Decorator decorator)
                return childIndex == 0 ? decorator.Child : null;
            if (reference is Controls.ContentControl cc)
                return childIndex == 0 ? cc.Content as DependencyObject : null;
            if (reference is Controls.ItemsControl items)
                return childIndex >= 0 && childIndex < items.Items.Count ? items.Items[childIndex] as DependencyObject : null;
            return null;
        }
        public static int GetChildrenCount(DependencyObject reference)
        {
            if (reference is Controls.Panel panel)
                return panel.Children.Count;
            if (reference is Controls.Decorator decorator)
                return decorator.Child is null ? 0 : 1;
            if (reference is Controls.ContentControl cc)
                return cc.Content is null ? 0 : 1;
            if (reference is Controls.ItemsControl items)
                return items.Items.Count;
            return 0;
        }
        public static DependencyObject? GetParent(DependencyObject reference) => (reference as FrameworkElement)?.Parent;
        public static HitTestResult? HitTest(Visual reference, Point point) => null;
    }
}

namespace System.Windows.Media.TextFormatting
{
    public enum InvertAxes { None = 0, Horizontal = 1, Vertical = 2, Both = Horizontal | Vertical }

    public readonly struct CharacterBufferRange
    {
        public CharacterBufferReference CharacterBufferReference { get; }
        public int Length { get; }
        public CharacterBufferRange(string characterString, int offset, int length)
        {
            CharacterBufferReference = new CharacterBufferReference(characterString, offset);
            Length = length;
        }
    }

    public readonly struct CharacterBufferReference
    {
        public string? CharacterString { get; }
        public int Offset { get; }
        public CharacterBufferReference(string? characterString, int offset)
        {
            CharacterString = characterString;
            Offset = offset;
        }
    }

    public readonly struct CultureSpecificCharacterBufferRange
    {
        public CultureInfo? Culture { get; }
        public CharacterBufferRange CharacterBufferRange { get; }
        public CultureSpecificCharacterBufferRange(CultureInfo? culture, CharacterBufferRange characterBufferRange)
        {
            Culture = culture;
            CharacterBufferRange = characterBufferRange;
        }
    }

    public class TextSpan<T>
    {
        public int Length { get; set; }
        public T? Value { get; set; }
        public TextSpan() { }
        public TextSpan(int length, T value) { Length = length; Value = value; }
    }

    public class TextRunProperties
    {
        public Brush? BackgroundBrush { get; set; }
        public double FontRenderingEmSize { get; set; } = 12;
        public Brush? ForegroundBrush { get; set; }
        public System.Windows.TextDecorationCollection? TextDecorations { get; set; }
        public TextEffectCollection? TextEffects { get; set; }
        public Typeface Typeface { get; set; } = new();
        public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;
        public double FontHintingEmSize { get; set; } = 12;
        public System.Windows.FontStretch FontStretch => Typeface.Stretch;
        public System.Windows.FontStyle FontStyle => Typeface.Style;
        public System.Windows.FontWeight FontWeight => Typeface.Weight;
    }

    public class TextRun
    {
        public CharacterBufferReference CharacterBufferReference { get; set; }
        public int Length { get; set; }
        public TextRunProperties? Properties { get; set; }
    }

    public class TextCharacters : TextRun
    {
        public TextCharacters(string characterString, int offset, int length, TextRunProperties textRunProperties)
        {
            CharacterBufferReference = new CharacterBufferReference(characterString, offset);
            Length = length;
            Properties = textRunProperties;
        }
        public TextCharacters(CharacterBufferReference characterBufferReference, int length) { CharacterBufferReference = characterBufferReference; Length = length; }
    }

    public class TextEndOfParagraph : TextRun
    {
        public TextEndOfParagraph(int length) => Length = length;
    }

    public class TextParagraphProperties
    {
        public TextParagraphProperties() { }
        public bool FlowDirection { get; set; }
        public double DefaultIncrementalTab { get; set; } = 32;
    }

    public class TextLineBreak { }
    public class TextMarkerProperties { }

    public class TextSource
    {
        public TextSource() { }
        public virtual TextRun? GetTextRun(int textSourceCharacterIndex) => null;
        public virtual int GetPrecedingText(int textSourceCharacterIndexLimit) => 0;
        public virtual TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit, int length) => new();
    }

    public abstract class TextFormatter : IDisposable
    {
        public static TextFormatter Create(TextFormattingMode formattingMode) => new ShimTextFormatter();
        public abstract TextLine? FormatLine(TextSource textSource, int firstCharIndex, double paragraphWidth, TextParagraphProperties paragraphProperties, TextLineBreak? previousLineBreak);
        public abstract void Dispose();
        private sealed class ShimTextFormatter : TextFormatter
        {
            public override TextLine? FormatLine(TextSource textSource, int firstCharIndex, double paragraphWidth, TextParagraphProperties paragraphProperties, TextLineBreak? previousLineBreak) => null;
            public override void Dispose() { }
        }
    }

    public abstract class TextLine : IDisposable
    {
        public abstract double Height { get; }
        public abstract double Width { get; }
        public abstract void Draw(DrawingContext drawingContext, Point origin, InvertAxes inversion);
        public abstract void Dispose();
    }
}

namespace System.Windows.Threading
{
    public class DispatcherTimer
    {
        private TimeSpan _interval = TimeSpan.Zero;
        public DispatcherTimer() : this(DispatcherPriority.Background, System.Windows.Threading.Dispatcher.CurrentDispatcher) { }
        public DispatcherTimer(DispatcherPriority priority) : this(priority, System.Windows.Threading.Dispatcher.CurrentDispatcher) { }
        public DispatcherTimer(DispatcherPriority priority, Dispatcher dispatcher) { Dispatcher = dispatcher; }
        public DispatcherTimer(TimeSpan interval, DispatcherPriority priority, EventHandler callback, Dispatcher dispatcher)
        {
            _interval = interval;
            Dispatcher = dispatcher;
            if (callback is not null) Tick += callback;
        }
        public Dispatcher Dispatcher { get; } = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        public TimeSpan Interval
        {
            get => _interval;
            set => _interval = value;
        }
        public bool IsEnabled { get; private set; }
        public event EventHandler? Tick;
        public void Start()
        {
            IsEnabled = true;
            Tick?.Invoke(this, EventArgs.Empty);
        }
        public void Stop() => IsEnabled = false;
    }
}

namespace System.ComponentModel
{
    public delegate void CurrentChangedEventHandler(object sender, CurrentChangedEventArgs e);
    public delegate void CurrentChangingEventHandler(object sender, CurrentChangingEventArgs e);
    public class CurrentChangedEventArgs : EventArgs { public object? OldCurrent { get; set; } public object? NewCurrent { get; set; } }
    public class CurrentChangingEventArgs : EventArgs
    {
        public CurrentChangingEventArgs() { }
        public CurrentChangingEventArgs(bool cancel) => Cancel = cancel;
        public bool Cancel { get; set; }
        public bool IsCancelable => true;
    }
    public struct SortDescription
    {
        public string? PropertyName { get; set; }
        public ListSortDirection Direction { get; set; }
        public bool IsSealed => true;
        public SortDescription(string? propertyName, ListSortDirection direction)
        {
            PropertyName = propertyName;
            Direction = direction;
        }
    }
    public class SortDescriptionCollection : Collection<SortDescription> { }
    public abstract class GroupDescription
    {
        public ObservableCollection<object> GroupNames { get; } = new();
    }
    public class PropertyGroupDescription : GroupDescription
    {
        public string? PropertyName { get; set; }
        public PropertyGroupDescription() { }
        public PropertyGroupDescription(string? propertyName) => PropertyName = propertyName;
    }

    public interface ICollectionView : IEnumerable, INotifyPropertyChanged
    {
        bool CanFilter { get; }
        bool CanGroup { get; }
        bool CanSort { get; }
        CultureInfo Culture { get; set; }
        IEnumerable SourceCollection { get; }
        object? CurrentItem { get; set; }
        int CurrentPosition { get; set; }
        bool IsCurrentAfterLast { get; }
        bool IsCurrentBeforeFirst { get; }
        bool IsEmpty { get; }
        bool Contains(object item);
        IDisposable DeferRefresh();
        bool MoveCurrentTo(object item);
        bool MoveCurrentToFirst();
        bool MoveCurrentToLast();
        bool MoveCurrentToNext();
        bool MoveCurrentToPosition(int position);
        bool MoveCurrentToPrevious();
        void Refresh();
    }
}
