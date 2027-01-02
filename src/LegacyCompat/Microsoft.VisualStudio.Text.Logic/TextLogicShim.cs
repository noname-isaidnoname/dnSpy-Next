// GPLv3-compatible shim for Microsoft.VisualStudio.Text.Logic (15.0.0.0): text/classification
// contracts plus working classification registry and virtual snapshot primitives.
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Text;

namespace Microsoft.VisualStudio.Text.Classification
{
    public interface IClassificationType
    {
        string Classification { get; }
        IEnumerable<IClassificationType> BaseTypes { get; }
        bool IsOfType(string type);
    }

    public interface IClassificationTypeRegistryService
    {
        IClassificationType GetClassificationType(string type);
        IClassificationType CreateClassificationType(string type, IEnumerable<IClassificationType> baseTypes);
        IClassificationType CreateTransientClassificationType(IEnumerable<IClassificationType> baseTypes);
        IClassificationType CreateTransientClassificationType(params IClassificationType[] baseTypes);
    }

    public sealed class ClassificationTypeDefinition
    {
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class ClassificationTypeAttribute : Microsoft.VisualStudio.Utilities.MultipleBaseMetadataAttribute
    {
        private string? name;
        public ClassificationTypeAttribute() { }
        public ClassificationTypeAttribute(string? classificationTypeName) => ClassificationTypeNames = classificationTypeName;
        public string? ClassificationTypeNames
        {
            get => name;
            set
            {
                if (value is null)
                    throw new ArgumentNullException(nameof(value));
                if (value.Length == 0)
                    throw new ArgumentOutOfRangeException(nameof(value));
                name = value;
            }
        }
        public string? BaseDefinition { get => name; set => name = value; }
    }

    public interface IClassifier
    {
        event EventHandler<ClassificationChangedEventArgs> ClassificationChanged;
        IList<ClassificationSpan> GetClassificationSpans(SnapshotSpan span);
    }

    public interface IClassifierProvider
    {
        IClassifier GetClassifier(ITextBuffer textBuffer);
    }

    public interface IClassifierAggregatorService
    {
        IClassifier GetClassifier(ITextBuffer textBuffer);
    }

    public class ClassificationSpan
    {
        private readonly SnapshotSpan span;
        private readonly IClassificationType classification;
        public IClassificationType ClassificationType => classification;
        public SnapshotSpan Span => span;
        public ClassificationSpan(SnapshotSpan span, IClassificationType classification)
        {
            this.classification = classification ?? throw new ArgumentNullException(nameof(classification));
            this.span = span;
        }
    }

    public class ClassificationChangedEventArgs : EventArgs
    {
        public SnapshotSpan ChangeSpan { get; }
        public ClassificationChangedEventArgs(SnapshotSpan changeSpan) => ChangeSpan = changeSpan;
    }

    public sealed class ClassificationType : IClassificationType
    {
        private readonly List<IClassificationType> baseTypes;
        public string Classification { get; }
        public IEnumerable<IClassificationType> BaseTypes => baseTypes;

        public ClassificationType(string classification, IEnumerable<IClassificationType>? baseTypes)
        {
            Classification = classification ?? throw new ArgumentNullException(nameof(classification));
            this.baseTypes = baseTypes is null ? new List<IClassificationType>() : new List<IClassificationType>(baseTypes);
        }

        public bool IsOfType(string type)
        {
            if (string.IsNullOrEmpty(type))
                return false;
            if (string.Equals(Classification, type, StringComparison.Ordinal))
                return true;
            foreach (var b in baseTypes)
                if (b.IsOfType(type))
                    return true;
            return false;
        }
        public override string ToString() => Classification;
    }

    /// <summary>Working classification type registry used by classic extension services.</summary>
    public class ClassificationTypeRegistryService : IClassificationTypeRegistryService
    {
        private readonly Dictionary<string, ClassificationType> types = new(StringComparer.Ordinal);
        private readonly object syncLock = new();
        private int transientCounter;

        private static readonly string[] PredefinedNames =
        {
            "character", "comment", "excluded code", "formal language", "identifier", "keyword",
            "literal", "natural language", "number", "operator", "other", "preprocessor keyword",
            "string", "whitespace", "text"
        };

        public ClassificationTypeRegistryService()
        {
            var root = new ClassificationType("formal language", Array.Empty<IClassificationType>());
            types[root.Classification] = root;
            foreach (var n in PredefinedNames)
            {
                if (n == "formal language") continue;
                types[n] = new ClassificationType(n, new IClassificationType[] { root });
            }
        }

        public IClassificationType GetClassificationType(string type)
        {
            if (type is null)
                throw new ArgumentNullException(nameof(type));
            lock (syncLock)
            {
                if (types.TryGetValue(type, out var found))
                    return found;
                // Classic extensions assume their exported classification types are registered by the
                // host. Auto-create unknown names instead of returning null so their taggers still run.
                var created = new ClassificationType(type, Array.Empty<IClassificationType>());
                types[type] = created;
                return created;
            }
        }

        public IClassificationType CreateClassificationType(string type, IEnumerable<IClassificationType> baseTypes)
        {
            if (string.IsNullOrEmpty(type))
                throw new ArgumentNullException(nameof(type));
            var list = baseTypes?.Where(b => b is not null).ToList() ?? new List<IClassificationType>();
            lock (syncLock)
            {
                if (types.TryGetValue(type, out var existing))
                    return existing;
                var created = new ClassificationType(type, list);
                types[type] = created;
                return created;
            }
        }

        public IClassificationType CreateTransientClassificationType(IEnumerable<IClassificationType> baseTypes) =>
            CreateTransientClassificationType(baseTypes?.ToArray() ?? Array.Empty<IClassificationType>());

        public IClassificationType CreateTransientClassificationType(params IClassificationType[] baseTypes)
        {
            var list = baseTypes ?? Array.Empty<IClassificationType>();
            string name = list.Length > 0 && list[0].Classification is { Length: > 0 } first
                ? first + "-transient-" + System.Threading.Interlocked.Increment(ref transientCounter)
                : "transient-" + System.Threading.Interlocked.Increment(ref transientCounter);
            return new ClassificationType(name, list);
        }
    }
}

namespace Microsoft.VisualStudio.Text
{
    public interface ITextDataModel
    {
        Microsoft.VisualStudio.Utilities.IContentType ContentType { get; }
        ITextBuffer DocumentBuffer { get; }
        ITextBuffer DataBuffer { get; }
        event EventHandler<TextDataModelContentTypeChangedEventArgs> ContentTypeChanged;
    }

    public class TextDataModelContentTypeChangedEventArgs : EventArgs
    {
        public Microsoft.VisualStudio.Utilities.IContentType BeforeContentType { get; }
        public Microsoft.VisualStudio.Utilities.IContentType AfterContentType { get; }
        public TextDataModelContentTypeChangedEventArgs(Microsoft.VisualStudio.Utilities.IContentType beforeContentType, Microsoft.VisualStudio.Utilities.IContentType afterContentType)
        {
            BeforeContentType = beforeContentType;
            AfterContentType = afterContentType;
        }
    }

    public struct VirtualSnapshotPoint : IComparable<VirtualSnapshotPoint>
    {
        private readonly SnapshotPoint position;
        private readonly int virtualSpaces;

        public SnapshotPoint Position => position;
        public int VirtualSpaces => virtualSpaces;
        public bool IsInVirtualSpace => virtualSpaces > 0;

        public VirtualSnapshotPoint(SnapshotPoint position)
        {
            this.position = position;
            virtualSpaces = 0;
        }
        public VirtualSnapshotPoint(ITextSnapshot snapshot, int position) : this(new SnapshotPoint(snapshot, position)) { }
        public VirtualSnapshotPoint(SnapshotPoint position, int virtualSpaces)
        {
            if (virtualSpaces < 0)
                throw new ArgumentOutOfRangeException(nameof(virtualSpaces));
            if (virtualSpaces != 0 && position.GetContainingLine().End != position)
                virtualSpaces = 0;
            this.position = position;
            this.virtualSpaces = virtualSpaces;
        }
        public VirtualSnapshotPoint(ITextSnapshotLine line, int offset)
        {
            if (line is null) throw new ArgumentNullException(nameof(line));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (offset <= line.Length)
            {
                position = line.Start + offset;
                virtualSpaces = 0;
            }
            else
            {
                position = line.End;
                virtualSpaces = offset - line.Length;
            }
        }

        public VirtualSnapshotPoint TranslateTo(ITextSnapshot snapshot) => TranslateTo(snapshot, PointTrackingMode.Positive);
        public VirtualSnapshotPoint TranslateTo(ITextSnapshot snapshot, PointTrackingMode trackingMode)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            if (snapshot == position.Snapshot) return this;
            var p = position.TranslateTo(snapshot, trackingMode);
            return IsInVirtualSpace && p.GetContainingLine().End == p
                ? new VirtualSnapshotPoint(p, virtualSpaces)
                : new VirtualSnapshotPoint(p);
        }

        public override int GetHashCode() => position.GetHashCode() ^ virtualSpaces.GetHashCode();
        public override bool Equals(object? obj) => obj is VirtualSnapshotPoint other && other == this;
        public static bool operator ==(VirtualSnapshotPoint left, VirtualSnapshotPoint right) =>
            left.position == right.position && left.virtualSpaces == right.virtualSpaces;
        public static bool operator !=(VirtualSnapshotPoint left, VirtualSnapshotPoint right) => !(left == right);
        public static bool operator >(VirtualSnapshotPoint left, VirtualSnapshotPoint right) => left.CompareTo(right) > 0;
        public static bool operator >=(VirtualSnapshotPoint left, VirtualSnapshotPoint right) => left.CompareTo(right) >= 0;
        public static bool operator <(VirtualSnapshotPoint left, VirtualSnapshotPoint right) => left.CompareTo(right) < 0;
        public static bool operator <=(VirtualSnapshotPoint left, VirtualSnapshotPoint right) => left.CompareTo(right) <= 0;
        public static VirtualSnapshotPoint operator +(VirtualSnapshotPoint point, int offset) =>
            new VirtualSnapshotPoint(point.Position + offset, point.virtualSpaces);
        public static VirtualSnapshotPoint operator -(VirtualSnapshotPoint point, int offset) =>
            new VirtualSnapshotPoint(point.Position - offset, point.virtualSpaces);
        public static int operator -(VirtualSnapshotPoint start, VirtualSnapshotPoint other) =>
            (start.position - other.position) + (start.virtualSpaces - other.virtualSpaces);
        public int CompareTo(VirtualSnapshotPoint other)
        {
            int c = position.CompareTo(other.position);
            return c != 0 ? c : virtualSpaces.CompareTo(other.virtualSpaces);
        }
        public override string ToString() => $"{position}+{virtualSpaces}";
    }

    public struct VirtualSnapshotSpan
    {
        private readonly VirtualSnapshotPoint start;
        private readonly VirtualSnapshotPoint end;

        public VirtualSnapshotPoint Start => start;
        public VirtualSnapshotPoint End => end;
        public ITextSnapshot Snapshot => start.Position.Snapshot;
        public SnapshotSpan SnapshotSpan => new SnapshotSpan(start.Position, end.Position);
        public int Length
        {
            get
            {
                if (start.Position == end.Position)
                    return end.VirtualSpaces - start.VirtualSpaces;
                return SnapshotSpan.Length + end.VirtualSpaces;
            }
        }
        public bool IsInVirtualSpace => start.IsInVirtualSpace || end.IsInVirtualSpace;
        public bool IsEmpty => start == end;

        public VirtualSnapshotSpan(SnapshotSpan snapshotSpan)
        {
            start = new VirtualSnapshotPoint(snapshotSpan.Start);
            end = new VirtualSnapshotPoint(snapshotSpan.End);
        }
        public VirtualSnapshotSpan(VirtualSnapshotPoint start, VirtualSnapshotPoint end)
        {
            if (start.Position.Snapshot is null || end.Position.Snapshot is null)
                throw new ArgumentException("The VirtualSnapshotPoint is not initialized.");
            if (!ReferenceEquals(start.Position.Snapshot, end.Position.Snapshot))
                throw new ArgumentException("The specified VirtualSnapshotPoints belong to different ITextSnapshots.");
            if (end < start)
                throw new ArgumentOutOfRangeException(nameof(end));
            this.start = start;
            this.end = end;
        }

        public string GetText() => SnapshotSpan.GetText();
        public bool Contains(VirtualSnapshotPoint virtualPoint) => virtualPoint >= start && virtualPoint < end;
        public bool Contains(VirtualSnapshotSpan virtualSpan) => virtualSpan.start >= start && virtualSpan.end <= end;
        public bool OverlapsWith(VirtualSnapshotSpan virtualSpan) =>
            (start > virtualSpan.start ? start : virtualSpan.start) < (end < virtualSpan.end ? end : virtualSpan.end);
        public VirtualSnapshotSpan? Overlap(VirtualSnapshotSpan virtualSpan)
        {
            var s = start > virtualSpan.start ? start : virtualSpan.start;
            var e = end < virtualSpan.end ? end : virtualSpan.end;
            return s < e ? new VirtualSnapshotSpan(s, e) : (VirtualSnapshotSpan?)null;
        }
        public bool IntersectsWith(VirtualSnapshotSpan virtualSpan) => virtualSpan.start <= end && virtualSpan.end >= start;
        public VirtualSnapshotSpan? Intersection(VirtualSnapshotSpan virtualSpan)
        {
            var s = start > virtualSpan.start ? start : virtualSpan.start;
            var e = end < virtualSpan.end ? end : virtualSpan.end;
            return s <= e ? new VirtualSnapshotSpan(s, e) : (VirtualSnapshotSpan?)null;
        }
        public VirtualSnapshotSpan TranslateTo(ITextSnapshot snapshot) => TranslateTo(snapshot, SpanTrackingMode.EdgePositive);
        public VirtualSnapshotSpan TranslateTo(ITextSnapshot snapshot, SpanTrackingMode trackingMode) =>
            new VirtualSnapshotSpan(new SnapshotSpan(start.Position, end.Position).TranslateTo(snapshot, trackingMode));
        public override int GetHashCode() => start.GetHashCode() ^ end.GetHashCode();
        public override bool Equals(object? obj) => obj is VirtualSnapshotSpan other && other.start == start && other.end == end;
        public static bool operator ==(VirtualSnapshotSpan left, VirtualSnapshotSpan right) =>
            left.start == right.start && left.end == right.end;
        public static bool operator !=(VirtualSnapshotSpan left, VirtualSnapshotSpan right) => !(left == right);
    }
}

namespace Microsoft.VisualStudio.Text.Editor
{
    public class EditorOptionChangedEventArgs : EventArgs
    {
        public string OptionId { get; }
        public EditorOptionChangedEventArgs(string optionId) => OptionId = optionId;
    }

    public struct EditorOptionKey<T> : IEquatable<EditorOptionKey<T>>
    {
        private readonly string name;
        public EditorOptionKey(string name)
        {
            this.name = name ?? throw new ArgumentNullException(nameof(name));
        }
        public string Name => name ?? string.Empty;
        public override string ToString() => Name;
        public override bool Equals(object? obj) => obj is EditorOptionKey<T> other && other.Name == Name;
        public bool Equals(EditorOptionKey<T> other) => Name == other.Name;
        public override int GetHashCode() => Name is null ? 0 : Name.GetHashCode();
        public static bool operator ==(EditorOptionKey<T> left, EditorOptionKey<T> right) => left.Name == right.Name;
        public static bool operator !=(EditorOptionKey<T> left, EditorOptionKey<T> right) => !(left == right);
    }

    public abstract class EditorOptionDefinition
    {
        public abstract object DefaultValue { get; }
        public abstract Type ValueType { get; }
        public abstract string Name { get; }
        public virtual bool IsApplicableToScope(Microsoft.VisualStudio.Utilities.IPropertyOwner scope) => true;
        public virtual bool IsValid(ref object proposedValue) => true;
        public override bool Equals(object? obj) => obj is EditorOptionDefinition d && d.Name == Name;
        public override int GetHashCode() => Name.GetHashCode();
    }

    public abstract class EditorOptionDefinition<T> : EditorOptionDefinition
    {
        public sealed override Type ValueType => typeof(T);
        public sealed override string Name => Key.Name;
        public sealed override object DefaultValue => Default!;
        public abstract EditorOptionKey<T> Key { get; }
        public virtual T Default => default!;
        public sealed override bool IsValid(ref object proposedValue)
        {
            if (proposedValue is T typed)
            {
                bool ok = IsValid(ref typed);
                proposedValue = typed!;
                return ok;
            }
            return false;
        }
        public virtual bool IsValid(ref T proposedValue) => true;
    }

    public interface IEditorOptions
    {
        IEnumerable<EditorOptionDefinition> SupportedOptions { get; }
        IEditorOptions GlobalOptions { get; }
        IEditorOptions? Parent { get; set; }
        event EventHandler<EditorOptionChangedEventArgs> OptionChanged;
        T GetOptionValue<T>(string optionId);
        T GetOptionValue<T>(EditorOptionKey<T> key);
        object GetOptionValue(string optionId);
        void SetOptionValue(string optionId, object value);
        void SetOptionValue<T>(EditorOptionKey<T> key, T value);
        bool IsOptionDefined(string optionId, bool localScopeOnly);
        bool IsOptionDefined<T>(EditorOptionKey<T> key, bool localScopeOnly);
        bool ClearOptionValue(string optionId);
        bool ClearOptionValue<T>(EditorOptionKey<T> key);
    }

    public interface IEditorOptionsFactoryService
    {
        IEditorOptions GlobalOptions { get; }
        IEditorOptions GetOptions(Microsoft.VisualStudio.Utilities.IPropertyOwner scope);
        IEditorOptions CreateOptions();
    }

    public static class DefaultOptions
    {
        public static readonly EditorOptionKey<bool> ConvertTabsToSpacesOptionId = new EditorOptionKey<bool>("Tabs/ConvertTabsToSpaces");
        public const string ConvertTabsToSpacesOptionName = "Tabs/ConvertTabsToSpaces";
        public static readonly EditorOptionKey<int> TabSizeOptionId = new EditorOptionKey<int>("Tabs/TabSize");
        public const string TabSizeOptionName = "Tabs/TabSize";
        public static readonly EditorOptionKey<int> IndentSizeOptionId = new EditorOptionKey<int>("Tabs/IndentSize");
        public const string IndentSizeOptionName = "Tabs/IndentSize";
        public static readonly EditorOptionKey<bool> ReplicateNewLineCharacterOptionId = new EditorOptionKey<bool>("ReplicateNewLineCharacter");
        public const string ReplicateNewLineCharacterOptionName = "ReplicateNewLineCharacter";
        public static readonly EditorOptionKey<string> NewLineCharacterOptionId = new EditorOptionKey<string>("NewLineCharacter");
        public const string NewLineCharacterOptionName = "NewLineCharacter";
        public static readonly EditorOptionKey<int> LongBufferLineThresholdId = new EditorOptionKey<int>("LongBufferLineThreshold");
        public const string LongBufferLineThresholdOptionName = "LongBufferLineThreshold";
        public static readonly EditorOptionKey<int> LongBufferLineChunkLengthId = new EditorOptionKey<int>("LongBufferLineChunkLength");
        public const string LongBufferLineChunkLengthOptionName = "LongBufferLineChunkLength";
        public static readonly EditorOptionKey<bool> TrimTrailingWhiteSpaceOptionId = new EditorOptionKey<bool>("TrimTrailingWhiteSpace");
        public const string TrimTrailingWhiteSpaceOptionName = "TrimTrailingWhiteSpace";
        public static readonly EditorOptionKey<bool> InsertFinalNewLineOptionId = new EditorOptionKey<bool>("InsertFinalNewLine");
        public const string InsertFinalNewLineOptionName = "InsertFinalNewLine";
    }

    /// <summary>Working editor options bag with parent inheritance and change notifications.</summary>
    public sealed class EditorOptions : IEditorOptions
    {
        private readonly Dictionary<string, object?> values = new(StringComparer.Ordinal);
        private readonly List<EditorOptionDefinition> supportedOptions = new();
        private IEditorOptions? parent;

        public IEnumerable<EditorOptionDefinition> SupportedOptions => supportedOptions;
        public IEditorOptions GlobalOptions { get; }
        public IEditorOptions? Parent
        {
            get => parent;
            set => parent = value;
        }
        public event EventHandler<EditorOptionChangedEventArgs>? OptionChanged;

        public EditorOptions() : this(null) { }
        public EditorOptions(IEditorOptions? parent)
        {
            this.parent = parent;
            GlobalOptions = parent?.GlobalOptions ?? this;
        }

        public T GetOptionValue<T>(string optionId)
        {
            if (optionId is null) throw new ArgumentNullException(nameof(optionId));
            if (TryGetLocal(optionId, out var value) && value is T typed) return typed;
            if (parent is not null) return parent.GetOptionValue<T>(optionId);
            return default!;
        }
        public T GetOptionValue<T>(EditorOptionKey<T> key) => GetOptionValue<T>(key.Name);
        public object GetOptionValue(string optionId) => GetOptionValue<object>(optionId);
        public void SetOptionValue(string optionId, object value)
        {
            if (optionId is null) throw new ArgumentNullException(nameof(optionId));
            values[optionId] = value;
            OptionChanged?.Invoke(this, new EditorOptionChangedEventArgs(optionId));
        }
        public void SetOptionValue<T>(EditorOptionKey<T> key, T value) => SetOptionValue(key.Name, value!);
        public bool IsOptionDefined(string optionId, bool localScopeOnly)
        {
            if (values.ContainsKey(optionId)) return true;
            return !localScopeOnly && parent is not null && parent.IsOptionDefined(optionId, false);
        }
        public bool IsOptionDefined<T>(EditorOptionKey<T> key, bool localScopeOnly) => IsOptionDefined(key.Name, localScopeOnly);
        public bool ClearOptionValue(string optionId)
        {
            if (values.Remove(optionId))
            {
                OptionChanged?.Invoke(this, new EditorOptionChangedEventArgs(optionId));
                return true;
            }
            return false;
        }
        public bool ClearOptionValue<T>(EditorOptionKey<T> key) => ClearOptionValue(key.Name);
        private bool TryGetLocal(string optionId, out object? value) => values.TryGetValue(optionId, out value);
    }

    public sealed class EditorOptionsFactoryService : IEditorOptionsFactoryService
    {
        public IEditorOptions GlobalOptions { get; }
        private readonly Dictionary<object, IEditorOptions> scoped = new();
        private readonly object syncLock = new();

        public EditorOptionsFactoryService() => GlobalOptions = new EditorOptions();
        public EditorOptionsFactoryService(IEditorOptions globalOptions) =>
            GlobalOptions = globalOptions ?? throw new ArgumentNullException(nameof(globalOptions));

        public IEditorOptions GetOptions(Microsoft.VisualStudio.Utilities.IPropertyOwner scope)
        {
            if (scope is null) throw new ArgumentNullException(nameof(scope));
            lock (syncLock)
            {
                if (scoped.TryGetValue(scope, out var opts)) return opts;
            }
            IEditorOptions created = scope.Properties.GetOrCreateSingletonProperty(typeof(EditorOptionsFactoryService), () => new EditorOptions(GlobalOptions));
            lock (syncLock)
            {
                if (!scoped.TryGetValue(scope, out var opts))
                {
                    opts = created;
                    scoped[scope] = opts;
                }
                return opts;
            }
        }
        public IEditorOptions CreateOptions() => new EditorOptions(GlobalOptions);
    }
}

namespace Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods
{
    public static class DefaultOptionExtensions
    {
        public static bool IsConvertTabsToSpacesEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId);
        }
        public static int GetTabSize(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            int value = options.GetOptionValue(DefaultOptions.TabSizeOptionId);
            return value <= 0 ? 4 : value;
        }
        public static int GetIndentSize(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            int value = options.GetOptionValue(DefaultOptions.IndentSizeOptionId);
            return value <= 0 ? 4 : value;
        }
        public static bool GetReplicateNewLineCharacter(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultOptions.ReplicateNewLineCharacterOptionId);
        }
        public static string GetNewLineCharacter(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultOptions.NewLineCharacterOptionId) ?? "\r\n";
        }
        public static bool GetTrimTrailingWhieSpace(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultOptions.TrimTrailingWhiteSpaceOptionId);
        }
        public static bool GetInsertFinalNewLine(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultOptions.InsertFinalNewLineOptionId);
        }
    }
}
