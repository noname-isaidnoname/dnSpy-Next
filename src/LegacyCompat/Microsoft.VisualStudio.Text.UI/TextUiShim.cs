// GPLv3-compatible shim for Microsoft.VisualStudio.Text.UI (15.0.0.0).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace Microsoft.VisualStudio.Text.Editor
{
    public struct CaretPosition
    {
        private VirtualSnapshotPoint bufferPosition;
        private PositionAffinity affinity;
        private IMappingPoint mappingPoint;

        public SnapshotPoint BufferPosition => bufferPosition.Position;
        public IMappingPoint Point => mappingPoint;
        public PositionAffinity Affinity => affinity;
        public VirtualSnapshotPoint VirtualBufferPosition => bufferPosition;
        public int VirtualSpaces => bufferPosition.VirtualSpaces;

        public CaretPosition(VirtualSnapshotPoint bufferPosition, IMappingPoint mappingPoint, PositionAffinity caretAffinity)
        {
            this.bufferPosition = bufferPosition;
            this.mappingPoint = mappingPoint ?? throw new ArgumentNullException(nameof(mappingPoint));
            affinity = caretAffinity;
        }
        public CaretPosition(SnapshotPoint bufferPosition, IMappingPoint mappingPoint)
            : this(new VirtualSnapshotPoint(bufferPosition), mappingPoint, PositionAffinity.Predecessor) { }
        public CaretPosition(VirtualSnapshotPoint bufferPosition, IMappingPoint mappingPoint)
            : this(bufferPosition, mappingPoint, PositionAffinity.Predecessor) { }

        public override int GetHashCode() => bufferPosition.GetHashCode() ^ affinity.GetHashCode();
        public override bool Equals(object? obj) => obj is CaretPosition other && other == this;
        public static bool operator ==(CaretPosition left, CaretPosition right) =>
            left.bufferPosition == right.bufferPosition && left.affinity == right.affinity;
        public static bool operator !=(CaretPosition left, CaretPosition right) => !(left == right);
        public override string ToString() => affinity == PositionAffinity.Predecessor ? "|" + bufferPosition : bufferPosition + "|";
    }

    public class CaretPositionChangedEventArgs : EventArgs
    {
        public ITextView TextView { get; }
        public CaretPosition OldPosition { get; }
        public CaretPosition NewPosition { get; }
        public CaretPositionChangedEventArgs(ITextView textView, CaretPosition oldPosition, CaretPosition newPosition)
        {
            TextView = textView;
            OldPosition = oldPosition;
            NewPosition = newPosition;
        }
    }

    public interface ITextCaret
    {
        ITextViewLine? ContainingTextViewLine { get; }
        double Left { get; }
        double Width { get; }
        double Right { get; }
        double Top { get; }
        double Height { get; }
        double Bottom { get; }
        CaretPosition Position { get; }
        bool OverwriteMode { get; }
        bool InVirtualSpace { get; }
        bool IsHidden { get; set; }
        event EventHandler<CaretPositionChangedEventArgs> PositionChanged;
        void EnsureVisible();
        CaretPosition MoveTo(ITextViewLine textLine, double xCoordinate);
        CaretPosition MoveTo(ITextViewLine textLine, double xCoordinate, bool captureHorizontalPosition);
        CaretPosition MoveTo(ITextViewLine textLine);
        CaretPosition MoveTo(SnapshotPoint bufferPosition);
        CaretPosition MoveTo(SnapshotPoint bufferPosition, PositionAffinity caretAffinity);
        CaretPosition MoveTo(SnapshotPoint bufferPosition, PositionAffinity caretAffinity, bool captureHorizontalPosition);
        CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition);
        CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition, PositionAffinity caretAffinity);
        CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition, PositionAffinity caretAffinity, bool captureHorizontalPosition);
        CaretPosition MoveToPreferredCoordinates();
        CaretPosition MoveToNextCaretPosition();
        CaretPosition MoveToPreviousCaretPosition();
    }

    public enum TextSelectionMode { Stream, Box }

    public interface ITextSelection
    {
        ITextView TextView { get; }
        NormalizedSnapshotSpanCollection SelectedSpans { get; }
        ReadOnlyCollection<VirtualSnapshotSpan> VirtualSelectedSpans { get; }
        VirtualSnapshotSpan StreamSelectionSpan { get; }
        TextSelectionMode Mode { get; set; }
        bool IsReversed { get; }
        bool IsEmpty { get; }
        bool IsActive { get; set; }
        bool ActivationTracksFocus { get; set; }
        VirtualSnapshotPoint ActivePoint { get; }
        VirtualSnapshotPoint AnchorPoint { get; }
        VirtualSnapshotPoint Start { get; }
        VirtualSnapshotPoint End { get; }
        event EventHandler SelectionChanged;
        void Select(SnapshotSpan selectionSpan, bool isReversed);
        void Select(VirtualSnapshotPoint anchorPoint, VirtualSnapshotPoint activePoint);
        VirtualSnapshotSpan? GetSelectionOnTextViewLine(ITextViewLine line);
        void Clear();
    }

    public interface ITextViewRoleSet : IEnumerable<string>
    {
        bool Contains(string textViewRole);
        bool ContainsAll(IEnumerable<string> textViewRoles);
        bool ContainsAny(IEnumerable<string> textViewRoles);
        ITextViewRoleSet UnionWith(ITextViewRoleSet roleSet);
    }

    public sealed class TextViewRoleSet : ITextViewRoleSet
    {
        private readonly HashSet<string> roles;
        public TextViewRoleSet(IEnumerable<string> roles) => this.roles = new HashSet<string>(roles ?? Array.Empty<string>(), StringComparer.Ordinal);
        public bool Contains(string textViewRole) => textViewRole is not null && roles.Contains(textViewRole);
        public bool ContainsAll(IEnumerable<string> textViewRoles) => textViewRoles is not null && textViewRoles.All(Contains);
        public bool ContainsAny(IEnumerable<string> textViewRoles) => textViewRoles is not null && textViewRoles.Any(Contains);
        public ITextViewRoleSet UnionWith(ITextViewRoleSet roleSet) =>
            roleSet is null ? this : new TextViewRoleSet(roles.Concat(roleSet));
        public IEnumerator<string> GetEnumerator() => roles.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public override string ToString() => string.Join(",", roles);
    }

    public sealed class TextViewRoleAttribute : MultipleBaseMetadataAttribute
    {
        public string TextViewRoles { get; }
        public string Role => TextViewRoles;
        public TextViewRoleAttribute(string role)
        {
            if (string.IsNullOrEmpty(role))
                throw new ArgumentNullException(nameof(role));
            TextViewRoles = role;
        }
    }

    public class ViewState
    {
        public double ViewportLeft { get; private set; }
        public double ViewportTop { get; private set; }
        public double ViewportWidth { get; private set; }
        public double ViewportHeight { get; private set; }
        public double ViewportRight => ViewportLeft + ViewportWidth;
        public double ViewportBottom => ViewportTop + ViewportHeight;
        public ITextSnapshot VisualSnapshot { get; private set; }
        public ITextSnapshot EditSnapshot { get; private set; }

        public ViewState(ITextView view, double effectiveViewportWidth, double effectiveViewportHeight)
        {
            if (view is null) throw new ArgumentNullException(nameof(view));
            ViewportLeft = view.ViewportLeft;
            ViewportTop = view.ViewportTop;
            ViewportWidth = effectiveViewportWidth;
            ViewportHeight = effectiveViewportHeight;
            VisualSnapshot = view.VisualSnapshot;
            EditSnapshot = view.TextSnapshot;
        }
        public ViewState(ITextView view) : this(view, view?.ViewportWidth ?? 0.0, view?.ViewportHeight ?? 0.0) { }
    }

    public class TextViewLayoutChangedEventArgs : EventArgs
    {
        public ViewState OldViewState { get; }
        public ViewState NewViewState { get; }
        public bool HorizontalTranslation => OldViewState.ViewportLeft != NewViewState.ViewportLeft;
        public bool VerticalTranslation => OldViewState.ViewportTop != NewViewState.ViewportTop;
        public ITextSnapshot OldSnapshot => OldViewState.EditSnapshot;
        public ITextSnapshot NewSnapshot => NewViewState.EditSnapshot;
        public ReadOnlyCollection<ITextViewLine> NewOrReformattedLines { get; }
        public ReadOnlyCollection<ITextViewLine> TranslatedLines { get; }
        public NormalizedSnapshotSpanCollection NewOrReformattedSpans => GetSpans(NewOrReformattedLines);
        public NormalizedSnapshotSpanCollection TranslatedSpans => GetSpans(TranslatedLines);
        private static NormalizedSnapshotSpanCollection GetSpans(IList<ITextViewLine> lines)
        {
            if (lines.Count > 0)
                return new NormalizedSnapshotSpanCollection(lines[0].Snapshot, lines.Select(l => l.ExtentIncludingLineBreak.Span));
            return NormalizedSnapshotSpanCollection.Empty;
        }
        public TextViewLayoutChangedEventArgs(ViewState oldState, ViewState newState, IList<ITextViewLine> newOrReformattedLines, IList<ITextViewLine> translatedLines)
        {
            OldViewState = oldState ?? throw new ArgumentNullException(nameof(oldState));
            NewViewState = newState ?? throw new ArgumentNullException(nameof(newState));
            NewOrReformattedLines = new ReadOnlyCollection<ITextViewLine>(new List<ITextViewLine>(newOrReformattedLines ?? throw new ArgumentNullException(nameof(newOrReformattedLines))));
            TranslatedLines = new ReadOnlyCollection<ITextViewLine>(new List<ITextViewLine>(translatedLines ?? throw new ArgumentNullException(nameof(translatedLines))));
        }
    }

    public class MouseHoverEventArgs : EventArgs
    {
        public ITextView View { get; }
        public int Position { get; }
        public IMappingPoint TextPosition { get; }
        public MouseHoverEventArgs(ITextView view, int position, IMappingPoint textPosition)
        {
            View = view ?? throw new ArgumentNullException(nameof(view));
            if (position < 0 || position > view.TextSnapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(position));
            Position = position;
            TextPosition = textPosition ?? throw new ArgumentNullException(nameof(textPosition));
        }
    }

    public class TextViewCreatedEventArgs : EventArgs
    {
        public ITextView TextView { get; }
        public TextViewCreatedEventArgs(ITextView textView) =>
            TextView = textView ?? throw new ArgumentNullException(nameof(textView));
    }

    public enum EnsureSpanVisibleOptions
    {
        ShowStart = 1,
        MinimumScroll = 2,
        AlwaysCenter = 4,
        None = 0
    }

    public enum ViewRelativePosition { Top, Bottom }
    public enum ScrollDirection { Up, Down }

    [Flags]
    public enum WordWrapStyles
    {
        None = 0,
        WordWrap = 1,
        VisibleGlyphs = 2,
        AutoIndent = 4
    }

    public interface IViewScroller
    {
        void ScrollViewportVerticallyByPixels(double distanceToScroll);
        void ScrollViewportVerticallyByLine(ScrollDirection direction);
        void ScrollViewportVerticallyByLines(ScrollDirection direction, int count);
        bool ScrollViewportVerticallyByPage(ScrollDirection direction);
        void ScrollViewportHorizontallyByPixels(double distanceToScroll);
        void EnsureSpanVisible(SnapshotSpan span);
        void EnsureSpanVisible(SnapshotSpan span, EnsureSpanVisibleOptions options);
        void EnsureSpanVisible(VirtualSnapshotSpan span, EnsureSpanVisibleOptions options);
    }

    public interface ITextView : IPropertyOwner
    {
        bool InLayout { get; }
        IViewScroller ViewScroller { get; }
        ITextViewLineCollection TextViewLines { get; }
        ITextCaret Caret { get; }
        ITextSelection Selection { get; }
        ITrackingSpan? ProvisionalTextHighlight { get; set; }
        ITextViewRoleSet Roles { get; }
        ITextBuffer TextBuffer { get; }
        IBufferGraph BufferGraph { get; }
        ITextSnapshot TextSnapshot { get; }
        ITextSnapshot VisualSnapshot { get; }
        ITextViewModel TextViewModel { get; }
        ITextDataModel TextDataModel { get; }
        double MaxTextRightCoordinate { get; }
        double ViewportLeft { get; set; }
        double ViewportTop { get; }
        double ViewportRight { get; }
        double ViewportBottom { get; }
        double ViewportWidth { get; }
        double ViewportHeight { get; }
        double LineHeight { get; }
        bool IsClosed { get; }
        IEditorOptions Options { get; }
        bool IsMouseOverViewOrAdornments { get; }
        bool HasAggregateFocus { get; }
        event EventHandler<TextViewLayoutChangedEventArgs> LayoutChanged;
        event EventHandler ViewportLeftChanged;
        event EventHandler ViewportHeightChanged;
        event EventHandler ViewportWidthChanged;
        event EventHandler<MouseHoverEventArgs> MouseHover;
        event EventHandler Closed;
        event EventHandler LostAggregateFocus;
        event EventHandler GotAggregateFocus;
        void DisplayTextLineContainingBufferPosition(SnapshotPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo);
        void DisplayTextLineContainingBufferPosition(SnapshotPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo, double? viewportWidthOverride, double? viewportHeightOverride);
        SnapshotSpan GetTextElementSpan(SnapshotPoint point);
        void Close();
        void QueueSpaceReservationStackRefresh();
        ITextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition);
    }

    public interface ITextViewLineCollection : IList<ITextViewLine>
    {
        ITextViewLine? FirstVisibleLine { get; }
        ITextViewLine? LastVisibleLine { get; }
        SnapshotSpan FormattedSpan { get; }
        bool IsValid { get; }
        bool ContainsBufferPosition(SnapshotPoint bufferPosition);
        bool IntersectsBufferSpan(SnapshotSpan bufferSpan);
        ITextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition);
        ITextViewLine? GetTextViewLineContainingYCoordinate(double y);
        Collection<ITextViewLine> GetTextViewLinesIntersectingSpan(SnapshotSpan bufferSpan);
        SnapshotSpan GetTextElementSpan(SnapshotPoint bufferPosition);
        TextBounds GetCharacterBounds(SnapshotPoint bufferPosition);
        Collection<TextBounds> GetNormalizedTextBounds(SnapshotSpan bufferSpan);
        int GetIndexOfTextLine(ITextViewLine textLine);
    }

    public interface ITextViewModel : IPropertyOwner, IDisposable
    {
        ITextDataModel DataModel { get; }
        ITextBuffer DataBuffer { get; }
        ITextBuffer EditBuffer { get; }
        ITextBuffer VisualBuffer { get; }
        bool IsPointInVisualBuffer(SnapshotPoint editBufferPoint, PositionAffinity affinity);
        SnapshotPoint GetNearestPointInVisualBuffer(SnapshotPoint editBufferPoint);
        SnapshotPoint GetNearestPointInVisualSnapshot(SnapshotPoint editBufferPoint, ITextSnapshot targetVisualSnapshot, PointTrackingMode trackingMode);
    }

    public interface ITextViewMargin : IDisposable
    {
        double MarginSize { get; }
        bool Enabled { get; }
        ITextViewMargin? GetTextViewMargin(string marginName);
    }

    public interface IVerticalFractionMap
    {
        ITextView TextView { get; }
        event EventHandler MappingChanged;
        double GetFractionAtBufferPosition(SnapshotPoint bufferPosition);
        SnapshotPoint GetBufferPositionAtFraction(double fraction);
    }

    public interface IScrollMap : IVerticalFractionMap
    {
        bool AreElisionsExpanded { get; }
        double Start { get; }
        double End { get; }
        double ThumbSize { get; }
        double GetCoordinateAtBufferPosition(SnapshotPoint bufferPosition);
        SnapshotPoint GetBufferPositionAtCoordinate(double coordinate);
    }

    public interface IScrollMapFactoryService
    {
        IScrollMap Create(ITextView textView);
        IScrollMap Create(ITextView textView, bool areElisionsExpanded);
    }

    public interface IVerticalScrollBar
    {
        IScrollMap Map { get; }
        double ThumbHeight { get; }
        double TrackSpanTop { get; }
        double TrackSpanBottom { get; }
        double TrackSpanHeight { get; }
        event EventHandler TrackSpanChanged;
        double GetYCoordinateOfBufferPosition(SnapshotPoint bufferPosition);
        double GetYCoordinateOfScrollMapPosition(double scrollMapPosition);
        SnapshotPoint GetBufferPositionOfYCoordinate(double y);
    }

    public static class DefaultTextViewHostOptions
    {
        public static readonly EditorOptionKey<bool> VerticalScrollBarId = new EditorOptionKey<bool>("TextViewHost/VerticalScrollBar");
        public const string VerticalScrollBarName = "TextViewHost/VerticalScrollBar";
        public static readonly EditorOptionKey<bool> HorizontalScrollBarId = new EditorOptionKey<bool>("TextViewHost/HorizontalScrollBar");
        public const string HorizontalScrollBarName = "TextViewHost/HorizontalScrollBar";
        public static readonly EditorOptionKey<bool> GlyphMarginId = new EditorOptionKey<bool>("TextViewHost/GlyphMargin");
        public const string GlyphMarginName = "TextViewHost/GlyphMargin";
        public static readonly EditorOptionKey<bool> SuggestionMarginId = new EditorOptionKey<bool>("TextViewHost/SuggestionMargin");
        public const string SuggestionMarginName = "TextViewHost/SuggestionMargin";
        public static readonly EditorOptionKey<bool> SelectionMarginId = new EditorOptionKey<bool>("TextViewHost/SelectionMargin");
        public const string SelectionMarginName = "TextViewHost/SelectionMargin";
        public static readonly EditorOptionKey<bool> LineNumberMarginId = new EditorOptionKey<bool>("TextViewHost/LineNumberMargin");
        public const string LineNumberMarginName = "TextViewHost/LineNumberMargin";
        public static readonly EditorOptionKey<bool> ChangeTrackingId = new EditorOptionKey<bool>("TextViewHost/ChangeTracking");
        public const string ChangeTrackingName = "TextViewHost/ChangeTracking";
        public static readonly EditorOptionKey<bool> OutliningMarginId = new EditorOptionKey<bool>("TextViewHost/OutliningMargin");
        public const string OutliningMarginName = "TextViewHost/OutliningMargin";
        public static readonly EditorOptionKey<bool> ZoomControlId = new EditorOptionKey<bool>("TextViewHost/ZoomControl");
        public const string ZoomControlName = "TextViewHost/ZoomControl";
        public static readonly EditorOptionKey<bool> IsInContrastModeId = new EditorOptionKey<bool>("TextViewHost/IsInContrastMode");
        public const string IsInContrastModeName = "TextViewHost/IsInContrastMode";
        public static readonly EditorOptionKey<bool> ShowScrollBarAnnotationsOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowScrollBarAnnotationsOption");
        public static readonly EditorOptionKey<bool> ShowEnhancedScrollBarOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowEnhancedScrollBar");
        public static readonly EditorOptionKey<bool> ShowChangeTrackingMarginOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowChangeTracking");
        public static readonly EditorOptionKey<double> ChangeTrackingMarginWidthOptionId = new EditorOptionKey<double>("OverviewMargin/ChangeTrackingWidth");
        public static readonly EditorOptionKey<bool> ShowPreviewOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowPreview");
        public static readonly EditorOptionKey<int> PreviewSizeOptionId = new EditorOptionKey<int>("OverviewMargin/PreviewSize");
        public static readonly EditorOptionKey<bool> ShowCaretPositionOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowCaretPosition");
        public static readonly EditorOptionKey<bool> SourceImageMarginEnabledOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowSourceImageMargin");
        public static readonly EditorOptionKey<double> SourceImageMarginWidthOptionId = new EditorOptionKey<double>("OverviewMargin/SourceImageMarginWidth");
        public static readonly EditorOptionKey<bool> ShowMarksOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowMarks");
        public static readonly EditorOptionKey<bool> ShowErrorsOptionId = new EditorOptionKey<bool>("OverviewMargin/ShowErrors");
        public static readonly EditorOptionKey<double> MarkMarginWidthOptionId = new EditorOptionKey<double>("OverviewMargin/MarkMarginWidth");
        public static readonly EditorOptionKey<double> ErrorMarginWidthOptionId = new EditorOptionKey<double>("OverviewMargin/ErrorMarginWidth");
    }

    public static class DefaultTextViewOptions
    {
        public static readonly EditorOptionKey<bool> CutOrCopyBlankLineIfNoSelectionId = new EditorOptionKey<bool>("TextView/CutOrCopyBlankLineIfNoSelection");
        public const string CutOrCopyBlankLineIfNoSelectionName = "TextView/CutOrCopyBlankLineIfNoSelection";
        public static readonly EditorOptionKey<bool> ViewProhibitUserInputId = new EditorOptionKey<bool>("TextView/ProhibitUserInput");
        public const string ViewProhibitUserInputName = "TextView/ProhibitUserInput";
        public static readonly EditorOptionKey<WordWrapStyles> WordWrapStyleId = new EditorOptionKey<WordWrapStyles>("TextView/WordWrapStyle");
        public const string WordWrapStyleName = "TextView/WordWrapStyle";
        public static readonly EditorOptionKey<bool> UseVirtualSpaceId = new EditorOptionKey<bool>("TextView/UseVirtualSpace");
        public const string UseVirtualSpaceName = "TextView/UseVirtualSpace";
        public static readonly EditorOptionKey<int> IndentSizeId = new EditorOptionKey<int>("Tabs/IndentSize");
        public const string IndentSizeName = "Tabs/IndentSize";
        public static readonly EditorOptionKey<int> TabSizeId = new EditorOptionKey<int>("Tabs/TabSize");
        public const string TabSizeName = "Tabs/TabSize";
        public static readonly EditorOptionKey<bool> IsViewportLeftClippedId = new EditorOptionKey<bool>("TextView/IsViewportLeftClipped");
        public const string IsViewportLeftClippedName = "TextView/IsViewportLeftClipped";
        public static readonly EditorOptionKey<bool> OverwriteModeId = new EditorOptionKey<bool>("TextView/OverwriteMode");
        public const string OverwriteModeName = "TextView/OverwriteMode";
        public static readonly EditorOptionKey<bool> AutoScrollId = new EditorOptionKey<bool>("TextView/AutoScroll");
        public const string AutoScrollName = "TextView/AutoScroll";
        public static readonly EditorOptionKey<bool> UseVisibleWhitespaceId = new EditorOptionKey<bool>("TextView/UseVisibleWhitespace");
        public const string UseVisibleWhitespaceName = "TextView/UseVisibleWhitespace";
        public static readonly EditorOptionKey<bool> ShowBlockStructureId = new EditorOptionKey<bool>("TextView/ShowBlockStructure");
        public const string ShowBlockStructureName = "TextView/ShowBlockStructure";
        public static readonly EditorOptionKey<bool> ProduceScreenReaderFriendlyTextId = new EditorOptionKey<bool>("TextView/ProduceScreenReaderFriendlyText");
        public const string ProduceScreenReaderFriendlyTextName = "TextView/ProduceScreenReaderFriendlyText";
        public static readonly EditorOptionKey<bool> OutliningUndoOptionId = new EditorOptionKey<bool>("TextView/OutliningUndo");
        public const string OutliningUndoOptionName = "TextView/OutliningUndo";
        public static readonly EditorOptionKey<bool> DisplayUrlsAsHyperlinksId = new EditorOptionKey<bool>("TextView/DisplayUrlsAsHyperlinks");
        public const string DisplayUrlsAsHyperlinksName = "TextView/DisplayUrlsAsHyperlinks";
        public static readonly EditorOptionKey<bool> DragDropEditingId = new EditorOptionKey<bool>("TextView/DragDrop");
        public const string DragDropEditingName = "TextView/DragDrop";
        public static readonly EditorOptionKey<bool> BraceCompletionEnabledOptionId = new EditorOptionKey<bool>("BraceCompletion/Enabled");
        public const string BraceCompletionEnabledOptionName = "BraceCompletion/Enabled";
    }

    public interface ITextViewModelProvider
    {
        ITextViewModel CreateTextViewModel(ITextDataModel dataModel, ITextViewRoleSet roles);
    }

    public interface ITextViewConnectionListener
    {
        void SubjectBuffersConnected(ITextView textView, ConnectionReason reason, Collection<ITextBuffer> subjectBuffers);
        void SubjectBuffersDisconnected(ITextView textView, ConnectionReason reason, Collection<ITextBuffer> subjectBuffers);
    }

    public interface ITextViewCreationListener
    {
        void TextViewCreated(ITextView textView);
    }

    public enum ConnectionReason
    {
        DocumentOpened,
        DocumentClosed,
        TextViewGotAggregateFocus,
        TextViewLostAggregateFocus,
        ContentTypeChanged,
        BufferChanged
    }

    public static class PredefinedTextViewRoles
    {
        public const string Document = "DOCUMENT";
        public const string Interactive = "INTERACTIVE";
        public const string Editable = "EDITABLE";
        public const string Structured = "STRUCTURED";
        public const string Zoomable = "ZOOMABLE";
        public const string Graphical = "GRAPHICAL";
        public const string PrimaryDocument = "PRIMARYDOCUMENT";
        public const string Debug = "DEBUG";
        public const string Analyzable = "ANALYZABLE";
        public const string Projection = "PROJECTION";
    }

    public static class PredefinedMarginNames
    {
        public const string VerticalScrollBar = "VerticalScrollBar";
        public const string HorizontalScrollBar = "HorizontalScrollBar";
        public const string Left = "Left";
        public const string Right = "Right";
        public const string Top = "Top";
        public const string Bottom = "Bottom";
        public const string LineNumber = "LineNumber";
        public const string Glyph = "Glyph";
        public const string Selection = "Selection";
        public const string ZoomControl = "ZoomControl";
        public const string Spacer = "Spacer";
        public const string BottomRightCorner = "BottomRightCorner";
    }
}

namespace Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods
{
    public static class TextViewHostOptionExtensions
    {
        private static IEditorOptions Require(IEditorOptions options) => options ?? throw new ArgumentNullException(nameof(options));
        public static bool IsVerticalScrollBarEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.VerticalScrollBarId);
        public static bool IsHorizontalScrollBarEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.HorizontalScrollBarId);
        public static bool IsGlyphMarginEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.GlyphMarginId);
        public static bool IsSelectionMarginEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.SelectionMarginId);
        public static bool IsLineNumberMarginEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.LineNumberMarginId);
        public static bool IsChangeTrackingEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.ChangeTrackingId);
        public static bool IsOutliningMarginEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.OutliningMarginId);
        public static bool IsZoomControlEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.ZoomControlId);
        public static bool IsInContrastMode(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewHostOptions.IsInContrastModeId);
    }

    public static class TextViewOptionExtensions
    {
        private static IEditorOptions Require(IEditorOptions options) => options ?? throw new ArgumentNullException(nameof(options));
        public static bool IsVirtualSpaceEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.UseVirtualSpaceId);
        public static bool IsOverwriteModeEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.OverwriteModeId);
        public static bool IsAutoScrollEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.AutoScrollId);
        public static WordWrapStyles WordWrapStyle(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.WordWrapStyleId);
        public static bool IsVisibleWhitespaceEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.UseVisibleWhitespaceId);
        public static bool DoesViewProhibitUserInput(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.ViewProhibitUserInputId);
        public static bool IsOutliningUndoEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.OutliningUndoOptionId);
        public static bool IsDragDropEditingEnabled(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.DragDropEditingId);
        public static bool IsViewportLeftClipped(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.IsViewportLeftClippedId);
        public static int TabSize(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.TabSizeId) is var n && n > 0 ? n : 4;
        public static int IndentSize(this IEditorOptions options) => Require(options).GetOptionValue(DefaultTextViewOptions.IndentSizeId) is var n && n > 0 ? n : 4;
    }
}

namespace Microsoft.VisualStudio.Text.Formatting
{
    public struct LineTransform
    {
        private readonly double topSpace, bottomSpace, verticalScale, right;
        public double TopSpace => topSpace;
        public double BottomSpace => bottomSpace;
        public double VerticalScale => verticalScale;
        public double Right => right;
        public LineTransform(double verticalScale) : this(0, 0, verticalScale, 0) { }
        public LineTransform(double topSpace, double bottomSpace, double verticalScale) : this(topSpace, bottomSpace, verticalScale, 0) { }
        public LineTransform(double topSpace, double bottomSpace, double verticalScale, double right)
        {
            if (double.IsNaN(topSpace)) throw new ArgumentOutOfRangeException(nameof(topSpace));
            if (double.IsNaN(bottomSpace)) throw new ArgumentOutOfRangeException(nameof(bottomSpace));
            if (verticalScale <= 0.0 || double.IsNaN(verticalScale)) throw new ArgumentOutOfRangeException(nameof(verticalScale));
            if (right < 0.0 || double.IsNaN(right)) throw new ArgumentOutOfRangeException(nameof(right));
            this.topSpace = topSpace;
            this.bottomSpace = bottomSpace;
            this.verticalScale = verticalScale;
            this.right = right;
        }
        public static LineTransform Combine(LineTransform transform1, LineTransform transform2) =>
            new LineTransform(Math.Max(transform1.TopSpace, transform2.TopSpace), Math.Max(transform1.BottomSpace, transform2.BottomSpace),
                transform1.VerticalScale * transform2.VerticalScale, Math.Max(transform1.Right, transform2.Right));
        public override int GetHashCode() => HashCode.Combine(topSpace, bottomSpace, verticalScale, right);
        public override bool Equals(object? obj) => obj is LineTransform lt && this == lt;
        public static bool operator ==(LineTransform a, LineTransform b) =>
            a.topSpace == b.topSpace && a.bottomSpace == b.bottomSpace && a.verticalScale == b.verticalScale && a.right == b.right;
        public static bool operator !=(LineTransform a, LineTransform b) => !(a == b);
    }

    public struct TextBounds
    {
        private readonly double leading, top, bidiWidth, height, textTop, textHeight;
        public double Leading => leading;
        public double Top => top;
        public double TextTop => textTop;
        public double Width => Math.Abs(bidiWidth);
        public double Height => height;
        public double TextHeight => textHeight;
        public double Trailing => leading + bidiWidth;
        public double Bottom => top + height;
        public double TextBottom => textTop + textHeight;
        public double Left => bidiWidth >= 0 ? leading : leading + bidiWidth;
        public double Right => bidiWidth >= 0 ? leading + bidiWidth : leading;
        public bool IsRightToLeft => bidiWidth < 0;
        public TextBounds(double leading, double top, double bidiWidth, double height, double textTop, double textHeight)
        {
            if (double.IsNaN(leading)) throw new ArgumentOutOfRangeException(nameof(leading));
            if (double.IsNaN(top)) throw new ArgumentOutOfRangeException(nameof(top));
            if (double.IsNaN(bidiWidth)) throw new ArgumentOutOfRangeException(nameof(bidiWidth));
            if (double.IsNaN(height) || height < 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (double.IsNaN(textTop)) throw new ArgumentOutOfRangeException(nameof(textTop));
            if (double.IsNaN(textHeight) || textHeight < 0) throw new ArgumentOutOfRangeException(nameof(textHeight));
            this.leading = leading; this.top = top; this.bidiWidth = bidiWidth;
            this.height = height; this.textTop = textTop; this.textHeight = textHeight;
        }
        public override string ToString() => $"[{Leading},{Top},{Trailing},{Bottom}]";
        public override int GetHashCode() => HashCode.Combine(leading, top, bidiWidth, height, textTop, textHeight);
        public override bool Equals(object? obj) => obj is TextBounds b && b == this;
        public static bool operator ==(TextBounds a, TextBounds b) =>
            a.leading == b.leading && a.bidiWidth == b.bidiWidth && a.top == b.top && a.height == b.height && a.textTop == b.textTop && a.textHeight == b.textHeight;
        public static bool operator !=(TextBounds a, TextBounds b) => !(a == b);
    }

    public enum VisibilityState { Unattached, Hidden, PartiallyVisible, FullyVisible }
    public enum TextViewLineChange { None, NewOrReformatted, Translated }

    public interface ITextViewLine
    {
        object IdentityTag { get; }
        ITextSnapshot Snapshot { get; }
        bool IsFirstTextViewLineForSnapshotLine { get; }
        bool IsLastTextViewLineForSnapshotLine { get; }
        double Baseline { get; }
        SnapshotSpan Extent { get; }
        IMappingSpan ExtentAsMappingSpan { get; }
        SnapshotSpan ExtentIncludingLineBreak { get; }
        IMappingSpan ExtentIncludingLineBreakAsMappingSpan { get; }
        SnapshotPoint Start { get; }
        int Length { get; }
        int LengthIncludingLineBreak { get; }
        SnapshotPoint End { get; }
        SnapshotPoint EndIncludingLineBreak { get; }
        int LineBreakLength { get; }
        double Left { get; }
        double Top { get; }
        double Height { get; }
        double TextTop { get; }
        double TextBottom { get; }
        double TextHeight { get; }
        double TextLeft { get; }
        double TextRight { get; }
        double TextWidth { get; }
        double Width { get; }
        double Bottom { get; }
        double Right { get; }
        double EndOfLineWidth { get; }
        double VirtualSpaceWidth { get; }
        bool IsValid { get; }
        LineTransform LineTransform { get; }
        LineTransform DefaultLineTransform { get; }
        VisibilityState VisibilityState { get; }
        double DeltaY { get; }
        TextViewLineChange Change { get; }
        SnapshotPoint? GetBufferPositionFromXCoordinate(double xCoordinate, bool textOnly);
        SnapshotPoint? GetBufferPositionFromXCoordinate(double xCoordinate);
        VirtualSnapshotPoint GetVirtualBufferPositionFromXCoordinate(double xCoordinate);
        VirtualSnapshotPoint GetInsertionBufferPositionFromXCoordinate(double xCoordinate);
        bool ContainsBufferPosition(SnapshotPoint bufferPosition);
        SnapshotSpan GetTextElementSpan(SnapshotPoint bufferPosition);
        TextBounds GetCharacterBounds(SnapshotPoint bufferPosition);
        TextBounds GetCharacterBounds(VirtualSnapshotPoint bufferPosition);
        TextBounds GetExtendedCharacterBounds(SnapshotPoint bufferPosition);
        TextBounds GetExtendedCharacterBounds(VirtualSnapshotPoint bufferPosition);
        TextBounds? GetAdornmentBounds(object identityTag);
        Collection<TextBounds> GetNormalizedTextBounds(SnapshotSpan bufferSpan);
        bool IntersectsBufferSpan(SnapshotSpan bufferSpan);
        ReadOnlyCollection<object> GetAdornmentTags(object providerTag);
    }
}

namespace Microsoft.VisualStudio.Text.Classification
{
    public interface IViewClassifierAggregatorService
    {
        IClassifier GetClassifier(ITextView textView);
    }
}

namespace Microsoft.VisualStudio.Text.Tagging
{
    public interface ITextMarkerTag : ITag
    {
        string Type { get; }
    }

    public class TextMarkerTag : ITextMarkerTag
    {
        public string Type { get; private set; }
        public TextMarkerTag(string type) => Type = type ?? throw new ArgumentNullException(nameof(type));
    }

    public interface IViewTaggerProvider
    {
        ITagger<T> CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag;
    }

    public interface IViewTagAggregatorFactoryService
    {
        ITagAggregator<T> CreateTagAggregator<T>(ITextView textView) where T : ITag;
        ITagAggregator<T> CreateTagAggregator<T>(ITextView textView, TagAggregatorOptions options) where T : ITag;
    }
}

namespace Microsoft.VisualStudio.Text.Adornments
{
    [Flags]
    public enum PopupStyles
    {
        None = 0,
        DismissOnMouseLeaveText = 4,
        DismissOnMouseLeaveTextOrContent = 8,
        PositionLeftOrRight = 0x10,
        PreferLeftOrTopPosition = 0x20,
        RightOrBottomJustify = 0x40,
        PositionClosest = 0x80
    }
}

namespace Microsoft.VisualStudio.Text.Operations
{
    public interface IEditorOperations
    {
        bool CanPaste { get; }
        bool CanDelete { get; }
        bool CanCut { get; }
        ITextView TextView { get; }
        IEditorOptions Options { get; }
        ITrackingSpan? ProvisionalCompositionSpan { get; }
        string SelectedText { get; }
        void SelectAndMoveCaret(VirtualSnapshotPoint anchorPoint, VirtualSnapshotPoint activePoint);
        void SelectAndMoveCaret(VirtualSnapshotPoint anchorPoint, VirtualSnapshotPoint activePoint, TextSelectionMode selectionMode);
        void SelectAndMoveCaret(VirtualSnapshotPoint anchorPoint, VirtualSnapshotPoint activePoint, TextSelectionMode selectionMode, EnsureSpanVisibleOptions? scrollOptions);
        void MoveToNextCharacter(bool extendSelection);
        void MoveToPreviousCharacter(bool extendSelection);
        void MoveToNextWord(bool extendSelection);
        void MoveToPreviousWord(bool extendSelection);
        void MoveLineUp(bool extendSelection);
        void MoveLineDown(bool extendSelection);
        void PageUp(bool extendSelection);
        void PageDown(bool extendSelection);
        void MoveToEndOfLine(bool extendSelection);
        void MoveToStartOfLine(bool extendSelection);
        void MoveToHome(bool extendSelection);
        void GotoLine(int lineNumber);
        void MoveToStartOfDocument(bool extendSelection);
        void MoveToEndOfDocument(bool extendSelection);
        void MoveCurrentLineToTop();
        void MoveCurrentLineToBottom();
        void MoveToStartOfLineAfterWhiteSpace(bool extendSelection);
        void MoveToStartOfNextLineAfterWhiteSpace(bool extendSelection);
        void MoveToStartOfPreviousLineAfterWhiteSpace(bool extendSelection);
        void MoveToLastNonWhiteSpaceCharacter(bool extendSelection);
        void MoveToTopOfView(bool extendSelection);
        void MoveToBottomOfView(bool extendSelection);
        void SwapCaretAndAnchor();
        bool Backspace();
        bool DeleteWordToRight();
        bool DeleteWordToLeft();
        bool DeleteToEndOfLine();
        bool DeleteToBeginningOfLine();
        bool DeleteBlankLines();
        bool DeleteHorizontalWhiteSpace();
        bool InsertNewLine();
        bool OpenLineAbove();
        bool OpenLineBelow();
        bool Indent();
        bool Unindent();
        bool IncreaseLineIndent();
        bool DecreaseLineIndent();
        bool InsertText(string text);
        bool InsertTextAsBox(string text, out VirtualSnapshotPoint boxStart, out VirtualSnapshotPoint boxEnd);
        bool InsertProvisionalText(string text);
        bool Delete();
        bool DeleteFullLine();
        bool ReplaceSelection(string text);
        bool TransposeCharacter();
        bool TransposeLine();
        bool TransposeWord();
        bool MakeLowercase();
        bool MakeUppercase();
        bool ToggleCase();
        bool Capitalize();
        bool ReplaceText(Span replaceSpan, string text);
        int ReplaceAllMatches(string searchText, string replaceText, bool matchCase, bool matchWholeWord, bool useRegularExpressions);
        bool InsertFile(string filePath);
        bool Tabify();
        bool Untabify();
        bool ConvertSpacesToTabs();
        bool ConvertTabsToSpaces();
        bool NormalizeLineEndings(string replacement);
        void SelectCurrentWord();
        void SelectEnclosing();
        void SelectFirstChild();
        void SelectNextSibling(bool extendSelection);
        void SelectPreviousSibling(bool extendSelection);
        void SelectLine(ITextViewLine viewLine, bool extendSelection);
        void SelectAll();
        void ExtendSelection(int newEnd);
        void MoveCaret(ITextViewLine textLine, double horizontalOffset, bool extendSelection);
        void ResetSelection();
        bool CopySelection();
        bool CutSelection();
        bool Paste();
        bool CutFullLine();
        void ScrollUpAndMoveCaretIfNecessary();
        void ScrollDownAndMoveCaretIfNecessary();
        void ScrollPageUp();
        void ScrollPageDown();
        void ScrollColumnLeft();
        void ScrollColumnRight();
        void ScrollLineBottom();
        void ScrollLineTop();
        void ScrollLineCenter();
        void AddBeforeTextBufferChangePrimitive();
        void AddAfterTextBufferChangePrimitive();
        void ZoomIn();
        void ZoomOut();
        void ZoomTo(double zoomLevel);
        string GetWhitespaceForVirtualSpace(VirtualSnapshotPoint point);
    }

    public interface IEditorOperations2 : IEditorOperations
    {
        bool MoveSelectedLinesUp();
        bool MoveSelectedLinesDown();
    }

    public interface IEditorOperations3 : IEditorOperations2
    {
        bool InsertFinalNewLine();
        bool TrimTrailingWhiteSpace();
    }
}
