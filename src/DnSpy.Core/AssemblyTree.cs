using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Member group order in the Assembly Explorer (values match baseline dnSpy MemberKind).</summary>
public enum TreeMemberKind
{
    NestedTypes = 0,
    Fields = 1,
    Events = 2,
    Properties = 3,
    Methods = 4,
}

/// <summary>Extra role for tree nodes that reuse the public <see cref="AssemblyNodeKind"/> values.</summary>
public enum AssemblyNodeCategory
{
    None,
    Module,
    Pe,
    PeHeader,
    PeField,
    TypeReferences,
    TypeReferenceScope,
    TypeReference,
    BaseTypesFolder,
    BaseType,
    DerivedTypesFolder,
    DerivedType,
    Accessor,
    Message,
}

/// <summary>Options controlling Assembly Explorer hierarchy/labels/visibility.</summary>
public sealed class AssemblyTreeOptions
{
    public bool ShowAssemblyVersion { get; set; } = true;
    public bool ShowAssemblyPublicKeyToken { get; set; }
    public bool ShowCompilerGeneratedMembers { get; set; }
    public bool IsIL { get; set; }
    public TreeMemberKind[] MemberOrder { get; set; } =
    [
        TreeMemberKind.Methods,
        TreeMemberKind.Properties,
        TreeMemberKind.Events,
        TreeMemberKind.Fields,
        TreeMemberKind.NestedTypes,
    ];

    /// <summary>Returns the currently loaded assemblies (used by lazy Derived Types folders).</summary>
    public Func<IReadOnlyList<LoadedAssembly>>? GetLoadedAssemblies { get; set; }

    public AssemblyTreeOptions Clone() => new()
    {
        ShowAssemblyVersion = ShowAssemblyVersion,
        ShowAssemblyPublicKeyToken = ShowAssemblyPublicKeyToken,
        ShowCompilerGeneratedMembers = ShowCompilerGeneratedMembers,
        IsIL = IsIL,
        MemberOrder = MemberOrder.ToArray(),
        GetLoadedAssemblies = GetLoadedAssemblies,
    };

    public bool HideCompilerGenerated => !IsIL && !ShowCompilerGeneratedMembers;
}

/// <summary>Process-wide default options used by <see cref="AssemblyTreeBuilder.Build(LoadedAssembly)"/>.</summary>
public static class AssemblyTreeSettings
{
    public static AssemblyTreeOptions Current { get; set; } = new();

    public static void Reset() => Current = new();
}


/// <summary>Runs lazy tree child factories off the UI thread, serialized for dnlib metadata safety.</summary>
public static class AssemblyTreeLoader
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static Task<IReadOnlyList<AssemblyTreeNode>> LoadChildrenAsync(
        LoadedAssembly assembly, AssemblyTreeNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(node);
        return Task.Run(async () =>
        {
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return node.GetChildren();
            }
            finally
            {
                Gate.Release();
            }
        }, cancellationToken);
    }
}

/// <summary>Token lookup helpers that also see explorer members hidden by the current view.</summary>
public static class AssemblyTreeLookup
{
    /// <summary>Finds a node for <paramref name="token"/>, including compiler-generated members hidden in C# view.</summary>
    public static AssemblyTreeNode? FindNodeByToken(LoadedAssembly assembly, int token) =>
        assembly.FindNodeByTokenIncludingHidden(token);
}

/// <summary>A lazy node in the assembly explorer tree.</summary>
public sealed class AssemblyTreeNode
{
    private readonly Func<IReadOnlyList<AssemblyTreeNode>>? _childrenFactory;
    private readonly object _childrenLock = new();
    private IReadOnlyList<AssemblyTreeNode>? _children;

    internal AssemblyTreeNode(
        AssemblyNodeKind kind,
        string name,
        string displayName,
        LoadedAssembly assembly,
        AssemblyTreeNode? parent = null,
        int token = 0,
        string? fullName = null,
        string? detail = null,
        string? iconHint = null,
        object? metadataObject = null,
        Func<IReadOnlyList<AssemblyTreeNode>>? childrenFactory = null,
        bool hasChildren = false,
        AssemblyNodeCategory category = AssemblyNodeCategory.None,
        ModuleDef? module = null)
    {
        Kind = kind;
        Category = category;
        Name = name;
        DisplayName = displayName;
        Assembly = assembly;
        Module = module ?? metadataObject switch
        {
            ModuleDef m => m,
            TypeDef t => t.Module,
            IMemberDef m => m.Module,
            _ => null,
        };
        Parent = parent;
        Token = token;
        FullName = fullName;
        Detail = detail;
        IconHint = iconHint ?? kind.ToString();
        MetadataObject = metadataObject;
        _childrenFactory = childrenFactory;
        HasChildren = hasChildren || childrenFactory is not null;
    }

    public AssemblyNodeKind Kind { get; }
    public AssemblyNodeCategory Category { get; }
    public string Name { get; }
    public string DisplayName { get; }
    public LoadedAssembly Assembly { get; }
    /// <summary>The module that owns this node, when known (manifest module or additional netmodule).</summary>
    public ModuleDef? Module { get; }
    public AssemblyTreeNode? Parent { get; internal set; }
    public int Token { get; }
    public string? FullName { get; }
    public string? Detail { get; }
    public string? IconHint { get; }
    public object? MetadataObject { get; }
    public bool HasChildren { get; }
    public int Depth { get; internal set; }

    public string Key => Token != 0 ? $"{Kind}:{Token:X8}" : $"{Kind}:{Category}:{FullName ?? Name}";

    public IReadOnlyList<AssemblyTreeNode> GetChildren()
    {
        if (_children is not null)
            return _children;
        lock (_childrenLock)
        {
            if (_children is not null)
                return _children;
            var children = _childrenFactory?.Invoke() ?? Array.Empty<AssemblyTreeNode>();
            foreach (var child in children)
                child.Parent ??= this;
            _children = children;
            return _children;
        }
    }

    public IEnumerable<AssemblyTreeNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in GetChildren())
        {
            foreach (var descendant in child.DescendantsAndSelf())
                yield return descendant;
        }
    }

    public string Breadcrumb
    {
        get
        {
            if (Kind == AssemblyNodeKind.Assembly)
                return Name;
            var parts = new Stack<string>();
            for (var node = this; node is not null && node.Kind != AssemblyNodeKind.Assembly; node = node.Parent)
                parts.Push(node.Kind == AssemblyNodeKind.Namespace ? (node.FullName is { Length: > 0 } ns ? ns : "{ }") : node.Name);
            return string.Join(" › ", parts);
        }
    }

    /// <summary>Creates a node contributed by an extension provider.</summary>
    public static AssemblyTreeNode CreateExtensionNode(
        string name,
        string displayName,
        LoadedAssembly assembly,
        string? iconHint,
        object? metadataObject,
        Func<IReadOnlyList<AssemblyTreeNode>>? childrenFactory,
        bool hasChildren)
    {
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            name,
            displayName,
            assembly,
            parent: null,
            fullName: "extension:" + name,
            detail: displayName,
            iconHint: iconHint ?? "Folder",
            metadataObject: metadataObject,
            childrenFactory: childrenFactory,
            hasChildren: hasChildren);
    }

    public override string ToString() => DisplayName;
}

internal static class AssemblyTreeBuilder
{
    public static AssemblyTreeNode Build(LoadedAssembly assembly) => Build(assembly, AssemblyTreeSettings.Current);

    public static AssemblyTreeNode Build(LoadedAssembly assembly, AssemblyTreeOptions options)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        options ??= new AssemblyTreeOptions();
        var module = assembly.Module;
        var display = FormatAssemblyDisplayName(assembly, options);
        var detail = assembly.FullAssemblyName;
        var root = new AssemblyTreeNode(
            AssemblyNodeKind.Assembly,
            assembly.Name,
            display,
            assembly,
            token: 0,
            fullName: assembly.Name,
            detail: string.IsNullOrWhiteSpace(detail) ? assembly.Path : $"{detail}\n{assembly.Path}",
            iconHint: assembly.IsExe ? "AssemblyExe" : "Assembly",
            metadataObject: module,
            childrenFactory: () => BuildAssemblyChildren(assembly, options),
            hasChildren: true);
        root.Depth = 0;
        return root;
    }

    /// <summary>
    /// Resolves a metadata token to its explorer node by walking only the path from the module
    /// through its namespace/declaring type, materializing just the child lists on that path.
    /// Never enumerates the complete lazy tree.
    /// </summary>
    internal static AssemblyTreeNode? FindNodeByToken(AssemblyTreeNode root, LoadedAssembly assembly, int token, ModuleDef? module = null)
    {
        if (token == 0)
            return null;
        var owning = module is not null ? module : assembly.FindModuleForToken(token);
        var metadata = owning is not null ? LoadedAssembly.ResolveToken(owning, token) : assembly.ResolveToken(token);
        switch (metadata)
        {
            case TypeDef type:
                return FindTypeNode(root, assembly, type);
            case IMemberDef member:
            {
                TypeDef? declaring = null;
                try { declaring = member.DeclaringType; } catch { }
                if (declaring is null)
                    return null;
                var typeNode = FindTypeNode(root, assembly, declaring);
                return typeNode is null ? null : FindMemberInTypeNode(typeNode, token);
            }
            case Resource resource:
                return FindInFolder(root, AssemblyNodeCategory.Module, "Resources", AssemblyNodeCategory.None, token, owning);
            case AssemblyRef:
                return FindInFolder(root, AssemblyNodeCategory.Module, "References", AssemblyNodeCategory.None, token, owning);
            case ModuleRef:
                return FindInFolder(root, AssemblyNodeCategory.Module, "References", AssemblyNodeCategory.None, token, owning);
        }
        return null;
    }

    private static AssemblyTreeNode? FindTypeNode(AssemblyTreeNode root, LoadedAssembly assembly, TypeDef type)
    {
        var moduleNode = root.GetChildren().FirstOrDefault(c => c.Category == AssemblyNodeCategory.Module && ReferenceEquals(c.MetadataObject, type.Module))
            ?? root.GetChildren().FirstOrDefault(c => c.Category == AssemblyNodeCategory.Module);
        if (moduleNode is null)
            return null;
        var declaring = type.DeclaringType;
        if (declaring is not null)
        {
            var parentTypeNode = FindTypeNode(root, assembly, declaring);
            if (parentTypeNode is null)
                return null;
            return FindTokenInChildren(parentTypeNode, unchecked((int)type.MDToken.Raw));
        }
        string ns = type.Namespace?.String ?? "";
        var namespaceNode = moduleNode.GetChildren().FirstOrDefault(c =>
            c.Kind == AssemblyNodeKind.Namespace && string.Equals(c.FullName ?? "", ns, StringComparison.Ordinal));
        if (namespaceNode is null)
            return null;
        return FindTokenInChildren(namespaceNode, unchecked((int)type.MDToken.Raw));
    }

    private static AssemblyTreeNode? FindTokenInChildren(AssemblyTreeNode parent, int token)
    {
        foreach (var child in parent.GetChildren())
        {
            if (child.Token == token && child.Kind != AssemblyNodeKind.Namespace)
                return child;
        }
        return null;
    }

    private static AssemblyTreeNode? FindMemberInTypeNode(AssemblyTreeNode typeNode, int token)
    {
        foreach (var child in typeNode.GetChildren())
        {
            if (child.Token == token && child.Kind != AssemblyNodeKind.Namespace)
                return child;
            if (child.Kind is AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            {
                foreach (var accessor in child.GetChildren())
                {
                    if (accessor.Token == token)
                        return accessor;
                }
            }
        }
        return null;
    }

    private static AssemblyTreeNode? FindInFolder(AssemblyTreeNode root, AssemblyNodeCategory moduleCategory, string folderName, AssemblyNodeCategory childCategory, int token, ModuleDef? module = null)
    {
        var moduleChildren = root.GetChildren();
        var moduleNode = (module is not null
            ? moduleChildren.FirstOrDefault(c => c.Category == moduleCategory && ReferenceEquals(c.MetadataObject, module))
            : null) ?? moduleChildren.FirstOrDefault(c => c.Category == moduleCategory);
        if (moduleNode is null)
            return null;
        var folder = moduleNode.GetChildren().FirstOrDefault(c =>
            c.Kind == AssemblyNodeKind.Folder && string.Equals(c.Name, folderName, StringComparison.Ordinal));
        if (folder is null)
            return null;
        foreach (var child in folder.GetChildren())
        {
            if (child.Token == token && (childCategory == AssemblyNodeCategory.None || child.Category == childCategory))
                return child;
        }
        return null;
    }

    public static string FormatAssemblyDisplayName(LoadedAssembly assembly, AssemblyTreeOptions options)
    {
        var name = assembly.Name;
        var parts = new List<string>();
        if (options.ShowAssemblyVersion)
        {
            var version = assembly.Version;
            if (!string.IsNullOrWhiteSpace(version) && version != "0.0.0.0")
                parts.Add(version);
            else if (options.ShowAssemblyVersion)
                parts.Add(version ?? "0.0.0.0");
        }
        if (options.ShowAssemblyPublicKeyToken)
        {
            string? token = null;
            try { token = assembly.Assembly?.PublicKeyToken?.ToString(); } catch { }
            if (!string.IsNullOrWhiteSpace(token) && !string.Equals(token, "null", StringComparison.OrdinalIgnoreCase))
                parts.Add(token!);
        }
        return parts.Count == 0 ? name : $"{name} ({string.Join(", ", parts)})";
    }

    private static IReadOnlyList<AssemblyTreeNode> BuildAssemblyChildren(LoadedAssembly assembly, AssemblyTreeOptions options)
    {
        var nodes = new List<AssemblyTreeNode>();
        for (var i = 0; i < assembly.Modules.Count; i++)
        {
            var module = assembly.Modules[i];
            var moduleDisplay = string.IsNullOrWhiteSpace(module.Name?.String)
                ? (i == 0 ? assembly.FileName : Path.GetFileName(assembly.GetModulePath(module)))
                : module.Name!.String;
            var moduleNode = new AssemblyTreeNode(
                AssemblyNodeKind.Folder,
                moduleDisplay,
                moduleDisplay,
                assembly,
                fullName: $"module:{moduleDisplay}",
                detail: BuildModuleDetail(assembly, module),
                iconHint: assembly.IsExe && ReferenceEquals(module, assembly.Module) ? "AssemblyExe" : "ModuleFile",
                metadataObject: module,
                childrenFactory: () => BuildModuleChildren(assembly, options, module),
                hasChildren: true,
                category: AssemblyNodeCategory.Module);
            nodes.Add(moduleNode);
        }
        nodes.AddRange(AssemblyTreeExtensionPoints.GetExtraChildren(assembly, null, null));
        return nodes;
    }

    private static string BuildModuleDetail(LoadedAssembly assembly, ModuleDef module)
    {
        try
        {
            var fileName = Path.GetFileName(assembly.GetModulePath(module));
            var runtime = (module as ModuleDefMD)?.Metadata?.VersionString ?? module.RuntimeVersion;
            var arch = module.Machine.ToString();
            return $"{fileName}\n{assembly.FullAssemblyName}\nRuntime: {runtime}\nArchitecture: {arch}";
        }
        catch
        {
            return assembly.FileName;
        }
    }

    private static IReadOnlyList<AssemblyTreeNode> BuildModuleChildren(LoadedAssembly assembly, AssemblyTreeOptions options, ModuleDef? moduleOverride = null)
    {
        var module = moduleOverride ?? assembly.Module;
        var result = new List<AssemblyTreeNode>
        {
            PeTreeBuilder.BuildPeNode(assembly, module),
        };

        // Type References (TypeRefs + exported types grouped by scope assembly/module).
        var typeReferences = BuildTypeReferencesFolder(assembly, module);
        result.Add(typeReferences);

        // References (assembly refs + module refs).
        result.Add(BuildReferencesFolder(assembly, module));

        // Resources (module resources for the assembly).
        if (module.Resources.Count > 0)
            result.Add(BuildResourcesFolder(assembly, module));

        // Namespaces -> types.
        var topLevelTypes = module.Types
            .Where(t => !t.IsGlobalModuleType || ShouldIncludeGlobalModuleType(t, options))
            .ToList();
        var byNamespace = topLevelTypes
            .GroupBy(t => t.Namespace?.String ?? "", StringComparer.Ordinal)
            .OrderBy(g => g.Key.Length == 0 ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Key: g.Key, Types: (IEnumerable<TypeDef>)g))
            .ToList();

        // Baseline shows a "{ }" node for the empty/global namespace even when it only contains the
        // hidden <Module> type; keep it visible so the tree structure matches.
        bool hasEmptyNamespace = byNamespace.Any(g => g.Key.Length == 0) || module.Types.Any(t => string.IsNullOrEmpty(t.Namespace?.String));
        if (hasEmptyNamespace && !byNamespace.Any(g => g.Key.Length == 0))
            byNamespace.Insert(0, ("", Array.Empty<TypeDef>()));

        foreach (var group in byNamespace)
        {
            var ns = group.Key;
            var display = ns.Length == 0 ? "{ }" : ns;
            var types = group.Types
                .Where(t => !ShouldHideType(t, options))
                .OrderBy(t => DisplayFormatter.FormatTypeDefName(t), StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.FullName, StringComparer.Ordinal)
                .ToList();
            result.Add(new AssemblyTreeNode(
                AssemblyNodeKind.Namespace,
                display,
                display,
                assembly,
                fullName: ns,
                detail: ns.Length == 0 ? "Global namespace" : $"namespace {ns}",
                iconHint: "Namespace",
                childrenFactory: types.Count == 0 ? null : () => types.Select(t => BuildTypeNode(t, assembly, null, options)).ToList(),
                hasChildren: types.Count > 0,
                module: module));
        }

        result.AddRange(AssemblyTreeExtensionPoints.GetExtraChildren(assembly, null, module));
        return result;
    }

    private static bool ShouldIncludeGlobalModuleType(TypeDef type, AssemblyTreeOptions options)
    {
        if (!type.IsGlobalModuleType)
            return true;
        return !options.HideCompilerGenerated;
    }

    private static AssemblyTreeNode BuildResourcesFolder(LoadedAssembly assembly, ModuleDef? module = null)
    {
        module ??= assembly.Module;
        var resources = module.Resources.OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase).ToList();
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "Resources",
            "Resources",
            assembly,
            fullName: "Resources",
            detail: "Embedded and linked resources",
            iconHint: "Folder",
            childrenFactory: () => resources.Select(r => BuildResourceNode(assembly, r, module)).ToList(),
            hasChildren: resources.Count > 0,
            module: module);
    }

    private static AssemblyTreeNode BuildResourceNode(LoadedAssembly assembly, Resource r, ModuleDef? module = null)
    {
        module ??= assembly.Module;
        var resourceName = r.Name?.String ?? "?";
        Func<IReadOnlyList<AssemblyTreeNode>>? childrenFactory = null;
        var hasChildren = false;
        if (r is EmbeddedResource embedded)
        {
            try
            {
                var bytes = embedded.CreateReader().ToArray();
                if (ResourceElementCodec.IsResourcesContainer(bytes))
                {
                    childrenFactory = () =>
                    {
                        var read = ResourceElementCodec.Read(module, bytes, resourceName);
                        if (!read.Success)
                            return Array.Empty<AssemblyTreeNode>();
                        return read.Elements.Select(e => new AssemblyTreeNode(
                            AssemblyNodeKind.Resource,
                            e.Name ?? "?",
                            e.Name ?? "?",
                            assembly,
                            fullName: $"{resourceName}/{e.Name}",
                            detail: $"Resource element ({e.Type})",
                            iconHint: "Resource",
                            metadataObject: new ResourceElementRef(resourceName, e.Name ?? "", e),
                            token: 0,
                            module: module)).ToList();
                    };
                    hasChildren = true;
                }
            }
            catch
            {
                // Malformed resource: keep the resource node without element children.
            }
        }
        return new AssemblyTreeNode(
            AssemblyNodeKind.Resource,
            resourceName,
            resourceName,
            assembly,
            fullName: resourceName,
            detail: $"Resource ({r.ResourceType})",
            iconHint: "Resource",
            metadataObject: r,
            token: (int)r.MDToken.Raw,
            childrenFactory: childrenFactory,
            hasChildren: hasChildren,
            module: module);
    }

    private static AssemblyTreeNode BuildReferencesFolder(LoadedAssembly assembly, ModuleDef? module = null)
    {
        module ??= assembly.Module;
        var references = module.GetAssemblyRefs()
            .OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var moduleRefs = module.GetModuleRefs()
            .OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "References",
            "References",
            assembly,
            fullName: "References",
            detail: "Referenced assemblies and modules",
            iconHint: "Reference",
            childrenFactory: () =>
            {
                var list = new List<AssemblyTreeNode>();
                foreach (var r in references)
                    list.Add(BuildReferenceNode(r, assembly, module));
                foreach (var mr in moduleRefs)
                {
                    var name = mr.Name?.String ?? "?";
                    list.Add(new AssemblyTreeNode(
                        AssemblyNodeKind.Reference,
                        name,
                        name,
                        assembly,
                        token: (int)mr.MDToken.Raw,
                        fullName: name,
                        detail: $"module reference {name}",
                        iconHint: "Reference",
                        metadataObject: mr,
                        module: module));
                }
                return list;
            },
            hasChildren: references.Count + moduleRefs.Count > 0,
            module: module);
    }

    private static AssemblyTreeNode BuildReferenceNode(AssemblyRef reference, LoadedAssembly assembly, ModuleDef? module = null)
    {
        var name = reference.Name?.String ?? "?";
        var version = reference.Version?.ToString() ?? "0.0.0.0";
        var culture = reference.Culture?.String;
        var tokenText = reference.PublicKeyOrToken?.ToString() ?? "null";
        var fullName = $"{name}, Version={version}, Culture={(string.IsNullOrEmpty(culture) ? "neutral" : culture)}, PublicKeyToken={tokenText}";
        return new AssemblyTreeNode(
            AssemblyNodeKind.Reference,
            name,
            $"{name} ({version})",
            assembly,
            token: (int)reference.MDToken.Raw,
            fullName: fullName,
            detail: fullName,
            iconHint: "Reference",
            metadataObject: reference,
            module: module);
    }

    private static AssemblyTreeNode BuildTypeReferencesFolder(LoadedAssembly assembly, ModuleDef? module = null)
    {
        module ??= assembly.Module;
        var scopes = new List<(string ScopeName, List<(string FullName, IMDTokenProvider? TokenProvider, object Obj)> Items)>();
        var byScope = new Dictionary<string, List<(string FullName, IMDTokenProvider? TokenProvider, object Obj)>>(StringComparer.OrdinalIgnoreCase);

        void AddTypeRef(string fullName, IMDTokenProvider? tokenProvider, object obj, string? scopeName)
        {
            if (string.IsNullOrWhiteSpace(fullName))
                return;
            var scope = string.IsNullOrWhiteSpace(scopeName) ? assembly.ModuleName : scopeName!;
            if (!byScope.TryGetValue(scope, out var list))
                byScope[scope] = list = new List<(string, IMDTokenProvider?, object)>();
            if (list.Any(x => string.Equals(x.FullName, fullName, StringComparison.Ordinal)))
                return;
            list.Add((fullName, tokenProvider, obj));
        }

        try
        {
            foreach (var typeRef in module.GetTypeRefs())
            {
                var scopeName = typeRef.Scope switch
                {
                    AssemblyRef ar => ar.Name?.String,
                    ModuleRef mr => mr.Name?.String,
                    ModuleDef md => md.Name?.String,
                    _ => null,
                };
                AddTypeRef((typeRef.FullName ?? typeRef.Name?.String ?? "?").Replace('/', '.'), typeRef, typeRef, scopeName);
            }
        }
        catch
        {
            // best effort
        }
        try
        {
            var exported = module.ExportedTypes;
            if (exported is not null)
            {
                foreach (var exportedType in exported)
                {
                    var fullName = exportedType.FullName?.Replace('/', '.') ?? (exportedType.Name?.String ?? "?");
                    var scope = exportedType.Implementation switch
                    {
                        AssemblyRef ar => ar.Name?.String,
                        ModuleRef mr => mr.Name?.String,
                        _ => assembly.ModuleName,
                    };
                    AddTypeRef(fullName, exportedType, exportedType, scope);
                }
            }
        }
        catch
        {
            // best effort
        }

        foreach (var kv in byScope.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var scopeName = kv.Key;
            var items = kv.Value.OrderBy(i => i.FullName, StringComparer.OrdinalIgnoreCase).ToList();
            scopes.Add((scopeName, items));
        }

        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "Type References",
            "Type References",
            assembly,
            fullName: "Type References",
            detail: "Referenced/exported types grouped by assembly",
            iconHint: "Reference",
            category: AssemblyNodeCategory.TypeReferences,
            module: module,
            childrenFactory: () => scopes.Select(scope =>
            {
                var scopeName = scope.ScopeName;
                var items = scope.Items;
                return new AssemblyTreeNode(
                    AssemblyNodeKind.Folder,
                    scopeName,
                    scopeName,
                    assembly,
                    fullName: $"TypeReferences:{scopeName}",
                    detail: $"Type references from {scopeName}",
                    iconHint: "Folder",
                    category: AssemblyNodeCategory.TypeReferenceScope,
                    module: module,
                    childrenFactory: () => items.Select(item => new AssemblyTreeNode(
                        AssemblyNodeKind.Reference,
                        item.FullName,
                        item.FullName,
                        assembly,
                        token: item.TokenProvider is { } provider ? (int)provider.MDToken.Raw : 0,
                        fullName: item.Obj is ExportedType exported ? (exported.FullName?.Replace('/', '.') ?? item.FullName) : item.FullName,
                        detail: $"type reference {item.FullName} ({scopeName})",
                        iconHint: "ClassPublic",
                        metadataObject: item.Obj,
                        category: AssemblyNodeCategory.TypeReference,
                        module: module)).ToList(),
                    hasChildren: items.Count > 0);
            }).ToList(),
            hasChildren: scopes.Count > 0);
    }

    private static AssemblyTreeNode BuildTypeNode(TypeDef type, LoadedAssembly assembly, AssemblyTreeNode? parent, AssemblyTreeOptions options)
    {
        var display = DisplayFormatter.FormatTypeDefName(type);
        var fullName = DisplayFormatter.FormatTypeDefFullName(type);
        var kind = GetTypeIconKind(type);
        var suffix = GetAccessSuffix(type);
        var token = (int)type.MDToken.Raw;

        AssemblyTreeNode? node = null;
        node = new AssemblyTreeNode(
            AssemblyNodeKind.Type,
            display,
            display,
            assembly,
            parent,
            token,
            fullName,
            detail: $"{(type.IsInterface ? "interface" : type.IsEnum ? "enum" : type.IsValueType ? "struct" : type.IsDelegate ? "delegate" : "class")} {fullName} [0x{token:X8}]",
            iconHint: kind + suffix,
            metadataObject: type,
            childrenFactory: () => BuildTypeChildren(type, assembly, node!, options),
            hasChildren: true);
        return node;
    }

    private static bool ShouldHideType(TypeDef type, AssemblyTreeOptions options)
    {
        if (type.IsGlobalModuleType)
            return options.HideCompilerGenerated;
        if (!options.HideCompilerGenerated)
            return false;
        return IsCompilerGenerated(type);
    }

    private static bool IsCompilerGenerated(IHasCustomAttribute? provider)
    {
        if (provider is null)
            return false;
        try
        {
            foreach (var attribute in provider.CustomAttributes)
            {
                var full = attribute.TypeFullName ?? "";
                if (full == "System.Runtime.CompilerServices.CompilerGeneratedAttribute")
                    return true;
            }
        }
        catch
        {
            // ignore malformed custom attributes
        }
        return false;
    }

    private static bool IsCompilerGeneratedName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name!.StartsWith("<", StringComparison.Ordinal) && name.EndsWith(">", StringComparison.Ordinal) ||
               name.StartsWith("<", StringComparison.Ordinal) && name.Contains('>', StringComparison.Ordinal) ||
               name.Contains("<>", StringComparison.Ordinal) ||
               name.Contains("<PrivateImplementationDetails>", StringComparison.Ordinal) ||
               name.Contains("$", StringComparison.Ordinal) && name.StartsWith("<", StringComparison.Ordinal);
    }

    private static bool ShouldHideMember(object member, AssemblyTreeOptions options)
    {
        if (!options.HideCompilerGenerated)
            return false;
        switch (member)
        {
            case MethodDef method:
                // Accessor methods (get_/set_/add_/remove_) are shown nested under their
                // property/event; only hide actual compiler-generated names (<...>b__, lambdas...).
                if (method.HasOverrides)
                    return false;
                return IsCompilerGeneratedName(method.Name?.String);
            case FieldDef field:
                if (IsCompilerGenerated(field))
                    return true;
                return IsCompilerGeneratedName(field.Name?.String);
            case PropertyDef property:
                return IsCompilerGeneratedName(property.Name?.String);
            case EventDef evt:
                return IsCompilerGeneratedName(evt.Name?.String);
            case TypeDef type:
                return IsCompilerGenerated(type) || IsCompilerGeneratedName(type.Name?.String);
        }
        return false;
    }

    private sealed record MemberCollection(
        IReadOnlyList<MethodDef> Methods,
        IReadOnlyList<PropertyDef> Properties,
        IReadOnlyList<EventDef> Events,
        IReadOnlyList<FieldDef> Fields,
        IReadOnlyList<TypeDef> NestedTypes,
        HashSet<MethodDef> AccessorMethods);

    private static IReadOnlyList<AssemblyTreeNode> BuildTypeChildren(TypeDef type, LoadedAssembly assembly, AssemblyTreeNode parent, AssemblyTreeOptions options)
    {
        var result = new List<AssemblyTreeNode>
        {
            BuildBaseTypesFolder(type, assembly, parent),
            BuildDerivedTypesFolder(type, assembly, parent, options),
        };

        var accessors = new HashSet<MethodDef>();
        foreach (var property in type.Properties)
        {
            foreach (var m in property.GetMethods) accessors.Add(m);
            foreach (var m in property.SetMethods) accessors.Add(m);
            foreach (var m in property.OtherMethods) accessors.Add(m);
        }
        foreach (var evt in type.Events)
        {
            if (evt.AddMethod is not null) accessors.Add(evt.AddMethod);
            if (evt.RemoveMethod is not null) accessors.Add(evt.RemoveMethod);
            if (evt.InvokeMethod is not null) accessors.Add(evt.InvokeMethod);
            foreach (var m in evt.OtherMethods) accessors.Add(m);
        }

        var order = options.MemberOrder ?? [];
        if (order.Length == 0 || order.Distinct().Count() != 5)
        {
            order =
            [
                TreeMemberKind.Methods, TreeMemberKind.Properties, TreeMemberKind.Events,
                TreeMemberKind.Fields, TreeMemberKind.NestedTypes,
            ];
        }
        foreach (var kind in order)
        {
            switch (kind)
            {
                case TreeMemberKind.Methods:
                    foreach (var method in type.Methods
                                 .Where(m => !accessors.Contains(m) && !ShouldHideMember(m, options))
                                 .OrderBy(m => m.Name?.String, StringComparer.OrdinalIgnoreCase)
                                 .ThenBy(m => m.MDToken.Raw))
                    {
                        var methodNode = BuildMethodNode(method, assembly, parent, options, AssemblyNodeCategory.None);
                        if (methodNode is not null)
                            result.Add(methodNode);
                    }
                    break;
                case TreeMemberKind.Properties:
                    foreach (var property in type.Properties
                                 .Where(p => !ShouldHideMember(p, options))
                                 .OrderBy(p => p.Name?.String, StringComparer.OrdinalIgnoreCase)
                                 .ThenBy(p => p.MDToken.Raw))
                        result.Add(BuildPropertyNode(property, assembly, parent, options));
                    break;
                case TreeMemberKind.Events:
                    foreach (var evt in type.Events
                                 .Where(e => !ShouldHideMember(e, options))
                                 .OrderBy(e => e.Name?.String, StringComparer.OrdinalIgnoreCase)
                                 .ThenBy(e => e.MDToken.Raw))
                        result.Add(BuildEventNode(evt, assembly, parent, options));
                    break;
                case TreeMemberKind.Fields:
                    foreach (var field in type.Fields
                                 .Where(f => !ShouldHideMember(f, options))
                                 .OrderBy(f => f.Name?.String, StringComparer.OrdinalIgnoreCase)
                                 .ThenBy(f => f.MDToken.Raw))
                    {
                        var token = (int)field.MDToken.Raw;
                        var name = field.Name?.String ?? "?";
                        result.Add(new AssemblyTreeNode(
                            AssemblyNodeKind.Field,
                            name,
                            DisplayFormatter.FormatField(field),
                            assembly,
                            parent,
                            token,
                            $"{type.FullName}::{name}",
                            detail: $"field {DisplayFormatter.FormatType(field.FieldType)} {type.FullName}.{name} [0x{token:X8}]",
                            iconHint: "Field" + GetAccessSuffix(field),
                            metadataObject: field));
                    }
                    break;
                case TreeMemberKind.NestedTypes:
                    foreach (var nested in type.NestedTypes
                                 .Where(t => !ShouldHideType(t, options))
                                 .OrderBy(t => DisplayFormatter.FormatTypeDefName(t), StringComparer.OrdinalIgnoreCase)
                                 .ThenBy(t => t.MDToken.Raw))
                        result.Add(BuildTypeNode(nested, assembly, parent, options));
                    break;
            }
        }
        return result;
    }

    private static AssemblyTreeNode BuildBaseTypesFolder(TypeDef type, LoadedAssembly assembly, AssemblyTreeNode parent)
    {
        var entries = new List<(ITypeDefOrRef Type, bool IsBase)>();
        try
        {
            if (type.BaseType is not null)
                entries.Add((type.BaseType, true));
            foreach (var iface in type.Interfaces)
            {
                if (iface.Interface is not null)
                    entries.Add((iface.Interface, false));
            }
        }
        catch
        {
            // malformed metadata
        }
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "Base Type and Interfaces",
            "Base Type and Interfaces",
            assembly,
            parent,
            fullName: $"BaseTypes:{type.FullName}",
            detail: $"Base type and interfaces of {type.FullName}",
            iconHint: "Folder",
            category: AssemblyNodeCategory.BaseTypesFolder,
            childrenFactory: () => entries.Select(entry =>
            {
                var itype = entry.Type;
                var full = DisplayFormatter.FormatTypeDefOrRefName(itype);
                var resolved = TryResolveTypeDef(itype);
                var isInterface = resolved?.IsInterface ?? (itype is TypeDef td && td.IsInterface);
                return new AssemblyTreeNode(
                    AssemblyNodeKind.Reference,
                    full,
                    full,
                    assembly,
                    token: 0,
                    fullName: full,
                    detail: $"{(isInterface ? "interface" : "base type")} {full}",
                    iconHint: isInterface ? "InterfacePublic" : "ClassPublic",
                    metadataObject: itype,
                    category: AssemblyNodeCategory.BaseType);
            }).ToList(),
            hasChildren: entries.Count > 0);
    }

    private static TypeDef? TryResolveTypeDef(ITypeDefOrRef type)
    {
        try { return type.ResolveTypeDef(); }
        catch { return null; }
    }

    private static IReadOnlyList<(LoadedAssembly Assembly, TypeDef Type)> FindDerivedTypes(LoadedAssembly assembly, TypeDef type, AssemblyTreeOptions options)
    {
        var result = new List<(LoadedAssembly, TypeDef)>();
        var assemblies = options.GetLoadedAssemblies?.Invoke() ?? new[] { assembly };
        var comparer = new SigComparer();
        foreach (var loaded in assemblies)
        {
            if (loaded is null)
                continue;
            ModuleDef module;
            try { module = loaded.Module; } catch { continue; }
            foreach (var candidate in loaded.EnumerateTypeDefs())
            {
                if (ReferenceEquals(candidate, type))
                    continue;
                if (ShouldHideType(candidate, options))
                    continue;
                try
                {
                    if (type.IsInterface)
                    {
                        foreach (var iface in candidate.Interfaces)
                        {
                            if (iface.Interface is not null && comparer.Equals(type, iface.Interface))
                            {
                                result.Add((loaded, candidate));
                                goto next;
                            }
                        }
                    }
                    else if (candidate.BaseType is { } baseType && comparer.Equals(type, baseType))
                    {
                        result.Add((loaded, candidate));
                    }
                }
                catch
                {
                    // ignore malformed metadata
                }
                next:;
            }
        }
        return result;
    }

    private static AssemblyTreeNode BuildDerivedTypesFolder(TypeDef type, LoadedAssembly assembly, AssemblyTreeNode parent, AssemblyTreeOptions options)
    {
        IReadOnlyList<(LoadedAssembly Assembly, TypeDef Type)>? derived = null;
        IReadOnlyList<(LoadedAssembly Assembly, TypeDef Type)> GetDerived() =>
            derived ??= FindDerivedTypes(assembly, type, options);
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "Derived Types",
            "Derived Types",
            assembly,
            parent,
            fullName: $"DerivedTypes:{type.FullName}",
            detail: $"Types derived from {type.FullName}",
            iconHint: "Folder",
            category: AssemblyNodeCategory.DerivedTypesFolder,
            childrenFactory: () => GetDerived().Select(item =>
            {
                var derivedType = item.Type;
                var full = DisplayFormatter.FormatTypeDefFullName(derivedType);
                return new AssemblyTreeNode(
                    AssemblyNodeKind.Reference,
                    full,
                    full,
                    item.Assembly,
                    token: 0,
                    fullName: full,
                    detail: $"derived type {full} [{item.Assembly.Name}]",
                    iconHint: GetTypeIconKind(derivedType) + GetAccessSuffix(derivedType),
                    metadataObject: derivedType,
                    category: AssemblyNodeCategory.DerivedType);
            }).ToList(),
            hasChildren: true);
    }

    private static AssemblyTreeNode? BuildMethodNode(MethodDef method, LoadedAssembly assembly, AssemblyTreeNode parent, AssemblyTreeOptions options, AssemblyNodeCategory category)
    {
        if (ShouldHideMember(method, options))
            return null;
        var token = (int)method.MDToken.Raw;
        var name = method.Name?.String ?? "?";
        return new AssemblyTreeNode(
            AssemblyNodeKind.Method,
            name,
            DisplayFormatter.FormatMethodTreeNodeLabel(method),
            assembly,
            parent,
            token,
            $"{method.DeclaringType?.FullName}::{DisplayFormatter.FormatMethodName(method)}",
            detail: $"method {method.FullName} [0x{token:X8}]",
            iconHint: "Method" + GetAccessSuffix(method),
            metadataObject: method,
            category: category);
    }

    private static AssemblyTreeNode BuildPropertyNode(PropertyDef property, LoadedAssembly assembly, AssemblyTreeNode parent, AssemblyTreeOptions options)
    {
        var token = (int)property.MDToken.Raw;
        var name = property.Name?.String ?? "?";
        var accessors = new List<MethodDef>();
        try
        {
            accessors.AddRange(property.GetMethods);
            accessors.AddRange(property.SetMethods);
            foreach (var m in property.OtherMethods)
                if (!accessors.Contains(m))
                    accessors.Add(m);
        }
        catch
        {
            // best effort
        }
        AssemblyTreeNode? node = null;
        node = new AssemblyTreeNode(
            AssemblyNodeKind.Property,
            name,
            DisplayFormatter.FormatProperty(property),
            assembly,
            parent,
            token,
            $"{property.DeclaringType?.FullName}::{name}",
            detail: $"property {DisplayFormatter.FormatType(property.PropertySig?.RetType)} {property.DeclaringType?.FullName}.{name} [0x{token:X8}]",
            iconHint: "Property",
            metadataObject: property,
            childrenFactory: accessors.Count == 0 ? null : () => accessors
                .Select(m => BuildMethodNode(m, assembly, node!, options, AssemblyNodeCategory.Accessor))
                .Where(n => n is not null)
                .Select(n => n!)
                .ToList(),
            hasChildren: accessors.Count > 0,
            category: AssemblyNodeCategory.None);
        return node;
    }

    private static AssemblyTreeNode BuildEventNode(EventDef evt, LoadedAssembly assembly, AssemblyTreeNode parent, AssemblyTreeOptions options)
    {
        var token = (int)evt.MDToken.Raw;
        var name = evt.Name?.String ?? "?";
        var accessors = new List<MethodDef>();
        try
        {
            if (evt.AddMethod is not null) accessors.Add(evt.AddMethod);
            if (evt.RemoveMethod is not null) accessors.Add(evt.RemoveMethod);
            if (evt.InvokeMethod is not null) accessors.Add(evt.InvokeMethod);
            foreach (var m in evt.OtherMethods)
                if (!accessors.Contains(m))
                    accessors.Add(m);
        }
        catch
        {
            // best effort
        }
        AssemblyTreeNode? node = null;
        node = new AssemblyTreeNode(
            AssemblyNodeKind.Event,
            name,
            DisplayFormatter.FormatEvent(evt),
            assembly,
            parent,
            token,
            $"{evt.DeclaringType?.FullName}::{name}",
            detail: $"event {DisplayFormatter.FormatType(evt.EventType?.ToTypeSig())} {evt.DeclaringType?.FullName}.{name} [0x{token:X8}]",
            iconHint: "Event",
            metadataObject: evt,
            childrenFactory: accessors.Count == 0 ? null : () => accessors
                .Select(m => BuildMethodNode(m, assembly, node!, options, AssemblyNodeCategory.Accessor))
                .Where(n => n is not null)
                .Select(n => n!)
                .ToList(),
            hasChildren: accessors.Count > 0,
            category: AssemblyNodeCategory.None);
        return node;
    }

    private static string GetTypeIconKind(TypeDef type)
    {
        if (type.IsInterface)
            return "Interface";
        if (type.IsEnum)
            return "Enumeration";
        if (type.IsDelegate)
            return "Delegate";
        if (type.IsValueType)
            return "Structure";
        return "Class";
    }

    private static string GetAccessSuffix(TypeDef type)
    {
        var visibility = type.Attributes & TypeAttributes.VisibilityMask;
        return visibility switch
        {
            TypeAttributes.Public or TypeAttributes.NestedPublic => "Public",
            TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem or TypeAttributes.NestedFamANDAssem => "Protected",
            TypeAttributes.NestedPrivate => "Private",
            _ => "Internal",
        };
    }

    private static string GetAccessSuffix(FieldDef field) => field.Access switch
    {
        FieldAttributes.Public => "Public",
        FieldAttributes.Family or FieldAttributes.FamORAssem or FieldAttributes.FamANDAssem => "Protected",
        FieldAttributes.Assembly => "Internal",
        _ => "Private",
    };

    private static string GetAccessSuffix(MethodDef method) => method.Access switch
    {
        MethodAttributes.Public => "Public",
        MethodAttributes.Family or MethodAttributes.FamORAssem or MethodAttributes.FamANDAssem => "Protected",
        MethodAttributes.Assembly => "Internal",
        _ => "Private",
    };
}
