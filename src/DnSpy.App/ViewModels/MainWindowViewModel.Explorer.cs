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
                Output.Add(string.Format(Localization.T("Could not open {0}: {1}"), node.DisplayName, ex.Message), OutputLevel.Warning, "Application");
            }
        }
        if (opened > 1)
            StatusMessage = string.Format(Localization.T("Opened {0} selected node(s)."), opened);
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
            StatusMessage = string.Format(Localization.T("Deleted {0} selected node(s)."), deleted);
        return deleted;
    }

    public async Task<bool> CloseSelectedAssembliesAsync()
    {
        var assemblies = Explorer.GetSelectedNodes()
            .Where(n => n.Node.Kind == AssemblyNodeKind.Assembly)
            .Select(n => n.Node.Assembly)
            .Distinct()
            .ToList();
        if (assemblies.Count == 0)
        {
            StatusMessage = Localization.T("Select one or more assemblies to close.");
            return false;
        }
        var docs = AllDocuments.Where(d => assemblies.Contains(d.Assembly)).ToList();
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(docs, assemblies))
            return false;
        foreach (var assembly in assemblies)
        {
            if (Workspace.Assemblies.Contains(assembly))
                UnloadAssembly(assembly);
        }
        StatusMessage = string.Format(Localization.T("Closed {0} selected assembly(s)."), assemblies.Count);
        return true;
    }

    public void CloseSelectedAssemblies()
    {
        var assemblies = Explorer.GetSelectedNodes()
            .Where(n => n.Node.Kind == AssemblyNodeKind.Assembly)
            .Select(n => n.Node.Assembly)
            .Distinct()
            .ToList();
        if (assemblies.Count == 0)
        {
            StatusMessage = Localization.T("Select one or more assemblies to close.");
            return;
        }
        if (assemblies.Any(a => IsAssemblyModified(a) || AllDocuments.Any(d => ReferenceEquals(d.Assembly, a) && d.IsModified)))
            _ = CloseSelectedAssembliesAsync();
        else
        {
            foreach (var assembly in assemblies)
                UnloadAssembly(assembly);
            StatusMessage = string.Format(Localization.T("Closed {0} selected assembly(s)."), assemblies.Count);
        }
    }

    /// <summary>Saves resource data for selected nodes (baseline deserialized/raw scope semantics).</summary>
    public async Task<int> SaveResourcesAsync(IEnumerable<AssemblyTreeNode> nodes)
    {
        var list = nodes.ToList();
        if (list.Count == 0)
        {
            StatusMessage = Localization.T("Select one or more resources to save.");
            return 0;
        }
        var data = CollectResourceSaveData(list, raw: false);
        return await SaveResourceDataInteractiveAsync(data, raw: false, useSubDirectories: false, null);
    }

    public int SaveResourcesToDirectory(IEnumerable<AssemblyTreeNode> nodes, string directory)
    {
        Directory.CreateDirectory(directory);
        var data = CollectResourceSaveData(nodes, raw: false);
        return ResourceOperations.SaveResourceData(data, directory, useSubDirectories: false).Count;
    }

    public int SaveRawResourcesToDirectory(IEnumerable<AssemblyTreeNode> nodes, string directory)
    {
        Directory.CreateDirectory(directory);
        var data = CollectResourceSaveData(nodes, raw: true);
        return ResourceOperations.SaveResourceData(data, directory, useSubDirectories: false).Count;
    }

    public async Task<bool> GoToEntryPointAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return false;
        MethodDef? entryPoint;
        try { entryPoint = assembly.Module.EntryPoint; }
        catch { entryPoint = null; }
        return await GoToSpecialMethodAsync(assembly, entryPoint, Localization.T("entry point"));
    }

    public async Task<bool> GoToGlobalCctorAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return false;
        MethodDef? cctor;
        try { cctor = assembly.Module.GlobalType?.FindStaticConstructor(); }
        catch { cctor = null; }
        return await GoToSpecialMethodAsync(assembly, cctor, Localization.T("global type constructor"));
    }

    private async Task<bool> GoToSpecialMethodAsync(LoadedAssembly assembly, MethodDef? method, string description)
    {
        if (method is null)
        {
            StatusMessage = string.Format(Localization.T("{0} has no {1}."), assembly.Name, description);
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
            StatusMessage = string.Format(Localization.T("Could not find the {0} node for {1}."), description, method.FullName);
            return false;
        }
        Explorer.SelectNode(node);
        await OpenEntityAsync(assembly, node, SelectedLanguage);
        StatusMessage = string.Format(Localization.T("Opened {0}: {1}"), description, method.FullName);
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
            StatusMessage = string.Format(Localization.T("Resource element '{0}' / '{1}' was not found in {2}."), target.ResourcesFilename, target.ResourceName, assembly.Name);
            return false;
        }
        Explorer.SelectNode(elementNode);
        await OpenResourceAsync(assembly, elementNode, recordHistory: true);
        StatusMessage = string.Format(Localization.T("Opened resource {0} / {1}"), target.ResourcesFilename, target.ResourceName);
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
            StatusMessage = string.Format(Localization.T("{0} has no resources."), assembly.Name);
            return false;
        }
        var input = names.Count == 1
            ? names[0]
            : await _dialogs.PromptAsync(Localization.T("Go to Resource"), string.Format(Localization.T("Resource name (available: {0}{1}):"), string.Join(", ", names.Take(8)), names.Count > 8 ? ", …" : ""), names[0]);
        if (string.IsNullOrWhiteSpace(input))
            return false;
        var target = names.FirstOrDefault(n => string.Equals(n, input.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.Contains(input.Trim(), StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            StatusMessage = string.Format(Localization.T("Resource '{0}' was not found in {1}."), input, assembly.Name);
            return false;
        }
        var node = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && string.Equals(n.Name, target, StringComparison.Ordinal));
        if (node is null)
        {
            StatusMessage = string.Format(Localization.T("Resource node '{0}' was not found."), target);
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
            StatusMessage = string.Format(Localization.T("Selected {0}"), target.DisplayName);
            return;
        }
        // If a TypeRef points into the unresolved assembly, load it and open the referenced type.
        StatusMessage = string.Format(Localization.T("Assembly reference '{0}' is not loaded and was not found on the search path."), targetName);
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
