// GPLv3-compatible classic dnSpy Text.Classification contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Utilities;
using dnSpy.Contracts.Text;

namespace dnSpy.Contracts.Text
{
    public sealed class CachedTextColorsCollection
    {
        public static readonly CachedTextColorsCollection Empty = new CachedTextColorsCollection().Freeze();
        public int Count => _colorsList.Count;
        public int TextLength => _currentOffset;
        public SpanData<object> this[int index] => _colorsList[index];
        private readonly List<SpanData<object>> _colorsList = new();
        private int _currentOffset;
        private bool _frozen;

        public CachedTextColorsCollection() { }

        public CachedTextColorsCollection Freeze()
        {
            _frozen = true;
            return this;
        }

        public void Append(object color, string text)
        {
            if (_frozen) throw new InvalidOperationException("Instance is frozen");
            if (text is null) throw new ArgumentNullException(nameof(text));
            Append(color, text, 0, text.Length);
        }

        public void Append(object color, string text, int index, int length)
        {
            if (_frozen) throw new InvalidOperationException("Instance is frozen");
            if (text is null) throw new ArgumentNullException(nameof(text));
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if ((uint)(index + length) > (uint)text.Length) throw new ArgumentOutOfRangeException(nameof(length));
            if (length == 0) return;
            _colorsList.Add(new SpanData<object>(new Span(_currentOffset, length), color));
            _currentOffset += length;
        }

        public int GetStartIndex(int position)
        {
            var list = _colorsList;
            int lo = 0, hi = list.Count - 1;
            while (lo <= hi)
            {
                int index = (lo + hi) / 2;
                var spanData = list[index];
                if (position < spanData.Span.Start)
                    hi = index - 1;
                else if (position >= spanData.Span.End)
                    lo = index + 1;
                else
                {
                    if (index > 0 && list[index - 1].Span.End == position)
                        return index - 1;
                    return index;
                }
            }
            if ((uint)hi < (uint)list.Count && list[hi].Span.End == position)
                return hi;
            return lo < list.Count ? lo : -1;
        }
    }
}

namespace dnSpy.Contracts.Text.Classification
{
    [Flags]
    public enum TextElementFlags
    {
        None = 0,
        FilterOutNewLines = 0x00000001,
        WrapMask = 0x0000000C,
        NoWrap = 0x00000000,
        WrapWithOverflow = 0x00000004,
        Wrap = 0x00000008,
        TrimmingMask = 0x00000030,
        NoTrimming = 0x00000000,
        CharacterEllipsis = 0x00000010,
        WordEllipsis = 0x00000020,
    }

    public class TextClassifierContext : IPropertyOwner
    {
        private PropertyCollection? _properties;
        public PropertyCollection Properties
        {
            get
            {
                if (_properties is null)
                    Interlocked.CompareExchange(ref _properties, new PropertyCollection(), null);
                return _properties!;
            }
        }
        public string Text { get; }
        public string Tag { get; }
        public bool Colorize { get; }
        public IReadOnlyCollection<SpanData<object>> Colors { get; }

        public TextClassifierContext(string text, string? tag, bool colorize, IReadOnlyCollection<SpanData<object>>? colors = null)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
            Tag = tag ?? string.Empty;
            Colorize = colorize;
            Colors = colors ?? Array.Empty<SpanData<object>>();
        }
    }

    public sealed class TextClassificationTag
    {
        public Span Span { get; }
        public IClassificationType ClassificationType { get; }
        public TextClassificationTag(Span span, IClassificationType classificationType)
        {
            Span = span;
            ClassificationType = classificationType ?? throw new ArgumentNullException(nameof(classificationType));
        }
    }

    public interface ITextClassifier
    {
        IEnumerable<TextClassificationTag> GetTags(TextClassifierContext context);
    }

    public interface ITextClassifierAggregator : ITextClassifier, IDisposable { }

    public interface ITextClassifierAggregatorService
    {
        ITextClassifierAggregator Create(IContentType contentType);
    }

    public interface ITextClassifierProvider
    {
        ITextClassifier? Create(IContentType contentType);
    }

    public interface ITextClassifierProviderMetadata
    {
        IContentType? ContentType { get; }
    }

    public interface ITextElementFactory
    {
        System.Windows.FrameworkElement Create(IClassificationFormatMap classificationFormatMap, string text, IList<TextClassificationTag> tags, TextElementFlags flags);
    }

    public interface ITextElementProvider
    {
        System.Windows.FrameworkElement CreateTextElement(IClassificationFormatMap classificationFormatMap, TextClassifierContext context, string contentType, TextElementFlags flags);
        System.Windows.FrameworkElement CreateTextElement(IClassificationFormatMap classificationFormatMap, TextClassifierContext context, IContentType? contentType, TextElementFlags flags);
    }

    public interface IThemeClassificationTypeService
    {
        IClassificationType GetClassificationType(TextColor color);
    }

    public sealed class TextClassifierTextColorWriter : ITextColorWriter
    {
        public string Text => _sb.ToString();
        public int Length => _sb.Length;
        public List<SpanData<object>> Colors => _colors;
        private readonly List<SpanData<object>> _colors = new();
        private readonly StringBuilder _sb = new();
        public TextClassifierTextColorWriter() { }
        public void Write(TextColor color, string? text) => Write(color.Box(), text);
        public void Write(object color, string? text)
        {
            if (text is null)
                return;
            _colors.Add(new SpanData<object>(new Span(_sb.Length, text.Length), color));
            _sb.Append(text);
        }
        public void Clear() { _colors.Clear(); _sb.Clear(); }
        public override string ToString() => Text;
    }

public static class PredefinedTextClassifierTags {
		public static readonly string MethodBodyEditor = nameof(MethodBodyEditor);

		public static readonly string DocListDialogName = "Name";

		public static readonly string DocListDialogCount = "DocumentCount";

		public static readonly string GacDialogName = "Name";

		public static readonly string GacDialogVersion = "Version";

		public static readonly string TabsDialogName = "Name";

		public static readonly string TabsDialogModule = "Module";

		public static readonly string TabsDialogPath = "Path";

		public static readonly string BookmarksWindowName = "Name";

		public static readonly string BookmarksWindowLabels = "Labels";

		public static readonly string BookmarksWindowLocation = "Location";

		public static readonly string BookmarksWindowModule = "Module";

		public static readonly string CodeBreakpointsWindowName = "Name";

		public static readonly string CodeBreakpointsWindowLabels = "Labels";

		public static readonly string CodeBreakpointsWindowCondition = "Condition";

		public static readonly string CodeBreakpointsWindowHitCount = "HitCount";

		public static readonly string CodeBreakpointsWindowFilter = "Filter";

		public static readonly string CodeBreakpointsWindowWhenHit = "WhenHit";

		public static readonly string CodeBreakpointsWindowModule = "Module";

		public static readonly string ModuleBreakpointsWindowModuleName = "ModuleName";

		public static readonly string ModuleBreakpointsWindowOrder = "Order";

		public static readonly string ModuleBreakpointsWindowModuleAppDomainName = "AppDomainName";

		public static readonly string ModuleBreakpointsWindowProcessName = "ProcessName";

		public static readonly string CallStackWindowName = "Name";

		public static readonly string AttachToProcessWindowProcess = "Process";

		public static readonly string AttachToProcessWindowPid = "PID";

		public static readonly string AttachToProcessWindowTitle = "Title";

		public static readonly string AttachToProcessWindowType = "Type";

		public static readonly string AttachToProcessWindowMachine = "Machine";

		public static readonly string AttachToProcessWindowFullPath = "Path";

		public static readonly string AttachToProcessWindowCommandLine = "CommandLine";

		public static readonly string ExceptionSettingsWindowName = "Name";

		public static readonly string ExceptionSettingsWindowCategory = "Category";

		public static readonly string ExceptionSettingsWindowConditions = "Conditions";

		public static readonly string LocalsWindowName = "Name";

		public static readonly string LocalsWindowValue = "Value";

		public static readonly string LocalsWindowType = "Type";

		public static readonly string AutosWindowName = "Name";

		public static readonly string AutosWindowValue = "Value";

		public static readonly string AutosWindowType = "Type";

		public static readonly string StaticFieldsWindowName = "Name";

		public static readonly string StaticFieldsWindowValue = "Value";

		public static readonly string StaticFieldsWindowType = "Type";

		public static readonly string WatchWindowName = "Name";

		public static readonly string WatchWindowValue = "Value";

		public static readonly string WatchWindowType = "Type";

		public static readonly string ModulesWindowName = "Name";

		public static readonly string ModulesWindowPath = "Path";

		public static readonly string ModulesWindowOptimized = "Optimized";

		public static readonly string ModulesWindowDynamic = "Dynamic";

		public static readonly string ModulesWindowInMemory = "InMemory";

		public static readonly string ModulesWindowOrder = "Order";

		public static readonly string ModulesWindowVersion = "Version";

		public static readonly string ModulesWindowTimestamp = "Timestamp";

		public static readonly string ModulesWindowAddress = "Address";

		public static readonly string ModulesWindowProcess = "Process";

		public static readonly string ModulesWindowAppDomain = "AppDomain";

		public static readonly string ThreadsWindowId = "ID";

		public static readonly string ThreadsWindowManagedId = "ManagedId";

		public static readonly string ThreadsWindowCategoryText = "CategoryText";

		public static readonly string ThreadsWindowName = "Name";

		public static readonly string ThreadsWindowLocation = "Location";

		public static readonly string ThreadsWindowPriority = "Priority";

		public static readonly string ThreadsWindowAffinityMask = "AffinityMask";

		public static readonly string ThreadsWindowSuspended = "SuspendedCount";

		public static readonly string ThreadsWindowProcess = "ProcessName";

		public static readonly string ThreadsWindowAppDomain = "AppDomain";

		public static readonly string ThreadsWindowUserState = "State";

		public static readonly string ProcessesWindowName = "Name";

		public static readonly string ProcessesWindowId = "ID";

		public static readonly string ProcessesWindowTitle = "Title";

		public static readonly string ProcessesWindowState = "State";

		public static readonly string ProcessesWindowDebugging = "Debugging";

		public static readonly string ProcessesWindowArchitecture = "Architecture";

		public static readonly string ProcessesWindowPath = "Path";

		public static readonly string OptionsDialogText = "Text";
	}
}
