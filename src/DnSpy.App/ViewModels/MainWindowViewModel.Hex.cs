using System.Globalization;
using System.Text;
using dnlib.DotNet;
using DnSpy.App.Services;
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
    private bool _hexShowOffset = true;
    private bool _hexShowValues = true;
    private bool _hexShowAscii = true;
    private bool _hexLowerCaseHex;
    private bool _hexOffsetLowerCaseHex;
    private int _hexGroupSize = 8;
    private HexOffsetFormat _hexOffsetFormat = HexOffsetFormat.Hex;
    private HexValueFormat _hexValueFormat = HexValueFormat.HexByte;
    private bool _hexInsertMode;
    private string _hexSearchStatus = string.Empty;
    private string _hexSearchString = string.Empty;
    private string _hexReplaceString = string.Empty;
    private bool _hexSearchMatchCase;
    private bool _hexSearchBigEndian;
    private int _hexSearchDataKindIndex;
    private bool _hexSearchReplaceMode;
    private bool _hexUseRelativePositions;
    private long _hexBasePosition;
    private int _hexOffsetBitSize;
    private bool _hexEnableColorization = true;
    private bool _hexHighlightCurrentLine = true;
    private bool _hexHighlightCurrentValue = true;
    private bool _hexHighlightActiveColumn;
    private bool _hexHighlightStructureUnderMouseCursor = true;
    private bool _hexShowColumnLines = true;
    private int _hexColumnLine0Index = 1;
    private int _hexColumnLine1Index = 1;
    private int _hexColumnGroupLine0Index = 4;
    private int _hexColumnGroupLine1Index = 4;
    private bool _hexHorizontalScrollBar = true;
    private bool _hexVerticalScrollBar = true;
    private bool _hexSelectionMargin = true;
    private bool _hexGlyphMargin = true;
    private bool _hexShowZoomControl = true;
    private bool _hexEnableMouseWheelZoom = true;
    private bool _hexRemoveExtraTextLineVerticalPixels;
    private int _hexEncodingCodePage = 65001;

    public string HexSearchStatus
    {
        get => _hexSearchStatus;
        set => SetProperty(ref _hexSearchStatus, value ?? string.Empty);
    }

    /// <summary>Persisted hex search query (baseline SearchSettings).</summary>
    public string HexSearchString
    {
        get => _hexSearchString;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _hexSearchString, value))
                PersistHexSearchSetting(s => s.HexSearchString = value);
        }
    }

    /// <summary>Persisted hex replace string.</summary>
    public string HexReplaceString
    {
        get => _hexReplaceString;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _hexReplaceString, value))
                PersistHexSearchSetting(s => s.HexReplaceString = value);
        }
    }

    public bool HexSearchMatchCase
    {
        get => _hexSearchMatchCase;
        set
        {
            if (SetProperty(ref _hexSearchMatchCase, value))
                PersistHexSearchSetting(s => s.HexSearchMatchCase = value);
        }
    }

    public bool HexSearchBigEndian
    {
        get => _hexSearchBigEndian;
        set
        {
            if (SetProperty(ref _hexSearchBigEndian, value))
                PersistHexSearchSetting(s => s.HexSearchBigEndian = value);
        }
    }

    public int HexSearchDataKindIndex
    {
        get => _hexSearchDataKindIndex;
        set
        {
            var index = Math.Clamp(value, 0, HexSearchCatalog.DataKinds.Length - 1);
            if (!SetProperty(ref _hexSearchDataKindIndex, index))
                return;
            OnPropertyChanged(nameof(HexSearchDataKind));
            PersistHexSearchSetting(s => s.HexSearchDataKind = HexSearchDataKind.ToString());
        }
    }

    public HexDataKind HexSearchDataKind
    {
        get => HexSearchCatalog.FromIndex(_hexSearchDataKindIndex);
        set => HexSearchDataKindIndex = HexSearchCatalog.IndexOf(value);
    }

    public IReadOnlyList<HexDataKindInfo> HexSearchDataKinds => HexSearchCatalog.DataKinds;

    public IReadOnlyList<string> HexSearchDataKindItems { get; } = HexSearchCatalog.DataKinds
        .Select(d => string.IsNullOrEmpty(d.InputGestureText) ? d.DisplayName : d.DisplayName + " " + d.InputGestureText)
        .ToArray();

    /// <summary>True when the hex search bar shows its replace row.</summary>
    public bool HexSearchReplaceMode
    {
        get => _hexSearchReplaceMode;
        set => SetProperty(ref _hexSearchReplaceMode, value);
    }

    public void ToggleHexSearchReplaceMode() => HexSearchReplaceMode = !HexSearchReplaceMode;

    private void PersistHexSearchSetting(Action<AppSettings> update)
    {
        try
        {
            update(_settingsService.Current);
            if (!_applyingSettings)
                SaveSettings();
        }
        catch
        {
            // Persisting search state must never break editing/searching.
        }
    }

    public int HexBytesPerRow
    {
        get => _hexBytesPerRow;
        set => SetProperty(ref _hexBytesPerRow, HexFormatCatalog.IsSupportedBytesPerLine(value) ? value : 16);
    }

    public bool HexShowOffset
    {
        get => _hexShowOffset;
        set => SetProperty(ref _hexShowOffset, value);
    }

    public bool HexShowValues
    {
        get => _hexShowValues;
        set => SetProperty(ref _hexShowValues, value);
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

    public bool HexOffsetLowerCaseHex
    {
        get => _hexOffsetLowerCaseHex;
        set => SetProperty(ref _hexOffsetLowerCaseHex, value);
    }

    public int HexGroupSize
    {
        get => _hexGroupSize;
        set => SetProperty(ref _hexGroupSize, value <= 0 ? 8 : Math.Min(1024, value));
    }

    public int HexOffsetFormatIndex
    {
        get => HexFormatCatalog.IndexOfOffsetFormat(_hexOffsetFormat);
        set
        {
            var format = HexFormatCatalog.OffsetFormatFromIndex(value);
            if (_hexOffsetFormat == format)
                return;
            _hexOffsetFormat = format;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HexOffsetFormat));
        }
    }

    public HexOffsetFormat HexOffsetFormat
    {
        get => _hexOffsetFormat;
        set
        {
            if (_hexOffsetFormat == value)
                return;
            _hexOffsetFormat = value;
            OnPropertyChanged(nameof(HexOffsetFormatIndex));
            OnPropertyChanged();
        }
    }

    public int HexValueFormatIndex
    {
        get => HexFormatCatalog.IndexOfValueFormat(_hexValueFormat);
        set
        {
            var format = HexFormatCatalog.ValueFormatFromIndex(value);
            if (_hexValueFormat == format)
                return;
            _hexValueFormat = format;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HexValueFormat));
        }
    }

    public HexValueFormat HexValueFormat
    {
        get => _hexValueFormat;
        set
        {
            if (_hexValueFormat == value)
                return;
            _hexValueFormat = value;
            OnPropertyChanged(nameof(HexValueFormatIndex));
            OnPropertyChanged();
        }
    }

    public bool HexInsertMode
    {
        get => _hexInsertMode;
        set => SetProperty(ref _hexInsertMode, value);
    }

    public bool HexUseRelativePositions { get => _hexUseRelativePositions; set => SetProperty(ref _hexUseRelativePositions, value); }
    public long HexBasePosition { get => _hexBasePosition; set => SetProperty(ref _hexBasePosition, Math.Max(0, value)); }
    public int HexOffsetBitSize { get => _hexOffsetBitSize; set => SetProperty(ref _hexOffsetBitSize, value <= 0 ? 0 : Math.Min(64, value)); }
    public bool HexEnableColorization { get => _hexEnableColorization; set => SetProperty(ref _hexEnableColorization, value); }
    public bool HexHighlightCurrentLine { get => _hexHighlightCurrentLine; set => SetProperty(ref _hexHighlightCurrentLine, value); }
    public bool HexHighlightCurrentValue { get => _hexHighlightCurrentValue; set => SetProperty(ref _hexHighlightCurrentValue, value); }
    public bool HexHighlightActiveColumn { get => _hexHighlightActiveColumn; set => SetProperty(ref _hexHighlightActiveColumn, value); }
    public bool HexHighlightStructureUnderMouseCursor { get => _hexHighlightStructureUnderMouseCursor; set => SetProperty(ref _hexHighlightStructureUnderMouseCursor, value); }
    public bool HexShowColumnLines { get => _hexShowColumnLines; set => SetProperty(ref _hexShowColumnLines, value); }
    public int HexColumnLine0Index { get => _hexColumnLine0Index; set => SetProperty(ref _hexColumnLine0Index, Math.Clamp(value, 0, 5)); }
    public int HexColumnLine1Index { get => _hexColumnLine1Index; set => SetProperty(ref _hexColumnLine1Index, Math.Clamp(value, 0, 5)); }
    public int HexColumnGroupLine0Index { get => _hexColumnGroupLine0Index; set => SetProperty(ref _hexColumnGroupLine0Index, Math.Clamp(value, 0, 5)); }
    public int HexColumnGroupLine1Index { get => _hexColumnGroupLine1Index; set => SetProperty(ref _hexColumnGroupLine1Index, Math.Clamp(value, 0, 5)); }
    public bool HexHorizontalScrollBar { get => _hexHorizontalScrollBar; set => SetProperty(ref _hexHorizontalScrollBar, value); }
    public bool HexVerticalScrollBar { get => _hexVerticalScrollBar; set => SetProperty(ref _hexVerticalScrollBar, value); }
    public bool HexSelectionMargin { get => _hexSelectionMargin; set => SetProperty(ref _hexSelectionMargin, value); }
    public bool HexGlyphMargin { get => _hexGlyphMargin; set => SetProperty(ref _hexGlyphMargin, value); }
    public bool HexShowZoomControl { get => _hexShowZoomControl; set => SetProperty(ref _hexShowZoomControl, value); }
    public bool HexEnableMouseWheelZoom { get => _hexEnableMouseWheelZoom; set => SetProperty(ref _hexEnableMouseWheelZoom, value); }
    public bool HexRemoveExtraTextLineVerticalPixels { get => _hexRemoveExtraTextLineVerticalPixels; set => SetProperty(ref _hexRemoveExtraTextLineVerticalPixels, value); }
    public int HexEncodingCodePage { get => _hexEncodingCodePage; set => SetProperty(ref _hexEncodingCodePage, value > 0 ? value : 65001); }
    public HexColumnLineKind HexColumnLine0 { get => (HexColumnLineKind)_hexColumnLine0Index; set => HexColumnLine0Index = (int)value; }
    public HexColumnLineKind HexColumnLine1 { get => (HexColumnLineKind)_hexColumnLine1Index; set => HexColumnLine1Index = (int)value; }
    public HexColumnLineKind HexColumnGroupLine0 { get => (HexColumnLineKind)_hexColumnGroupLine0Index; set => HexColumnGroupLine0Index = (int)value; }
    public HexColumnLineKind HexColumnGroupLine1 { get => (HexColumnLineKind)_hexColumnGroupLine1Index; set => HexColumnGroupLine1Index = (int)value; }

    public IReadOnlyList<string> HexBytesPerRowItems { get; } = HexFormatCatalog.BytesPerLineChoices.Select(c => Localization.T(c.Text)).ToArray();
    public IReadOnlyList<string> HexOffsetFormatItems { get; } = HexFormatCatalog.OffsetFormatList.Select(c => Localization.T(c.Text)).ToArray();
    public IReadOnlyList<string> HexValueFormatItems { get; } = HexFormatCatalog.ValueFormatList.Select(c => Localization.T(c.Text)).ToArray();
    public IReadOnlyList<string> HexGroupSizeItems { get; } = new[] { "1", "2", "4", "8", "16", "32", "64" };

    public int HexBytesPerRowIndex
    {
        get => HexFormatCatalog.IndexOfBytesPerLine(HexBytesPerRow);
        set => HexBytesPerRow = HexFormatCatalog.BytesPerLineFromIndex(value);
    }

    public int HexGroupSizeIndex
    {
        get
        {
            var values = new[] { 1, 2, 4, 8, 16, 32, 64 };
            var idx = Array.IndexOf(values, HexGroupSize);
            return idx < 0 ? 3 : idx;
        }
        set
        {
            var values = new[] { 1, 2, 4, 8, 16, 32, 64 };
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
            StatusMessage = string.Format(Localization.T("Metadata token 0x{0:X8} could not be mapped to a file offset."), token);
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
            StatusMessage = string.Format(Localization.T("Metadata row '{0}' was not found."), tableRow);
            return null;
        }
        var doc = await OpenHexCoreAsync(assembly, offset, null, null, forceNewTab, recordHistory);
        if (doc is not null)
            StatusMessage = string.Format(Localization.T("Opened hex view at {0} (offset 0x{1:X})"), description, offset);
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
            StatusMessage = string.Format(Localization.T("No file offset is available for {0}."), node.DisplayName);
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
            StatusMessage = string.Format(Localization.T("Method token 0x{0:X8} has no file body."), methodToken);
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
            StatusMessage = string.Format(Localization.T("Field token 0x{0:X8} has no initial data."), fieldToken);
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
        SetBusy(true, string.Format(Localization.T("Reading bytes of {0}…"), assembly.FileName));
        try
        {
            long? resolvedOffset = offset;
            var title = customTitle ?? assembly.FileName + ".hex";
            byte[]? bytes = overrideBytes;
            HexDocument? hexDocument = null;
            HexStructureMap? structureMap = null;
            bool memoryMapped = false;

            if (bytes is null)
            {
                var edited = assembly.GetInMemoryModuleBytes();
                if (edited is not null)
                    bytes = edited;
                else if (UseMemoryMappedIO && File.Exists(assembly.Path))
                {
                    try
                    {
                        hexDocument = await Task.Run(() => HexDocument.FromFile(assembly.Path, useMemoryMappedIO: true, title));
                        memoryMapped = hexDocument.IsMemoryMapped;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException)
                    {
                        hexDocument = null;
                        memoryMapped = false;
                    }
                }
                if (hexDocument is null)
                {
                    bytes = await Task.Run(() => edited ?? File.ReadAllBytes(assembly.Path));
                    memoryMapped = false;
                }
            }

            if (hexDocument is null)
            {
                bytes ??= Array.Empty<byte>();
                hexDocument = HexDocument.FromBytes(bytes, title, assembly.Path);
            }

            if (resolvedOffset is null && (token is not null || rva is not null))
            {
                // Resolve token/RVA mappings against the document's bytes; this only materializes
                // the array while the document source stays memory-mapped for navigation/rendering.
                bytes ??= hexDocument.Bytes;
                if (token is { } tok && HexAddressing.TryTokenToFileOffset(bytes, tok, out long tokOffset, out _))
                    resolvedOffset = tokOffset;
                if (resolvedOffset is null && rva is not null)
                    resolvedOffset = HexAddressing.RvaToFileOffset(bytes, rva.Value);
            }
            long startOffset = Math.Max(0, resolvedOffset ?? 0);
            if (!memoryMapped)
            {
                bytes ??= hexDocument.Bytes;
                structureMap = await Task.Run(() => HexStructureMap.TryBuild(assembly, bytes));
            }
            var doc = new CodeDocumentViewModel(
                assembly, assembly.Tree, 0, CodeDocumentKind.Hex, title, "ModuleFile",
                HighlightedDocument.Create(string.Empty, CodeLanguage.Text), TimeSpan.Zero,
                toolTip: string.Format(Localization.T("Hex view — {0}"), assembly.Path))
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
            StatusMessage = string.Format(Localization.T("Opened hex view for {0} ({1:N0} bytes)"), assembly.FileName, hexDocument.Length);
            return doc;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Failed to open hex view: {0}"), ex.Message);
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
            target = await _dialogs.PickSaveFileAsync(Localization.T("Save Hex"), hex.Title, ".bin");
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
        var path = await _dialogs.PickSaveFileAsync(Localization.T("Save Hex"), suggested, string.IsNullOrEmpty(ext) ? ".bin" : ext);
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
            var bytes = hex.Bytes.ToArray();
            var previousHexPath = hex.Path;
            var assembly = doc.Assembly;
            bool sourceIsModule = !string.IsNullOrEmpty(previousHexPath) &&
                Path.GetExtension(previousHexPath).ToLowerInvariant() is ".dll" or ".exe" or ".netmodule";
            bool targetIsModule = Path.GetExtension(targetPath).ToLowerInvariant() is ".dll" or ".exe" or ".netmodule";
            bool validateModule = assembly is not null && (sourceIsModule || targetIsModule);
            if (validateModule)
            {
                ModuleDefMD? validated = null;
                try
                {
                    validated = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
                }
                catch (Exception ex)
                {
                    StatusMessage = string.Format(Localization.T("Hex save failed: the bytes are not a valid PE module ({0})."), ex.Message);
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

            bool applyToAssembly = assembly is not null && targetIsModule;
            var previousAssemblyPath = assembly?.Path ?? "";
            ScopedTabSnapshot? refreshSnapshot = null;
            bool selectedInAssembly = false;
            NodeSelection? selectedNode = null;
            var selectedVm = Explorer.SelectedNode;
            if (applyToAssembly)
            {
                selectedInAssembly = selectedVm is { IsPlaceholder: false } && ReferenceEquals(selectedVm.Node.Assembly, assembly);
                if (selectedInAssembly)
                    selectedNode = DescribeNode(selectedVm!.Node);
                refreshSnapshot = CaptureScopedTabs(assembly!, includeModifiedEditableIl: false, exclude: doc, cleanOnly: true);
            }

            hex.Path = fullTarget;
            hex.MarkSaved();
            doc.MarkCodeSaved();
            if (applyToAssembly && assembly is not null)
            {
                try
                {
                    assembly.ReplaceEditedModule(bytes);
                    assembly.MarkSaved(fullTarget);
                    await OnAssemblyReplacedByHexAsync(assembly, previousAssemblyPath, previousHexPath ?? "", fullTarget, doc, refreshSnapshot, selectedVm, selectedInAssembly, selectedNode);
                }
                catch (Exception ex)
                {
                    Output.Add(string.Format(Localization.T("Hex saved to '{0}', but reloading the assembly failed: {1}"), fullTarget, ex.Message), OutputLevel.Warning);
                }
            }
            Output.Add(string.Format(Localization.T("Saved hex bytes to {0}"), fullTarget), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Saved {0} to {1}"), hex.Title, fullTarget);
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Hex save failed: {0}"), ex.Message);
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
    }

    private static void RemapScopedSnapshotPaths(ScopedTabSnapshot snapshot, string previousPath, string newPath)
    {
        string Map(string? path) =>
            !string.IsNullOrWhiteSpace(path) && PathsEqual(path, previousPath) ? newPath : path ?? "";
        foreach (var entry in snapshot.Tabs)
        {
            entry.Tab.AssemblyPath = Map(entry.Tab.AssemblyPath);
            foreach (var nav in entry.Tab.BackHistory)
                nav.AssemblyPath = Map(nav.AssemblyPath);
            foreach (var nav in entry.Tab.ForwardHistory)
                nav.AssemblyPath = Map(nav.AssemblyPath);
        }
    }

    private async Task OnAssemblyReplacedByHexAsync(
        LoadedAssembly assembly,
        string previousAssemblyPath,
        string previousHexPath,
        string savedPath,
        CodeDocumentViewModel savedDoc,
        ScopedTabSnapshot? refreshSnapshot,
        TreeNodeViewModel? selectedVm,
        bool selectedInAssembly,
        NodeSelection? selectedNode)
    {
        ClearMetadataHistory(assembly);
        RemoveAssemblyFromNavigationHistory(assembly);
        var currentPath = assembly.Path;
        bool pathChanged = !PathsEqual(previousAssemblyPath, currentPath);
        if (pathChanged)
        {
            foreach (var entry in Bookmarks.Items.Where(b => PathsEqual(b.AssemblyPath, previousAssemblyPath)).ToList())
                entry.AssemblyPath = currentPath;
            assembly.RefreshTree();
        }
        if (refreshSnapshot is not null)
        {
            if (pathChanged)
                RemapScopedSnapshotPaths(refreshSnapshot, previousAssemblyPath, currentPath);
            foreach (var sourceDoc in refreshSnapshot.Tabs.Select(t => t.Source).Distinct().ToList())
                CloseDocumentInternal(sourceDoc, removeEmptyGroup: false);
        }
        Explorer.ReplaceAssembly(assembly, selectedInAssembly && selectedNode is not null ? FindSelectionNode(assembly, selectedNode) : null);
        if (selectedVm is null)
            Explorer.SelectedNode = null;
        else if (!selectedInAssembly)
            Explorer.SelectNode(selectedVm.Node);

        var moduleBytes = assembly.GetInMemoryModuleBytes() ?? File.ReadAllBytes(assembly.Path);
        foreach (var other in AllDocuments.Where(d => d.Kind == CodeDocumentKind.Hex && ReferenceEquals(d.Assembly, assembly) && !ReferenceEquals(d, savedDoc)).ToList())
        {
            if (other.HexDocument is not { } otherHex)
                continue;
            if (PathsEqual(otherHex.Path, previousAssemblyPath) || PathsEqual(otherHex.Path, previousHexPath))
                otherHex.Path = savedPath;
            if (!otherHex.IsDirty && !otherHex.Bytes.AsSpan().SequenceEqual(moduleBytes))
            {
                otherHex.Bytes = moduleBytes.ToArray();
                other.MarkCodeSaved();
            }
            other.StructureMap = HexStructureMap.TryBuild(assembly, otherHex.IsDirty ? otherHex.Bytes : moduleBytes);
        }
        if (savedDoc.HexDocument is { } savedHex)
            savedDoc.StructureMap = HexStructureMap.TryBuild(assembly, savedHex.Bytes);
        if (refreshSnapshot is not null && refreshSnapshot.Tabs.Count > 0)
            await RestoreScopedTabsAsync(assembly, refreshSnapshot);
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        RaiseCommandStates();
    }

    /// <summary>Saves the selected hex bytes to a binary file (Ctrl+Alt+S).</summary>
    public async Task<bool> SaveHexSelectionAsync(CodeDocumentViewModel? doc = null)
    {
        doc ??= ActiveDocument;
        if (doc?.HexDocument is null)
            return false;
        var data = doc.HexSelectionBytes;
        if (data is null || data.Length == 0)
        {
            StatusMessage = Localization.T("Select bytes to save.");
            return false;
        }
        long start = doc.HexSelectionStart;
        long end = doc.HexSelectionEnd;
        string? target = await _dialogs.PickSaveFileAsync(string.Format(Localization.T("Save Selection 0x{0:X}-0x{1:X}"), start, end), $"0x{start:X}-0x{end:X}.bin", ".bin");
        if (string.IsNullOrWhiteSpace(target))
            return false;
        try
        {
            var fullTarget = Path.GetFullPath(target);
            var directory = Path.GetDirectoryName(fullTarget);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temp = fullTarget + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temp, data);
            if (File.Exists(fullTarget))
                File.Move(temp, fullTarget, overwrite: true);
            else
                File.Move(temp, fullTarget);
            Output.Add(string.Format(Localization.T("Saved {0:N0} hex selection byte(s) to {1}"), data.Length, fullTarget), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Saved {0:N0} byte(s) to {1}"), data.Length, fullTarget);
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Save selection failed: {0}"), ex.Message);
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
    }

    /// <summary>Refreshes a hex document from disk / the loaded assembly (F5) and rebuilds its structure map.</summary>
    public async Task<bool> RefreshHexDocumentAsync(CodeDocumentViewModel? doc = null)
    {
        doc ??= ActiveDocument;
        if (doc?.HexDocument is not { } hex)
            return false;
        try
        {
            if (!string.IsNullOrEmpty(hex.Path) && File.Exists(hex.Path) && !hex.IsDirty)
            {
                hex.Bytes = await Task.Run(() => File.ReadAllBytes(hex.Path!));
            }
            else if (doc.Assembly is { } assembly)
            {
                var bytes = assembly.GetInMemoryModuleBytes() ?? await Task.Run(() => File.ReadAllBytes(assembly.Path));
                if (hex.IsDirty)
                    hex.MarkSaved();
                if (!bytes.AsSpan().SequenceEqual(hex.Bytes))
                    hex.Bytes = bytes;
                doc.StructureMap = await Task.Run(() => HexStructureMap.TryBuild(assembly, bytes));
            }
            StatusMessage = Localization.T("Refreshed hex view");
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Hex refresh failed: {0}"), ex.Message);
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
            StatusMessage = Localization.T("Select a method first.");
            return false;
        }
        var result = await Task.Run(() => MethodBodyCommands.ReplaceMethodBodyWithStub(node.Assembly, node.Token, kind));
        if (!result.Success)
        {
            StatusMessage = string.Format(Localization.T("Could not write method body: {0}"), result.Error);
            Output.Add(StatusMessage, OutputLevel.Error);
            return false;
        }
        RefreshOpenHexDocument(node.Assembly);
        StatusMessage = string.Format(Localization.T("Replaced method body (token 0x{0:X8}, {1})"), node.Token, kind);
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
            StatusMessage = string.Format(Localization.T("Copy method body failed: {0}"), result.Error);
            return null;
        }
        if (ClipboardWriter is not null)
            await ClipboardWriter(result.Hex);
        StatusMessage = string.Format(Localization.T("Copied {0} method body byte(s)"), result.Bytes.Length);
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
            StatusMessage = Localization.T("Select a method first.");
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
            StatusMessage = Localization.T("Paste method body failed: range is outside the file.");
            return false;
        }
        StatusMessage = string.Format(Localization.T("Pasted {0} method body byte(s) at 0x{1:X}"), bytes.Length, offset);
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
            StatusMessage = Localization.T("Open a hex document to sort a metadata table.");
            return false;
        }
        if (!MetadataTableSorter.TrySort(hex, tableName, out var sortedTable, out var error))
        {
            StatusMessage = string.Format(Localization.T("Sort metadata table failed: {0}"), error);
            return false;
        }
        StatusMessage = string.Format(Localization.T("Sorted metadata table {0}"), sortedTable);
        return true;
    }
}
