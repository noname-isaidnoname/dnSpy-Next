// GPLv3-compatible classic dnSpy Controls/Settings/Images contract shims (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using dnSpy.Contracts.Images;

namespace dnSpy.Contracts.Controls
{
    public abstract class WindowBase : Window
    {
        protected WindowBase() { }
        public virtual void ClickOK() { Close(); }
        public virtual void ClickCancel() { Close(); }
        protected void okButton_Click(object? sender, RoutedEventArgs e) => ClickOK();
        protected void cancelButton_Click(object? sender, RoutedEventArgs e) => ClickCancel();
    }

    public class MetroWindow : WindowBase
    {
        public static readonly DependencyProperty ShowSystemMenuCommandProperty = DependencyProperty.Register("ShowSystemMenuCommand", typeof(ICommand), typeof(MetroWindow), new PropertyMetadata(null));
        public ICommand? ShowSystemMenuCommand { get; set; }
        public bool IsFullScreen { get; set; }
        public bool IsDebugging { get; set; }
        public bool ShowCloseButton { get; set; } = true;
        public bool ShowMaximizeButton { get; set; } = true;
        public bool ShowMinimizeButton { get; set; } = true;
        public bool ShowMenuButton { get; set; }
        public bool UseResizeBorder { get; set; }
        public ImageReference SystemMenuImage { get; set; }
#pragma warning disable CS0067 // Classic MetroWindow API events are declared for compatibility; the host does not raise them.
        public event EventHandler? IsFullScreenChanged;
        public event EventHandler? WindowDpiChanged;
        public static event EventHandler<MetroWindowCreatedEventArgs>? MetroWindowCreated;
#pragma warning restore CS0067
    }

    public sealed class MetroWindowCreatedEventArgs : EventArgs
    {
        public Window Window { get; }
        public MetroWindowCreatedEventArgs(Window window) => Window = window;
    }
}

namespace dnSpy.Contracts.Controls.ToolWindows
{
    [Flags]
    public enum EditValueFlags { None = 0, SelectText = 1 }

    [Flags]
    public enum EditableValueOptions { None = 0, SingleClick = 1 }

    public sealed class EditableValueTextInfo
    {
        public string Text { get; }
        public EditValueFlags Flags { get; }
        public EditableValueTextInfo(string text, EditValueFlags flags = EditValueFlags.None)
        {
            Text = text ?? string.Empty;
            Flags = flags;
        }
    }

    public sealed class EditCompletedEventArgs : EventArgs
    {
        public string Text { get; }
        public EditCompletedEventArgs(string text) => Text = text;
    }

    public interface IEditableValue
    {
        EditableValueTextInfo GetText();
        void SetText(string text);
        bool CanEdit { get; }
        EditableValueOptions Options { get; }
        bool IsEditingValue { get; set; }
    }

    public sealed class EditableValueImpl : IEditableValue
    {
        private readonly Func<EditableValueTextInfo> _getText;
        private readonly Action<string> _setText;
        private readonly Func<bool> _canEdit;
        private bool _isEditing;
        public EditableValueOptions Options { get; }
        public EditableValueImpl(Func<string> getText, Action<string> setText, Func<bool> canEdit, EditableValueOptions options = EditableValueOptions.None)
            : this(() => new EditableValueTextInfo(getText?.Invoke() ?? string.Empty), setText, canEdit, options) { }
        public EditableValueImpl(Func<EditableValueTextInfo> getText, Action<string> setText, Func<bool> canEdit, EditableValueOptions options = EditableValueOptions.None)
        {
            _getText = getText ?? throw new ArgumentNullException(nameof(getText));
            _setText = setText ?? throw new ArgumentNullException(nameof(setText));
            _canEdit = canEdit ?? (() => true);
            Options = options;
        }
        public EditableValueTextInfo GetText() => _getText();
        public void SetText(string text) => _setText(text);
        public bool CanEdit => _canEdit();
        public bool IsEditingValue { get => _isEditing; set => _isEditing = value; }
    }

    public interface IEditValue
    {
        object? UIObject { get; }
        bool IsKeyboardFocused { get; }
        event EventHandler<EditCompletedEventArgs>? EditCompleted;
    }

    public interface IEditValueProvider
    {
        IEditValue Create(string text, EditValueFlags flags = EditValueFlags.None);
    }

    public sealed class EditValueProviderService
    {
        public IEditValueProvider? Create(string name, string[]? flags) => null;
    }
}

namespace dnSpy.Contracts.Images
{
    public sealed class DsImage : System.Windows.Controls.Image
    {
        static DsImage() { }
        public DsImage() { }
        public static readonly DependencyProperty ImageReferenceProperty = DependencyProperty.Register("ImageReference", typeof(ImageReference), typeof(DsImage), new PropertyMetadata(default(ImageReference)));
        public ImageReference ImageReference
        {
            get => GetValue(ImageReferenceProperty) is ImageReference r ? r : ImageReference.None;
            set => SetValue(ImageReferenceProperty, value);
        }
        public static readonly DependencyProperty BackgroundColorProperty = DependencyProperty.Register("BackgroundColor", typeof(System.Windows.Media.Color?), typeof(DsImage), new PropertyMetadata(null));
        public static System.Windows.Media.Color? GetBackgroundColor(DependencyObject depo) => depo.GetValue(BackgroundColorProperty) is System.Windows.Media.Color c ? c : null;
        public static void SetBackgroundColor(DependencyObject depo, System.Windows.Media.Color? value) => depo.SetValue(BackgroundColorProperty, value);
        public static readonly DependencyProperty BackgroundBrushProperty = DependencyProperty.Register("BackgroundBrush", typeof(System.Windows.Media.Brush), typeof(DsImage), new PropertyMetadata(null));
        public static System.Windows.Media.Brush? GetBackgroundBrush(DependencyObject depo) => depo.GetValue(BackgroundBrushProperty) as System.Windows.Media.Brush;
        public static void SetBackgroundBrush(DependencyObject depo, System.Windows.Media.Brush? value) => depo.SetValue(BackgroundBrushProperty, value);
        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register("Zoom", typeof(double), typeof(DsImage), new PropertyMetadata(0.0));
        public static double GetZoom(DependencyObject depo) => depo.GetValue(ZoomProperty) is double v ? v : 0;
        public static void SetZoom(DependencyObject depo, double value) => depo.SetValue(ZoomProperty, value);
        public static readonly DependencyProperty DpiProperty = DependencyProperty.Register("Dpi", typeof(double), typeof(DsImage), new PropertyMetadata(0.0));
        public static double GetDpi(DependencyObject depo) => depo.GetValue(DpiProperty) is double v ? v : 0;
        public static void SetDpi(DependencyObject depo, double value) => depo.SetValue(DpiProperty, value);
    }
}

namespace dnSpy.Contracts.Settings.Repl
{
    public sealed class ReplOptionsDefinition { }

    public interface IReplOptionsDefinitionMetadata { string? Guid { get; } string? SubGroup { get; } string? Name { get; } }

    [System.ComponentModel.Composition.MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportReplOptionsDefinitionAttribute : System.ComponentModel.Composition.ExportAttribute, IReplOptionsDefinitionMetadata
    {
        public ExportReplOptionsDefinitionAttribute(string guid, string subGroup, string name)
            : base(typeof(ReplOptionsDefinition)) { Guid = guid; SubGroup = subGroup; Name = name; }
        public string? Guid { get; }
        public string? SubGroup { get; }
        public string? Name { get; }
    }
}

namespace dnSpy.Contracts.Settings.HexEditor
{
    public sealed class HexEditorOptionsDefinition { }

    public interface IHexEditorOptionsDefinitionMetadata
    {
        string? Guid { get; }
        string? SubGroup { get; }
        string? Name { get; }
        Type? Type { get; }
        bool EnableColorization { get; }
        bool EnableHighlightCurrentLine { get; }
        bool EnableMouseWheelZoom { get; }
        int EncodingCodePage { get; }
        bool ForceClearTypeIfNeeded { get; }
        bool GlyphMargin { get; }
        int GroupSizeInBytes { get; }
        bool HighlightActiveColumn { get; }
        bool HighlightCurrentValue { get; }
        int HighlightCurrentValueDelayMilliSeconds { get; }
        bool HighlightStructureUnderMouseCursor { get; }
        bool HorizontalScrollBar { get; }
        bool OffsetLowerCaseHex { get; }
        bool RemoveExtraTextLineVerticalPixels { get; }
        bool SelectionMargin { get; }
        bool ShowColumnLines { get; }
        bool ValuesLowerCaseHex { get; }
        bool VerticalScrollBar { get; }
        bool ZoomControl { get; }
        double ZoomLevel { get; }
        dnSpy.Contracts.Hex.HexOffsetFormat HexOffsetFormat { get; }
        dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnLine0 { get; }
        dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnLine1 { get; }
        dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnGroupLine0 { get; }
        dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnGroupLine1 { get; }
    }

    [System.ComponentModel.Composition.MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportHexEditorOptionsDefinitionAttribute : System.ComponentModel.Composition.ExportAttribute, IHexEditorOptionsDefinitionMetadata
    {
        public ExportHexEditorOptionsDefinitionAttribute(string guid, string subGroup, string name, Type type)
            : base(typeof(HexEditorOptionsDefinition)) { Guid = guid; SubGroup = subGroup; Name = name; Type = type; }
        public string? Guid { get; }
        public string? SubGroup { get; }
        public string? Name { get; }
        public Type? Type { get; }
        public bool EnableColorization { get; set; } = true;
        public bool EnableHighlightCurrentLine { get; set; } = true;
        public bool EnableMouseWheelZoom { get; set; } = true;
        public int EncodingCodePage { get; set; } = 65001;
        public bool ForceClearTypeIfNeeded { get; set; }
        public bool GlyphMargin { get; set; } = true;
        public int GroupSizeInBytes { get; set; } = 1;
        public bool HighlightActiveColumn { get; set; } = true;
        public bool HighlightCurrentValue { get; set; } = true;
        public int HighlightCurrentValueDelayMilliSeconds { get; set; } = 100;
        public bool HighlightStructureUnderMouseCursor { get; set; } = true;
        public bool HorizontalScrollBar { get; set; } = true;
        public bool OffsetLowerCaseHex { get; set; } = true;
        public bool RemoveExtraTextLineVerticalPixels { get; set; }
        public bool SelectionMargin { get; set; } = true;
        public bool ShowColumnLines { get; set; } = true;
        public bool ValuesLowerCaseHex { get; set; } = true;
        public bool VerticalScrollBar { get; set; } = true;
        public bool ZoomControl { get; set; } = true;
        public double ZoomLevel { get; set; } = 1.0;
        public dnSpy.Contracts.Hex.HexOffsetFormat HexOffsetFormat { get; set; }
        public dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnLine0 { get; set; }
        public dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnLine1 { get; set; }
        public dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnGroupLine0 { get; set; }
        public dnSpy.Contracts.Hex.Editor.HexColumnLineKind ColumnGroupLine1 { get; set; }
    }
}
