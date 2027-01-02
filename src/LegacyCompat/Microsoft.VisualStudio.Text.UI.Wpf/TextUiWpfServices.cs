// Working implementations for Microsoft.VisualStudio.Text.UI.Wpf services: format maps, views/hosts,
// editor factory and a default service bundle for the classic extension host.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using WpfBorder = System.Windows.Controls.Border;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace Microsoft.VisualStudio.Text.Editor
{
    internal sealed class BasicMappingPoint : IMappingPoint
    {
        private readonly ITextBuffer buffer;
        private readonly ITextSnapshot originSnapshot;
        private readonly int originPosition;
        private readonly PointTrackingMode mode;

        public ITextBuffer AnchorBuffer => buffer;
        public IBufferGraph BufferGraph { get; }

        public BasicMappingPoint(IBufferGraph graph, ITextBuffer buffer, ITextSnapshot snapshot, int position, PointTrackingMode mode)
        {
            BufferGraph = graph;
            this.buffer = buffer;
            originSnapshot = snapshot;
            originPosition = position;
            this.mode = mode;
        }

        public SnapshotPoint? GetPoint(ITextBuffer targetBuffer, PositionAffinity affinity)
        {
            if (!ReferenceEquals(targetBuffer, buffer)) return null;
            return GetPoint(targetBuffer.CurrentSnapshot, affinity);
        }

        public SnapshotPoint? GetPoint(ITextSnapshot targetSnapshot, PositionAffinity affinity)
        {
            if (!ReferenceEquals(targetSnapshot.TextBuffer, buffer)) return null;
            var p = new SnapshotPoint(originSnapshot, Math.Max(0, Math.Min(originPosition, originSnapshot.Length)));
            return p.TranslateTo(targetSnapshot, mode);
        }

        public SnapshotPoint? GetPoint(Predicate<ITextBuffer> match, PositionAffinity affinity) =>
            match is not null && match(buffer) ? GetPoint(buffer.CurrentSnapshot, affinity) : null;

        public SnapshotPoint? GetInsertionPoint(Predicate<ITextBuffer> match) =>
            match is not null && match(buffer) ? GetPoint(buffer.CurrentSnapshot, PositionAffinity.Successor) : null;
    }

    internal sealed class BasicMappingSpan : IMappingSpan
    {
        public IMappingPoint Start { get; }
        public IMappingPoint End { get; }
        public ITextBuffer AnchorBuffer { get; }
        public IBufferGraph BufferGraph { get; }

        public BasicMappingSpan(IBufferGraph graph, ITextBuffer buffer, ITextSnapshot snapshot, Span span, SpanTrackingMode mode)
        {
            BufferGraph = graph;
            AnchorBuffer = buffer;
            var startMode = mode == SpanTrackingMode.EdgeInclusive || mode == SpanTrackingMode.EdgeNegative ? PointTrackingMode.Negative : PointTrackingMode.Positive;
            var endMode = mode == SpanTrackingMode.EdgeInclusive || mode == SpanTrackingMode.EdgePositive ? PointTrackingMode.Positive : PointTrackingMode.Negative;
            Start = new BasicMappingPoint(graph, buffer, snapshot, span.Start, startMode);
            End = new BasicMappingPoint(graph, buffer, snapshot, span.End, endMode);
        }

        public NormalizedSnapshotSpanCollection GetSpans(ITextBuffer targetBuffer) =>
            ReferenceEquals(targetBuffer, AnchorBuffer) ? GetSpans(targetBuffer.CurrentSnapshot) : NormalizedSnapshotSpanCollection.Empty;

        public NormalizedSnapshotSpanCollection GetSpans(ITextSnapshot targetSnapshot)
        {
            if (!ReferenceEquals(targetSnapshot.TextBuffer, AnchorBuffer)) return NormalizedSnapshotSpanCollection.Empty;
            var s = Start.GetPoint(targetSnapshot, PositionAffinity.Predecessor);
            var e = End.GetPoint(targetSnapshot, PositionAffinity.Successor);
            if (!s.HasValue || !e.HasValue || e.Value.Position < s.Value.Position) return NormalizedSnapshotSpanCollection.Empty;
            return new NormalizedSnapshotSpanCollection(new SnapshotSpan(s.Value, e.Value));
        }

        public NormalizedSnapshotSpanCollection GetSpans(Predicate<ITextBuffer> match) =>
            match is not null && match(AnchorBuffer) ? GetSpans(AnchorBuffer.CurrentSnapshot) : NormalizedSnapshotSpanCollection.Empty;
    }

    internal sealed class BasicBufferGraph : IBufferGraph
    {
        public ITextBuffer TopBuffer { get; }
        public event EventHandler<GraphBuffersChangedEventArgs>? GraphBuffersChanged;
        public event EventHandler<GraphBufferContentTypeChangedEventArgs>? GraphBufferContentTypeChanged;

        public BasicBufferGraph(ITextBuffer buffer) => TopBuffer = buffer ?? throw new ArgumentNullException(nameof(buffer));

        public IMappingPoint CreateMappingPoint(SnapshotPoint point, PointTrackingMode trackingMode) =>
            new BasicMappingPoint(this, TopBuffer, point.Snapshot, point.Position, trackingMode);
        public IMappingSpan CreateMappingSpan(SnapshotSpan span, SpanTrackingMode trackingMode) =>
            new BasicMappingSpan(this, TopBuffer, span.Snapshot, span.Span, trackingMode);
        public SnapshotPoint? MapDownToBuffer(SnapshotPoint position, PointTrackingMode trackingMode, ITextBuffer targetBuffer, PositionAffinity affinity) =>
            ReferenceEquals(targetBuffer, TopBuffer) ? new BasicMappingPoint(this, TopBuffer, position.Snapshot, position.Position, trackingMode).GetPoint(targetBuffer, affinity) : null;
        public SnapshotPoint? MapDownToSnapshot(SnapshotPoint position, PointTrackingMode trackingMode, ITextSnapshot targetSnapshot, PositionAffinity affinity) =>
            ReferenceEquals(targetSnapshot.TextBuffer, TopBuffer) ? new BasicMappingPoint(this, TopBuffer, position.Snapshot, position.Position, trackingMode).GetPoint(targetSnapshot, affinity) : null;
        public SnapshotPoint? MapDownToFirstMatch(SnapshotPoint position, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match, PositionAffinity affinity) =>
            match is not null && match(TopBuffer.CurrentSnapshot) ? new BasicMappingPoint(this, TopBuffer, position.Snapshot, position.Position, trackingMode).GetPoint(TopBuffer.CurrentSnapshot, affinity) : null;
        public SnapshotPoint? MapDownToInsertionPoint(SnapshotPoint position, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match) =>
            match is not null && match(TopBuffer.CurrentSnapshot) ? new BasicMappingPoint(this, TopBuffer, position.Snapshot, position.Position, trackingMode).GetPoint(TopBuffer.CurrentSnapshot, PositionAffinity.Successor) : null;
        public NormalizedSnapshotSpanCollection MapDownToBuffer(SnapshotSpan span, SpanTrackingMode trackingMode, ITextBuffer targetBuffer) =>
            ReferenceEquals(targetBuffer, TopBuffer) ? new NormalizedSnapshotSpanCollection(span) : NormalizedSnapshotSpanCollection.Empty;
        public NormalizedSnapshotSpanCollection MapDownToSnapshot(SnapshotSpan span, SpanTrackingMode trackingMode, ITextSnapshot targetSnapshot) =>
            ReferenceEquals(targetSnapshot.TextBuffer, TopBuffer) ? new NormalizedSnapshotSpanCollection(span.TranslateTo(targetSnapshot, trackingMode)) : NormalizedSnapshotSpanCollection.Empty;
        public NormalizedSnapshotSpanCollection MapDownToFirstMatch(SnapshotSpan span, SpanTrackingMode trackingMode, Predicate<ITextSnapshot> match) =>
            match is not null && match(TopBuffer.CurrentSnapshot) ? new NormalizedSnapshotSpanCollection(span.TranslateTo(TopBuffer.CurrentSnapshot, trackingMode)) : NormalizedSnapshotSpanCollection.Empty;
        public SnapshotPoint? MapUpToBuffer(SnapshotPoint point, PointTrackingMode trackingMode, PositionAffinity affinity, ITextBuffer targetBuffer) =>
            ReferenceEquals(targetBuffer, TopBuffer) ? new SnapshotPoint(TopBuffer.CurrentSnapshot, Math.Min(point.Position, TopBuffer.CurrentSnapshot.Length)) : null;
        public SnapshotPoint? MapUpToSnapshot(SnapshotPoint point, PointTrackingMode trackingMode, PositionAffinity affinity, ITextSnapshot targetSnapshot) =>
            ReferenceEquals(targetSnapshot.TextBuffer, TopBuffer) ? point.TranslateTo(targetSnapshot, trackingMode) : null;
        public SnapshotPoint? MapUpToFirstMatch(SnapshotPoint point, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match, PositionAffinity affinity) =>
            match is not null && match(TopBuffer.CurrentSnapshot) ? point.TranslateTo(TopBuffer.CurrentSnapshot, trackingMode) : null;
        public NormalizedSnapshotSpanCollection MapUpToBuffer(SnapshotSpan span, SpanTrackingMode trackingMode, ITextBuffer targetBuffer) =>
            ReferenceEquals(targetBuffer, TopBuffer) ? new NormalizedSnapshotSpanCollection(span) : NormalizedSnapshotSpanCollection.Empty;
        public NormalizedSnapshotSpanCollection MapUpToSnapshot(SnapshotSpan span, SpanTrackingMode trackingMode, ITextSnapshot targetSnapshot) =>
            ReferenceEquals(targetSnapshot.TextBuffer, TopBuffer) ? new NormalizedSnapshotSpanCollection(span.TranslateTo(targetSnapshot, trackingMode)) : NormalizedSnapshotSpanCollection.Empty;
        public NormalizedSnapshotSpanCollection MapUpToFirstMatch(SnapshotSpan span, SpanTrackingMode trackingMode, Predicate<ITextSnapshot> match) =>
            match is not null && match(TopBuffer.CurrentSnapshot) ? new NormalizedSnapshotSpanCollection(span.TranslateTo(TopBuffer.CurrentSnapshot, trackingMode)) : NormalizedSnapshotSpanCollection.Empty;

        internal void RaiseContentTypeChanged(ITextBuffer buffer, IContentType before, IContentType after) =>
            GraphBufferContentTypeChanged?.Invoke(this, new GraphBufferContentTypeChangedEventArgs(buffer, before, after));
        internal void RaiseBuffersChanged() =>
            GraphBuffersChanged?.Invoke(this, new GraphBuffersChangedEventArgs(Array.Empty<ITextBuffer>(), Array.Empty<ITextBuffer>(), Array.Empty<ITextBuffer>()));
    }

    internal sealed class BasicTextDataModel : ITextDataModel
    {
        private readonly ITextBuffer buffer;
        public IContentType ContentType => buffer.ContentType;
        public ITextBuffer DocumentBuffer => buffer;
        public ITextBuffer DataBuffer => buffer;
        public event EventHandler<TextDataModelContentTypeChangedEventArgs>? ContentTypeChanged;
        public BasicTextDataModel(ITextBuffer buffer)
        {
            this.buffer = buffer;
            buffer.ContentTypeChanged += (_, e) => ContentTypeChanged?.Invoke(this, new TextDataModelContentTypeChangedEventArgs(e.BeforeContentType, e.AfterContentType));
        }
    }

    internal sealed class BasicTextViewModel : ITextViewModel
    {
        private readonly ITextBuffer buffer;
        public ITextDataModel DataModel { get; }
        public ITextBuffer DataBuffer => buffer;
        public ITextBuffer EditBuffer => buffer;
        public ITextBuffer VisualBuffer => buffer;
        public PropertyCollection Properties { get; } = new PropertyCollection();
        public BasicTextViewModel(ITextBuffer buffer)
        {
            this.buffer = buffer;
            DataModel = new BasicTextDataModel(buffer);
        }
        public bool IsPointInVisualBuffer(SnapshotPoint editBufferPoint, PositionAffinity affinity) => true;
        public SnapshotPoint GetNearestPointInVisualBuffer(SnapshotPoint editBufferPoint) => editBufferPoint;
        public SnapshotPoint GetNearestPointInVisualSnapshot(SnapshotPoint editBufferPoint, ITextSnapshot targetVisualSnapshot, PointTrackingMode trackingMode) =>
            editBufferPoint.TranslateTo(targetVisualSnapshot, trackingMode);
        public void Dispose() { }
    }

    public sealed class TextCaret : ITextCaret
    {
        private readonly WpfTextView view;
        private ITrackingPoint trackingPoint;
        private bool isHidden;
        private CaretPosition lastPosition;

        public TextCaret(WpfTextView view)
        {
            this.view = view;
            trackingPoint = view.TextBuffer.CurrentSnapshot.CreateTrackingPoint(0, PointTrackingMode.Positive);
            lastPosition = MakePosition(0);
        }
        private CaretPosition MakePosition(int position)
        {
            var snap = view.TextBuffer.CurrentSnapshot;
            position = Math.Max(0, Math.Min(position, snap.Length));
            var point = new SnapshotPoint(snap, position);
            return new CaretPosition(new VirtualSnapshotPoint(point), new BasicMappingPoint(view.BufferGraph, view.TextBuffer, snap, position, PointTrackingMode.Positive), PositionAffinity.Predecessor);
        }
        public ITextViewLine? ContainingTextViewLine => view.TextViewLines.GetTextViewLineContainingBufferPosition(Position.BufferPosition);
        public double Left => (Position.BufferPosition.Position - Position.BufferPosition.GetContainingLine().Start.Position) * 8;
        public double Width => 1;
        public double Right => Left + Width;
        public double Top => ContainingTextViewLine?.Top ?? 0;
        public double Height => view.LineHeight;
        public double Bottom => Top + Height;
        public CaretPosition Position => MakePosition(trackingPoint.GetPosition(view.TextBuffer.CurrentSnapshot));
        public bool OverwriteMode => view.Options.GetOptionValue(DefaultTextViewOptions.OverwriteModeId);
        public bool InVirtualSpace => Position.VirtualSpaces > 0;
        public bool IsHidden { get => isHidden; set => isHidden = value; }
        public event EventHandler<CaretPositionChangedEventArgs>? PositionChanged;
        public void EnsureVisible() { }
        private CaretPosition Set(CaretPosition newPos)
        {
            var old = lastPosition;
            trackingPoint = view.TextBuffer.CurrentSnapshot.CreateTrackingPoint(newPos.BufferPosition.Position, PointTrackingMode.Positive);
            lastPosition = newPos;
            PositionChanged?.Invoke(this, new CaretPositionChangedEventArgs(view, old, newPos));
            return newPos;
        }
        public CaretPosition MoveTo(ITextViewLine? textLine, double xCoordinate) => MoveTo(textLine, xCoordinate, false);
        public CaretPosition MoveTo(ITextViewLine? textLine, double xCoordinate, bool captureHorizontalPosition)
        {
            var pos = textLine?.GetBufferPositionFromXCoordinate(xCoordinate) ?? Position.BufferPosition;
            return MoveTo(pos);
        }
        public CaretPosition MoveTo(ITextViewLine? textLine) => MoveTo(textLine?.Start ?? Position.BufferPosition);
        public CaretPosition MoveTo(SnapshotPoint bufferPosition) => Set(MakePosition(bufferPosition.Position));
        public CaretPosition MoveTo(SnapshotPoint bufferPosition, PositionAffinity caretAffinity) => MoveTo(bufferPosition);
        public CaretPosition MoveTo(SnapshotPoint bufferPosition, PositionAffinity caretAffinity, bool captureHorizontalPosition) => MoveTo(bufferPosition);
        public CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition) => Set(MakePosition(bufferPosition.Position.Position));
        public CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition, PositionAffinity caretAffinity) => MoveTo(bufferPosition);
        public CaretPosition MoveTo(VirtualSnapshotPoint bufferPosition, PositionAffinity caretAffinity, bool captureHorizontalPosition) => MoveTo(bufferPosition);
        public CaretPosition MoveToPreferredCoordinates() => Position;
        public CaretPosition MoveToNextCaretPosition()
        {
            var p = Position.BufferPosition;
            return p.Position < view.TextBuffer.CurrentSnapshot.Length ? MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot, p.Position + 1)) : Position;
        }
        public CaretPosition MoveToPreviousCaretPosition()
        {
            var p = Position.BufferPosition;
            return p.Position > 0 ? MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot, p.Position - 1)) : Position;
        }
    }

    public sealed class TextSelection : ITextSelection
    {
        private readonly WpfTextView view;
        private VirtualSnapshotPoint anchor;
        private VirtualSnapshotPoint active;
        private bool isActive = true;
        public ITextView TextView => view;
        public TextSelectionMode Mode { get; set; }
        public bool ActivationTracksFocus { get; set; } = true;
        public bool IsActive { get => isActive; set => isActive = value; }
        public VirtualSnapshotPoint ActivePoint => active.Position.Snapshot is null ? view.Caret.Position.VirtualBufferPosition : Translate(active);
        public VirtualSnapshotPoint AnchorPoint => anchor.Position.Snapshot is null ? view.Caret.Position.VirtualBufferPosition : Translate(anchor);
        private VirtualSnapshotPoint Translate(VirtualSnapshotPoint p)
        {
            var snap = view.TextBuffer.CurrentSnapshot;
            if (ReferenceEquals(p.Position.Snapshot, snap)) return p;
            return p.TranslateTo(snap);
        }
        public VirtualSnapshotPoint Start => IsReversed ? ActivePoint : AnchorPoint;
        public VirtualSnapshotPoint End => IsReversed ? AnchorPoint : ActivePoint;
        public bool IsReversed => ActivePoint < AnchorPoint;
        public bool IsEmpty => Start.Position == End.Position && Start.VirtualSpaces == End.VirtualSpaces;
        public SnapshotSpan? SelectedSpan
        {
            get
            {
                var s = Start.Position; var e = End.Position;
                return s == e ? null : new SnapshotSpan(s, e);
            }
        }
        public NormalizedSnapshotSpanCollection SelectedSpans
        {
            get
            {
                var sp = SelectedSpan;
                return sp.HasValue ? new NormalizedSnapshotSpanCollection(sp.Value) : NormalizedSnapshotSpanCollection.Empty;
            }
        }
        public ReadOnlyCollection<VirtualSnapshotSpan> VirtualSelectedSpans =>
            new ReadOnlyCollection<VirtualSnapshotSpan>(new[] { StreamSelectionSpan });
        public VirtualSnapshotSpan StreamSelectionSpan => new VirtualSnapshotSpan(Start, End);
        public event EventHandler? SelectionChanged;
        public TextSelection(WpfTextView view) => this.view = view;
        public void Select(SnapshotSpan selectionSpan, bool isReversed)
        {
            if (isReversed)
            {
                anchor = new VirtualSnapshotPoint(selectionSpan.End);
                active = new VirtualSnapshotPoint(selectionSpan.Start);
            }
            else
            {
                anchor = new VirtualSnapshotPoint(selectionSpan.Start);
                active = new VirtualSnapshotPoint(selectionSpan.End);
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Select(VirtualSnapshotPoint anchorPoint, VirtualSnapshotPoint activePoint)
        {
            anchor = anchorPoint;
            active = activePoint;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        public VirtualSnapshotSpan? GetSelectionOnTextViewLine(ITextViewLine line)
        {
            if (line is null) return null;
            var sel = SelectedSpan;
            if (!sel.HasValue) return null;
            var inter = sel.Value.Intersection(line.Extent);
            return inter.HasValue ? new VirtualSnapshotSpan(inter.Value) : (VirtualSnapshotSpan?)null;
        }
        public void Clear()
        {
            var caret = view.Caret.Position.VirtualBufferPosition;
            anchor = caret;
            active = caret;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        internal void OnCaretMoved()
        {
            if (IsEmpty)
            {
                anchor = view.Caret.Position.VirtualBufferPosition;
                active = anchor;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public sealed class WpfTextViewLine : IWpfTextViewLine
    {
        private readonly ITextSnapshot snapshot;
        private readonly ITextSnapshotLine line;
        private readonly double top;
        private readonly BasicBufferGraph graph;
        internal WpfTextViewLine(ITextSnapshot snapshot, ITextSnapshotLine line, double top, BasicBufferGraph graph)
        {
            this.snapshot = snapshot;
            this.line = line;
            this.top = top;
            this.graph = graph;
        }
        public object IdentityTag => this;
        public ITextSnapshot Snapshot => snapshot;
        public bool IsFirstTextViewLineForSnapshotLine => true;
        public bool IsLastTextViewLineForSnapshotLine => true;
        public double Baseline => 12;
        public SnapshotSpan Extent => line.Extent;
        public IMappingSpan ExtentAsMappingSpan => graph.CreateMappingSpan(line.Extent, SpanTrackingMode.EdgeExclusive);
        public SnapshotSpan ExtentIncludingLineBreak => line.ExtentIncludingLineBreak;
        public IMappingSpan ExtentIncludingLineBreakAsMappingSpan => graph.CreateMappingSpan(line.ExtentIncludingLineBreak, SpanTrackingMode.EdgeExclusive);
        public SnapshotPoint Start => line.Start;
        public int Length => line.Length;
        public int LengthIncludingLineBreak => line.LengthIncludingLineBreak;
        public SnapshotPoint End => line.End;
        public SnapshotPoint EndIncludingLineBreak => line.EndIncludingLineBreak;
        public int LineBreakLength => line.LineBreakLength;
        public double Left => 0;
        public double Top => top;
        public double Height => 16;
        public double TextTop => top;
        public double TextBottom => top + 16;
        public double TextHeight => 16;
        public double TextLeft => 0;
        public double TextRight => line.Length * 8;
        public double TextWidth => line.Length * 8;
        public double Width => TextWidth;
        public double Bottom => top + Height;
        public double Right => Width;
        public double EndOfLineWidth => 0;
        public double VirtualSpaceWidth => 0;
        public bool IsValid => true;
        public LineTransform LineTransform => new LineTransform(1.0);
        public LineTransform DefaultLineTransform => new LineTransform(1.0);
        public VisibilityState VisibilityState => VisibilityState.FullyVisible;
        public double DeltaY => 0;
        public TextViewLineChange Change => TextViewLineChange.NewOrReformatted;
        public Rect VisibleArea => new Rect(0, top, Math.Max(Width, 1), Height);
        public ReadOnlyCollection<TextLine> TextLines => new ReadOnlyCollection<TextLine>(Array.Empty<TextLine>());
        public TextRunProperties GetCharacterFormatting(SnapshotPoint bufferPosition) => TextFormattingRunProperties.Empty;
        public SnapshotPoint? GetBufferPositionFromXCoordinate(double xCoordinate, bool textOnly)
        {
            if (xCoordinate < 0 || double.IsNaN(xCoordinate)) return null;
            int offset = (int)Math.Round(xCoordinate / 8.0);
            if (offset > line.Length) return null;
            return line.Start + offset;
        }
        public SnapshotPoint? GetBufferPositionFromXCoordinate(double xCoordinate) => GetBufferPositionFromXCoordinate(xCoordinate, false);
        public VirtualSnapshotPoint GetVirtualBufferPositionFromXCoordinate(double xCoordinate)
        {
            var p = GetBufferPositionFromXCoordinate(xCoordinate);
            if (p.HasValue) return new VirtualSnapshotPoint(p.Value);
            if (xCoordinate > TextRight) return new VirtualSnapshotPoint(line.End, (int)Math.Round((xCoordinate - TextRight) / 8.0));
            return new VirtualSnapshotPoint(line.Start);
        }
        public VirtualSnapshotPoint GetInsertionBufferPositionFromXCoordinate(double xCoordinate) => GetVirtualBufferPositionFromXCoordinate(xCoordinate);
        public bool ContainsBufferPosition(SnapshotPoint bufferPosition) =>
            ReferenceEquals(bufferPosition.Snapshot, snapshot) && bufferPosition.Position >= line.Start.Position && bufferPosition.Position <= line.End.Position;
        public SnapshotSpan GetTextElementSpan(SnapshotPoint bufferPosition)
        {
            int pos = Math.Max(line.Start.Position, Math.Min(bufferPosition.Position, line.End.Position));
            if (pos >= line.End.Position) return new SnapshotSpan(snapshot, pos, 0);
            return new SnapshotSpan(snapshot, pos, 1);
        }
        public TextBounds GetCharacterBounds(SnapshotPoint bufferPosition)
        {
            double leading = (Math.Max(line.Start.Position, Math.Min(bufferPosition.Position, line.End.Position)) - line.Start.Position) * 8.0;
            return new TextBounds(leading, top, 8, 16, top, 16);
        }
        public TextBounds GetCharacterBounds(VirtualSnapshotPoint bufferPosition) => GetCharacterBounds(bufferPosition.Position);
        public TextBounds GetExtendedCharacterBounds(SnapshotPoint bufferPosition) => GetCharacterBounds(bufferPosition);
        public TextBounds GetExtendedCharacterBounds(VirtualSnapshotPoint bufferPosition) => GetCharacterBounds(bufferPosition.Position);
        public TextBounds? GetAdornmentBounds(object identityTag) => null;
        public Collection<TextBounds> GetNormalizedTextBounds(SnapshotSpan bufferSpan)
        {
            var result = new Collection<TextBounds>();
            var inter = Extent.Span.Intersection(bufferSpan.Span);
            if (!inter.HasValue) return result;
            double leading = (inter.Value.Start - line.Start.Position) * 8.0;
            result.Add(new TextBounds(leading, top, inter.Value.Length * 8.0, 16, top, 16));
            return result;
        }
        public bool IntersectsBufferSpan(SnapshotSpan bufferSpan) =>
            ReferenceEquals(bufferSpan.Snapshot, snapshot) && Extent.IntersectsWith(bufferSpan);
        public ReadOnlyCollection<object> GetAdornmentTags(object providerTag) => new ReadOnlyCollection<object>(Array.Empty<object>());
    }

    public sealed class WpfTextViewLineCollection : IWpfTextViewLineCollection
    {
        private readonly List<WpfTextViewLine> lines;
        private readonly ITextSnapshot snapshot;
        internal WpfTextViewLineCollection(ITextSnapshot snapshot, BasicBufferGraph graph)
        {
            this.snapshot = snapshot;
            lines = new List<WpfTextViewLine>();
            for (int i = 0; i < snapshot.LineCount; i++)
                lines.Add(new WpfTextViewLine(snapshot, snapshot.GetLineFromLineNumber(i), i * 16.0, graph));
        }
        public ReadOnlyCollection<IWpfTextViewLine> WpfTextViewLines =>
            new ReadOnlyCollection<IWpfTextViewLine>(lines.Cast<IWpfTextViewLine>().ToList());
        public IWpfTextViewLine? FirstVisibleLine => lines.Count == 0 ? null : lines[0];
        public IWpfTextViewLine? LastVisibleLine => lines.Count == 0 ? null : lines[lines.Count - 1];
        ITextViewLine? ITextViewLineCollection.FirstVisibleLine => FirstVisibleLine;
        ITextViewLine? ITextViewLineCollection.LastVisibleLine => LastVisibleLine;
        public SnapshotSpan FormattedSpan => new SnapshotSpan(snapshot, 0, snapshot.Length);
        public bool IsValid => true;
        public int Count => lines.Count;
        public bool IsReadOnly => true;
        IWpfTextViewLine IWpfTextViewLineCollection.this[int index] => lines[index];
        ITextViewLine IList<ITextViewLine>.this[int index] { get => lines[index]; set => throw new NotSupportedException(); }
        public bool ContainsBufferPosition(SnapshotPoint bufferPosition) =>
            lines.Any(l => l.ContainsBufferPosition(bufferPosition));
        public bool IntersectsBufferSpan(SnapshotSpan bufferSpan) =>
            lines.Any(l => l.IntersectsBufferSpan(bufferSpan));
        public IWpfTextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition) =>
            lines.FirstOrDefault(l => l.ContainsBufferPosition(bufferPosition));
        ITextViewLine? ITextViewLineCollection.GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition) =>
            GetTextViewLineContainingBufferPosition(bufferPosition);
        public ITextViewLine? GetTextViewLineContainingYCoordinate(double y) =>
            lines.FirstOrDefault(l => y >= l.Top && y <= l.Bottom);
        public Collection<ITextViewLine> GetTextViewLinesIntersectingSpan(SnapshotSpan bufferSpan) =>
            new Collection<ITextViewLine>(lines.Where(l => l.IntersectsBufferSpan(bufferSpan)).Cast<ITextViewLine>().ToList());
        public SnapshotSpan GetTextElementSpan(SnapshotPoint bufferPosition) =>
            GetTextViewLineContainingBufferPosition(bufferPosition)?.GetTextElementSpan(bufferPosition) ??
            new SnapshotSpan(bufferPosition.Snapshot, Math.Min(bufferPosition.Position, bufferPosition.Snapshot.Length - Math.Min(bufferPosition.Position, bufferPosition.Snapshot.Length)), 0);
        public TextBounds GetCharacterBounds(SnapshotPoint bufferPosition) =>
            GetTextViewLineContainingBufferPosition(bufferPosition)?.GetCharacterBounds(bufferPosition) ?? new TextBounds(0, 0, 8, 16, 0, 16);
        public Collection<TextBounds> GetNormalizedTextBounds(SnapshotSpan bufferSpan)
        {
            var result = new Collection<TextBounds>();
            foreach (var l in lines)
                foreach (var b in l.GetNormalizedTextBounds(bufferSpan))
                    result.Add(b);
            return result;
        }
        public int GetIndexOfTextLine(ITextViewLine textLine) => lines.IndexOf((WpfTextViewLine)textLine);
        public IEnumerator<ITextViewLine> GetEnumerator() => lines.Cast<ITextViewLine>().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public bool Contains(ITextViewLine item) => lines.Contains((WpfTextViewLine)item);
        public void CopyTo(ITextViewLine[] array, int arrayIndex)
        {
            for (int i = 0; i < lines.Count; i++) array[arrayIndex + i] = lines[i];
        }
        public int IndexOf(ITextViewLine item) => lines.IndexOf((WpfTextViewLine)item);
        void ICollection<ITextViewLine>.Add(ITextViewLine item) => throw new NotSupportedException();
        void ICollection<ITextViewLine>.Clear() => throw new NotSupportedException();
        bool ICollection<ITextViewLine>.Remove(ITextViewLine item) => throw new NotSupportedException();
        void IList<ITextViewLine>.Insert(int index, ITextViewLine item) => throw new NotSupportedException();
        void IList<ITextViewLine>.RemoveAt(int index) => throw new NotSupportedException();
        public Geometry? GetTextMarkerGeometry(SnapshotSpan bufferSpan) => new Geometry();
        public Geometry? GetTextMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding) => new Geometry();
        public Geometry? GetLineMarkerGeometry(SnapshotSpan bufferSpan) => new Geometry();
        public Geometry? GetLineMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding) => new Geometry();
        public Geometry? GetMarkerGeometry(SnapshotSpan bufferSpan, bool clipToViewport, Thickness padding) => new Geometry();
        public Geometry? GetMarkerGeometry(SnapshotSpan bufferSpan) => new Geometry();
    }

    internal sealed class SimpleViewScroller : IViewScroller
    {
        private readonly WpfTextView view;
        public SimpleViewScroller(WpfTextView view) => this.view = view;
        public void ScrollViewportVerticallyByPixels(double distanceToScroll) => view.ViewportLeft = view.ViewportLeft;
        public void ScrollViewportVerticallyByLine(ScrollDirection direction) => ScrollViewportVerticallyByLines(direction, 1);
        public void ScrollViewportVerticallyByLines(ScrollDirection direction, int count) { if (count > 0) view.SetViewportTop(Math.Max(0, view.ViewportTop + (direction == ScrollDirection.Down ? count : -count) * view.LineHeight)); }
        public bool ScrollViewportVerticallyByPage(ScrollDirection direction) => false;
        public void ScrollViewportHorizontallyByPixels(double distanceToScroll) { }
        public void EnsureSpanVisible(SnapshotSpan span) { }
        public void EnsureSpanVisible(SnapshotSpan span, EnsureSpanVisibleOptions options) { }
        public void EnsureSpanVisible(VirtualSnapshotSpan span, EnsureSpanVisibleOptions options) { }
    }

    internal sealed class BasicAdornmentLayerElement : IAdornmentLayerElement
    {
        public SnapshotSpan? VisualSpan { get; }
        public AdornmentPositioningBehavior Behavior { get; }
        public UIElement Adornment { get; }
        public object Tag { get; }
        public AdornmentRemovedCallback RemovedCallback { get; }
        public BasicAdornmentLayerElement(SnapshotSpan? visualSpan, AdornmentPositioningBehavior behavior, UIElement adornment, object tag, AdornmentRemovedCallback callback)
        {
            VisualSpan = visualSpan;
            Behavior = behavior;
            Adornment = adornment;
            Tag = tag;
            RemovedCallback = callback;
        }
    }

    internal sealed class BasicAdornmentLayer : IAdornmentLayer
    {
        private readonly List<IAdornmentLayerElement> elements = new();
        public IWpfTextView TextView { get; }
        public bool IsEmpty => elements.Count == 0;
        public double Opacity { get; set; } = 1.0;
        public ReadOnlyCollection<IAdornmentLayerElement> Elements => new ReadOnlyCollection<IAdornmentLayerElement>(elements.ToList());
        public BasicAdornmentLayer(IWpfTextView textView) => TextView = textView;
        public bool AddAdornment(AdornmentPositioningBehavior behavior, SnapshotSpan? visualSpan, object tag, UIElement adornment, AdornmentRemovedCallback removedCallback)
        {
            if (adornment is null) throw new ArgumentNullException(nameof(adornment));
            elements.Add(new BasicAdornmentLayerElement(visualSpan, behavior, adornment, tag, removedCallback));
            return true;
        }
        public bool AddAdornment(SnapshotSpan visualSpan, object tag, UIElement adornment) =>
            AddAdornment(AdornmentPositioningBehavior.TextRelative, visualSpan, tag, adornment, static (_, _) => { });
        private void RemoveElement(IAdornmentLayerElement e)
        {
            elements.Remove(e);
            try { e.RemovedCallback?.Invoke(e.Tag, e.Adornment); } catch { }
        }
        public void RemoveAdornment(UIElement adornment)
        {
            foreach (var e in elements.Where(e => ReferenceEquals(e.Adornment, adornment)).ToList()) RemoveElement(e);
        }
        public void RemoveAdornmentsByTag(object tag)
        {
            foreach (var e in elements.Where(e => Equals(e.Tag, tag)).ToList()) RemoveElement(e);
        }
        public void RemoveAdornmentsByVisualSpan(SnapshotSpan visualSpan)
        {
            foreach (var e in elements.Where(e => e.VisualSpan.HasValue && e.VisualSpan.Value.Span.IntersectsWith(visualSpan.Span)).ToList()) RemoveElement(e);
        }
        public void RemoveMatchingAdornments(Predicate<IAdornmentLayerElement> match)
        {
            foreach (var e in elements.Where(e => match(e)).ToList()) RemoveElement(e);
        }
        public void RemoveMatchingAdornments(SnapshotSpan visualSpan, Predicate<IAdornmentLayerElement> match)
        {
            foreach (var e in elements.Where(e => e.VisualSpan.HasValue && e.VisualSpan.Value.Span.IntersectsWith(visualSpan.Span) && match(e)).ToList()) RemoveElement(e);
        }
        public void RemoveAllAdornments()
        {
            foreach (var e in elements.ToList()) RemoveElement(e);
        }
    }

    internal sealed class BasicSpaceReservationAgent : ISpaceReservationAgent
    {
        public bool IsMouseOver => false;
        public bool HasFocus => false;
#pragma warning disable CS0067 // VS text shim events are declared for API parity; the host does not raise them.
        public event EventHandler? LostFocus;
        public event EventHandler? GotFocus;
#pragma warning restore CS0067
        public Geometry PositionAndDisplay(Geometry reservedSpace) => new Geometry();
        public void Hide() { }
    }

    internal sealed class BasicSpaceReservationManager : ISpaceReservationManager
    {
        private readonly List<ISpaceReservationAgent> agents = new();
        public ReadOnlyCollection<ISpaceReservationAgent> Agents => new ReadOnlyCollection<ISpaceReservationAgent>(agents.ToList());
        public bool IsMouseOver => false;
        public bool HasAggregateFocus => false;
        public event EventHandler<SpaceReservationAgentChangedEventArgs>? AgentChanged;
#pragma warning disable CS0067 // VS text shim events are declared for API parity; the host does not raise them.
        public event EventHandler? LostAggregateFocus;
        public event EventHandler? GotAggregateFocus;
#pragma warning restore CS0067
        public ISpaceReservationAgent CreatePopupAgent(ITrackingSpan visualSpan, Microsoft.VisualStudio.Text.Adornments.PopupStyles style, UIElement content) => new BasicSpaceReservationAgent();
        public void UpdatePopupAgent(ISpaceReservationAgent agent, ITrackingSpan visualSpan, Microsoft.VisualStudio.Text.Adornments.PopupStyles styles) { }
        public void AddAgent(ISpaceReservationAgent agent)
        {
            if (agent is null) throw new ArgumentNullException(nameof(agent));
            agents.Add(agent);
            AgentChanged?.Invoke(this, new SpaceReservationAgentChangedEventArgs(null!, agent));
        }
        public bool RemoveAgent(ISpaceReservationAgent agent)
        {
            if (agents.Remove(agent))
            {
                AgentChanged?.Invoke(this, new SpaceReservationAgentChangedEventArgs(agent, null!));
                return true;
            }
            return false;
        }
    }

    public sealed class WpfTextView : IWpfTextView
    {
        private readonly BasicBufferGraph bufferGraph;
        private readonly TextCaret caret;
        private readonly TextSelection selection;
        private readonly ITextViewRoleSet roles;
        private readonly WpfBorder visualElement;
        private readonly WpfTextBlock textBlock;
        private readonly ITextViewModel textViewModel;
        private readonly ITextDataModel textDataModel;
        private readonly SimpleViewScroller viewScroller;
        private readonly Dictionary<string, IAdornmentLayer> adornmentLayers = new();
        private readonly Dictionary<string, ISpaceReservationManager> spaceManagers = new();
        private WpfTextViewLineCollection lines;
        private ITextBuffer textBuffer;
        private IEditorOptions options;
        private double viewportLeft, viewportTop = 0, viewportWidth = 800, viewportHeight = 600;
        private double zoomLevel = 1.0;
        private Brush background = System.Windows.Media.Brushes.White;
        private bool closed;

        public PropertyCollection Properties { get; } = new PropertyCollection();
        public WpfTextView(ITextBuffer textBuffer, ITextViewRoleSet roles, IEditorOptions options, ITextViewModel? textViewModel = null, ITextDataModel? textDataModel = null)
        {
            this.textBuffer = textBuffer ?? throw new ArgumentNullException(nameof(textBuffer));
            this.roles = roles ?? new TextViewRoleSet(Array.Empty<string>());
            this.options = options ?? new EditorOptions();
            bufferGraph = new BasicBufferGraph(textBuffer);
            this.textViewModel = textViewModel ?? new BasicTextViewModel(textBuffer);
            this.textDataModel = textDataModel ?? this.textViewModel.DataModel;
            lines = new WpfTextViewLineCollection(textBuffer.CurrentSnapshot, bufferGraph);
            visualElement = new WpfBorder();
            textBlock = new WpfTextBlock();
            visualElement.Content = textBlock;
            UpdateText();
            caret = new TextCaret(this);
            selection = new TextSelection(this);
            caret.PositionChanged += (_, _) => selection.OnCaretMoved();
            viewScroller = new SimpleViewScroller(this);
            textBuffer.Changed += OnBufferChanged;
            textBuffer.ContentTypeChanged += (_, e) => bufferGraph.RaiseContentTypeChanged(textBuffer, e.BeforeContentType, e.AfterContentType);
        }

        public void SetOptions(IEditorOptions options) => this.options = options;
        public void SetTextBuffer(ITextBuffer buffer)
        {
            textBuffer = buffer;
            lines = new WpfTextViewLineCollection(buffer.CurrentSnapshot, bufferGraph);
        }
        private void UpdateText()
        {
            textBlock.Text = textBuffer.CurrentSnapshot.GetText();
        }
        private void OnBufferChanged(object? sender, TextContentChangedEventArgs e)
        {
            var oldState = new ViewState(this);
            lines = new WpfTextViewLineCollection(textBuffer.CurrentSnapshot, bufferGraph);
            UpdateText();
            var newState = new ViewState(this);
            LayoutChanged?.Invoke(this, new TextViewLayoutChangedEventArgs(oldState, newState, lines.ToList(), Array.Empty<ITextViewLine>()));
        }
        internal void SetViewportTop(double value) { viewportTop = value; }
        public ITextBuffer TextBuffer => textBuffer;
        public ITextSnapshot TextSnapshot => textBuffer.CurrentSnapshot;
        public ITextSnapshot VisualSnapshot => textBuffer.CurrentSnapshot;
        public ITextCaret Caret => caret;
        public ITextSelection Selection => selection;
        public IEditorOptions Options => options;
        public ITextViewRoleSet Roles => roles;
        public IBufferGraph BufferGraph => bufferGraph;
        public ITextViewModel TextViewModel => textViewModel;
        public ITextDataModel TextDataModel => textDataModel;
        public bool InLayout => false;
        public IViewScroller ViewScroller => viewScroller;
        ITextViewLineCollection ITextView.TextViewLines => lines;
        public WpfTextViewLineCollection TextViewLines2 => lines;
        public IWpfTextViewLineCollection TextViewLines => lines;
        public ITrackingSpan? ProvisionalTextHighlight { get; set; }
        public double MaxTextRightCoordinate => textBuffer.CurrentSnapshot.Lines.Max(l => l.Length) * 8.0;
        public double ViewportLeft { get => viewportLeft; set { viewportLeft = value; ViewportLeftChanged?.Invoke(this, EventArgs.Empty); } }
        public double ViewportTop => viewportTop;
        public double ViewportRight => viewportLeft + viewportWidth;
        public double ViewportBottom => viewportTop + viewportHeight;
        public double ViewportWidth => viewportWidth;
        public double ViewportHeight => viewportHeight;
        public double LineHeight => 16;
        public bool IsClosed => closed;
        public bool IsMouseOverViewOrAdornments => false;
        public bool HasAggregateFocus => false;
        public FrameworkElement VisualElement => visualElement;
        public Brush Background
        {
            get => background;
            set
            {
                if (value is null) throw new ArgumentNullException(nameof(value));
                if (!ReferenceEquals(background, value))
                {
                    background = value;
                    BackgroundBrushChanged?.Invoke(this, new BackgroundBrushChangedEventArgs(value));
                }
            }
        }
        public double ZoomLevel
        {
            get => zoomLevel;
            set
            {
                double clamped = Math.Max(0.2, Math.Min(4.0, value));
                if (clamped != zoomLevel)
                {
                    zoomLevel = clamped;
                    ZoomLevelChanged?.Invoke(this, new ZoomLevelChangedEventArgs(clamped, new ScaleTransform(clamped, clamped)));
                }
            }
        }
        public event EventHandler<TextViewLayoutChangedEventArgs>? LayoutChanged;
        public event EventHandler? ViewportLeftChanged;
#pragma warning disable CS0067 // VS text shim events are declared for API parity; the host does not raise all of them.
        public event EventHandler? ViewportHeightChanged;
        public event EventHandler? ViewportWidthChanged;
        public event EventHandler<MouseHoverEventArgs>? MouseHover;
        public event EventHandler? Closed;
        public event EventHandler? LostAggregateFocus;
        public event EventHandler? GotAggregateFocus;
#pragma warning restore CS0067
        public event EventHandler<BackgroundBrushChangedEventArgs>? BackgroundBrushChanged;
        public event EventHandler<ZoomLevelChangedEventArgs>? ZoomLevelChanged;
        public IAdornmentLayer GetAdornmentLayer(string name)
        {
            if (name is null) throw new ArgumentNullException(nameof(name));
            if (!adornmentLayers.TryGetValue(name, out var layer))
                adornmentLayers[name] = layer = new BasicAdornmentLayer(this);
            return layer;
        }
        public ISpaceReservationManager GetSpaceReservationManager(string name)
        {
            if (name is null) throw new ArgumentNullException(nameof(name));
            if (!spaceManagers.TryGetValue(name, out var mgr))
                spaceManagers[name] = mgr = new BasicSpaceReservationManager();
            return mgr;
        }
        public void DisplayTextLineContainingBufferPosition(SnapshotPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo) =>
            DisplayTextLineContainingBufferPosition(bufferPosition, verticalDistance, relativeTo, null, null);
        public void DisplayTextLineContainingBufferPosition(SnapshotPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo, double? viewportWidthOverride, double? viewportHeightOverride)
        {
            if (relativeTo == ViewRelativePosition.Top) viewportTop = Math.Max(0, bufferPosition.GetContainingLine().LineNumber * LineHeight + verticalDistance);
            if (viewportWidthOverride.HasValue) viewportWidth = viewportWidthOverride.Value;
            if (viewportHeightOverride.HasValue) viewportHeight = viewportHeightOverride.Value;
        }
        public SnapshotSpan GetTextElementSpan(SnapshotPoint point)
        {
            var line = point.GetContainingLine();
            int pos = Math.Min(point.Position, line.End.Position);
            if (pos >= line.End.Position) return new SnapshotSpan(point.Snapshot, pos, 0);
            return new SnapshotSpan(point.Snapshot, pos, 1);
        }
        public void Close()
        {
            if (closed) return;
            closed = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }
        public void QueueSpaceReservationStackRefresh() { }
        ITextViewLine? ITextView.GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition) =>
            lines.GetTextViewLineContainingBufferPosition(bufferPosition);
        public IWpfTextViewLine? GetTextViewLineContainingBufferPosition(SnapshotPoint bufferPosition) =>
            lines.GetTextViewLineContainingBufferPosition(bufferPosition);
    }

    public sealed class WpfTextViewHost : IWpfTextViewHost
    {
        private readonly WpfBorder hostControl;
        public IWpfTextView TextView { get; }
        public System.Windows.Controls.Control HostControl => hostControl;
        public bool IsClosed { get; private set; }
        public event EventHandler? Closed;
        public WpfTextViewHost(IWpfTextView textView)
        {
            TextView = textView ?? throw new ArgumentNullException(nameof(textView));
            hostControl = new WpfBorder { Content = textView.VisualElement };
            textView.Closed += (_, _) => Close();
        }
        public void Close()
        {
            if (IsClosed) return;
            IsClosed = true;
            if (!TextView.IsClosed) TextView.Close();
            Closed?.Invoke(this, EventArgs.Empty);
        }
        public IWpfTextViewMargin? GetTextViewMargin(string marginName) => null;
    }

    public sealed class TextEditorFactoryService : ITextEditorFactoryService
    {
        private readonly IEditorOptionsFactoryService optionsFactory;
        private readonly ITextBufferFactoryService bufferFactory;
        private readonly IContentTypeRegistryService contentTypeRegistry;

        public ITextViewRoleSet NoRoles { get; }
        public ITextViewRoleSet AllPredefinedRoles { get; }
        public ITextViewRoleSet DefaultRoles { get; }
        public event EventHandler<TextViewCreatedEventArgs>? TextViewCreated;

        public TextEditorFactoryService() : this(new EditorOptionsFactoryService(), new TextBufferFactoryService(), new ContentTypeRegistryService()) { }
        public TextEditorFactoryService(IEditorOptionsFactoryService optionsFactory, ITextBufferFactoryService bufferFactory, IContentTypeRegistryService contentTypeRegistry)
        {
            this.optionsFactory = optionsFactory ?? throw new ArgumentNullException(nameof(optionsFactory));
            this.bufferFactory = bufferFactory ?? throw new ArgumentNullException(nameof(bufferFactory));
            this.contentTypeRegistry = contentTypeRegistry ?? throw new ArgumentNullException(nameof(contentTypeRegistry));
            NoRoles = new TextViewRoleSet(Array.Empty<string>());
            AllPredefinedRoles = new TextViewRoleSet(new[]
            {
                PredefinedTextViewRoles.Document, PredefinedTextViewRoles.Interactive, PredefinedTextViewRoles.Editable,
                PredefinedTextViewRoles.Structured, PredefinedTextViewRoles.Zoomable, PredefinedTextViewRoles.Graphical,
                PredefinedTextViewRoles.PrimaryDocument, PredefinedTextViewRoles.Debug, PredefinedTextViewRoles.Analyzable,
                PredefinedTextViewRoles.Projection
            });
            DefaultRoles = new TextViewRoleSet(new[]
            {
                PredefinedTextViewRoles.Document, PredefinedTextViewRoles.Interactive, PredefinedTextViewRoles.Editable,
                PredefinedTextViewRoles.Structured, PredefinedTextViewRoles.Zoomable
            });
        }
        private IWpfTextView CreateCore(ITextBuffer buffer, ITextViewRoleSet roles, IEditorOptions? parentOptions, ITextViewModel? viewModel = null, ITextDataModel? dataModel = null)
        {
            var opts = parentOptions is null ? optionsFactory.CreateOptions() : new EditorOptions(parentOptions);
            var view = new WpfTextView(buffer, roles ?? DefaultRoles, opts, viewModel, dataModel);
            TextViewCreated?.Invoke(this, new TextViewCreatedEventArgs(view));
            return view;
        }
        public IWpfTextView CreateTextView(ITextViewModel viewModel, ITextViewRoleSet roles, IEditorOptions parentOptions)
        {
            if (viewModel is null) throw new ArgumentNullException(nameof(viewModel));
            return CreateCore(viewModel.EditBuffer, roles, parentOptions, viewModel, viewModel.DataModel);
        }
        public IWpfTextView CreateTextView(ITextDataModel dataModel, ITextViewRoleSet roles, IEditorOptions parentOptions)
        {
            if (dataModel is null) throw new ArgumentNullException(nameof(dataModel));
            return CreateCore(dataModel.DocumentBuffer, roles, parentOptions, null, dataModel);
        }
        public IWpfTextView CreateTextView(ITextBuffer textBuffer, ITextViewRoleSet roles, IEditorOptions parentOptions)
        {
            if (textBuffer is null) throw new ArgumentNullException(nameof(textBuffer));
            return CreateCore(textBuffer, roles, parentOptions);
        }
        public IWpfTextView CreateTextView(ITextBuffer textBuffer, ITextViewRoleSet roles) => CreateTextView(textBuffer, roles, optionsFactory.GlobalOptions);
        public IWpfTextView CreateTextView(ITextBuffer textBuffer) => CreateTextView(textBuffer, DefaultRoles, optionsFactory.GlobalOptions);
        public IWpfTextView CreateTextView() => CreateTextView(bufferFactory.CreateTextBuffer(), DefaultRoles, optionsFactory.GlobalOptions);
        public IWpfTextViewHost CreateTextViewHost(IWpfTextView wpfTextView, bool setFocus)
        {
            if (wpfTextView is null) throw new ArgumentNullException(nameof(wpfTextView));
            return new WpfTextViewHost(wpfTextView);
        }
        public ITextViewRoleSet CreateTextViewRoleSet(IEnumerable<string> roles) => new TextViewRoleSet(roles);
        public ITextViewRoleSet CreateTextViewRoleSet(params string[] roles) => new TextViewRoleSet(roles ?? Array.Empty<string>());
    }
}

namespace Microsoft.VisualStudio.Text.Classification
{
    public sealed class ClassificationFormatMap : IClassificationFormatMap
    {
        private readonly Dictionary<IClassificationType, TextFormattingRunProperties> explicitProperties = new();
        private readonly List<IClassificationType> priorityOrder = new();
        private TextFormattingRunProperties defaultProperties = TextFormattingRunProperties.Empty;
        private int batchDepth;

        public ReadOnlyCollection<IClassificationType> CurrentPriorityOrder => new ReadOnlyCollection<IClassificationType>(priorityOrder.ToList());
        public TextFormattingRunProperties DefaultTextProperties
        {
            get => defaultProperties;
            set { defaultProperties = value ?? TextFormattingRunProperties.Empty; RaiseChanged(); }
        }
        public bool IsInBatchUpdate => batchDepth > 0;
        public event EventHandler<EventArgs>? ClassificationFormatMappingChanged;

        private void RaiseChanged()
        {
            if (batchDepth == 0) ClassificationFormatMappingChanged?.Invoke(this, EventArgs.Empty);
        }
        public TextFormattingRunProperties GetTextProperties(IClassificationType classificationType)
        {
            if (classificationType is null) throw new ArgumentNullException(nameof(classificationType));
            for (IClassificationType? t = classificationType; t is not null; t = t.BaseTypes.FirstOrDefault())
                if (explicitProperties.TryGetValue(t, out var props)) return props;
            return defaultProperties;
        }
        public TextFormattingRunProperties GetExplicitTextProperties(IClassificationType classificationType)
        {
            if (classificationType is null) throw new ArgumentNullException(nameof(classificationType));
            return explicitProperties.TryGetValue(classificationType, out var props) ? props : defaultProperties;
        }
        public string GetEditorFormatMapKey(IClassificationType classificationType) =>
            classificationType?.Classification ?? throw new ArgumentNullException(nameof(classificationType));
        public void AddExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties) =>
            SetExplicitTextProperties(classificationType, properties);
        public void AddExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties, IClassificationType priority)
        {
            SetExplicitTextProperties(classificationType, properties);
            if (priority is not null && !ReferenceEquals(priority, classificationType) && !priorityOrder.Contains(priority))
                priorityOrder.Insert(0, priority);
        }
        public void SetTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties) =>
            SetExplicitTextProperties(classificationType, properties);
        public void SetExplicitTextProperties(IClassificationType classificationType, TextFormattingRunProperties properties)
        {
            if (classificationType is null) throw new ArgumentNullException(nameof(classificationType));
            explicitProperties[classificationType] = properties ?? TextFormattingRunProperties.Empty;
            if (!priorityOrder.Contains(classificationType)) priorityOrder.Add(classificationType);
            RaiseChanged();
        }
        public void SwapPriorities(IClassificationType firstType, IClassificationType secondType)
        {
            int i = priorityOrder.IndexOf(firstType);
            int j = priorityOrder.IndexOf(secondType);
            if (i >= 0 && j >= 0)
            {
                (priorityOrder[i], priorityOrder[j]) = (priorityOrder[j], priorityOrder[i]);
                RaiseChanged();
            }
        }
        public void BeginBatchUpdate() => batchDepth++;
        public void EndBatchUpdate()
        {
            if (batchDepth > 0 && --batchDepth == 0)
                ClassificationFormatMappingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public sealed class ClassificationFormatMapService : IClassificationFormatMapService
    {
        private readonly Dictionary<string, ClassificationFormatMap> maps = new(StringComparer.Ordinal);
        private readonly IClassificationTypeRegistryService? classificationTypes;
        public ClassificationFormatMapService() : this(new ClassificationTypeRegistryService()) { }
        public ClassificationFormatMapService(IClassificationTypeRegistryService classificationTypes) =>
            this.classificationTypes = classificationTypes;
        public IClassificationFormatMap GetClassificationFormatMap(ITextView textView)
        {
            string category = textView?.Options?.GetOptionValue(DefaultWpfViewOptions.AppearanceCategory) ?? "Default";
            return GetClassificationFormatMap(string.IsNullOrEmpty(category) ? "Default" : category);
        }
        public IClassificationFormatMap GetClassificationFormatMap(string category)
        {
            if (category is null) throw new ArgumentNullException(nameof(category));
            lock (maps)
            {
                if (!maps.TryGetValue(category, out var map))
                    maps[category] = map = new ClassificationFormatMap();
                return map;
            }
        }
        public void RegisterEditorFormatDefinition(string classificationTypeName, EditorFormatDefinition definition)
        {
            if (string.IsNullOrEmpty(classificationTypeName) || definition is null) return;
            var registry = classificationTypes ?? new ClassificationTypeRegistryService();
            foreach (var part in classificationTypeName.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = part.Trim();
                if (name.Length == 0) continue;
                var type = registry.GetClassificationType(name);
                var props = TextFormattingRunProperties.FromResourceDictionary(definition.CreateResourceDictionary());
                var map = (ClassificationFormatMap)GetClassificationFormatMap("Default");
                map.SetTextProperties(type, props);
            }
        }
        public void ApplyEditorFormatDefinition(EditorFormatDefinition definition)
        {
            if (definition is null) return;
            foreach (var data in definition.GetType().GetCustomAttributesData())
            {
                if (data.AttributeType.FullName != "Microsoft.VisualStudio.Text.Classification.ClassificationTypeAttribute") continue;
                foreach (var named in data.NamedArguments)
                {
                    if (named.MemberName == "ClassificationTypeNames" && named.TypedValue.Value is string s)
                        RegisterEditorFormatDefinition(s, definition);
                }
            }
        }
    }

    public sealed class EditorFormatMap : IEditorFormatMap
    {
        private readonly Dictionary<string, ResourceDictionary> entries = new(StringComparer.Ordinal);
        private int batchDepth;
        public bool IsInBatchUpdate => batchDepth > 0;
        public event EventHandler<FormatItemsEventArgs>? FormatMappingChanged;
        public ResourceDictionary GetProperties(string key)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            if (!entries.TryGetValue(key, out var props))
                entries[key] = props = new ResourceDictionary();
            return props;
        }
        public void AddProperties(string key, ResourceDictionary properties)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            var existing = GetProperties(key);
            foreach (var kv in properties) existing[kv.Key] = kv.Value;
            Raise(new[] { key });
        }
        public void SetProperties(string key, ResourceDictionary properties)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            entries[key] = properties;
            Raise(new[] { key });
        }
        public void BeginBatchUpdate() => batchDepth++;
        public void EndBatchUpdate()
        {
            if (batchDepth > 0 && --batchDepth == 0)
                FormatMappingChanged?.Invoke(this, new FormatItemsEventArgs(new ReadOnlyCollection<string>(Array.Empty<string>())));
        }
        private void Raise(IEnumerable<string> items)
        {
            if (batchDepth == 0)
                FormatMappingChanged?.Invoke(this, new FormatItemsEventArgs(new ReadOnlyCollection<string>(items.ToList())));
        }
    }

    public sealed class EditorFormatMapService : IEditorFormatMapService
    {
        private readonly Dictionary<string, EditorFormatMap> maps = new(StringComparer.Ordinal);
        public IEditorFormatMap GetEditorFormatMap(ITextView view)
        {
            string category = view?.Options?.GetOptionValue(DefaultWpfViewOptions.AppearanceCategory) ?? "Default";
            return GetEditorFormatMap(string.IsNullOrEmpty(category) ? "Default" : category);
        }
        public IEditorFormatMap GetEditorFormatMap(string category)
        {
            if (category is null) throw new ArgumentNullException(nameof(category));
            lock (maps)
            {
                if (!maps.TryGetValue(category, out var map))
                    maps[category] = map = new EditorFormatMap();
                return map;
            }
        }
    }
}

namespace Microsoft.VisualStudio.Text
{
    /// <summary>Default VS editor service bundle for classic extension host registration.</summary>
    public static class LegacyVsTextServices
    {
        public static object[] CreateDefaults()
        {
            var contentTypes = new Microsoft.VisualStudio.Utilities.ContentTypeRegistryService();
            var classificationTypes = new Microsoft.VisualStudio.Text.Classification.ClassificationTypeRegistryService();
            var buffers = new TextBufferFactoryService(contentTypes);
            var options = new Microsoft.VisualStudio.Text.Editor.EditorOptionsFactoryService();
            var classificationFormatMaps = new Microsoft.VisualStudio.Text.Classification.ClassificationFormatMapService(classificationTypes);
            var editorFormatMaps = new Microsoft.VisualStudio.Text.Classification.EditorFormatMapService();
            var editors = new Microsoft.VisualStudio.Text.Editor.TextEditorFactoryService(options, buffers, contentTypes);
            return new object[]
            {
                contentTypes,
                classificationTypes,
                buffers,
                options,
                classificationFormatMaps,
                editorFormatMaps,
                editors,
            };
        }
    }
}
