// GPLv3-compatible classic dnSpy TreeView contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using dnlib.DotNet;
using dnlib.PE;
using dnSpy.Contracts.TreeView;

namespace dnSpy.Contracts.TreeView
{
    public interface IMDTokenNode
    {
        IMDTokenProvider? Reference { get; }
    }

    public static class TreeNodeDataExtensionMethods
    {
        public static IEnumerable<TreeNodeData> Descendants(this TreeNodeData self) => self.TreeNode.Descendants().Select(a => a.Data);

        public static IEnumerable<TreeNodeData> DescendantsAndSelf(this TreeNodeData self) => self.TreeNode.DescendantsAndSelf().Select(a => a.Data);

        public static T? GetAncestorOrSelf<T>(this TreeNodeData? self) where T : TreeNodeData
        {
            while (self is not null)
            {
                if (self is T found)
                    return found;
                var parent = self.TreeNode.Parent;
                if (parent is null)
                    break;
                self = parent.Data;
            }
            return null;
        }
    }

    public abstract class AsyncNodeProvider
    {
        private readonly Thread _thread;
        private readonly CancellationTokenSource _cancellationTokenSource;
        protected readonly CancellationToken cancellationToken;
        private readonly object _lockObj = new();
        private readonly List<Action> _uiThreadActions = new();
        private readonly TreeNodeData _targetNode;
        private ITreeNode? _msgNode;
        private readonly List<TreeNodeData> _nodesToAdd = new();
        private bool _completedSuccessfully;
        private bool _isRunning;

        protected AsyncNodeProvider(TreeNodeData targetNode)
        {
            _targetNode = targetNode ?? throw new ArgumentNullException(nameof(targetNode));
            _cancellationTokenSource = new CancellationTokenSource();
            cancellationToken = _cancellationTokenSource.Token;
            _thread = new Thread(ThreadMethodImpl) { IsBackground = true };
        }

        public bool IsRunning => _isRunning;
        public bool CompletedSuccessfully => _completedSuccessfully;

        protected void AddNode(TreeNodeData node)
        {
            if (node is null)
                throw new ArgumentNullException(nameof(node));
            lock (_lockObj)
            {
                _nodesToAdd.Add(node);
                if (_nodesToAdd.Count == 1)
                    UI(AddNodes_UI);
            }
        }

        protected void AddMessageNode(Func<TreeNodeData> createNode)
        {
            if (createNode is null)
                throw new ArgumentNullException(nameof(createNode));
            UI(() =>
            {
                try
                {
                    if (_msgNode is null)
                    {
                        var data = createNode();
                        _msgNode = _targetNode.TreeNode.TreeView.Create(data);
                        _targetNode.TreeNode.AddChild(_msgNode);
                    }
                }
                catch { }
            });
        }

        private void UI(Action action)
        {
            bool start;
            lock (_lockObj)
            {
                _uiThreadActions.Add(action);
                start = _uiThreadActions.Count == 1;
            }
            if (start)
                ExecActions();
        }

        private void ExecActions()
        {
            while (true)
            {
                Action? action = null;
                lock (_lockObj)
                {
                    if (_uiThreadActions.Count == 0)
                        return;
                    action = _uiThreadActions[0];
                    _uiThreadActions.RemoveAt(0);
                }
                try { action(); } catch { }
            }
        }

        private void AddNodes_UI()
        {
            List<TreeNodeData> nodes;
            lock (_lockObj)
            {
                nodes = new List<TreeNodeData>(_nodesToAdd);
                _nodesToAdd.Clear();
            }
            foreach (var node in nodes)
            {
                if (_targetNode.TreeNode is null)
                    break;
                var tn = _targetNode.TreeNode.TreeView.Create(node);
                _targetNode.TreeNode.AddChild(tn);
                node.Initialize();
            }
        }

        public void Start() => _thread.Start();

        public void Cancel()
        {
            try { _cancellationTokenSource.Cancel(); } catch { }
        }

        private void ThreadMethodImpl()
        {
            _isRunning = true;
            try
            {
                ThreadMethod();
                _completedSuccessfully = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                _completedSuccessfully = false;
            }
            finally
            {
                _isRunning = false;
                UI(OnCompleted);
            }
        }

        private void OnCompleted()
        {
            if (!_completedSuccessfully)
                AddMessageNode(() => new ErrorMessageNode());
        }

        protected virtual void ThreadMethod() { }
    }

    public abstract class ErrorMessageNodeBase : TreeNodeData
    {
        public abstract string Message { get; }
    }

    internal sealed class ErrorMessageNode : ErrorMessageNodeBase
    {
        private static readonly Guid NodeGuid = new("6E2A8B5A-5D5A-4F2C-9D0D-5B0B5D1A8C7F");
        public override Guid Guid => NodeGuid;
        public override string Message => "Operation failed";
        public override object? Text => Message;
        public override void OnRefreshUI() { }
    }

    internal static class EnumerableExtensions
    {
        public static IEnumerable<TResult> Select<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, TResult> selector)
        {
            foreach (var item in source)
                yield return selector(item);
        }
    }
}

namespace dnSpy.Contracts.TreeView.Text
{
    using dnSpy.Contracts.Text;
    using dnSpy.Contracts.Text.Classification;

    public interface ITreeViewNodeTextElementProvider
    {
        System.Windows.FrameworkElement CreateTextElement(TreeViewNodeClassifierContext context, string contentType, TextElementFlags flags);
    }

    public class TreeViewNodeClassifierContext : TextClassifierContext
    {
        public ITreeView TreeView { get; }
        public TreeNodeData Node { get; }
        public bool IsToolTip { get; }

        public TreeViewNodeClassifierContext(string text, ITreeView treeView, TreeNodeData node, bool isToolTip, bool colorize, IReadOnlyCollection<SpanData<object>>? colors = null)
            : base(text, string.Empty, colorize, colors)
        {
            TreeView = treeView ?? throw new ArgumentNullException(nameof(treeView));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            IsToolTip = isToolTip;
        }
    }
}

namespace dnSpy.Contracts.Documents.TreeView
{
    using dnSpy.Contracts.Decompiler;
    using dnSpy.Contracts.Images;
    using dnSpy.Contracts.Text;
    using dnSpy.Contracts.TreeView;

    public enum MemberKind { NestedTypes, Fields, Events, Properties, Methods }

    public enum DocumentFilterType { All, AllSupported, DotNetOnly }

    public enum NotifyDocumentTreeViewCollection { Clear, Add, Remove }

    public sealed class NotifyDocumentTreeViewCollectionChangedEventArgs : EventArgs
    {
        public NotifyDocumentTreeViewCollection Type { get; private set; }
        public DsDocumentNode[] Nodes { get; private set; }
        private NotifyDocumentTreeViewCollectionChangedEventArgs(DsDocumentNode[] nodes) => Nodes = nodes;

        public static NotifyDocumentTreeViewCollectionChangedEventArgs CreateClear(DsDocumentNode[] clearedDocuments)
        {
            var e = new NotifyDocumentTreeViewCollectionChangedEventArgs(clearedDocuments);
            e.Type = NotifyDocumentTreeViewCollection.Clear;
            return e;
        }
        public static NotifyDocumentTreeViewCollectionChangedEventArgs CreateAdd(DsDocumentNode document)
        {
            var e = new NotifyDocumentTreeViewCollectionChangedEventArgs(new[] { document });
            e.Type = NotifyDocumentTreeViewCollection.Add;
            return e;
        }
        public static NotifyDocumentTreeViewCollectionChangedEventArgs CreateRemove(DsDocumentNode[] documents)
        {
            var e = new NotifyDocumentTreeViewCollectionChangedEventArgs(documents);
            e.Type = NotifyDocumentTreeViewCollection.Remove;
            return e;
        }
    }

    public abstract class PEDocumentNode : DsDocumentNode
    {
        public bool IsExe => (Document.PEImage!.ImageNTHeaders.FileHeader.Characteristics & Characteristics.Dll) == 0;
        protected PEDocumentNode(IDsDocument document) : base(document) { }
    }

    public abstract class UnknownDocumentNode : DsDocumentNode
    {
        protected UnknownDocumentNode(IDsDocument document) : base(document) { }
    }

    public abstract class MessageNode : DocumentTreeNodeData
    {
        public abstract string Message { get; }
        protected MessageNode() { }
    }

    public abstract class AssemblyReferenceNode : DocumentTreeNodeData, IMDTokenNode
    {
        public abstract AssemblyRef AssemblyRef { get; }
        protected AssemblyReferenceNode() { }
        IMDTokenProvider? IMDTokenNode.Reference => AssemblyRef;
    }

    public abstract class ModuleReferenceNode : DocumentTreeNodeData, IMDTokenNode
    {
        public ModuleRef ModuleRef { get; }
        protected ModuleReferenceNode(ModuleRef moduleRef) => ModuleRef = moduleRef ?? throw new ArgumentNullException(nameof(moduleRef));
        IMDTokenProvider? IMDTokenNode.Reference => ModuleRef;
    }

    public abstract class BaseTypeFolderNode : DocumentTreeNodeData
    {
        protected BaseTypeFolderNode() { }
        public abstract void InvalidateChildren();
    }

    public abstract class BaseTypeNode : DocumentTreeNodeData, IMDTokenNode
    {
        public abstract ITypeDefOrRef TypeDefOrRef { get; }
        protected BaseTypeNode() { }
        IMDTokenProvider? IMDTokenNode.Reference => TypeDefOrRef;
    }

    public abstract class DerivedTypeNode : DocumentTreeNodeData, IMDTokenNode
    {
        public abstract TypeDef TypeDef { get; }
        protected DerivedTypeNode() { }
        IMDTokenProvider? IMDTokenNode.Reference => TypeDef;
    }

    public abstract class DerivedTypesFolderNode : DocumentTreeNodeData
    {
        protected DerivedTypesFolderNode() { }
    }

    public abstract class ReferencesFolderNode : DocumentTreeNodeData
    {
        protected ReferencesFolderNode() { }
        public abstract AssemblyReferenceNode Create(AssemblyRef asmRef);
        public ModuleReferenceNode Create(ModuleRef modRef) => Context.DocumentTreeView.Create(modRef);
    }

    public abstract class ResourcesFolderNode : DocumentTreeNodeData
    {
        protected ResourcesFolderNode() { }
    }

    public interface IDsDocumentNodeProvider
    {
        DsDocumentNode? Create(IDocumentTreeView documentTreeView, DsDocumentNode? owner, IDsDocument document);
    }

    public interface IDsDocumentNodeProviderMetadata
    {
        double Order { get; }
    }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportDsDocumentNodeProviderAttribute : ExportAttribute, IDsDocumentNodeProviderMetadata
    {
        public ExportDsDocumentNodeProviderAttribute() : base(typeof(IDsDocumentNodeProvider)) { }
        public double Order { get; set; }
    }

    public static class DocumentTreeNodeDataExtensionMethods
    {
        public static AssemblyDocumentNode? GetAssemblyNode(this TreeNodeData? self) => self.GetAncestorOrSelf<AssemblyDocumentNode>();
        public static ModuleDocumentNode? GetModuleNode(this TreeNodeData? self) => self.GetAncestorOrSelf<ModuleDocumentNode>();
        public static DsDocumentNode? GetDocumentNode(this TreeNodeData? self) => self.GetAncestorOrSelf<DsDocumentNode>();

        public static DsDocumentNode? GetTopNode(this TreeNodeData? self)
        {
            var root = self is null ? null : self.TreeNode.TreeView.Root;
            while (self is not null)
            {
                if (self is DsDocumentNode found)
                {
                    var p = found.TreeNode.Parent;
                    if (p is null || p == root)
                        return found;
                }
                var parent = self.TreeNode.Parent;
                if (parent is null)
                    break;
                self = parent.Data;
            }
            return null;
        }

        public static ModuleDef? GetModule(this TreeNodeData? self) => self.GetDocumentNode()?.Document.ModuleDef;
        public static ModuleDef? GetParentModule(this TreeNodeData? self) => self?.TreeNode.Parent?.Data.GetDocumentNode()?.Document.ModuleDef;
    }
}

namespace dnSpy.Contracts.Documents.TreeView.Resources
{
    using dnSpy.Contracts.Images;
    using dnSpy.Contracts.Text;
    using dnSpy.Contracts.TreeView;

    public enum ResourceDataType { Serialized, Deserialized }

    public sealed class ResourceData
    {
        public string Name { get; }
        private readonly Func<CancellationToken, System.IO.Stream> _getStream;
        public ResourceData(string name, Func<CancellationToken, System.IO.Stream> getStream)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            _getStream = getStream ?? throw new ArgumentNullException(nameof(getStream));
        }
        public System.IO.Stream GetStream(CancellationToken cancellationToken = default) => _getStream(cancellationToken);
    }

    public interface IResourceDataProvider
    {
        IEnumerable<ResourceData> GetResourceData(ResourceDataType type);
        uint FileOffset { get; }
        uint Length { get; }
        uint RVA { get; }
    }

    public interface IResourceNode : IResourceDataProvider
    {
        void WriteShort(dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.IDecompiler decompiler, bool showOffset);
        string? ToString(CancellationToken token, bool canDecompile);
    }

    public static class ResourceDataProviderUtils
    {
        public static IResourceDataProvider? GetResourceDataProvider(DocumentTreeNodeData? node)
        {
            if (node is IResourceDataProvider provider)
                return provider;
            if (node is not null)
                return new NodeResourceDataProvider(node);
            return null;
        }
        private sealed class NodeResourceDataProvider : IResourceDataProvider
        {
            private readonly DocumentTreeNodeData _node;
            public NodeResourceDataProvider(DocumentTreeNodeData node) => _node = node;
            public uint FileOffset => 0;
            public uint Length => 0;
            public uint RVA => 0;
            public IEnumerable<ResourceData> GetResourceData(ResourceDataType type) => Array.Empty<ResourceData>();
        }
    }

    public interface IResourceNodeFactory
    {
        DocumentTreeNodeData? Create(ModuleDef module, Resource resource, ITreeNodeGroup treeNodeGroup);
        DocumentTreeNodeData? Create(ModuleDef module, dnlib.DotNet.Resources.ResourceElement resourceElement, ITreeNodeGroup treeNodeGroup);
    }

    public interface IResourceNodeProvider
    {
        DocumentTreeNodeData? Create(ModuleDef module, Resource resource, ITreeNodeGroup treeNodeGroup);
        DocumentTreeNodeData? Create(ModuleDef module, dnlib.DotNet.Resources.ResourceElement resourceElement, ITreeNodeGroup treeNodeGroup);
    }

    public interface IResourceNodeProviderMetadata { double Order { get; } }

    [MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public sealed class ExportResourceNodeProviderAttribute : ExportAttribute, IResourceNodeProviderMetadata
    {
        public ExportResourceNodeProviderAttribute() : base(typeof(IResourceNodeProvider)) => Order = double.MaxValue;
        public double Order { get; set; }
    }

    public abstract class ResourceNode : DocumentTreeNodeData, IResourceNode
    {
        public dnlib.DotNet.Resource? Resource { get; set; }
        public string Name => Resource?.Name ?? string.Empty;
        private readonly ITreeNodeGroup? _treeNodeGroup;
        protected ResourceNode() { }
        protected ResourceNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resource resource)
        {
            _treeNodeGroup = treeNodeGroup ?? throw new ArgumentNullException(nameof(treeNodeGroup));
            Resource = resource ?? throw new ArgumentNullException(nameof(resource));
        }
        public override ITreeNodeGroup? TreeNodeGroup => _treeNodeGroup;
        public sealed override NodePathName NodePathName => new NodePathName(Guid, NameUtilities.CleanName(Resource?.Name ?? string.Empty));
        protected virtual ImageReference GetIcon() => ExportedImages.None;
        protected override ImageReference GetIcon(IDotNetImageService dnImgMgr) => GetIcon();
        protected override ImageReference? GetExpandedIcon(IDotNetImageService dnImgMgr) => null;
        public sealed override FilterType GetFilterType(IDocumentTreeNodeFilter filter) => filter.GetResult(this).FilterType;
        public uint FileOffset => 0;
        public uint Length => Resource is EmbeddedResource er ? er.Length : 0;
        public uint RVA => 0;
        protected void Save() => SaveResources.Save(new IResourceDataProvider[] { this }, false, ResourceDataType.Deserialized);
        public virtual void WriteShort(dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.IDecompiler decompiler, bool showOffset) { }
        public virtual string? ToString(CancellationToken token, bool canDecompile) => null;
        public virtual IEnumerable<ResourceData> GetResourceData(ResourceDataType type) => type == ResourceDataType.Deserialized ? GetDeserializedData() : GetSerializedData();
        protected virtual IEnumerable<ResourceData> GetDeserializedData() => GetSerializedData();
        protected virtual IEnumerable<ResourceData> GetSerializedData()
        {
            if (Resource is EmbeddedResource er)
                yield return new ResourceData(Resource.Name, ct => er.CreateReader().AsStream());
        }
        public static dnlib.DotNet.Resource? GetResource(DocumentTreeNodeData? node) => (node as ResourceNode)?.Resource;
    }

    public abstract class ResourceElementNode : DocumentTreeNodeData, IResourceNode
    {
        public dnlib.DotNet.Resources.ResourceElement ResourceElement { get; private set; } = null!;
        public string Name => ResourceElement?.Name ?? string.Empty;
        private readonly ITreeNodeGroup? _treeNodeGroup;
        protected ResourceElementNode() { }
        protected ResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement)
        {
            _treeNodeGroup = treeNodeGroup ?? throw new ArgumentNullException(nameof(treeNodeGroup));
            ResourceElement = resourceElement ?? throw new ArgumentNullException(nameof(resourceElement));
        }
        public override ITreeNodeGroup? TreeNodeGroup => _treeNodeGroup;
        public sealed override NodePathName NodePathName => new NodePathName(Guid, NameUtilities.CleanName(ResourceElement?.Name ?? string.Empty));
        protected virtual ImageReference GetIcon() => ExportedImages.None;
        protected override ImageReference GetIcon(IDotNetImageService dnImgMgr) => GetIcon();
        protected override ImageReference? GetExpandedIcon(IDotNetImageService dnImgMgr) => null;
        public sealed override FilterType GetFilterType(IDocumentTreeNodeFilter filter) => filter.GetResult(this).FilterType;
        public uint FileOffset => 0;
        public uint Length => ResourceElement is null ? 0 : ResourceElement.ResourceData.EndOffset - ResourceElement.ResourceData.StartOffset;
        public uint RVA => 0;
        public virtual void WriteShort(dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.IDecompiler decompiler, bool showOffset) { }
        public virtual string? ToString(CancellationToken token, bool canDecompile) => null;
        public virtual IEnumerable<ResourceData> GetResourceData(ResourceDataType type) => type == ResourceDataType.Deserialized ? GetDeserializedData() : GetSerializedData();
        protected abstract IEnumerable<ResourceData> GetDeserializedData();
        protected virtual IEnumerable<ResourceData> GetSerializedData()
        {
            if (ResourceElement is not null)
                yield return new ResourceData(ResourceElement.Name, ct => System.IO.Stream.Null);
        }
        public virtual string? CheckCanUpdateData(dnlib.DotNet.Resources.ResourceElement resourceElement) => null;
        public virtual void UpdateData(dnlib.DotNet.Resources.ResourceElement resourceElement) { ResourceElement = resourceElement ?? throw new ArgumentNullException(nameof(resourceElement)); }
        public static dnlib.DotNet.Resources.ResourceElement? GetResourceElement(DocumentTreeNodeData? node) => (node as ResourceElementNode)?.ResourceElement;
    }

    public abstract class ResourceElementSetNode : DocumentTreeNodeData
    {
        protected ResourceElementSetNode() { }
        protected ResourceElementSetNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resource resource) { }
        public abstract void RegenerateEmbeddedResource();
        public override NodePathName NodePathName => new NodePathName(Guid, NameUtilities.CleanName(ToString() ?? string.Empty));
    }

    internal static class ExportedImages
    {
        public static readonly ImageReference None = default;
    }

    internal static class EmbeddedResourceExtensions
    {
        public static int _unused;
    }

    public abstract class BuiltInResourceElementNode : ResourceElementNode
    {
        protected BuiltInResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement) : base(treeNodeGroup, resourceElement) { }
    }

    public abstract class ImageResourceElementNode : ResourceElementNode
    {
        protected ImageResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement) : base(treeNodeGroup, resourceElement) { }
        protected override IEnumerable<ResourceData> GetDeserializedData() => System.Array.Empty<ResourceData>();
    }

    public abstract class SerializedImageResourceElementNode : ResourceElementNode
    {
        protected SerializedImageResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement) : base(treeNodeGroup, resourceElement) { }
        public virtual dnlib.DotNet.Resources.ResourceElement? GetAsRawImage() => ResourceElement;
    }

    public abstract class SerializedImageListStreamerResourceElementNode : ResourceElementNode
    {
        protected SerializedImageListStreamerResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement) : base(treeNodeGroup, resourceElement) { }
        public virtual ImageListOptions? ImageListOptions => null;
    }

    public abstract class UnknownSerializedResourceElementNode : ResourceElementNode
    {
        protected UnknownSerializedResourceElementNode(ITreeNodeGroup treeNodeGroup, dnlib.DotNet.Resources.ResourceElement resourceElement) : base(treeNodeGroup, resourceElement) { }
        protected override IEnumerable<ResourceData> GetDeserializedData() => System.Array.Empty<ResourceData>();
    }

    public static class SaveResources
    {
        public static ResourceData[] GetResourceData(IResourceDataProvider[]? nodes, ResourceDataType resourceDataType) => nodes is null ? Array.Empty<ResourceData>() : System.Linq.Enumerable.ToArray(System.Linq.Enumerable.SelectMany(nodes, n => n.GetResourceData(resourceDataType)));
        public static void Save(DocumentTreeNodeData[] nodes) { }
        public static void Save(IResourceDataProvider[]? nodes, bool useSubDirs, ResourceDataType resourceDataType, System.Windows.Window? ownerWindow = null)
        {
            if (nodes is null)
                return;
            var data = GetResourceData(nodes, resourceDataType);
            if (data.Length == 0)
                return;
            var basePath = string.Empty;
            if (data.Length == 1)
            {
                using var dlg = new System.Windows.Forms.SaveFileDialog
                {
                    Filter = dnSpy.Contracts.MVVM.PickFilenameConstants.AnyFilenameFilter,
                    RestoreDirectory = true,
                    ValidateNames = true,
                    FileName = System.IO.Path.GetFileName(data[0].Name),
                };
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return;
                basePath = dlg.FileName;
                using var stream = data[0].GetStream(default);
                using var outStream = System.IO.File.Create(basePath);
                stream.CopyTo(outStream);
                return;
            }
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return;
                basePath = dlg.SelectedPath;
            }
            foreach (var item in data)
            {
                var name = item.Name.Replace('/', System.IO.Path.DirectorySeparatorChar).Replace('\\', System.IO.Path.DirectorySeparatorChar);
                var fullPath = useSubDirs ? System.IO.Path.Combine(basePath, name) : System.IO.Path.Combine(basePath, System.IO.Path.GetFileName(name));
                var dir = System.IO.Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                    System.IO.Directory.CreateDirectory(dir);
                using var stream = item.GetStream(default);
                using var outStream = System.IO.File.Create(fullPath);
                stream.CopyTo(outStream);
            }
        }
        public static bool CanSave(DocumentTreeNodeData[] nodes) => nodes is { Length: > 0 };
    }

}
