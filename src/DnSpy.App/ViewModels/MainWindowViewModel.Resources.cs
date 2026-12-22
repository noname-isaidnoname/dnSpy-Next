using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private AssemblyTreeNode? ResolveResourceTargetNode(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return null;
        if (node.MetadataObject is Resource or ResourceElementRef)
            return node;
        if (node.Kind == AssemblyNodeKind.Resource || node.FullName == "Resources")
            return node;
        if (node.Parent is { Kind: AssemblyNodeKind.Resource } parent)
            return parent;
        return node;
    }

    private static (LoadedAssembly Assembly, string? ResourceName) ResolveResourceInfo(AssemblyTreeNode? node)
    {
        if (node is null)
            throw new InvalidOperationException("No assembly is selected.");
        if (node.MetadataObject is ResourceElementRef element)
            return (node.Assembly, element.ResourceName);
        if (node.MetadataObject is Resource resource)
            return (node.Assembly, resource.Name?.String);
        if (node.Parent is { MetadataObject: Resource parentResource })
            return (node.Assembly, parentResource.Name?.String);
        return (node.Assembly, null);
    }

    private void ApplyResourceMutation(LoadedAssembly assembly, MetadataEditResult result, AssemblyTreeNode? selectionNode, string description)
    {
        if (!result.Success)
        {
            var error = result.Error ?? "Resource edit failed.";
            Output.Add($"{description} failed: {error}", OutputLevel.Error);
            StatusMessage = $"{description} failed: {error}";
            return;
        }
        var beforeBytes = MetadataEditor.CaptureSnapshot(assembly);
        // CompleteMetadataEdit expects the pre-edit snapshot; capture before mutations in callers
        // would be ideal, but history still records the new state and clears stale docs/tree.
        CompleteMetadataEdit(assembly, result, new MetadataBeforeState(beforeBytes, assembly.HasInMemoryEdits, assembly.IsDirty), description, DescribeNode(selectionNode));
    }

    /// <summary>Creates the view model for editing .resources elements of the selected resource.</summary>
    public ResourceElementEditorViewModel? CreateResourceElementEditorModel(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return null;
        var (assembly, resourceName) = ResolveResourceInfo(node);
        if (resourceName is null)
            return null;
        return new ResourceElementEditorViewModel(assembly, resourceName);
    }

    /// <summary>Creates a view model for a new .resources container.</summary>
    public ResourceElementEditorViewModel? CreateNewResourceElementEditorModel(AssemblyTreeNode? node = null, string resourceName = "my.resources")
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return null;
        return new ResourceElementEditorViewModel(node.Assembly, null, resourceName);
    }

    /// <summary>Applies resource element changes and refreshes explorer documents/history.</summary>
    public bool ApplyResourceElementEditor(ResourceElementEditorViewModel viewModel, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var assembly = viewModel.Assembly;
        var beforeBytes = MetadataEditor.CaptureSnapshot(assembly);
        var before = new MetadataBeforeState(beforeBytes, assembly.HasInMemoryEdits, assembly.IsDirty);
        var result = viewModel.Save();
        if (!result.Success)
        {
            var error = result.Error ?? "Resource element edit failed.";
            Output.Add(error, OutputLevel.Error);
            StatusMessage = error;
            return false;
        }
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        var node = assembly.Tree;
        if (result.FullName is not null)
            node = assembly.Tree.GetChildren().FirstOrDefault(n => n.FullName == "Resources")?.GetChildren()
                .FirstOrDefault(n => string.Equals(n.FullName, result.FullName, StringComparison.Ordinal)) ?? assembly.Tree;
        Explorer.ReplaceAssembly(assembly, node);
        PushMetadataHistory(assembly, new MetadataHistoryEntry
        {
            BeforeBytes = before.Bytes,
            AfterBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly),
            BeforeHadInMemoryEdits = before.HadInMemoryEdits,
            BeforeWasDirty = before.WasDirty,
            Description = description ?? $"Edited resource elements of '{result.FullName}'",
            BeforeSelection = null,
            AfterSelection = DescribeNode(node),
        });
        var message = $"{(description ?? "Edited resource elements")} in {assembly.Name}. Save the assembly to persist the change.";
        Output.Add(message, OutputLevel.Success);
        StatusMessage = message;
        RaiseCommandStates();
        return true;
    }

    public Task<bool> DeleteResourceElementAsync(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node?.MetadataObject is not ResourceElementRef element)
        {
            StatusMessage = "Select a resource element first.";
            return Task.FromResult(false);
        }
        var assembly = node.Assembly;
        var before = new MetadataBeforeState(MetadataEditor.CaptureSnapshot(assembly), assembly.HasInMemoryEdits, assembly.IsDirty);
        var result = _metadataEditor.DeleteResourceElement(assembly, element.ResourceName, element.ElementName);
        if (!result.Success)
        {
            Output.Add($"Delete resource element failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Delete resource element failed: {result.Error}";
            return Task.FromResult(false);
        }
        CompleteMetadataEdit(assembly, result, before, $"Deleted resource element '{element.ElementName}'", DescribeNode(node));
        return Task.FromResult(true);
    }

    public async Task<bool> CreateImageResourceVariantAsync(bool icon, bool stream, AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync(icon ? "Create Icon Resource" : "Create Bitmap Resource");
        if (files is null || files.Length == 0)
            return false;
        var assembly = node.Assembly;
        var before = new MetadataBeforeState(MetadataEditor.CaptureSnapshot(assembly), assembly.HasInMemoryEdits, assembly.IsDirty);
        var (_, existingResourceName) = ResolveResourceInfo(node);
        bool addToExisting = existingResourceName is not null &&
            MetadataEditor.ReadResourceElements(assembly, existingResourceName).Success;
        string? lastError = null;
        int created = 0;
        foreach (var file in files)
        {
            if (!File.Exists(file))
                continue;
            var data = await File.ReadAllBytesAsync(file);
            MetadataEditResult result;
            if (addToExisting)
            {
                var elementName = Path.GetFileName(file);
                var read = MetadataEditor.ReadResourceElements(assembly, existingResourceName!);
                if (read.Success && read.Elements.Any(e => string.Equals(e.Name, elementName, StringComparison.Ordinal)))
                    elementName = Path.GetFileNameWithoutExtension(file) + "_" + Guid.NewGuid().ToString("N")[..4] + Path.GetExtension(file);
                result = await Task.Run(() => _metadataEditor.CreateResourceElement(assembly, existingResourceName!, new ResourceElementOptions
                {
                    Name = elementName,
                    Type = stream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
                    Data = data,
                }));
            }
            else
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                var resourceName = baseName + ".resources";
                var existingNames = assembly.Module.Resources.Select(r => r.Name?.String ?? "").ToHashSet(StringComparer.Ordinal);
                if (existingNames.Contains(resourceName))
                    resourceName = baseName + "." + Guid.NewGuid().ToString("N")[..6] + ".resources";
                result = await Task.Run(() => ResourceOperations.CreateImageResource(assembly, resourceName, Path.GetFileName(file), data, stream));
            }
            if (!result.Success)
            {
                lastError = result.Error;
                break;
            }
            created++;
        }
        if (created == 0)
        {
            StatusMessage = lastError ?? "No image resources were created.";
            return false;
        }
        var beforeFinal = new MetadataBeforeState(before.Bytes, before.HadInMemoryEdits, before.WasDirty);
        var afterResult = MetadataEditResult.Ok(fullName: addToExisting ? existingResourceName : assembly.Module.Resources.LastOrDefault()?.Name?.String);
        CompleteMetadataEdit(assembly, afterResult, beforeFinal, $"Created {created} {(icon ? "icon" : "bitmap")} resource element(s)", DescribeNode(node));
        return true;
    }

    public async Task<bool> CreateByteArrayOrStreamElementAsync(bool stream, AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync(stream ? "Create Stream Resource Element" : "Create ByteArray Resource Element");
        if (files is null || files.Length == 0)
            return false;
        var (assembly, resourceName) = ResolveResourceInfo(node);
        var before = new MetadataBeforeState(MetadataEditor.CaptureSnapshot(assembly), assembly.HasInMemoryEdits, assembly.IsDirty);
        if (string.IsNullOrEmpty(resourceName))
        {
            var name = await _dialogs.PromptAsync("Create Resource", "Resource name:", "my.resources", "my.resources");
            resourceName = string.IsNullOrWhiteSpace(name) ? "my.resources" : name!.Trim();
            if (!resourceName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
                resourceName += ".resources";
            var elements = new List<ResourceElementOptions>();
            foreach (var file in files)
            {
                if (!File.Exists(file))
                    continue;
                elements.Add(new ResourceElementOptions
                {
                    Name = Path.GetFileName(file),
                    Type = stream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
                    Data = await File.ReadAllBytesAsync(file),
                });
            }
            var create = _metadataEditor.CreateResource(assembly, new ResourceOptions
            {
                Kind = MetadataResourceKind.Embedded,
                Name = resourceName,
                Attributes = ManifestResourceAttributes.Public,
                Elements = elements,
            });
            if (!create.Success)
            {
                StatusMessage = $"Create resource failed: {create.Error}";
                return false;
            }
            CompleteMetadataEdit(assembly, create, before, $"Created resource '{resourceName}'", DescribeNode(node));
            return true;
        }
        MetadataEditResult? last = null;
        foreach (var file in files)
        {
            if (!File.Exists(file))
                continue;
            var data = await File.ReadAllBytesAsync(file);
            var elementName = Path.GetFileName(file);
            var read = MetadataEditor.ReadResourceElements(assembly, resourceName);
            if (read.Success && read.Elements.Any(e => string.Equals(e.Name, elementName, StringComparison.Ordinal)))
                elementName = Path.GetFileNameWithoutExtension(file) + "_" + Guid.NewGuid().ToString("N")[..4] + Path.GetExtension(file);
            last = _metadataEditor.CreateResourceElement(assembly, resourceName, new ResourceElementOptions
            {
                Name = elementName,
                Type = stream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
                Data = data,
            });
            if (!last.Success)
                break;
        }
        if (last is null || !last.Success)
        {
            StatusMessage = $"Create resource element failed: {last?.Error ?? "no files"}";
            return false;
        }
        CompleteMetadataEdit(assembly, last, before, $"Added element(s) to resource '{resourceName}'", DescribeNode(node));
        return true;
    }

    public Task<bool> CreateBitmapResourceAsync(AssemblyTreeNode? node = null) => CreateImageResourceVariantAsync(icon: false, stream: false, node);
    public Task<bool> CreateIconResourceAsync(AssemblyTreeNode? node = null) => CreateImageResourceVariantAsync(icon: true, stream: false, node);
    public Task<bool> CreateByteArrayResourceElementAsync(AssemblyTreeNode? node = null) => CreateByteArrayOrStreamElementAsync(stream: false, node);
    public Task<bool> CreateStreamResourceElementAsync(AssemblyTreeNode? node = null) => CreateByteArrayOrStreamElementAsync(stream: true, node);

    public async Task<bool> CreateMultiFileResourceAsync(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync("Create Multi-File Resource");
        if (files is null || files.Length == 0)
            return false;
        var name = await _dialogs.PromptAsync("Create Multi-File Resource", "Resource name:", "my.resources", "my.resources");
        if (string.IsNullOrWhiteSpace(name))
            return false;
        name = name!.Trim();
        if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            name += ".resources";
        var assembly = node.Assembly;
        var before = new MetadataBeforeState(MetadataEditor.CaptureSnapshot(assembly), assembly.HasInMemoryEdits, assembly.IsDirty);
        var result = ResourceOperations.CreateMultiFileResource(assembly, name, files);
        if (!result.Success)
        {
            StatusMessage = $"Create multi-file resource failed: {result.Error}";
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
        CompleteMetadataEdit(assembly, result, before, $"Created multi-file resource '{name}'", DescribeNode(node));
        return true;
    }

    public async Task<int> SaveResourcesAsync(AssemblyTreeNode? node = null, bool raw = false, bool useSubDirectories = false)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return 0;
        var assembly = node.Assembly;
        var names = new List<string>();
        switch (node.MetadataObject)
        {
            case ResourceElementRef element:
                names.Add(element.ResourceName);
                break;
            case Resource resource:
                if (resource.Name?.String is { } n)
                    names.Add(n);
                break;
            default:
                if (node.Kind == AssemblyNodeKind.Resource && !string.IsNullOrEmpty(node.Name))
                    names.Add(node.Name);
                else if (node.FullName == "Resources" || node.Kind == AssemblyNodeKind.Assembly || node.Kind == AssemblyNodeKind.Folder)
                    names.AddRange(assembly.Module.Resources.Select(r => r.Name?.String ?? "").Where(n => n.Length > 0));
                break;
        }
        names = names.Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            StatusMessage = "No resources to save.";
            return 0;
        }
        var folder = await _dialogs.PickFolderAsync(useSubDirectories ? "Save Resources (subdirectories)" : "Save Resources");
        if (string.IsNullOrWhiteSpace(folder))
            return 0;
        try
        {
            var files = await Task.Run(() => ResourceOperations.SaveResources(assembly, names, folder!, raw, useSubDirectories));
            Output.Add($"Saved {files.Count} resource file(s) to {folder}", OutputLevel.Success);
            StatusMessage = $"Saved {files.Count} resource file(s) to {folder}";
            return files.Count;
        }
        catch (Exception ex)
        {
            Output.Add($"Save resources failed: {ex.Message}", OutputLevel.Error);
            StatusMessage = $"Save resources failed: {ex.Message}";
            return 0;
        }
    }

    public Task<int> SaveResourceAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: false, useSubDirectories: false);
    public Task<int> SaveResourcesWithSubdirectoriesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: false, useSubDirectories: true);
    public Task<int> SaveRawResourceAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: false);
    public Task<int> SaveRawResourcesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: false);
    public Task<int> SaveRawResourcesWithSubdirectoriesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: true);
}
