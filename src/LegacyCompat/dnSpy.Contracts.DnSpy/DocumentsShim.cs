// GPLv3-compatible classic dnSpy Documents contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). Covers Documents, Tabs and TreeView core
// surfaces referenced by classic .x.dll extensions.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using dnlib.DotNet;
using dnlib.PE;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.TreeView;

namespace dnSpy.Contracts.Documents
{
    public static class DocumentConstants
    {
        public const double ORDER_DEFAULT_DOCUMENT_PROVIDER = double.MaxValue;
        public static readonly Guid DOCUMENTTYPE_FILE = new("57E89016-3E28-43A2-88C0-42D067520C14");
        public static readonly Guid DOCUMENTTYPE_GAC = new("1A7BE658-FD95-46A9-BA03-A05D87161342");
        public static readonly Guid DOCUMENTTYPE_REFASM = new("75AB0E5C-D1D7-4811-93E1-0AF26CE3856C");
        public static readonly Guid DOCUMENTTYPE_INMEMORY = new("132577A9-1DD6-423E-BE23-8F78795C6092");
        public static readonly string REFERENCE_ASSEMBLY_SEPARATOR = "|";
    }

    public interface IDsDocumentNameKey { }

    public interface IAnnotations
    {
        T? AddAnnotation<T>(T? annotation) where T : class => annotation;
        T? Annotation<T>() where T : class => null;
        IEnumerable<T> Annotations<T>() where T : class => Array.Empty<T>();
        void RemoveAnnotations<T>() where T : class { }
    }

    public interface IMethodAnnotations
    {
        bool IsBodyModified(MethodDef method);
        void SetBodyModified(MethodDef method, bool isModified);
    }

    public interface IInMemoryDocument
    {
        bool IsActive { get; }
    }

    public interface IDsPEDocument : IDsDocument { }

    public readonly struct DsDocumentInfo
    {
        private readonly string? _name;
        public string Name => _name ?? string.Empty;
        public object? Data { get; }
        public Guid Type { get; }

        public static DsDocumentInfo CreateDocument(string filename) => new(filename, DocumentConstants.DOCUMENTTYPE_FILE);
        public static DsDocumentInfo CreateGacDocument(string asmFullName) => new(asmFullName, DocumentConstants.DOCUMENTTYPE_GAC);
        public static DsDocumentInfo CreateReferenceAssembly(string asmFullName, string refFilePath) =>
            new(asmFullName + DocumentConstants.REFERENCE_ASSEMBLY_SEPARATOR + refFilePath, DocumentConstants.DOCUMENTTYPE_REFASM);
        public static DsDocumentInfo CreateInMemory(Func<(byte[]? filedata, bool isFileLayout)> getFileData, string? filename)
        {
            if (getFileData is null)
                throw new ArgumentNullException(nameof(getFileData));
            return new DsDocumentInfo(filename ?? string.Empty, DocumentConstants.DOCUMENTTYPE_INMEMORY, getFileData);
        }

        public DsDocumentInfo(string name, Guid type)
        {
            _name = name ?? string.Empty;
            Type = type;
            Data = null;
        }

        public DsDocumentInfo(string name, Guid type, object? data)
        {
            _name = name ?? string.Empty;
            Type = type;
            Data = data;
        }

        public override string ToString() => $"{Name} {Type}";
    }

    public sealed class FilenameKey : IDsDocumentNameKey, IEquatable<FilenameKey?>
    {
        private readonly string _filename;
        public FilenameKey(string filename) => _filename = GetFullPath(filename);
        private FilenameKey(string filename, bool dummy) => _filename = filename;
        internal static FilenameKey CreateFullPath(string filename) => new(filename, false);
        private static string GetFullPath(string filename)
        {
            try
            {
                if (string.IsNullOrEmpty(filename))
                    return filename;
                return System.IO.Path.GetFullPath(filename);
            }
            catch { }
            return filename;
        }
        public bool Equals(FilenameKey? other) => other is not null && StringComparer.OrdinalIgnoreCase.Equals(_filename, other._filename);
        public override bool Equals(object? obj) => Equals(obj as FilenameKey);
        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(_filename);
        public override string ToString() => _filename;
    }

    public sealed class TList<T> : IEnumerable<T>
    {
        private readonly object _lockObj = new();
        private readonly List<T> _list;
        public object SyncRoot => _lockObj;
        public T this[int index]
        {
            get { lock (_lockObj) return _list[index]; }
            set { lock (_lockObj) _list[index] = value; }
        }
        public int Count { get { lock (_lockObj) return _list.Count; } }
        public T[] GetElements() { lock (_lockObj) return _list.ToArray(); }
        public TList() => _list = new List<T>();
        public TList(int capacity) => _list = new List<T>(capacity);
        public void AddRange(IEnumerable<T> collection) { lock (_lockObj) _list.AddRange(collection); }
        public void Add(T item) { lock (_lockObj) _list.Add(item); }
        public void Insert(int index, T item) { lock (_lockObj) _list.Insert(index, item); }
        public bool Remove(T item) { lock (_lockObj) return _list.Remove(item); }
        public void RemoveAt(int index) { lock (_lockObj) _list.RemoveAt(index); }
        public int IndexOf(T item) { lock (_lockObj) return _list.IndexOf(item); }
        public void Clear() { lock (_lockObj) _list.Clear(); }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)GetElements()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetElements().GetEnumerator();
    }

    internal sealed class AnnotationsImpl : IAnnotations
    {
        private readonly List<object> _list = new();
        public T? AddAnnotation<T>(T? annotation) where T : class
        {
            if (annotation is not null)
                _list.Add(annotation);
            return annotation;
        }
        public T? Annotation<T>() where T : class => (T?)_list.FirstOrDefault(a => a is T);
        public IEnumerable<T> Annotations<T>() where T : class => _list.OfType<T>();
        public void RemoveAnnotations<T>() where T : class
        {
            for (int i = _list.Count - 1; i >= 0; i--)
                if (_list[i] is T)
                    _list.RemoveAt(i);
        }
    }

    public enum NotifyDocumentCollectionType { Clear, Add, Remove }

    public sealed class NotifyDocumentCollectionChangedEventArgs : EventArgs
    {
        public NotifyDocumentCollectionType Type { get; private set; }
        public IDsDocument[] Documents { get; private set; }
        public object? Data { get; private set; }
        private NotifyDocumentCollectionChangedEventArgs(IDsDocument[] documents) => Documents = documents;
        public static NotifyDocumentCollectionChangedEventArgs CreateClear(IDsDocument[] clearedDocuments, object? data)
        {
            var e = new NotifyDocumentCollectionChangedEventArgs(clearedDocuments ?? throw new ArgumentNullException(nameof(clearedDocuments))) { Type = NotifyDocumentCollectionType.Clear, Data = data };
            return e;
        }
        public static NotifyDocumentCollectionChangedEventArgs CreateAdd(IDsDocument document, object? data)
        {
            if (document is null)
                throw new ArgumentNullException(nameof(document));
            return new NotifyDocumentCollectionChangedEventArgs(new[] { document }) { Type = NotifyDocumentCollectionType.Add, Data = data };
        }
        public static NotifyDocumentCollectionChangedEventArgs CreateRemove(IDsDocument document, object? data)
        {
            if (document is null)
                throw new ArgumentNullException(nameof(document));
            return CreateRemove(new[] { document }, data);
        }
        public static NotifyDocumentCollectionChangedEventArgs CreateRemove(IDsDocument[] documents, object? data)
        {
            var e = new NotifyDocumentCollectionChangedEventArgs(documents ?? throw new ArgumentNullException(nameof(documents))) { Type = NotifyDocumentCollectionType.Remove, Data = data };
            return e;
        }
    }

    [Flags]
    public enum FindAssemblyOptions
    {
        None = 0,
        Name = 0x00000001,
        Version = 0x00000002,
        PublicKeyToken = 0x00000004,
        Culture = 0x00000008,
        ContentType = 0x00000010,
        All = Name | Version | PublicKeyToken | Culture | ContentType,
    }

    public interface IDsDocumentService
    {
        IDisposable DisableAssemblyLoad();
        event EventHandler<NotifyDocumentCollectionChangedEventArgs>? CollectionChanged;
        IDsDocument[] GetDocuments();
        IDsDocument GetOrAdd(IDsDocument document);
        IDsDocument ForceAdd(IDsDocument document, bool delayLoad, object? data);
        IDsDocument? TryGetOrCreate(DsDocumentInfo info, bool isAutoLoaded = false);
        IDsDocument? TryCreateOnly(DsDocumentInfo info);
        IDsDocument? Resolve(IAssembly asm, ModuleDef? sourceModule);
        IDsDocument? FindAssembly(IAssembly assembly);
        IDsDocument? FindAssembly(IAssembly assembly, FindAssemblyOptions options);
        IDsDocument? Find(IDsDocumentNameKey key);
        void Remove(IDsDocumentNameKey key);
        void Remove(IEnumerable<IDsDocument> documents);
        void Clear();
        void SetDispatcher(Action<Action> action);
        IDsDocument CreateDocument(DsDocumentInfo documentInfo, string filename, bool isModule = false);
        IDsDocument CreateDocument(DsDocumentInfo documentInfo, byte[] fileData, string? filename, bool isFileLayout, bool isModule = false);
        IAssemblyResolver AssemblyResolver { get; }
    }

    public interface IDsDocumentServiceProvider
    {
        IDsDocumentService Create();
    }

    public interface IDsDocumentProvider
    {
        double Order { get; }
        IDsDocument? Create(IDsDocumentService documentService, DsDocumentInfo documentInfo);
        IDsDocumentNameKey? CreateKey(IDsDocumentService documentService, DsDocumentInfo documentInfo);
    }

    public abstract class ReferenceNavigatorService
    {
        public abstract void GoTo(object? reference, object[]? options = null);
    }

    public static class PredefinedReferenceNavigatorOptions
    {
        public const string NewTab = nameof(NewTab);
    }

    public abstract class ReferenceNavigator
    {
        public abstract bool GoTo(object reference, ReadOnlyCollection<object> options);
    }

    public interface IReferenceNavigatorMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportReferenceNavigatorAttribute : ExportAttribute, IReferenceNavigatorMetadata
    {
        public ExportReferenceNavigatorAttribute() : base(typeof(ReferenceNavigator)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

    public abstract class ReferenceConverter
    {
        public abstract void Convert(ref object? reference);
    }

    public interface IReferenceConverterMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportReferenceConverterAttribute : ExportAttribute, IReferenceConverterMetadata
    {
        public ExportReferenceConverterAttribute() : base(typeof(ReferenceConverter)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

    public sealed class DotNetMethodBodyReference
    {
        public const uint EPILOG = 0xFFFFFFFF;
        public const uint PROLOG = 0xFFFFFFFE;
        public Metadata.ModuleId Module { get; }
        public uint Token { get; }
        public uint Offset { get; }
        public DotNetMethodBodyReference(Metadata.ModuleId module, uint token, uint offset)
        {
            Module = module;
            Token = token;
            Offset = offset;
        }
    }

    public sealed class DotNetTokenReference
    {
        public Metadata.ModuleId Module { get; }
        public uint Token { get; }
        public DotNetTokenReference(Metadata.ModuleId module, uint token)
        {
            Module = module;
            Token = token;
        }
    }

    public static class MemoryMappedIOHelper
    {
        public static void DisableMemoryMappedIO(IDsDocument? document)
        {
            if (document is null)
                return;
            DisableMemoryMappedIO(document.PEImage);
        }

        public static void DisableMemoryMappedIO(IPEImage? peImage)
        {
            if (peImage is null)
                return;
            (peImage as IInternalPEImage)?.UnsafeDisableMemoryMappedIO();
        }
    }

    public static class DsDocumentExtensionMethods
    {
        public static string GetShortName(this IDsDocument document)
        {
            var shortName = GetShortName(document.Filename);
            if (string.IsNullOrEmpty(shortName))
                shortName = document.ModuleDef?.Name;
            return shortName ?? string.Empty;
        }

        private static string? GetShortName(string? filename)
        {
            if (string.IsNullOrEmpty(filename))
                return filename;
            try
            {
                var s = System.IO.Path.GetFileNameWithoutExtension(filename);
                if (!string.IsNullOrWhiteSpace(s))
                    return s;
                s = System.IO.Path.GetFileName(filename);
                if (!string.IsNullOrWhiteSpace(s))
                    return s;
            }
            catch (ArgumentException) { }
            return filename;
        }

        public static IEnumerable<IDsDocument> NonLoadedDescendantsAndSelf(this IDsDocument document)
        {
            if (document is null)
                throw new ArgumentNullException(nameof(document));
            yield return document;
            if (document.ChildrenLoaded)
            {
                foreach (var child in document.Children)
                    foreach (var f in child.NonLoadedDescendantsAndSelf())
                        yield return f;
            }
        }

        public static IEnumerable<T> GetModules<T>(this IDsDocument document) where T : ModuleDef => GetModules(new HashSet<T>(), new[] { document });

        public static IEnumerable<T> GetModules<T>(this IEnumerable<IDsDocument> documents) where T : ModuleDef => GetModules(new HashSet<T>(), documents);

        private static IEnumerable<T> GetModules<T>(HashSet<T> hash, IEnumerable<IDsDocument> documents) where T : ModuleDef
        {
            foreach (var f in documents.SelectMany(f => f.NonLoadedDescendantsAndSelf()))
            {
                var mod = f.ModuleDef as T;
                if (mod is not null && !hash.Contains(mod))
                {
                    hash.Add(mod);
                    yield return mod;
                }
                var asm = mod?.Assembly;
                if (asm is null)
                    continue;
                foreach (var m in asm.Modules)
                {
                    mod = m as T;
                    if (mod is not null && !hash.Contains(mod))
                    {
                        hash.Add(mod);
                        yield return mod;
                    }
                }
            }
        }

        public static IEnumerable<IDsDocument> GetAllChildrenAndSelf(this IDsDocument self)
        {
            yield return self;
            foreach (var c in self.GetAllChildren())
                yield return c;
        }

        public static IEnumerable<IDsDocument> GetAllChildren(this IDsDocument self)
        {
            foreach (var c in GetAllChildren(self.Children))
                yield return c;
        }

        private static IEnumerable<IDsDocument> GetAllChildren(IEnumerable<IDsDocument> documents)
        {
            foreach (var d in documents)
            {
                yield return d;
                foreach (var c in GetAllChildren(d.Children))
                    yield return c;
            }
        }
    }

    public abstract class DsDocument : IDsDotNetDocument, IDsDocument2, IAnnotations
    {
        private readonly AnnotationsImpl _annotations = new();
        private readonly object _lockObj = new();
        private TList<IDsDocument>? _children;
        private string _filename = string.Empty;

        public abstract DsDocumentInfo? SerializedDocument { get; }
        public abstract IDsDocumentNameKey Key { get; }
        public AssemblyDef? AssemblyDef => ModuleDef?.Assembly;
        public virtual ModuleDef? ModuleDef => null;
        public virtual IPEImage? PEImage => (ModuleDef as ModuleDefMD)?.Metadata?.PEImage;
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public string Filename
        {
            get => _filename;
            set
            {
                value ??= string.Empty;
                if (_filename != value)
                {
                    _filename = value;
                    OnPropertyChanged(nameof(Filename));
                }
            }
        }
        protected virtual void OnPropertyChanged(string propName) { }
        public bool IsAutoLoaded { get; set; }
        public TList<IDsDocument> Children
        {
            get
            {
                if (_children is null)
                {
                    lock (_lockObj)
                        _children ??= CreateChildren() ?? new TList<IDsDocument>();
                }
                return _children;
            }
        }
        public bool ChildrenLoaded => _children is not null;
        protected virtual TList<IDsDocument> CreateChildren() => new();
        protected DsDocument() { }
        public T? AddAnnotation<T>(T? annotation) where T : class => _annotations.AddAnnotation(annotation);
        public T? Annotation<T>() where T : class => _annotations.Annotation<T>();
        public IEnumerable<T> Annotations<T>() where T : class => _annotations.Annotations<T>();
        public void RemoveAnnotations<T>() where T : class => _annotations.RemoveAnnotations<T>();
        public virtual void OnAdded() { }
    }

    public sealed class DsUnknownDocument : DsDocument
    {
        public override DsDocumentInfo? SerializedDocument => DsDocumentInfo.CreateDocument(Filename);
        public override IDsDocumentNameKey Key => new FilenameKey(Filename);
        public DsUnknownDocument(string filename) => Filename = filename ?? string.Empty;
    }

    public sealed class DsPEDocument : DsDocument, IDsPEDocument, IDisposable
    {
        public override DsDocumentInfo? SerializedDocument => DsDocumentInfo.CreateDocument(Filename);
        public override IDsDocumentNameKey Key => FilenameKey.CreateFullPath(Filename);
        public override IPEImage? PEImage { get; }
        public DsPEDocument(IPEImage peImage)
        {
            PEImage = peImage;
            Filename = peImage.Filename ?? string.Empty;
        }
        public void Dispose() => PEImage?.Dispose();
    }

    public abstract class DsDotNetDocumentBase : DsDocument, IDsDotNetDocument, IInMemoryDocument
    {
        public override ModuleDef? ModuleDef { get; }
        public virtual bool IsActive => true;
        protected bool loadedSymbols;

        protected DsDotNetDocumentBase(ModuleDef module, bool loadSyms)
        {
            ModuleDef = module;
            loadedSymbols = loadSyms;
            Filename = module.Location ?? string.Empty;
            module.EnableTypeDefFindCache = true;
        }

        public override void OnAdded()
        {
            if (loadedSymbols)
                LoadSymbols();
            base.OnAdded();
        }

        public static ModuleContext CreateModuleContext(IAssemblyResolver asmResolver)
        {
            var moduleCtx = new ModuleContext();
            moduleCtx.AssemblyResolver = asmResolver;
            moduleCtx.Resolver = new Resolver(moduleCtx.AssemblyResolver) { ProjectWinMDRefs = false };
            return moduleCtx;
        }

        private void LoadSymbols()
        {
            if (ModuleDef is null || ModuleDef.PdbState is not null)
                return;
            var m = ModuleDef as ModuleDefMD;
            if (m is null)
                return;
            try { m.LoadPdb(); } catch { }
        }
    }

    public class DsDotNetDocument : DsDotNetDocumentBase, IDisposable
    {
        private readonly bool _isAsmNode;
        public override IDsDocumentNameKey Key => FilenameKey.CreateFullPath(Filename);
        public override DsDocumentInfo? SerializedDocument => _documentInfo;
        private DsDocumentInfo _documentInfo;

        protected DsDotNetDocument(DsDocumentInfo documentInfo, ModuleDef module, bool loadSyms, bool isAsmNode)
            : base(module, loadSyms)
        {
            _documentInfo = documentInfo;
            _isAsmNode = isAsmNode;
        }

        protected override void OnPropertyChanged(string propName)
        {
            base.OnPropertyChanged(propName);
            if (propName == nameof(Filename))
                _documentInfo = DsDocumentInfo.CreateDocument(Filename);
        }

        public static DsDotNetDocument CreateAssembly(DsDocumentInfo documentInfo, ModuleDef module, bool loadSyms) => new(documentInfo, module, loadSyms, true);
        public static DsDotNetDocument CreateModule(DsDocumentInfo documentInfo, ModuleDef module, bool loadSyms) => new(documentInfo, module, loadSyms, false);
        public static DsDotNetDocument CreateAssembly(IDsDotNetDocument module) => new DsDotNetDocumentAsmWithMod(module);

        protected override TList<IDsDocument> CreateChildren()
        {
            var asm = AssemblyDef;
            var list = new TList<IDsDocument>(asm is null ? 1 : asm.Modules.Count);
            if (_isAsmNode && asm is not null)
            {
                foreach (var module in asm.Modules)
                    list.Add(new DsDotNetDocument(DsDocumentInfo.CreateDocument(module.Location ?? string.Empty), module, loadedSymbols, false));
            }
            return list;
        }

        public void Dispose() => ModuleDef?.Dispose();
    }

    internal sealed class DsDotNetDocumentAsmWithMod : DsDotNetDocument
    {
        private IDsDotNetDocument? _module;
        public DsDotNetDocumentAsmWithMod(IDsDotNetDocument modmodule)
            : base(modmodule.SerializedDocument ?? new DsDocumentInfo(), modmodule.ModuleDef!, false, true) => _module = modmodule;

        protected override TList<IDsDocument> CreateChildren()
        {
            var list = new TList<IDsDocument>();
            if (_module is not null)
                list.Add(_module);
            _module = null;
            return list;
        }
    }
}

namespace dnSpy.Contracts.Documents.Tabs
{
    using dnSpy.Contracts.Decompiler;
    using dnSpy.Contracts.Documents.Tabs.DocViewer;
    using dnSpy.Contracts.Documents.TreeView;

    public sealed class DocumentModifiedEventArgs : EventArgs
    {
        public IDsDocument[] Documents { get; }
        public DocumentModifiedEventArgs(IDsDocument[] documents) => Documents = documents;
    }

    public interface IAsyncShowResult
    {
        bool Aborted { get; }
        Exception? Exception { get; }
        bool CanShowDocument { get; }
    }

    public interface IAsyncShowContext
    {
        IShowContext ShowContext { get; }
        CancellationToken CancellationToken { get; }
        object? Tag { get; set; }
    }

    public interface IDocumentListListener
    {
        bool CheckCanLoad(bool isReload, IDsDocument document);
        void BeforeLoad(bool isReload, IDsDocument document);
        void AfterLoad(bool isReload, IDsDocument document);
    }

    public interface IDocumentListListenerMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDocumentListListenerAttribute : ExportAttribute, IDocumentListListenerMetadata
    {
        public ExportDocumentListListenerAttribute() : base(typeof(IDocumentListListener)) => Order = double.MaxValue;
        public ExportDocumentListListenerAttribute(double order) : base(typeof(IDocumentListListener)) => Order = order;
        public double Order { get; set; }
    }

    public interface IReferenceDocumentTabContentProvider
    {
        DocumentTabReferenceResult? Create(IDocumentTabService documentTabService, DocumentTabContent? sourceContent, object? @ref);
    }

    public interface IReferenceDocumentTabContentProviderMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportReferenceDocumentTabContentProviderAttribute : ExportAttribute, IReferenceDocumentTabContentProviderMetadata
    {
        public ExportReferenceDocumentTabContentProviderAttribute() : base(typeof(IReferenceDocumentTabContentProvider)) => Order = double.MaxValue;
        public ExportReferenceDocumentTabContentProviderAttribute(double order) : base(typeof(IReferenceDocumentTabContentProvider)) => Order = order;
        public double Order { get; set; }
    }

    public interface ITabSaver
    {
        bool CanSave { get; }
        string? MenuHeader { get; }
        string? MenuHeader2 { get; }
        void Save();
    }

    public interface ITabSaverProvider
    {
        ITabSaver? Create(IDocumentTab documentTab);
    }

    public interface ITabSaverProviderMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportTabSaverProviderAttribute : ExportAttribute, ITabSaverProviderMetadata
    {
        public ExportTabSaverProviderAttribute() : base(typeof(ITabSaverProvider)) => Order = double.MaxValue;
        public ExportTabSaverProviderAttribute(double order) : base(typeof(ITabSaverProvider)) => Order = order;
        public double Order { get; set; }
    }

    public interface IReferenceHandler
    {
        bool CanHandle(object reference);
        void Handle(IReferenceHandlerContext context);
    }

    public interface IReferenceHandlerContext
    {
        object Reference { get; }
        bool FollowReference(object? reference);
    }
}

namespace dnSpy.Contracts.Documents.Tabs.DocViewer
{
    using dnSpy.Contracts.Decompiler;
    using dnSpy.Contracts.Documents.TreeView;

    [Flags]
    public enum MoveCaretOptions { None = 0, Select = 1, Center = 2, Focus = 4 }

    public interface IDecompileNodeContext
    {
        IDecompilerOutput Output { get; }
        IDecompiler Decompiler { get; }
        DecompilationContext DecompilationContext { get; }
        string? ContentTypeString { get; set; }
        Microsoft.VisualStudio.Utilities.IContentType? ContentType { get; set; }
        IDocumentWriterService? DocumentWriterService { get; }
        T UIThread<T>(Func<T> func);
    }

    public interface IDecompileSelf
    {
        bool Decompile(IDecompileNodeContext context);
    }

    public interface IDecompileNode
    {
        bool Decompile(IDecompileNodeContext context, DocumentTreeNodeData node);
    }

    public interface IDecompileNodeMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDecompileNodeAttribute : ExportAttribute, IDecompileNodeMetadata
    {
        public ExportDecompileNodeAttribute() : base(typeof(IDecompileNode)) { }
        public double Order { get; set; }
    }

    public interface IDecompileNodeCollection
    {
        bool Decompile(IDecompileNodeContext context, DocumentTreeNodeData[] nodes);
    }

    public interface IDecompileNodeCollectionMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDecompileNodeCollectionAttribute : ExportAttribute, IDecompileNodeCollectionMetadata
    {
        public ExportDecompileNodeCollectionAttribute() : base(typeof(IDecompileNodeCollection)) { }
        public double Order { get; set; }
    }

    public interface IDocumentViewerOutput : IDecompilerOutput
    {
        bool CanBeCached { get; }
        void DisableCaching();
        void AddUIElement(Func<System.Windows.UIElement> createElement);
        void AddButton(string text, Action onClick);
    }

    public interface IDocumentWriter
    {
        void Write(IDecompilerOutput output);
    }

    public interface IDocumentWriterService
    {
        void Write(IDecompilerOutput output, string contentType, string? tag = null);
        void Write(IDecompilerOutput output, Microsoft.VisualStudio.Utilities.IContentType contentType, string? tag = null);
    }

    public interface IDocumentViewerReferenceEnablerProvider
    {
        IDocumentViewerReferenceEnabler? Create(IDocumentViewer documentViewer, object reference);
    }

    public interface IDocumentViewerReferenceEnabler
    {
        bool IsEnabled { get; }
        void Enable();
    }

    public sealed class ReferenceInfo : IEquatable<ReferenceInfo>
    {
        public object? Reference { get; }
        public DecompilerReferenceFlags Flags { get; }
        public bool IsLocal => (Flags & DecompilerReferenceFlags.IsLocal) != 0;
        public bool IsDefinition => (Flags & DecompilerReferenceFlags.IsDefinition) != 0;
        public bool NoFollow => (Flags & DecompilerReferenceFlags.NoFollow) != 0;
        public bool IsHidden => (Flags & DecompilerReferenceFlags.Hidden) != 0;
        public bool IsWrite => false;

        public ReferenceInfo(object? reference, DecompilerReferenceFlags flags)
        {
            Reference = reference;
            Flags = flags;
        }

        public TextReference ToTextReference() => new(Reference, null, IsDefinition);
        public TextReference ToTextReference(Microsoft.VisualStudio.Text.Span span) => new(Reference, null, IsDefinition);
        public bool Equals(ReferenceInfo? other) => other is not null && Equals(Reference, other.Reference) && Flags == other.Flags;
        public override bool Equals(object? obj) => Equals(obj as ReferenceInfo);
        public override int GetHashCode() => HashCode.Combine(Reference, Flags);
        public static bool operator ==(ReferenceInfo? left, ReferenceInfo? right) => Equals(left, right);
        public static bool operator !=(ReferenceInfo? left, ReferenceInfo? right) => !Equals(left, right);
    }

    public sealed class DocumentViewerContent
    {
        public string Text { get; }
        public dnSpy.Contracts.Text.CachedTextColorsCollection ColorCollection { get; }
        public dnSpy.Contracts.Text.SpanDataCollection<ReferenceInfo> ReferenceCollection { get; }
        public IReadOnlyList<MethodDebugInfo> MethodDebugInfos { get; }
        private readonly Dictionary<string, object?> _customDataDict;

        public DocumentViewerContent(string text, dnSpy.Contracts.Text.CachedTextColorsCollection colorCollection,
            dnSpy.Contracts.Text.SpanDataCollection<ReferenceInfo> referenceCollection, Dictionary<string, object?> customDataDict)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
            ColorCollection = colorCollection ?? throw new ArgumentNullException(nameof(colorCollection));
            ReferenceCollection = referenceCollection ?? throw new ArgumentNullException(nameof(referenceCollection));
            _customDataDict = customDataDict ?? new Dictionary<string, object?>();
            MethodDebugInfos = Array.Empty<MethodDebugInfo>();
        }

        public TData? GetCustomData<TData>(string id) => TryGetCustomData<TData>(id, out var data) ? data : default;
        public bool TryGetCustomData<TData>(string id, out TData data)
        {
            if (_customDataDict.TryGetValue(id, out var obj) && obj is TData value)
            {
                data = value;
                return true;
            }
            data = default!;
            return false;
        }
    }

}

namespace dnSpy.Contracts.Documents.TreeView
{
    using dnSpy.Contracts.Decompiler;
    using dnSpy.Contracts.Documents.Tabs;
    using dnSpy.Contracts.Text;


    public enum DocumentTreeNodeGroupType
    {
        AssemblyRefTreeNodeGroupAssemblyRef,
        AssemblyRefTreeNodeGroupReferences,
        BaseTypeFolderTreeNodeGroupType,
        BaseTypeTreeNodeGroupBaseType,
        DerivedTypeTreeNodeGroupDerivedTypes,
        DerivedTypesFolderTreeNodeGroupType,
        EventReferenceTreeNodeGroupEventReferencesFolder,
        EventReferencesFolderTreeNodeGroupTypeReference,
        EventTreeNodeGroupType,
        FieldReferenceTreeNodeGroupFieldReferencesFolder,
        FieldReferencesFolderTreeNodeGroupTypeReference,
        FieldTreeNodeGroupType,
        InterfaceBaseTypeTreeNodeGroupBaseType,
        MessageTreeNodeGroupDerivedTypes,
        MethodReferenceTreeNodeGroupMethodReferencesFolder,
        MethodReferencesFolderTreeNodeGroupTypeReference,
        MethodTreeNodeGroupEvent,
        MethodTreeNodeGroupProperty,
        MethodTreeNodeGroupType,
        ModuleRefTreeNodeGroupReferences,
        NamespaceTreeNodeGroupModule,
        PropertyReferenceTreeNodeGroupPropertyReferencesFolder,
        PropertyReferencesFolderTreeNodeGroupTypeReference,
        PropertyTreeNodeGroupType,
        ReferencesFolderTreeNodeGroupModule,
        ResourceElementTreeNodeGroup,
        ResourceTreeNodeGroup,
        ResourcesFolderTreeNodeGroupModule,
        TypeReferenceTreeNodeGroupTypeReferences,
        TypeSpecTreeNodeGroupTypeSpecsFolder,
        TypeSpecsFolderTreeNodeGroupTypeReference,
        TypeTreeNodeGroupNamespace,
        TypeTreeNodeGroupType,
    }

    public enum FilterType { CheckChildren, Default, Hide, Visible }

    public readonly struct DocumentTreeNodeFilterResult
    {
        public readonly FilterType FilterType;
        public readonly bool IsMatch;
        public DocumentTreeNodeFilterResult(FilterType filterType, bool isMatch)
        {
            FilterType = filterType;
            IsMatch = isMatch;
        }
    }

    public interface IDocumentTreeNodeFilter
    {
        DocumentTreeNodeFilterResult GetResult(IDsDocument document);
        DocumentTreeNodeFilterResult GetResult(string name, IDsDocument? document);
        DocumentTreeNodeFilterResult GetResult(AssemblyDef asm);
        DocumentTreeNodeFilterResult GetResult(AssemblyRef asmRef);
        DocumentTreeNodeFilterResult GetResult(ModuleDef module);
        DocumentTreeNodeFilterResult GetResult(ModuleRef moduleRef);
        DocumentTreeNodeFilterResult GetResult(TypeDef type);
        DocumentTreeNodeFilterResult GetResult(MethodDef method);
        DocumentTreeNodeFilterResult GetResult(MethodDef method, ParamDef param);
        DocumentTreeNodeFilterResult GetResult(MethodDef method, dnlib.DotNet.Emit.Local local);
        DocumentTreeNodeFilterResult GetResult(FieldDef field);
        DocumentTreeNodeFilterResult GetResult(PropertyDef property);
        DocumentTreeNodeFilterResult GetResult(EventDef @event);
        DocumentTreeNodeFilterResult GetResult(ResourcesFolderNode node);
        DocumentTreeNodeFilterResult GetResult(Resources.ResourceNode node);
        DocumentTreeNodeFilterResult GetResult(Resources.ResourceElementNode node);
        DocumentTreeNodeFilterResult GetResult(BaseTypeFolderNode node);
        DocumentTreeNodeFilterResult GetResult(BaseTypeNode node);
        DocumentTreeNodeFilterResult GetResult(DerivedTypesFolderNode node);
        DocumentTreeNodeFilterResult GetResult(DerivedTypeNode node);
        DocumentTreeNodeFilterResult GetResult(ReferencesFolderNode node);
        DocumentTreeNodeFilterResult GetResultOther(DocumentTreeNodeData node);
        DocumentTreeNodeFilterResult GetResultAttributes(IHasCustomAttribute provider);
        DocumentTreeNodeFilterResult GetResultBody(MethodDef method);
        DocumentTreeNodeFilterResult GetResultParamDefs(MethodDef method);
        DocumentTreeNodeFilterResult GetResultLocals(MethodDef method);
    }

    public interface IDocumentTreeNodeDataFinder
    {
        DocumentTreeNodeData? FindNode(IDocumentTreeView documentTreeView, object? obj);
    }

    public interface IDocumentTreeNodeDataFinderMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDocumentTreeNodeDataFinderAttribute : ExportAttribute, IDocumentTreeNodeDataFinderMetadata
    {
        public ExportDocumentTreeNodeDataFinderAttribute() : base(typeof(IDocumentTreeNodeDataFinder)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

    public interface IDocumentTreeNodeGroups
    {
        ITreeNodeGroup GetGroup(DocumentTreeNodeGroupType type);
    }

    public interface IDocumentTreeNodeProvider
    {
        NamespaceNode Create(string name);
        TypeNode Create(TypeDef type);
        TypeNode CreateNested(TypeDef type);
        MethodNode Create(MethodDef method);
        FieldNode Create(FieldDef field);
        PropertyNode Create(PropertyDef property);
        EventNode Create(EventDef @event);
        MethodNode CreateProperty(MethodDef method);
        MethodNode CreateEvent(MethodDef method);
        AssemblyReferenceNode Create(AssemblyRef asmRef, ModuleDef module);
        ModuleReferenceNode Create(ModuleRef moduleRef);
        AssemblyDocumentNode CreateAssembly(IDsDotNetDocument document);
        ModuleDocumentNode CreateModule(IDsDotNetDocument document);
    }

    public interface IDocumentTreeViewProvider
    {
        IDocumentTreeView Create(IDocumentTreeNodeFilter? filter = null);
    }

    public interface IDocumentTreeViewSettings
    {
        bool SyntaxHighlight { get; }
        bool SingleClickExpandsTreeViewChildren { get; }
        bool ShowToken { get; }
        bool ShowAssemblyVersion { get; }
        bool ShowAssemblyPublicKeyToken { get; }
        MemberKind MemberKind0 { get; }
        MemberKind MemberKind1 { get; }
        MemberKind MemberKind2 { get; }
        MemberKind MemberKind3 { get; }
        MemberKind MemberKind4 { get; }
        DocumentFilterType FilterDraggedItems { get; }
    }

}

namespace dnSpy.Contracts.Documents.Tabs.DocViewer.ToolTips
{
    using dnSpy.Contracts.Decompiler;
    using dnSpy.Contracts.Images;

    public interface ICodeToolTipWriter
    {
        void Write(Microsoft.VisualStudio.Text.Classification.IClassificationType classificationType, string text);
        bool WriteXmlDoc(string xmlDoc);
        bool WriteXmlDocParameter(string xmlDoc, string parameterName);
        bool WriteXmlDocGeneric(string xmlDoc, string genericParameterName);
    }

    public interface ICodeToolTipProvider
    {
        ICodeToolTipWriter Output { get; }
        ImageReference? Image { get; set; }
        void SetImage(object image);
        ICodeToolTipWriter CreateNewOutput();
        object Create();
    }

    public interface IDocumentViewerToolTipProviderContext
    {
        IDocumentViewer DocumentViewer { get; }
        IDecompiler Decompiler { get; }
        ICodeToolTipProvider Create();
    }

    public interface IDocumentViewerToolTipProvider
    {
        object? Create(IDocumentViewerToolTipProviderContext context, object value);
    }

    public interface IDocumentViewerToolTipProviderMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDocumentViewerToolTipProviderAttribute : ExportAttribute, IDocumentViewerToolTipProviderMetadata
    {
        public ExportDocumentViewerToolTipProviderAttribute() : base(typeof(IDocumentViewerToolTipProvider)) => Order = double.MaxValue;
        public ExportDocumentViewerToolTipProviderAttribute(double order) : base(typeof(IDocumentViewerToolTipProvider)) => Order = order;
        public double Order { get; set; }
    }
}
