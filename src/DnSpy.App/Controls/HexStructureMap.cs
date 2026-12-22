using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.PE;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Controls;

/// <summary>One PE/metadata structure range shown in hex tooltips.</summary>
public sealed record HexStructureRange(long Start, long Length, string Description, long? ReferenceOffset = null,
	uint? Token = null, string? ResourceName = null)
{
	public long End => Start + Length;
	public bool Contains(long offset) => offset >= Start && offset < End;
	public bool HasNavigationTarget => Token is not null || !string.IsNullOrEmpty(ResourceName);
	public override string ToString() => Description;
}

/// <summary>
/// Maps file offsets in a PE image to human-readable headers, sections, metadata streams/tables,
/// resources and method bodies. Used by the hex viewer structure tooltip/reference commands.
/// </summary>
public sealed class HexStructureMap
{
	private readonly List<HexStructureRange> _ranges;

	private HexStructureMap(List<HexStructureRange> ranges) => _ranges = ranges;

	public IReadOnlyList<HexStructureRange> Ranges => _ranges;

	public HexStructureRange? Find(long offset)
	{
		HexStructureRange? best = null;
		foreach (var range in _ranges)
		{
			if (!range.Contains(offset))
				continue;
			if (best is null || range.Length <= best.Length)
				best = range;
		}
		return best;
	}

	public static HexStructureMap TryBuild(LoadedAssembly? assembly, byte[] bytes)
	{
		var ranges = new List<HexStructureRange>();
		if (bytes is null || bytes.Length == 0)
			return new HexStructureMap(ranges);
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			var headers = pe.PEHeaders;
			if (headers.PEHeader is null)
				return new HexStructureMap(ranges);
			int peOffset = headers.PEHeaderStartOffset - 4;
			if (peOffset < 0)
				peOffset = 0x3C;
			// DOS header (e_lfanew field is at 0x3C)
			ranges.Add(new HexStructureRange(0, Math.Min(0x40, bytes.Length), "DOS Header", peOffset < bytes.Length ? peOffset : null));
			if (peOffset >= 0 && peOffset + 4 <= bytes.Length)
				ranges.Add(new HexStructureRange(peOffset, 4, "PE Signature", peOffset + 4));
			int fileHeaderOffset = peOffset + 4;
			if (fileHeaderOffset + 20 <= bytes.Length)
				ranges.Add(new HexStructureRange(fileHeaderOffset, 20, "COFF File Header", headers.PEHeaderStartOffset));
			int optionalSize = headers.CoffHeader.SizeOfOptionalHeader;
			int optionalOffset = headers.PEHeaderStartOffset;
			if (optionalSize > 0 && optionalOffset + optionalSize <= bytes.Length)
				ranges.Add(new HexStructureRange(optionalOffset, optionalSize, "Optional Header"));
			int sectionOffset = optionalOffset + optionalSize;
			for (int i = 0; i < headers.SectionHeaders.Length; i++)
			{
				var section = headers.SectionHeaders[i];
				long headerStart = sectionOffset + i * 40L;
				if (headerStart + 40 <= bytes.Length)
					ranges.Add(new HexStructureRange(headerStart, 40, $"Section Header: {section.Name}"));
				long rawStart = section.PointerToRawData;
				long rawSize = section.SizeOfRawData;
				if (rawStart >= 0 && rawSize > 0 && rawStart < bytes.Length)
					ranges.Add(new HexStructureRange(rawStart, Math.Min(rawSize, bytes.Length - rawStart),
						$"Section {section.Name} (RVA 0x{section.VirtualAddress:X8})"));
			}
			int corHeaderOffset = headers.CorHeaderStartOffset;
			if (corHeaderOffset > 0 && corHeaderOffset + 72 <= bytes.Length)
				ranges.Add(new HexStructureRange(corHeaderOffset, 72, "CLR Header"));
			int metadataStart = headers.MetadataStartOffset;
			int metadataSize = headers.MetadataSize;
			if (metadataStart > 0 && metadataSize > 0 && metadataStart < bytes.Length)
			{
				ranges.Add(new HexStructureRange(metadataStart, Math.Min(metadataSize, bytes.Length - metadataStart), "CLR Metadata"));
				try
				{
					var reader = pe.GetMetadataReader();
					// Metadata streams from dnlib preserve names and offsets.
					ModuleDefMD? md = null;
					try
					{
						if (assembly?.Module is ModuleDefMD amd)
							md = amd;
					}
					catch { md = null; }
					if (md?.Metadata?.MetadataHeader?.StreamHeaders is { } streamHeaders)
					{
						foreach (var stream in streamHeaders)
						{
							long start = metadataStart + (long)stream.Offset;
							long size = (long)stream.StreamSize;
							if (start >= 0 && start < bytes.Length && size > 0)
								ranges.Add(new HexStructureRange(start, Math.Min(size, bytes.Length - start),
									$"Metadata Stream {stream.Name} (offset 0x{stream.Offset:X}, size 0x{stream.StreamSize:X})"));
						}
					}
					AddMetadataTableRanges(reader, metadataStart, bytes.Length, ranges);
					AddModuleEntities(assembly, bytes, ranges);
				}
				catch
				{
					// Malformed metadata: header/section ranges are still useful.
				}
			}
		}
		catch
		{
			// Non-PE data has no structure map.
		}
		return new HexStructureMap(ranges);
	}

	private static void AddMetadataTableRanges(MetadataReader reader, int metadataStart, int fileLength, List<HexStructureRange> ranges)
	{
		foreach (TableIndex table in Enum.GetValues<TableIndex>())
		{
			int rows;
			try { rows = reader.GetTableRowCount(table); }
			catch { continue; }
			if (rows <= 0)
				continue;
			int offset;
			int rowSize;
			try
			{
				offset = reader.GetTableMetadataOffset(table);
				rowSize = reader.GetTableRowSize(table);
			}
			catch { continue; }
			long start = metadataStart + (long)offset;
			long length = (long)rows * rowSize;
			if (start < 0 || start >= fileLength || length <= 0)
				continue;
			ranges.Add(new HexStructureRange(start, Math.Min(length, fileLength - start),
				$"Metadata Table {table} ({rows} row{(rows == 1 ? "" : "s")}, row size {rowSize})"));
		}
	}

	private static void AddModuleEntities(LoadedAssembly? assembly, byte[] bytes, List<HexStructureRange> ranges)
	{
		if (assembly is null)
			return;
		var module = assembly.Module;
		try
		{
			// Embedded manifest resources
			RVA resourcesRva = default;
			try
			{
				if (module is ModuleDefMD md && md.Metadata?.ImageCor20Header is { } cor)
					resourcesRva = cor.Resources.VirtualAddress;
			}
			catch { }
			foreach (var resource in module.Resources)
			{
				if (resource is not EmbeddedResource embedded)
					continue;
				try
				{
					long length = embedded.CreateReader().Length;
					long offset = resourcesRva != 0
						? HexAddressing.RvaToFileOffset(bytes, (long)resourcesRva + (long)(resource.Offset ?? 0))
						: -1;
					if (offset >= 0 && offset < bytes.Length && length > 0)
					{
						ranges.Add(new HexStructureRange(offset, Math.Min(length, bytes.Length - offset),
							$"Resource {resource.Name} ({length} bytes)", ResourceName: resource.Name?.String));
					}
				}
				catch { }
			}
		}
		catch { }
		try
		{
			foreach (var type in module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					if (method.RVA == 0)
						continue;
					long offset = HexAddressing.RvaToFileOffset(bytes, (long)method.RVA);
					if (offset < 0 || offset >= bytes.Length)
						continue;
					long length = 1;
					try
					{
						length = method.Body is { Instructions.Count: > 0 } body ? body.Instructions[^1].Offset + 1 : 0;
					}
					catch { }
					var display = DisplayFormatter.FormatMethodSignature(method);
					ranges.Add(new HexStructureRange(offset, Math.Max(1, Math.Min(length, bytes.Length - offset)),
						$"Method {type.FullName}::{display} (token 0x{method.MDToken.Raw:X8})", Token: method.MDToken.Raw));
				}
				foreach (var field in type.Fields)
				{
					if (field.RVA == 0)
						continue;
					long offset = HexAddressing.RvaToFileOffset(bytes, (long)field.RVA);
					if (offset < 0 || offset >= bytes.Length)
						continue;
					ranges.Add(new HexStructureRange(offset, Math.Min(64, bytes.Length - offset),
						$"Field initial value {type.FullName}::{field.Name} (token 0x{field.MDToken.Raw:X8})", Token: field.MDToken.Raw));
				}
			}
		}
		catch { }
	}
}

public static partial class HexAddressing
{
	/// <summary>Converts a metadata token to its file offset in the PE image.</summary>
	public static bool TryTokenToFileOffset(byte[] bytes, uint token, out long offset, out string description)
	{
		offset = -1;
		description = string.Empty;
		if (bytes is null || bytes.Length == 0 || token == 0)
			return false;
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			if (!pe.HasMetadata)
				return false;
			var reader = pe.GetMetadataReader();
			var table = (TableIndex)(token >> 24);
			int rid = (int)(token & 0x00FFFFFF);
			if (rid <= 0 || (int)table < 0 || (int)table >= 64)
				return false;
			int rows = reader.GetTableRowCount(table);
			if (rid > rows)
				return false;
			long start = pe.PEHeaders.MetadataStartOffset;
			offset = start + reader.GetTableMetadataOffset(table) + (long)(rid - 1) * reader.GetTableRowSize(table);
			description = $"Metadata {table} row {rid} (token 0x{token:X8})";
			return offset >= 0 && offset < bytes.Length;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>Converts table-name/row syntax (e.g. "TypeDef 6") or token text to a file offset.</summary>
	public static bool TryTableRowToFileOffset(byte[] bytes, string text, out long offset, out string description)
	{
		offset = -1;
		description = string.Empty;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		if (!MetadataTokenParser.TryParseTableRow(text, out var parsed, out var error) || !string.IsNullOrEmpty(error))
			return false;
		return TryTokenToFileOffset(bytes, parsed.Token, out offset, out description);
	}
}
