// GPLv3-compatible shim for Microsoft.VisualStudio.Text.UI.Wpf (15.0.0.0).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace Microsoft.VisualStudio.Text.Classification
{
    public static class Priority
    {
        public const string Default = "Default Priority";
        public const string Low = "Low Priority";
        public const string High = "High Priority";
    }

    public abstract class EditorFormatDefinition
    {
        public const string BackgroundBrushId = "Background";
        public const string ForegroundBrushId = "Foreground";
        public const string BackgroundColorId = "BackgroundColor";
        public const string ForegroundColorId = "ForegroundColor";

        public Color? ForegroundColor { get; protected set; }
        public Color? BackgroundColor { get; protected set; }
        public Brush? BackgroundBrush { get; protected set; }
        public Brush? ForegroundBrush { get; protected set; }
        public bool? ForegroundCustomizable { get; protected set; }
        public bool? BackgroundCustomizable { get; protected set; }
        public string? DisplayName { get; protected set; }

        public ResourceDictionary CreateResourceDictionary() => CreateResourceDictionaryFromDefinition();

        protected virtual ResourceDictionary CreateResourceDictionaryFromDefinition()
        {
            var dict = new ResourceDictionary();
            Brush? fg = ForegroundBrush;
            Brush? bg = BackgroundBrush;
            if (ForegroundColor.HasValue)
            {
                dict[ForegroundColorId] = ForegroundColor.Value;
                fg ??= new SolidColorBrush(ForegroundColor.Value);
            }
            if (BackgroundColor.HasValue)
            {
                dict[BackgroundColorId] = BackgroundColor.Value;
                bg ??= new SolidColorBrush(BackgroundColor.Value);
            }
            if (fg is not null) dict[ForegroundBrushId] = fg;
            if (bg is not null) dict[BackgroundBrushId] = bg;
            if (DisplayName is not null) dict["DisplayName"] = DisplayName;
            return dict;
        }
    }

    public abstract class ClassificationFormatDefinition : EditorFormatDefinition
    {
        public const string IsBoldId = "IsBold";
        public const string IsItalicId = "IsItalic";
        public const string FontHintingSizeId = "FontHintingSize";
        public const string FontRenderingSizeId = "FontRenderingSize";
        public const string TextEffectsId = "TextEffects";
        public const string TextDecorationsId = "TextDecorations";
        public const string TypefaceId = "Typeface";
        public const string ForegroundOpacityId = "ForegroundOpacity";
        public const string BackgroundOpacityId = "BackgroundOpacity";
        public const double DefaultBackgroundOpacity = 0.8;
        public const double DefaultHighContrastBackgroundOpacity = 0.5;
        public const string CultureInfoId = "CultureInfo";

        public CultureInfo? CultureInfo { get; protected set; }
        public double? FontHintingSize { get; protected set; }
        public double? FontRenderingSize { get; protected set; }
        public TextEffectCollection? TextEffects { get; protected set; }
        public TextDecorationCollection? TextDecorations { get; protected set; }
        public Typeface? FontTypeface { get; protected set; }
        public double? ForegroundOpacity { get; protected set; }
        public double? BackgroundOpacity { get; protected set; }
        public bool? IsBold { get; protected set; }
        public bool? IsItalic { get; protected set; }

        protected override ResourceDictionary CreateResourceDictionaryFromDefinition()
        {
            var res = base.CreateResourceDictionaryFromDefinition();
            if (ForegroundOpacity.HasValue) res[ForegroundOpacityId] = ForegroundOpacity.Value;
            if (BackgroundOpacity.HasValue) res[BackgroundOpacityId] = BackgroundOpacity.Value;
            if (IsBold.HasValue) res[IsBoldId] = IsBold.Value;
            if (IsItalic.HasValue) res[IsItalicId] = IsItalic.Value;
            if (FontTypeface is not null) res[TypefaceId] = FontTypeface;
            if (FontRenderingSize.HasValue) res[FontRenderingSizeId] = FontRenderingSize.Value;
            if (FontHintingSize.HasValue) res[FontHintingSizeId] = FontHintingSize.Value;
            if (TextDecorations is not null) res[TextDecorationsId] = TextDecorations;
            if (TextEffects is not null) res[TextEffectsId] = TextEffects;
            if (CultureInfo is not null) res[CultureInfoId] = CultureInfo;
            return res;
        }
    }

    public abstract class MarkerFormatDefinition : EditorFormatDefinition
    {
        public const string ZOrderId = "MarkerFormatDefinition/ZOrderId";
        public const string FillId = "MarkerFormatDefinition/FillId";
        public const string BorderId = "MarkerFormatDefinition/BorderId";
        protected int ZOrder { get; set; }
        protected Brush? Fill { get; set; }
        protected object? Border { get; set; }
        public Brush? BorderBrush { get; set; }

        protected override ResourceDictionary CreateResourceDictionaryFromDefinition()
        {
            var res = base.CreateResourceDictionaryFromDefinition();
            if (Fill is not null) res[FillId] = Fill;
            if (Border is not null) res[BorderId] = Border;
            if (BorderBrush is not null) res[BorderId] = BorderBrush;
            res[ZOrderId] = ZOrder;
            return res;
        }
    }

    public sealed class UserVisibleAttribute : SingletonBaseMetadataAttribute
    {
        public bool UserVisible { get; }
        public UserVisibleAttribute(bool userVisible) => UserVisible = userVisible;
    }

    public interface IClassificationFormatMap
    {
        ReadOnlyCollection<IClassificationType> CurrentPriorityOrder { get; }
        TextFormattingRunProperties DefaultTextProperties { get; set; }
        bool IsInBatchUpdate { get; }
        event EventHandler<EventArgs> ClassificationFormatMappingChanged;
        TextFormattingRunProperties GetTextProperties(IClassificationType classificationType);
        TextFormattingRunProperties GetExplicitTextProperties(IClassificationType classificationType);
        string GetEditorFormatMapKey(IClassificationType classificationType);
        void AddExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties);
        void AddExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties, IClassificationType priority);
        void SetTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties);
        void SetExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties);
        void SwapPriorities(IClassificationType firstType, IClassificationType secondType);
        void BeginBatchUpdate();
        void EndBatchUpdate();
    }

    public interface IClassificationFormatMapService
    {
        IClassificationFormatMap GetClassificationFormatMap(ITextView textView);
        IClassificationFormatMap GetClassificationFormatMap(string category);
    }

    public interface IEditorFormatMap
    {
        bool IsInBatchUpdate { get; }
        event EventHandler<FormatItemsEventArgs> FormatMappingChanged;
        ResourceDictionary GetProperties(string key);
        void AddProperties(string key, ResourceDictionary properties);
        void SetProperties(string key, ResourceDictionary properties);
        void BeginBatchUpdate();
        void EndBatchUpdate();
    }

    public interface IEditorFormatMapService
    {
        IEditorFormatMap GetEditorFormatMap(ITextView view);
        IEditorFormatMap GetEditorFormatMap(string category);
    }

    public class FormatItemsEventArgs : EventArgs
    {
        public ReadOnlyCollection<string> ChangedItems { get; }
        public FormatItemsEventArgs(ReadOnlyCollection<string> items) =>
            ChangedItems = items ?? throw new ArgumentNullException(nameof(items));
    }
}

namespace Microsoft.VisualStudio.Text.Formatting
{
    public sealed class TextFormattingRunProperties : TextRunProperties
    {
        private readonly Brush? backgroundBrush;
        private readonly Brush? foregroundBrush;
        private readonly double? fontRenderingEmSize;
        private readonly double? fontHintingEmSize;
        private readonly System.Windows.TextDecorationCollection? textDecorations;
        private readonly TextEffectCollection? textEffects;
        private readonly Typeface? typeface;
        private readonly CultureInfo? cultureInfo;
        private readonly bool? bold;
        private readonly bool? italic;
        private readonly double? foregroundOpacity;
        private readonly double? backgroundOpacity;

        private TextFormattingRunProperties(Brush? foreground, Brush? background, Typeface? typeface, double? size, double? hintingSize,
            System.Windows.TextDecorationCollection? textDecorations, TextEffectCollection? textEffects, CultureInfo? cultureInfo,
            bool? bold, bool? italic, double? foregroundOpacity, double? backgroundOpacity)
        {
            foregroundBrush = foreground;
            this.backgroundBrush = background;
            this.typeface = typeface;
            fontRenderingEmSize = size;
            fontHintingEmSize = hintingSize;
            this.textDecorations = textDecorations;
            this.textEffects = textEffects;
            this.cultureInfo = cultureInfo;
            this.bold = bold;
            this.italic = italic;
            this.foregroundOpacity = foregroundOpacity;
            this.backgroundOpacity = backgroundOpacity;
        }

        public static readonly TextFormattingRunProperties Empty = new TextFormattingRunProperties(null, null, null, null, null, null, null, null, null, null, null, null);

        public new Brush BackgroundBrush => backgroundBrush ?? System.Windows.Media.Brushes.Transparent;
        public new CultureInfo CultureInfo => cultureInfo ?? CultureInfo.CurrentCulture;
        public new double FontHintingEmSize => fontHintingEmSize ?? 16.0;
        public new double FontRenderingEmSize => fontRenderingEmSize ?? 16.0;
        public new Brush ForegroundBrush => foregroundBrush ?? System.Windows.Media.Brushes.Transparent;
        public bool Italic => italic.HasValue && italic.Value;
        public bool Bold => bold.HasValue && bold.Value;
        public double ForegroundOpacity => foregroundOpacity ?? 1.0;
        public double BackgroundOpacity => backgroundOpacity ?? 1.0;
        public new System.Windows.TextDecorationCollection TextDecorations => textDecorations ?? new System.Windows.TextDecorationCollection();
        public new TextEffectCollection TextEffects => textEffects ?? new TextEffectCollection();
        public new Typeface? Typeface => typeface;

        public bool BackgroundBrushEmpty => backgroundBrush is null;
        public bool BackgroundOpacityEmpty => !backgroundOpacity.HasValue;
        public bool ForegroundOpacityEmpty => !foregroundOpacity.HasValue;
        public bool BoldEmpty => !bold.HasValue;
        public bool ItalicEmpty => !italic.HasValue;
        public bool CultureInfoEmpty => cultureInfo is null;
        public bool FontHintingEmSizeEmpty => !fontHintingEmSize.HasValue;
        public bool FontRenderingEmSizeEmpty => !fontRenderingEmSize.HasValue;
        public bool ForegroundBrushEmpty => foregroundBrush is null;
        public bool TextDecorationsEmpty => textDecorations is null;
        public bool TextEffectsEmpty => textEffects is null;
        public bool TypefaceEmpty => typeface is null;

        public static TextFormattingRunProperties CreateTextFormattingRunProperties() => Empty;
        public static TextFormattingRunProperties CreateTextFormattingRunProperties(Typeface typeface, double size, Color foreground) =>
            new TextFormattingRunProperties(new SolidColorBrush(foreground), null, typeface, size, null, null, null, null, null, null, null, null);
        public static TextFormattingRunProperties CreateTextFormattingRunProperties(Brush foreground, Brush background, Typeface typeface, double? size, double? hintingSize,
            System.Windows.TextDecorationCollection? textDecorations, TextEffectCollection? textEffects, CultureInfo cultureInfo) =>
            new TextFormattingRunProperties(foreground, background, typeface, size, hintingSize, textDecorations, textEffects, cultureInfo, null, null, null, null);

        public static TextFormattingRunProperties FromResourceDictionary(ResourceDictionary properties)
        {
            if (properties is null) return Empty;
            Brush? fg = properties.TryGetValue("Foreground", out var fgObj) ? fgObj as Brush : null;
            Brush? bg = properties.TryGetValue("Background", out var bgObj) ? bgObj as Brush : null;
            bool? bold = properties.TryGetValue("IsBold", out var bObj) && bObj is bool b ? b : null;
            bool? italic = properties.TryGetValue("IsItalic", out var iObj) && iObj is bool i ? i : null;
            System.Windows.TextDecorationCollection? dec = properties.TryGetValue("TextDecorations", out var dObj) ? dObj as System.Windows.TextDecorationCollection : null;
            TextEffectCollection? eff = properties.TryGetValue("TextEffects", out var eObj) ? eObj as TextEffectCollection : null;
            return new TextFormattingRunProperties(fg, bg, null, null, null, dec, eff, null, bold, italic, null, null);
        }

        public TextFormattingRunProperties SetBackgroundBrush(Brush brush) => new TextFormattingRunProperties(foregroundBrush, brush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetForegroundBrush(Brush brush) => new TextFormattingRunProperties(brush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetBold(bool isBold) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, isBold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetItalic(bool isItalic) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, isItalic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetTypeface(Typeface tf) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, tf, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetFontRenderingEmSize(double size) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, size, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetFontHintingEmSize(double size) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, size, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetTextDecorations(System.Windows.TextDecorationCollection decorations) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, decorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetTextEffects(TextEffectCollection effects) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, effects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetCultureInfo(CultureInfo info) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, info, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties SetForegroundOpacity(double opacity) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, opacity, backgroundOpacity);
        public TextFormattingRunProperties SetBackgroundOpacity(double opacity) => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, opacity);
        public TextFormattingRunProperties SetForeground(Color color) => SetForegroundBrush(new SolidColorBrush(color));
        public TextFormattingRunProperties SetBackground(Color color) => SetBackgroundBrush(new SolidColorBrush(color));
        public TextFormattingRunProperties ClearBackgroundBrush() => new TextFormattingRunProperties(foregroundBrush, null, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearForegroundBrush() => new TextFormattingRunProperties(null, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearTypeface() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, null, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearTextDecorations() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, null, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearTextEffects() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, null, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearCultureInfo() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, null, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearBold() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, null, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearItalic() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, null, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearFontRenderingEmSize() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, null, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearFontHintingEmSize() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, null, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, backgroundOpacity);
        public TextFormattingRunProperties ClearForegroundOpacity() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, null, backgroundOpacity);
        public TextFormattingRunProperties ClearBackgroundOpacity() => new TextFormattingRunProperties(foregroundBrush, backgroundBrush, typeface, fontRenderingEmSize, fontHintingEmSize, textDecorations, textEffects, cultureInfo, bold, italic, foregroundOpacity, null);
        public bool ForegroundBrushSame(Brush brush) => ReferenceEquals(foregroundBrush, brush) || Equals(foregroundBrush, brush);
        public bool BackgroundBrushSame(Brush brush) => ReferenceEquals(backgroundBrush, brush) || Equals(backgroundBrush, brush);
    }

    public interface IWpfTextViewLine : ITextViewLine
    {
        Rect VisibleArea { get; }
        ReadOnlyCollection<TextLine> TextLines { get; }
        TextRunProperties GetCharacterFormatting(SnapshotPoint bufferPosition);
    }
}

namespace Microsoft.VisualStudio.Text.Editor
{
    public class DefaultWpfViewOptions
    {
        public static readonly EditorOptionKey<bool> EnableHighlightCurrentLineId = new EditorOptionKey<bool>("Adornments/HighlightCurrentLine/Enable");
        public const string EnableHighlightCurrentLineName = "Adornments/HighlightCurrentLine/Enable";
        public static readonly EditorOptionKey<bool> EnableSimpleGraphicsId = new EditorOptionKey<bool>("Graphics/Simple/Enable");
        public const string EnableSimpleGraphicsName = "Graphics/Simple/Enable";
        public static readonly EditorOptionKey<bool> UseReducedOpacityForHighContrastOptionId = new EditorOptionKey<bool>("UseReducedOpacityForHighContrast");
        public const string UseReducedOpacityForHighContrastOptionName = "UseReducedOpacityForHighContrast";
        public static readonly EditorOptionKey<bool> EnableMouseWheelZoomId = new EditorOptionKey<bool>("TextView/MouseWheelZoom");
        public const string EnableMouseWheelZoomName = "TextView/MouseWheelZoom";
        public static readonly EditorOptionKey<string> AppearanceCategory = new EditorOptionKey<string>("Appearance/Category");
        public const string AppearanceCategoryName = "Appearance/Category";
        public static readonly EditorOptionKey<double> ZoomLevelId = new EditorOptionKey<double>("TextView/ZoomLevel");
        public const string ZoomLevelName = "TextView/ZoomLevel";
    }

    public interface IWpfTextView : ITextView
    {
        FrameworkElement VisualElement { get; }
        Brush Background { get; set; }
        new IWpfTextViewLineCollection TextViewLines { get; }
        double ZoomLevel { get; set; }
        event EventHandler<BackgroundBrushChangedEventArgs> BackgroundBrushChanged;
        event EventHandler<ZoomLevelChangedEventArgs> ZoomLevelChanged;
        IAdornmentLayer GetAdornmentLayer(string name);
        ISpaceReservationManager GetSpaceReservationManager(string name);
        new IWpfTextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition);
    }

    public class BackgroundBrushChangedEventArgs : EventArgs
    {
        public Brush NewBackgroundBrush { get; }
        public BackgroundBrushChangedEventArgs(Brush newBackgroundBrush) =>
            NewBackgroundBrush = newBackgroundBrush ?? throw new ArgumentNullException(nameof(newBackgroundBrush));
    }

    public class ZoomLevelChangedEventArgs : EventArgs
    {
        public double NewZoomLevel { get; }
        public Transform ZoomTransform { get; }
        public ZoomLevelChangedEventArgs(double newZoomLevel, Transform transform)
        {
            NewZoomLevel = newZoomLevel;
            ZoomTransform = transform;
        }
    }

    public interface IWpfTextViewLineCollection : ITextViewLineCollection
    {
        ReadOnlyCollection<IWpfTextViewLine> WpfTextViewLines { get; }
        new IWpfTextViewLine this[int index] { get; }
        new IWpfTextViewLine? FirstVisibleLine { get; }
        new IWpfTextViewLine? LastVisibleLine { get; }
        Geometry? GetTextMarkerGeometry(SnapshotSpan bufferSpan);
        Geometry? GetTextMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding);
        Geometry? GetLineMarkerGeometry(SnapshotSpan bufferSpan);
        Geometry? GetLineMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding);
        Geometry? GetMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding);
        Geometry? GetMarkerGeometry(SnapshotSpan bufferSpan);
        new IWpfTextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition);
    }

    public interface IWpfTextViewMargin : ITextViewMargin
    {
        FrameworkElement VisualElement { get; }
    }

    public interface IWpfTextViewMarginProvider
    {
        IWpfTextViewMargin CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer);
    }

    public interface IWpfTextViewCreationListener
    {
        void TextViewCreated(IWpfTextView textView);
    }

    public interface IWpfTextViewHost
    {
        bool IsClosed { get; }
        IWpfTextView TextView { get; }
        System.Windows.Controls.Control HostControl { get; }
        event EventHandler Closed;
        void Close();
        IWpfTextViewMargin? GetTextViewMargin(string marginName);
    }

    public interface ITextEditorFactoryService
    {
        ITextViewRoleSet NoRoles { get; }
        ITextViewRoleSet AllPredefinedRoles { get; }
        ITextViewRoleSet DefaultRoles { get; }
        event EventHandler<TextViewCreatedEventArgs> TextViewCreated;
        IWpfTextView CreateTextView(ITextViewModel viewModel, ITextViewRoleSet roles, IEditorOptions parentOptions);
        IWpfTextView CreateTextView(ITextDataModel dataModel, ITextViewRoleSet roles, IEditorOptions parentOptions);
        IWpfTextView CreateTextView(ITextBuffer textBuffer, ITextViewRoleSet roles, IEditorOptions parentOptions);
        IWpfTextView CreateTextView(ITextBuffer textBuffer, ITextViewRoleSet roles);
        IWpfTextView CreateTextView(ITextBuffer textBuffer);
        IWpfTextView CreateTextView();
        IWpfTextViewHost CreateTextViewHost(IWpfTextView wpfTextView, bool setFocus);
        ITextViewRoleSet CreateTextViewRoleSet(IEnumerable<string> roles);
        ITextViewRoleSet CreateTextViewRoleSet(params string[] roles);
    }

    public interface IAdornmentLayerElement
    {
        SnapshotSpan? VisualSpan { get; }
        AdornmentPositioningBehavior Behavior { get; }
        UIElement Adornment { get; }
        object Tag { get; }
        AdornmentRemovedCallback RemovedCallback { get; }
    }

    public enum AdornmentPositioningBehavior { OwnerControlled, ViewportRelative, TextRelative }
    public delegate void AdornmentRemovedCallback(object tag, UIElement element);

    public interface IAdornmentLayer
    {
        IWpfTextView TextView { get; }
        bool IsEmpty { get; }
        double Opacity { get; set; }
        ReadOnlyCollection<IAdornmentLayerElement> Elements { get; }
        bool AddAdornment(AdornmentPositioningBehavior behavior, SnapshotSpan? visualSpan, object tag, UIElement adornment, AdornmentRemovedCallback removedCallback);
        bool AddAdornment(SnapshotSpan visualSpan, object tag, UIElement adornment);
        void RemoveAdornment(UIElement adornment);
        void RemoveAdornmentsByTag(object tag);
        void RemoveAdornmentsByVisualSpan(SnapshotSpan visualSpan);
        void RemoveMatchingAdornments(Predicate<IAdornmentLayerElement> match);
        void RemoveMatchingAdornments(SnapshotSpan visualSpan, Predicate<IAdornmentLayerElement> match);
        void RemoveAllAdornments();
    }

    public interface ISpaceReservationAgent
    {
        bool IsMouseOver { get; }
        bool HasFocus { get; }
        event EventHandler LostFocus;
        event EventHandler GotFocus;
        Geometry PositionAndDisplay(Geometry reservedSpace);
        void Hide();
    }

    public interface ISpaceReservationManager
    {
        ReadOnlyCollection<ISpaceReservationAgent> Agents { get; }
        bool IsMouseOver { get; }
        bool HasAggregateFocus { get; }
        event EventHandler<SpaceReservationAgentChangedEventArgs> AgentChanged;
        event EventHandler LostAggregateFocus;
        event EventHandler GotAggregateFocus;
        ISpaceReservationAgent CreatePopupAgent(ITrackingSpan visualSpan, Microsoft.VisualStudio.Text.Adornments.PopupStyles style, UIElement content);
        void UpdatePopupAgent(ISpaceReservationAgent agent, ITrackingSpan visualSpan, Microsoft.VisualStudio.Text.Adornments.PopupStyles styles);
        void AddAgent(ISpaceReservationAgent agent);
        bool RemoveAgent(ISpaceReservationAgent agent);
    }

    public class SpaceReservationAgentChangedEventArgs : EventArgs
    {
        public ISpaceReservationAgent OldAgent { get; }
        public ISpaceReservationAgent NewAgent { get; }
        public SpaceReservationAgentChangedEventArgs(ISpaceReservationAgent oldAgent, ISpaceReservationAgent newAgent)
        {
            OldAgent = oldAgent;
            NewAgent = newAgent;
        }
    }

    public interface IGlyphTag : ITag { }
}
