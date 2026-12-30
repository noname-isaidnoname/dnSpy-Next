using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Controls;

/// <summary>High-level classification of a hex structure range (drives colorization/margins).</summary>
public enum HexStructureCategory
{
	Other,
	DosHeader,
	PeHeader,
	OptionalHeader,
	SectionHeader,
	Section,
	CorHeader,
	Metadata,
	MetadataTable,
	MetadataHeap,
	Method,
	Field,
	Resource,
}

/// <summary>One PE/metadata structure range shown in hex tooltips.</summary>
public sealed record HexStructureRange(long Start, long Length, string Description, long? ReferenceOffset = null,
	uint? Token = null, string? ResourceName = null, HexStructureCategory Category = HexStructureCategory.Other,
	bool IsNestedFile = false)
{
	public long End => Start + Length;
	public bool Contains(long offset) => offset >= Start && offset < End;
	public bool HasNavigationTarget => Token is not null || !string.IsNullOrEmpty(ResourceName);
	public override string ToString() => Description;
}

/// <summary>One column of a metadata table (name/offset/size/ECMA column type).</summary>
public sealed record HexMetadataColumnInfo(byte Index, string Name, int Offset, int Size, ColumnSize ColumnSize);

/// <summary>Description of an ECMA-335 metadata table with file offsets.</summary>
public sealed class HexMetadataTableInfo
{
	public Table Table { get; }
	public string Name { get; }
	public long StartOffset { get; }
	public int RowSize { get; }
	public uint Rows { get; }
	public IReadOnlyList<HexMetadataColumnInfo> Columns { get; }
	public long EndOffset => StartOffset + (long)RowSize * Rows;

	public HexMetadataTableInfo(Table table, string name, long startOffset, int rowSize, uint rows, IReadOnlyList<HexMetadataColumnInfo> columns)
	{
		Table = table;
		Name = name;
		StartOffset = startOffset;
		RowSize = rowSize;
		Rows = rows;
		Columns = columns;
	}

	public long GetRowOffset(uint rid) => StartOffset + (long)(rid - 1) * RowSize;
}

/// <summary>Kind of an editable metadata/PE field.</summary>
public enum HexFieldEditKind
{
	Flags,
	Enum,
}

/// <summary>One checkable entry of an editable flags/enum field.</summary>
public sealed record HexFieldOption(string Name, ulong Mask, ulong Value, bool IsToggle = true);

/// <summary>Editable flags/enum field (baseline FlagsData/EnumData).</summary>
public sealed class HexEditableField
{
	public long Start { get; }
	public int Length { get; }
	public bool BigEndian { get; }
	public string Name { get; }
	public HexFieldEditKind Kind { get; }
	public IReadOnlyList<HexFieldOption> Options { get; }

	public long End => Start + Length;

	public HexEditableField(long start, int length, string name, HexFieldEditKind kind, IReadOnlyList<HexFieldOption> options, bool bigEndian = false)
	{
		Start = start;
		Length = length;
		Name = name;
		Kind = kind;
		Options = options;
		BigEndian = bigEndian;
	}

	public bool Contains(long offset) => offset >= Start && offset < Start + Length;

	public ulong ReadValue(byte[] bytes)
	{
		ulong value = 0;
		if (bytes is null || Start < 0 || Start + Length > bytes.Length)
			return 0;
		if (BigEndian)
		{
			for (int i = 0; i < Length; i++)
				value = (value << 8) | bytes[Start + i];
		}
		else
		{
			for (int i = Length - 1; i >= 0; i--)
				value = (value << 8) | bytes[Start + i];
		}
		return value;
	}

	public byte[] WriteValue(ulong value)
	{
		var data = new byte[Length];
		if (BigEndian)
		{
			for (int i = Length - 1; i >= 0; i--)
			{
				data[i] = (byte)value;
				value >>= 8;
			}
		}
		else
		{
			for (int i = 0; i < Length; i++)
			{
				data[i] = (byte)value;
				value >>= 8;
			}
		}
		return data;
	}

	public bool IsChecked(byte[] bytes, int optionIndex)
	{
		if ((uint)optionIndex >= (uint)Options.Count)
			return false;
		var option = Options[optionIndex];
		ulong value = ReadValue(bytes);
		return Kind == HexFieldEditKind.Enum || !option.IsToggle
			? value == option.Value
			: (value & option.Mask) == option.Value;
	}

	public bool TryToggle(byte[] bytes, int optionIndex, out byte[] newData)
	{
		newData = Array.Empty<byte>();
		if ((uint)optionIndex >= (uint)Options.Count)
			return false;
		var option = Options[optionIndex];
		ulong current = ReadValue(bytes);
		ulong next;
		if (Kind == HexFieldEditKind.Enum)
			next = option.Value;
		else if (!option.IsToggle)
			next = (current & ~option.Mask) | option.Value;
		else if ((current & option.Mask) != 0)
			next = current & ~option.Mask;
		else
			next = (current & ~option.Mask) | option.Value;
		if (next == current)
			return false;
		newData = WriteValue(next);
		return true;
	}
}

/// <summary>Resolved reference for Follow Field Value Reference / Go to Code or Structure.</summary>
public sealed record HexReference(long TargetOffset, long TargetLength, uint? Token, string? ResourceName, string Description);

/// <summary>
/// Maps file offsets in a PE image to human-readable headers, sections, metadata streams/tables,
/// resources and method bodies and resolves metadata/PE field references.
/// </summary>
public sealed class HexStructureMap
{
	private readonly List<HexStructureRange> _ranges;
	private readonly List<HexMetadataTableInfo> _tables;
	private readonly Dictionary<Table, HexMetadataTableInfo> _tablesByTable;
	private readonly List<HexEditableField> _editableFields;
	private readonly List<PeFieldReference> _peFieldRefs;
	private readonly Dictionary<string, (long Start, long Length)> _heaps;
	private readonly long _dosLfanewTarget;

	private sealed record PeFieldReference(long Start, int Length, PeReferenceKind Kind, string Description);
	private enum PeReferenceKind { FileOffset, Rva }

	public IReadOnlyList<HexStructureRange> Ranges => _ranges;
	public IReadOnlyList<HexMetadataTableInfo> Tables => _tables;
	public IReadOnlyList<HexEditableField> EditableFields => _editableFields;

	private HexStructureMap(List<HexStructureRange> ranges, List<HexMetadataTableInfo> tables, List<HexEditableField> fields,
		List<PeFieldReference> peRefs, Dictionary<string, (long Start, long Length)> heaps, long dosLfanewTarget)
	{
		_ranges = ranges;
		_tables = tables;
		_tablesByTable = new Dictionary<Table, HexMetadataTableInfo>();
		foreach (var t in tables)
			_tablesByTable[t.Table] = t;
		_editableFields = fields;
		_peFieldRefs = peRefs;
		_heaps = heaps;
		_dosLfanewTarget = dosLfanewTarget;
	}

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

	public bool RangeStartsInRange(long start, long endExclusive)
	{
		foreach (var range in _ranges)
			if (range.Start >= start && range.Start < endExclusive)
				return true;
		return false;
	}

	public bool TryGetTableInfo(Table table, out HexMetadataTableInfo info) => _tablesByTable.TryGetValue(table, out info!);

	public bool TryGetHeap(string name, out long start, out long length)
	{
		if (_heaps.TryGetValue(name, out var heap))
		{
			start = heap.Start;
			length = heap.Length;
			return true;
		}
		start = 0;
		length = 0;
		return false;
	}

	public bool TryFindMetadataTable(long offset, out HexMetadataTableInfo info, out uint rid, out int columnOffset)
	{
		info = null!;
		rid = 0;
		columnOffset = 0;
		foreach (var table in _tables)
		{
			if (offset < table.StartOffset || offset >= table.EndOffset)
				continue;
			info = table;
			long rel = offset - table.StartOffset;
			rid = (uint)(rel / table.RowSize) + 1;
			columnOffset = (int)(rel % table.RowSize);
			return rid >= 1 && rid <= table.Rows;
		}
		return false;
	}

	public bool TryGetMetadataFieldSpan(long offset, out long start, out long length)
	{
		start = offset;
		length = 0;
		if (!TryFindMetadataTable(offset, out var table, out uint rid, out int columnOffset))
			return false;
		long rowOffset = table.GetRowOffset(rid);
		foreach (var col in table.Columns)
		{
			if (columnOffset >= col.Offset && columnOffset < col.Offset + col.Size)
			{
				start = rowOffset + col.Offset;
				length = col.Size;
				return true;
			}
		}
		start = rowOffset;
		length = table.RowSize;
		return true;
	}

	public bool TryTokenRowOffset(uint token, out long rowOffset)
	{
		rowOffset = -1;
		uint tableId = token >> 24;
		uint rid = token & 0x00FFFFFF;
		if (rid == 0 || tableId >= (uint)_tables.Count)
		{
			// table id isn't necessarily an index into _tables; look up by enum value.
		}
		if (tableId > byte.MaxValue || !Enum.IsDefined(typeof(Table), (byte)tableId))
			return false;
		var table = (Table)(byte)tableId;
		if (!_tablesByTable.TryGetValue(table, out var info) || rid == 0 || rid > info.Rows)
			return false;
		rowOffset = info.GetRowOffset(rid);
		return true;
	}

	public bool TryGetTableRowOffset(Table table, uint rid, out long rowOffset, out int rowSize)
	{
		rowOffset = -1;
		rowSize = 0;
		if (!_tablesByTable.TryGetValue(table, out var info) || rid == 0 || rid > info.Rows)
			return false;
		rowOffset = info.GetRowOffset(rid);
		rowSize = info.RowSize;
		return true;
	}

	public bool TryGetContainingNestedFile(long offset, out long start, out long endExclusive)
	{
		start = 0;
		endExclusive = 0;
		HexStructureRange? best = null;
		foreach (var range in _ranges)
		{
			if (!range.IsNestedFile || !range.Contains(offset))
				continue;
			if (best is null || range.Length < best.Length)
				best = range;
		}
		if (best is null)
			return false;
		start = best.Start;
		endExclusive = best.End;
		return true;
	}

	public HexEditableField? FindEditableField(long offset)
	{
		HexEditableField? best = null;
		foreach (var field in _editableFields)
		{
			if (!field.Contains(offset))
				continue;
			if (best is null || field.Length < best.Length)
				best = field;
		}
		if (TryFindMetadataTable(offset, out var table, out uint rid, out int columnOffset))
		{
			HexMetadataColumnInfo? col = null;
			foreach (var c in table.Columns)
			{
				if (columnOffset >= c.Offset && columnOffset < c.Offset + c.Size)
				{
					col = c;
					break;
				}
			}
			if (col is not null && HexMetadataFieldCatalog.TryGetField(table.Table, col) is { } descriptor)
			{
				long start = table.GetRowOffset(rid) + col.Offset;
				var dynamicField = new HexEditableField(start, col.Size, descriptor.Name, descriptor.Kind, descriptor.Options);
				if (best is null || dynamicField.Length < best.Length)
					best = dynamicField;
			}
		}
		return best;
	}

	public static HexStructureMap TryBuild(LoadedAssembly? assembly, byte[] bytes)
	{
		var ranges = new List<HexStructureRange>();
		var tables = new List<HexMetadataTableInfo>();
		var fields = new List<HexEditableField>();
		var peRefs = new List<PeFieldReference>();
		var heaps = new Dictionary<string, (long Start, long Length)>(StringComparer.Ordinal);
		if (bytes is null || bytes.Length == 0)
			return new HexStructureMap(ranges, tables, fields, peRefs, heaps, -1);
		long dosLfanewTarget = -1;
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			var headers = pe.PEHeaders;
			if (headers.PEHeader is null)
				return new HexStructureMap(ranges, tables, fields, peRefs, heaps, -1);
			int peOffset = headers.PEHeaderStartOffset - 4;
			if (peOffset < 0)
				peOffset = 0x3C;
			dosLfanewTarget = peOffset;
			if (peOffset >= 0 && peOffset + 4 <= bytes.Length)
				peRefs.Add(new PeFieldReference(0x3C, 4, PeReferenceKind.FileOffset, "PE header"));
			// DOS header (e_lfanew field is at 0x3C)
			ranges.Add(new HexStructureRange(0, Math.Min(0x40, bytes.Length), "DOS Header", peOffset < bytes.Length ? peOffset : null, Category: HexStructureCategory.DosHeader));
			if (peOffset >= 0 && peOffset + 4 <= bytes.Length)
				ranges.Add(new HexStructureRange(peOffset, 4, "PE Signature", peOffset + 4, Category: HexStructureCategory.PeHeader));
			int fileHeaderOffset = peOffset + 4;
			if (fileHeaderOffset + 20 <= bytes.Length)
			{
				ranges.Add(new HexStructureRange(fileHeaderOffset, 20, "COFF File Header", headers.PEHeaderStartOffset, Category: HexStructureCategory.PeHeader));
				AddPeField(fields, fileHeaderOffset + 18, 2, "Characteristics", HexFieldEditKind.Flags, PeFlagOptions.Characteristics());
			}
			int optionalSize = headers.CoffHeader.SizeOfOptionalHeader;
			int optionalOffset = headers.PEHeaderStartOffset;
			if (optionalSize > 0 && optionalOffset + optionalSize <= bytes.Length)
			{
				ranges.Add(new HexStructureRange(optionalOffset, optionalSize, "Optional Header", Category: HexStructureCategory.OptionalHeader));
				int dllCharOffset = optionalOffset + 70;
				if (dllCharOffset + 2 <= bytes.Length)
					AddPeField(fields, dllCharOffset, 2, "DllCharacteristics", HexFieldEditKind.Flags, PeFlagOptions.DllCharacteristics());
				AddPeReference(peRefs, optionalOffset + 16, 4, headerOr(optionalOffset + 16, bytes) != 0 ? PeReferenceKind.Rva : PeReferenceKind.Rva, "AddressOfEntryPoint");
				AddPeReference(peRefs, optionalOffset + 20, 4, PeReferenceKind.Rva, "BaseOfCode");
				if (headers.PEHeader.Magic == PEMagic.PE32)
					AddPeReference(peRefs, optionalOffset + 24, 4, PeReferenceKind.Rva, "BaseOfData");
				// Data directories: start after 96 bytes (PE32) or 112 bytes (PE32+)
				int ddOffset = optionalOffset + (headers.PEHeader.Magic == PEMagic.PE32 ? 96 : 112);
				int ddCount = Math.Min(headers.PEHeader.NumberOfRvaAndSizes, 16);
				string[] ddNames = { "Export Table", "Import Table", "Resource Table", "Exception Table", "Certificate Table", "Base Relocation Table", "Debug", "Architecture", "Global Ptr", "TLS Table", "Load Config Table", "Bound Import", "Import Address Table", "Delay Import Descriptor", "CLR Runtime Header", "Reserved" };
				for (int i = 0; i < ddCount; i++)
					AddPeReference(peRefs, ddOffset + i * 8, 4, PeReferenceKind.Rva, ddNames[i]);
			}
			int sectionOffset = optionalOffset + optionalSize;
			for (int i = 0; i < headers.SectionHeaders.Length; i++)
			{
				var section = headers.SectionHeaders[i];
				long headerStart = sectionOffset + i * 40L;
				if (headerStart + 40 <= bytes.Length)
				{
					ranges.Add(new HexStructureRange(headerStart, 40, $"Section Header: {section.Name}", Category: HexStructureCategory.SectionHeader));
					if ((int)headerStart + 36 + 4 <= bytes.Length)
						AddPeField(fields, (int)headerStart + 36, 4, $"Section {section.Name} Characteristics", HexFieldEditKind.Flags, PeFlagOptions.SectionCharacteristics());
					AddPeReference(peRefs, (int)headerStart + 20, 4, PeReferenceKind.FileOffset, $"Section {section.Name} Raw Data");
					AddPeReference(peRefs, (int)headerStart + 24, 4, PeReferenceKind.FileOffset, $"Section {section.Name} Relocations");
					AddPeReference(peRefs, (int)headerStart + 28, 4, PeReferenceKind.FileOffset, $"Section {section.Name} Line Numbers");
				}
				long rawStart = section.PointerToRawData;
				long rawSize = section.SizeOfRawData;
				if (rawStart >= 0 && rawSize > 0 && rawStart < bytes.Length)
					ranges.Add(new HexStructureRange(rawStart, Math.Min(rawSize, bytes.Length - rawStart),
						$"Section {section.Name} (RVA 0x{section.VirtualAddress:X8})", Category: HexStructureCategory.Section));
			}
			int corHeaderOffset = headers.CorHeaderStartOffset;
			if (corHeaderOffset > 0 && corHeaderOffset + 72 <= bytes.Length)
			{
				ranges.Add(new HexStructureRange(corHeaderOffset, 72, "CLR Header", Category: HexStructureCategory.CorHeader));
				AddPeField(fields, corHeaderOffset + 16, 4, "COR20 Flags", HexFieldEditKind.Flags, PeFlagOptions.CorFlags());
				AddPeReference(peRefs, corHeaderOffset + 8, 4, PeReferenceKind.Rva, "CLR Metadata");
				AddPeReference(peRefs, corHeaderOffset + 12, 4, PeReferenceKind.FileOffset, "CLR Metadata File Offset");
			}
			int metadataStart = headers.MetadataStartOffset;
			int metadataSize = headers.MetadataSize;
			if (metadataStart > 0 && metadataSize > 0 && metadataStart < bytes.Length)
			{
				ranges.Add(new HexStructureRange(metadataStart, Math.Min(metadataSize, bytes.Length - metadataStart), "CLR Metadata", Category: HexStructureCategory.Metadata));
				try
				{
					var reader = pe.GetMetadataReader();
					AddStreamRanges(pe, reader, metadataStart, bytes.Length, ranges, heaps);
					AddMetadataTableRanges(reader, metadataStart, bytes.Length, ranges);
					AddModuleEntities(assembly, bytes, ranges);
				}
				catch
				{
					// Malformed metadata: header/section ranges are still useful.
				}
				try
				{
					AddDnlibMetadataTables(bytes, tables, fields, heaps);
				}
				catch
				{
					// Malformed metadata tables: skip table row model.
				}
			}
		}
		catch
		{
			// Non-PE data has no structure map.
		}
		return new HexStructureMap(ranges, tables, fields, peRefs, heaps, dosLfanewTarget);
	}

	private static uint headerOr(int offset, byte[] bytes) => offset >= 0 && offset + 4 <= bytes.Length ? BitConverter.ToUInt32(bytes, offset) : 0;
	private static void AddPeReference(List<PeFieldReference> refs, int start, int length, PeReferenceKind kind, string description) =>
		refs.Add(new PeFieldReference(start, length, kind, description));

	private static void AddPeField(List<HexEditableField> fields, long start, int length, string name, HexFieldEditKind kind, IReadOnlyList<HexFieldOption> options) =>
		fields.Add(new HexEditableField(start, length, name, kind, options));

	private static void AddStreamRanges(PEReader pe, MetadataReader reader, int metadataStart, int fileLength, List<HexStructureRange> ranges, Dictionary<string, (long Start, long Length)> heaps)
	{
		try
		{
			foreach (var name in new[] { "#~", "#-", "#Strings", "#US", "#GUID", "#Blob" })
			{
				// StreamHeader offsets are read through the metadata reader helpers below.
				int offset;
				int size;
				switch (name)
				{
					case "#Strings":
						offset = reader.GetHeapMetadataOffset(HeapIndex.String); size = reader.GetHeapSize(HeapIndex.String); break;
					case "#US":
						offset = reader.GetHeapMetadataOffset(HeapIndex.UserString); size = reader.GetHeapSize(HeapIndex.UserString); break;
					case "#GUID":
						offset = reader.GetHeapMetadataOffset(HeapIndex.Guid); size = reader.GetHeapSize(HeapIndex.Guid); break;
					case "#Blob":
						offset = reader.GetHeapMetadataOffset(HeapIndex.Blob); size = reader.GetHeapSize(HeapIndex.Blob); break;
					default:
						continue;
				}
				long start = metadataStart + (long)offset;
				if (start >= 0 && start < fileLength && size > 0)
				{
					ranges.Add(new HexStructureRange(start, Math.Min(size, fileLength - start), $"Metadata Stream {name} (offset 0x{offset:X}, size 0x{size:X})", Category: HexStructureCategory.MetadataHeap));
					heaps[name] = (start, Math.Min(size, fileLength - start));
				}
			}
		}
		catch { }
	}

	private static void AddDnlibMetadataTables(byte[] bytes, List<HexMetadataTableInfo> tables, List<HexEditableField> fields, Dictionary<string, (long Start, long Length)> heaps)
	{
		using var md = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var ts = md.TablesStream;
		if (ts is null)
			return;
		foreach (Table table in Enum.GetValues<Table>())
		{
			MDTable? mdTable;
			try { mdTable = ts.Get(table); }
			catch { continue; }
			if (mdTable is null || mdTable.Rows == 0 || mdTable.RowSize == 0)
				continue;
			long startOffset = (long)mdTable.StartOffset;
			if (startOffset < 0 || startOffset >= bytes.Length)
				continue;
			var cols = new List<HexMetadataColumnInfo>();
			var tableInfo = mdTable.TableInfo;
			if (tableInfo?.Columns is not null)
			{
				foreach (var col in tableInfo.Columns)
					cols.Add(new HexMetadataColumnInfo((byte)col.Index, col.Name ?? $"Column{col.Index}", (int)col.Offset, (int)col.Size, col.ColumnSize));
			}
			if (cols.Count == 0)
			{
				foreach (var col in mdTable.Columns)
					cols.Add(new HexMetadataColumnInfo((byte)col.Index, col.Name ?? $"Column{col.Index}", (int)col.Offset, (int)col.Size, col.ColumnSize));
			}
			var info = new HexMetadataTableInfo(table, table.ToString(), startOffset, (int)mdTable.RowSize, (uint)mdTable.Rows, cols);
			tables.Add(info);
		}
	}

	private static void AddMetadataTableEditableFields(HexMetadataTableInfo info, List<HexEditableField> fields)
	{
		foreach (var col in info.Columns)
		{
			var descriptor = HexMetadataFieldCatalog.TryGetField(info.Table, col);
			if (descriptor is null)
				continue;
			fields.Add(new HexEditableField(info.StartOffset + col.Offset, col.Size, descriptor.Name, descriptor.Kind, descriptor.Options));
		}
	}

	public bool TryResolveReference(byte[] bytes, long offset, out HexReference reference)
	{
		reference = new HexReference(-1, 0, null, null, string.Empty);
		if (bytes is null || bytes.Length == 0 || offset < 0 || offset >= bytes.Length)
			return false;
		// 1. Metadata table column reference
		if (TryFindMetadataTable(offset, out var table, out uint rid, out int columnOffset))
		{
			HexMetadataColumnInfo? col = null;
			foreach (var c in table.Columns)
			{
				if (columnOffset >= c.Offset && columnOffset < c.Offset + c.Size)
				{
					col = c;
					break;
				}
			}
			if (col is not null && TryResolveMetadataColumn(bytes, table, rid, col, out reference))
				return true;
		}
		// 2. PE header field references
		foreach (var peRef in _peFieldRefs)
		{
			if (offset < peRef.Start || offset >= peRef.Start + peRef.Length)
				continue;
			if (peRef.Start + peRef.Length > bytes.Length)
				continue;
			uint value = BitConverter.ToUInt32(bytes, (int)peRef.Start);
			if (value == 0)
				continue;
			long target;
			if (peRef.Kind == PeReferenceKind.Rva)
				target = HexAddressing.RvaToFileOffset(bytes, value);
			else
				target = value;
			if (peRef.Start == 0x3C)
				target = _dosLfanewTarget >= 0 ? _dosLfanewTarget : value;
			if (target < 0 || target >= bytes.Length)
				continue;
			reference = new HexReference(target, 4, null, null, peRef.Description);
			return true;
		}
		return false;
	}

	private bool TryResolveMetadataColumn(byte[] bytes, HexMetadataTableInfo table, uint rid, HexMetadataColumnInfo col, out HexReference reference)
	{
		reference = new HexReference(-1, 0, null, null, string.Empty);
		if (rid == 0 || rid > table.Rows)
			return false;
		long rowStart = table.GetRowOffset(rid);
		long fieldStart = rowStart + col.Offset;
		if (fieldStart + col.Size > bytes.Length)
			return false;
		uint value = col.Size == 2 ? BitConverter.ToUInt16(bytes, (int)fieldStart) : BitConverter.ToUInt32(bytes, (int)fieldStart);
		string colLabel = $"{table.Name}.{col.Name}[{rid}]";
		if (col.ColumnSize == ColumnSize.Strings)
		{
			if (_heaps.TryGetValue("#Strings", out var heap) && value < heap.Length)
			{
				long target = heap.Start + value;
				reference = new HexReference(target, 1, null, null, $"{colLabel} -> #Strings 0x{value:X}");
				return true;
			}
			return false;
		}
		if (col.ColumnSize == ColumnSize.Blob)
		{
			if (_heaps.TryGetValue("#Blob", out var heap) && value < heap.Length)
			{
				long target = heap.Start + value;
				reference = new HexReference(target, 1, null, null, $"{colLabel} -> #Blob 0x{value:X}");
				return true;
			}
			return false;
		}
		if (col.ColumnSize == ColumnSize.GUID)
		{
			if (value != 0 && _heaps.TryGetValue("#GUID", out var heap))
			{
				long rel = (long)(value - 1) * 16;
				if (rel >= 0 && rel < heap.Length)
				{
					long target = heap.Start + rel;
					reference = new HexReference(target, 16, null, null, $"{colLabel} -> #GUID[{value}]");
					return true;
				}
			}
			return false;
		}
		// RVA fields (Method.RVA, FieldRVA.RVA)
		if (string.Equals(col.Name, "RVA", StringComparison.OrdinalIgnoreCase) &&
			(table.Table == Table.Method || table.Table == Table.FieldRVA))
		{
			if (value == 0)
				return false;
			long target = HexAddressing.RvaToFileOffset(bytes, value);
			if (target < 0 || target >= bytes.Length)
				return false;
			uint? token = table.Table == Table.Method ? (uint)(0x06000000 | rid) : TryGetFieldRvaFieldToken(bytes, table, rid);
			reference = new HexReference(target, 1, token, null, $"{colLabel} -> RVA 0x{value:X}");
			return true;
		}
		// Coded tokens
		if (TryGetCodedToken(col.ColumnSize, out var coded))
		{
			if (value == 0 || !coded.Decode(value, out uint token) || token == 0)
				return false;
			uint tableId = token >> 24;
			if (!TryTokenRowOffset(token, out long target))
				return false;
			reference = new HexReference(target, 1, token, null, $"{colLabel} -> token 0x{token:X8}");
			return true;
		}
		// Direct table RID columns
		if (Enum.TryParse<Table>(col.ColumnSize.ToString(), out var targetTable))
		{
			if (value == 0 || !TryGetTableRowOffset(targetTable, value, out long target, out _))
				return false;
			uint token = ((uint)targetTable << 24) | value;
			reference = new HexReference(target, 1, token, null, $"{colLabel} -> {targetTable}[{value}]");
			return true;
		}
		return false;
	}

	private uint? TryGetFieldRvaFieldToken(byte[] bytes, HexMetadataTableInfo table, uint rid)
	{
		var fieldCol = table.Columns.FirstOrDefault(c => c.ColumnSize == ColumnSize.Field);
		if (fieldCol is null)
			return null;
		long pos = table.GetRowOffset(rid) + fieldCol.Offset;
		if (pos < 0 || pos + fieldCol.Size > bytes.Length)
			return null;
		uint fieldRid = fieldCol.Size == 2 ? BitConverter.ToUInt16(bytes, (int)pos) : BitConverter.ToUInt32(bytes, (int)pos);
		return fieldRid == 0 ? null : 0x04000000u | fieldRid;
	}

	private static bool TryGetCodedToken(ColumnSize size, out CodedToken coded)
	{
		switch (size)
		{
			case ColumnSize.TypeDefOrRef: coded = CodedToken.TypeDefOrRef; return true;
			case ColumnSize.HasConstant: coded = CodedToken.HasConstant; return true;
			case ColumnSize.HasCustomAttribute: coded = CodedToken.HasCustomAttribute; return true;
			case ColumnSize.HasFieldMarshal: coded = CodedToken.HasFieldMarshal; return true;
			case ColumnSize.HasDeclSecurity: coded = CodedToken.HasDeclSecurity; return true;
			case ColumnSize.MemberRefParent: coded = CodedToken.MemberRefParent; return true;
			case ColumnSize.HasSemantic: coded = CodedToken.HasSemantic; return true;
			case ColumnSize.MethodDefOrRef: coded = CodedToken.MethodDefOrRef; return true;
			case ColumnSize.MemberForwarded: coded = CodedToken.MemberForwarded; return true;
			case ColumnSize.Implementation: coded = CodedToken.Implementation; return true;
			case ColumnSize.CustomAttributeType: coded = CodedToken.CustomAttributeType; return true;
			case ColumnSize.ResolutionScope: coded = CodedToken.ResolutionScope; return true;
			case ColumnSize.TypeOrMethodDef: coded = CodedToken.TypeOrMethodDef; return true;
			case ColumnSize.HasCustomDebugInformation: coded = CodedToken.HasCustomDebugInformation; return true;
			default: coded = default!; return false;
		}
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
				$"Metadata Table {table} ({rows} row{(rows == 1 ? "" : "s")}, row size {rowSize})", Category: HexStructureCategory.MetadataTable));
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
							$"Resource {resource.Name} ({length} bytes)", ResourceName: resource.Name?.String,
							Category: HexStructureCategory.Resource, IsNestedFile: true));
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
						$"Method {type.FullName}::{display} (token 0x{method.MDToken.Raw:X8})", Token: method.MDToken.Raw,
						Category: HexStructureCategory.Method));
				}
				foreach (var field in type.Fields)
				{
					if (field.RVA == 0)
						continue;
					long offset = HexAddressing.RvaToFileOffset(bytes, (long)field.RVA);
					if (offset < 0 || offset >= bytes.Length)
						continue;
					ranges.Add(new HexStructureRange(offset, Math.Min(64, bytes.Length - offset),
						$"Field initial value {type.FullName}::{field.Name} (token 0x{field.MDToken.Raw:X8})", Token: field.MDToken.Raw,
						Category: HexStructureCategory.Field));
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
