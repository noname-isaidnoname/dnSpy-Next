// Tagging contracts for Microsoft.VisualStudio.Text.Logic (15.0.0.0).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;

namespace Microsoft.VisualStudio.Text.Tagging
{
    public interface ITag { }

    public interface ITagger<out T> where T : ITag
    {
        event EventHandler<SnapshotSpanEventArgs> TagsChanged;
        IEnumerable<ITagSpan<T>> GetTags(NormalizedSnapshotSpanCollection spans);
    }

    public interface ITaggerProvider
    {
        ITagger<T> CreateTagger<T>(ITextBuffer buffer) where T : ITag;
    }

    public interface ITagSpan<out T> where T : ITag
    {
        T Tag { get; }
        SnapshotSpan Span { get; }
    }

    public class TagSpan<T> : ITagSpan<T> where T : ITag
    {
        public T Tag { get; private set; }
        public SnapshotSpan Span { get; private set; }
        public TagSpan(SnapshotSpan span, T tag)
        {
            Tag = tag ?? throw new ArgumentNullException(nameof(tag));
            Span = span;
        }
    }

    public interface IClassificationTag : ITag
    {
        IClassificationType ClassificationType { get; }
    }

    public class ClassificationTag : IClassificationTag
    {
        public IClassificationType ClassificationType { get; private set; }
        public ClassificationTag(IClassificationType type) =>
            ClassificationType = type ?? throw new ArgumentNullException(nameof(type));
    }

    public sealed class TagTypeAttribute : Microsoft.VisualStudio.Utilities.MultipleBaseMetadataAttribute
    {
        public Type TagTypes { get; }
        public Type TagType => TagTypes;
        public TagTypeAttribute(Type tagType)
        {
            if (tagType is null)
                throw new ArgumentNullException(nameof(tagType));
            if (!typeof(ITag).IsAssignableFrom(tagType))
                throw new ArgumentException("Given type must derive from ITag", nameof(tagType));
            TagTypes = tagType;
        }
    }

    public interface IMappingTagSpan<out T> where T : ITag
    {
        T Tag { get; }
        IMappingSpan Span { get; }
    }

    public class MappingTagSpan<T> : IMappingTagSpan<T> where T : ITag
    {
        public T Tag { get; }
        public IMappingSpan Span { get; }
        public MappingTagSpan(IMappingSpan span, T tag)
        {
            Span = span ?? throw new ArgumentNullException(nameof(span));
            Tag = tag;
        }
    }

    public interface ITagAggregator<out T> : IDisposable where T : ITag
    {
        IBufferGraph BufferGraph { get; }
        event EventHandler<TagsChangedEventArgs> TagsChanged;
        event EventHandler<BatchedTagsChangedEventArgs> BatchedTagsChanged;
        IEnumerable<IMappingTagSpan<T>> GetTags(SnapshotSpan span);
        IEnumerable<IMappingTagSpan<T>> GetTags(IMappingSpan span);
        IEnumerable<IMappingTagSpan<T>> GetTags(NormalizedSnapshotSpanCollection snapshotSpans);
    }

    public interface IBufferTagAggregatorFactoryService
    {
        ITagAggregator<T> CreateTagAggregator<T>(ITextBuffer textBuffer) where T : ITag;
        ITagAggregator<T> CreateTagAggregator<T>(ITextBuffer textBuffer, TagAggregatorOptions options) where T : ITag;
    }

    [Flags]
    public enum TagAggregatorOptions
    {
        None = 0,
        MapByContentType = 1
    }

    public class TagsChangedEventArgs : EventArgs
    {
        public IMappingSpan Span { get; }
        public TagsChangedEventArgs(IMappingSpan span) =>
            Span = span ?? throw new ArgumentNullException(nameof(span));
    }

    public class BatchedTagsChangedEventArgs : EventArgs
    {
        public ReadOnlyCollection<IMappingSpan> Spans { get; }
        public BatchedTagsChangedEventArgs(IList<IMappingSpan> spans)
        {
            if (spans is null) throw new ArgumentNullException(nameof(spans));
            Spans = new ReadOnlyCollection<IMappingSpan>(new List<IMappingSpan>(spans));
        }
    }

    public class UrlTag : IUrlTag
    {
        public string Url { get; }
        public UrlTag(string url) => Url = url;
    }

    public interface IUrlTag : ITag
    {
        string Url { get; }
    }

    public class TrackingTagSpan<T> : ITagSpan<T> where T : ITag
    {
        private readonly ITrackingSpan span;
        public ITrackingSpan Span2 => span;
        public SnapshotSpan Span => span.GetSpan(span.TextBuffer.CurrentSnapshot);
        public T Tag { get; }
        public TrackingTagSpan(ITrackingSpan span, T tag)
        {
            this.span = span ?? throw new ArgumentNullException(nameof(span));
            Tag = tag;
        }
    }
}
