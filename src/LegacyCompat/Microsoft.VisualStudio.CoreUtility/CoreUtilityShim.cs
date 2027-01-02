// GPLv3-compatible lightweight shim for Microsoft.VisualStudio.CoreUtility (15.0.0.0).
// Implements the real public contract shapes used by classic dnSpy extensions plus working
// content-type registries for the Avalonia host.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;

namespace Microsoft.VisualStudio.Utilities
{
    [MetadataAttribute]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
    public abstract class MultipleBaseMetadataAttribute : Attribute
    {
    }

    [MetadataAttribute]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public abstract class SingletonBaseMetadataAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class ContentTypeAttribute : MultipleBaseMetadataAttribute
    {
        public string ContentTypes { get; }
        public ContentTypeAttribute(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentNullException(nameof(name));
            ContentTypes = name;
        }
        public string ContentType => ContentTypes;
    }

    public sealed class ContentTypeDefinition
    {
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
    public sealed class BaseDefinitionAttribute : MultipleBaseMetadataAttribute
    {
        public string BaseDefinition { get; }
        public BaseDefinitionAttribute(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentNullException(nameof(name));
            BaseDefinition = name;
        }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class NameAttribute : SingletonBaseMetadataAttribute
    {
        public string Name { get; }
        public NameAttribute(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentNullException(nameof(name));
            Name = name;
        }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class DisplayNameAttribute : SingletonBaseMetadataAttribute
    {
        public string DisplayName { get; }
        public DisplayNameAttribute(string displayName)
        {
            if (displayName is null)
                throw new ArgumentNullException(nameof(displayName));
            DisplayName = displayName;
        }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
    public sealed class OrderAttribute : MultipleBaseMetadataAttribute
    {
        private string? before;
        private string? after;
        public OrderAttribute() { }
        public OrderAttribute(string? orderBefore, string? orderAfter)
        {
            before = orderBefore;
            after = orderAfter;
        }
        public string? Before
        {
            get => before;
            set
            {
                if (value is null)
                    throw new ArgumentNullException(nameof(value));
                if (value.Length == 0)
                    throw new ArgumentException("Before value must not be empty", nameof(value));
                before = value;
            }
        }
        public string? After
        {
            get => after;
            set
            {
                if (value is null)
                    throw new ArgumentNullException(nameof(value));
                if (value.Length == 0)
                    throw new ArgumentException("After value must not be empty", nameof(value));
                after = value;
            }
        }
        public string? OrderBefore { get => before; set => before = value; }
        public string? OrderAfter { get => after; set => after = value; }
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class FileExtensionAttribute : MultipleBaseMetadataAttribute
    {
        public string FileExtension { get; }
        public FileExtensionAttribute(string fileExtension)
        {
            if (string.IsNullOrEmpty(fileExtension))
                throw new ArgumentNullException(nameof(fileExtension));
            FileExtension = fileExtension;
        }
    }

    public sealed class FileExtensionToContentTypeDefinition
    {
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
    public sealed class FileNameAttribute : SingletonBaseMetadataAttribute
    {
        public string FileName { get; }
        public FileNameAttribute(string fileName)
        {
            if (fileName is null)
                throw new ArgumentNullException(nameof(fileName));
            FileName = fileName;
        }
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
    public sealed class MimeTypeAttribute : MultipleBaseMetadataAttribute
    {
        public string MimeType { get; }
        public MimeTypeAttribute(string mimeType)
        {
            if (string.IsNullOrEmpty(mimeType))
                throw new ArgumentNullException(nameof(mimeType));
            MimeType = mimeType;
        }
    }

    public interface IContentType
    {
        string TypeName { get; }
        string DisplayName { get; }
        IEnumerable<IContentType> BaseTypes { get; }
        bool IsOfType(string type);
    }

    public interface IContentTypeRegistryService
    {
        IContentType UnknownContentType { get; }
        IEnumerable<IContentType> ContentTypes { get; }
        IContentType GetContentType(string typeName);
        IContentType AddContentType(string typeName, IEnumerable<string> baseTypeNames);
        void RemoveContentType(string typeName);
    }

    public interface IContentTypeRegistryService2 : IContentTypeRegistryService
    {
        IContentType GetContentTypeForMimeType(string mimeType);
        string GetMimeType(IContentType contentType);
    }

    public interface IContentTypeMetadata
    {
        IEnumerable<string> ContentTypes { get; }
    }

    public interface IContentTypeDefinition
    {
        string Name { get; }
        IEnumerable<string> BaseDefinitions { get; }
    }

    public interface IContentTypeDefinitionSource
    {
        IEnumerable<IContentTypeDefinition> Definitions { get; }
    }

    public interface IFileExtensionRegistryService
    {
        void AddFileExtension(string extension, IContentType contentType);
        IContentType GetContentTypeForExtension(string extension);
        IEnumerable<string> GetExtensionsForContentType(IContentType contentType);
    }

    public interface IPropertyOwner
    {
        PropertyCollection Properties { get; }
    }

    public class PropertyCollection
    {
        private readonly Dictionary<object, object?> _properties = new();
        private readonly object _syncLock = new();

        public object? this[object key]
        {
            get => GetProperty(key);
            set => SetProperty(key, value);
        }

        public ReadOnlyCollection<KeyValuePair<object, object?>> PropertyList
        {
            get
            {
                lock (_syncLock)
                    return new List<KeyValuePair<object, object?>>(_properties).AsReadOnly();
            }
        }

        public void AddProperty(object key, object? property)
        {
            if (key is null)
                throw new ArgumentNullException(nameof(key));
            lock (_syncLock)
            {
                if (!_properties.TryAdd(key, property))
                    throw new ArgumentException("Property already exists", nameof(key));
            }
        }

        public bool RemoveProperty(object key)
        {
            lock (_syncLock)
                return _properties.Remove(key);
        }

        public bool ContainsProperty(object key)
        {
            lock (_syncLock)
                return _properties.ContainsKey(key);
        }

        public T GetOrCreateSingletonProperty<T>(object key, Func<T> creator) where T : class
        {
            if (creator is null)
                throw new ArgumentNullException(nameof(creator));
            lock (_syncLock)
            {
                if (_properties.TryGetValue(key, out var existing))
                    return (T)existing!;
                var value = creator();
                _properties[key] = value;
                return value;
            }
        }

        public T GetOrCreateSingletonProperty<T>(Func<T> creator) where T : class =>
            GetOrCreateSingletonProperty(typeof(T), creator);

        public TProperty GetProperty<TProperty>(object key) => (TProperty)GetProperty(key)!;

        public object? GetProperty(object key)
        {
            lock (_syncLock)
            {
                if (_properties.TryGetValue(key, out var value))
                    return value;
                throw new KeyNotFoundException();
            }
        }

        public bool TryGetProperty<TProperty>(object key, out TProperty property)
        {
            lock (_syncLock)
            {
                if (_properties.TryGetValue(key, out var value))
                {
                    property = value is TProperty typed ? typed : default!;
                    return value is TProperty;
                }
            }
            property = default!;
            return false;
        }

        private void SetProperty(object key, object? property)
        {
            if (key is null)
                throw new ArgumentNullException(nameof(key));
            lock (_syncLock)
                _properties[key] = property;
        }
    }

    public sealed class ContentType : IContentType
    {
        private readonly ContentTypeRegistryService _owner;
        private readonly List<string> _baseTypeNames;

        public string TypeName { get; }
        public string DisplayName { get; }
        internal List<string> BaseTypeNames => _baseTypeNames;

        public IEnumerable<IContentType> BaseTypes
        {
            get
            {
                foreach (var name in _baseTypeNames)
                {
                    var type = _owner.GetContentType(name);
                    if (type is not null)
                        yield return type;
                }
            }
        }

        public ContentType(ContentTypeRegistryService owner, string typeName, string? displayName, IEnumerable<string>? baseTypeNames)
        {
            _owner = owner;
            TypeName = typeName;
            DisplayName = string.IsNullOrEmpty(displayName) ? typeName : displayName!;
            _baseTypeNames = baseTypeNames is null ? new List<string>() : new List<string>(baseTypeNames);
        }

        public bool IsOfType(string type)
        {
            if (string.IsNullOrEmpty(type))
                return false;
            if (string.Equals(TypeName, type, StringComparison.Ordinal))
                return true;
            foreach (var baseName in _baseTypeNames)
            {
                var baseType = _owner.GetContentType(baseName);
                if (baseType is not null && baseType.IsOfType(type))
                    return true;
            }
            return false;
        }

        public override string ToString() => TypeName;
    }

    /// <summary>Working content type registry used by classic extension services.</summary>
    public class ContentTypeRegistryService : IContentTypeRegistryService
    {
        private readonly Dictionary<string, ContentType> _contentTypes = new(StringComparer.Ordinal);
        private readonly object _syncLock = new();
        private readonly ContentType _unknown;

        public static readonly string[] BuiltInContentTypes = new[]
        {
            "any", "inert", "text", "plaintext", "xml", "XAML", "BAML", "BAML-dnSpy",
            "intellisense", "sighelp", "code", "C#", "C# Roslyn", "Visual Basic", "Visual Basic Roslyn",
            "IL", "IL Roslyn", "REPL", "REPL C# Roslyn", "REPL Visual Basic Roslyn",
            "output", "output-debug", "decompiled", "assembly-editor", "debugger", "hex", "resources"
        };

        public ContentTypeRegistryService()
        {
            _unknown = new ContentType(this, "unknown", "Unknown", Array.Empty<string>());
            lock (_syncLock)
            {
                _contentTypes["any"] = new ContentType(this, "any", "Any", Array.Empty<string>());
                _contentTypes["inert"] = new ContentType(this, "inert", "Inert", new[] { "any" });
                _contentTypes["text"] = new ContentType(this, "text", "Text", new[] { "any" });
                _contentTypes["plaintext"] = new ContentType(this, "plaintext", "Plain Text", new[] { "text" });
                _contentTypes["code"] = new ContentType(this, "code", "Code", new[] { "text" });
                _contentTypes["xml"] = new ContentType(this, "xml", "XML", new[] { "text" });
                _contentTypes["XAML"] = new ContentType(this, "XAML", "XAML", new[] { "xml" });
                _contentTypes["BAML"] = new ContentType(this, "BAML", "BAML", new[] { "text" });
                _contentTypes["BAML-dnSpy"] = new ContentType(this, "BAML-dnSpy", "BAML (dnSpy)", new[] { "text" });
                _contentTypes["intellisense"] = new ContentType(this, "intellisense", "Intellisense", new[] { "text" });
                _contentTypes["sighelp"] = new ContentType(this, "sighelp", "Signature Help", new[] { "text" });
                _contentTypes["C#"] = new ContentType(this, "C#", "C#", new[] { "code" });
                _contentTypes["C# Roslyn"] = new ContentType(this, "C# Roslyn", "C# Roslyn", new[] { "C#", "code" });
                _contentTypes["Visual Basic"] = new ContentType(this, "Visual Basic", "Visual Basic", new[] { "code" });
                _contentTypes["Visual Basic Roslyn"] = new ContentType(this, "Visual Basic Roslyn", "Visual Basic Roslyn", new[] { "Visual Basic", "code" });
                _contentTypes["IL"] = new ContentType(this, "IL", "IL", new[] { "code" });
                _contentTypes["IL Roslyn"] = new ContentType(this, "IL Roslyn", "IL Roslyn", new[] { "IL", "code" });
                _contentTypes["REPL"] = new ContentType(this, "REPL", "REPL", new[] { "code" });
                _contentTypes["REPL C# Roslyn"] = new ContentType(this, "REPL C# Roslyn", "REPL C# Roslyn", new[] { "REPL", "C# Roslyn" });
                _contentTypes["REPL Visual Basic Roslyn"] = new ContentType(this, "REPL Visual Basic Roslyn", "REPL Visual Basic Roslyn", new[] { "REPL", "Visual Basic Roslyn" });
                _contentTypes["output"] = new ContentType(this, "output", "Output", new[] { "text" });
                _contentTypes["output-debug"] = new ContentType(this, "output-debug", "Debug Output", new[] { "output", "text" });
                _contentTypes["decompiled"] = new ContentType(this, "decompiled", "Decompiled", new[] { "text" });
                _contentTypes["assembly-editor"] = new ContentType(this, "assembly-editor", "Assembly Editor", new[] { "text" });
                _contentTypes["debugger"] = new ContentType(this, "debugger", "Debugger", new[] { "text" });
                _contentTypes["hex"] = new ContentType(this, "hex", "Hex", new[] { "any" });
                _contentTypes["resources"] = new ContentType(this, "resources", "Resources", new[] { "text" });
            }
        }

        public IContentType UnknownContentType => _unknown;

        public IEnumerable<IContentType> ContentTypes
        {
            get
            {
                lock (_syncLock)
                    return _contentTypes.Values.ToArray();
            }
        }

        public IContentType GetContentType(string typeName)
        {
            if (typeName is null)
                throw new ArgumentNullException(nameof(typeName));
            lock (_syncLock)
                return _contentTypes.TryGetValue(typeName, out var type) ? type : null!;
        }

        public IContentType AddContentType(string typeName, IEnumerable<string> baseTypeNames)
        {
            if (string.IsNullOrEmpty(typeName))
                throw new ArgumentNullException(nameof(typeName));
            var bases = baseTypeNames is null ? new List<string>() : baseTypeNames.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToList();
            lock (_syncLock)
            {
                if (_contentTypes.ContainsKey(typeName))
                    throw new ArgumentException("Content type already exists", nameof(typeName));
                foreach (var b in bases)
                {
                    if (!_contentTypes.ContainsKey(b))
                        _contentTypes[b] = new ContentType(this, b, b, Array.Empty<string>());
                }
                var contentType = new ContentType(this, typeName, typeName, bases);
                _contentTypes[typeName] = contentType;
                return contentType;
            }
        }

        public void RemoveContentType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                throw new ArgumentNullException(nameof(typeName));
            lock (_syncLock)
                _contentTypes.Remove(typeName);
        }
    }
}
