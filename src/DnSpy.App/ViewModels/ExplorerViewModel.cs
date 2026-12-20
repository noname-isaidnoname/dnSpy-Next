using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>View model wrapper around a lazy <see cref="AssemblyTreeNode"/>.</summary>
public sealed class TreeNodeViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _isSelected;
    private bool _childrenLoaded;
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

    public AssemblyTreeNode Node { get; }
    public TreeNodeViewModel? Parent { get; }
    public ObservableCollection<TreeNodeViewModel> Children { get; } = new();
    public string DisplayName
    {
        get
        {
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

    private Color ColorForNode(ThemePalette palette)
    {
        if (Node.Category is AssemblyNodeCategory.Pe or AssemblyNodeCategory.PeHeader or AssemblyNodeCategory.PeField or
            AssemblyNodeCategory.TypeReferences or AssemblyNodeCategory.TypeReferenceScope or AssemblyNodeCategory.TypeReference or
            AssemblyNodeCategory.Module)
        {
            return Node.Category == AssemblyNodeCategory.PeField ? palette.TextSecondary : palette.SyntaxTypeName;
        }
        return Node.Kind switch
        {
            AssemblyNodeKind.Assembly => palette.SyntaxTypeName,
            AssemblyNodeKind.Namespace => palette.SyntaxNamespace,
            AssemblyNodeKind.Type => palette.SyntaxTypeName,
            AssemblyNodeKind.Method => palette.SyntaxMethodName,
            AssemblyNodeKind.Property or AssemblyNodeKind.Event => palette.SyntaxKeyword,
            AssemblyNodeKind.Field => palette.SyntaxLocal,
            AssemblyNodeKind.Reference when Node.Category is AssemblyNodeCategory.DerivedType or AssemblyNodeCategory.BaseType => palette.SyntaxTypeName,
            AssemblyNodeKind.Reference or AssemblyNodeKind.Resource => palette.TextPrimary,
            AssemblyNodeKind.Folder => palette.TextSecondary,
            _ => palette.TextPrimary,
        };
    }

    public string Detail => Node.Detail ?? Node.FullName ?? Node.Name;
    public string Name => Node.Name;
    public Bitmap? Icon { get; }
    public bool IsPlaceholder { get; private init; }
    public bool HasChildren => Node.HasChildren;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value))
                return;
            if (value)
                LoadChildren();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public void LoadChildren()
    {
        if (_childrenLoaded)
            return;
        _childrenLoaded = true;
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
        {
            var childVm = new TreeNodeViewModel(child, this);
            childVm.ApplyAppearance(_syntaxHighlight, ThemeManager.Current);
            Children.Add(childVm);
        }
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

    private static TreeNodeViewModel CreatePlaceholder() => new()
    {
        IsPlaceholder = true,
    };

    private TreeNodeViewModel()
    {
        Node = null!;
        Icon = null;
    }

    public override string ToString() => $"{DisplayName} ({Node.Key})";
}

/// <summary>The Assembly Explorer tree.</summary>
public sealed class ExplorerViewModel : ObservableObject
{
    private TreeNodeViewModel? _selectedNode;
    private bool _syntaxHighlight = true;

    public ExplorerViewModel()
    {
        ThemeManager.Changed += (_, _) => ApplyAppearance();
    }

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = new();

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
            if (node.IsExpanded && !node.IsPlaceholder)
                expanded.Add(node.Node.Key);
            if (!node.Node.HasChildren && !node.IsExpanded)
                return;
            if (node.Children.Count == 0)
                node.LoadChildren();
            foreach (var child in node.Children)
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
            if (SetProperty(ref _selectedNode, value))
                SelectionChanged?.Invoke(this, value);
        }
    }

    public event EventHandler<TreeNodeViewModel?>? SelectionChanged;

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
        if (index >= 0)
            Roots.RemoveAt(index);
        if (SelectedNode is not null && ReferenceEquals(SelectedNode.Node.Assembly, assembly))
            SelectedNode = null;
        var newRoot = new TreeNodeViewModel(assembly.Tree);
        newRoot.ExpandAndLoad();
        newRoot.ApplyAppearance(_syntaxHighlight, ThemeManager.Current);
        Roots.Insert(index >= 0 ? Math.Min(index, Roots.Count) : Roots.Count, newRoot);
        if (nodeToSelect is not null)
            return SelectNode(nodeToSelect);
        SelectedNode = newRoot;
        newRoot.IsSelected = true;
        return newRoot;
    }

    public void Clear()
    {
        Roots.Clear();
        SelectedNode = null;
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

    public void CollapseAll()
    {
        foreach (var root in Roots)
            Collapse(root);
        if (Roots.Count > 0)
            Roots[0].ExpandAndLoad();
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
        if (node.Children.Count == 0 && node.Node.HasChildren)
            node.LoadChildren();
        foreach (var child in node.Children)
        {
            if (child.IsPlaceholder)
                continue;
            child.LoadChildren();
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
