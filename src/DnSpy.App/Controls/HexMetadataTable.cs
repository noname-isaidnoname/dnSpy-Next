using System.Globalization;
using System.Text;
using DnSpy.App.Services;
using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.App.Controls;

/// <summary>One row of a metadata table view with display cells.</summary>
public sealed class HexMetadataTableRow
{
	public int Index { get; }
	public uint Rid { get; }
	public uint Token { get; }
	public long FileOffset { get; }
	public int RowSize { get; }
	public string[] Cells { get; }
	public string Info { get; }
	public string RidString => Rid.ToString(CultureInfo.InvariantCulture);
	public string TokenString => "0x" + Token.ToString("X8", CultureInfo.InvariantCulture);
	public string OffsetString => "0x" + FileOffset.ToString("X8", CultureInfo.InvariantCulture);

	public HexMetadataTableRow(int index, uint rid, uint token, long fileOffset, int rowSize, string[] cells, string info)
	{
		Index = index;
		Rid = rid;
		Token = token;
		FileOffset = fileOffset;
		RowSize = rowSize;
		Cells = cells;
		Info = info;
	}

	public string GetCell(int index) => (uint)index < (uint)Cells.Length ? Cells[index] : string.Empty;
}

/// <summary>
/// Metadata table document model for the hex metadata view: row list, column decoding,
/// sort whole/selection, copy/paste records and Go to RID (baseline MetadataTableVM/Node).
/// </summary>
public sealed class HexMetadataTable
{
	private readonly List<HexMetadataTableRow> _rows = new();
	private byte[] _bytes = Array.Empty<byte>();
	private HexMetadataTableInfo? _info;

	public HexDocument Document { get; }
	public HexStructureMap StructureMap { get; private set; }
	public IReadOnlyList<HexMetadataTableRow> Rows => _rows;
	public IReadOnlyList<string> TableNames { get; }
	public string? TableName { get; private set; }
	public Table? Table => _info?.Table;
	public uint RowCount => _info?.Rows ?? 0;
	public int RowSize => _info?.RowSize ?? 0;
	public long TableOffset => _info?.StartOffset ?? 0;
	public IReadOnlyList<HexMetadataColumnInfo> Columns => _info?.Columns ?? Array.Empty<HexMetadataColumnInfo>();
	public bool CanSort => _info is not null && MetadataTableSorter.IsSortable(_info.Table);

	/// <summary>Raised after the model reloads rows (table switch, sort, paste, refresh).</summary>
	public event EventHandler? Changed;

	public HexMetadataTable(HexDocument document, string? tableName = null)
	{
		Document = document ?? throw new ArgumentNullException(nameof(document));
		StructureMap = HexStructureMap.TryBuild(null, document.Bytes);
		TableNames = StructureMap.Tables.OrderBy(t => (int)t.Table).Select(t => t.Name).ToArray();
		string? initial = tableName;
		if (string.IsNullOrWhiteSpace(initial) || StructureMap.Tables.All(t => !string.Equals(t.Name, initial, StringComparison.OrdinalIgnoreCase)))
		{
			var typeDef = StructureMap.Tables.FirstOrDefault(t => t.Table == dnlib.DotNet.MD.Table.TypeDef);
			initial = typeDef?.Name ?? StructureMap.Tables.FirstOrDefault()?.Name;
		}
		if (initial is not null)
			LoadTable(initial);
		else
			Refresh();
	}

	public bool SelectTable(string? tableName)
	{
		if (string.IsNullOrWhiteSpace(tableName))
			return false;
		if (StructureMap.Tables.All(t => !string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase)))
			return false;
		LoadTable(tableName);
		return true;
	}

	private void LoadTable(string tableName)
	{
		var info = StructureMap.Tables.FirstOrDefault(t => string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase));
		if (info is null)
			return;
		_info = info;
		TableName = info.Name;
		Refresh();
	}

	/// <summary>Re-reads the table rows from the current document bytes.</summary>
	public void Refresh()
	{
		_bytes = Document.Bytes;
		_rows.Clear();
		if (_info is null || _info.RowSize <= 0)
		{
			Changed?.Invoke(this, EventArgs.Empty);
			return;
		}
		long tableStart = _info.StartOffset;
		int rowSize = _info.RowSize;
		uint rows = _info.Rows;
		// Validate that the table still lies inside the document.
		if (tableStart < 0 || tableStart + (long)rowSize * rows > _bytes.Length)
		{
			Changed?.Invoke(this, EventArgs.Empty);
			return;
		}
		for (uint rid = 1; rid <= rows; rid++)
		{
			long rowStart = tableStart + (long)(rid - 1) * rowSize;
			var cells = new string[_info.Columns.Count];
			for (int ci = 0; ci < _info.Columns.Count; ci++)
				cells[ci] = FormatCell(_info, _info.Columns[ci], rowStart);
			string info = BuildInfo(_info, rowStart, cells);
			uint token = ((uint)_info.Table << 24) | rid;
			_rows.Add(new HexMetadataTableRow((int)(rid - 1), rid, token, rowStart, rowSize, cells, info));
		}
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private string FormatCell(HexMetadataTableInfo info, HexMetadataColumnInfo col, long rowStart)
	{
		long pos = rowStart + col.Offset;
		if (pos < 0 || pos + col.Size > _bytes.Length)
			return string.Empty;
		uint value = col.Size == 2 ? (uint)BitConverter.ToUInt16(_bytes, (int)pos) : col.Size == 1 ? (uint)_bytes[(int)pos] : BitConverter.ToUInt32(_bytes, (int)pos);
		switch (col.ColumnSize)
		{
			case ColumnSize.Strings:
				return FormatStringHeap(value);
			case ColumnSize.GUID:
				return FormatGuidHeap(value);
			case ColumnSize.Blob:
				return "0x" + value.ToString("X", CultureInfo.InvariantCulture);
			default:
				break;
		}
		if (col.Size == 4)
		{
			// Coded tokens are shown like tokens; plain numbers in decimal when small, hex otherwise.
			if (HexMetadataFieldCatalog.TryGetField(info.Table, col) is not null)
				return value.ToString(CultureInfo.InvariantCulture);
			return "0x" + value.ToString("X8", CultureInfo.InvariantCulture);
		}
		if (col.Size == 2)
			return value.ToString("X4", CultureInfo.InvariantCulture);
		return value.ToString(CultureInfo.InvariantCulture);
	}

	private string FormatStringHeap(uint offset)
	{
		if (offset == 0 || !StructureMap.TryGetHeap("#Strings", out long heapStart, out long heapLength))
			return string.Empty;
		long pos = heapStart + offset;
		long end = heapStart + heapLength;
		if (pos < 0 || pos >= Math.Min(end, _bytes.Length))
			return string.Empty;
		var sb = new StringBuilder();
		while (pos < end && pos < _bytes.Length && _bytes[pos] != 0 && sb.Length < 512)
			sb.Append((char)_bytes[pos++]);
		return "\"" + sb.ToString().Replace("\"", "\\\"") + "\"";
	}

	private string FormatGuidHeap(uint index)
	{
		if (index == 0 || !StructureMap.TryGetHeap("#GUID", out long heapStart, out long heapLength))
			return string.Empty;
		long pos = heapStart + (long)(index - 1) * 16;
		if (pos < heapStart || pos + 16 > heapStart + heapLength || pos + 16 > _bytes.Length)
			return "0x" + index.ToString("X", CultureInfo.InvariantCulture);
		try { return new Guid(_bytes.AsSpan((int)pos, 16)).ToString("B"); }
		catch { return "0x" + index.ToString("X", CultureInfo.InvariantCulture); }
	}

	private string BuildInfo(HexMetadataTableInfo info, long rowStart, string[] cells)
	{
		// Prefer a name column (#Strings heap value).
		for (int i = 0; i < info.Columns.Count && i < cells.Length; i++)
		{
			var col = info.Columns[i];
			if (col.ColumnSize == ColumnSize.Strings &&
				(col.Name.Contains("Name", StringComparison.OrdinalIgnoreCase) || col.Name.Contains("Namespace", StringComparison.OrdinalIgnoreCase)))
			{
				var raw = cells[i];
				if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
					raw = raw[1..^1];
				return raw;
			}
		}
		return string.Empty;
	}

	public bool TryGetRowByRid(uint rid, out HexMetadataTableRow? row)
	{
		row = null;
		if (rid == 0 || rid > _rows.Count)
			return false;
		row = _rows[(int)rid - 1];
		return true;
	}

	/// <summary>Sorts the whole selected table (Ctrl+Shift+T).</summary>
	public bool SortTable(out string? error)
	{
		if (_info is null)
		{
			error = Localization.T("No metadata table selected.");
			return false;
		}
		bool ok = MetadataTableSorter.TrySort(Document, _info.Name, out _, out error);
		if (ok)
			Refresh();
		return ok;
	}

	/// <summary>Sorts the selected contiguous rows.</summary>
	public bool SortSelection(IEnumerable<HexMetadataTableRow> selected, out string? error)
	{
		error = null;
		if (_info is null)
		{
			error = Localization.T("No metadata table selected.");
			return false;
		}
		var indices = selected.Select(r => r.Index).Distinct().OrderBy(i => i).ToList();
		if (indices.Count <= 1)
		{
			error = Localization.T("Select two or more contiguous rows to sort.");
			return false;
		}
		bool contiguous = indices[^1] - indices[0] + 1 == indices.Count;
		if (!contiguous)
		{
			error = Localization.T("Selected rows must be contiguous.");
			return false;
		}
		bool ok = MetadataTableSorter.TrySortSelection(Document, _info.Name, indices[0], indices.Count, out _, out error);
		if (ok)
			Refresh();
		return ok;
	}

	/// <summary>Copies selected records as continuous uppercase hex (baseline Ctrl+C in metadata table view).</summary>
	public string CopyRecordsHex(IEnumerable<HexMetadataTableRow> selected)
	{
		var rows = selected.Distinct().OrderBy(r => r.Index).ToList();
		if (rows.Count == 0 || _info is null)
			return string.Empty;
		var sb = new StringBuilder(rows.Count * RowSize * 2);
		foreach (var row in rows)
		{
			long offset = row.FileOffset;
			if (offset < 0 || offset + RowSize > _bytes.Length)
				continue;
			for (int i = 0; i < RowSize; i++)
				sb.Append(_bytes[offset + i].ToString("X2", CultureInfo.InvariantCulture));
		}
		return sb.ToString();
	}

	/// <summary>Copies selected records as header + tab separated text (baseline Ctrl+Shift+C).</summary>
	public string CopyRecordsText(IEnumerable<HexMetadataTableRow> selected)
	{
		var rows = selected.Distinct().OrderBy(r => r.Index).ToList();
		if (rows.Count == 0 || _info is null)
			return string.Empty;
		var sb = new StringBuilder();
		sb.Append("RID\tToken\tOffset");
		foreach (var col in _info.Columns)
			sb.Append('\t').Append(col.Name);
		if (rows.Any(r => !string.IsNullOrEmpty(r.Info)))
			sb.Append("\tInfo");
		sb.AppendLine();
		foreach (var row in rows)
		{
			sb.Append(row.RidString).Append('\t').Append(row.TokenString).Append('\t').Append(row.OffsetString);
			foreach (var cell in row.Cells)
				sb.Append('\t').Append(cell);
			if (!string.IsNullOrEmpty(row.Info))
				sb.Append('\t').Append(row.Info);
			sb.AppendLine();
		}
		return sb.ToString();
	}

	/// <summary>Parses hex clipboard text into bytes; returns null when invalid.</summary>
	public static byte[]? ParseClipboardHex(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return null;
		var sb = new StringBuilder(text.Length);
		foreach (char ch in text)
		{
			if (char.IsWhiteSpace(ch))
				continue;
			if (ch == '?')
			{
				sb.Append('0');
				continue;
			}
			if (!Uri.IsHexDigit(ch))
				return null;
			sb.Append(ch);
		}
		if (sb.Length == 0 || sb.Length % 2 != 0)
			return null;
		var bytes = new byte[sb.Length / 2];
		for (int i = 0; i < bytes.Length; i++)
			bytes[i] = Convert.ToByte(sb.ToString(i * 2, 2), 16);
		return bytes;
	}

	/// <summary>Pastes hexadecimal record data starting at <paramref name="startRow"/>.</summary>
	public bool PasteRecordsHex(string? hexText, HexMetadataTableRow? startRow, out int pastedRows, out string? error)
	{
		pastedRows = 0;
		error = null;
		if (_info is null || RowSize <= 0)
		{
			error = Localization.T("No metadata table selected.");
			return false;
		}
		if (startRow is null)
		{
			error = Localization.T("Select a row to paste at.");
			return false;
		}
		var data = ParseClipboardHex(hexText);
		if (data is null || data.Length == 0)
		{
			error = Localization.T("Clipboard does not contain hexadecimal bytes.");
			return false;
		}
		if (data.Length % RowSize != 0)
		{
			error = string.Format(Localization.T("Clipboard size {0} is not a multiple of row size {1}."), data.Length, RowSize);
			return false;
		}
		pastedRows = data.Length / RowSize;
		if ((long)startRow.Index + pastedRows > _info.Rows)
		{
			error = Localization.T("Pasted records exceed the end of the metadata table.");
			return false;
		}
		long offset = _info.GetRowOffset(startRow.Rid);
		if (!Document.ReplaceBytes(offset, data.Length, data))
		{
			error = Localization.T("Could not write pasted records into the hex document.");
			return false;
		}
		Refresh();
		return true;
	}

	/// <summary>Resolves a RID to its row; returns false with an error message when out of range.</summary>
	public bool TryGoToRid(uint rid, out HexMetadataTableRow? row, out string? error)
	{
		error = null;
		if (TryGetRowByRid(rid, out row))
			return true;
		error = string.Format(Localization.T("Row identifier {0} is outside 1..{1}."), rid, _rows.Count);
		return false;
	}

	/// <summary>Returns the file offset of a row (for Show in Hex Editor).</summary>
	public long GetRowFileOffset(HexMetadataTableRow row) => row.FileOffset;
}
