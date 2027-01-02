using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Controls;
using dnSpy.Contracts.Documents;
using dnSpy.Contracts.Documents.Tabs;
using dnSpy.Contracts.Documents.Tabs.DocViewer;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Scripting;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Themes;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.TreeView;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;
using WpfControls = System.Windows.Controls;

namespace DnSpy.App.Services;

internal sealed class LegacyBridgeTokenProvider : dnlib.DotNet.IMDTokenProvider
{
    public LegacyBridgeTokenProvider(int token)
    {
        MDToken = new MDToken(unchecked((uint)token));
        Rid = MDToken.Rid;
    }
    public MDToken MDToken { get; }
    public uint Rid { get; set; }
}

internal sealed class LegacyHostDocument : IDsDotNetDocument
{
    private readonly Dictionary<Type, List<object>> _annotations = new();
    public string? Filename { get; set; }
    public bool IsAutoLoaded { get; set; }
    public AssemblyDef? AssemblyDef { get; set; }
    public ModuleDef? ModuleDef { get; set; }

    public T? AddAnnotation<T>(T? annotation) where T : class
    {
        if (annotation is null)
            return null;
        if (!_annotations.TryGetValue(typeof(T), out var list))
            _annotations[typeof(T)] = list = new List<object>();
        if (!list.Contains(annotation))
            list.Add(annotation);
        return annotation;
    }

    public T? Annotation<T>() where T : class =>
        _annotations.TryGetValue(typeof(T), out var list) ? list.OfType<T>().FirstOrDefault() : null;

    public IEnumerable<T> Annotations<T>() where T : class =>
        _annotations.TryGetValue(typeof(T), out var list) ? list.OfType<T>().ToArray() : Array.Empty<T>();

    public void RemoveAnnotations<T>() where T : class => _annotations.Remove(typeof(T));
}

internal sealed class LegacyBridgeNode : DocumentTreeNodeData, dnSpy.Contracts.TreeView.IMDTokenNode
{
    private readonly string _text;
    private readonly Guid _guid;
    private readonly NodePathName _pathName;
    private readonly IMDTokenProvider? _reference;

    public LegacyBridgeNode(string text, Guid guid, NodePathName pathName, IMDTokenProvider? reference = null)
    {
        _text = text;
        _guid = guid;
        _pathName = pathName;
        _reference = reference;
    }

    public override Guid Guid => _guid;
    public override NodePathName NodePathName => _pathName;
    public IMDTokenProvider? Reference => _reference;
    protected override void WriteCore(ITextColorWriter output, dnSpy.Contracts.Decompiler.IDecompiler decompiler, DocumentNodeWriteOptions options) =>
        output.Write(BoxedTextColor.Text, _text);
}

internal static class LegacyContextTreeNodes
{
    public static TreeNodeData FromAssemblyNode(AssemblyTreeNode node)
    {
        if (node.MetadataObject is LegacyTreeNodeContent content)
            return content.ClassicNode;
        var token = node.Token;
        switch (node.Kind)
        {
            case AssemblyNodeKind.Assembly:
                return new AssemblyDocumentNode(new LegacyHostDocument
                {
                    Filename = node.Assembly.Path,
                    AssemblyDef = node.Assembly.Assembly,
                    ModuleDef = node.Assembly.Module,
                });
            case AssemblyNodeKind.Method when node.MetadataObject is MethodDef method:
                return new MethodNode(method);
            case AssemblyNodeKind.Type when node.MetadataObject is TypeDef type:
                return new TypeNode(type);
            case AssemblyNodeKind.Field when node.MetadataObject is FieldDef field:
                return new FieldNode(field);
            case AssemblyNodeKind.Property when node.MetadataObject is PropertyDef property:
                return new PropertyNode(property);
            case AssemblyNodeKind.Event when node.MetadataObject is EventDef ev:
                return new EventNode(ev);
            case AssemblyNodeKind.Namespace:
                return new NamespaceNode(node.FullName ?? node.Name);
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Module:
                return new ModuleDocumentNode(new LegacyHostDocument
                {
                    Filename = node.Module is not null ? node.Assembly.GetModulePath(node.Module) : node.Assembly.Path,
                    ModuleDef = node.Module ?? node.Assembly.Module,
                });
        }
        if (node.MetadataObject is dnlib.DotNet.IMDTokenProvider provider)
            return new LegacyBridgeNode(node.DisplayName, MapGuid(node), BuildPathName(node, provider), provider);
        if (token != 0)
        {
            var reference = new LegacyBridgeTokenProvider(token);
            return new LegacyBridgeNode(node.DisplayName, MapGuid(node), BuildPathName(node, reference), reference);
        }
        return new LegacyBridgeNode(node.DisplayName, MapGuid(node), BuildPathName(node, null), null);
    }

    public static TreeNodeData FromCodeDocument(CodeDocumentViewModel doc)
    {
        if (doc.Node is not null)
            return FromAssemblyNode(doc.Node);
        var token = doc.EntityToken;
        if (token == 0)
            return new LegacyBridgeNode(doc.Title, new Guid(DocumentTreeViewConstants.PEDOCUMENT_NODE_GUID),
                new NodePathName(new Guid(DocumentTreeViewConstants.PEDOCUMENT_NODE_GUID), doc.Title.ToUpperInvariant()), null);
        var reference = new LegacyBridgeTokenProvider(token);
        return new LegacyBridgeNode(doc.Title, MapTokenGuid(token), new NodePathName(MapTokenGuid(token), doc.Title), reference);
    }

    private static Guid MapTokenGuid(int token)
    {
        var table = (uint)token >> 24;
        return table switch
        {
            0x06 => new Guid(DocumentTreeViewConstants.METHOD_NODE_GUID),
            0x02 => new Guid(DocumentTreeViewConstants.TYPE_NODE_GUID),
            0x04 => new Guid(DocumentTreeViewConstants.FIELD_NODE_GUID),
            0x17 => new Guid(DocumentTreeViewConstants.PROPERTY_NODE_GUID),
            0x14 => new Guid(DocumentTreeViewConstants.EVENT_NODE_GUID),
            _ => new Guid(DocumentTreeViewConstants.PEDOCUMENT_NODE_GUID),
        };
    }

    private static Guid MapGuid(AssemblyTreeNode node) => node.Kind switch
    {
        AssemblyNodeKind.Assembly => new Guid(DocumentTreeViewConstants.ASSEMBLY_NODE_GUID),
        AssemblyNodeKind.Namespace => new Guid(DocumentTreeViewConstants.NAMESPACE_NODE_GUID),
        AssemblyNodeKind.Type => new Guid(DocumentTreeViewConstants.TYPE_NODE_GUID),
        AssemblyNodeKind.Method => new Guid(DocumentTreeViewConstants.METHOD_NODE_GUID),
        AssemblyNodeKind.Field => new Guid(DocumentTreeViewConstants.FIELD_NODE_GUID),
        AssemblyNodeKind.Property => new Guid(DocumentTreeViewConstants.PROPERTY_NODE_GUID),
        AssemblyNodeKind.Event => new Guid(DocumentTreeViewConstants.EVENT_NODE_GUID),
        AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Module => new Guid(DocumentTreeViewConstants.MODULE_NODE_GUID),
        _ => new Guid(DocumentTreeViewConstants.UNKNOWN_DOCUMENT_NODE_GUID),
    };

    private static NodePathName BuildPathName(AssemblyTreeNode node, dnlib.DotNet.IMDTokenProvider? provider)
    {
        if (provider is not null && node.MetadataObject is not null)
        {
            if (provider is MethodDef) return new NodePathName(new Guid(DocumentTreeViewConstants.METHOD_NODE_GUID), MethodFullName(node));
            if (provider is FieldDef) return new NodePathName(new Guid(DocumentTreeViewConstants.FIELD_NODE_GUID), MemberFullName(node, provider));
            if (provider is PropertyDef) return new NodePathName(new Guid(DocumentTreeViewConstants.PROPERTY_NODE_GUID), MemberFullName(node, provider));
            if (provider is EventDef) return new NodePathName(new Guid(DocumentTreeViewConstants.EVENT_NODE_GUID), MemberFullName(node, provider));
            if (provider is TypeDef) return new NodePathName(new Guid(DocumentTreeViewConstants.TYPE_NODE_GUID), node.FullName ?? node.Name);
        }
        if (node.Kind == AssemblyNodeKind.Assembly || node.Category == AssemblyNodeCategory.Module)
            return new NodePathName(MapGuid(node), (node.Assembly.Path ?? "").ToUpperInvariant());
        if (node.Kind == AssemblyNodeKind.Namespace)
            return new NodePathName(new Guid(DocumentTreeViewConstants.NAMESPACE_NODE_GUID), node.FullName ?? node.Name);
        return new NodePathName(MapGuid(node), node.FullName ?? node.Name);
    }

    private static string MethodFullName(AssemblyTreeNode node) =>
        (node.MetadataObject as MethodDef)?.FullName ?? node.FullName ?? node.Name;

    private static string MemberFullName(AssemblyTreeNode node, dnlib.DotNet.IMDTokenProvider provider)
    {
        return provider switch
        {
            FieldDef f => f.FullName,
            PropertyDef p => p.FullName,
            EventDef e => e.FullName,
            _ => node.FullName ?? node.Name,
        };
    }
}

internal sealed class LegacyRootTreeNodeData : TreeNodeData
{
    public override Guid Guid { get; }
    public override string ToString() => "{Root}";
    public LegacyRootTreeNodeData(Guid guid) => Guid = guid;
}

internal sealed class LegacyTreeViewNode : ITreeNode
{
    private readonly List<ITreeNode> _children = new();
    private readonly List<TreeNodeData> _dataChildren = new();
    public ITreeView TreeView { get; }
    public TreeNodeData Data { get; }
    public ITreeNode? Parent { get; private set; }
    public IList<ITreeNode> Children => _children;
    public IEnumerable<TreeNodeData> DataChildren => _dataChildren;
    public bool LazyLoading { get; set; }
    public bool IsExpanded { get; set; }
    public bool IsHidden { get; set; }
    public bool IsVisible => !IsHidden && (Parent is null || Parent.IsVisible && Parent.IsExpanded);

    public LegacyTreeViewNode(ITreeView treeView, TreeNodeData data)
    {
        TreeView = treeView;
        Data = data;
        data.TreeNode = this;
    }

    public void EnsureChildrenLoaded()
    {
        if (_children.Count > 0 || !LazyLoading)
            return;
        foreach (var child in Data.CreateChildren())
            AddChild(child);
    }

    public void AddChild(ITreeNode node)
    {
        if (node is LegacyTreeViewNode typed)
            typed.Parent = this;
        _children.Add(node);
        _dataChildren.Add(node.Data);
    }

    public void AddChild(TreeNodeData data) => AddChild(((LegacyTreeView)TreeView).CreateNode(this, data));
    public IEnumerable<ITreeNode> Descendants()
    {
        foreach (var child in _children)
        {
            yield return child;
            foreach (var descendant in child.Descendants())
                yield return descendant;
        }
    }
    public IEnumerable<ITreeNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var descendant in Descendants())
            yield return descendant;
    }
    public void RefreshUI() => Data.OnRefreshUI();
    public void Update() { foreach (var child in _children) child.Update(); Data.OnChildrenChanged(_dataChildren.ToArray(), Array.Empty<TreeNodeData>()); }
}

internal sealed class LegacyTreeView : ITreeView
{
    private readonly WpfControls.TreeView _uiObject = new();
    private readonly List<TreeNodeData> _selected = new();
    private readonly LegacyRootTreeNodeData _rootData;
    private readonly LegacyTreeViewNode _root;

    public Guid Guid { get; }
    public ITreeNode Root => _root;
    public WpfControls.Control UIObject => _uiObject;
    public TreeNodeData? SelectedItem => _selected.Count > 0 ? _selected[^1] : null;
    public TreeNodeData[] SelectedItems => _selected.ToArray();
    public TreeNodeData[] TopLevelSelection => ComputeTopLevelSelection();
    public event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged;
#pragma warning disable CS0067
    public event EventHandler<TreeViewNodeRemovedEventArgs>? NodeRemoved;
#pragma warning restore CS0067

    public LegacyTreeView(Guid guid, TreeViewOptions? options)
    {
        Guid = guid;
        if (options?.RootNode is { } rootData)
        {
            _rootData = rootData as LegacyRootTreeNodeData ?? new LegacyRootTreeNodeData(rootData.Guid);
            _root = new LegacyTreeViewNode(this, rootData);
        }
        else
        {
            _rootData = new LegacyRootTreeNodeData(guid);
            _root = new LegacyTreeViewNode(this, _rootData);
        }
    }

    internal LegacyTreeViewNode CreateNode(ITreeNode parent, TreeNodeData data)
    {
        // Ensure the child parent is assigned when it is added through AddChild(node).
        return new LegacyTreeViewNode(this, data);
    }

    public ITreeNode Create(TreeNodeData data) => new LegacyTreeViewNode(this, data);

    public void SelectItems(IEnumerable<TreeNodeData> items)
    {
        _selected.Clear();
        _selected.AddRange(items.Where(i => i is not null));
        SelectionChanged?.Invoke(this, new TreeViewSelectionChangedEventArgs(_selected.ToArray()));
    }

    public void SelectAll() => SelectItems(_root.Descendants().Select(n => n.Data));
    public void Focus() { }
    public void ScrollIntoView() { }
    public void RefreshAllNodes()
    {
        _root.RefreshUI();
        foreach (var node in _root.Descendants())
            node.RefreshUI();
    }
    public TreeNodeData? FromImplNode(object? selectedItem) => selectedItem as TreeNodeData;
    public object? ToImplNode(TreeNodeData node) => node;
    public void CollapseUnusedNodes()
    {
        foreach (var node in _root.Descendants())
            if (!_selected.Contains(node.Data))
                node.IsExpanded = false;
    }

    private TreeNodeData[] ComputeTopLevelSelection()
    {
        var selectedSet = new HashSet<TreeNodeData>(_selected);
        return _selected.Where(item =>
        {
            for (var parent = item.TreeNode?.Parent; parent is not null; parent = parent.Parent)
                if (selectedSet.Contains(parent.Data))
                    return false;
            return true;
        }).ToArray();
    }

    public void Dispose() { }
}

internal sealed class LegacyTreeViewService : ITreeViewService
{
    public ITreeView Create(Guid guid, TreeViewOptions options) => new LegacyTreeView(guid, options);
}

internal sealed class LegacyDocumentTreeView : IDocumentTreeView
{
    private readonly ExtensionHost _host;
    private readonly LegacyTreeView _treeView;
    private readonly LegacyDotNetImageService _images = new();
    private readonly IWpfCommands _wpfCommands;

    public LegacyDocumentTreeView(ExtensionHost host, IWpfCommandService wpfCommands)
    {
        _host = host;
        _wpfCommands = wpfCommands.GetCommands(ControlConstants.GUID_DOCUMENT_TREEVIEW);
        _treeView = new LegacyTreeView(new Guid(ControlConstants.GUID_DOCUMENT_TREEVIEW.ToString("D")), new TreeViewOptions());
        _treeView.SelectionChanged += (_, e) => SelectionChanged?.Invoke(this, e);
    }

    public ITreeView TreeView => _treeView;
    public IDotNetImageService DotNetImageService => _images;
    public IWpfCommands WpfCommands => _wpfCommands;
    public event EventHandler<DocumentTreeNodeActivatedEventArgs>? NodeActivated;
    public event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged;
    public bool CanSortTopNodes => _host.OwnerViewModel?.Workspace.Assemblies.Count > 1;

    public bool RaiseNodeActivated(DocumentTreeNodeData node)
    {
        NodeActivated?.Invoke(this, new DocumentTreeNodeActivatedEventArgs(node));
        if (node is dnSpy.Contracts.TreeView.IMDTokenNode tokenNode && tokenNode.Reference is not null)
        {
            var vm = _host.OwnerViewModel;
            if (vm is not null)
            {
                var treeNode = vm.Workspace.Assemblies
                    .Select(a => a.FindNodeByToken(unchecked((int)tokenNode.Reference.MDToken.Raw)))
                    .FirstOrDefault(n => n is not null);
                if (treeNode is not null)
                {
                    _ = vm.OpenEntityAsync(treeNode.Assembly, treeNode, vm.SelectedLanguage);
                    return true;
                }
            }
        }
        return false;
    }

    public DsDocumentNode? FindNode(IDsDocument? document)
    {
        if (document?.Filename is not { } filename)
            return null;
        var assembly = _host.OwnerViewModel?.Workspace.Assemblies.FirstOrDefault(a =>
            string.Equals(a.Path, filename, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.FileName, filename, StringComparison.OrdinalIgnoreCase));
        if (assembly is null)
            return null;
        return new AssemblyDocumentNode(new LegacyHostDocument
        {
            Filename = assembly.Path,
            AssemblyDef = assembly.Assembly,
            ModuleDef = assembly.Module,
        });
    }

    public AssemblyDocumentNode? FindNode(AssemblyDef? assembly)
    {
        if (assembly is null) return null;
        var loaded = _host.OwnerViewModel?.Workspace.Assemblies.FirstOrDefault(a =>
            ReferenceEquals(a.Assembly, assembly) ||
            string.Equals(a.FullAssemblyName, assembly.FullName, StringComparison.Ordinal));
        if (loaded is null) return null;
        return new AssemblyDocumentNode(new LegacyHostDocument
        {
            Filename = loaded.Path, AssemblyDef = loaded.Assembly, ModuleDef = loaded.Module,
        });
    }

    public ModuleDocumentNode? FindNode(ModuleDef? module)
    {
        if (module is null) return null;
        var loaded = _host.OwnerViewModel?.Workspace.Assemblies.FirstOrDefault(a => a.Modules.Any(m => ReferenceEquals(m, module) || module == m));
        if (loaded is null) return null;
        return new ModuleDocumentNode(new LegacyHostDocument
        {
            Filename = loaded.GetModulePath(module), ModuleDef = module, AssemblyDef = loaded.Assembly,
        });
    }

    public TypeNode? FindNode(TypeDef? type) => type is null ? null : new TypeNode(type);
    public MethodNode? FindNode(MethodDef? method) => method is null ? null : new MethodNode(method);
    public FieldNode? FindNode(FieldDef? field) => field is null ? null : new FieldNode(field);
    public PropertyNode? FindNode(PropertyDef? property) => property is null ? null : new PropertyNode(property);
    public EventNode? FindNode(EventDef? @event) => @event is null ? null : new EventNode(@event);

    public NamespaceNode? FindNamespaceNode(IDsDocument? module, string? @namespace)
    {
        var targetModule = module is IDsDotNetDocument dotNet ? dotNet.ModuleDef : null;
        if (targetModule is null)
        {
            var loaded = FindNode(module);
            targetModule = loaded?.Document is IDsDotNetDocument d ? d.ModuleDef : null;
        }
        if (targetModule is null)
            return null;
        return new NamespaceNode(@namespace ?? "");
    }

    public IEnumerable<ModuleDocumentNode> GetAllModuleNodes()
    {
        var vm = _host.OwnerViewModel;
        if (vm is null)
            return Array.Empty<ModuleDocumentNode>();
        return vm.Workspace.Assemblies.SelectMany(a => a.Modules.Select(m => new ModuleDocumentNode(new LegacyHostDocument
        {
            Filename = a.GetModulePath(m), ModuleDef = m, AssemblyDef = a.Assembly,
        }))).ToList();
    }

    public IEnumerable<DsDocumentNode> GetAllCreatedDocumentNodes()
    {
        var vm = _host.OwnerViewModel;
        if (vm is null)
            return Array.Empty<DsDocumentNode>();
        return vm.Workspace.Assemblies.Select(a => (DsDocumentNode)new AssemblyDocumentNode(new LegacyHostDocument
        {
            Filename = a.Path, AssemblyDef = a.Assembly, ModuleDef = a.Module,
        })).ToList();
    }

    public void SetDecompiler(dnSpy.Contracts.Decompiler.IDecompiler decompiler)
    {
        if (decompiler is null) return;
        if (_host.OwnerViewModel is { } vm && DecompilerLanguageUi.TryParseLanguage(decompiler.UniqueGuid.ToString("D"), out var language))
            vm.SelectedLanguageIndex = language.ToLanguageIndex();
        else
            _host.WriteOutput(string.Format(Localization.T("Classic extension requested decompiler '{0}', which has no live Avalonia document-viewer mapping."), decompiler.UniqueNameUI), ExtensionLogLevel.Warning, "Extensions");
    }

    public void SortTopNodes()
    {
        _host.WriteOutput(Localization.T("Classic document tree view sorted its nodes (the bound Avalonia explorer keeps its own order)."), ExtensionLogLevel.Info, "Extensions");
    }
}

internal sealed class LegacyDotNetImageService : IDotNetImageService { }

internal sealed class LegacyEmptyDocumentTabContent : DocumentTabContent
{
    private readonly DocumentTreeNodeData[] _nodes;
    public override IEnumerable<DocumentTreeNodeData> Nodes => _nodes;
    public override string Title => Localization.T("Empty tab");
    public LegacyEmptyDocumentTabContent(DocumentTreeNodeData[]? nodes = null) => _nodes = nodes ?? Array.Empty<DocumentTreeNodeData>();
    public override DocumentTabContent Clone() => new LegacyEmptyDocumentTabContent(_nodes.ToArray());
    public override DocumentTabUIContext CreateUIContext(IDocumentTabUIContextLocator locator) => new LegacyDocumentTabUiContext();
}

internal sealed class LegacyDocumentTabUiContext : DocumentTabUIContext
{
    public override object? UIObject => Localization.T("Classic extension document tab");
}

internal sealed class LegacyDocumentTab : IDocumentTab
{
    private readonly LegacyDocumentTabService _service;
    private DocumentTabContent _content;
    private DocumentTabUIContext _uiContext;
    public LegacyDocumentTab(LegacyDocumentTabService service, DocumentTabContent content)
    {
        _service = service;
        _content = content;
        _uiContext = content.CreateUIContext(new LegacyDocumentTabUIContextLocator());
    }
    public DocumentTabContent Content => _content;
    public DocumentTabUIContext UIContext => _uiContext;
    public IDocumentTabService DocumentTabService => _service;
    public bool IsActiveTab => ReferenceEquals(_service.ActiveTab, this);
    private double _zoom = 1.0;
    public void DeserializeUI(ISettingsSection tabContentUI)
    {
        if (tabContentUI.Attribute<double?>("zoom") is { } zoom && zoom > 0)
            _zoom = zoom;
    }
    public void SerializeUI(ISettingsSection tabContentUI) => tabContentUI.Attribute("zoom", _zoom);
    public void Show(DocumentTabContent tabContent, object? uiState, Action<ShowTabContentEventArgs>? onShown)
    {
        if (tabContent is null) throw new ArgumentNullException(nameof(tabContent));
        try { _content.OnHide(); } catch { }
        try { _uiContext.OnHide(); } catch { }
        _content = tabContent;
        _content.DocumentTab = this;
        _uiContext = tabContent.CreateUIContext(new LegacyDocumentTabUIContextLocator());
        _uiContext.DocumentTab = this;
        try { _uiContext.RestoreUIState(uiState); } catch { }
        var showContext = new LegacyShowContext(_uiContext) { OnShown = onShown };
        tabContent.OnShow(showContext);
        try { _uiContext.OnShow(); } catch { }
        var args = new ShowTabContentEventArgs { Success = true };
        onShown?.Invoke(args);
        showContext.OnShown = null;
    }
    public void TrySetFocus() { }
    public void Close() => _service.Close(this);
}

internal sealed class LegacyDocumentTabService : IDocumentTabService
{
    private readonly ExtensionHost _host;
    private readonly LegacyExtensionHost _legacyHost;
    private readonly LegacyDocumentTreeView _documentTreeView;
    private readonly List<IDocumentTab> _tabs = new();
    private IDocumentTab? _activeTab;

    public LegacyDocumentTabService(LegacyExtensionHost legacyHost, ExtensionHost host, LegacyDocumentTreeView documentTreeView)
    {
        _legacyHost = legacyHost;
        _host = host;
        _documentTreeView = documentTreeView;
    }

    public IDocumentTreeView DocumentTreeView => _documentTreeView;
    public IEnumerable<IDocumentTab> SortedTabs => _tabs.ToArray();
    public IEnumerable<IDocumentTab> VisibleFirstTabs => SortedTabs;
    public IDocumentTab? ActiveTab
    {
        get => _activeTab ??= _tabs.LastOrDefault();
        set => _activeTab = value;
    }
    public IDocumentTab GetOrCreateActiveTab() => ActiveTab ?? OpenEmptyTab();
    public IDocumentTab OpenEmptyTab()
    {
        var tab = new LegacyDocumentTab(this, new LegacyEmptyDocumentTabContent());
        _tabs.Add(tab);
        _activeTab = tab;
        return tab;
    }
    public void SetFocus(IDocumentTab tab) => _activeTab = tab;
    public void Refresh(IEnumerable<IDocumentTab> tabs)
    {
        foreach (var tab in tabs)
        {
            foreach (var node in tab.Content.Nodes)
                node.OnRefreshUI();
        }
    }
    public void Refresh<T>() where T : DocumentTreeNodeData => Refresh(_tabs.Where(t => t.Content.Nodes.Any(n => n is T)));
    public void Refresh(Predicate<DocumentTreeNodeData> pred) => Refresh(_tabs.Where(t => t.Content.Nodes.Any(n => pred(n))));
    public void Close(IDocumentTab tab)
    {
        if (tab is null) return;
        _tabs.Remove(tab);
        if (ReferenceEquals(_activeTab, tab))
            _activeTab = _tabs.LastOrDefault();
    }
    public void CloseAll()
    {
        _tabs.Clear();
        _activeTab = null;
    }
    public DocumentTabContent? TryCreateContent(DocumentTreeNodeData[] nodes)
    {
        if (nodes is null || nodes.Length == 0)
            return null;
        // Classic IDocumentTabContentFactory exports get first chance to create the real tab content.
        var classic = _legacyHost.TryCreateDocumentTabContent(nodes);
        if (classic is not null)
            return classic;
        if (_host.OwnerViewModel is not null)
        {
            foreach (var node in nodes)
            {
                if (node is MethodNode m)
                    return new LegacyNodeDocumentTabContent(node, string.Format(Localization.T("Method: {0}"), m.MethodDef.FullName));
                if (node is TypeNode t)
                    return new LegacyNodeDocumentTabContent(node, string.Format(Localization.T("Type: {0}"), t.TypeDef.FullName));
            }
        }
        return new LegacyNodeDocumentTabContent(nodes[0], nodes[0].ToString() ?? Localization.T("Document"));
    }
}

internal sealed class LegacyNodeDocumentTabContent : DocumentTabContent
{
    private readonly DocumentTreeNodeData _node;
    private readonly string _title;
    public LegacyNodeDocumentTabContent(DocumentTreeNodeData node, string title) { _node = node; _title = title; }
    public override IEnumerable<DocumentTreeNodeData> Nodes => new[] { _node };
    public override string Title => _title;
    public override DocumentTabContent Clone() => new LegacyNodeDocumentTabContent(_node, _title);
    public override DocumentTabUIContext CreateUIContext(IDocumentTabUIContextLocator locator) => new LegacyDocumentTabUiContext();
}

internal sealed class LegacyDocumentViewerContext : IDocumentViewer
{
    private readonly CodeDocumentViewModel _doc;
    public LegacyDocumentViewerContext(CodeDocumentViewModel doc) => _doc = doc;
    public DocumentTabContent? Content => null;
    public string? Title => _doc.Title;
    public string? Text => _doc.Text;
    public object? UIObject => _doc;
}

internal sealed class LegacyStatusBarService : IAppStatusBar
{
    private readonly ExtensionHost _host;
    private string _lastText = "";
    private bool _open = true;
    public LegacyStatusBarService(ExtensionHost host) => _host = host;
    public void Open()
    {
        _open = true;
        if (_host.OwnerViewModel is { } vm)
            vm.StatusMessage = _lastText;
    }
    public void Show(string text)
    {
        _lastText = text ?? "";
        if (_host.OwnerViewModel is { } vm)
        {
            if (_open) vm.StatusMessage = _lastText;
        }
        else
            _host.WriteOutput(_lastText, ExtensionLogLevel.Info, "Status");
    }
    public void Close()
    {
        _open = false;
        if (_host.OwnerViewModel is { } vm)
            vm.StatusMessage = "";
    }
}

internal sealed class LegacyInfoBarElement : IInfoBarElement
{
    private readonly Action _close;
    public string Message { get; }
    public InfoBarIcon Icon { get; }
    public LegacyInfoBarElement(string message, InfoBarIcon icon, Action close) { Message = message; Icon = icon; _close = close; }
    public void Close() => _close();
}

internal sealed class LegacyInfoBarService : IAppInfoBar
{
    private readonly ExtensionHost _host;
    public LegacyInfoBarService(ExtensionHost host) => _host = host;
    public IInfoBarElement Show(string message, InfoBarIcon icon = InfoBarIcon.Information, params InfoBarInteraction[] interactions)
    {
        var vm = _host.OwnerViewModel;
        InfoBarItem? item = null;
        void Close()
        {
            if (item is not null)
            {
                item.IsVisible = false;
                vm?.InfoBars.Remove(item);
            }
        }
        var element = new LegacyInfoBarElement(message ?? "", icon, Close);
        if (vm is null)
        {
            _host.WriteOutput(message ?? "", icon == InfoBarIcon.Error ? ExtensionLogLevel.Error : icon == InfoBarIcon.Warning ? ExtensionLogLevel.Warning : ExtensionLogLevel.Info, "InfoBar");
            return element;
        }
        var primary = interactions?.FirstOrDefault();
        var secondary = interactions is { Length: > 1 } ? interactions[1] : default;
        ICommand? primaryCommand = null;
        object? primaryParam = null;
        var primaryInteraction = interactions is { Length: > 0 } ? interactions[0] : default;
        var hasPrimary = interactions is { Length: > 0 };
        if (hasPrimary && primaryInteraction.Action is not null)
        {
            var action = primaryInteraction.Action;
            var text = primaryInteraction.Text;
            primaryCommand = new ViewModels.RelayCommand(_ => action(new LegacyInfoBarInteractionContext(text, Close, () => { })));
        }
        ICommand? secondaryCommand = null;
        object? secondaryParam = null;
        var hasSecondary = interactions is { Length: > 1 };
        var secondaryInteraction = hasSecondary ? interactions![1] : default;
        if (hasSecondary && secondaryInteraction.Action is not null)
        {
            var action = secondaryInteraction.Action;
            var text = secondaryInteraction.Text;
            secondaryCommand = new ViewModels.RelayCommand(_ => action(new LegacyInfoBarInteractionContext(text, Close, () => { })));
        }
        item = new InfoBarItem
        {
            Title = Localization.T("Extension"),
            Message = element.Message,
            IconHint = icon == InfoBarIcon.Error ? "StatusError" : icon == InfoBarIcon.Warning ? "StatusWarning" : "StatusInformation",
            IsError = icon == InfoBarIcon.Error,
            ActionText = hasPrimary ? primaryInteraction.Text : null,
            ActionCommand = primaryCommand,
            ActionParameter = primaryParam,
            SecondaryActionText = hasSecondary ? secondaryInteraction.Text : null,
            SecondaryActionCommand = secondaryCommand,
            SecondaryActionParameter = secondaryParam,
            CloseCommand = new ViewModels.RelayCommand(_ => Close()),
        };
        vm.InfoBars.Add(item);
        return element;
    }
}

internal sealed class LegacyInfoBarInteractionContext : IInfoBarInteractionContext
{
    private readonly Action _closeElement;
    private readonly Action _removeInteraction;
    public string InteractionText { get; }
    public LegacyInfoBarInteractionContext(string text, Action closeElement, Action removeInteraction)
    {
        InteractionText = text;
        _closeElement = closeElement;
        _removeInteraction = removeInteraction;
    }
    public void CloseElement() => _closeElement();
    public void RemoveInteraction() => _removeInteraction();
}

internal sealed class LegacyWpfCommands : IWpfCommands
{
    private readonly ExtensionHost _host;
    public Guid Guid { get; }
    public LegacyWpfCommands(ExtensionHost host, Guid guid) { _host = host; Guid = guid; }

    public void Add(ICommand command, ModifierKeys modifiers, Key key)
    {
        if (command is null) return;
        var (aKey, aMods) = MapGesture(modifiers, key);
        if (key == Key.None)
            return;
        _host.RegisterLegacyKeyBinding(aKey, aMods, () => command.CanExecute(null), () => command.Execute(null),
            "WpfCommand " + Guid.ToString("D") + " " + modifiers + "+" + key);
    }

    public void Add(RoutedCommand command, ICommand realCommand, ModifierKeys modifiers = ModifierKeys.None, Key key = Key.None)
    {
        if (command is null) return;
        command.Executed += (_, e) => { if (realCommand.CanExecute(e.Parameter)) realCommand.Execute(e.Parameter); };
        command.CanExecuteHandler += (_, e) => { e.CanExecute = realCommand.CanExecute(e.Parameter); };
        if (key != Key.None)
            Add(command, modifiers, key);
    }

    public void Add(RoutedCommand command, ExecutedRoutedEventHandler exec, CanExecuteRoutedEventHandler canExec,
        ModifierKeys modifiers1 = ModifierKeys.None, Key key1 = Key.None,
        ModifierKeys modifiers2 = ModifierKeys.None, Key key2 = Key.None,
        ModifierKeys modifiers3 = ModifierKeys.None, Key key3 = Key.None)
    {
        if (command is null) return;
        if (exec is not null) command.Executed += exec;
        if (canExec is not null) command.CanExecuteHandler += canExec;
        if (key1 != Key.None) Add(command, modifiers1, key1);
        if (key2 != Key.None) Add(command, modifiers2, key2);
        if (key3 != Key.None) Add(command, modifiers3, key3);
    }

    private static (Avalonia.Input.Key, Avalonia.Input.KeyModifiers) MapGesture(ModifierKeys modifiers, Key key)
    {
        var avMods = Avalonia.Input.KeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Alt)) avMods |= Avalonia.Input.KeyModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Control)) avMods |= Avalonia.Input.KeyModifiers.Control;
        if (modifiers.HasFlag(ModifierKeys.Shift)) avMods |= Avalonia.Input.KeyModifiers.Shift;
        var name = key == Key.Return ? "Enter" : key.ToString();
        var avKey = Enum.TryParse<Avalonia.Input.Key>(name, ignoreCase: true, out var parsed) ? parsed : Avalonia.Input.Key.None;
        return (avKey, avMods);
    }
}

internal sealed class LegacyWpfCommandService : IWpfCommandService
{
    private readonly ExtensionHost _host;
    private readonly Dictionary<Guid, LegacyWpfCommands> _commands = new();
    public LegacyWpfCommandService(ExtensionHost host) => _host = host;
    private readonly Dictionary<Guid, List<UIElement>> _elements = new();
    public void Add(Guid guid, UIElement elem)
    {
        if (elem is null) return;
        if (!_elements.TryGetValue(guid, out var list))
            _elements[guid] = list = new();
        if (!list.Contains(elem)) list.Add(elem);
    }
    public void Remove(Guid guid, UIElement elem)
    {
        if (elem is null) return;
        if (_elements.TryGetValue(guid, out var list))
            list.Remove(elem);
    }
    public IWpfCommands GetCommands(Guid guid)
    {
        if (!_commands.TryGetValue(guid, out var commands))
            _commands[guid] = commands = new LegacyWpfCommands(_host, guid);
        return commands;
    }
}

internal sealed class LegacyAppWindowService : IAppWindow
{
    private readonly ExtensionHost _host;
    private readonly LegacyWpfCommandService _commands;
    private readonly LegacyStatusBarService _statusBar;
    private readonly LegacyInfoBarService _infoBar;
    private readonly IAppCommandLineArgs _args;
    private readonly Window _window = new() { Title = "dnSpy Next" };
    private readonly List<string> _titleInfos = new();
    private readonly IWpfCommands _mainWindowCommands;
    public LegacyAppWindowService(ExtensionHost host, LegacyWpfCommandService commands, IAppCommandLineArgs args)
    {
        _host = host;
        _commands = commands;
        _args = args;
        _statusBar = new LegacyStatusBarService(host);
        _infoBar = new LegacyInfoBarService(host);
        _mainWindowCommands = commands.GetCommands(ControlConstants.GUID_MAINWINDOW);
        _host.MainWindowClosing += (_, e) => MainWindowClosing?.Invoke(this, e);
        _host.MainWindowClosed += (_, _) => MainWindowClosed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler<CancelEventArgs>? MainWindowClosing;
    public event EventHandler<EventArgs>? MainWindowClosed;
    public Window MainWindow => _window;
    public IWpfCommands MainWindowCommands => _mainWindowCommands;
    public IAppStatusBar StatusBar => _statusBar;
    public IAppInfoBar InfoBar => _infoBar;
    public bool AppLoaded => _host.IsAppLoaded;
    public string AssemblyInformationalVersion => ProductInfo.Version;
    public IAppCommandLineArgs CommandLineArgs => _args;
    public void AddTitleInfo(string info)
    {
        if (string.IsNullOrEmpty(info)) return;
        if (!_titleInfos.Contains(info)) _titleInfos.Add(info);
        UpdateTitle();
    }
    public void RemoveTitleInfo(string info)
    {
        _titleInfos.Remove(info);
        UpdateTitle();
    }
    public void RefreshToolBar() => _host.NotifyContributionsChanged();
    private void UpdateTitle() => _window.Title = _titleInfos.Count == 0 ? "dnSpy Next" : "dnSpy Next " + string.Join(" ", _titleInfos);
}

internal sealed class LegacyServiceLocator : IServiceLocator
{
    private readonly LegacyHostServices _services;
    public LegacyServiceLocator(LegacyHostServices services) => _services = services;
    public T Resolve<T>() where T : class => TryResolve<T>() ?? throw new InvalidOperationException(string.Format(Localization.T("Service not available: {0}"), typeof(T).FullName));
    public T? TryResolve<T>() where T : class => _services.TryGet(typeof(T), out var service) ? service as T : null;
}

internal sealed class LegacySettingsServiceFactory : ISettingsServiceFactory
{
    private readonly string _profileDirectory;
    public LegacySettingsServiceFactory(string profileDirectory) => _profileDirectory = profileDirectory;
    public ISettingsService2 Create() => new LegacySettingsService(_profileDirectory);
}

internal sealed class LegacyThemeService : IThemeService
{
    public ITheme Theme { get; } = new LegacyThemeAdapter();
}

internal sealed class LegacyThemeAdapter : ITheme
{
    private ThemePalette Palette => ThemeManager.Current;
    public Guid Guid => Guid.TryParse(Palette.ThemeGuid, out var guid) ? guid : Guid.Empty;
    public string Name => Palette.Name;
    public string MenuName => Palette.MenuName;
    public bool IsHighContrast => Palette.IsHighContrast;
    public bool IsDark => Palette.IsDark;
    public bool IsLight => !Palette.IsDark;
    public double Order => Palette.Order;
}


