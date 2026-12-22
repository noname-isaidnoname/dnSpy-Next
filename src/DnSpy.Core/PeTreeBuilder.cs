using System.Globalization;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>Real PE/CLR metadata field shown as a leaf row under the PE node.</summary>
public sealed record PeFieldInfo(string Name, string Value)
{
    public override string ToString() => $"{Name}: {Value}";
}

/// <summary>Builds the expandable PE / metadata structure tree using real dnlib PEReader values.</summary>
internal static class PeTreeBuilder
{
    public static AssemblyTreeNode BuildPeNode(LoadedAssembly assembly, ModuleDef? module = null)
    {
        IPEImage? pe = null;
        ModuleDefMD? md = null;
        try
        {
            md = (module ?? assembly.Module) as ModuleDefMD;
            pe = md?.Metadata?.PEImage;
        }
        catch
        {
            pe = null;
        }
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            "PE",
            "PE",
            assembly,
            fullName: "PE",
            detail: $"PE structure — {assembly.Path}",
            iconHint: "ModuleFile",
            metadataObject: pe,
            childrenFactory: pe is null ? null : () => BuildPeChildren(assembly, pe, md),
            hasChildren: pe is not null,
            category: AssemblyNodeCategory.Pe);
    }

    private static IReadOnlyList<AssemblyTreeNode> BuildPeChildren(LoadedAssembly assembly, IPEImage pe, ModuleDefMD? md)
    {
        var result = new List<AssemblyTreeNode>();
        try
        {
            var nt = pe.ImageNTHeaders;
            var dos = pe.ImageDosHeader;
            var file = nt.FileHeader;
            var opt = nt.OptionalHeader;
            result.Add(Group(assembly, "DOS Header", "pe:dos",
            [
                new PeFieldInfo("NT headers offset", Hex((uint)dos.NTHeadersOffset)),
            ]));
            result.Add(Group(assembly, "File Header", "pe:file",
            [
                new PeFieldInfo("Machine", $"{file.Machine} (0x{(ushort)file.Machine:X4})"),
                new PeFieldInfo("Number of sections", file.NumberOfSections.ToString(CultureInfo.InvariantCulture)),
                new PeFieldInfo("Time date stamp", $"0x{file.TimeDateStamp:X8}"),
                new PeFieldInfo("Pointer to symbol table", Hex(file.PointerToSymbolTable)),
                new PeFieldInfo("Number of symbols", file.NumberOfSymbols.ToString(CultureInfo.InvariantCulture)),
                new PeFieldInfo("Size of optional header", file.SizeOfOptionalHeader.ToString(CultureInfo.InvariantCulture)),
                new PeFieldInfo("Characteristics", $"0x{(ushort)file.Characteristics:X4}"),
            ]));
            result.Add(Group(assembly, "Optional Header", "pe:optional",
            [
                new PeFieldInfo("Magic", $"{opt.Magic} (0x{(ushort)opt.Magic:X4})"),
                new PeFieldInfo("Linker version", $"{opt.MajorLinkerVersion}.{opt.MinorLinkerVersion}"),
                new PeFieldInfo("Size of code", Hex(opt.SizeOfCode)),
                new PeFieldInfo("Size of initialized data", Hex(opt.SizeOfInitializedData)),
                new PeFieldInfo("Size of uninitialized data", Hex(opt.SizeOfUninitializedData)),
                new PeFieldInfo("Address of entry point", Hex(opt.AddressOfEntryPoint)),
                new PeFieldInfo("Base of code", Hex(opt.BaseOfCode)),
                new PeFieldInfo("Base of data", Hex(opt.BaseOfData)),
                new PeFieldInfo("Image base", Hex(opt.ImageBase)),
                new PeFieldInfo("Section alignment", Hex(opt.SectionAlignment)),
                new PeFieldInfo("File alignment", Hex(opt.FileAlignment)),
                new PeFieldInfo("OS version", $"{opt.MajorOperatingSystemVersion}.{opt.MinorOperatingSystemVersion}"),
                new PeFieldInfo("Image version", $"{opt.MajorImageVersion}.{opt.MinorImageVersion}"),
                new PeFieldInfo("Subsystem version", $"{opt.MajorSubsystemVersion}.{opt.MinorSubsystemVersion}"),
                new PeFieldInfo("Win32 version value", Hex(opt.Win32VersionValue)),
                new PeFieldInfo("Size of image", Hex(opt.SizeOfImage)),
                new PeFieldInfo("Size of headers", Hex(opt.SizeOfHeaders)),
                new PeFieldInfo("Check sum", Hex(opt.CheckSum)),
                new PeFieldInfo("Subsystem", opt.Subsystem.ToString()),
                new PeFieldInfo("DLL characteristics", $"0x{(ushort)opt.DllCharacteristics:X4}"),
                new PeFieldInfo("Size of stack reserve", Hex(opt.SizeOfStackReserve)),
                new PeFieldInfo("Size of stack commit", Hex(opt.SizeOfStackCommit)),
                new PeFieldInfo("Size of heap reserve", Hex(opt.SizeOfHeapReserve)),
                new PeFieldInfo("Size of heap commit", Hex(opt.SizeOfHeapCommit)),
                new PeFieldInfo("Loader flags", Hex(opt.LoaderFlags)),
                new PeFieldInfo("Number of RVA and sizes", opt.NumberOfRvaAndSizes.ToString(CultureInfo.InvariantCulture)),
            ]));

            var sectionHeaders = pe.ImageSectionHeaders;
            if (sectionHeaders.Count > 0)
            {
                var sectionNodes = sectionHeaders.Select(section => new AssemblyTreeNode(
                    AssemblyNodeKind.Folder,
                    GetSectionName(section),
                    GetSectionName(section),
                    assembly,
                    fullName: $"pe:section:{GetSectionName(section)}",
                    detail: $"Section {GetSectionName(section)} — RVA {Hex(section.VirtualAddress)}, raw {Hex(section.PointerToRawData)}, size {Hex(section.SizeOfRawData)}",
                    iconHint: "Folder",
                    category: AssemblyNodeCategory.PeHeader,
                    childrenFactory: () => new List<AssemblyTreeNode>
                    {
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Virtual size", Hex(section.VirtualSize))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Virtual address", Hex(section.VirtualAddress))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Size of raw data", Hex(section.SizeOfRawData))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Pointer to raw data", Hex(section.PointerToRawData))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Pointer to relocations", Hex(section.PointerToRelocations))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Number of relocations", section.NumberOfRelocations.ToString(CultureInfo.InvariantCulture))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Pointer to line numbers", Hex(section.PointerToLinenumbers))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Number of line numbers", section.NumberOfLinenumbers.ToString(CultureInfo.InvariantCulture))),
                        Field(assembly, $"pe:section:{section.Name}", new PeFieldInfo("Characteristics", $"0x{section.Characteristics:X8}")),
                    },
                    hasChildren: true)).ToList();
                result.Add(new AssemblyTreeNode(
                    AssemblyNodeKind.Folder,
                    $"Section Headers ({sectionHeaders.Count})",
                    $"Section Headers ({sectionHeaders.Count})",
                    assembly,
                    fullName: "pe:sections",
                    detail: $"PE section headers ({sectionHeaders.Count})",
                    iconHint: "Folder",
                    category: AssemblyNodeCategory.PeHeader,
                    childrenFactory: () => sectionNodes,
                    hasChildren: sectionNodes.Count > 0));
            }

            if (md?.Metadata is { } metadata)
            {
                var clrFields = new List<PeFieldInfo>();
                if (metadata.ImageCor20Header is { } cor20 && cor20.CB != 0)
                {
                    clrFields.Add(new PeFieldInfo("Header size (cb)", cor20.CB.ToString(CultureInfo.InvariantCulture)));
                    clrFields.Add(new PeFieldInfo("Runtime version", $"{cor20.MajorRuntimeVersion}.{cor20.MinorRuntimeVersion}"));
                    clrFields.Add(new PeFieldInfo("Metadata", $"{Hex(cor20.Metadata.VirtualAddress)} (size {Hex(cor20.Metadata.Size)})"));
                    clrFields.Add(new PeFieldInfo("Flags", $"0x{(uint)cor20.Flags:X8}"));
                    clrFields.Add(new PeFieldInfo("Entry point token/RVA", Hex(cor20.EntryPointToken_or_RVA)));
                    clrFields.Add(new PeFieldInfo("Resources", $"{Hex(cor20.Resources.VirtualAddress)} (size {Hex(cor20.Resources.Size)})"));
                    clrFields.Add(new PeFieldInfo("Strong name signature", $"{Hex(cor20.StrongNameSignature.VirtualAddress)} (size {Hex(cor20.StrongNameSignature.Size)})"));
                    clrFields.Add(new PeFieldInfo("Code manager table", $"{Hex(cor20.CodeManagerTable.VirtualAddress)} (size {Hex(cor20.CodeManagerTable.Size)})"));
                    clrFields.Add(new PeFieldInfo("VTable fixups", $"{Hex(cor20.VTableFixups.VirtualAddress)} (size {Hex(cor20.VTableFixups.Size)})"));
                    clrFields.Add(new PeFieldInfo("Export address table jumps", $"{Hex(cor20.ExportAddressTableJumps.VirtualAddress)} (size {Hex(cor20.ExportAddressTableJumps.Size)})"));
                }
                if (clrFields.Count > 0)
                    result.Add(Group(assembly, "CLR Header", "pe:clr", clrFields));

                var metadataChildren = new List<AssemblyTreeNode>();
                var headerFields = new List<PeFieldInfo>
                {
                    new("Version string", metadata.VersionString ?? ""),
                    new("MVID", (md.Mvid ?? Guid.Empty).ToString()),
                    new("Streams", metadata.MetadataHeader?.Streams.ToString(CultureInfo.InvariantCulture) ?? "0"),
                };
                if (metadata.MetadataHeader is { } mh)
                {
                    headerFields.Add(new PeFieldInfo("Metadata header version", $"{mh.MajorVersion}.{mh.MinorVersion}"));
                    headerFields.Add(new PeFieldInfo("Storage flags", $"0x{(uint)mh.Flags:X4}"));
                    metadataChildren.Add(Group(assembly, "Header", "pe:metadata:header", headerFields));
                    var streams = mh.StreamHeaders ?? new List<StreamHeader>();
                    if (streams.Count > 0)
                    {
                        var streamNodes = streams.Select(stream => new AssemblyTreeNode(
                            AssemblyNodeKind.Folder,
                            stream.Name ?? "?",
                            stream.Name ?? "?",
                            assembly,
                            fullName: $"pe:stream:{stream.Name}",
                            detail: $"Metadata stream {stream.Name}: offset {Hex(stream.Offset)}, size {Hex(stream.StreamSize)}",
                            iconHint: "TextFile",
                            category: AssemblyNodeCategory.PeField,
                            childrenFactory: () => new List<AssemblyTreeNode>
                            {
                                Field(assembly, $"pe:stream:{stream.Name}", new PeFieldInfo("Offset", Hex(stream.Offset))),
                                Field(assembly, $"pe:stream:{stream.Name}", new PeFieldInfo("Size", Hex(stream.StreamSize))),
                            },
                            hasChildren: true)).ToList();
                        metadataChildren.Add(new AssemblyTreeNode(
                            AssemblyNodeKind.Folder,
                            $"Streams ({streamNodes.Count})",
                            $"Streams ({streamNodes.Count})",
                            assembly,
                            fullName: "pe:streams",
                            detail: "Metadata streams (#~, #Strings, #US, #GUID, #Blob, ...)",
                            iconHint: "Folder",
                            category: AssemblyNodeCategory.PeHeader,
                            childrenFactory: () => streamNodes,
                            hasChildren: true));
                    }
                }
                var tableFields = BuildMetadataTableSummary(md);
                metadataChildren.Add(Group(assembly, "Tables", "pe:tables", tableFields));
                result.Add(new AssemblyTreeNode(
                    AssemblyNodeKind.Folder,
                    "Metadata",
                    "Metadata",
                    assembly,
                    fullName: "pe:metadata",
                    detail: "CLR metadata header, heap streams and table row counts",
                    iconHint: "Folder",
                    metadataObject: metadata,
                    category: AssemblyNodeCategory.PeHeader,
                    childrenFactory: () => metadataChildren,
                    hasChildren: metadataChildren.Count > 0));
            }
        }
        catch
        {
            // PE tree is best-effort; never break assembly loading on odd images.
        }
        return result;
    }

    private static List<PeFieldInfo> BuildMetadataTableSummary(ModuleDefMD md)
    {
        var fields = new List<PeFieldInfo>();
        try
        {
            int types = 0, methods = 0, fieldsCount = 0, properties = 0, events = 0;
            foreach (var type in md.GetTypes())
            {
                types++;
                methods += type.Methods.Count;
                fieldsCount += type.Fields.Count;
                properties += type.Properties.Count;
                events += type.Events.Count;
            }
            fields.Add(new PeFieldInfo("TypeDef rows", types.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("MethodDef rows", methods.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("Field rows", fieldsCount.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("Property rows", properties.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("Event rows", events.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("TypeRef rows", md.GetTypeRefs().Count().ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("AssemblyRef rows", md.GetAssemblyRefs().Count().ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("ModuleRef rows", md.GetModuleRefs().Count().ToString(CultureInfo.InvariantCulture)));
            fields.Add(new PeFieldInfo("Resource rows", md.Resources.Count.ToString(CultureInfo.InvariantCulture)));
        }
        catch
        {
            // ignore malformed metadata tables
        }
        return fields;
    }

    private static string GetSectionName(ImageSectionHeader section)
    {
        var display = section.DisplayName;
        if (!string.IsNullOrWhiteSpace(display))
            return display!;
        var rawName = section.Name;
        if (rawName is null || rawName.Length == 0)
            return "?";
        var text = System.Text.Encoding.ASCII.GetString(rawName).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(text) ? "?" : text;
    }

    private static AssemblyTreeNode Group(LoadedAssembly assembly, string name, string key, IReadOnlyList<PeFieldInfo> fields)
    {
        return new AssemblyTreeNode(
            AssemblyNodeKind.Folder,
            name,
            name,
            assembly,
            fullName: key,
            detail: name,
            iconHint: "Folder",
            category: AssemblyNodeCategory.PeHeader,
            childrenFactory: () => fields.Select(f => Field(assembly, key, f)).ToList(),
            hasChildren: fields.Count > 0);
    }

    private static AssemblyTreeNode Field(LoadedAssembly assembly, string groupKey, PeFieldInfo field)
    {
        return new AssemblyTreeNode(
            AssemblyNodeKind.Reference,
            field.Name,
            $"{field.Name}: {field.Value}",
            assembly,
            fullName: $"{groupKey}:{field.Name}",
            detail: $"{field.Name}: {field.Value}",
            iconHint: "TextFile",
            metadataObject: field,
            category: AssemblyNodeCategory.PeField);
    }

    private static string Hex(ulong value) => $"0x{value:X8}";
    private static string Hex(uint value) => $"0x{value:X8}";
    private static string Hex(RVA rva) => $"0x{(uint)rva:X8}";
}
