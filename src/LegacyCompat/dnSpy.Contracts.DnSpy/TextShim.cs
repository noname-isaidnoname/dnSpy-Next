// GPLv3-compatible classic dnSpy contract additions (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.Text;

namespace dnSpy.Contracts.Text
{
    public readonly struct SpanData<TData>
    {
        public Span Span { get; }
        public TData Data { get; }
        public SpanData(Span span, TData data)
        {
            Span = span;
            Data = data;
        }
        public override string ToString() => "[" + Span.ToString() + "]";
    }

    public sealed class SpanDataCollection<TData> : IEnumerable<SpanData<TData>>
    {
        public static readonly SpanDataCollection<TData> Empty = new(Array.Empty<SpanData<TData>>());
        public int Count => _spanDataArray.Length;
        public SpanData<TData> this[int index] => _spanDataArray[index];
        private readonly SpanData<TData>[] _spanDataArray;

        public SpanDataCollection(SpanData<TData>[] spanDataArray)
        {
            _spanDataArray = spanDataArray ?? throw new ArgumentNullException(nameof(spanDataArray));
        }

        public SpanData<TData>? Find(int position, bool allowIntersection = true)
        {
            var array = _spanDataArray;
            int lo = 0, hi = array.Length - 1;
            while (lo <= hi)
            {
                int index = (lo + hi) / 2;
                var spanData = array[index];
                if (position < spanData.Span.Start)
                    hi = index - 1;
                else if (position >= spanData.Span.End)
                    lo = index + 1;
                else
                    return spanData;
            }
            if (allowIntersection && (uint)hi < (uint)array.Length && array[hi].Span.End == position)
                return array[hi];
            return null;
        }

        public IEnumerable<SpanData<TData>> Find(Span span) => Find(span.Start, span.Length);

        public IEnumerable<SpanData<TData>> Find(int position, int length)
        {
            var array = _spanDataArray;
            if (length < 0)
                throw new ArgumentOutOfRangeException(nameof(length));
            if (array.Length == 0 || length == 0)
                yield break;
            int start = position;
            int end = position + length;
            int lo = 0, hi = array.Length - 1, first = array.Length;
            while (lo <= hi)
            {
                int index = (lo + hi) / 2;
                if (array[index].Span.End > start)
                {
                    first = index;
                    hi = index - 1;
                }
                else
                    lo = index + 1;
            }
            for (int i = first; i < array.Length; i++)
            {
                if (array[i].Span.Start >= end)
                    yield break;
                yield return array[i];
            }
        }

        public IEnumerable<SpanData<TData>> FindFrom(int position)
        {
            if (position < 0)
                throw new ArgumentOutOfRangeException(nameof(position));
            var array = _spanDataArray;
            if (array.Length == 0)
                return Array.Empty<SpanData<TData>>();
            int lastPosition = array[array.Length - 1].Span.End;
            int length = lastPosition - position;
            return length < 0 ? Array.Empty<SpanData<TData>>() : Find(position, length);
        }

        public IEnumerator<SpanData<TData>> GetEnumerator() => ((IEnumerable<SpanData<TData>>)_spanDataArray).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _spanDataArray.GetEnumerator();
    }

    public readonly struct SpanDataCollectionBuilder<TData>
    {
        private readonly List<SpanData<TData>> _list;
        public static SpanDataCollectionBuilder<TData> CreateBuilder() => new(0);
        public static SpanDataCollectionBuilder<TData> CreateBuilder(int capacity) => new(capacity);
        private SpanDataCollectionBuilder(int capacity) => _list = new List<SpanData<TData>>(capacity);
        public void Clear() => _list.Clear();
        public void Add(Span span, TData data)
        {
            if (!span.IsEmpty)
                _list.Add(new SpanData<TData>(span, data));
        }
        public SpanDataCollection<TData> Create() =>
            _list.Count == 0 ? SpanDataCollection<TData>.Empty : new SpanDataCollection<TData>(_list.ToArray());
    }

    public struct ColorAndText
    {
        public object Color { get; }
        public string Text { get; }
        public ColorAndText(object color, string text)
        {
            Color = color;
            Text = text;
        }
        public ColorAndText(TextColor color, string text)
        {
            Color = color.Box();
            Text = text;
        }
    }

    public sealed class TextEditorPosition
    {
        public int Position { get; }
        public int VirtualSpaces { get; }
        public bool IsInVirtualSpace => VirtualSpaces > 0;
        public TextEditorPosition(VirtualSnapshotPoint point)
        {
            if (point.Position.Snapshot is null)
                throw new ArgumentException();
            Position = point.Position.Position;
            VirtualSpaces = point.VirtualSpaces;
        }
    }

    public static class LineConstants
    {
        public static readonly char[] newLineChars = new char[] { '\r', '\n', '\u0085', '\u2028', '\u2029' };
    }

}

namespace dnSpy.Contracts.Text.Editor
{
    using dnSpy.Contracts.Command;
    using Microsoft.VisualStudio.Text;
    using Microsoft.VisualStudio.Text.Editor;

    public interface IDsTextView : ITextView, ICommandTargetCollectionProvider { }

    public interface IDsWpfTextView : IWpfTextView, IDsTextView
    {
        void InvalidateClassifications(SnapshotSpan span);
        void SetContainer(System.Windows.UIElement container);
    }

    public interface IDsWpfTextViewHost : IWpfTextViewHost
    {
        new IDsWpfTextView TextView { get; }
    }
}
