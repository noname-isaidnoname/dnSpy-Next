using DnSpy.App.Services;
using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.App.Controls;

/// <summary>
/// Sorts sortable ECMA-335 metadata tables in-place inside a hex document, ported from
/// dnSpy AsmEditor's TableSorter semantics (key columns per table, stable by original row).
/// Only tables whose row order is not referenced by tokens are supported.
/// </summary>
public static class MetadataTableSorter
{
	private sealed record Row(int OriginalIndex, byte[] Data);

	private static readonly Dictionary<Table, int[]> SortColumns = new()
	{
		[Table.CustomAttribute] = new[] { 0 },
		[Table.FieldMarshal] = new[] { 0 },
		[Table.EventMap] = new[] { 0 },
		[Table.PropertyMap] = new[] { 0 },
		[Table.MethodImpl] = new[] { 0 },
		[Table.NestedClass] = new[] { 0 },
		[Table.GenericParamConstraint] = new[] { 0 },
		[Table.StateMachineMethod] = new[] { 0 },
		[Table.CustomDebugInformation] = new[] { 0 },
		[Table.DeclSecurity] = new[] { 1 },
		[Table.FieldLayout] = new[] { 1 },
		[Table.ImplMap] = new[] { 1 },
		[Table.FieldRVA] = new[] { 1 },
		[Table.Constant] = new[] { 2 },
		[Table.ClassLayout] = new[] { 2 },
		[Table.MethodSemantics] = new[] { 2 },
		[Table.InterfaceImpl] = new[] { 0, 1 },
		[Table.GenericParam] = new[] { 2, 0 },
		[Table.LocalScope] = new[] { 0, 4, 5 },
	};

	public static bool IsSortable(Table table) => SortColumns.ContainsKey(table);

	/// <summary>Sorts whichever sortable metadata table has more than one row (Ctrl+Shift+T).</summary>
	public static bool TrySort(HexDocument hex, string? tableName, out string sortedTable, out string? error) =>
		TrySortCore(hex, tableName, null, null, out sortedTable, out error);

	/// <summary>Sorts a contiguous selection of rows (startRow is zero-based, count is row count).</summary>
	public static bool TrySortSelection(HexDocument hex, string? tableName, int startRow, int count, out string sortedTable, out string? error)
	{
		if (count <= 0)
		{
			sortedTable = string.Empty;
			error = Localization.T("No rows selected.");
			return false;
		}
		return TrySortCore(hex, tableName, startRow, count, out sortedTable, out error);
	}

	private static bool TrySortCore(HexDocument hex, string? tableName, int? startRow, int? count, out string sortedTable, out string? error)
	{
		sortedTable = string.Empty;
		error = null;
		if (hex is null)
		{
			error = Localization.T("No hex document.");
			return false;
		}
		if (hex.IsReadOnly)
		{
			error = Localization.T("The hex document is read-only.");
			return false;
		}
		byte[] bytes;
		try
		{
			bytes = hex.Bytes;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
		if (bytes.Length == 0)
		{
			error = Localization.T("The document is empty.");
			return false;
		}
		ModuleDefMD? md = null;
		try
		{
			md = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var tables = md.TablesStream;
			if (tables is null)
			{
				error = Localization.T("The image has no CLR metadata tables.");
				return false;
			}
			Table? requested = null;
			if (!string.IsNullOrWhiteSpace(tableName))
			{
				if (!Enum.TryParse<Table>(tableName.Trim(), ignoreCase: true, out var parsed))
				{
					error = string.Format(Localization.T("Unknown metadata table '{0}'."), tableName);
					return false;
				}
				requested = parsed;
				if (!IsSortable(parsed))
				{
					error = string.Format(Localization.T("Table {0} cannot be sorted without rewriting token references."), parsed);
					return false;
				}
			}

			var candidates = requested is { } r
				? new[] { r }
				: SortColumns.Keys.OrderBy(t => (int)t).ToArray();
			foreach (var table in candidates)
			{
				var mdTable = tables.Get(table);
				if (mdTable is null || mdTable.Rows <= 1)
					continue;
				if (!TryGetTableOffset(md, table, out long tableOffset))
					continue;
				uint rowSize = mdTable.RowSize;
				uint rowCount = mdTable.Rows;
				long totalLength = (long)rowSize * rowCount;
				if (tableOffset < 0 || tableOffset + totalLength > bytes.Length)
					continue;
				if (requested is null && startRow is not null)
					continue;
				int first = startRow ?? 0;
				int countRows = count ?? (int)rowCount;
				if (first < 0 || countRows < 0 || (long)first + countRows > rowCount)
				{
					error = Localization.T("The row selection is outside the metadata table.");
					return false;
				}
				if (countRows <= 1)
				{
					sortedTable = table.ToString();
					return true;
				}
				long rangeOffset = tableOffset + (long)first * rowSize;
				long rangeLength = (long)rowSize * countRows;
				var rows = new Row[countRows];
				var original = new byte[countRows][];
				for (int i = 0; i < countRows; i++)
				{
					var data = new byte[rowSize];
					Buffer.BlockCopy(bytes, (int)(rangeOffset + i * (long)rowSize), data, 0, (int)rowSize);
					original[i] = data;
					rows[i] = new Row(first + i, data);
				}
				var columns = mdTable.Columns;
				var sortCols = SortColumns[table];
				if (sortCols.Any(c => c >= columns.Count))
				{
					error = string.Format(Localization.T("Table {0} does not expose the expected key columns."), table);
					return false;
				}
				var isLocalScope = table == Table.LocalScope;
				Array.Sort(rows, (a, b) =>
				{
					foreach (var col in sortCols)
					{
						var column = columns[col];
						uint av = ReadColumn(a.Data, column);
						uint bv = ReadColumn(b.Data, column);
						if (av != bv)
						{
							int cmp = av.CompareTo(bv);
							return (isLocalScope && col == 5) ? -cmp : cmp;
						}
					}
					return a.OriginalIndex.CompareTo(b.OriginalIndex);
				});
				bool changed = false;
				for (int i = 0; i < countRows; i++)
				{
					if (!rows[i].Data.AsSpan().SequenceEqual(original[i]))
					{
						changed = true;
						break;
					}
				}
				if (!changed)
				{
					sortedTable = table.ToString();
					return true;
				}
				var output = new byte[rangeLength];
				for (int i = 0; i < countRows; i++)
					Buffer.BlockCopy(rows[i].Data, 0, output, (int)(i * (long)rowSize), (int)rowSize);
				if (!hex.ReplaceBytes(rangeOffset, rangeLength, output))
				{
					error = Localization.T("Could not write sorted table bytes into the hex document.");
					return false;
				}
				sortedTable = table.ToString();
				return true;
			}
			error = Localization.T("No sortable metadata table with more than one row was found.");
			return false;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			error = ex.Message;
			return false;
		}
		finally
		{
			md?.Dispose();
		}
	}

	private static uint ReadColumn(byte[] row, ColumnInfo column)
	{
		if (column.Size == 2)
			return BitConverter.ToUInt16(row, column.Offset);
		if (column.Size == 4)
			return BitConverter.ToUInt32(row, column.Offset);
		return 0;
	}

	private static bool TryGetTableOffset(ModuleDefMD md, Table table, out long fileOffset)
	{
		fileOffset = -1;
		try
		{
			var mdTable = md.TablesStream.Get(table);
			if (mdTable is null)
				return false;
			// dnlib MDTable.StartOffset is relative to the tables stream data reader (which is
			// positioned inside the PE image for ModuleDefMD loaded from a byte image).
			fileOffset = (long)mdTable.StartOffset;
			if (fileOffset >= 0 && fileOffset < int.MaxValue)
				return true;
		}
		catch
		{
			// fall through
		}
		return false;
	}
}
