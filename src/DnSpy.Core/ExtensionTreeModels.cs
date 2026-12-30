using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Content supplied by an extension-provided explorer tree node (for example a legacy dnSpy tree node).</summary>
public interface IExtensionTreeNodeContent
{
    string DocumentTitle { get; }
    string? GetDocumentText();
    bool Activate();
}

/// <summary>Extension point that adds nodes to the assembly explorer tree (used by legacy extension compatibility).</summary>
public interface IAssemblyTreeExtensionProvider
{
    /// <summary>
    /// Returns extra child nodes. <paramref name="module"/> is null for the assembly root and
    /// the module definition for module nodes.
    /// </summary>
    IReadOnlyList<AssemblyTreeNode> GetChildren(LoadedAssembly assembly, ModuleDef? module);
}

public static class AssemblyTreeExtensionPoints
{
    private static readonly object _lock = new();
    private static readonly List<IAssemblyTreeExtensionProvider> _providers = new();

    public static IReadOnlyList<IAssemblyTreeExtensionProvider> Providers
    {
        get { lock (_lock) return _providers.ToArray(); }
    }

    public static void AddProvider(IAssemblyTreeExtensionProvider provider)
    {
        if (provider is null) return;
        lock (_lock)
        {
            if (!_providers.Contains(provider))
                _providers.Add(provider);
        }
    }

    public static void RemoveProvider(IAssemblyTreeExtensionProvider provider)
    {
        lock (_lock) _providers.Remove(provider);
    }

    public static void Clear()
    {
        lock (_lock) _providers.Clear();
    }

    internal static IReadOnlyList<AssemblyTreeNode> GetExtraChildren(LoadedAssembly assembly, AssemblyTreeNode? parent, ModuleDef? module)
    {
        IAssemblyTreeExtensionProvider[] providers;
        lock (_lock) providers = _providers.ToArray();
        if (providers.Length == 0)
            return Array.Empty<AssemblyTreeNode>();
        var result = new List<AssemblyTreeNode>();
        foreach (var provider in providers)
        {
            try
            {
                var nodes = provider.GetChildren(assembly, module);
                foreach (var node in nodes)
                {
                    if (node is not null)
                    {
                        try { node.Parent = parent ?? node.Parent; } catch { }
                        result.Add(node);
                    }
                }
            }
            catch
            {
                // A legacy tree provider must never break the explorer tree.
            }
        }
        return result;
    }
}
