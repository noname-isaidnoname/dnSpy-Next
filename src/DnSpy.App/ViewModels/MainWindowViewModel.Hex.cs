using System.Globalization;
using System.Text;
using dnlib.DotNet;
using DnSpy.App.Controls;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

/// <summary>Options used by the hex editor save command.</summary>
public sealed class HexSaveOptions
{
    public string? Directory { get; set; }
    public string? FileName { get; set; }
}

public sealed partial class MainWindowViewModel
{
    private int _hexBytesPerRow = 16;
    private bool _hexShowAscii = true;
    private bool _hexLowerCaseHex;
    private int _hexGroupSize = 4;
    private HexOffsetFormat _hexOffsetFormat = HexOffsetFormat.Hex;
    private HexValueFormat _hexValueFormat = HexValueFormat.Hex;
    private bool _hexInsertMode;
    private string _hexSearchStatus = string.Empty;

    public string HexSearchStatus
    {
        get => _hexSearchStatus;
        set => SetProperty(ref _hexSearchStatus, value ?? string.Empty);
    }

    public int HexBytesPerRow
    {
        get => _hexBytesPerRow;
        set => SetProperty(ref _hexBytesPerRow, value is 8 or 32 ? value : 16);
    }

    public bool HexShowAscii
    {
        get => _hexShowAscii;
        set => SetProperty(ref _hexShowAscii, value);
    }

    public bool HexLowerCaseHex
    {
        get => _hexLowerCaseHex;
        set => SetProperty(ref _hexLowerCaseHex, value);
    }

    public int HexGroupSize
    {
        get => _hexGroupSize;
        set => SetProperty(ref _hexGroupSize, value <= 0 ? 1 : Math.Min(64, value));
    }

    public int HexOffsetFormatIndex
    {
        get => (int)_hexOffsetFormat;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if ((int)_hexOffsetFormat == clamped)
                return;
            _hexOffsetFormat = (HexOffsetFormat)clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HexOffsetFormat));
        }
    }

    public HexOffsetFormat HexOffsetFormat
    {
        get => _hexOffsetFormat;
        set => HexOffsetFormatIndex = (int)value;
    }

    public int HexValueFormatIndex
    {
        get => (int)_hexValueFormat;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if ((int)_hexValueFormat == clamped)
                return;
            _hexValueFormat = (HexValueFormat)clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HexValueFormat));
        }
    }

    public HexValueFormat HexValueFormat
    {
        get => _hexValueFormat;
        set => HexValueFormatIndex = (int)value;
    }

    public bool HexInsertMode
    {
        get => _hexInsertMode;
        set => SetProperty(ref _hexInsertMode, value);
    }

    public IReadOnlyList<string> HexBytesPerRowItems { get; } = new[] { "8", "16", "32" };
    public IReadOnlyList<string> HexOffsetFormatItems { get; } = new[] { "Hex", "Decimal" };
    public IReadOnlyList<string> HexValueFormatItems { get; } = new[] { "Hex", "Decimal" };
    public IReadOnlyList<string> HexGroupSizeItems { get; } = new[] { "1", "2", "4", "8", "16" };

    public int HexBytesPerRowIndex
    {
        get => HexBytesPerRow switch { 8 => 0, 32 => 2, _ => 1 };
        set => HexBytesPerRow = value switch { 0 => 8, 2 => 32, _ => 16 };
    }

    public int HexGroupSizeIndex
    {
        get
        {
            var values = new[] { 1, 2, 4, 8, 16 };
            var idx = Array.IndexOf(values, HexGroupSize);
            return idx < 0 ? 2 : idx;
        }
        set
        {
            var values = new[] { 1, 2, 4, 8, 16 };
            HexGroupSize = values[Math.Clamp(value, 0, values.Length - 1)];
        }
    }

    /// <summary>Optional directory/filename used by <see cref="SaveHexDocumentAsync"/>.</summary>
    public HexSaveOptions HexSaveOptions { get; set; } = new();

    /// <summary>Opens an editable hex view of the assembly's current in-memory image (or file bytes).</summary>
    public Task<CodeDocumentViewModel?> OpenHexAsync(LoadedAssembly assembly, bool forceNewTab = false, bool recordHistory = true,
        long? offset = null, long? rva = null, uint? token = null) =>
        OpenHexCoreAsync(assembly, offset, rva, null, forceNewTab, recordHistory, token: token);

    /// <summary>Opens the assembly hex view at a file offset.</summary>
    public Task<CodeDocumentViewModel?> OpenHexAtOffsetAsync(LoadedAssembly assembly, long offset, bool forceNewTab = false, bool recordHistory = true) =>
        OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);

    /// <summary>Opens the assembly hex view at an RVA.</summary>
    public Task<CodeDocumentViewModel?> OpenHexAtRvaAsync(LoadedAssembly assembly, long rva, bool forceNewTab = false, bool recordHistory = true) =>
        OpenHexCoreAsync(assembly, null, rva, null, forceNewTab, recordHistory);

    /// <summary>Opens the assembly hex view at a metadata token.</summary>
    public async Task<CodeDocumentViewModel?> OpenHexAtTokenAsync(LoadedAssembly assembly, uint token, bool forceNewTab = false, bool recordHistory = true)
    {
        var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
        if (!HexAddressing.TryTokenToFileOffset(bytes, token, out long offset, out _))
        {
            StatusMessage = $"Metadata token 0x{token:X8} could not be mapped to a file offset.";
            return null;
        }
        return await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
    }

    /// <summary>Opens the hex view at a metadata table row (table name or token syntax).</summary>
    public async Task<CodeDocumentViewModel?> OpenHexAtTableRowAsync(LoadedAssembly assembly, string tableRow, bool forceNewTab = false, bool recordHistory = true)
    {
        var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
        if (!HexAddressing.TryTableRowToFileOffset(bytes, tableRow, out long offset, out var description))
        {
            StatusMessage = $"Metadata row '{tableRow}' was not found.";
            return null;
        }
        var doc = await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
        if (doc is not null)
            StatusMessage = $"Opened hex view at {description} (offset 0x{offset:X})";
        return doc;
    }

    /// <summary>Opens the hex view for an explorer node (resource, method body, field data or token).</summary>
    public async Task<CodeDocumentViewModel?> ShowInHexEditorAsync(AssemblyTreeNode? node, bool forceNewTab = false, bool recordHistory = true)
    {
        if (node is null)
            return null;
        var assembly = node.Assembly;
        var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
        long? offset = null;
        switch (node.MetadataObject)
        {
            case Resource resource:
                offset = TryGetResourceFileOffset(assembly, bytes, resource);
                break;
            case MethodDef method:
                offset = method.RVA != 0 ? HexAddressing.RvaToFileOffset(bytes, (long)method.RVA) : null;
                break;
            case FieldDef field:
                offset = field.RVA != 0 ? HexAddressing.RvaToFileOffset(bytes, (long)field.RVA) : null;
                break;
            case ResourceElementRef element:
            {
                var res = assembly.Module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, element.ResourceName, StringComparison.Ordinal));
                if (res is not null)
                    offset = TryGetResourceFileOffset(assembly, bytes, res);
                break;
            }
        }
        if (offset is null && node.Token != 0 && HexAddressing.TryTokenToFileOffset(bytes, (uint)node.Token, out long tokenOffset, out _))
            offset = tokenOffset;
        if (offset is null)
        {
            StatusMessage = $"No file offset is available for {node.DisplayName}.";
            return null;
        }
        return await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
    }

    public Task<CodeDocumentViewModel?> OpenHexForResourceAsync(LoadedAssembly assembly, Resource resource, bool forceNewTab = false, bool recordHistory = true) =>
        OpenHexCoreAsync(assembly, TryGetResourceFileOffset(assembly, assembly.GetInMemoryModuleBytes() ?? File.ReadAllBytes(assembly.Path), resource), null, null, forceNewTab, recordHistory);

    public async Task<CodeDocumentViewModel?> OpenHexForMethodBodyAsync(LoadedAssembly assembly, int methodToken, int? ilOffset = null, bool forceNewTab = false, bool recordHistory = true)
    {
        var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
        var method = IlMethodEditor.FindMethodByToken(assembly.Module, methodToken);
        if (method is null || method.RVA == 0)
        {
            StatusMessage = $"Method token 0x{methodToken:X8} has no file body.";
            return null;
        }
        long offset = HexAddressing.RvaToFileOffset(bytes, (long)method.RVA);
        if (ilOffset is { } il && method.Body is { } body)
        {
            try
            {
                var headerSize = body.Instructions.Count > 0 ? Math.Max(1, body.Instructions[0].Offset) : 1;
                offset += headerSize + Math.Max(0, il);
            }
            catch { }
        }
        return await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
    }

    public async Task<CodeDocumentViewModel?> OpenHexForFieldDataAsync(LoadedAssembly assembly, int fieldToken, bool forceNewTab = false, bool recordHistory = true)
    {
        var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
        FieldDef? field = null;
        foreach (var type in assembly.Module.GetTypes())
        {
            field = type.Fields.FirstOrDefault(f => (int)f.MDToken.Raw == fieldToken);
            if (field is not null)
                break;
        }
        if (field is null || field.RVA == 0)
        {
            StatusMessage = $"Field token 0x{fieldToken:X8} has no initial data.";
            return null;
        }
        long offset = HexAddressing.RvaToFileOffset(bytes, (long)field.RVA);
        return await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
    }

    public Task<CodeDocumentViewModel?> OpenHexForTokenAsync(LoadedAssembly assembly, uint token, bool forceNewTab = false, bool recordHistory = true) =>
        OpenHexAtTokenAsync(assembly, token, forceNewTab, recordHistory);

    public Task<CodeDocumentViewModel?> OpenHexForInstructionsAsync(LoadedAssembly assembly, int methodToken, int ilOffset = 0, bool forceNewTab = false, bool recordHistory = true) =>
        OpenHexForMethodBodyAsync(assembly, methodToken, ilOffset, forceNewTab, recordHistory);

    public Task<string?> CopyMethodBodyAsync(AssemblyTreeNode? node = null) => CopyMethodBodyHexAsync(node);
    public Task<bool> HexWriteEmptyMethodBodyAsync(AssemblyTreeNode? node = null) => HexWriteEmptyBodyAsync(node);

    private static long? TryGetResourceFileOffset(LoadedAssembly assembly, byte[] bytes, Resource resource)
    {
        if (resource is not EmbeddedResource)
            return null;
        try
        {
            dnlib.PE.RVA resourcesRva = default;
            if (assembly.Module is ModuleDefMD md && md.Metadata?.ImageCor20Header is { } cor)
                resourcesRva = cor.Resources.VirtualAddress;
            if (resourcesRva == 0 && resource.Offset == 0)
                return null;
            long rva = (long)resourcesRva + (long)(resource.Offset ?? 0);
            return HexAddressing.RvaToFileOffset(bytes, rva);
        }
        catch
        {
            return null;
        }
    }

    private async Task<CodeDocumentViewModel?> OpenHexCoreAsync(LoadedAssembly assembly, long? offset, long? rva, byte[]? overrideBytes,
        bool forceNewTab, bool recordHistory, string? customTitle = null, string? customKey = null, uint? token = null)
    {
        var key = customKey ?? $"{assembly.Id}|hex";
        if (!forceNewTab && FindOpenDocumentByCanonicalKey(key) is { } existing)
        {
            if (offset is not null)
                existing.PendingHexOffset = offset;
            ActivateDocument(existing);
            return existing;
        }

        var previous = CaptureNavigation();
        int requestGeneration = ++_openGeneration;
        SetBusy(true, $"Reading bytes of {assembly.FileName}…");
        try
        {
            var bytes = overrideBytes ?? await Task.Run(() =>
            {
                var edited = assembly.GetInMemoryModuleBytes();
                return edited ?? File.ReadAllBytes(assembly.Path);
            });
            if (offset is null && token is { } tok)
            {
                if (HexAddressing.TryTokenToFileOffset(bytes, tok, out long tokOffset, out _))
                    offset = tokOffset;
            }
            if (offset is null && rva is not null)
                offset = HexAddressing.RvaToFileOffset(bytes, rva.Value);
            long startOffset = Math.Max(0, offset ?? 0);
            var title = customTitle ?? assembly.FileName + ".hex";
            var hexDocument = HexDocument.FromBytes(bytes, title, assembly.Path);
            var structureMap = await Task.Run(() => HexStructureMap.TryBuild(assembly, bytes));
            var doc = new CodeDocumentViewModel(
                assembly, assembly.Tree, 0, CodeDocumentKind.Hex, title, "ModuleFile",
                HighlightedDocument.Create(string.Empty, CodeLanguage.Text), TimeSpan.Zero,
                toolTip: $"Hex view — {assembly.Path}")
            {
                HexDocument = hexDocument,
                StructureMap = structureMap,
                PendingHexOffset = startOffset,
            };

            bool isLatest = requestGeneration == _openGeneration;
            if (!forceNewTab && !isLatest)
            {
                hexDocument.Dispose();
                return null;
            }

            int replaceIndex = -1;
            CodeDocumentViewModel? replacedActive = null;
            var targetGroup = ActiveTabGroup;
            var active = ActiveDocument;
            if (!forceNewTab && active is not null && IsReplaceableDocument(active))
            {
                replaceIndex = targetGroup.Documents.IndexOf(active);
                if (replaceIndex >= 0)
                {
                    replacedActive = active;
                    RemoveDocumentFromCollections(active, addToClosed: false, activateNext: false);
                }
                else
                    replaceIndex = -1;
            }

            var uniqueKey = forceNewTab ? key + $"|newtab|{Guid.NewGuid():N}" : key;
            if (replaceIndex >= 0 && replaceIndex <= targetGroup.Documents.Count)
                InsertDocument(doc, uniqueKey, replaceIndex, targetGroup);
            else
                InsertDocument(doc, uniqueKey, targetGroup.Documents.Count, targetGroup);

            SeedHistoryForNewDocument(doc, previous, recordHistory, replacedActive, isLatest);
            if (isLatest)
                ActivateDocument(doc);
            StatusMessage = $"Opened hex view for {assembly.FileName} ({bytes.Length:N0} bytes)";
            return doc;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open hex view: {ex.Message}";
            return null;
        }
        finally
        {
            if (requestGeneration == _openGeneration)
                SetBusy(false, "");
        }
    }

    /// <summary>Saves the active hex document (Ctrl+S). Loaded assembly bytes are validated and reloaded.</summary>
    public async Task<bool> SaveHexDocumentAsync(CodeDocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc?.HexDocument is not { } hex)
            return false;
        string? target = null;
        if (!string.IsNullOrWhiteSpace(HexSaveOptions.Directory) || !string.IsNullOrWhiteSpace(HexSaveOptions.FileName))
        {
            var dir = string.IsNullOrWhiteSpace(HexSaveOptions.Directory)
                ? (string.IsNullOrEmpty(hex.Path) ? Environment.CurrentDirectory : Path.GetDirectoryName(hex.Path) ?? Environment.CurrentDirectory)
                : HexSaveOptions.Directory!;
            var name = string.IsNullOrWhiteSpace(HexSaveOptions.FileName)
                ? (string.IsNullOrEmpty(hex.Path) ? hex.Title : Path.GetFileName(hex.Path))
                : HexSaveOptions.FileName!;
            target = Path.Combine(dir, name);
        }
        else if (!string.IsNullOrEmpty(hex.Path))
        {
            target = hex.Path;
        }
        else
        {
            target = await _dialogs.PickSaveFileAsync("Save Hex", hex.Title, ".bin");
            if (string.IsNullOrWhiteSpace(target))
                return false;
        }
        return await SaveHexDocumentToPathAsync(doc, target);
    }

    /// <summary>Opens the baseline Save Hex options dialog (set by MainWindow). Used by Save All and close prompts.</summary>
    public Func<CodeDocumentViewModel, Task<bool>>? SaveHexDialogAsyncHandler { get; set; }

    public async Task<bool> SaveHexDocumentInteractiveAsync(CodeDocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc?.HexDocument is null)
            return false;
        if (SaveHexDialogAsyncHandler is not null)
            return await SaveHexDialogAsyncHandler(doc);
        var suggested = string.IsNullOrEmpty(doc.HexDocument.Path) ? doc.Title : Path.GetFileName(doc.HexDocument.Path);
        var ext = Path.GetExtension(suggested);
        var path = await _dialogs.PickSaveFileAsync("Save Hex", suggested, string.IsNullOrEmpty(ext) ? ".bin" : ext);
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return await SaveHexDocumentToPathAsync(doc, path);
    }

    /// <summary>Writes hex document bytes to a specific path and reloads the owning assembly.</summary>
    public async Task<bool> SaveHexDocumentToPathAsync(CodeDocumentViewModel? doc, string? targetPath)
    {
        if (doc?.HexDocument is not { } hex || string.IsNullOrWhiteSpace(targetPath))
            return false;
        try
        {
            var bytes = hex.Bytes;
            bool isAssembly = !string.IsNullOrEmpty(hex.Path) &&
                Path.GetExtension(hex.Path).ToLowerInvariant() is ".dll" or ".exe" or ".netmodule";
            bool targetIsAssembly = Path.GetExtension(targetPath).ToLowerInvariant() is ".dll" or ".exe" or ".netmodule";
            if ((isAssembly || targetIsAssembly) && doc.Assembly is not null)
            {
                ModuleDefMD? validated = null;
                try
                {
                    validated = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Hex save failed: the bytes are not a valid PE module ({ex.Message}).";
                    Output.Add(StatusMessage, OutputLevel.Error);
                    return false;
                }
                finally
                {
                    validated?.Dispose();
                }
            }
            var fullTarget = Path.GetFullPath(targetPath);
            var directory = Path.GetDirectoryName(fullTarget);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temp = fullTarget + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temp, bytes);
            if (File.Exists(fullTarget))
                File.Move(temp, fullTarget, overwrite: true);
            else
                File.Move(temp, fullTarget);
            hex.Path = fullTarget;
            hex.MarkSaved();
            doc.MarkCodeSaved();
            if ((isAssembly || targetIsAssembly) && doc.Assembly is not null)
            {
                try
                {
                    doc.Assembly.ReplaceEditedModule(bytes);
                }
                catch (Exception ex)
                {
                    Output.Add($"Hex saved to '{fullTarget}', but reloading the assembly failed: {ex.Message}", OutputLevel.Warning);
                }
            }
            Output.Add($"Saved hex bytes to {fullTarget}", OutputLevel.Success);
            StatusMessage = $"Saved {hex.Title} to {fullTarget}";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Hex save failed: {ex.Message}";
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Hex method body / metadata table commands
    // ---------------------------------------------------------------------

    public async Task<bool> HexWriteMethodBodyAsync(IlStubKind kind, AssemblyTreeNode? node = null)
    {
        node ??= ResolveActiveMethodNode();
        if (node is null || node.Kind != AssemblyNodeKind.Method)
        {
            StatusMessage = "Select a method first.";
            return false;
        }
        var result = await Task.Run(() => MethodBodyCommands.ReplaceMethodBodyWithStub(node.Assembly, node.Token, kind));
        if (!result.Success)
        {
            StatusMessage = $"Could not write method body: {result.Error}";
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
        RefreshOpenHexDocument(node.Assembly);
        StatusMessage = $"Replaced method body (token 0x{node.Token:X8}, {kind})";
        return true;
    }

    public Task<bool> HexWriteReturnTrueBodyAsync(AssemblyTreeNode? node = null) => HexWriteMethodBodyAsync(IlStubKind.ReturnTrue, node);
    public Task<bool> HexWriteReturnFalseBodyAsync(AssemblyTreeNode? node = null) => HexWriteMethodBodyAsync(IlStubKind.ReturnFalse, node);
    public Task<bool> HexWriteEmptyBodyAsync(AssemblyTreeNode? node = null) => HexWriteMethodBodyAsync(IlStubKind.ReturnDefault, node);

    public async Task<string?> CopyMethodBodyHexAsync(AssemblyTreeNode? node = null)
    {
        node ??= ResolveActiveMethodNode();
        if (node is null || node.Kind != AssemblyNodeKind.Method)
            return null;
        var result = await Task.Run(() => MethodBodyCommands.CopyILBytes(node.Assembly, node.Token));
        if (!result.Success)
        {
            StatusMessage = $"Copy method body failed: {result.Error}";
            return null;
        }
        if (ClipboardWriter is not null)
            await ClipboardWriter(result.Hex);
        StatusMessage = $"Copied {result.Bytes.Length} method body byte(s)";
        return result.Hex;
    }

    public async Task<bool> PasteMethodBodyAsync(string? hexText, AssemblyTreeNode? node = null)
    {
        if (string.IsNullOrWhiteSpace(hexText))
            return false;
        var bytes = ParseHexString(hexText);
        if (bytes.Length == 0)
            return false;
        node ??= ResolveActiveMethodNode();
        if (node is null || node.Kind != AssemblyNodeKind.Method)
        {
            StatusMessage = "Select a method first.";
            return false;
        }
        return await PasteMethodBodyBytesAsync(bytes, node);
    }

    public async Task<bool> PasteMethodBodyBytesAsync(byte[] bytes, AssemblyTreeNode? node = null)
    {
        node ??= ResolveActiveMethodNode();
        if (node is null || node.Kind != AssemblyNodeKind.Method || bytes is null || bytes.Length == 0)
            return false;
        var doc = await OpenHexForMethodBodyAsync(node.Assembly, node.Token);
        if (doc?.HexDocument is not { } hex)
            return false;
        var method = IlMethodEditor.FindMethodByToken(node.Assembly.Module, node.Token);
        if (method is null || method.RVA == 0)
            return false;
        var moduleBytes = node.Assembly.GetInMemoryModuleBytes() ?? File.ReadAllBytes(node.Assembly.Path);
        long offset = HexAddressing.RvaToFileOffset(moduleBytes, (long)method.RVA);
        if (!hex.ReplaceBytes(offset, bytes.Length, bytes))
        {
            StatusMessage = "Paste method body failed: range is outside the file.";
            return false;
        }
        StatusMessage = $"Pasted {bytes.Length} method body byte(s) at 0x{offset:X}";
        return true;
    }

    public static byte[] ParseHexString(string text)
    {
        var sb = new StringBuilder();
        foreach (var token in text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '-', ':' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token;
            foreach (var ch in t)
            {
                if (Uri.IsHexDigit(ch))
                    sb.Append(ch);
            }
        }
        if (sb.Length % 2 != 0)
            sb.Insert(0, '0');
        var result = new byte[sb.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = Convert.ToByte(sb.ToString(i * 2, 2), 16);
        return result;
    }

    private AssemblyTreeNode? ResolveActiveMethodNode()
    {
        if (ActiveDocument?.Node is { Kind: AssemblyNodeKind.Method } docNode)
            return docNode;
        if (Explorer.SelectedNode?.Node is { Kind: AssemblyNodeKind.Method } selected)
            return selected;
        return null;
    }

    private void RefreshOpenHexDocument(LoadedAssembly assembly)
    {
        foreach (var doc in AllDocuments.Where(d => d.Kind == CodeDocumentKind.Hex && ReferenceEquals(d.Assembly, assembly)).ToList())
        {
            var bytes = assembly.GetInMemoryModuleBytes() ?? File.ReadAllBytes(assembly.Path);
            if (doc.HexDocument is { } hex)
                hex.Bytes = bytes;
            doc.StructureMap = HexStructureMap.TryBuild(assembly, bytes);
        }
    }

    /// <summary>Sorts a metadata table in the active hex document (Ctrl+Shift+T) and marks it dirty.</summary>
    public bool SortMetadataTable(string? tableName = null)
    {
        var doc = ActiveDocument;
        if (doc is not { Kind: CodeDocumentKind.Hex, HexDocument: { } hex })
        {
            StatusMessage = "Open a hex document to sort a metadata table.";
            return false;
        }
        if (!MetadataTableSorter.TrySort(hex, tableName, out var sortedTable, out var error))
        {
            StatusMessage = $"Sort metadata table failed: {error}";
            return false;
        }
        StatusMessage = $"Sorted metadata table {sortedTable}";
        return true;
    }
}
