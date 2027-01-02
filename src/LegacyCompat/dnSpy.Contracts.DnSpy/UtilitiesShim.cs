// GPLv3-compatible classic dnSpy utilities, ETW, background-image and DnSpy-side decompiler
// contracts (subset adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using dnlib.DotNet;
using dnSpy.Contracts.Documents.Tabs.DocViewer;
using dnSpy.Contracts.Hex.Editor;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Metadata;
using dnSpy.Contracts.Text;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;

namespace dnSpy.Contracts.Utilities
{
    sealed class DelayedAction
    {
        readonly int milliseconds;
        readonly Action action;
        readonly DispatcherTimer dispatcherTimer;

        public DelayedAction(int milliseconds, Action action)
        {
            this.milliseconds = milliseconds;
            this.action = action ?? throw new ArgumentNullException(nameof(action));
            dispatcherTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Send, StartIt, Dispatcher.CurrentDispatcher);
        }

        void StartIt(object? sender, EventArgs e)
        {
            dispatcherTimer.Stop();
            action();
        }

        public void Cancel() => dispatcherTimer.Stop();
        public void Start()
        {
            dispatcherTimer.Stop();
            dispatcherTimer.Start();
        }
    }

    public static class ProfileOptimizationHelper
    {
        static readonly List<string> hasInitialized = new List<string>();
        public static void StartProfile(string type)
        {
            lock (hasInitialized)
            {
                if (hasInitialized.Contains(type))
                    return;
                hasInitialized.Add(type);
            }
            ProfileOptimization.StartProfile(type + ".profile");
        }
    }

    static class ToolTipHelper
    {
        public static string AddKeyboardShortcut(string tooltip, string? shortcut)
        {
            if (string.IsNullOrEmpty(shortcut))
                return tooltip;
            return tooltip + " (" + shortcut + ")";
        }
    }

    public static class UIUtilities
    {
        public static DependencyObject? GetParent(DependencyObject depo)
        {
            if (depo is Visual || depo is Visual3D)
                return VisualTreeHelper.GetParent(depo);
            else if (depo is System.Windows.FrameworkContentElement fce)
                return ((System.Windows.FrameworkContentElement)depo).Parent;
            return null;
        }

        static T? GetItem<T>(DependencyObject view, object? o) where T : class
        {
            var depo = o as DependencyObject;
            while (depo is not null && !(depo is T) && depo != view)
                depo = GetParent(depo);
            return depo as T;
        }

        public static bool IsLeftDoubleClick<T>(DependencyObject view, MouseButtonEventArgs e) where T : class
        {
            if (e is null)
                return false;
            if (MouseButton.Left != e.ChangedButton)
                return false;
            return GetItem<T>(view, e.OriginalSource) is not null;
        }

        public static string EscapeMenuItemHeader(string s) => (NameUtilities.CleanName(s) ?? string.Empty).Replace("_", "__");
        public static string TruncateWithElipsis(string s, int length = 50) => (s.Length > length ? s.Substring(0, length) + "..." : s);

        public static void FocusSelector(Selector selector)
        {
            if (selector is null)
                return;
            if (!selector.IsVisible)
                selector.IsVisibleChanged += selector_IsVisibleChanged;
            else
                FocusSelectorInternal(selector);
        }

        static void selector_IsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
        {
            var selector = (Selector)sender!;
            selector.IsVisibleChanged -= selector_IsVisibleChanged;
            FocusSelectorInternal(selector);
        }

        static void FocusSelectorInternal(Selector selector)
        {
            bool focused = false;
            var item = selector.SelectedItem as IInputElement;
            if (item is null && selector.SelectedItem is not null)
                item = selector.ItemContainerGenerator?.ContainerFromItem(selector.SelectedItem) as IInputElement;
            if (item is not null)
                focused = item.Focus();
            if (!focused)
            {
                selector.Focus();
                if (item is UIElement ui && !ui.IsVisible)
                    ui.IsVisibleChanged += UIElement_IsVisibleChanged;
            }
        }

        static void UIElement_IsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
        {
            var ui = (UIElement)sender!;
            ui.IsVisibleChanged -= UIElement_IsVisibleChanged;
            ui.Focus();
        }

        public static void Focus(IInputElement? element, Action? calledAfterFocus = null)
        {
            var uiElem = element as UIElement;
            var fwkElem = element as FrameworkElement;
            if (uiElem is null || (fwkElem is not null && fwkElem.IsLoaded && fwkElem.IsVisible) || (fwkElem is null && uiElem.IsVisible))
            {
                element?.Focus();
                calledAfterFocus?.Invoke();
                return;
            }
            new FocusHelper(uiElem, calledAfterFocus);
        }

        sealed class FocusHelper
        {
            readonly Action? calledAfterFocus;
            readonly UIElement element;

            public FocusHelper(UIElement element, Action? calledAfterFocus)
            {
                this.element = element;
                var fwkElem = element as FrameworkElement;
                this.calledAfterFocus = calledAfterFocus;
                if (fwkElem is null || fwkElem.IsLoaded)
                    element.IsVisibleChanged += UIElement_IsVisibleChanged;
                else
                    fwkElem.Loaded += FrameworkElement_Loaded;
            }

            void UIElement_IsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
            {
                if (sender != element)
                    return;
                element.IsVisibleChanged -= UIElement_IsVisibleChanged;
                Focus();
            }

            void FrameworkElement_Loaded(object? sender, RoutedEventArgs e)
            {
                if (sender != element)
                    return;
                var fwkElem = (FrameworkElement)element;
                fwkElem.Loaded -= FrameworkElement_Loaded;
                Focus();
            }

            void Focus()
            {
                element.Focus();
                calledAfterFocus?.Invoke();
            }
        }
    }
}

namespace dnSpy.Contracts.ETW
{
    [EventSource(Name = "dnSpy")]
    public sealed class DnSpyEventSource : EventSource
    {
        public static readonly DnSpyEventSource Log = new DnSpyEventSource();
        DnSpyEventSource() { }
        [Event(1)] public void StartupStart() => WriteEvent(1);
        [Event(2)] public void StartupStop() => WriteEvent(2);
        [Event(3)] public void SaveDocumentsStart() => WriteEvent(3);
        [Event(4)] public void SaveDocumentsStop() => WriteEvent(4);
        [Event(5)] public void CompileStart() => WriteEvent(5);
        [Event(6)] public void CompileStop() => WriteEvent(6);
        [Event(7)] public void ExportToProjectStart() => WriteEvent(7);
        [Event(8)] public void ExportToProjectStop() => WriteEvent(8);
        [Event(9)] public void OpenFromGACStart() => WriteEvent(9);
        [Event(10)] public void OpenFromGACStop() => WriteEvent(10);
        [Event(11)] public void ShowDocumentTabContentStart() => WriteEvent(11);
        [Event(12)] public void ShowDocumentTabContentStop() => WriteEvent(12);
        [Event(13)] public void EditCodePatchModuleStart(string Filename) => WriteEvent(13, Filename);
        [Event(14)] public void EditCodePatchModuleStop(string Filename) => WriteEvent(14, Filename);
    }
}

namespace dnSpy.Contracts.BackgroundImage
{
    public static class BackgroundImageOptionDefinitionConstants
    {
        public const double AttrOrder_Default = 1000000;
        public const double AttrOrder_DocumentViewer = AttrOrder_Default + 1000;
        public const double AttrOrder_Repl = AttrOrder_Default + 2000;
        public const double AttrOrder_CodeEditor = AttrOrder_Default + 3000;
        public const double AttrOrder_Logger = AttrOrder_Default + 4000;
        public const double AttrOrder_HexEditor = AttrOrder_Default + 100000000;
        public const double AttrOrder_HexEditorDebuggerMemory = AttrOrder_Default + 5000;
        public const double UIOrder_DocumentViewer = -1000;
        public const double UIOrder_Repl = 1000;
        public const double UIOrder_CodeEditor = 2000;
        public const double UIOrder_Logger = 3000;
        public const double UIOrder_HexEditor = 4000;
        public const double UIOrder_HexEditorDebuggerMemory = 5000;
    }

    public sealed class DefaultImageSettings
    {
        public string[]? Images { get; set; }
        public Stretch? Stretch { get; set; }
        public StretchDirection? StretchDirection { get; set; }
        public double? Opacity { get; set; }
        public double? HorizontalOffset { get; set; }
        public double? VerticalOffset { get; set; }
        public double? LeftMarginWidthPercent { get; set; }
        public double? RightMarginWidthPercent { get; set; }
        public double? TopMarginHeightPercent { get; set; }
        public double? BottomMarginHeightPercent { get; set; }
        public double? MaxHeight { get; set; }
        public double? MaxWidth { get; set; }
        public double? Zoom { get; set; }
        public ImagePlacement? ImagePlacement { get; set; }
        public bool? IsRandom { get; set; }
        public bool? IsEnabled { get; set; }
        public TimeSpan? Interval { get; set; }
    }

    public interface IBackgroundImageOptionDefinition
    {
        string Id { get; }
        string DisplayName { get; }
        double UIOrder { get; }
        bool UserVisible { get; }
        DefaultImageSettings? GetDefaultImageSettings();
        bool IsSupported(ITextView textView);
        bool IsSupported(HexView hexView);
    }

    public interface IBackgroundImageOptionDefinitionMetadata
    {
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportBackgroundImageOptionDefinitionAttribute : ExportAttribute, IBackgroundImageOptionDefinitionMetadata
    {
        public ExportBackgroundImageOptionDefinitionAttribute(double order)
            : base(typeof(IBackgroundImageOptionDefinition)) => Order = order;
        public double Order { get; }
    }

    public enum ImagePlacement
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight,
        Top,
        Left,
        Right,
        Bottom,
        Center,
    }
}

namespace dnSpy.Contracts.Decompiler
{
    [Flags]
    public enum FindByTextPositionOptions
    {
        None = 0,
        SameMethod = 0x00000001,
        OuterMostStatement = 0x00000002,
    }

    public interface IMethodDebugService
    {
        int Count { get; }
        IList<MethodSourceStatement> FindByTextPosition(int textPosition, FindByTextPositionOptions options = FindByTextPositionOptions.None);
        MethodSourceStatement? FindByCodeOffset(MethodDef method, uint codeOffset);
        MethodSourceStatement? FindByCodeOffset(ModuleTokenId token, uint codeOffset);
        MethodDebugInfo? TryGetMethodDebugInfo(MethodDef method);
        MethodDebugInfo? TryGetMethodDebugInfo(ModuleTokenId token);
        IEnumerable<MethodSourceStatement> GetStatementsByTextSpan(Span span);
    }

    internal static class MethodDebugServiceConstants
    {
        public static readonly object MethodDebugServiceKey = new object();
    }

    public static class MethodDebugServiceExtensions
    {
        public static IMethodDebugService GetMethodDebugService(this IDocumentViewer? self) =>
            self.TryGetMethodDebugService() ?? EmptyMethodDebugService.Instance;

        public static IMethodDebugService? TryGetMethodDebugService(this IDocumentViewer? self)
        {
            if (self is null)
                return null;
            // Classic IDocumentViewer implementations expose GetContentData(object); our minimal
            // contract interface does not declare it, so probe by reflection when present.
            try
            {
                var method = self.GetType().GetMethod("GetContentData", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(object) }, null);
                if (method is not null)
                    return method.Invoke(self, new object[] { MethodDebugServiceConstants.MethodDebugServiceKey }) as IMethodDebugService;
            }
            catch (Exception)
            {
            }
            return null;
        }

        sealed class EmptyMethodDebugService : IMethodDebugService
        {
            public static readonly EmptyMethodDebugService Instance = new EmptyMethodDebugService();
            public int Count => 0;
            public IList<MethodSourceStatement> FindByTextPosition(int textPosition, FindByTextPositionOptions options) => Array.Empty<MethodSourceStatement>();
            public MethodSourceStatement? FindByCodeOffset(ModuleTokenId token, uint codeOffset) => null;
            public MethodSourceStatement? FindByCodeOffset(MethodDef method, uint codeOffset) => null;
            public MethodDebugInfo? TryGetMethodDebugInfo(ModuleTokenId token) => null;
            public MethodDebugInfo? TryGetMethodDebugInfo(MethodDef method) => null;
            public IEnumerable<MethodSourceStatement> GetStatementsByTextSpan(Span span) => Array.Empty<MethodSourceStatement>();
        }
    }
}
