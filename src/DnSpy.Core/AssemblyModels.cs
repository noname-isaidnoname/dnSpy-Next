using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

/// <summary>Options used while opening an assembly.</summary>
public sealed class AssemblyLoadOptions
{
    /// <summary>Extra directories searched when resolving assembly references.</summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];

    /// <summary>Try to load portable PDBs next to the assembly.</summary>
    public bool LoadSymbols { get; init; } = true;

    /// <summary>Automatically open assemblies from <see cref="SearchDirectories"/>? Kept for API parity; not used by default.</summary>
    public bool AutoLoadReferences { get; init; }
}

public enum AssemblyNodeKind
{
    Assembly,
    Namespace,
    Type,
    Field,
    Method,
    Property,
    Event,
    Folder,
    Reference,
    Resource,
}

/// <summary>A .NET module loaded in an <see cref="AssemblyWorkspace"/>.</summary>
public sealed class LoadedAssembly : IDisposable
{
    private readonly WorkspaceAssemblyResolver _resolver;
    private byte[]? _inMemoryImage;
    private readonly Dictionary<int, AssemblyTreeNode> _nodeByToken = new();
    private List<TypeDef>? _allTypeDefs;
    private Dictionary<string, TypeDef>? _typeDefsByFullName;
    private Dictionary<string, List<TypeDef>>? _typeDefsBySimpleName;
    private Dictionary<string, TypeDef>? _typeDefsByNormalizedName;
    private Dictionary<string, List<TypeDef>>? _typeDefsBySimpleNameWithoutArity;
    private AssemblyTreeNode? _lookupTree;

    internal LoadedAssembly(string path, ModuleDefMD module, WorkspaceAssemblyResolver resolver, IReadOnlyList<string> searchDirectories)
    {
        Path = path;
        Module = module;
        _resolver = resolver;
        SearchDirectories = searchDirectories;
        Assembly = module.Assembly;
        Id = Guid.NewGuid().ToString("N");
        Tree = AssemblyTreeBuilder.Build(this);
        _resolver.AddToCache(module);
    }

    public string Id { get; }
    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? ".";
    public ModuleDefMD Module { get; private set; }
    public AssemblyDef? Assembly { get; private set; }
    public AssemblyTreeNode Tree { get; private set; }
    public IReadOnlyList<string> SearchDirectories { get; }

    /// <summary>Raised after the explorer tree is rebuilt (for example after a metadata rename).</summary>
    public event EventHandler? TreeChanged;

    /// <summary>Rebuilds the explorer tree from the current module metadata.</summary>
    public void RefreshTree()
    {
        _nodeByToken.Clear();
        _lookupTree = null;
        _allTypeDefs = null;
        _typeDefsByFullName = null;
        _typeDefsBySimpleName = null;
        _typeDefsByNormalizedName = null;
        _typeDefsBySimpleNameWithoutArity = null;
        Tree = AssemblyTreeBuilder.Build(this);
        TreeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// True when the in-memory dnlib module differs from the file on disk (for example after a
    /// rename). Consumers that read the PE file directly (decompiler, IL disassembler, exporter,
    /// metadata view) use <see cref="GetInMemoryModuleBytes"/> so they see the edited metadata.
    /// </summary>
    public bool HasInMemoryEdits { get; private set; }

    internal void MarkInMemoryEdits()
    {
        HasInMemoryEdits = true;
        _inMemoryImage = null;
    }

    internal void ClearInMemoryEdits()
    {
        HasInMemoryEdits = false;
        _inMemoryImage = null;
    }

    /// <summary>
    /// Initializes a newly created module that only exists in memory (no backing file yet) with
    /// its serialized PE image and marks it as unsaved.
    /// </summary>
    internal void InitializeCreatedInMemoryImage(byte[] moduleBytes)
    {
        if (moduleBytes is null || moduleBytes.Length == 0)
            throw new ArgumentException("Module bytes are required.", nameof(moduleBytes));
        HasInMemoryEdits = true;
        _inMemoryImage = moduleBytes;
        IsDirty = true;
    }

    /// <summary>
    /// Replaces the live dnlib module with a fresh model loaded from a serialized edited image and
    /// caches those exact bytes as the in-memory snapshot. Needed after merging new members: dnlib's
    /// token-preserving writer assigns new Method/Field rows in TypeDef order, so the old object
    /// model's RIDs for newly added members can differ from the serialized metadata. Reloading keeps
    /// tree tokens, Roslyn/decompiler token lookups and saved output consistent.
    /// </summary>
    public void ReplaceEditedModule(byte[] moduleBytes)
    {
        if (moduleBytes is null || moduleBytes.Length == 0)
            throw new ArgumentException("Edited module bytes are required.", nameof(moduleBytes));
        var oldModule = Module;
        var options = new ModuleCreationOptions
        {
            Context = new ModuleContext(_resolver),
            TryToLoadPdbFromDisk = false,
        };
        var newModule = ModuleDefMD.Load(moduleBytes, options);
        _resolver.Remove(oldModule);
        _resolver.AddToCache(newModule);
        Module = newModule;
        Assembly = newModule.Assembly;
        HasInMemoryEdits = true;
        _inMemoryImage = moduleBytes;
        IsDirty = true;
        oldModule.Dispose();
        RefreshTree();
    }

    /// <summary>
    /// Returns a serialized snapshot of the current in-memory module when it has unsaved edits,
    /// otherwise null. The snapshot is cached until the module is edited again.
    /// </summary>
    public byte[]? GetInMemoryModuleBytes()
    {
        if (!HasInMemoryEdits)
            return null;
        if (_inMemoryImage is not null)
            return _inMemoryImage;
        using var stream = new MemoryStream();
        var options = new ModuleWriterOptions(Module)
        {
            Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
        };
        options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
        Module.Write(stream, options);
        _inMemoryImage = stream.ToArray();
        return _inMemoryImage;
    }

    /// <summary>Simple assembly/module name, e.g. <c>System.Linq</c>.</summary>
    public string Name => Assembly?.Name?.String ?? Module.Name?.String ?? FileName;

    /// <summary>Name shown in the explorer and window title, e.g. <c>System.Linq (11.0.0.0)</c>.</summary>
    public string DisplayName => $"{Name} ({Version})";

    public string Version => (Assembly?.Version ?? Module.Assembly?.Version)?.ToString() ?? "0.0.0.0";

    public string ModuleName => Module.Name?.String ?? FileName;

    public string RuntimeVersion => Module.Metadata?.VersionString ?? "";

    public string Architecture => Module.Machine.ToString();

    public Guid Mvid => Module.Mvid ?? Guid.Empty;

    public bool IsExe => Module.Kind == ModuleKind.Console || Module.Kind == ModuleKind.Windows;

    public bool IsNetModule => Module.Kind == ModuleKind.NetModule;

    public ModuleKind ModuleKind => Module.Kind;

    /// <summary>Default extension for saving this module kind (<c>.dll</c>, <c>.exe</c> or <c>.netmodule</c>).</summary>
    public string DefaultFileExtension => Module.Kind switch
    {
        ModuleKind.Console or ModuleKind.Windows => ".exe",
        ModuleKind.NetModule => ".netmodule",
        _ => ".dll",
    };

    public bool IsDirty { get; internal set; }

    public string? EntryPointDisplay => Module.EntryPoint is { } ep ? DisplayFormatter.FormatMethodSignature(ep) : null;

    public string FullAssemblyName => Assembly?.FullName ?? ModuleName;

    /// <summary>Cached flat list of all types (top-level and nested) in the module.</summary>
    public IReadOnlyList<TypeDef> AllTypeDefs => _allTypeDefs ??= Module.GetTypes().ToList();

    /// <summary>Returns all type definitions in the assembly.</summary>
    public IEnumerable<TypeDef> EnumerateTypeDefs() => AllTypeDefs;

    private void EnsureTypeIndexes()
    {
        if (_typeDefsByFullName is not null && _typeDefsBySimpleName is not null)
            return;
        var byFullName = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
        var bySimpleName = new Dictionary<string, List<TypeDef>>(StringComparer.Ordinal);
        foreach (var type in AllTypeDefs)
        {
            string full = NormalizeTypeName(type.FullName);
            if (full.Length > 0)
                byFullName.TryAdd(full, type);
            string simple = type.Name?.String ?? "";
            if (simple.Length == 0)
                continue;
            if (!bySimpleName.TryGetValue(simple, out var list))
                bySimpleName[simple] = list = new List<TypeDef>(1);
            list.Add(type);
        }
        _typeDefsByFullName = byFullName;
        _typeDefsBySimpleName = bySimpleName;
    }

    /// <summary>Finds a TypeDef by normalized metadata full name (nested types use '/' or '.').</summary>
    public TypeDef? FindTypeDefByFullName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return null;
        EnsureTypeIndexes();
        string normalized = NormalizeTypeName(fullName);
        if (_typeDefsByFullName!.TryGetValue(normalized, out var exact))
            return exact;
        // Nested display names use '.' while metadata uses '/' (and dnlib FullName may differ by arity).
        if (normalized.Contains('.'))
        {
            // Try progressively replacing dots with '/' for nested type segments.
            var remaining = normalized;
            while (remaining.IndexOf('.') is int dot and >= 0)
            {
                remaining = remaining[..dot] + "/" + remaining[(dot + 1)..];
                if (_typeDefsByFullName.TryGetValue(remaining, out exact))
                    return exact;
            }
        }
        return null;
    }

    /// <summary>All TypeDefs with the given metadata simple name (without namespace/arity).</summary>
    public IReadOnlyList<TypeDef> FindTypeDefsBySimpleName(string? simpleName)
    {
        if (string.IsNullOrEmpty(simpleName))
            return Array.Empty<TypeDef>();
        EnsureTypeIndexes();
        return _typeDefsBySimpleName!.TryGetValue(simpleName, out var list) ? list : Array.Empty<TypeDef>();
    }

    private static string NormalizeDottedTypeName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;
        var s = name.Replace('+', '.').Replace('/', '.').Trim();
        var parts = s.Split('.');
        for (int i = 0; i < parts.Length; i++)
        {
            int tick = parts[i].IndexOf('`');
            if (tick >= 0)
                parts[i] = parts[i][..tick];
        }
        return string.Join(".", parts);
    }

    private static string StripGenericArity(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;
        int tick = name.IndexOf('`');
        if (tick >= 0)
            name = name[..tick];
        int lt = name.IndexOf('<');
        if (lt >= 0)
            name = name[..lt];
        return name.Trim();
    }

    private void EnsureNormalizedTypeIndexes()
    {
        if (_typeDefsByNormalizedName is not null && _typeDefsBySimpleNameWithoutArity is not null)
            return;
        var byName = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
        var bySimple = new Dictionary<string, List<TypeDef>>(StringComparer.Ordinal);
        foreach (var type in AllTypeDefs)
        {
            try
            {
                string full = NormalizeDottedTypeName(type.FullName);
                if (full.Length > 0)
                    byName.TryAdd(full, type);
                string simple = StripGenericArity(type.Name?.String);
                if (simple.Length > 0)
                {
                    if (!bySimple.TryGetValue(simple, out var list))
                        bySimple[simple] = list = new List<TypeDef>(1);
                    list.Add(type);
                }
            }
            catch
            {
                // ignore malformed metadata
            }
        }
        _typeDefsByNormalizedName = byName;
        _typeDefsBySimpleNameWithoutArity = bySimple;
    }

    /// <summary>Finds a TypeDef by display-style dotted full name with generic arity markers removed.</summary>
    public TypeDef? FindTypeDefByNormalizedName(string? normalizedDottedName)
    {
        if (string.IsNullOrWhiteSpace(normalizedDottedName))
            return null;
        EnsureNormalizedTypeIndexes();
        return _typeDefsByNormalizedName!.TryGetValue(normalizedDottedName.Trim(), out var type) ? type : null;
    }

    /// <summary>All TypeDefs whose simple name (without `arity or &lt;T&gt;) equals the supplied name.</summary>
    public IReadOnlyList<TypeDef> FindTypeDefsBySimpleNameWithoutArity(string? simpleName)
    {
        if (string.IsNullOrEmpty(simpleName))
            return Array.Empty<TypeDef>();
        EnsureNormalizedTypeIndexes();
        return _typeDefsBySimpleNameWithoutArity!.TryGetValue(simpleName, out var list) ? list : Array.Empty<TypeDef>();
    }

    /// <summary>Resolves a metadata token to its dnlib definition in the current module.</summary>
    public IMDTokenProvider? ResolveToken(int token)
    {
        if (token == 0)
            return null;
        try { return Module.ResolveToken(token); }
        catch { return null; }
    }

    /// <summary>Finds a TypeDef by metadata token.</summary>
    public TypeDef? FindTypeDefByToken(int token) => token == 0 ? null : ResolveToken(token) as TypeDef;

    public IEnumerable<AssemblyTreeNode> EnumerateAllNodes()
    {
        var stack = new Stack<AssemblyTreeNode>();
        stack.Push(Tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var children = node.GetChildren();
            for (var i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }
    }

    public AssemblyTreeNode? FindTypeNode(string fullName)
    {
        var type = FindTypeDefByFullName(fullName);
        if (type is not null)
        {
            var byToken = FindNodeByToken(unchecked((int)type.MDToken.Raw));
            if (byToken is not null)
                return byToken;
        }
        var normalized = NormalizeTypeName(fullName);
        return EnumerateAllNodes().FirstOrDefault(n =>
            n.Kind == AssemblyNodeKind.Type &&
            (string.Equals(NormalizeTypeName(n.FullName), normalized, StringComparison.Ordinal) ||
             string.Equals(NormalizeTypeName(n.Name), normalized, StringComparison.Ordinal)));
    }

    /// <summary>Finds a visible explorer node by metadata token without materializing the whole tree.</summary>
    public AssemblyTreeNode? FindNodeByToken(int token)
    {
        if (token == 0)
            return null;
        if (_nodeByToken.TryGetValue(token, out var cached))
            return cached;
        var found = AssemblyTreeBuilder.FindNodeByToken(Tree, this, token);
        if (found is not null)
            _nodeByToken[token] = found;
        return found;
    }

    /// <summary>Finds a node for any token, including compiler-generated nodes hidden by the C# tree filter.</summary>
    public AssemblyTreeNode? FindNodeByTokenIncludingHidden(int token)
    {
        var visible = FindNodeByToken(token);
        if (visible is not null)
            return visible;
        if (_lookupTree is null)
        {
            var options = AssemblyTreeSettings.Current.Clone();
            options.ShowCompilerGeneratedMembers = true;
            options.IsIL = true;
            _lookupTree = AssemblyTreeBuilder.Build(this, options);
        }
        return AssemblyTreeBuilder.FindNodeByToken(_lookupTree, this, token);
    }

    public static string NormalizeTypeName(string? name) => (name ?? "").Replace('+', '/').Trim();

    public override string ToString() => DisplayName;

    public void Dispose()
    {
        _resolver.Remove(Module);
        Module.Dispose();
    }
}
