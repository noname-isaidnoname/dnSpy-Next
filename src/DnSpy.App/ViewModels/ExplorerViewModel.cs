using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>View model wrapper around a lazy <see cref="AssemblyTreeNode"/>.</summary>
public sealed class TreeNodeViewModel : ObservableObject
{
    private const int ChildBatchSize = 64;

    private bool _isExpanded;
    private bool _isSelected;
    private bool _childrenLoaded;
    private bool _loadingStarted;
    private bool _syntaxHighlight = true;
    private IBrush? _labelBrush;

    public TreeNodeViewModel(AssemblyTreeNode node, TreeNodeViewModel? parent = null)
    {
        Node = node;
        Parent = parent;
        _syntaxHighlight = parent?._syntaxHighlight ?? true;
        Icon = IconProvider.Get(IconProvider.NodeIconHint(node));
        _labelBrush = new ImmutableSolidColorBrush(_syntaxHighlight ? ColorForNode(ThemeManager.Current) : ThemeManager.Current.TextPrimary);
        if (node.HasChildren && node.Kind != AssemblyNodeKind.Assembly)
            Children.Add(CreatePlaceholder());
    }

    private TreeNodeViewModel(bool loading)
    {
        Node = null!;
        Icon = null;
        IsPlaceholder = true;
        IsLoadingPlaceholder = loading;
    }

    public AssemblyTreeNode Node { get; }
    public TreeNodeViewModel? Parent { get; }
    public ObservableCollection<TreeNodeViewModel> Children { get; } = new();
    public string DisplayName
    {
        get
        {
            if (IsLoadingPlaceholder)
                return "Loading…";
            if (Node.Token != 0 && Node.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or
                AssemblyNodeKind.Field or AssemblyNodeKind.Property or AssemblyNodeKind.Event or
                AssemblyNodeKind.Reference or AssemblyNodeKind.Resource)
                return $"{Node.DisplayName} @{Node.Token:X8}";
            return Node.DisplayName;
        }
    }

    /// <summary>Theme/kind-aware label brush (plain text when syntax highlight is disabled).</summary>
    public IBrush? LabelBrush
    {
        get => _labelBrush;
        private set => SetProperty(ref _labelBrush, value);
    }

    public Avalonia.Media.TextDecorationCollection? LabelDecorations
    {
        get
        {
            try
            {
                return ExtensionHost.GlobalNodeUnderline?.Invoke(Node) == true
                    ? Avalonia.Media.TextDecorations.Underline
                    : null;
            }
            catch { return null; }
        }
    }

    internal void ApplyAppearance(bool syntaxHighlight, ThemePalette palette)
    {
        _syntaxHighlight = syntaxHighlight;
        var color = !syntaxHighlight ? palette.TextPrimary : ColorForNode(palette);
        LabelBrush = new ImmutableSolidColorBrush(color);
        foreach (var child in Children)
        {
            if (!child.IsPlaceholder)
                child.ApplyAppearance(syntaxHighlight, palette);
        }
    }

    // Colors mirror baseline dnSpy's MetadataTextColorProvider + .dntheme palettes.
    private Color ColorForNode(ThemePalette palette)
    {
        try
        {
            var custom = ExtensionHost.GlobalNodeColorizer?.Invoke(Node);
            if (!string.IsNullOrWhiteSpace(custom) && Color.TryParse(custom, out var customColor))
                return customColor;
        }
        catch { }
        if (Node.Category == AssemblyNodeCategory.Module)
            return palette.SyntaxModule;
        if (Node.Category == AssemblyNodeCategory.PeField)
            return palette.TextSecondary;
        if (Node.Category is AssemblyNodeCategory.Pe or AssemblyNodeCategory.PeHeader or
            AssemblyNodeCategory.TypeReferences or AssemblyNodeCategory.TypeReferenceScope)
            return palette.SyntaxTypeName;
        if (Node.Category == AssemblyNodeCategory.TypeReference)
            return ColorForTypeObject(Node.MetadataObject, palette) ?? palette.SyntaxTypeName;
        return Node.Kind switch
        {
            AssemblyNodeKind.Assembly => Node.Assembly.IsExe ? palette.SyntaxAssemblyExe : palette.SyntaxAssembly,
            AssemblyNodeKind.Namespace => palette.SyntaxNamespace,
            AssemblyNodeKind.Type => ColorForTypeObject(Node.MetadataObject, palette) ?? palette.SyntaxTypeName,
            AssemblyNodeKind.Method => ColorForMethod(Node.MetadataObject as MethodDef, palette),
            AssemblyNodeKind.Property => ColorForProperty(Node.MetadataObject as PropertyDef, palette),
            AssemblyNodeKind.Event => ColorForEvent(Node.MetadataObject as EventDef, palette),
            AssemblyNodeKind.Field => ColorForField(Node.MetadataObject as FieldDef, palette),
            AssemblyNodeKind.Reference when Node.Category is AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.BaseType => ColorForTypeObject(Node.MetadataObject, palette) ?? palette.SyntaxTypeName,
            AssemblyNodeKind.Reference or AssemblyNodeKind.Resource => palette.TextPrimary,
            AssemblyNodeKind.Folder => palette.TextSecondary,
            _ => palette.TextPrimary,
        };
    }

    private static Color? ColorForTypeObject(object? metadata, ThemePalette palette)
    {
        var type = metadata switch
        {
            TypeDef td => td,
            ITypeDefOrRef tr => tr.ResolveTypeDef(),
            _ => null,
        };
        return type is null ? null : ColorForTypeDef(type, palette);
    }

    private static Color ColorForTypeDef(TypeDef type, ThemePalette palette)
    {
        if (type.IsInterface)
            return palette.SyntaxInterface;
        if (type.IsEnum)
            return palette.SyntaxEnum;
        if (type.IsValueType)
            return palette.SyntaxValueType;
        if (type.IsDelegate)
            return palette.SyntaxDelegate;
        if (type.IsSealed && type.IsAbstract && IsSystemObjectBase(type))
            return palette.SyntaxStaticType;
        if (type.IsSealed)
            return palette.SyntaxSealedType;
        return palette.SyntaxTypeName;
    }

    private static bool IsSystemObjectBase(TypeDef type)
    {
        try
        {
            var baseType = type.BaseType;
            return baseType is not null &&
                string.Equals(baseType.FullName, "System.Object", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static Color ColorForMethod(MethodDef? method, ThemePalette palette)
    {
        if (method is null)
            return palette.SyntaxMethodName;
        if (method.IsConstructor && method.DeclaringType is { } declaring)
            return ColorForTypeDef(declaring, palette);
        if (!method.IsStatic)
            return palette.SyntaxMethodName;
        return IsExtensionMethod(method) ? palette.SyntaxExtensionMethod : palette.SyntaxStaticMethod;
    }

    private static bool IsExtensionMethod(MethodDef method)
    {
        try
        {
            return method.CustomAttributes.Any(a =>
                string.Equals(a.TypeFullName, "System.Runtime.CompilerServices.ExtensionAttribute", StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    private static Color ColorForProperty(PropertyDef? property, ThemePalette palette)
    {
        var accessor = property?.GetMethod ?? property?.SetMethod;
        return accessor is { IsStatic: true } ? palette.SyntaxStaticProperty : palette.SyntaxInstanceProperty;
    }

    private static Color ColorForEvent(EventDef? evt, ThemePalette palette)
    {
        var accessor = evt?.AddMethod ?? evt?.RemoveMethod ?? evt?.InvokeMethod;
        return accessor is { IsStatic: true } ? palette.SyntaxStaticEvent : palette.SyntaxInstanceEvent;
    }

    private static Color ColorForField(FieldDef? field, ThemePalette palette)
    {
        if (field is null)
            return palette.SyntaxInstanceField;
        if (field.DeclaringType?.IsEnum == true)
            return palette.SyntaxEnumField;
        if (field.IsLiteral)
            return palette.SyntaxLiteralField;
        if (field.IsStatic)
            return palette.SyntaxStaticField;
        return palette.SyntaxInstanceField;
    }

    public string Detail => IsLoadingPlaceholder ? "Loading…" : Node.Detail ?? Node.FullName ?? Node.Name;
    public string Name => IsLoadingPlaceholder ? "Loading…" : Node.Name;
    public Bitmap? Icon { get; }
    public bool IsPlaceholder { get; private init; }
    public bool IsLoadingPlaceholder { get; private init; }
    public bool HasChildren => !IsPlaceholder && Node.HasChildren;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value))
                return;
            if (value)
                BeginLoadChildren();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Starts asynchronous loading for UI expansion (shows an indeterminate loading row).</summary>
    public void BeginExpand()
    {
        if (!_isExpanded)
        {
            _isExpanded = true;
            OnPropertyChanged(nameof(IsExpanded));
        }
        BeginLoadChildren();
    }

    private void BeginLoadChildren()
    {
        if (_childrenLoaded || _loadingStarted || !Node.HasChildren)
            return;
        _loadingStarted = true;
        Children.Clear();
        Children.Add(CreateLoading());
        _ = LoadChildrenAsyncCore();
    }

    private async Task LoadChildrenAsyncCore()
    {
        // Yield once so BeginLoadChildren returns with the loading row present even for fast nodes.
        await Task.Yield();
        IReadOnlyList<AssemblyTreeNode> nodes;
        try
        {
            nodes = await AssemblyTreeLoader.LoadChildrenAsync(Node.Assembly, Node);
        }
        catch
        {
            nodes = Array.Empty<AssemblyTreeNode>();
        }
        if (_childrenLoaded)
            return;
        _childrenLoaded = true;
        try
        {
            int added = 0;
            // Keep the loading row visible until every child has been materialized.
            foreach (var child in nodes)
            {
                var childVm = new TreeNodeViewModel(child, this);
                Children.Add(childVm);
                added++;
                if (added % ChildBatchSize == 0)
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
        }
        finally
        {
            for (int i = Children.Count - 1; i >= 0; i--)
            {
                if (Children[i].IsLoadingPlaceholder)
                    Children.RemoveAt(i);
            }
        }
    }

    public void LoadChildren()
    {
        if (_childrenLoaded)
            return;
        _childrenLoaded = true;
        _loadingStarted = true;
        Children.Clear();
        if (!Node.HasChildren)
            return;
        IReadOnlyList<AssemblyTreeNode> nodes;
        try
        {
            nodes = Node.GetChildren();
        }
        catch
        {
            return;
        }
        foreach (var child in nodes)
            Children.Add(new TreeNodeViewModel(child, this));
    }

    public void ExpandAndLoad()
    {
        _isExpanded = true;
        OnPropertyChanged(nameof(IsExpanded));
        LoadChildren();
    }

    public TreeNodeViewModel? FindChildByKey(string key)
    {
        if (!Node.HasChildren)
            return null;
        LoadChildren();
        foreach (var child in Children)
        {
            if (string.Equals(child.Node.Key, key, StringComparison.Ordinal))
                return child;
            var found = child.FindChildByKey(key);
            if (found is not null)
                return found;
        }
        return null;
    }

    private static TreeNodeViewModel CreatePlaceholder() => new(false);
    private static TreeNodeViewModel CreateLoading() => new(true);

    public override string ToString() => IsLoadingPlaceholder ? "Loading…" : $"{DisplayName} ({Node.Key})";
}

/// <summary>The Assembly Explorer tree.</summary>
public sealed class ExplorerViewModel : ObservableObject
{
    private TreeNodeViewModel? _selectedNode;
    private bool _syntaxHighlight = true;
    private bool _syncingSelectedNodes;

    public ExplorerViewModel()
    {
        ThemeManager.Changed += (_, _) => ApplyAppearance();
    }

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = new();
    /// <summary>Multi-selection snapshot for extended TreeView selection (contains SelectedNode as primary).</summary>
    public ObservableCollection<TreeNodeViewModel> SelectedNodes { get; } = new();

    public event EventHandler? SelectedNodesChanged;

    /// <summary>Applies the TreeView selection collection to SelectedNodes/SelectedNode without feedback loops.</summary>
    public void SetSelectedNodes(IEnumerable<TreeNodeViewModel?> nodes)
    {
        var list = nodes.Where(n => n is not null && !n.IsPlaceholder).Select(n => n!).Distinct().ToList();
        if (list.Count == 0 && SelectedNode is not null && !SelectedNode.IsPlaceholder)
            list.Add(SelectedNode);
        _syncingSelectedNodes = true;
        try
        {
            if (SelectedNodes.SequenceEqual(list))
                return;
            SelectedNodes.Clear();
            foreach (var node in list)
                SelectedNodes.Add(node);
            if (list.Count > 0)
            {
                var primary = list.Contains(SelectedNode!) ? SelectedNode! : list[0];
                _selectedNode = primary;
                SelectionChanged?.Invoke(this, primary);
            }
        }
        finally
        {
            _syncingSelectedNodes = false;
        }
        SelectedNodesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Non-placeholder selected nodes in tree order, falling back to SelectedNode.</summary>
    public IReadOnlyList<TreeNodeViewModel> GetSelectedNodes()
    {
        var list = SelectedNodes.Where(n => !n.IsPlaceholder).ToList();
        if (list.Count == 0 && SelectedNode is { IsPlaceholder: false } single)
            list.Add(single);
        return list;
    }

    public bool SyntaxHighlight
    {
        get => _syntaxHighlight;
        set
        {
            if (!SetProperty(ref _syntaxHighlight, value))
                return;
            ApplyAppearance();
        }
    }

    public void ApplyAppearance()
    {
        var palette = ThemeManager.Current;
        foreach (var root in Roots)
            root.ApplyAppearance(_syntaxHighlight, palette);
    }

    /// <summary>Captures expanded node keys and selected node information before a tree rebuild.</summary>
    public (HashSet<string> ExpandedKeys, string? SelectedKey, int SelectedToken, string? SelectedFullName, string? SelectedName) CaptureState()
    {
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        void Walk(TreeNodeViewModel node)
        {
            if (node.IsPlaceholder)
                return;
            if (node.IsExpanded)
                expanded.Add(node.Node.Key);
            if (!node.Node.HasChildren)
                return;
            // Only walk children that are already materialized; capture must not force lazy loads.
            foreach (var child in node.Children.ToArray())
                if (!child.IsPlaceholder)
                    Walk(child);
        }
        foreach (var root in Roots)
            Walk(root);
        var selected = SelectedNode;
        return (expanded, selected?.Node.Key, selected?.Node.Token ?? 0, selected?.Node.FullName, selected?.Node.Name);
    }

    /// <summary>Rebuilds tree view models from the workspace assemblies, preserving expansion and selection when possible.</summary>
    public void RefreshFromWorkspace(IReadOnlyList<LoadedAssembly> assemblies, bool preserveState = true)
    {
        var state = preserveState ? CaptureState() : default;
        Roots.Clear();
        foreach (var assembly in assemblies)
        {
            var root = new TreeNodeViewModel(assembly.Tree);
            Roots.Add(root);
            root.ApplyAppearance(_syntaxHighlight, ThemeManager.Current);
        }
        if (preserveState && state.ExpandedKeys is { Count: > 0 })
        {
            void Restore(TreeNodeViewModel node)
            {
                if (node.IsPlaceholder)
                    return;
                if (state.ExpandedKeys.Contains(node.Node.Key))
                    node.ExpandAndLoad();
                foreach (var child in node.Children)
                    if (!child.IsPlaceholder && (child.IsExpanded || state.ExpandedKeys.Contains(child.Node.Key)))
                        Restore(child);
            }
            foreach (var root in Roots)
                Restore(root);
        }
        else
        {
            foreach (var root in Roots)
                root.ExpandAndLoad();
        }
        if (preserveState)
        {
            TreeNodeViewModel? selected = null;
            if (state.SelectedToken != 0)
            {
                foreach (var root in Roots)
                {
                    foreach (var node in EnumerateNodes(root))
                    {
                        if (node.Node.Token == state.SelectedToken &&
                            (state.SelectedFullName is null || node.Node.FullName == state.SelectedFullName))
                        {
                            selected = node;
                            break;
                        }
                    }
                    if (selected is not null)
                        break;
                }
            }
            if (selected is null && state.SelectedFullName is not null)
            {
                foreach (var root in Roots)
                {
                    var found = root.FindChildByKey(state.SelectedKey ?? "");
                    if (found is not null)
                    {
                        selected = found;
                        break;
                    }
                }
            }
            if (selected is not null)
            {
                selected.IsSelected = true;
                SelectedNode = selected;
            }
        }
        ApplyAppearance();
    }

    private static IEnumerable<TreeNodeViewModel> EnumerateNodes(TreeNodeViewModel node)
    {
        if (node.IsPlaceholder)
            yield break;
        yield return node;
        if (!node.Node.HasChildren)
            yield break;
        if (node.Children.Count == 0 || node.Children.Any(c => c.IsPlaceholder))
            node.LoadChildren();
        foreach (var child in node.Children)
            if (!child.IsPlaceholder)
                foreach (var sub in EnumerateNodes(child))
                    yield return sub;
    }

    public TreeNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (!SetProperty(ref _selectedNode, value))
                return;
            if (!_syncingSelectedNodes)
            {
                _syncingSelectedNodes = true;
                try
                {
                    SelectedNodes.Clear();
                    if (value is { IsPlaceholder: false })
                        SelectedNodes.Add(value);
                }
                finally
                {
                    _syncingSelectedNodes = false;
                }
                SelectedNodesChanged?.Invoke(this, EventArgs.Empty);
            }
            SelectionChanged?.Invoke(this, value);
        }
    }

    public event EventHandler<TreeNodeViewModel?>? SelectionChanged;
    /// <summary>Additional selected nodes for multi-selection analyze actions (explorer multi-select).</summary>
    public ObservableCollection<TreeNodeViewModel> SelectedNodes { get; } = new();

    public void SetSelectedNodes(IEnumerable<TreeNodeViewModel> nodes)
    {
        SelectedNodes.Clear();
        foreach (var node in nodes)
            if (node is not null)
                SelectedNodes.Add(node);
    }

    public TreeNodeViewModel AddAssembly(LoadedAssembly assembly, bool expandRoot = true)
    {
        var root = new TreeNodeViewModel(assembly.Tree);
        if (expandRoot)
            root.ExpandAndLoad();
        Roots.Add(root);
        root.ApplyAppearance(_syntaxHighlight, ThemeManager.Current);
        return root;
    }

    public void RemoveAssembly(LoadedAssembly assembly)
    {
        var root = Roots.FirstOrDefault(r => r.Node.Assembly == assembly);
        if (root is not null)
        {
            if (SelectedNode == root || IsDescendantOf(SelectedNode, root))
                SelectedNode = null;
            Roots.Remove(root);
        }
    }

    /// <summary>
    /// Replaces the tree root for an assembly after its metadata/tree changed (for example after a
    /// rename) and re-selects the node, expanding the path to it.
    /// </summary>
    public TreeNodeViewModel? ReplaceAssembly(LoadedAssembly assembly, AssemblyTreeNode? nodeToSelect = null)
    {
        var index = -1;
        for (var i = 0; i < Roots.Count; i++)
        {
            if (ReferenceEquals(Roots[i].Node.Assembly, assembly))
            {
                index = i;
                break;
            }
        }
        var expandedKeys = new HashSet<string>(StringComparer.Ordinal);
        if (index >= 0)
        {
            void Walk(TreeNodeViewModel node)
            {
                if (node.IsPlaceholder)
                    return;
                if (node.IsExpanded)
                    expandedKeys.Add(node.Node.Key);
                if (!node.Node.HasChildren)
                    return;
                foreach (var child in node.Children)
                    if (!child.IsPlaceholder)
                        Walk(child);
            }
            Walk(Roots[index]);
            Roots.RemoveAt(index);
        }
        if (SelectedNode is not null && ReferenceEquals(SelectedNode.Node.Assembly, assembly))
            SelectedNode = null;
        var newRoot = new TreeNodeViewModel(assembly.Tree);
        newRoot.ExpandAndLoad();
        newRoot.ApplyAppearance(_syntaxHighlight, ThemeManager.Current);
        Roots.Insert(index >= 0 ? Math.Min(index, Roots.Count) : Roots.Count, newRoot);
        if (expandedKeys.Count > 0)
        {
            void Restore(TreeNodeViewModel node)
            {
                if (node.IsPlaceholder || !node.Node.HasChildren)
                    return;
                if (!expandedKeys.Contains(node.Node.Key))
                    return;
                if (!node.IsExpanded || node.Children.Count == 0)
                    node.ExpandAndLoad();
                foreach (var child in node.Children)
                    if (!child.IsPlaceholder)
                        Restore(child);
            }
            foreach (var child in newRoot.Children)
                if (!child.IsPlaceholder)
                    Restore(child);
        }
        if (nodeToSelect is not null)
        {
            var selected = SelectNode(nodeToSelect);
            // SelectNode expands the path to the new node; ensure previously expanded branches are restored.
            foreach (var child in newRoot.Children)
                if (!child.IsPlaceholder && expandedKeys.Contains(child.Node.Key))
                    RestoreExpanded(child, expandedKeys);
            return selected;
        }
        SelectedNode = newRoot;
        newRoot.IsSelected = true;
        return newRoot;

        static void RestoreExpanded(TreeNodeViewModel node, HashSet<string> keys)
        {
            if (node.IsPlaceholder || !node.Node.HasChildren || !keys.Contains(node.Node.Key))
                return;
            if (!node.IsExpanded || node.Children.Count == 0)
                node.ExpandAndLoad();
            foreach (var child in node.Children)
                if (!child.IsPlaceholder)
                    RestoreExpanded(child, keys);
        }
    }

    public void Clear()
    {
        Roots.Clear();
        SelectedNode = null;
    }

    public TreeNodeViewModel? SelectNodeIfLoaded(AssemblyTreeNode node)
    {
        var root = Roots.FirstOrDefault(r => r.Node.Assembly == node.Assembly);
        if (root is null)
            return null;
        var chain = new Stack<AssemblyTreeNode>();
        for (var current = node; current is not null; current = current.Parent)
            chain.Push(current);
        var vm = root;
        if (chain.Count > 0 && chain.Peek().Kind == AssemblyNodeKind.Assembly)
            chain.Pop();
        while (chain.Count > 0)
        {
            var next = chain.Pop();
            var child = vm.Children.FirstOrDefault(c => !c.IsPlaceholder && c.Node.Key == next.Key);
            if (child is null)
                return null;
            vm = child;
        }
        vm.IsSelected = true;
        SelectedNode = vm;
        return vm;
    }

    public TreeNodeViewModel? SelectNode(AssemblyTreeNode node)
    {
        var root = Roots.FirstOrDefault(r => r.Node.Assembly == node.Assembly);
        if (root is null)
            return null;

        // Build the chain from the root down to the requested node.
        var chain = new Stack<AssemblyTreeNode>();
        for (var current = node; current is not null; current = current.Parent)
            chain.Push(current);

        var vm = root;
        if (chain.Count > 0 && chain.Peek().Kind == AssemblyNodeKind.Assembly)
            chain.Pop();

        while (chain.Count > 0)
        {
            var next = chain.Pop();
            var child = vm.Children.FirstOrDefault(c => !c.IsPlaceholder && c.Node.Key == next.Key);
            if (child is null)
                break;
            if (chain.Count > 0 || next != node)
                child.ExpandAndLoad();
            vm = child;
        }

        vm.IsSelected = true;
        SelectedNode = vm;
        return vm;
    }

    public void CollapseUnused()
    {
        var keep = new HashSet<TreeNodeViewModel>();
        for (var current = SelectedNode; current is not null; current = current.Parent)
            keep.Add(current);
        foreach (var root in Roots)
            CollapseUnusedCore(root, keep);
    }

    private static void CollapseUnusedCore(TreeNodeViewModel node, HashSet<TreeNodeViewModel> keep)
    {
        if (node.IsPlaceholder)
            return;
        bool keepExpanded = keep.Contains(node);
        foreach (var child in node.Children.ToList())
        {
            if (child.IsPlaceholder)
                continue;
            CollapseUnusedCore(child, keep);
        }
        if (!keepExpanded && node.IsExpanded)
            node.IsExpanded = false;
    }

    public void CollapseAll()
    {
        foreach (var root in Roots)
            Collapse(root);
    }

    public void ExpandAll()
    {
        foreach (var root in Roots)
            Expand(root);
    }

    private static void Collapse(TreeNodeViewModel node)
    {
        if (node.IsPlaceholder)
            return;
        // Walk only already-materialized children; collapsing must never materialize lazy nodes.
        foreach (var child in node.Children.ToList())
        {
            if (child.IsPlaceholder)
                continue;
            Collapse(child);
            child.IsExpanded = false;
        }
        node.IsExpanded = false;
    }

    private static void Expand(TreeNodeViewModel node)
    {
        if (!node.Node.HasChildren)
            return;
        node.ExpandAndLoad();
        foreach (var child in node.Children)
            Expand(child);
    }

    private static bool IsDescendantOf(TreeNodeViewModel? node, TreeNodeViewModel ancestor)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }
        return false;
    }
}
