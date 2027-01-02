// Working in-memory text buffer/snapshot implementation for the classic editor shim.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.Utilities;

namespace Microsoft.VisualStudio.Text
{
    public sealed class TextChange : ITextChange
    {
        public Span OldSpan { get; }
        public Span NewSpan { get; }
        public int OldPosition => OldSpan.Start;
        public int NewPosition => NewSpan.Start;
        public int Delta => NewSpan.Length - OldSpan.Length;
        public int OldEnd => OldSpan.End;
        public int NewEnd => NewSpan.End;
        public string OldText { get; }
        public string NewText { get; }
        public int OldLength => OldSpan.Length;
        public int NewLength => NewSpan.Length;
        public int LineCountDelta { get; }
        public TextChange(Span oldSpan, Span newSpan, string oldText, string newText, int lineCountDelta = 0)
        {
            OldSpan = oldSpan;
            NewSpan = newSpan;
            OldText = oldText;
            NewText = newText;
            LineCountDelta = lineCountDelta;
        }
        public override string ToString() => $"{OldSpan}->{NewSpan}";
    }

    public sealed class NormalizedTextChangeCollection : Collection<ITextChange>, INormalizedTextChangeCollection
    {
        public bool IncludesLineChanges { get; }
        public NormalizedTextChangeCollection(IList<ITextChange> changes, bool includesLineChanges = false) : base(changes)
        {
            IncludesLineChanges = includesLineChanges;
        }
        internal static readonly NormalizedTextChangeCollection Empty = new NormalizedTextChangeCollection(Array.Empty<ITextChange>());
    }

    internal static class VersionTracking
    {
        public static int TrackPosition(ITextVersion from, int position, PointTrackingMode mode, ITextVersion to)
        {
            if (ReferenceEquals(from, to)) return position;
            int pos = position;
            if (to.VersionNumber > from.VersionNumber)
            {
                for (var v = from; v is not null && v.VersionNumber < to.VersionNumber; v = v.Next)
                {
                    var next = v.Next;
                    if (next is null) break;
                    ApplyForward(next.Changes, ref pos, mode);
                }
            }
            else
            {
                for (var v = from; v is not null && v.VersionNumber > to.VersionNumber; v = (v as TextVersion)?.PreviousInternal)
                    ApplyBackward(v.Changes, ref pos, mode);
            }
            return Math.Max(0, Math.Min(pos, to.Length));
        }

        public static Span TrackSpan(ITextVersion from, Span span, SpanTrackingMode mode, ITextVersion to)
        {
            int start, end;
            if (mode == SpanTrackingMode.EdgeExclusive)
            {
                start = TrackPosition(from, span.Start, PointTrackingMode.Positive, to);
                end = TrackPosition(from, span.End, PointTrackingMode.Negative, to);
            }
            else if (mode == SpanTrackingMode.EdgeInclusive)
            {
                start = TrackPosition(from, span.Start, PointTrackingMode.Negative, to);
                end = TrackPosition(from, span.End, PointTrackingMode.Positive, to);
            }
            else if (mode == SpanTrackingMode.EdgePositive)
            {
                start = TrackPosition(from, span.Start, PointTrackingMode.Positive, to);
                end = TrackPosition(from, span.End, PointTrackingMode.Positive, to);
            }
            else
            {
                start = TrackPosition(from, span.Start, PointTrackingMode.Negative, to);
                end = TrackPosition(from, span.End, PointTrackingMode.Negative, to);
            }
            if (start > end) { int t = start; start = end; end = t; }
            start = Math.Max(0, Math.Min(start, to.Length));
            end = Math.Max(start, Math.Min(end, to.Length));
            return Span.FromBounds(start, end);
        }

        private static void ApplyForward(INormalizedTextChangeCollection changes, ref int pos, PointTrackingMode mode)
        {
            int shift = 0;
            foreach (var c in changes)
            {
                int oldStart = c.OldSpan.Start + shift;
                int oldEnd = c.OldSpan.End + shift;
                if (pos < oldStart)
                    break;
                if (pos > oldEnd || (pos == oldEnd && c.OldSpan.Length > 0))
                {
                    pos += c.Delta;
                    shift += c.Delta;
                    continue;
                }
                if (pos == oldStart)
                {
                    if (c.OldSpan.Length == 0)
                        pos = mode == PointTrackingMode.Positive ? oldStart + c.NewSpan.Length : oldStart;
                    else
                        pos = mode == PointTrackingMode.Positive ? oldStart + c.NewSpan.Length : oldStart;
                }
                else
                {
                    pos = mode == PointTrackingMode.Positive ? oldStart + c.NewSpan.Length : oldStart;
                }
                break;
            }
        }

        private static void ApplyBackward(INormalizedTextChangeCollection changes, ref int pos, PointTrackingMode mode)
        {
            foreach (var c in changes)
            {
                int newStart = c.NewSpan.Start;
                int newEnd = c.NewSpan.End;
                if (pos < newStart)
                    break;
                if (pos > newEnd)
                {
                    pos -= c.Delta;
                    continue;
                }
                if (pos == newEnd)
                {
                    pos = c.OldSpan.End;
                    break;
                }
                pos = c.OldSpan.Start;
                break;
            }
        }
    }

    public sealed class TextVersion : ITextVersion
    {
        private readonly TextBuffer buffer;
        private TextVersion? previous;
        private TextVersion? next;

        internal ITextVersion? PreviousInternal => previous;
        public ITextVersion? Next => next;
        public int Length { get; internal set; }
        public INormalizedTextChangeCollection Changes { get; internal set; }
        public ITextBuffer TextBuffer => buffer;
        public int VersionNumber { get; }
        public int ReiteratedVersionNumber { get; }

        internal TextVersion(TextBuffer buffer, int versionNumber, int length, INormalizedTextChangeCollection changes, TextVersion? previous)
        {
            this.buffer = buffer;
            VersionNumber = versionNumber;
            ReiteratedVersionNumber = versionNumber;
            Length = length;
            Changes = changes;
            this.previous = previous;
            if (previous is not null) previous.next = this;
        }

        public ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode) =>
            new TrackingPoint(buffer, this, position, trackingMode);
        public ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingPoint(buffer, this, position, trackingMode);
        public ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode) =>
            new TrackingSpan(buffer, this, span, trackingMode);
        public ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingSpan(buffer, this, span, trackingMode);
        public ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode) =>
            new TrackingSpan(buffer, this, new Span(start, length), trackingMode);
        public ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingSpan(buffer, this, new Span(start, length), trackingMode);
        public ITrackingSpan CreateCustomTrackingSpan(Span span, TrackingFidelityMode trackingFidelity, object? customState, CustomTrackToVersion behavior) =>
            new TrackingSpan(buffer, this, span, SpanTrackingMode.Custom);
    }

    public sealed class TextSnapshot : ITextSnapshot
    {
        private readonly string text;
        private readonly List<TextSnapshotLine> lines;
        private readonly TextVersion version;
        private readonly TextBuffer buffer;

        public ITextBuffer TextBuffer => buffer;
        public IContentType ContentType { get; }
        public ITextVersion Version => version;
        public int Length => text.Length;
        public int LineCount => lines.Count;
        public char this[int position] => text[position];
        public IEnumerable<ITextSnapshotLine> Lines => lines;

        internal TextSnapshot(TextBuffer buffer, IContentType contentType, TextVersion version, string text)
        {
            this.buffer = buffer;
            ContentType = contentType;
            this.version = version;
            this.text = text;
            lines = new List<TextSnapshotLine>();
            ParseLines();
        }

        private void ParseLines()
        {
            int len = text.Length;
            int pos = 0;
            int lineNumber = 0;
            while (true)
            {
                int j = pos;
                int breakLen = 0;
                while (j < len)
                {
                    char c = text[j];
                    if (c == '\r')
                    {
                        breakLen = (j + 1 < len && text[j + 1] == '\n') ? 2 : 1;
                        break;
                    }
                    if (c == '\n' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                    {
                        breakLen = 1;
                        break;
                    }
                    j++;
                }
                if (j >= len)
                {
                    lines.Add(new TextSnapshotLine(this, lineNumber, pos, len - pos, 0, text));
                    break;
                }
                lines.Add(new TextSnapshotLine(this, lineNumber, pos, j - pos, breakLen, text));
                lineNumber++;
                pos = j + breakLen;
                if (pos == len)
                {
                    lines.Add(new TextSnapshotLine(this, lineNumber, len, 0, 0, text));
                    break;
                }
            }
        }

        internal string TextInternal => text;

        public string GetText(Span span)
        {
            if (span.Start < 0 || span.End > text.Length)
                throw new ArgumentOutOfRangeException(nameof(span));
            return text.Substring(span.Start, span.Length);
        }
        public string GetText(int startIndex, int length) => text.Substring(startIndex, length);
        public string GetText() => text;
        public char[] ToCharArray(int startIndex, int length) => text.ToCharArray(startIndex, length);
        public void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count) =>
            text.CopyTo(sourceIndex, destination, destinationIndex, count);
        public ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode) =>
            new TrackingPoint(buffer, version, position, trackingMode);
        public ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingPoint(buffer, version, position, trackingMode);
        public ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode) =>
            new TrackingSpan(buffer, version, span, trackingMode);
        public ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingSpan(buffer, version, span, trackingMode);
        public ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode) =>
            new TrackingSpan(buffer, version, new Span(start, length), trackingMode);
        public ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity) =>
            new TrackingSpan(buffer, version, new Span(start, length), trackingMode);
        public ITextSnapshotLine GetLineFromLineNumber(int lineNumber)
        {
            if (lineNumber < 0 || lineNumber >= lines.Count)
                throw new ArgumentOutOfRangeException(nameof(lineNumber));
            return lines[lineNumber];
        }
        public ITextSnapshotLine GetLineFromPosition(int position)
        {
            if (position < 0 || position > text.Length)
                throw new ArgumentOutOfRangeException(nameof(position));
            int lo = 0, hi = lines.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (lines[mid].Start.Position <= position) lo = mid; else hi = mid - 1;
            }
            return lines[lo];
        }
        public int GetLineNumberFromPosition(int position) => GetLineFromPosition(position).LineNumber;
        public void Write(TextWriter writer, Span span)
        {
            if (writer is null) throw new ArgumentNullException(nameof(writer));
            writer.Write(GetText(span));
        }
        public void Write(TextWriter writer)
        {
            if (writer is null) throw new ArgumentNullException(nameof(writer));
            writer.Write(text);
        }
        public override string ToString() => text;
    }

    public sealed class TextSnapshotLine : ITextSnapshotLine
    {
        private readonly TextSnapshot snapshot;
        private readonly string text;
        private readonly int start;
        private readonly int length;
        private readonly int breakLength;

        public ITextSnapshot Snapshot => snapshot;
        public int LineNumber { get; }
        public SnapshotPoint Start => new SnapshotPoint(snapshot, start);
        public int Length => length;
        public int LengthIncludingLineBreak => length + breakLength;
        public SnapshotPoint End => new SnapshotPoint(snapshot, start + length);
        public SnapshotPoint EndIncludingLineBreak => new SnapshotPoint(snapshot, start + length + breakLength);
        public int LineBreakLength => breakLength;
        public SnapshotSpan Extent => new SnapshotSpan(snapshot, start, length);
        public SnapshotSpan ExtentIncludingLineBreak => new SnapshotSpan(snapshot, start, length + breakLength);

        internal TextSnapshotLine(TextSnapshot snapshot, int lineNumber, int start, int length, int breakLength, string text)
        {
            this.snapshot = snapshot;
            LineNumber = lineNumber;
            this.start = start;
            this.length = length;
            this.breakLength = breakLength;
            this.text = text;
        }
        public string GetText() => text.Substring(start, length);
        public string GetTextIncludingLineBreak() => text.Substring(start, length + breakLength);
        public string GetLineBreakText() => breakLength == 0 ? string.Empty : text.Substring(start + length, breakLength);
        public override string ToString() => GetText();
    }

    public sealed class TrackingPoint : ITrackingPoint
    {
        private readonly TextBuffer buffer;
        private readonly ITextVersion version;
        private readonly int position;
        private readonly PointTrackingMode mode;

        public ITextBuffer TextBuffer => buffer;
        public TrackingPoint(TextBuffer buffer, ITextVersion version, int position, PointTrackingMode mode)
        {
            this.buffer = buffer;
            this.version = version;
            this.position = position;
            this.mode = mode;
        }
        public SnapshotPoint GetPoint(ITextSnapshot snapshot)
        {
            int pos = VersionTracking.TrackPosition(version, position, mode, snapshot.Version);
            return new SnapshotPoint(snapshot, Math.Max(0, Math.Min(pos, snapshot.Length)));
        }
        public int GetPosition(ITextSnapshot snapshot) => GetPoint(snapshot).Position;
        public int GetPosition(ITextVersion version) => VersionTracking.TrackPosition(this.version, position, mode, version);
        public char GetCharacter(ITextSnapshot snapshot)
        {
            var p = GetPoint(snapshot);
            return p.Position < snapshot.Length ? snapshot[p.Position] : '\0';
        }
    }

    public sealed class TrackingSpan : ITrackingSpan
    {
        private readonly TextBuffer buffer;
        private readonly ITextVersion version;
        private readonly Span span;
        private readonly SpanTrackingMode mode;

        public ITextBuffer TextBuffer => buffer;
        public SpanTrackingMode TrackingMode => mode;
        public TrackingSpan(TextBuffer buffer, ITextVersion version, Span span, SpanTrackingMode mode)
        {
            this.buffer = buffer;
            this.version = version;
            this.span = span;
            this.mode = mode;
        }
        public SnapshotSpan GetSpan(ITextSnapshot snapshot)
        {
            var s = VersionTracking.TrackSpan(version, span, mode, snapshot.Version);
            return new SnapshotSpan(snapshot, s);
        }
        public Span GetSpan(ITextVersion version) => VersionTracking.TrackSpan(this.version, span, mode, version);
        public string GetText(ITextSnapshot snapshot) => GetSpan(snapshot).GetText();
        public SnapshotPoint GetStartPoint(ITextSnapshot snapshot) => GetSpan(snapshot).Start;
        public SnapshotPoint GetEndPoint(ITextSnapshot snapshot) => GetSpan(snapshot).End;
    }

    internal sealed class ReadOnlyRegion : IReadOnlyRegion
    {
        public EdgeInsertionMode EdgeInsertionMode { get; }
        public ITrackingSpan Span { get; }
        public DynamicReadOnlyRegionQuery? QueryCallback { get; }
        public ReadOnlyRegion(EdgeInsertionMode mode, ITrackingSpan span, DynamicReadOnlyRegionQuery? callback)
        {
            EdgeInsertionMode = mode;
            Span = span;
            QueryCallback = callback;
        }
    }

    public class TextEdit : ITextEdit
    {
        private readonly TextBuffer buffer;
        private readonly ITextSnapshot before;
        private readonly string originalText;
        private string workingText;
        private readonly EditOptions options;
        private readonly object editTag;
        private bool disposed;
        private bool closed;

        public ITextSnapshot Snapshot => buffer.CurrentSnapshot;
        public bool Canceled { get; private set; }
        public bool HasEffectiveChanges => !string.Equals(originalText, workingText, StringComparison.Ordinal);
        public bool HasFailedChanges { get; private set; }

        internal TextEdit(TextBuffer buffer, ITextSnapshot before, EditOptions options, object editTag)
        {
            this.buffer = buffer;
            this.before = before;
            this.options = options;
            this.editTag = editTag;
            originalText = before.GetText();
            workingText = originalText;
        }

        public bool Insert(int position, string text)
        {
            if (position < 0 || position > workingText.Length || text is null) { HasFailedChanges = true; return false; }
            workingText = workingText.Substring(0, position) + text + workingText.Substring(position);
            return true;
        }
        public bool Insert(int position, char[] characterBuffer, int startIndex, int length) =>
            Insert(position, new string(characterBuffer, startIndex, length));
        public bool Delete(Span deleteSpan)
        {
            if (deleteSpan.Start < 0 || deleteSpan.End > workingText.Length) { HasFailedChanges = true; return false; }
            workingText = workingText.Remove(deleteSpan.Start, deleteSpan.Length);
            return true;
        }
        public bool Delete(int startPosition, int charsToDelete) => Delete(new Span(startPosition, charsToDelete));
        public bool Replace(Span replaceSpan, string replaceWith)
        {
            if (replaceSpan.Start < 0 || replaceSpan.End > workingText.Length || replaceWith is null) { HasFailedChanges = true; return false; }
            workingText = workingText.Substring(0, replaceSpan.Start) + replaceWith + workingText.Substring(replaceSpan.End);
            return true;
        }
        public bool Replace(int startPosition, int charsToReplace, string replaceWith) =>
            Replace(new Span(startPosition, charsToReplace), replaceWith);

        public ITextSnapshot Apply()
        {
            if (closed) return buffer.CurrentSnapshot;
            closed = true;
            if (Canceled) return buffer.CurrentSnapshot;
            if (!HasEffectiveChanges) return before;
            return buffer.ApplyFullText(before, workingText, options, editTag);
        }
        public void Cancel() { Canceled = true; closed = true; }
        public void Dispose() { disposed = true; } // Apply must be explicit for ITextEdit
    }

    internal sealed class ReadOnlyRegionEdit : IReadOnlyRegionEdit
    {
        private readonly TextBuffer buffer;
        private readonly List<IReadOnlyRegion> added = new();
        private readonly List<IReadOnlyRegion> removed = new();
        private bool closed;

        public ITextSnapshot Snapshot => buffer.CurrentSnapshot;
        public bool Canceled { get; private set; }

        internal ReadOnlyRegionEdit(TextBuffer buffer) => this.buffer = buffer;
        public IReadOnlyRegion CreateReadOnlyRegion(Span span) => CreateReadOnlyRegion(span, SpanTrackingMode.EdgeExclusive, EdgeInsertionMode.Deny);
        public IReadOnlyRegion CreateReadOnlyRegion(Span span, SpanTrackingMode trackingMode, EdgeInsertionMode edgeInsertionMode)
        {
            var region = new ReadOnlyRegion(edgeInsertionMode, Snapshot.CreateTrackingSpan(span, trackingMode), null);
            added.Add(region);
            return region;
        }
        public IReadOnlyRegion CreateDynamicReadOnlyRegion(Span span, SpanTrackingMode trackingMode, EdgeInsertionMode edgeInsertionMode, DynamicReadOnlyRegionQuery callback)
        {
            var region = new ReadOnlyRegion(edgeInsertionMode, Snapshot.CreateTrackingSpan(span, trackingMode), callback);
            added.Add(region);
            return region;
        }
        public void RemoveReadOnlyRegion(IReadOnlyRegion readOnlyRegion) => removed.Add(readOnlyRegion);
        public ITextSnapshot Apply()
        {
            if (closed) return buffer.CurrentSnapshot;
            closed = true;
            if (!Canceled) buffer.ApplyReadOnlyRegions(added, removed);
            return buffer.CurrentSnapshot;
        }
        public void Cancel() { Canceled = true; closed = true; }
        public void Dispose() { }
    }

    public class TextBuffer : ITextBuffer
    {
        private readonly object syncLock = new();
        private readonly List<IReadOnlyRegion> readOnlyRegions = new();
        private IContentType contentType;
        private TextSnapshot snapshot;
        private TextVersion version;
        private string text;
        private bool editInProgress;

        public PropertyCollection Properties { get; } = new PropertyCollection();
        public IContentType ContentType => contentType;
        public ITextSnapshot CurrentSnapshot => snapshot;
        public bool EditInProgress => editInProgress;

        public event EventHandler<SnapshotSpanEventArgs>? ReadOnlyRegionsChanged;
        public event EventHandler<TextContentChangedEventArgs>? Changed;
        public event EventHandler<TextContentChangedEventArgs>? ChangedLowPriority;
        public event EventHandler<TextContentChangedEventArgs>? ChangedHighPriority;
        public event EventHandler<TextContentChangingEventArgs>? Changing;
        public event EventHandler? PostChanged;
        public event EventHandler<ContentTypeChangedEventArgs>? ContentTypeChanged;

        public TextBuffer(string text, IContentType contentType)
        {
            this.contentType = contentType ?? throw new ArgumentNullException(nameof(contentType));
            this.text = text ?? throw new ArgumentNullException(nameof(text));
            version = new TextVersion(this, 0, text.Length, NormalizedTextChangeCollection.Empty, null);
            snapshot = new TextSnapshot(this, contentType, version, text);
        }

        public ITextEdit CreateEdit(EditOptions options, int? reiteratedVersionNumber, object editTag) =>
            new TextEdit(this, CurrentSnapshot, options, editTag);
        public ITextEdit CreateEdit() => CreateEdit(EditOptions.DefaultMinimalChange, null, new object());
        public IReadOnlyRegionEdit CreateReadOnlyRegionEdit() => new ReadOnlyRegionEdit(this);
        public void TakeThreadOwnership() { }
        public bool CheckEditAccess() => true;

        public void ChangeContentType(IContentType newContentType, object editTag)
        {
            if (newContentType is null)
                throw new ArgumentNullException(nameof(newContentType));
            lock (syncLock)
            {
                var before = snapshot;
                var oldCt = contentType;
                contentType = newContentType;
                var newVersion = new TextVersion(this, version.VersionNumber + 1, text.Length, NormalizedTextChangeCollection.Empty, version);
                version = newVersion;
                snapshot = new TextSnapshot(this, contentType, version, text);
                ContentTypeChanged?.Invoke(this, new ContentTypeChangedEventArgs(before, snapshot, oldCt, newContentType, editTag));
            }
        }

        public ITextSnapshot Insert(int position, string text) => ApplySingleChange(new Span(position, 0), text, EditOptions.DefaultMinimalChange, new object());
        public ITextSnapshot Delete(Span deleteSpan) => ApplySingleChange(deleteSpan, string.Empty, EditOptions.DefaultMinimalChange, new object());
        public ITextSnapshot Replace(Span replaceSpan, string replaceWith) => ApplySingleChange(replaceSpan, replaceWith, EditOptions.DefaultMinimalChange, new object());

        private ITextSnapshot ApplySingleChange(Span replaceSpan, string replaceWith, EditOptions options, object editTag)
        {
            var before = CurrentSnapshot;
            if (replaceSpan.Start < 0 || replaceSpan.End > before.Length)
                throw new ArgumentOutOfRangeException(nameof(replaceSpan));
            if (replaceWith is null)
                throw new ArgumentNullException(nameof(replaceWith));
            string newText = text.Substring(0, replaceSpan.Start) + replaceWith + text.Substring(replaceSpan.End);
            return ApplyFullText(before, newText, options, editTag);
        }

        internal ITextSnapshot ApplyFullText(ITextSnapshot before, string newText, EditOptions options, object editTag)
        {
            TextContentChangedEventArgs? args;
            lock (syncLock)
            {
                bool canceled = false;
                var changing = new TextContentChangingEventArgs(before, editTag, _ => canceled = true);
                Changing?.Invoke(this, changing);
                if (canceled)
                    return before;

                string oldText = text;
                int prefix = 0;
                int max = Math.Min(oldText.Length, newText.Length);
                while (prefix < max && oldText[prefix] == newText[prefix]) prefix++;
                int suffix = 0;
                while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix &&
                       oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix]) suffix++;
                var oldSpan = Span.FromBounds(prefix, oldText.Length - suffix);
                var newSpan = Span.FromBounds(prefix, newText.Length - suffix);
                var change = new TextChange(oldSpan, newSpan, oldText.Substring(oldSpan.Start, oldSpan.Length),
                    newText.Substring(newSpan.Start, newSpan.Length));
                var changes = new NormalizedTextChangeCollection(new ITextChange[] { change });
                text = newText;
                var newVersion = new TextVersion(this, version.VersionNumber + 1, newText.Length, changes, version);
                version = newVersion;
                snapshot = new TextSnapshot(this, contentType, version, newText);
                args = new TextContentChangedEventArgs(before, snapshot, options, editTag);
            }
            Changed?.Invoke(this, args);
            ChangedLowPriority?.Invoke(this, args);
            ChangedHighPriority?.Invoke(this, args);
            PostChanged?.Invoke(this, EventArgs.Empty);
            return snapshot;
        }

        internal void ApplyReadOnlyRegions(List<IReadOnlyRegion> added, List<IReadOnlyRegion> removed)
        {
            readOnlyRegions.AddRange(added);
            foreach (var r in removed)
                readOnlyRegions.Remove(r);
            var span = new SnapshotSpan(CurrentSnapshot, 0, CurrentSnapshot.Length);
            ReadOnlyRegionsChanged?.Invoke(this, new SnapshotSpanEventArgs(span));
        }

        public bool IsReadOnly(int position) => IsReadOnly(position, false);
        public bool IsReadOnly(int position, bool isEdit)
        {
            if (position < 0 || position > CurrentSnapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(position));
            return readOnlyRegions.Any(r =>
            {
                if (r.QueryCallback is not null) return r.QueryCallback(isEdit);
                var s = r.Span.GetSpan(CurrentSnapshot);
                return position >= s.Start.Position && position < s.End.Position;
            });
        }
        public bool IsReadOnly(Span span) => IsReadOnly(span, false);
        public bool IsReadOnly(Span span, bool isEdit)
        {
            if (span.Start < 0 || span.End > CurrentSnapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(span));
            return readOnlyRegions.Any(r =>
            {
                if (r.QueryCallback is not null) return r.QueryCallback(isEdit);
                var s = r.Span.GetSpan(CurrentSnapshot).Span;
                return span.OverlapsWith(s) || (s.IsEmpty && span.Contains(s.Start));
            });
        }
        public NormalizedSpanCollection GetReadOnlyExtents(Span span)
        {
            var list = new List<Span>();
            foreach (var r in readOnlyRegions)
            {
                if (r.QueryCallback is not null) continue;
                var s = r.Span.GetSpan(CurrentSnapshot).Span;
                var ov = s.Intersection(span);
                if (ov.HasValue && !ov.Value.IsEmpty) list.Add(ov.Value);
            }
            return new NormalizedSpanCollection(list);
        }
    }

    public class TextBufferFactoryService : ITextBufferFactoryService
    {
        private readonly IContentTypeRegistryService contentTypeRegistry;

        public IContentType TextContentType => contentTypeRegistry.GetContentType("text") ?? Ensure("text", "any");
        public IContentType PlaintextContentType => contentTypeRegistry.GetContentType("plaintext") ?? Ensure("plaintext", "text");
        public IContentType InertContentType => contentTypeRegistry.GetContentType("inert") ?? Ensure("inert", "any");

        public event EventHandler<TextBufferCreatedEventArgs>? TextBufferCreated;

        public TextBufferFactoryService() : this(new ContentTypeRegistryService()) { }
        public TextBufferFactoryService(IContentTypeRegistryService contentTypeRegistry) =>
            this.contentTypeRegistry = contentTypeRegistry ?? throw new ArgumentNullException(nameof(contentTypeRegistry));

        private IContentType Ensure(string name, string baseName)
        {
            var existing = contentTypeRegistry.GetContentType(name);
            if (existing is not null) return existing;
            return contentTypeRegistry.AddContentType(name, new[] { baseName });
        }

        public ITextBuffer CreateTextBuffer() => CreateTextBuffer(TextContentType);
        public ITextBuffer CreateTextBuffer(IContentType contentType)
        {
            var buffer = new TextBuffer(string.Empty, contentType ?? throw new ArgumentNullException(nameof(contentType)));
            TextBufferCreated?.Invoke(this, new TextBufferCreatedEventArgs(buffer));
            return buffer;
        }
        public ITextBuffer CreateTextBuffer(string text, IContentType contentType)
        {
            var buffer = new TextBuffer(text ?? throw new ArgumentNullException(nameof(text)), contentType ?? throw new ArgumentNullException(nameof(contentType)));
            TextBufferCreated?.Invoke(this, new TextBufferCreatedEventArgs(buffer));
            return buffer;
        }
        public ITextBuffer CreateTextBuffer(TextReader reader, IContentType contentType)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return CreateTextBuffer(reader.ReadToEnd(), contentType);
        }
    }

    public class TextDocument : ITextDocument
    {
        private string filePath;
        private bool isDirty;
        private Encoding encoding = new UTF8Encoding(false);
        private EncoderFallback encoderFallback = EncoderFallback.ReplacementFallback;

        public string FilePath => filePath;
        public ITextBuffer TextBuffer { get; }
        public bool IsDirty => isDirty;
        public DateTime LastSavedTime { get; private set; }
        public DateTime LastContentModifiedTime { get; private set; }
        public Encoding Encoding { get => encoding; set { var old = encoding; encoding = value; EncodingChanged?.Invoke(this, new EncodingChangedEventArgs(old, value)); } }
        public bool IsReloading { get; private set; }

        public event EventHandler<EncodingChangedEventArgs>? EncodingChanged;
        public event EventHandler<TextDocumentFileActionEventArgs>? FileActionOccurred;
        public event EventHandler? DirtyStateChanged;

        public TextDocument(string filePath, ITextBuffer textBuffer)
        {
            this.filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
            TextBuffer = textBuffer ?? throw new ArgumentNullException(nameof(textBuffer));
            TextBuffer.Changed += (_, _) => UpdateDirtyState(true, DateTime.Now);
        }

        public void SetEncoderFallback(EncoderFallback fallback) => encoderFallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        public void Rename(string newFilePath)
        {
            if (newFilePath is null) throw new ArgumentNullException(nameof(newFilePath));
            filePath = newFilePath;
            FileActionOccurred?.Invoke(this, new TextDocumentFileActionEventArgs(newFilePath, DateTime.Now, FileActionTypes.DocumentRenamed));
        }
        public ReloadResult Reload() => Reload(EditOptions.DefaultMinimalChange);
        public ReloadResult Reload(EditOptions options)
        {
            if (!File.Exists(filePath)) return ReloadResult.Aborted;
            IsReloading = true;
            try
            {
                string loaded = File.ReadAllText(filePath, encoding);
                TextBuffer.Replace(new Span(0, TextBuffer.CurrentSnapshot.Length), loaded);
                UpdateDirtyState(false, DateTime.Now);
                LastSavedTime = DateTime.Now;
                FileActionOccurred?.Invoke(this, new TextDocumentFileActionEventArgs(filePath, DateTime.Now, FileActionTypes.ContentLoadedFromDisk));
                return ReloadResult.Succeeded;
            }
            finally { IsReloading = false; }
        }
        public void Save() => SaveAs(filePath, overwrite: true, createFolder: false, newContentType: null);
        public void SaveAs(string filePath, bool overwrite) => SaveAs(filePath, overwrite, false, null);
        public void SaveAs(string filePath, bool overwrite, bool createFolder) => SaveAs(filePath, overwrite, createFolder, null);
        public void SaveAs(string filePath, bool overwrite, IContentType newContentType) => SaveAs(filePath, overwrite, false, newContentType);
        public void SaveAs(string filePath, bool overwrite, bool createFolder, IContentType? newContentType)
        {
            if (filePath is null) throw new ArgumentNullException(nameof(filePath));
            if (!overwrite && File.Exists(filePath)) throw new IOException("File already exists");
            if (createFolder) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            File.WriteAllText(filePath, TextBuffer.CurrentSnapshot.GetText(), encoding);
            this.filePath = filePath;
            if (newContentType is not null) TextBuffer.ChangeContentType(newContentType, new object());
            UpdateDirtyState(false, DateTime.Now);
            LastSavedTime = DateTime.Now;
            FileActionOccurred?.Invoke(this, new TextDocumentFileActionEventArgs(filePath, DateTime.Now, FileActionTypes.ContentSavedToDisk));
        }
        public void SaveCopy(string filePath, bool overwrite) => SaveCopy(filePath, overwrite, false);
        public void SaveCopy(string filePath, bool overwrite, bool createFolder)
        {
            if (filePath is null) throw new ArgumentNullException(nameof(filePath));
            if (!overwrite && File.Exists(filePath)) throw new IOException("File already exists");
            if (createFolder) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            File.WriteAllText(filePath, TextBuffer.CurrentSnapshot.GetText(), encoding);
        }
        public void UpdateDirtyState(bool isDirty, DateTime lastContentModifiedTime)
        {
            bool changed = this.isDirty != isDirty;
            this.isDirty = isDirty;
            LastContentModifiedTime = lastContentModifiedTime;
            if (changed) DirtyStateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() { }
    }
}
