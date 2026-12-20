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

    public ModuleKind ModuleKind => Module.Kind;

    public bool IsDirty { get; internal set; }

    public string? EntryPointDisplay => Module.EntryPoint is { } ep ? DisplayFormatter.FormatMethodSignature(ep) : null;

    public string FullAssemblyName => Assembly?.FullName ?? ModuleName;

    /// <summary>Returns a flat list of all type nodes (top-level and nested) belonging to this assembly.</summary>
    public IEnumerable<TypeDef> EnumerateTypeDefs() => Module.GetTypes();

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
        var normalized = NormalizeTypeName(fullName);
        return EnumerateAllNodes().FirstOrDefault(n =>
            n.Kind == AssemblyNodeKind.Type &&
            (string.Equals(NormalizeTypeName(n.FullName), normalized, StringComparison.Ordinal) ||
             string.Equals(NormalizeTypeName(n.Name), normalized, StringComparison.Ordinal)));
    }

    public AssemblyTreeNode? FindNodeByToken(int token) =>
        EnumerateAllNodes().FirstOrDefault(n => n.Token == token && n.Kind != AssemblyNodeKind.Namespace);

    public static string NormalizeTypeName(string? name) => (name ?? "").Replace('+', '/').Trim();

    public override string ToString() => DisplayName;

    public void Dispose()
    {
        _resolver.Remove(Module);
        Module.Dispose();
    }
}
