using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.W32Resources;

namespace DnSpy.Core;

/// <summary>Editable metadata header fields (maps to dnlib MetadataHeaderOptions).</summary>
public sealed class ModuleSaveMetadataHeaderOptions
{
    public uint? Signature { get; set; }
    public ushort? MajorVersion { get; set; }
    public ushort? MinorVersion { get; set; }
    public uint? Reserved1 { get; set; }
    public string? VersionString { get; set; }
    public byte? StorageFlags { get; set; }
    public byte? Reserved2 { get; set; }
}

/// <summary>Editable tables heap fields (maps to dnlib TablesHeapOptions).</summary>
public sealed class ModuleSaveTablesHeapOptions
{
    public uint? Reserved1 { get; set; }
    public byte? MajorVersion { get; set; }
    public byte? MinorVersion { get; set; }
    public bool? UseENC { get; set; }
    public bool? ForceBigColumns { get; set; }
    public uint? ExtraData { get; set; }
    public byte? Log2Rid { get; set; }
    public bool? HasDeletedRows { get; set; }
}

/// <summary>Metadata section options (flags plus header/heap fields).</summary>
public sealed class ModuleSaveMetadataOptions
{
    public MetadataFlags Flags { get; set; }
    public ModuleSaveMetadataHeaderOptions MetadataHeaderOptions { get; } = new();
    public ModuleSaveTablesHeapOptions TablesHeapOptions { get; } = new();
    public bool PreserveOtherMetadataStreams { get; set; }
}

/// <summary>COR20 header options.</summary>
public sealed class ModuleSaveCor20HeaderOptions
{
    public ushort? MajorRuntimeVersion { get; set; }
    public ushort? MinorRuntimeVersion { get; set; }
    public ComImageFlags? Flags { get; set; }
    public uint? EntryPoint { get; set; }
}

/// <summary>PE header options.</summary>
public sealed class ModuleSavePEHeadersOptions
{
    public Machine? Machine { get; set; }
    public uint? TimeDateStamp { get; set; }
    public uint? PointerToSymbolTable { get; set; }
    public uint? NumberOfSymbols { get; set; }
    public Characteristics? Characteristics { get; set; }
    public byte? MajorLinkerVersion { get; set; }
    public byte? MinorLinkerVersion { get; set; }
    public ulong? ImageBase { get; set; }
    public uint? SectionAlignment { get; set; }
    public uint? FileAlignment { get; set; }
    public ushort? MajorOperatingSystemVersion { get; set; }
    public ushort? MinorOperatingSystemVersion { get; set; }
    public ushort? MajorImageVersion { get; set; }
    public ushort? MinorImageVersion { get; set; }
    public ushort? MajorSubsystemVersion { get; set; }
    public ushort? MinorSubsystemVersion { get; set; }
    public uint? Win32VersionValue { get; set; }
    public Subsystem? Subsystem { get; set; }
    public DllCharacteristics? DllCharacteristics { get; set; }
    public ulong? SizeOfStackReserve { get; set; }
    public ulong? SizeOfStackCommit { get; set; }
    public ulong? SizeOfHeapReserve { get; set; }
    public ulong? SizeOfHeapCommit { get; set; }
    public uint? LoaderFlags { get; set; }
    public uint? NumberOfRvaAndSizes { get; set; }
}

/// <summary>
/// Real save options mapped onto dnlib writer options. Mirrors baseline dnSpy's Save Module dialog
/// (Main / MD Writer Options / Metadata / Cor20 / PE) using only fields dnlib 4.5 actually writes.
/// </summary>
public sealed class ModuleSaveOptions
{
    public string FileName { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;

    // Main tab
    public bool WritePdb { get; set; }
    public bool UseMixedMode { get; set; }
    public bool ShareMethodBodies { get; set; } = true;
    public bool AddCheckSum { get; set; }
    public bool AddMvidSection { get; set; }
    public ModuleKind ModuleKind { get; set; } = ModuleKind.Dll;

    // Mixed-mode native writer options
    /// <summary>Force dnlib NativeModuleWriterOptions even for IL-only ModuleDefMD (keeps original PE layout).</summary>
    public bool UseNativeModuleWriter { get; set; }
    public bool KeepExtraPEData { get; set; }
    public bool KeepWin32Resources { get; set; }
    /// <summary>Replacement Win32 resources tree written to the output (null keeps the module's resources).</summary>
    public Win32Resources? Win32Resources { get; set; }

    public ModuleSaveMetadataOptions MetadataOptions { get; } = new();
    public ModuleSaveCor20HeaderOptions Cor20HeaderOptions { get; } = new();
    public ModuleSavePEHeadersOptions PEHeadersOptions { get; } = new();

    public static bool CanUseMixedMode(ModuleDef module) =>
        module is ModuleDefMD md && !md.IsILOnly;

    public static bool CanWritePdb(ModuleDef module) => module.PdbState is not null;

    public static bool CanPreserveOtherMetadataStreams(ModuleDef module) => module is ModuleDefMD;

    /// <summary>
    /// Builds default options from dnlib writer defaults. The default metadata flags keep
    /// <see cref="MetadataFlags.PreserveAll"/> so existing Save As round-trips never shift tokens
    /// or RIDs (matching <see cref="AssemblyEditor.SaveAs(LoadedAssembly, string)"/>).
    /// </summary>
    public static ModuleSaveOptions CreateDefault(ModuleDef module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var options = new ModuleSaveOptions
        {
            FileName = module.Location ?? string.Empty,
            OriginalFileName = module.Location ?? string.Empty,
        };
        options.InitializeFromModule(module);
        return options;
    }

    /// <summary>Builds default options for a loaded assembly (file name defaults to its path).</summary>
    public static ModuleSaveOptions CreateDefault(LoadedAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var options = CreateDefault(assembly.Module);
        options.FileName = assembly.Path;
        options.OriginalFileName = assembly.Path;
        return options;
    }

    /// <summary>Restores this instance to defaults for the given module (dialog Reset).</summary>
    public void Reset(ModuleDef module)
    {
        ArgumentNullException.ThrowIfNull(module);
        FileName = module.Location ?? string.Empty;
        OriginalFileName = FileName;
        InitializeFromModule(module);
    }

    /// <summary>Creates a deep copy of the current options.</summary>
    public ModuleSaveOptions Clone()
    {
        var copy = new ModuleSaveOptions();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(ModuleSaveOptions other)
    {
        ArgumentNullException.ThrowIfNull(other);
        FileName = other.FileName;
        OriginalFileName = other.OriginalFileName;
        WritePdb = other.WritePdb;
        UseMixedMode = other.UseMixedMode;
        UseNativeModuleWriter = other.UseNativeModuleWriter;
        ShareMethodBodies = other.ShareMethodBodies;
        AddCheckSum = other.AddCheckSum;
        AddMvidSection = other.AddMvidSection;
        ModuleKind = other.ModuleKind;
        KeepExtraPEData = other.KeepExtraPEData;
        KeepWin32Resources = other.KeepWin32Resources;
        Win32Resources = other.Win32Resources;

        MetadataOptions.Flags = other.MetadataOptions.Flags;
        MetadataOptions.PreserveOtherMetadataStreams = other.MetadataOptions.PreserveOtherMetadataStreams;
        var srcHdr = other.MetadataOptions.MetadataHeaderOptions;
        var hdr = MetadataOptions.MetadataHeaderOptions;
        hdr.Signature = srcHdr.Signature;
        hdr.MajorVersion = srcHdr.MajorVersion;
        hdr.MinorVersion = srcHdr.MinorVersion;
        hdr.Reserved1 = srcHdr.Reserved1;
        hdr.VersionString = srcHdr.VersionString;
        hdr.StorageFlags = srcHdr.StorageFlags;
        hdr.Reserved2 = srcHdr.Reserved2;
        var srcTables = other.MetadataOptions.TablesHeapOptions;
        var tables = MetadataOptions.TablesHeapOptions;
        tables.Reserved1 = srcTables.Reserved1;
        tables.MajorVersion = srcTables.MajorVersion;
        tables.MinorVersion = srcTables.MinorVersion;
        tables.UseENC = srcTables.UseENC;
        tables.ForceBigColumns = srcTables.ForceBigColumns;
        tables.ExtraData = srcTables.ExtraData;
        tables.Log2Rid = srcTables.Log2Rid;
        tables.HasDeletedRows = srcTables.HasDeletedRows;

        Cor20HeaderOptions.MajorRuntimeVersion = other.Cor20HeaderOptions.MajorRuntimeVersion;
        Cor20HeaderOptions.MinorRuntimeVersion = other.Cor20HeaderOptions.MinorRuntimeVersion;
        Cor20HeaderOptions.Flags = other.Cor20HeaderOptions.Flags;
        Cor20HeaderOptions.EntryPoint = other.Cor20HeaderOptions.EntryPoint;

        CopyPe(other.PEHeadersOptions, PEHeadersOptions);
    }

    private static void CopyPe(ModuleSavePEHeadersOptions src, ModuleSavePEHeadersOptions dst)
    {
        dst.Machine = src.Machine;
        dst.TimeDateStamp = src.TimeDateStamp;
        dst.PointerToSymbolTable = src.PointerToSymbolTable;
        dst.NumberOfSymbols = src.NumberOfSymbols;
        dst.Characteristics = src.Characteristics;
        dst.MajorLinkerVersion = src.MajorLinkerVersion;
        dst.MinorLinkerVersion = src.MinorLinkerVersion;
        dst.ImageBase = src.ImageBase;
        dst.SectionAlignment = src.SectionAlignment;
        dst.FileAlignment = src.FileAlignment;
        dst.MajorOperatingSystemVersion = src.MajorOperatingSystemVersion;
        dst.MinorOperatingSystemVersion = src.MinorOperatingSystemVersion;
        dst.MajorImageVersion = src.MajorImageVersion;
        dst.MinorImageVersion = src.MinorImageVersion;
        dst.MajorSubsystemVersion = src.MajorSubsystemVersion;
        dst.MinorSubsystemVersion = src.MinorSubsystemVersion;
        dst.Win32VersionValue = src.Win32VersionValue;
        dst.Subsystem = src.Subsystem;
        dst.DllCharacteristics = src.DllCharacteristics;
        dst.SizeOfStackReserve = src.SizeOfStackReserve;
        dst.SizeOfStackCommit = src.SizeOfStackCommit;
        dst.SizeOfHeapReserve = src.SizeOfHeapReserve;
        dst.SizeOfHeapCommit = src.SizeOfHeapCommit;
        dst.LoaderFlags = src.LoaderFlags;
        dst.NumberOfRvaAndSizes = src.NumberOfRvaAndSizes;
    }

    private void InitializeFromModule(ModuleDef module)
    {
        var mixedMode = CanUseMixedMode(module);
        UseMixedMode = mixedMode;
        UseNativeModuleWriter = false;
        Win32Resources = null;
        ModuleWriterOptionsBase writerOptions = mixedMode
            ? new NativeModuleWriterOptions((ModuleDefMD)module, optimizeImageSize: true)
            : new ModuleWriterOptions(module);
        CopyFromWriterOptions(writerOptions);
        if (mixedMode && writerOptions is NativeModuleWriterOptions native)
        {
            KeepExtraPEData = native.KeepExtraPEData;
            KeepWin32Resources = native.KeepWin32Resources;
        }
        else
        {
            KeepExtraPEData = false;
            KeepWin32Resources = false;
        }
        // Preserve existing AssemblyEditor.SaveAs token-preservation behavior by default.
        MetadataOptions.Flags |= MetadataFlags.PreserveAll;
        WritePdb = CanWritePdb(module);
    }

    private void CopyFromWriterOptions(ModuleWriterOptionsBase options)
    {
        ModuleKind = options.ModuleKind;
        ShareMethodBodies = options.ShareMethodBodies;
        AddCheckSum = options.AddCheckSum;
        AddMvidSection = options.AddMvidSection;
        WritePdb = options.WritePdb;

        var pe = PEHeadersOptions;
        var srcPe = options.PEHeadersOptions;
        pe.Machine = srcPe.Machine;
        pe.TimeDateStamp = srcPe.TimeDateStamp;
        pe.PointerToSymbolTable = srcPe.PointerToSymbolTable;
        pe.NumberOfSymbols = srcPe.NumberOfSymbols;
        pe.Characteristics = srcPe.Characteristics;
        pe.MajorLinkerVersion = srcPe.MajorLinkerVersion;
        pe.MinorLinkerVersion = srcPe.MinorLinkerVersion;
        pe.ImageBase = srcPe.ImageBase;
        pe.SectionAlignment = srcPe.SectionAlignment;
        pe.FileAlignment = srcPe.FileAlignment;
        pe.MajorOperatingSystemVersion = srcPe.MajorOperatingSystemVersion;
        pe.MinorOperatingSystemVersion = srcPe.MinorOperatingSystemVersion;
        pe.MajorImageVersion = srcPe.MajorImageVersion;
        pe.MinorImageVersion = srcPe.MinorImageVersion;
        pe.MajorSubsystemVersion = srcPe.MajorSubsystemVersion;
        pe.MinorSubsystemVersion = srcPe.MinorSubsystemVersion;
        pe.Win32VersionValue = srcPe.Win32VersionValue;
        pe.Subsystem = srcPe.Subsystem;
        pe.DllCharacteristics = srcPe.DllCharacteristics;
        pe.SizeOfStackReserve = srcPe.SizeOfStackReserve;
        pe.SizeOfStackCommit = srcPe.SizeOfStackCommit;
        pe.SizeOfHeapReserve = srcPe.SizeOfHeapReserve;
        pe.SizeOfHeapCommit = srcPe.SizeOfHeapCommit;
        pe.LoaderFlags = srcPe.LoaderFlags;
        pe.NumberOfRvaAndSizes = srcPe.NumberOfRvaAndSizes;

        var cor = Cor20HeaderOptions;
        var srcCor = options.Cor20HeaderOptions;
        cor.MajorRuntimeVersion = srcCor.MajorRuntimeVersion;
        cor.MinorRuntimeVersion = srcCor.MinorRuntimeVersion;
        cor.Flags = srcCor.Flags;
        cor.EntryPoint = srcCor.EntryPoint;

        var md = MetadataOptions;
        var srcMd = options.MetadataOptions;
        md.Flags = srcMd.Flags;
        md.PreserveOtherMetadataStreams = false;
        var hdr = md.MetadataHeaderOptions;
        var srcHdr = srcMd.MetadataHeaderOptions;
        hdr.Signature = srcHdr.Signature;
        hdr.MajorVersion = srcHdr.MajorVersion;
        hdr.MinorVersion = srcHdr.MinorVersion;
        hdr.Reserved1 = srcHdr.Reserved1;
        hdr.VersionString = srcHdr.VersionString;
        hdr.StorageFlags = srcHdr.StorageFlags.HasValue ? (byte)srcHdr.StorageFlags.Value : null;
        hdr.Reserved2 = srcHdr.Reserved2;
        var tables = md.TablesHeapOptions;
        var srcTables = srcMd.TablesHeapOptions;
        tables.Reserved1 = srcTables.Reserved1;
        tables.MajorVersion = srcTables.MajorVersion;
        tables.MinorVersion = srcTables.MinorVersion;
        tables.UseENC = srcTables.UseENC;
        tables.ForceBigColumns = srcTables.ForceBigColumns;
        tables.ExtraData = srcTables.ExtraData;
        tables.Log2Rid = srcTables.Log2Rid;
        tables.HasDeletedRows = srcTables.HasDeletedRows;
    }

    /// <summary>Returns the first validation error for the current options, or null when valid.</summary>
    public string? GetValidationError(ModuleDef module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (WritePdb && module.PdbState is null)
            return "The loaded module has no PDB metadata to save.";
        if (UseMixedMode && module is not ModuleDefMD)
            return "Mixed-mode saving requires a module loaded from disk (ModuleDefMD).";
        if (UseMixedMode && module is ModuleDefMD md && md.IsILOnly)
            return "Mixed-mode saving is only supported for mixed-mode (non-IL-only) modules.";
        if (UseNativeModuleWriter && module is not ModuleDefMD)
            return "Native module writing requires a module loaded from disk (ModuleDefMD).";
        if (MetadataOptions.MetadataHeaderOptions.VersionString is { } versionString)
        {
            var length = Encoding.UTF8.GetByteCount(versionString) + 1;
            if (length > 256)
                return "VersionString is too long (max 255 UTF-8 bytes plus null terminator).";
        }
        if (PEHeadersOptions.FileAlignment == 0)
            return "FileAlignment cannot be zero.";
        if (PEHeadersOptions.SectionAlignment == 0)
            return "SectionAlignment cannot be zero.";
        if (PEHeadersOptions.NumberOfRvaAndSizes is > 16)
            return "NumberOfRvaAndSizes cannot be greater than 16.";
        return null;
    }

    /// <summary>Builds real dnlib writer options from this model. Throws on invalid options.</summary>
    public ModuleWriterOptionsBase CreateWriterOptions(ModuleDef module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var error = GetValidationError(module);
        if (error is not null)
            throw new InvalidOperationException(error);

        ModuleWriterOptionsBase options;
        bool native = (UseMixedMode || UseNativeModuleWriter) && module is ModuleDefMD;
        if (native)
        {
            var nativeOptions = new NativeModuleWriterOptions((ModuleDefMD)module, optimizeImageSize: true)
            {
                KeepExtraPEData = KeepExtraPEData,
                KeepWin32Resources = KeepWin32Resources,
            };
            options = nativeOptions;
        }
        else
        {
            options = new ModuleWriterOptions(module);
        }

        var pe = PEHeadersOptions;
        var dstPe = options.PEHeadersOptions;
        dstPe.Machine = pe.Machine;
        dstPe.TimeDateStamp = pe.TimeDateStamp;
        dstPe.PointerToSymbolTable = pe.PointerToSymbolTable;
        dstPe.NumberOfSymbols = pe.NumberOfSymbols;
        dstPe.Characteristics = pe.Characteristics;
        dstPe.MajorLinkerVersion = pe.MajorLinkerVersion;
        dstPe.MinorLinkerVersion = pe.MinorLinkerVersion;
        dstPe.ImageBase = pe.ImageBase;
        dstPe.SectionAlignment = pe.SectionAlignment;
        dstPe.FileAlignment = pe.FileAlignment;
        dstPe.MajorOperatingSystemVersion = pe.MajorOperatingSystemVersion;
        dstPe.MinorOperatingSystemVersion = pe.MinorOperatingSystemVersion;
        dstPe.MajorImageVersion = pe.MajorImageVersion;
        dstPe.MinorImageVersion = pe.MinorImageVersion;
        dstPe.MajorSubsystemVersion = pe.MajorSubsystemVersion;
        dstPe.MinorSubsystemVersion = pe.MinorSubsystemVersion;
        dstPe.Win32VersionValue = pe.Win32VersionValue;
        dstPe.Subsystem = pe.Subsystem;
        dstPe.DllCharacteristics = pe.DllCharacteristics;
        dstPe.SizeOfStackReserve = pe.SizeOfStackReserve;
        dstPe.SizeOfStackCommit = pe.SizeOfStackCommit;
        dstPe.SizeOfHeapReserve = pe.SizeOfHeapReserve;
        dstPe.SizeOfHeapCommit = pe.SizeOfHeapCommit;
        dstPe.LoaderFlags = pe.LoaderFlags;
        dstPe.NumberOfRvaAndSizes = pe.NumberOfRvaAndSizes;

        var cor = Cor20HeaderOptions;
        var dstCor = options.Cor20HeaderOptions;
        dstCor.MajorRuntimeVersion = cor.MajorRuntimeVersion;
        dstCor.MinorRuntimeVersion = cor.MinorRuntimeVersion;
        dstCor.Flags = cor.Flags;
        dstCor.EntryPoint = cor.EntryPoint;

        options.Win32Resources = Win32Resources;
        var md = MetadataOptions;
        var dstMd = options.MetadataOptions;
        dstMd.Flags = md.Flags | MetadataFlags.RoslynSortInterfaceImpl;
        var hdr = md.MetadataHeaderOptions;
        var dstHdr = dstMd.MetadataHeaderOptions;
        dstHdr.Signature = hdr.Signature;
        dstHdr.MajorVersion = hdr.MajorVersion;
        dstHdr.MinorVersion = hdr.MinorVersion;
        dstHdr.Reserved1 = hdr.Reserved1;
        dstHdr.VersionString = string.IsNullOrEmpty(hdr.VersionString) ? null : hdr.VersionString;
        dstHdr.StorageFlags = hdr.StorageFlags.HasValue ? (StorageFlags)hdr.StorageFlags.Value : null;
        dstHdr.Reserved2 = hdr.Reserved2;
        var tables = md.TablesHeapOptions;
        var dstTables = dstMd.TablesHeapOptions;
        dstTables.Reserved1 = tables.Reserved1;
        dstTables.MajorVersion = tables.MajorVersion;
        dstTables.MinorVersion = tables.MinorVersion;
        dstTables.UseENC = tables.UseENC;
        dstTables.ForceBigColumns = tables.ForceBigColumns;
        dstTables.ExtraData = tables.ExtraData;
        dstTables.Log2Rid = tables.Log2Rid;
        dstTables.HasDeletedRows = tables.HasDeletedRows;

        if (md.PreserveOtherMetadataStreams && module is ModuleDefMD modMd)
        {
            if (modMd.Metadata.GuidStream.StartOffset != 0)
                dstMd.Flags |= MetadataFlags.AlwaysCreateGuidHeap;
            if (modMd.Metadata.StringsStream.StartOffset != 0)
                dstMd.Flags |= MetadataFlags.AlwaysCreateStringsHeap;
            if (modMd.Metadata.USStream.StartOffset != 0)
                dstMd.Flags |= MetadataFlags.AlwaysCreateUSHeap;
            if (modMd.Metadata.BlobStream.StartOffset != 0)
                dstMd.Flags |= MetadataFlags.AlwaysCreateBlobHeap;
            dstMd.PreserveHeapOrder(module, addCustomHeaps: true);
        }

        if (!native && (module.ManagedEntryPoint is not null || module.NativeEntryPoint == 0) &&
            dstCor.Flags is { } corFlags)
        {
            dstCor.Flags = corFlags & ~ComImageFlags.NativeEntryPoint;
        }

        options.WritePdb = WritePdb;
        options.ShareMethodBodies = ShareMethodBodies;
        options.AddCheckSum = AddCheckSum;
        options.AddMvidSection = AddMvidSection;
        options.ModuleKind = ModuleKind;
        return options;
    }
}
