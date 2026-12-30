using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Opens all selected explorer nodes (entities in new tabs, containers normally).</summary>
    public async Task<int> OpenSelectedNodesAsync(bool newTab)
    {
        var nodes = Explorer.GetSelectedNodes().Select(n => n.Node)
            .Where(n => n.Kind is not (AssemblyNodeKind.Folder or AssemblyNodeKind.Namespace))
            .ToList();
        int opened = 0;
        foreach (var node in nodes)
        {
            try
            {
                if (newTab && IsEntityNode(node))
                {
                    if (await OpenNodeInNewTabAsync(node) is true)
                        opened++;
                    continue;
                }
                await OpenNodeAsync(node, newTab: newTab && nodes.Count > 1);
                opened++;
            }
            catch (Exception ex)
            {
                Output.Add($"Could not open {node.DisplayName}: {ex.Message}", OutputLevel.Warning, "Application");
            }
        }
        if (opened > 1)
            StatusMessage = $"Opened {opened} selected node(s).";
        return opened;
    }

    public async Task<int> DeleteSelectedNodesAsync()
    {
        var nodes = Explorer.GetSelectedNodes().Select(n => n.Node)
            .Where(n => n.Kind is AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or
                AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Resource)
            .ToList();
        int deleted = 0;
        foreach (var node in nodes)
        {
            if (await DeleteMetadataNodeForNodeAsync(node))
                deleted++;
        }
        if (deleted > 0)
            StatusMessage = $"Deleted {deleted} selected node(s).";
        return deleted;
    }

    public void CloseSelectedAssemblies()
    {
        var assemblies = Explorer.GetSelectedNodes()
            .Where(n => n.Node.Kind == AssemblyNodeKind.Assembly)
            .Select(n => n.Node.Assembly)
            .Distinct()
            .ToList();
        foreach (var assembly in assemblies)
            CloseAssembly(assembly);
        StatusMessage = assemblies.Count > 0 ? $"Closed {assemblies.Count} selected assembly(s)." : "Select one or more assemblies to close.";
    }

    /// <summary>Opens/saves resources for selected nodes. Embedded resources are written as raw bytes.</summary>
    public async Task<int> SaveResourcesAsync(IEnumerable<AssemblyTreeNode> nodes)
    {
        var resources = nodes.Where(n => n.Kind == AssemblyNodeKind.Resource).ToList();
        if (resources.Count == 0)
        {
            StatusMessage = "Select one or more resources to save.";
            return 0;
        }
        int saved = 0;
        if (resources.Count > 1)
        {
            var directory = await _dialogs.PickFolderAsync("Save Resources to Folder");
            if (string.IsNullOrWhiteSpace(directory))
                return 0;
            saved = SaveResourcesToDirectory(resources, directory);
        }
        else
        {
            var node = resources[0];
            var resource = node.MetadataObject as Resource;
            var name = resource?.Name?.String ?? node.Name;
            var path = await _dialogs.PickSaveFileAsync("Save Resource", Path.GetFileName(name), Path.GetExtension(name) is { Length: > 0 } ext ? ext : ".bin");
            if (string.IsNullOrWhiteSpace(path))
                return 0;
            if (SaveResourceToPath(node, path))
                saved = 1;
        }
        if (saved > 0)
            StatusMessage = $"Saved {saved} resource(s).";
        return saved;
    }

    public int SaveResourcesToDirectory(IEnumerable<AssemblyTreeNode> nodes, string directory)
    {
        Directory.CreateDirectory(directory);
        int saved = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes.Where(n => n.Kind == AssemblyNodeKind.Resource))
        {
            var resource = node.MetadataObject as Resource;
            var name = resource?.Name?.String ?? node.Name;
            var relative = name.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative))
                relative = "resource.bin";
            var candidate = relative;
            int suffix = 1;
            while (!usedNames.Add(candidate))
            {
                var ext = Path.GetExtension(relative);
                var stem = relative[..^ext.Length];
                candidate = stem + "." + suffix++ + ext;
            }
            var target = Path.Combine(directory, candidate);
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            if (SaveResourceToPath(node, target))
                saved++;
        }
        return saved;
    }

    private bool SaveResourceToPath(AssemblyTreeNode node, string path)
    {
        try
        {
            var resource = node.MetadataObject as Resource;
            if (resource is null)
                return false;
            byte[]? bytes = resource switch
            {
                EmbeddedResource embedded => embedded.CreateReader().ToArray(),
                _ => null,
            };
            if (bytes is null)
            {
                var linked = resource switch
                {
                    LinkedResource lr => lr.FileName?.String,
                    AssemblyLinkedResource alr => alr.Name?.String,
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(linked) && File.Exists(linked))
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.Copy(linked, path, overwrite: true);
                    return true;
                }
                StatusMessage = $"Resource '{resource.Name}' is not embedded and has no readable linked file.";
                return false;
            }
            var targetDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(targetDir))
                Directory.CreateDirectory(targetDir);
            File.WriteAllBytes(path, bytes);
            Output.Add($"Saved resource {resource.Name} to {path}", OutputLevel.Success, "Application");
            return true;
        }
        catch (Exception ex)
        {
            Output.Add($"Failed to save resource {node.DisplayName}: {ex.Message}", OutputLevel.Error, "Application");
            StatusMessage = $"Save resource failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> GoToEntryPointAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return false;
        MethodDef? entryPoint;
        try { entryPoint = assembly.Module.EntryPoint; }
        catch { entryPoint = null; }
        return await GoToSpecialMethodAsync(assembly, entryPoint, "entry point");
    }

    public async Task<bool> GoToGlobalCctorAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return false;
        MethodDef? cctor;
        try { cctor = assembly.Module.GlobalType?.FindStaticConstructor(); }
        catch { cctor = null; }
        return await GoToSpecialMethodAsync(assembly, cctor, "global type constructor");
    }

    private async Task<bool> GoToSpecialMethodAsync(LoadedAssembly assembly, MethodDef? method, string description)
    {
        if (method is null)
        {
            StatusMessage = $"{assembly.Name} has no {description}.";
            return false;
        }
        int token = unchecked((int)method.MDToken.Raw);
        var node = assembly.FindNodeByToken(token) ?? AssemblyTreeLookup.FindNodeByToken(assembly, token);
        if (node is null)
        {
            foreach (var candidate in assembly.EnumerateAllNodes())
            {
                if (ReferenceEquals(candidate.MetadataObject, method) ||
                    (candidate.Token == token && candidate.Kind != AssemblyNodeKind.Namespace))
                {
                    node = candidate;
                    break;
                }
            }
        }
        if (node is null)
        {
            StatusMessage = $"Could not find the {description} node for {method.FullName}.";
            return false;
        }
        Explorer.SelectNode(node);
        await OpenEntityAsync(assembly, node, SelectedLanguage);
        StatusMessage = $"Opened {description}: {method.FullName}";
        return true;
    }

    /// <summary>Follows a generated Resources accessor to its embedded resource element node.</summary>
    public async Task<bool> GoToResourceAsync(LoadedAssembly? assembly, ResourceAccessorTarget? target)
    {
        if (assembly is null || target is null)
            return false;
        var nodes = assembly.EnumerateAllNodes().Where(n => n.Kind == AssemblyNodeKind.Resource).ToList();
        AssemblyTreeNode? elementNode = null;
        foreach (var candidate in nodes)
        {
            if (candidate.MetadataObject is not ResourceElementRef elementRef)
                continue;
            if (!string.Equals(elementRef.ResourceName, target.ResourcesFilename, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(elementRef.ResourceName, target.ResourcesFilename, StringComparison.Ordinal))
                continue;
            if (string.Equals(elementRef.ElementName, target.ResourceName, StringComparison.Ordinal) ||
                string.Equals(elementRef.ElementName, target.ResourceName, StringComparison.OrdinalIgnoreCase))
            {
                elementNode = candidate;
                break;
            }
            try
            {
                if (string.Equals(Uri.UnescapeDataString(elementRef.ElementName), target.ResourceName, StringComparison.Ordinal))
                {
                    elementNode = candidate;
                    break;
                }
            }
            catch { }
        }
        elementNode ??= nodes.FirstOrDefault(n =>
            n.MetadataObject is not ResourceElementRef &&
            (string.Equals(n.Name, target.ResourcesFilename, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(n.FullName, target.ResourcesFilename, StringComparison.OrdinalIgnoreCase)));
        if (elementNode is null)
        {
            StatusMessage = $"Resource element '{target.ResourcesFilename}' / '{target.ResourceName}' was not found in {assembly.Name}.";
            return false;
        }
        Explorer.SelectNode(elementNode);
        await OpenResourceAsync(assembly, elementNode, recordHistory: true);
        StatusMessage = $"Opened resource {target.ResourcesFilename} / {target.ResourceName}";
        return true;
    }

    public async Task<bool> GoToResourceAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return false;
        var names = assembly.Module.Resources.Select(r => r.Name?.String ?? "").Where(n => n.Length > 0).ToList();
        if (names.Count == 0)
        {
            StatusMessage = $"{assembly.Name} has no resources.";
            return false;
        }
        var input = names.Count == 1
            ? names[0]
            : await _dialogs.PromptAsync("Go to Resource", "Resource name (available: " + string.Join(", ", names.Take(8)) + (names.Count > 8 ? ", …" : "") + "):", names[0]);
        if (string.IsNullOrWhiteSpace(input))
            return false;
        var target = names.FirstOrDefault(n => string.Equals(n, input.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.Contains(input.Trim(), StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            StatusMessage = $"Resource '{input}' was not found in {assembly.Name}.";
            return false;
        }
        var node = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && string.Equals(n.Name, target, StringComparison.Ordinal));
        if (node is null)
        {
            StatusMessage = $"Resource node '{target}' was not found.";
            return false;
        }
        Explorer.SelectNode(node);
        await OpenResourceAsync(assembly, node, recordHistory: true);
        return true;
    }

    public Task ResolveReferenceNodeAsync(AssemblyTreeNode node) => SelectReferenceTargetAsync(node);

    /// <summary>Resolves an AssemblyRef/ModuleRef reference, loading it from search paths when available.</summary>
    private async Task SelectReferenceTargetAsync(AssemblyTreeNode node)
    {
        string? targetName = node.MetadataObject switch
        {
            AssemblyRef assemblyRef => assemblyRef.Name?.String,
            ModuleRef moduleRef => moduleRef.Name?.String,
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(targetName))
        {
            StatusMessage = node.Detail ?? node.DisplayName;
            return;
        }
        var target = Workspace.Assemblies.FirstOrDefault(a =>
            string.Equals(a.Name, targetName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.ModuleName, targetName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            var path = FindAssemblyOnSearchPath(targetName!);
            if (path is not null && await OpenAssemblyAsync(path, showErrors: false))
                target = Workspace.FindByPath(path);
        }
        if (target is not null)
        {
            Explorer.SelectNodeIfLoaded(target.Tree);
            StatusMessage = $"Selected {target.DisplayName}";
            return;
        }
        // If a TypeRef points into the unresolved assembly, load it and open the referenced type.
        StatusMessage = $"Assembly reference '{targetName}' is not loaded and was not found on the search path.";
        Output.Add(StatusMessage, OutputLevel.Warning, "Application");
    }

    private string? FindAssemblyOnSearchPath(string assemblyName)
    {
        var fileName = assemblyName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || assemblyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? assemblyName
            : assemblyName + ".dll";
        var directories = new List<string>();
        directories.AddRange(Workspace.SearchDirectories);
        directories.AddRange(Workspace.Assemblies.Select(a => a.Directory));
        try
        {
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            {
                foreach (var tpaPath in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (string.Equals(Path.GetFileNameWithoutExtension(tpaPath), Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase))
                        return tpaPath;
                }
            }
        }
        catch { }
        foreach (var dir in directories.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
                return candidate;
            var exe = Path.Combine(dir, Path.GetFileNameWithoutExtension(fileName) + ".exe");
            if (File.Exists(exe))
                return exe;
        }
        return null;
    }

    /// <summary>Loads the assembly owning an unresolved TypeRef and returns its type node, if found.</summary>
    private async Task<AssemblyTreeNode?> ResolveTypeRefWithLoadAsync(AssemblyTreeNode node)
    {
        string? scopeAssembly = null;
        string? typeName = null;
        try
        {
            if (node.MetadataObject is TypeRef typeRef)
            {
                typeName = typeRef.FullName?.Replace('/', '.');
                scopeAssembly = typeRef.ResolutionScope switch
                {
                    AssemblyRef ar => ar.Name?.String,
                    ModuleRef mr => mr.Name?.String,
                    _ => null,
                };
            }
            else if (node.MetadataObject is TypeDef td)
            {
                return node;
            }
        }
        catch { }
        if (string.IsNullOrWhiteSpace(scopeAssembly))
            return null;
        var assembly = Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Name, scopeAssembly, StringComparison.OrdinalIgnoreCase));
        if (assembly is null)
        {
            var path = FindAssemblyOnSearchPath(scopeAssembly!);
            if (path is null)
                return null;
            if (!await OpenAssemblyAsync(path, showErrors: false))
                return null;
            assembly = Workspace.FindByPath(path);
        }
        if (assembly is null || string.IsNullOrWhiteSpace(typeName))
            return null;
        try
        {
            var typeDef = assembly.Module.GetTypes().FirstOrDefault(t =>
                string.Equals(t.FullName, typeName, StringComparison.Ordinal));
            if (typeDef is not null)
                return assembly.FindNodeByToken((int)typeDef.MDToken.Raw) ?? AssemblyTreeLookup.FindNodeByToken(assembly, (int)typeDef.MDToken.Raw);
        }
        catch { }
        return null;
    }
}
