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

    /// <summary>Memory-map the assembly file instead of reading it into memory (baseline UseMemoryMappedIO).</summary>
    public bool UseMemoryMappedIO { get; init; }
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

/// <summary>A .NET module or multi-module assembly loaded in an <see cref="AssemblyWorkspace"/>.</summary>
public sealed class LoadedAssembly : IDisposable
{
    private readonly WorkspaceAssemblyResolver _resolver;
    private readonly List<ModuleDefMD> _modules = new();
    private readonly Dictionary<ModuleDef, string> _modulePaths = new();
    private List<byte[]>? _moduleImages;
    private List<byte[]?>? _modulePdbs;
    private readonly Dictionary<(int ModuleIndex, int Token), AssemblyTreeNode> _nodeByToken = new();
    private List<TypeDef>? _allTypeDefs;
    private Dictionary<string, TypeDef>? _typeDefsByFullName;
    private Dictionary<string, List<TypeDef>>? _typeDefsBySimpleName;
    private Dictionary<string, TypeDef>? _typeDefsByNormalizedName;
    private Dictionary<string, List<TypeDef>>? _typeDefsBySimpleNameWithoutArity;
    private AssemblyTreeNode? _lookupTree;

    internal LoadedAssembly(string path, ModuleDefMD module, WorkspaceAssemblyResolver resolver, IReadOnlyList<string> searchDirectories)
        : this(path, new[] { module }, null, resolver, searchDirectories)
    {
    }

    internal LoadedAssembly(
        string path,
        IReadOnlyList<ModuleDefMD> modules,
        IReadOnlyList<string>? modulePaths,
        WorkspaceAssemblyResolver resolver,
        IReadOnlyList<string> searchDirectories)
    {
        if (modules is null || modules.Count == 0)
            throw new ArgumentException("At least one module is required.", nameof(modules));
        Path = path;
        _resolver = resolver;
        SearchDirectories = searchDirectories;
        Id = Guid.NewGuid().ToString("N");
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            _modules.Add(module);
            _resolver.AddToCache(module);
            if (modulePaths is not null && i < modulePaths.Count && !string.IsNullOrWhiteSpace(modulePaths[i]))
                _modulePaths[module] = modulePaths[i]!;
            else if (i == 0)
                _modulePaths[module] = path;
            else
                _modulePaths[module] = ComputeAdditionalModulePath(path, module);
        }
        Tree = AssemblyTreeBuilder.Build(this);
    }

    public string Id { get; }
    public string Path { get; private set; }
    /// <summary>True when the assembly module was opened with memory-mapped IO.</summary>
    public bool LoadedWithMemoryMappedIO { get; internal set; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? ".";
    public ModuleDefMD Module => _modules[0];
    public AssemblyDef? Assembly => Module.Assembly;
    public IReadOnlyList<ModuleDefMD> Modules => _modules;
    public IReadOnlyList<ModuleDefMD> AdditionalModules => _modules.Count <= 1 ? Array.Empty<ModuleDefMD>() : _modules.Skip(1).ToArray();
    public AssemblyTreeNode Tree { get; private set; }
    public IReadOnlyList<string> SearchDirectories { get; private set; }

    /// <summary>Notifies the owning workspace that the assembly now represents a file at a new path.</summary>
    internal Action<LoadedAssembly, string, string>? PathChangedHandler { get; set; }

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
        _moduleImages = null;
    }

    internal void ClearInMemoryEdits()
    {
        HasInMemoryEdits = false;
        _moduleImages = null;
    }

    /// <summary>
    /// Marks the loaded assembly as persisted at <paramref name="savedPath"/>: the live module now
    /// matches the file on disk, so dirty/in-memory flags clear and the assembly adopts the saved
    /// path (updating module locations and the owning workspace index).
    /// </summary>
    public void MarkSaved(string savedPath)
    {
        if (string.IsNullOrWhiteSpace(savedPath))
            throw new ArgumentException("Save path is required.", nameof(savedPath));
        var fullPath = System.IO.Path.GetFullPath(savedPath);
        UpdatePathCore(fullPath);
        HasInMemoryEdits = false;
        _moduleImages = null;
        IsDirty = false;
    }

    private void UpdatePathCore(string fullPath)
    {
        if (string.Equals(Path, fullPath, StringComparison.OrdinalIgnoreCase))
            return;
        var oldPath = Path;
        Path = fullPath;
        var newDirectory = System.IO.Path.GetDirectoryName(fullPath) ?? ".";
        for (var i = 0; i < _modules.Count; i++)
        {
            var module = _modules[i];
            string newModulePath;
            if (i == 0)
            {
                newModulePath = fullPath;
            }
            else
            {
                var previousPath = GetModulePath(module);
                var fileName = System.IO.Path.GetFileName(previousPath);
                if (string.IsNullOrWhiteSpace(fileName))
                    fileName = System.IO.Path.GetFileName(ComputeAdditionalModulePath(fullPath, module));
                newModulePath = System.IO.Path.Combine(newDirectory, fileName!);
            }
            _modulePaths[module] = newModulePath;
            try
            {
                module.Location = newModulePath;
            }
            catch
            {
                // Location is informational; module path tracking above remains authoritative.
            }
        }
        if (!SearchDirectories.Any(d => string.Equals(d, newDirectory, StringComparison.OrdinalIgnoreCase)))
        {
            var updated = SearchDirectories.ToList();
            if (System.IO.Directory.Exists(newDirectory))
                updated.Add(newDirectory);
            SearchDirectories = updated;
        }
        PathChangedHandler?.Invoke(this, oldPath, fullPath);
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
        _moduleImages = new List<byte[]> { moduleBytes };
        IsDirty = true;
    }

    /// <summary>
    /// Replaces the live dnlib module with a fresh model loaded from a serialized edited image and
    /// caches those exact bytes as the in-memory snapshot. Needed after merging new members: dnlib's
    /// token-preserving writer assigns new Method/Field rows in TypeDef order, so the old object
    /// model's RIDs for newly added members can differ from the serialized metadata. Reloading keeps
    /// tree tokens, Roslyn/decompiler token lookups and saved output consistent.
    /// </summary>
    public void ReplaceEditedModule(byte[] moduleBytes) => ReplaceEditedModule(moduleBytes, null);

    /// <summary>Replaces the manifest module and optionally its portable PDB symbol data.</summary>
    public void ReplaceEditedModule(byte[] moduleBytes, byte[]? pdbBytes)
    {
        if (moduleBytes is null || moduleBytes.Length == 0)
            throw new ArgumentException("Edited module bytes are required.", nameof(moduleBytes));
        if (_modules.Count == 1)
        {
            ReplaceModules(new[] { moduleBytes }, new[] { Path }, new byte[]?[] { pdbBytes });
            return;
        }
        var images = GetCurrentModuleImages().Select(b => b.ToArray()).ToList();
        images[0] = moduleBytes.ToArray();
        var paths = _modules.Select(GetModulePath).ToArray();
        var pdbs = new byte[]?[] { pdbBytes };
        ReplaceModules(images, paths, pdbs);
    }

    /// <summary>Replaces one module of the assembly (manifest or extra netmodule), preserving all others.</summary>
    public void ReplaceEditedModule(ModuleDef module, byte[] moduleBytes)
    {
        if (module is null)
            throw new ArgumentNullException(nameof(module));
        if (moduleBytes is null || moduleBytes.Length == 0)
            throw new ArgumentException("Edited module bytes are required.", nameof(moduleBytes));
        var index = _modules.FindIndex(m => ReferenceEquals(m, module));
        if (index < 0)
            throw new InvalidOperationException("The module is not part of this loaded assembly.");
        if (_modules.Count == 1)
        {
            ReplaceModules(new[] { moduleBytes }, new[] { Path });
            return;
        }
        var images = GetCurrentModuleImages().Select(b => b.ToArray()).ToList();
        images[index] = moduleBytes.ToArray();
        var paths = _modules.Select(GetModulePath).ToArray();
        ReplaceModules(images, paths);
    }

    /// <summary>Replaces all live modules of this loaded assembly from serialized bytes.</summary>
    public void ReplaceModules(IReadOnlyList<byte[]> moduleBytesList, IReadOnlyList<string>? modulePaths = null, IReadOnlyList<byte[]?>? modulePdbBytes = null)
    {
        if (moduleBytesList is null || moduleBytesList.Count == 0)
            throw new ArgumentException("Edited module bytes are required.", nameof(moduleBytesList));
        foreach (var bytes in moduleBytesList)
        {
            if (bytes is null || bytes.Length == 0)
                throw new ArgumentException("Edited module bytes are required.", nameof(moduleBytesList));
        }
        var newModules = new List<ModuleDefMD>(moduleBytesList.Count);
        var newPdbs = new List<byte[]?>(moduleBytesList.Count);
        try
        {
            var manifestPdb = modulePdbBytes is { Count: > 0 } ? modulePdbBytes[0] : null;
            if (manifestPdb is null && _modulePdbs is { Count: > 0 })
                manifestPdb = _modulePdbs[0];
            var manifest = ModuleDefMD.Load(moduleBytesList[0], new ModuleCreationOptions
            {
                Context = new ModuleContext(_resolver),
                TryToLoadPdbFromDisk = false,
                PdbFileOrData = manifestPdb,
            });
            newModules.Add(manifest);
            newPdbs.Add(manifest.PdbState is not null ? manifestPdb : null);
            for (var i = 1; i < moduleBytesList.Count; i++)
            {
                var extraPdb = modulePdbBytes is not null && i < modulePdbBytes.Count ? modulePdbBytes[i] : null;
                if (extraPdb is null && _modulePdbs is not null && i < _modulePdbs.Count)
                    extraPdb = _modulePdbs[i];
                var extra = ModuleDefMD.Load(moduleBytesList[i], new ModuleCreationOptions
                {
                    Context = new ModuleContext(_resolver),
                    TryToLoadPdbFromDisk = false,
                    PdbFileOrData = extraPdb,
                });
                newModules.Add(extra);
                newPdbs.Add(extra.PdbState is not null ? extraPdb : null);
                if (manifest.Assembly is { } assembly && extra.Assembly is null && !assembly.Modules.Contains(extra))
                    assembly.Modules.Add(extra);
            }
        }
        catch
        {
            foreach (var loaded in newModules)
                loaded.Dispose();
            throw;
        }

        var oldModules = _modules.ToList();
        var oldPaths = oldModules.ToDictionary(m => m, GetModulePath);
        _modules.Clear();
        _modules.AddRange(newModules);
        _modulePaths.Clear();
        for (var i = 0; i < newModules.Count; i++)
        {
            string? path = null;
            if (modulePaths is not null && i < modulePaths.Count && !string.IsNullOrWhiteSpace(modulePaths[i]))
                path = modulePaths[i];
            else if (i == 0)
                path = Path;
            else if (i < oldModules.Count && oldPaths.TryGetValue(oldModules[i], out var oldPath))
                path = oldPath;
            _modulePaths[newModules[i]] = path ?? (i == 0 ? Path : ComputeAdditionalModulePath(Path, newModules[i]));
        }
        foreach (var old in oldModules)
            _resolver.Remove(old);
        foreach (var module in newModules)
            _resolver.AddToCache(module);
        foreach (var old in oldModules)
            old.Dispose();
        _moduleImages = moduleBytesList.Select(b => b.ToArray()).ToList();
        _modulePdbs = newPdbs;
        HasInMemoryEdits = true;
        IsDirty = true;
        RefreshTree();
    }

    /// <summary>Returns the on-disk or pending file path for one module of this assembly.</summary>
    public string GetModulePath(ModuleDef module)
    {
        if (_modulePaths.TryGetValue(module, out var path))
            return path;
        if (ReferenceEquals(module, Module))
            return Path;
        return ComputeAdditionalModulePath(Path, module);
    }

    private static string ComputeAdditionalModulePath(string assemblyPath, ModuleDef module)
    {
        var dir = System.IO.Path.GetDirectoryName(assemblyPath) ?? ".";
        var name = module.Name?.String ?? "";
        if (string.IsNullOrWhiteSpace(name))
            name = (module.Assembly?.Name?.String ?? "module") + ".netmodule";
        if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase))
            name += ".netmodule";
        return System.IO.Path.Combine(dir, name);
    }

    internal void SetModulePath(ModuleDef module, string path) => _modulePaths[module] = path;

    /// <summary>Returns the current serialized bytes of every module (manifest first).</summary>
    public IReadOnlyList<byte[]> GetCurrentModuleImages()
    {
        var result = new List<byte[]>(_modules.Count);
        for (var i = 0; i < _modules.Count; i++)
            result.Add(GetCurrentModuleBytes(i));
        return result;
    }

    private byte[] GetCurrentModuleBytes(int index)
    {
        if (_moduleImages is not null && index >= 0 && index < _moduleImages.Count && _moduleImages[index] is { Length: > 0 })
            return _moduleImages[index];
        if (index == 0 && File.Exists(Path))
        {
            try { return File.ReadAllBytes(Path); }
            catch { /* fall through to serialization */ }
        }
        if (index > 0)
        {
            var modulePath = _modules[index].Location;
            if (!string.IsNullOrWhiteSpace(modulePath) && File.Exists(modulePath))
            {
                try { return File.ReadAllBytes(modulePath); }
                catch { /* fall through */ }
            }
        }
        var module = _modules[index];
        return ModuleUtils.SerializeModule(module, preserveAll: true, keepOldMaxStack: false,
            moduleKindOverride: index == 0 ? null : ModuleKind.NetModule);
    }

    /// <summary>
    /// Returns a serialized snapshot of the current in-memory module when it has unsaved edits,
    /// otherwise null. The snapshot is cached until the module is edited again.
    /// </summary>
    public byte[]? GetInMemoryModuleBytes()
    {
        if (!HasInMemoryEdits)
            return null;
        if (_moduleImages is not null && _moduleImages.Count > 0 && _moduleImages[0] is not null && _moduleImages[0].Length > 0)
            return _moduleImages[0];
        return SerializeAndCacheModule(0);
    }

    /// <summary>
    /// Returns the serialized in-memory snapshot for a specific module of this assembly, or null
    /// when that module has not been edited (consumers should read its on-disk file path instead).
    /// </summary>
    public byte[]? GetInMemoryModuleBytes(ModuleDef? module)
    {
        if (module is null)
            return GetInMemoryModuleBytes();
        var index = _modules.FindIndex(m => ReferenceEquals(m, module));
        if (index < 0)
            return null;
        if (index == 0)
            return GetInMemoryModuleBytes();
        if (_moduleImages is not null && index < _moduleImages.Count && index < _modules.Count &&
            _moduleImages[index] is { Length: > 0 } cached)
            return cached;
        if (!HasInMemoryEdits)
            return null;
        return SerializeAndCacheModule(index);
    }

    private byte[] SerializeAndCacheModule(int index)
    {
        var module = _modules[index];
        var bytes = ModuleUtils.SerializeModule(module, preserveAll: true, keepOldMaxStack: false,
            moduleKindOverride: index == 0 ? null : ModuleKind.NetModule);
        if (_moduleImages is null)
            _moduleImages = new List<byte[]>();
        while (_moduleImages.Count < _modules.Count)
            _moduleImages.Add(Array.Empty<byte>());
        _moduleImages[index] = bytes;
        return bytes;
    }

    /// <summary>Finds the loaded module that owns <paramref name="token"/>, optionally matching a predicate.</summary>
    public ModuleDef? FindModuleForToken(int token, Func<IMDTokenProvider, bool>? predicate = null, ModuleDef? preferredModule = null)
    {
        if (token == 0)
            return null;
        if (preferredModule is not null && GetModuleIndex(preferredModule) >= 0)
        {
            var preferredResolved = ResolveToken(preferredModule, token);
            if (preferredResolved is not null && (predicate is null || predicate(preferredResolved)))
                return preferredModule;
        }
        var matches = new List<ModuleDef>();
        foreach (var module in _modules)
        {
            var resolved = ResolveToken(module, token);
            if (resolved is null)
                continue;
            if (predicate is not null && !predicate(resolved))
                continue;
            matches.Add(module);
        }
        if (matches.Count == 0)
            return null;
        if (matches.Count == 1)
            return matches[0];
        // Ambiguous tokens across modules: prefer the manifest/first module (legacy behavior).
        return matches[0];
    }

    /// <summary>Returns the module that owns an explorer node or metadata object.</summary>
    public ModuleDef? GetModuleForNode(AssemblyTreeNode? node) =>
        node?.Module ?? GetOwningModuleFromNodeMetadata(node?.MetadataObject);

    /// <summary>Module index in <see cref="Modules"/> or -1.</summary>
    public int GetModuleIndex(ModuleDef? module) => module is null ? -1 : _modules.FindIndex(m => ReferenceEquals(m, module));

    /// <summary>Returns the owning module for a target metadata object (type/member/resource).</summary>
    public static ModuleDef? GetOwningModuleFromNodeMetadata(object? metadataObject) => metadataObject switch
    {
        ModuleDef module => module,
        TypeDef type => type.Module,
        IMemberDef member => member.Module,
        _ => null,
    };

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

    public bool IsNetModule => Assembly is null && Module.Kind == ModuleKind.NetModule;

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

    /// <summary>Cached flat list of all types (top-level and nested) across all modules.</summary>
    public IReadOnlyList<TypeDef> AllTypeDefs => _allTypeDefs ??= _modules.SelectMany(m => m.GetTypes()).ToList();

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

    /// <summary>Resolves a metadata token to its dnlib definition in the manifest/first module, then other modules.</summary>
    public IMDTokenProvider? ResolveToken(int token)
    {
        if (token == 0)
            return null;
        foreach (var module in _modules)
        {
            try
            {
                var resolved = module.ResolveToken(token);
                if (resolved is not null)
                    return resolved;
            }
            catch
            {
                // try next module
            }
        }
        return null;
    }

    /// <summary>Resolves a metadata token in a specific module.</summary>
    public static IMDTokenProvider? ResolveToken(ModuleDef module, int token)
    {
        if (token == 0 || module is null)
            return null;
        try { return module.ResolveToken(token); }
        catch { return null; }
    }

    /// <summary>Finds a loaded module by its file/module name.</summary>
    public ModuleDefMD? FindModule(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        return _modules.FirstOrDefault(m =>
            string.Equals(m.Name?.String, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(System.IO.Path.GetFileName(GetModulePath(m)), name, StringComparison.OrdinalIgnoreCase));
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
            var byToken = FindNodeByToken(unchecked((int)type.MDToken.Raw), type.Module);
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
    public AssemblyTreeNode? FindNodeByToken(int token) => FindNodeByToken(token, null);

    /// <summary>Finds a visible explorer node by metadata token in a specific owning module.</summary>
    public AssemblyTreeNode? FindNodeByToken(int token, ModuleDef? module)
    {
        if (token == 0)
            return null;
        var owning = FindModuleForToken(token, preferredModule: module);
        var key = (GetModuleIndex(owning), token);
        if (_nodeByToken.TryGetValue(key, out var cached))
            return cached;
        var found = AssemblyTreeBuilder.FindNodeByToken(Tree, this, token, owning);
        if (found is not null)
            _nodeByToken[key] = found;
        return found;
    }

    /// <summary>Finds a node for any token, including compiler-generated nodes hidden in the C# tree filter.</summary>
    public AssemblyTreeNode? FindNodeByTokenIncludingHidden(int token) => FindNodeByTokenIncludingHidden(token, null);

    /// <summary>Finds a node for a token in a specific owning module, including hidden compiler-generated nodes.</summary>
    public AssemblyTreeNode? FindNodeByTokenIncludingHidden(int token, ModuleDef? module)
    {
        var visible = FindNodeByToken(token, module);
        if (visible is not null)
            return visible;
        if (_lookupTree is null)
        {
            var options = AssemblyTreeSettings.Current.Clone();
            options.ShowCompilerGeneratedMembers = true;
            options.IsIL = true;
            _lookupTree = AssemblyTreeBuilder.Build(this, options);
        }
        var owning = FindModuleForToken(token, preferredModule: module);
        return AssemblyTreeBuilder.FindNodeByToken(_lookupTree, this, token, owning);
    }

    public static string NormalizeTypeName(string? name) => (name ?? "").Replace('+', '/').Trim();

    public override string ToString() => DisplayName;

    public void Dispose()
    {
        foreach (var module in _modules)
        {
            _resolver.Remove(module);
            module.Dispose();
        }
        // Keep the module list intact: stale explorer/theme callbacks may still inspect node
        // assemblies (Module/Name/IsExe) after the workspace is disposed.
        _moduleImages = null;
    }
}
