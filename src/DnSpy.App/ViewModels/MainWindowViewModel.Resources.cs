using System.Text;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Opens the specialized edit dialog for a resource element node (set by MainWindow).</summary>
    public Func<AssemblyTreeNode, Task<bool>>? EditResourceElementDialogHandler { get; set; }
    /// <summary>Opens the Create ImageListStreamer dialog for a target node (set by MainWindow).</summary>
    public Func<AssemblyTreeNode?, Task<bool>>? CreateImageListResourceDialogHandler { get; set; }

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

    private static ModuleDef ResolveResourceModule(AssemblyTreeNode node)
    {
        var assembly = node.Assembly;
        var module = node.Module ?? assembly.GetModuleForNode(node) ?? assembly.Module;
        if (assembly.GetModuleIndex(module) >= 0)
            return module;
        string? name = null;
        try { name = module.Name?.String; } catch { }
        return (name is not null ? assembly.FindModule(name) : null) ?? assembly.Module;
    }

    private static (LoadedAssembly Assembly, ModuleDef Module, string? ResourceName) ResolveResourceInfo(AssemblyTreeNode? node)
    {
        if (node is null)
            throw new InvalidOperationException(Localization.T("No assembly is selected."));
        var module = ResolveResourceModule(node);
        if (node.MetadataObject is ResourceElementRef element)
            return (node.Assembly, module, element.ResourceName);
        if (node.MetadataObject is Resource resource)
            return (node.Assembly, module, resource.Name?.String);
        if (node.Parent is { MetadataObject: Resource parentResource })
            return (node.Assembly, module, parentResource.Name?.String);
        return (node.Assembly, module, null);
    }

    private void ApplyResourceMutation(LoadedAssembly assembly, MetadataEditResult result, AssemblyTreeNode? selectionNode, string description)
    {
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Resource edit failed.");
            Output.Add(string.Format(Localization.T("{0} failed: {1}"), description, error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("{0} failed: {1}"), description, error);
            return;
        }
        var beforeBytes = MetadataEditor.CaptureSnapshot(assembly);
        CompleteMetadataEdit(assembly, result, new MetadataBeforeState(beforeBytes, assembly.HasInMemoryEdits, assembly.IsDirty, MetadataEditor.CaptureAssemblySnapshot(assembly)), description, DescribeNode(selectionNode));
    }

    /// <summary>Creates the view model for editing .resources elements of the selected resource.</summary>
    public ResourceElementEditorViewModel? CreateResourceElementEditorModel(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return null;
        var (assembly, module, resourceName) = ResolveResourceInfo(node);
        if (resourceName is null)
            return null;
        return new ResourceElementEditorViewModel(assembly, resourceName, targetModule: module);
    }

    /// <summary>Creates a view model for a new .resources container.</summary>
    public ResourceElementEditorViewModel? CreateNewResourceElementEditorModel(AssemblyTreeNode? node = null, string resourceName = "my.resources")
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return null;
        return new ResourceElementEditorViewModel(node.Assembly, null, resourceName, ResolveResourceModule(node));
    }

    /// <summary>Applies resource element changes and refreshes explorer documents/history.</summary>
    public bool ApplyResourceElementEditor(ResourceElementEditorViewModel viewModel, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var assembly = viewModel.Assembly;
        var targetModuleName = viewModel.TargetModule.Name?.String;
        var beforeBytes = MetadataEditor.CaptureSnapshot(assembly, viewModel.TargetModule);
        var before = new MetadataBeforeState(beforeBytes, assembly.HasInMemoryEdits, assembly.IsDirty, MetadataEditor.CaptureAssemblySnapshot(assembly));
        var result = viewModel.Save();
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Resource element edit failed.");
            Output.Add(error, OutputLevel.Error);
            StatusMessage = error;
            return false;
        }
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        var afterSnapshot = MetadataEditor.CaptureAssemblySnapshot(assembly);
        var node = assembly.Tree;
        if (result.FullName is not null)
        {
            var moduleNode = assembly.Tree.GetChildren().FirstOrDefault(n =>
                n.Category == AssemblyNodeCategory.Module &&
                n.MetadataObject is ModuleDef md &&
                string.Equals(md.Name?.String, targetModuleName, StringComparison.Ordinal)) ?? assembly.Tree;
            var resourcesFolder = moduleNode.GetChildren().FirstOrDefault(n => n.FullName == "Resources");
            node = resourcesFolder?.GetChildren().FirstOrDefault(n => string.Equals(n.FullName, result.FullName, StringComparison.Ordinal))
                ?? resourcesFolder ?? assembly.Tree;
        }
        Explorer.ReplaceAssembly(assembly, node);
        PushMetadataHistory(assembly, new MetadataHistoryEntry
        {
            BeforeBytes = before.Bytes,
            AfterBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly),
            BeforeHadInMemoryEdits = before.HadInMemoryEdits,
            BeforeWasDirty = before.WasDirty,
            BeforeSnapshot = before.Snapshot,
            AfterSnapshot = afterSnapshot,
            Description = description ?? string.Format(Localization.T("Edited resource elements of '{0}'"), result.FullName),
            BeforeSelection = null,
            AfterSelection = DescribeNode(node),
        });
        var message = string.Format(Localization.T("{0} in {1}. Save the assembly to persist the change."), description ?? Localization.T("Edited resource elements"), assembly.Name);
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
            StatusMessage = Localization.T("Select a resource element first.");
            return Task.FromResult(false);
        }
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var result = _metadataEditor.DeleteResourceElement(assembly, element.ResourceName, element.ElementName, ResolveResourceModule(node));
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Delete resource element failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Delete resource element failed: {0}"), result.Error);
            return Task.FromResult(false);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Deleted resource element '{0}'"), element.ElementName), DescribeNode(node));
        return Task.FromResult(true);
    }

    /// <summary>Ports baseline SerializedImageUtilities.CreateSerializedImage creation for bitmap/icon elements.</summary>
    public async Task<bool> CreateImageResourceVariantAsync(bool icon, bool stream, AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync(icon ? Localization.T("Create Icon Resource") : Localization.T("Create Bitmap Resource"));
        if (files is null || files.Length == 0)
            return false;
        var options = new List<ResourceElementOptions>();
        string? error = null;
        foreach (var file in files)
        {
            if (!File.Exists(file))
                continue;
            try
            {
                var element = SerializedImageUtilities.CreateSerializedImage(file);
                options.Add(element);
            }
            catch (Exception ex)
            {
                error ??= string.Format(Localization.T("Error reading files: {0}"), ex.Message);
            }
        }
        if (error is not null)
            await _dialogs.ShowMessageAsync(icon ? Localization.T("Create Icon Resource") : Localization.T("Create Bitmap Resource"), error, isError: true);
        if (options.Count == 0)
            return false;
        return CreateResourceElementsFromOptions(node, options, icon ? Localization.T("Created icon resource element(s)") : Localization.T("Created bitmap resource element(s)"));
    }

    public Task<bool> CreateBitmapResourceAsync(AssemblyTreeNode? node = null) => CreateImageResourceVariantAsync(icon: false, stream: false, node);
    public Task<bool> CreateIconResourceAsync(AssemblyTreeNode? node = null) => CreateImageResourceVariantAsync(icon: true, stream: false, node);

    /// <summary>Opens the Create ImageListStreamer dialog for the target node.</summary>
    public async Task<bool> CreateImageListStreamerResourceAsync(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return false;
        if (CreateImageListResourceDialogHandler is null)
        {
            StatusMessage = Localization.T("ImageListStreamer creation requires the UI dialog host.");
            return false;
        }
        return await CreateImageListResourceDialogHandler(node);
    }

    /// <summary>Creates an ImageListStreamer element from dialog/VM options.</summary>
    public bool ApplyImageListResource(ImageListSettingsViewModel settings, AssemblyTreeNode? node = null, string? description = null)
    {
        node ??= Explorer.SelectedNode?.Node ?? CurrentAssembly?.Tree;
        if (node is null)
            return false;
        var options = settings.BuildOptions(out var error);
        if (options is null)
        {
            var message = error ?? Localization.T("Invalid image list.");
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            return false;
        }
        return CreateResourceElementsFromOptions(node, new[] { options }, description ?? Localization.T("Created ImageListStreamer resource element"));
    }

    /// <summary>Applies specialized element settings (with baseline CheckCanUpdateData validation).</summary>
    public bool ApplyResourceElementSettings(AssemblyTreeNode node, ResourceElementOptions updated, string? description = null)
    {
        if (node.MetadataObject is not ResourceElementRef element)
        {
            StatusMessage = Localization.T("Select a resource element first.");
            return false;
        }
        var validation = ResourceOperations.ValidateElementUpdate(element.Options, updated);
        if (!string.IsNullOrEmpty(validation))
        {
            Output.Add(validation, OutputLevel.Error);
            StatusMessage = validation;
            return false;
        }
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var result = _metadataEditor.EditResourceElement(assembly, element.ResourceName, element.ElementName, updated, ResolveResourceModule(node));
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Resource element edit failed.");
            Output.Add(error, OutputLevel.Error);
            StatusMessage = error;
            return false;
        }
        CompleteMetadataEdit(assembly, result, before, description ?? string.Format(Localization.T("Edited resource element '{0}'"), element.ElementName), DescribeNode(node));
        return true;
    }

    /// <summary>Edits an ImageListStreamer element using dialog/VM options.</summary>
    public bool ApplyImageListResourceEdit(AssemblyTreeNode node, ImageListSettingsViewModel settings, string? description = null)
    {
        if (node.MetadataObject is not ResourceElementRef element)
        {
            StatusMessage = Localization.T("Select a resource element first.");
            return false;
        }
        var options = settings.BuildOptions(out var error);
        if (options is null)
        {
            var message = error ?? Localization.T("Invalid image list.");
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            return false;
        }
        options.Name = element.ElementName;
        return ApplyResourceElementSettings(node, options, description ?? string.Format(Localization.T("Edited ImageListStreamer element '{0}'"), element.ElementName));
    }

    private bool CreateResourceElementsFromOptions(AssemblyTreeNode node, IReadOnlyList<ResourceElementOptions> elements, string description)
    {
        if (elements.Count == 0)
            return false;
        var assembly = node.Assembly;
        var targetModule = ResolveResourceModule(node);
        var before = CaptureMetadataBefore(assembly);
        var (_, _, existingResourceName) = ResolveResourceInfo(node);
        bool addToExisting = existingResourceName is not null &&
            MetadataEditor.ReadResourceElements(assembly, existingResourceName, targetModule).Success;
        MetadataEditResult result;
        string? targetFullName = existingResourceName;
        if (addToExisting)
        {
            var read = MetadataEditor.ReadResourceElements(assembly, existingResourceName!, targetModule);
            var names = new HashSet<string>(read.Elements.Select(e => e.Name), StringComparer.Ordinal);
            MetadataEditResult? last = null;
            foreach (var rawElement in elements)
            {
                var element = rawElement.Clone();
                if (string.IsNullOrWhiteSpace(element.Name))
                    element.Name = "element";
                if (!names.Add(element.Name))
                {
                    var stem = Path.GetFileNameWithoutExtension(element.Name);
                    var ext = Path.GetExtension(element.Name);
                    string candidate;
                    int n = 1;
                    do
                    {
                        candidate = stem + "_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ext;
                        n++;
                    } while (!names.Add(candidate));
                    element.Name = candidate;
                }
                last = _metadataEditor.CreateResourceElement(assembly, existingResourceName!, element, targetModule);
                if (!last.Success)
                {
                    var error = last.Error ?? Localization.T("Resource element creation failed.");
                    Output.Add(error, OutputLevel.Error);
                    StatusMessage = error;
                    return false;
                }
            }
            result = last ?? MetadataEditResult.Ok(fullName: existingResourceName);
        }
        else
        {
            var baseName = elements[0].Name ?? "my.resources";
            if (node.MetadataObject is Resource r)
                baseName = r.Name?.String ?? baseName;
            var resourceName = Path.GetFileNameWithoutExtension(baseName);
            if (string.IsNullOrWhiteSpace(resourceName))
                resourceName = "my";
            var candidate = resourceName + ".resources";
            var existingNames = targetModule.Resources.Select(r => r.Name?.String ?? "").ToHashSet(StringComparer.Ordinal);
            if (existingNames.Contains(candidate))
            {
                int n = 1;
                string stem = resourceName;
                do { candidate = stem + "." + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".resources"; n++; }
                while (existingNames.Contains(candidate));
            }
            result = _metadataEditor.CreateResource(assembly, new ResourceOptions
            {
                Kind = MetadataResourceKind.Embedded,
                Name = candidate,
                Attributes = ManifestResourceAttributes.Public,
                Elements = elements.Select(e => e.Clone()).ToList(),
            }, targetModule);
            targetFullName = candidate;
        }
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Resource creation failed.");
            Output.Add(error, OutputLevel.Error);
            StatusMessage = error;
            return false;
        }
        CompleteMetadataEdit(assembly, result, before, description, DescribeNode(node));
        var message = string.Format(Localization.T("{0} in {1}. Save the assembly to persist the change."), description, assembly.Name);
        Output.Add(message, OutputLevel.Success);
        StatusMessage = message;
        return true;
    }

    /// <summary>Opens the edit-resource-element dialog for a node.</summary>
    public async Task<bool> RequestEditResourceElementAsync(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node?.MetadataObject is not ResourceElementRef)
            return false;
        if (EditResourceElementDialogHandler is null)
        {
            StatusMessage = Localization.T("Resource element editing requires the UI dialog host.");
            return false;
        }
        return await EditResourceElementDialogHandler(node);
    }

    public async Task<bool> CreateByteArrayOrStreamElementAsync(bool stream, AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync(stream ? Localization.T("Create Stream Resource Element") : Localization.T("Create ByteArray Resource Element"));
        if (files is null || files.Length == 0)
            return false;
        var options = new List<ResourceElementOptions>();
        foreach (var file in files)
        {
            if (!File.Exists(file))
                continue;
            options.Add(new ResourceElementOptions
            {
                Name = Path.GetFileName(file),
                Type = stream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
                Data = await File.ReadAllBytesAsync(file),
            });
        }
        if (options.Count == 0)
            return false;
        return CreateResourceElementsFromOptions(node, options, stream ? Localization.T("Created stream resource element(s)") : Localization.T("Created ByteArray resource element(s)"));
    }

    public Task<bool> CreateByteArrayResourceElementAsync(AssemblyTreeNode? node = null) => CreateByteArrayOrStreamElementAsync(stream: false, node);
    public Task<bool> CreateStreamResourceElementAsync(AssemblyTreeNode? node = null) => CreateByteArrayOrStreamElementAsync(stream: true, node);

    public async Task<bool> CreateMultiFileResourceAsync(AssemblyTreeNode? node = null)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return false;
        var files = await _dialogs.PickFilesAsync(Localization.T("Create Multi-File Resource"));
        if (files is null || files.Length == 0)
            return false;
        var name = await _dialogs.PromptAsync(Localization.T("Create Multi-File Resource"), Localization.T("Resource name:"), "my.resources", "my.resources");
        if (string.IsNullOrWhiteSpace(name))
            name = "my.resources";
        name = name!.Trim();
        if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            name += ".resources";
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var result = ResourceOperations.CreateMultiFileResource(assembly, name, files, targetModule: ResolveResourceModule(node));
        if (!result.Success)
        {
            StatusMessage = string.Format(Localization.T("Create multi-file resource failed: {0}"), result.Error);
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Created multi-file resource '{0}'"), name), DescribeNode(node));
        return true;
    }

    private ResourceBamlDecompiler BamlSaveDecompiler => TryDecompileBamlForSave;

    private bool TryDecompileBamlForSave(LoadedAssembly assembly, string resourceName, string elementName, byte[] bamlBytes, out string? xaml, out string? outputName)
    {
        xaml = null;
        outputName = null;
        var ext = _extensionHost.Get<IBamlDecompilerExtension>();
        if (ext is null)
            return false;
        ApplyBamlExtensionOptions(_settingsService.Current);
        var options = BuildBamlDecompilationOptions();
        var module = assembly.Modules.FirstOrDefault(m => m.Resources.Any(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal)))
            ?? assembly.Modules.FirstOrDefault(m => m.Resources.Any(r => string.Equals(r.Name?.String, resourceName, StringComparison.OrdinalIgnoreCase)));
        try
        {
            var result = ext is DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension concrete
                ? concrete.DecompileBytesForModule(bamlBytes, assembly, module, options)
                : ext.DecompileBytes(bamlBytes, assembly);
            if (!result.Success || string.IsNullOrWhiteSpace(result.Xaml))
                return false;
            xaml = result.Xaml;
            outputName = ConvertBamlSaveName(elementName, _settingsService.Current.BamlDisassembleBaml);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ConvertBamlSaveName(string elementName, bool disassemble)
    {
        var name = string.IsNullOrEmpty(elementName) ? "resource.baml" : elementName;
        string otherExt = disassemble ? ".xaml" : ".baml";
        string targetExt = disassemble ? ".baml" : ".xaml";
        if (name.EndsWith(otherExt, StringComparison.OrdinalIgnoreCase))
            return name[..^otherExt.Length] + targetExt;
        if (name.EndsWith(targetExt, StringComparison.OrdinalIgnoreCase))
            return name;
        return name + targetExt;
    }

    private IReadOnlyList<ResourceSaveData> CollectResourceSaveData(AssemblyTreeNode node, bool raw)
    {
        var assembly = node.Assembly;
        var module = ResolveResourceModule(node);
        var data = new List<ResourceSaveData>();
        if (node.MetadataObject is ResourceElementRef element)
        {
            var saved = ResourceOperations.GetElementSaveData(assembly, element.ResourceName, element.Options, raw, BamlSaveDecompiler);
            data.Add(new ResourceSaveData(saved.OutputName, saved.Data));
            return data;
        }
        if (node.MetadataObject is Resource resource)
        {
            if (resource.Name?.String is { } name)
                data.AddRange(ResourceOperations.GetResourceSaveData(assembly, name, raw, BamlSaveDecompiler, module));
            return data;
        }
        if (node.FullName == "Resources" || node.Kind == AssemblyNodeKind.Folder)
        {
            foreach (var r in module.Resources)
            {
                if (r.Name?.String is { } name)
                    data.AddRange(ResourceOperations.GetResourceSaveData(assembly, name, raw, BamlSaveDecompiler, module));
            }
            return data;
        }
        if (node.Kind == AssemblyNodeKind.Assembly)
        {
            foreach (var m in assembly.Modules)
            {
                foreach (var r in m.Resources)
                {
                    if (r.Name?.String is { } name)
                        data.AddRange(ResourceOperations.GetResourceSaveData(assembly, name, raw, BamlSaveDecompiler, m));
                }
            }
        }
        return data;
    }

    private IReadOnlyList<ResourceSaveData> CollectResourceSaveData(IEnumerable<AssemblyTreeNode> nodes, bool raw)
    {
        var data = new List<ResourceSaveData>();
        foreach (var node in nodes.Distinct())
        {
            if (node.Kind == AssemblyNodeKind.Resource || node.FullName == "Resources" || node.Kind == AssemblyNodeKind.Assembly)
                data.AddRange(CollectResourceSaveData(node, raw));
        }
        return data;
    }

    private async Task<int> SaveResourceDataInteractiveAsync(IReadOnlyList<ResourceSaveData> data, bool raw, bool useSubDirectories, string? nodeName)
    {
        if (data.Count == 0)
        {
            StatusMessage = Localization.T("No resources to save.");
            return 0;
        }
        if (data.Count == 1)
        {
            var item = data[0];
            var suggested = ResourceOperations.GetSuggestedFileName(item.Name);
            if (string.IsNullOrWhiteSpace(suggested))
                suggested = "resource.bin";
            var ext = Path.GetExtension(suggested);
            if (string.IsNullOrEmpty(ext))
                ext = ".bin";
            var path = await _dialogs.PickSaveFileAsync(raw ? Localization.T("Save Raw Resource") : Localization.T("Save Resource"), suggested, ext);
            if (string.IsNullOrWhiteSpace(path))
                return 0;
            try
            {
                var full = Path.GetFullPath(path);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(full, item.Data);
                Output.Add(string.Format(Localization.T("Saved resource {0} to {1}"), item.Name, full), OutputLevel.Success);
                StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), item.Name, full);
                return 1;
            }
            catch (Exception ex)
            {
                Output.Add(string.Format(Localization.T("Save resource failed: {0}"), ex.Message), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Save resource failed: {0}"), ex.Message);
                return 0;
            }
        }
        var folder = await _dialogs.PickFolderAsync(useSubDirectories ? Localization.T("Save Resources (subdirectories)") : Localization.T("Save Resources"));
        if (string.IsNullOrWhiteSpace(folder))
            return 0;
        try
        {
            var files = await Task.Run(() => ResourceOperations.SaveResourceData(data, folder!, useSubDirectories));
            Output.Add(string.Format(Localization.T("Saved {0} resource file(s) to {1}"), files.Count, folder), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Saved {0} resource file(s) to {1}"), files.Count, folder);
            return files.Count;
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Save resources failed: {0}"), ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Save resources failed: {0}"), ex.Message);
            return 0;
        }
    }

    public async Task<int> SaveResourcesAsync(AssemblyTreeNode? node = null, bool raw = false, bool useSubDirectories = false)
    {
        node ??= Explorer.SelectedNode?.Node;
        if (node is null)
            return 0;
        var data = CollectResourceSaveData(node, raw);
        return await SaveResourceDataInteractiveAsync(data, raw, useSubDirectories, node.Name);
    }

    public Task<int> SaveResourceAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: false, useSubDirectories: false);
    public Task<int> SaveResourcesWithSubdirectoriesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: false, useSubDirectories: true);
    public Task<int> SaveRawResourceAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: false);
    public Task<int> SaveRawResourcesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: false);
    public Task<int> SaveRawResourcesWithSubdirectoriesAsync(AssemblyTreeNode? node = null) => SaveResourcesAsync(node, raw: true, useSubDirectories: true);

    /// <summary>Saves a resource/BAML preview document using the node's deserialized resource data.</summary>
    public async Task<int> SaveResourceDocumentAsync(CodeDocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc?.Node is null)
            return 0;
        if (doc.Kind == CodeDocumentKind.Baml)
        {
            var suggested = GetBamlSaveFilename(doc);
            var ext = Path.GetExtension(suggested);
            if (doc.BamlDisassemble)
            {
                if (!TryGetRawBamlDocumentBytes(doc, out var rawBytes))
                {
                    Output.Add(Localization.T("BAML decompilation failed."), OutputLevel.Error);
                    StatusMessage = Localization.T("BAML decompilation failed.");
                    return 0;
                }
                var rawPath = await _dialogs.PickSaveFileAsync(Localization.T("Save BAML"),
                    suggested, string.IsNullOrEmpty(ext) ? ".baml" : ext);
                if (string.IsNullOrWhiteSpace(rawPath))
                    return 0;
                try
                {
                    await File.WriteAllBytesAsync(rawPath, rawBytes);
                    Output.Add(string.Format(Localization.T("Saved code to {0}"), rawPath), OutputLevel.Success);
                    StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), suggested, rawPath);
                    return 1;
                }
                catch (Exception ex)
                {
                    Output.Add(string.Format(Localization.T("Save BAML failed: {0}"), ex.Message), OutputLevel.Error);
                    StatusMessage = string.Format(Localization.T("Save BAML failed: {0}"), ex.Message);
                    return 0;
                }
            }
            var path = await _dialogs.PickSaveFileAsync(Localization.T("Save XAML"),
                suggested, string.IsNullOrEmpty(ext) ? ".xaml" : ext);
            if (string.IsNullOrWhiteSpace(path))
                return 0;
            try
            {
                await File.WriteAllTextAsync(path, doc.Text);
                doc.MarkCodeSaved();
                Output.Add(string.Format(Localization.T("Saved BAML preview to {0}"), path), OutputLevel.Success);
                StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), suggested, path);
                return 1;
            }
            catch (Exception ex)
            {
                Output.Add(string.Format(Localization.T("Save BAML failed: {0}"), ex.Message), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Save BAML failed: {0}"), ex.Message);
                return 0;
            }
        }
        return await SaveResourcesAsync(doc.Node, raw: false, useSubDirectories: false);
    }

    private static bool TryGetRawBamlDocumentBytes(CodeDocumentViewModel doc, out byte[] bytes)
    {
        if (doc.BamlRawBytes is { Length: > 0 } raw)
        {
            bytes = (byte[])raw.Clone();
            return true;
        }
        if (doc.Node?.MetadataObject is ResourceElementRef element && element.Options.Data is { Length: > 0 } elementData)
        {
            bytes = (byte[])elementData.Clone();
            return true;
        }
        if (doc.Node?.MetadataObject is Resource resource && resource is dnlib.DotNet.EmbeddedResource embedded)
        {
            try
            {
                bytes = embedded.CreateReader().ToArray();
                return bytes.Length > 0;
            }
            catch
            {
            }
        }
        bytes = Array.Empty<byte>();
        return false;
    }
}
