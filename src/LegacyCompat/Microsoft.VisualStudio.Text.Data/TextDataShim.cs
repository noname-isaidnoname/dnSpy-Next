// GPLv3-compatible lightweight shim for Microsoft.VisualStudio.Text.Data (15.0.0.0).
// Exposes the real public metadata shapes used by classic dnSpy extensions together with a
// working in-memory text buffer/snapshot/tracking implementation.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.Utilities;

namespace Microsoft.VisualStudio.Text
{
    public struct Span
    {
        private int start;
        private int length;

        public int Start => start;
        public int End => start + length;
        public int Length => length;
        public bool IsEmpty => length == 0;

        public Span(int start, int length)
        {
            if (start < 0)
                throw new ArgumentOutOfRangeException(nameof(start));
            if (start + length < start)
                throw new ArgumentOutOfRangeException(nameof(length));
            this.start = start;
            this.length = length;
        }

        public static Span FromBounds(int start, int end) => new Span(start, end - start);
        public bool Contains(int position) => position >= start && position < End;
        public bool Contains(Span span) => span.start >= start && span.End <= End;

        public bool OverlapsWith(Span span)
        {
            int s = Math.Max(Start, span.Start);
            int e = Math.Min(End, span.End);
            return s < e;
        }

        public Span? Overlap(Span span)
        {
            int s = Math.Max(Start, span.Start);
            int e = Math.Min(End, span.End);
            return s < e ? FromBounds(s, e) : (Span?)null;
        }

        public bool IntersectsWith(Span span) => span.Start <= End && span.End >= Start;

        public Span? Intersection(Span span)
        {
            int s = Math.Max(Start, span.Start);
            int e = Math.Min(End, span.End);
            return s <= e ? FromBounds(s, e) : (Span?)null;
        }

        public Span Union(Span span)
        {
            if (IsEmpty) return span;
            if (span.IsEmpty) return this;
            return FromBounds(Math.Min(Start, span.Start), Math.Max(End, span.End));
        }

        public override string ToString() => $"[{start}..{start + length})";
        public override int GetHashCode() => Length.GetHashCode() ^ Start.GetHashCode();
        public override bool Equals(object? obj) => obj is Span span && span.start == start && span.length == length;
        public static bool operator ==(Span left, Span right) => left.start == right.start && left.length == right.length;
        public static bool operator !=(Span left, Span right) => !(left == right);
    }

    public enum PointTrackingMode { Positive, Negative }
    public enum PositionAffinity { Predecessor, Successor }
    public enum SpanTrackingMode { EdgeExclusive, EdgeInclusive, EdgePositive, EdgeNegative, Custom }
    public enum TrackingFidelityMode { Forward, Backward, UndoRedo }
    public enum EdgeInsertionMode { Allow, Deny }
    public enum ReloadResult { Aborted, Succeeded, SucceededWithCharacterSubstitutions }

    [Flags]
    public enum FileActionTypes
    {
        ContentSavedToDisk = 1,
        ContentLoadedFromDisk = 2,
        DocumentRenamed = 4
    }

    [Flags]
    public enum StringDifferenceTypes
    {
        None = 0,
        Line = 1,
        Character = 2,
        Word = 4,
        WordBoundary = 8,
        All = Line | Character | Word | WordBoundary
    }

    public enum WordSplitBehavior
    {
        Default = 0,
        LanguageSpecific = 1,
        Character = 2,
        WhiteSpace = 4,
    }

    public delegate bool ContinueProcessingPredicate<T>(IList<T> firstSequence, int firstIndex, IList<T> secondSequence, int secondIndex, int? stopProcessing);
    public delegate int DetermineLocalityCallback(int locality, int matchLength, int differenceLength, out int matchStart, out int differenceStart);

    public struct StringDifferenceOptions
    {
        public StringDifferenceTypes DifferenceType;
        public int Locality;
        public bool IgnoreTrimWhiteSpace;
        public WordSplitBehavior WordSplitBehavior { get; set; }
        public DetermineLocalityCallback? DetermineLocalityCallback { get; set; }
        public ContinueProcessingPredicate<string>? ContinueProcessingPredicate { get; set; }

        public StringDifferenceOptions(StringDifferenceTypes differenceType, int locality = 0, bool ignoreTrimWhiteSpace = false)
        {
            DifferenceType = differenceType;
            Locality = locality;
            IgnoreTrimWhiteSpace = ignoreTrimWhiteSpace;
            WordSplitBehavior = WordSplitBehavior.Default;
            DetermineLocalityCallback = null;
            ContinueProcessingPredicate = null;
        }
        public StringDifferenceOptions(StringDifferenceOptions other) => this = other;
    }

    public struct EditOptions
    {
        private bool computeMinimalChange;
        private StringDifferenceOptions differenceOptions;

        public static readonly EditOptions None = default;
        public static readonly EditOptions DefaultMinimalChange = new EditOptions(true,
            new StringDifferenceOptions(StringDifferenceTypes.Character | StringDifferenceTypes.Word | StringDifferenceTypes.Line, 0, false));

        public bool ComputeMinimalChange => computeMinimalChange;
        public StringDifferenceOptions DifferenceOptions => differenceOptions;

        public EditOptions(StringDifferenceOptions differenceOptions)
            : this(false, differenceOptions) { }
        public EditOptions(bool computeMinimalChange, StringDifferenceOptions differenceOptions)
        {
            this.computeMinimalChange = computeMinimalChange;
            this.differenceOptions = differenceOptions;
        }
        public override string ToString() => $"ComputeMinimalChange={computeMinimalChange}";
        public override int GetHashCode() => computeMinimalChange.GetHashCode() ^ differenceOptions.GetHashCode();
        public override bool Equals(object? obj) =>
            obj is EditOptions opts && opts.computeMinimalChange == computeMinimalChange && opts.differenceOptions.Equals(differenceOptions);
        public static bool operator ==(EditOptions left, EditOptions right) => left.Equals(right);
        public static bool operator !=(EditOptions left, EditOptions right) => !(left == right);
    }

    public delegate Span CustomTrackToVersion(ITrackingSpan customSpan, ITextVersion currentVersion, ITextVersion targetVersion, Span currentSpan, object customState);
    public delegate bool DynamicReadOnlyRegionQuery(bool isEdit);

    public interface ITextChange
    {
        Span OldSpan { get; }
        Span NewSpan { get; }
        int OldPosition { get; }
        int NewPosition { get; }
        int Delta { get; }
        int OldEnd { get; }
        int NewEnd { get; }
        string OldText { get; }
        string NewText { get; }
        int OldLength { get; }
        int NewLength { get; }
        int LineCountDelta { get; }
    }

    public interface INormalizedTextChangeCollection : IList<ITextChange>
    {
        bool IncludesLineChanges { get; }
    }

    public interface ITextImageVersion
    {
        ITextImageVersion? Next { get; }
        int Length { get; }
        INormalizedTextChangeCollection Changes { get; }
        int VersionNumber { get; }
        int ReiteratedVersionNumber { get; }
        object? Identifier { get; }
        int TrackTo(VersionedPosition other, PointTrackingMode mode);
        Span TrackTo(VersionedSpan span, SpanTrackingMode mode);
    }

    public interface ITextVersion
    {
        ITextVersion? Next { get; }
        int Length { get; }
        INormalizedTextChangeCollection Changes { get; }
        ITextBuffer TextBuffer { get; }
        int VersionNumber { get; }
        int ReiteratedVersionNumber { get; }
        ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode);
        ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode);
        ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode);
        ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITrackingSpan CreateCustomTrackingSpan(Span span, TrackingFidelityMode trackingFidelity, object? customState, CustomTrackToVersion behavior);
    }

    public interface ITextSnapshot
    {
        ITextBuffer TextBuffer { get; }
        IContentType ContentType { get; }
        ITextVersion Version { get; }
        int Length { get; }
        int LineCount { get; }
        char this[int position] { get; }
        IEnumerable<ITextSnapshotLine> Lines { get; }
        string GetText(Span span);
        string GetText(int startIndex, int length);
        string GetText();
        char[] ToCharArray(int startIndex, int length);
        void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count);
        ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode);
        ITrackingPoint CreateTrackingPoint(int position, PointTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode);
        ITrackingSpan CreateTrackingSpan(Span span, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode);
        ITrackingSpan CreateTrackingSpan(int start, int length, SpanTrackingMode trackingMode, TrackingFidelityMode trackingFidelity);
        ITextSnapshotLine GetLineFromLineNumber(int lineNumber);
        ITextSnapshotLine GetLineFromPosition(int position);
        int GetLineNumberFromPosition(int position);
        void Write(TextWriter writer, Span span);
        void Write(TextWriter writer);
    }

    public interface ITextSnapshotLine
    {
        ITextSnapshot Snapshot { get; }
        SnapshotSpan Extent { get; }
        SnapshotSpan ExtentIncludingLineBreak { get; }
        int LineNumber { get; }
        SnapshotPoint Start { get; }
        int Length { get; }
        int LengthIncludingLineBreak { get; }
        SnapshotPoint End { get; }
        SnapshotPoint EndIncludingLineBreak { get; }
        int LineBreakLength { get; }
        string GetText();
        string GetTextIncludingLineBreak();
        string GetLineBreakText();
    }

    public interface ITrackingPoint
    {
        ITextBuffer TextBuffer { get; }
        SnapshotPoint GetPoint(ITextSnapshot snapshot);
        int GetPosition(ITextSnapshot snapshot);
        int GetPosition(ITextVersion version);
        char GetCharacter(ITextSnapshot snapshot);
    }

    public interface ITrackingSpan
    {
        ITextBuffer TextBuffer { get; }
        SpanTrackingMode TrackingMode { get; }
        SnapshotSpan GetSpan(ITextSnapshot snapshot);
        Span GetSpan(ITextVersion version);
        string GetText(ITextSnapshot snapshot);
        SnapshotPoint GetStartPoint(ITextSnapshot snapshot);
        SnapshotPoint GetEndPoint(ITextSnapshot snapshot);
    }

    public interface IMappingPoint
    {
        ITextBuffer AnchorBuffer { get; }
        IBufferGraph BufferGraph { get; }
        SnapshotPoint? GetPoint(ITextBuffer targetBuffer, PositionAffinity affinity);
        SnapshotPoint? GetPoint(ITextSnapshot targetSnapshot, PositionAffinity affinity);
        SnapshotPoint? GetPoint(Predicate<ITextBuffer> match, PositionAffinity affinity);
        SnapshotPoint? GetInsertionPoint(Predicate<ITextBuffer> match);
    }

    public interface IMappingSpan
    {
        IMappingPoint Start { get; }
        IMappingPoint End { get; }
        ITextBuffer AnchorBuffer { get; }
        IBufferGraph BufferGraph { get; }
        NormalizedSnapshotSpanCollection GetSpans(ITextBuffer targetBuffer);
        NormalizedSnapshotSpanCollection GetSpans(ITextSnapshot targetSnapshot);
        NormalizedSnapshotSpanCollection GetSpans(Predicate<ITextBuffer> match);
    }

    public interface IBufferGraph
    {
        ITextBuffer TopBuffer { get; }
        event EventHandler<GraphBuffersChangedEventArgs> GraphBuffersChanged;
        event EventHandler<GraphBufferContentTypeChangedEventArgs> GraphBufferContentTypeChanged;
        IMappingPoint CreateMappingPoint(SnapshotPoint point, PointTrackingMode trackingMode);
        IMappingSpan CreateMappingSpan(SnapshotSpan span, SpanTrackingMode trackingMode);
        SnapshotPoint? MapDownToBuffer(SnapshotPoint position, PointTrackingMode trackingMode, ITextBuffer targetBuffer, PositionAffinity affinity);
        SnapshotPoint? MapDownToSnapshot(SnapshotPoint position, PointTrackingMode trackingMode, ITextSnapshot targetSnapshot, PositionAffinity affinity);
        SnapshotPoint? MapDownToFirstMatch(SnapshotPoint position, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match, PositionAffinity affinity);
        SnapshotPoint? MapDownToInsertionPoint(SnapshotPoint position, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match);
        NormalizedSnapshotSpanCollection MapDownToBuffer(SnapshotSpan span, SpanTrackingMode trackingMode, ITextBuffer targetBuffer);
        NormalizedSnapshotSpanCollection MapDownToSnapshot(SnapshotSpan span, SpanTrackingMode trackingMode, ITextSnapshot targetSnapshot);
        NormalizedSnapshotSpanCollection MapDownToFirstMatch(SnapshotSpan span, SpanTrackingMode trackingMode, Predicate<ITextSnapshot> match);
        SnapshotPoint? MapUpToBuffer(SnapshotPoint point, PointTrackingMode trackingMode, PositionAffinity affinity, ITextBuffer targetBuffer);
        SnapshotPoint? MapUpToSnapshot(SnapshotPoint point, PointTrackingMode trackingMode, PositionAffinity affinity, ITextSnapshot targetSnapshot);
        SnapshotPoint? MapUpToFirstMatch(SnapshotPoint point, PointTrackingMode trackingMode, Predicate<ITextSnapshot> match, PositionAffinity affinity);
        NormalizedSnapshotSpanCollection MapUpToBuffer(SnapshotSpan span, SpanTrackingMode trackingMode, ITextBuffer targetBuffer);
        NormalizedSnapshotSpanCollection MapUpToSnapshot(SnapshotSpan span, SpanTrackingMode trackingMode, ITextSnapshot targetSnapshot);
        NormalizedSnapshotSpanCollection MapUpToFirstMatch(SnapshotSpan span, SpanTrackingMode trackingMode, Predicate<ITextSnapshot> match);
    }

    public class GraphBuffersChangedEventArgs : EventArgs
    {
        public IList<ITextBuffer> AddedBuffers { get; }
        public IList<ITextBuffer> RemovedBuffers { get; }
        public IList<ITextBuffer> ChangedBuffers { get; }
        public GraphBuffersChangedEventArgs(IList<ITextBuffer> addedBuffers, IList<ITextBuffer> removedBuffers, IList<ITextBuffer> changedBuffers)
        {
            AddedBuffers = addedBuffers;
            RemovedBuffers = removedBuffers;
            ChangedBuffers = changedBuffers;
        }
    }

    public class GraphBufferContentTypeChangedEventArgs : EventArgs
    {
        public ITextBuffer TextBuffer { get; }
        public IContentType BeforeContentType { get; }
        public IContentType AfterContentType { get; }
        public GraphBufferContentTypeChangedEventArgs(ITextBuffer textBuffer, IContentType beforeContentType, IContentType afterContentType)
        {
            TextBuffer = textBuffer;
            BeforeContentType = beforeContentType;
            AfterContentType = afterContentType;
        }
    }

    public interface IReadOnlyRegion
    {
        EdgeInsertionMode EdgeInsertionMode { get; }
        ITrackingSpan Span { get; }
        DynamicReadOnlyRegionQuery? QueryCallback { get; }
    }

    public interface ITextBufferEdit : IDisposable
    {
        ITextSnapshot Snapshot { get; }
        bool Canceled { get; }
        ITextSnapshot Apply();
        void Cancel();
    }

    public interface ITextEdit : ITextBufferEdit
    {
        bool HasEffectiveChanges { get; }
        bool HasFailedChanges { get; }
        bool Insert(int position, string text);
        bool Insert(int position, char[] characterBuffer, int startIndex, int length);
        bool Delete(Span deleteSpan);
        bool Delete(int startPosition, int charsToDelete);
        bool Replace(Span replaceSpan, string replaceWith);
        bool Replace(int startPosition, int charsToReplace, string replaceWith);
    }

    public interface IReadOnlyRegionEdit : ITextBufferEdit
    {
        IReadOnlyRegion CreateReadOnlyRegion(Span span);
        IReadOnlyRegion CreateReadOnlyRegion(Span span, SpanTrackingMode trackingMode, EdgeInsertionMode edgeInsertionMode);
        IReadOnlyRegion CreateDynamicReadOnlyRegion(Span span, SpanTrackingMode trackingMode, EdgeInsertionMode edgeInsertionMode, DynamicReadOnlyRegionQuery callback);
        void RemoveReadOnlyRegion(IReadOnlyRegion readOnlyRegion);
    }

    public interface ITextBuffer : IPropertyOwner
    {
        IContentType ContentType { get; }
        ITextSnapshot CurrentSnapshot { get; }
        bool EditInProgress { get; }
        event EventHandler<SnapshotSpanEventArgs> ReadOnlyRegionsChanged;
        event EventHandler<TextContentChangedEventArgs> Changed;
        event EventHandler<TextContentChangedEventArgs> ChangedLowPriority;
        event EventHandler<TextContentChangedEventArgs> ChangedHighPriority;
        event EventHandler<TextContentChangingEventArgs> Changing;
        event EventHandler PostChanged;
        event EventHandler<ContentTypeChangedEventArgs> ContentTypeChanged;
        ITextEdit CreateEdit(EditOptions options, int? reiteratedVersionNumber, object editTag);
        ITextEdit CreateEdit();
        IReadOnlyRegionEdit CreateReadOnlyRegionEdit();
        void TakeThreadOwnership();
        bool CheckEditAccess();
        void ChangeContentType(IContentType newContentType, object editTag);
        ITextSnapshot Insert(int position, string text);
        ITextSnapshot Delete(Span deleteSpan);
        ITextSnapshot Replace(Span replaceSpan, string replaceWith);
        bool IsReadOnly(int position);
        bool IsReadOnly(int position, bool isEdit);
        bool IsReadOnly(Span span);
        bool IsReadOnly(Span span, bool isEdit);
        NormalizedSpanCollection GetReadOnlyExtents(Span span);
    }

    public interface ITextBufferFactoryService
    {
        IContentType TextContentType { get; }
        IContentType PlaintextContentType { get; }
        IContentType InertContentType { get; }
        event EventHandler<TextBufferCreatedEventArgs> TextBufferCreated;
        ITextBuffer CreateTextBuffer();
        ITextBuffer CreateTextBuffer(IContentType contentType);
        ITextBuffer CreateTextBuffer(string text, IContentType contentType);
        ITextBuffer CreateTextBuffer(TextReader reader, IContentType contentType);
    }

    public interface ITextDocument : IDisposable
    {
        string FilePath { get; }
        ITextBuffer TextBuffer { get; }
        bool IsDirty { get; }
        DateTime LastSavedTime { get; }
        DateTime LastContentModifiedTime { get; }
        Encoding Encoding { get; set; }
        bool IsReloading { get; }
        event EventHandler<EncodingChangedEventArgs> EncodingChanged;
        event EventHandler<TextDocumentFileActionEventArgs> FileActionOccurred;
        event EventHandler DirtyStateChanged;
        void SetEncoderFallback(EncoderFallback fallback);
        void Rename(string newFilePath);
        ReloadResult Reload();
        ReloadResult Reload(EditOptions options);
        void Save();
        void SaveAs(string filePath, bool overwrite);
        void SaveAs(string filePath, bool overwrite, bool createFolder);
        void SaveAs(string filePath, bool overwrite, IContentType newContentType);
        void SaveAs(string filePath, bool overwrite, bool createFolder, IContentType newContentType);
        void SaveCopy(string filePath, bool overwrite);
        void SaveCopy(string filePath, bool overwrite, bool createFolder);
        void UpdateDirtyState(bool isDirty, DateTime lastContentModifiedTime);
    }

    public class TextSnapshotChangedEventArgs : EventArgs
    {
        private readonly ITextSnapshot before;
        private readonly ITextSnapshot after;
        private readonly object editTag;
        public ITextSnapshot Before => before;
        public ITextSnapshot After => after;
        public ITextVersion BeforeVersion => before.Version;
        public ITextVersion AfterVersion => after.Version;
        public object EditTag => editTag;
        public TextSnapshotChangedEventArgs(ITextSnapshot beforeSnapshot, ITextSnapshot afterSnapshot, object editTag)
        {
            before = beforeSnapshot ?? throw new ArgumentNullException(nameof(beforeSnapshot));
            after = afterSnapshot ?? throw new ArgumentNullException(nameof(afterSnapshot));
            this.editTag = editTag;
        }
    }

    public class TextContentChangedEventArgs : TextSnapshotChangedEventArgs
    {
        private readonly EditOptions options;
        public INormalizedTextChangeCollection Changes => Before.Version.Changes;
        public EditOptions Options => options;
        public TextContentChangedEventArgs(ITextSnapshot beforeSnapshot, ITextSnapshot afterSnapshot, EditOptions options, object editTag)
            : base(beforeSnapshot, afterSnapshot, editTag) => this.options = options;
    }

    public class PreContentChangedEventArgs : EventArgs
    {
        public ITextSnapshot Before { get; }
        public bool Canceled { get; private set; }
        public ITextChangeCollection Changes { get; }
        public EditOptions Options { get; }
        public object EditTag { get; }
        public PreContentChangedEventArgs(ITextSnapshot before, ITextChangeCollection changes, EditOptions options, object editTag)
        {
            Before = before;
            Changes = changes;
            Options = options;
            EditTag = editTag;
        }
        public void Cancel() => Canceled = true;
    }

    public interface ITextChangeCollection : IList<ITextChange> { }

    public class TextContentChangingEventArgs : EventArgs
    {
        private Action<TextContentChangingEventArgs>? cancelAction;
        public bool Canceled { get; private set; }
        public ITextSnapshot Before { get; private set; }
        public object EditTag { get; private set; }
        public ITextVersion BeforeVersion => Before.Version;
        public TextContentChangingEventArgs(ITextSnapshot beforeSnapshot, object editTag, Action<TextContentChangingEventArgs>? cancelAction)
        {
            Before = beforeSnapshot ?? throw new ArgumentNullException(nameof(beforeSnapshot));
            EditTag = editTag;
            this.cancelAction = cancelAction;
        }
        public void Cancel()
        {
            if (!Canceled)
            {
                Canceled = true;
                cancelAction?.Invoke(this);
            }
        }
    }

    public class ContentTypeChangedEventArgs : TextSnapshotChangedEventArgs
    {
        private readonly IContentType beforeContentType;
        private readonly IContentType afterContentType;
        public IContentType BeforeContentType => beforeContentType;
        public IContentType AfterContentType => afterContentType;
        public ContentTypeChangedEventArgs(ITextSnapshot beforeSnapshot, ITextSnapshot afterSnapshot, IContentType beforeContentType, IContentType afterContentType, object editTag)
            : base(beforeSnapshot, afterSnapshot, editTag)
        {
            this.beforeContentType = beforeContentType;
            this.afterContentType = afterContentType;
        }
    }

    public class TextBufferCreatedEventArgs : EventArgs
    {
        public ITextBuffer TextBuffer { get; }
        public TextBufferCreatedEventArgs(ITextBuffer textBuffer) => TextBuffer = textBuffer;
    }

    public class TextDocumentEventArgs : EventArgs
    {
        public ITextDocument TextDocument { get; }
        public TextDocumentEventArgs(ITextDocument textDocument) => TextDocument = textDocument;
    }

    public class TextDocumentFileActionEventArgs : EventArgs
    {
        public string FilePath { get; }
        public DateTime Time { get; }
        public FileActionTypes FileActionType { get; }
        public TextDocumentFileActionEventArgs(string filePath, DateTime time, FileActionTypes fileActionType)
        {
            FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
            Time = time;
            FileActionType = fileActionType;
        }
    }

    public sealed class EncodingChangedEventArgs : EventArgs
    {
        public Encoding OldEncoding { get; }
        public Encoding NewEncoding { get; }
        public EncodingChangedEventArgs(Encoding oldEncoding, Encoding newEncoding)
        {
            OldEncoding = oldEncoding;
            NewEncoding = newEncoding;
        }
    }

    public class SnapshotSpanEventArgs : EventArgs
    {
        public SnapshotSpan Span { get; }
        public SnapshotSpanEventArgs(SnapshotSpan span) => Span = span;
    }

    public class TextSnapshotToTextReader : TextReader
    {
        private readonly ITextSnapshot snapshot;
        private int position;
        public TextSnapshotToTextReader(ITextSnapshot snapshot) => this.snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        public override int Peek() => position >= snapshot.Length ? -1 : snapshot[position];
        public override int Read()
        {
            if (position >= snapshot.Length) return -1;
            return snapshot[position++];
        }
        public override int Read(char[] buffer, int index, int count)
        {
            if (buffer is null) throw new ArgumentNullException(nameof(buffer));
            if (index < 0 || count < 0 || index + count > buffer.Length) throw new ArgumentOutOfRangeException();
            int n = Math.Min(count, snapshot.Length - position);
            for (int i = 0; i < n; i++) buffer[index + i] = snapshot[position + i];
            position += n;
            return n;
        }
        public override string ReadToEnd()
        {
            var s = snapshot.GetText(position, snapshot.Length - position);
            position = snapshot.Length;
            return s;
        }
    }

    public struct SnapshotPoint : IComparable<SnapshotPoint>
    {
        private ITextSnapshot? snapshot;
        private int position;

        public int Position => position;
        public ITextSnapshot Snapshot => snapshot!;

        public SnapshotPoint(ITextSnapshot snapshot, int position)
        {
            if (snapshot is null)
                throw new ArgumentNullException(nameof(snapshot));
            if (position < 0 || position > snapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(position));
            this.snapshot = snapshot;
            this.position = position;
        }

        public static implicit operator int(SnapshotPoint snapshotPoint) => snapshotPoint.Position;
        public ITextSnapshotLine GetContainingLine() => Snapshot.GetLineFromPosition(position);
        public char GetChar() => Snapshot[position];

        public SnapshotPoint TranslateTo(ITextSnapshot targetSnapshot, PointTrackingMode trackingMode)
        {
            if (targetSnapshot == snapshot)
                return this;
            if (targetSnapshot is null)
                throw new ArgumentNullException(nameof(targetSnapshot));
            if (!ReferenceEquals(targetSnapshot.TextBuffer, Snapshot.TextBuffer))
                throw new ArgumentException("The target snapshot is from a different buffer.");
            int pos = VersionTracking.TrackPosition(Snapshot.Version, position, trackingMode, targetSnapshot.Version);
            return new SnapshotPoint(targetSnapshot, Math.Max(0, Math.Min(pos, targetSnapshot.Length)));
        }

        public override int GetHashCode() => snapshot is not null ? position.GetHashCode() ^ snapshot.GetHashCode() : 0;
        public override string ToString() => snapshot is null ? "uninit" : $"{position}";
        public override bool Equals(object? obj) => obj is SnapshotPoint other && other == this;
        public SnapshotPoint Add(int offset) => new SnapshotPoint(Snapshot, Position + offset);
        public SnapshotPoint Subtract(int offset) => Add(-offset);
        public int Difference(SnapshotPoint other) => other - this;
        public static SnapshotPoint operator -(SnapshotPoint point, int offset) => point.Add(-offset);
        public static int operator -(SnapshotPoint start, SnapshotPoint other)
        {
            if (!ReferenceEquals(start.Snapshot, other.Snapshot))
                throw new ArgumentException("The snapshot points belong to different snapshots.");
            return start.Position - other.Position;
        }
        public static bool operator ==(SnapshotPoint left, SnapshotPoint right) => ReferenceEquals(left.Snapshot, right.Snapshot) && left.Position == right.Position;
        public static bool operator !=(SnapshotPoint left, SnapshotPoint right) => !(left == right);
        public static SnapshotPoint operator +(SnapshotPoint point, int offset) => point.Add(offset);
        public static bool operator >(SnapshotPoint left, SnapshotPoint right) => left.CompareTo(right) > 0;
        public static bool operator <(SnapshotPoint left, SnapshotPoint right) => left.CompareTo(right) < 0;
        public static bool operator >=(SnapshotPoint left, SnapshotPoint right) => left.CompareTo(right) >= 0;
        public static bool operator <=(SnapshotPoint left, SnapshotPoint right) => left.CompareTo(right) <= 0;
        public int CompareTo(SnapshotPoint other)
        {
            if (!ReferenceEquals(Snapshot, other.Snapshot))
                throw new ArgumentException("The snapshot points belong to different snapshots.");
            return position.CompareTo(other.position);
        }
    }

    public struct SnapshotSpan
    {
        private SnapshotPoint start;
        private int length;

        public ITextSnapshot Snapshot => start.Snapshot;
        public Span Span => new Span(start.Position, length);
        public SnapshotPoint Start => start;
        public SnapshotPoint End => start + length;
        public int Length => length;
        public bool IsEmpty => Length == 0;

        public SnapshotSpan(ITextSnapshot snapshot, Span span)
        {
            if (snapshot is null)
                throw new ArgumentNullException(nameof(snapshot));
            if (span.End > snapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(span));
            start = new SnapshotPoint(snapshot, span.Start);
            length = span.Length;
        }
        public SnapshotSpan(ITextSnapshot snapshot, int start, int length) : this(snapshot, new Span(start, length)) { }
        public SnapshotSpan(SnapshotPoint start, SnapshotPoint end)
        {
            if (start.Snapshot is null || end.Snapshot is null)
                throw new ArgumentException("Uninitialized snapshot point.");
            if (!ReferenceEquals(start.Snapshot, end.Snapshot))
                throw new ArgumentException("Mismatched snapshot points.");
            if (end.Position < start.Position)
                throw new ArgumentOutOfRangeException(nameof(end));
            this.start = start;
            length = end - start;
        }
        public SnapshotSpan(SnapshotPoint start, int length)
        {
            if (length < 0 || start.Position + length > start.Snapshot.Length)
                throw new ArgumentOutOfRangeException(nameof(length));
            this.start = start;
            this.length = length;
        }

        public static implicit operator Span(SnapshotSpan snapshotSpan) => snapshotSpan.Span;
        public string GetText() => Snapshot.GetText(Span);
        public SnapshotSpan TranslateTo(ITextSnapshot targetSnapshot, SpanTrackingMode spanTrackingMode)
        {
            if (targetSnapshot == Snapshot)
                return this;
            if (targetSnapshot is null)
                throw new ArgumentNullException(nameof(targetSnapshot));
            if (!ReferenceEquals(targetSnapshot.TextBuffer, Snapshot.TextBuffer))
                throw new ArgumentException("The target snapshot is from a different buffer.");
            var s = VersionTracking.TrackSpan(Snapshot.Version, Span, spanTrackingMode, targetSnapshot.Version);
            return new SnapshotSpan(targetSnapshot, s);
        }
        public bool Contains(int position) => Span.Contains(position);
        public bool Contains(SnapshotPoint point) { EnsureSnapshot(point.Snapshot); return Span.Contains(point.Position); }
        public bool Contains(Span simpleSpan) => Span.Contains(simpleSpan);
        public bool Contains(SnapshotSpan snapshotSpan) { EnsureSnapshot(snapshotSpan.Snapshot); return Span.Contains(snapshotSpan.Span); }
        public bool OverlapsWith(Span simpleSpan) => Span.OverlapsWith(simpleSpan);
        public bool OverlapsWith(SnapshotSpan snapshotSpan) { EnsureSnapshot(snapshotSpan.Snapshot); return Span.OverlapsWith(snapshotSpan.Span); }
        public SnapshotSpan? Overlap(Span simpleSpan) { var s = Span.Overlap(simpleSpan); return s.HasValue ? new SnapshotSpan(Snapshot, s.Value) : null; }
        public SnapshotSpan? Overlap(SnapshotSpan snapshotSpan) { EnsureSnapshot(snapshotSpan.Snapshot); return Overlap(snapshotSpan.Span); }
        public bool IntersectsWith(Span simpleSpan) => Span.IntersectsWith(simpleSpan);
        public bool IntersectsWith(SnapshotSpan snapshotSpan) { EnsureSnapshot(snapshotSpan.Snapshot); return Span.IntersectsWith(snapshotSpan.Span); }
        public SnapshotSpan? Intersection(Span simpleSpan) { var s = Span.Intersection(simpleSpan); return s.HasValue ? new SnapshotSpan(Snapshot, s.Value) : null; }
        public SnapshotSpan? Intersection(SnapshotSpan snapshotSpan) { EnsureSnapshot(snapshotSpan.Snapshot); return Intersection(snapshotSpan.Span); }
        private void EnsureSnapshot(ITextSnapshot snapshot)
        {
            if (!ReferenceEquals(Snapshot, snapshot))
                throw new ArgumentException("The snapshot spans are from different snapshots.");
        }
        public override int GetHashCode() => Snapshot is not null ? Span.GetHashCode() ^ Snapshot.GetHashCode() : 0;
        public override string ToString() => Span.ToString();
        public override bool Equals(object? obj) => obj is SnapshotSpan other && other == this;
        public static bool operator ==(SnapshotSpan left, SnapshotSpan right) =>
            ReferenceEquals(left.Snapshot, right.Snapshot) && left.Start.Position == right.Start.Position && left.Length == right.Length;
        public static bool operator !=(SnapshotSpan left, SnapshotSpan right) => !(left == right);
    }

    public class NormalizedSpanCollection : ReadOnlyCollection<Span>
    {
        public new static readonly NormalizedSpanCollection Empty = new NormalizedSpanCollection();
        public NormalizedSpanCollection() : base(Array.Empty<Span>()) { }
        public NormalizedSpanCollection(Span span) : base(new[] { span }) { }
        public NormalizedSpanCollection(IEnumerable<Span> spans) : base(Normalize(spans)) { }
        private static IList<Span> Normalize(IEnumerable<Span> spans)
        {
            var list = spans.Where(s => !s.IsEmpty).OrderBy(s => s.Start).ThenBy(s => s.Length).ToList();
            var result = new List<Span>();
            foreach (var s in list)
            {
                if (result.Count == 0 || s.Start > result[result.Count - 1].End)
                    result.Add(s);
                else
                {
                    var last = result[result.Count - 1];
                    result[result.Count - 1] = Span.FromBounds(last.Start, Math.Max(last.End, s.End));
                }
            }
            return result;
        }
        public static NormalizedSpanCollection Union(NormalizedSpanCollection left, NormalizedSpanCollection right) =>
            new NormalizedSpanCollection(left.Concat(right));
        public static NormalizedSpanCollection Overlap(NormalizedSpanCollection left, NormalizedSpanCollection right)
        {
            var result = new List<Span>();
            int i = 0, j = 0;
            while (i < left.Count && j < right.Count)
            {
                var a = left[i]; var b = right[j];
                var ov = a.Overlap(b);
                if (ov.HasValue && !ov.Value.IsEmpty) result.Add(ov.Value);
                if (a.End < b.End) i++; else j++;
            }
            return new NormalizedSpanCollection(result);
        }
        public static NormalizedSpanCollection Intersection(NormalizedSpanCollection left, NormalizedSpanCollection right) =>
            new NormalizedSpanCollection(left.SelectMany(a => right.Select(b => a.Intersection(b))).Where(s => s.HasValue).Select(s => s!.Value));
        public static NormalizedSpanCollection Difference(NormalizedSpanCollection left, NormalizedSpanCollection right)
        {
            var result = new List<Span>();
            foreach (var span in left)
            {
                var pieces = new List<Span> { span };
                foreach (var r in right)
                {
                    var next = new List<Span>();
                    foreach (var p in pieces)
                    {
                        if (!p.OverlapsWith(r)) { next.Add(p); continue; }
                        if (p.Start < r.Start) next.Add(Span.FromBounds(p.Start, r.Start));
                        if (r.End < p.End) next.Add(Span.FromBounds(r.End, p.End));
                    }
                    pieces = next;
                }
                result.AddRange(pieces);
            }
            return new NormalizedSpanCollection(result);
        }
        public bool OverlapsWith(NormalizedSpanCollection set) => Overlap(this, set).Count > 0;
        public bool OverlapsWith(Span span) => this.Any(s => s.OverlapsWith(span));
        public bool IntersectsWith(NormalizedSpanCollection set) => this.Any(s => set.Any(t => s.IntersectsWith(t)));
        public bool IntersectsWith(Span span) => this.Any(s => s.IntersectsWith(span));
        public override string ToString() => "{" + string.Join(",", this.Select(s => s.ToString())) + "}";
    }

    public sealed class NormalizedSnapshotSpanCollection : IList<SnapshotSpan>, IList
    {
        private readonly List<SnapshotSpan> _spans;
        public static readonly NormalizedSnapshotSpanCollection Empty = new NormalizedSnapshotSpanCollection();

        public NormalizedSnapshotSpanCollection() => _spans = new List<SnapshotSpan>();
        public NormalizedSnapshotSpanCollection(SnapshotSpan span) => _spans = span.IsEmpty ? new List<SnapshotSpan>() : new List<SnapshotSpan> { span };
        public NormalizedSnapshotSpanCollection(ITextSnapshot snapshot, Span span) : this(snapshot, new[] { span }) { }
        public NormalizedSnapshotSpanCollection(ITextSnapshot snapshot, IEnumerable<Span> spans)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            var ns = new NormalizedSpanCollection(spans ?? Enumerable.Empty<Span>());
            _spans = ns.Select(s => new SnapshotSpan(snapshot, s)).ToList();
        }
        public NormalizedSnapshotSpanCollection(ITextSnapshot snapshot, NormalizedSpanCollection spans) : this(snapshot, (IEnumerable<Span>)spans) { }
        public NormalizedSnapshotSpanCollection(ITextSnapshot snapshot, IList<Span> spans) : this(snapshot, (IEnumerable<Span>)spans) { }
        public NormalizedSnapshotSpanCollection(IEnumerable<SnapshotSpan> snapshotSpans)
        {
            if (snapshotSpans is null) throw new ArgumentNullException(nameof(snapshotSpans));
            var list = snapshotSpans.Where(s => !s.IsEmpty).ToList();
            if (list.Count == 0) { _spans = new List<SnapshotSpan>(); return; }
            var snap = list[0].Snapshot;
            if (list.Any(s => !ReferenceEquals(s.Snapshot, snap)))
                throw new ArgumentException("All snapshot spans must belong to the same snapshot.");
            list.Sort((a, b) => a.Start.Position.CompareTo(b.Start.Position));
            var result = new List<SnapshotSpan>();
            foreach (var sp in list)
            {
                if (result.Count == 0 || sp.Start.Position > result[result.Count - 1].End.Position)
                    result.Add(sp);
                else
                {
                    var last = result[result.Count - 1];
                    result[result.Count - 1] = new SnapshotSpan(last.Start, Math.Max(last.End.Position, sp.End.Position) - last.Start.Position);
                }
            }
            _spans = result;
        }
        public NormalizedSnapshotSpanCollection(IList<SnapshotSpan> snapshotSpans) : this((IEnumerable<SnapshotSpan>)snapshotSpans) { }

        public SnapshotSpan this[int index]
        {
            get => _spans[index];
            set => throw new NotSupportedException();
        }
        public int Count => _spans.Count;
        public bool IsReadOnly => true;
        public IEnumerator<SnapshotSpan> GetEnumerator() => _spans.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool Contains(SnapshotSpan item) => _spans.Contains(item);
        public int IndexOf(SnapshotSpan item) => _spans.IndexOf(item);
        public void CopyTo(SnapshotSpan[] array, int arrayIndex) => _spans.CopyTo(array, arrayIndex);
        void ICollection<SnapshotSpan>.Add(SnapshotSpan item) => throw new NotSupportedException();
        void ICollection<SnapshotSpan>.Clear() => throw new NotSupportedException();
        bool ICollection<SnapshotSpan>.Remove(SnapshotSpan item) => throw new NotSupportedException();
        void IList<SnapshotSpan>.Insert(int index, SnapshotSpan item) => throw new NotSupportedException();
        void IList<SnapshotSpan>.RemoveAt(int index) => throw new NotSupportedException();
        bool IList.IsFixedSize => true;
        bool IList.IsReadOnly => true;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        bool IList.Contains(object? value) => value is SnapshotSpan s && Contains(s);
        int IList.IndexOf(object? value) => value is SnapshotSpan s ? IndexOf(s) : -1;
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
        void ICollection.CopyTo(Array array, int index)
        {
            if (array is null) throw new ArgumentNullException(nameof(array));
            for (int i = 0; i < _spans.Count; i++) array.SetValue(_spans[i], index + i);
        }
        public NormalizedSnapshotSpanCollection CloneAndTrackTo(ITextSnapshot targetSnapshot, SpanTrackingMode mode) =>
            new NormalizedSnapshotSpanCollection(_spans.Select(s => s.TranslateTo(targetSnapshot, mode)));
        public static implicit operator NormalizedSpanCollection(NormalizedSnapshotSpanCollection spans) =>
            new NormalizedSpanCollection(spans._spans.Select(s => s.Span));
        public static NormalizedSnapshotSpanCollection Union(NormalizedSnapshotSpanCollection left, NormalizedSnapshotSpanCollection right) =>
            new NormalizedSnapshotSpanCollection(left.Concat(right));
        public static NormalizedSnapshotSpanCollection Overlap(NormalizedSnapshotSpanCollection left, NormalizedSnapshotSpanCollection right)
        {
            if (left.Count == 0 || right.Count == 0) return Empty;
            var snap = left[0].Snapshot;
            return new NormalizedSnapshotSpanCollection(snap, NormalizedSpanCollection.Overlap(left, right));
        }
        public static NormalizedSnapshotSpanCollection Intersection(NormalizedSnapshotSpanCollection left, NormalizedSnapshotSpanCollection right)
        {
            if (left.Count == 0 || right.Count == 0) return Empty;
            var snap = left[0].Snapshot;
            return new NormalizedSnapshotSpanCollection(snap, NormalizedSpanCollection.Intersection(left, right));
        }
        public static NormalizedSnapshotSpanCollection Difference(NormalizedSnapshotSpanCollection left, NormalizedSnapshotSpanCollection right)
        {
            if (left.Count == 0) return Empty;
            var snap = left[0].Snapshot;
            return new NormalizedSnapshotSpanCollection(snap, NormalizedSpanCollection.Difference(left, right));
        }
        public bool OverlapsWith(NormalizedSnapshotSpanCollection set) => Overlap(this, set).Count > 0;
        public bool OverlapsWith(SnapshotSpan span) => _spans.Any(s => s.OverlapsWith(span));
        public bool IntersectsWith(NormalizedSnapshotSpanCollection set) => _spans.Any(s => set._spans.Any(t => s.IntersectsWith(t)));
        public bool IntersectsWith(SnapshotSpan span) => _spans.Any(s => s.IntersectsWith(span));
        public static bool operator ==(NormalizedSnapshotSpanCollection? left, NormalizedSnapshotSpanCollection? right) => ReferenceEquals(left, right) || (left is not null && right is not null && left.Equals(right));
        public static bool operator !=(NormalizedSnapshotSpanCollection? left, NormalizedSnapshotSpanCollection? right) => !(left == right);
        public override bool Equals(object? obj) =>
            obj is NormalizedSnapshotSpanCollection other && _spans.SequenceEqual(other._spans);
        public override int GetHashCode()
        {
            int h = 0;
            foreach (var s in _spans) h ^= s.GetHashCode();
            return h;
        }
        public override string ToString() => $"[{Count}]";
    }
}
