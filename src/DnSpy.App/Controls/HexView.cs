using System.Buffers;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Reflection.PortableExecutable;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>Format used by the hex viewer selection copy APIs.</summary>
public enum HexCopyFormat
{
	/// <summary>Space-separated hexadecimal byte pairs, e.g. <c>48 65 6C 6C 6F</c>.</summary>
	HexBytes,
	/// <summary>Printable ASCII characters; non-printable bytes become <c>.</c>.</summary>
	Ascii,
	/// <summary>Comma-separated C-style byte literals, e.g. <c>0x48, 0x65</c>.</summary>
	CStyleBytes,
	/// <summary>A C# byte array expression, e.g. <c>new byte[] { 0x48, 0x65 }</c>.</summary>
	CSharpByteArray,
	/// <summary>A VB byte array expression, e.g. <c>New Byte() { &amp;H48, &amp;H65 }</c>.</summary>
	VbByteArray,
	/// <summary>Current selection start offset (hex).</summary>
	Offset,
	/// <summary>RVA of the current selection start offset (hex).</summary>
	Rva,
	/// <summary>File offset of the current selection start offset (hex).</summary>
	FileOffset,
	/// <summary>Absolute file offset of the current selection start offset (hex).</summary>
	AbsoluteFileOffset,
	/// <summary>Selected bytes interpreted as little-endian integer values.</summary>
	Value,
	/// <summary>Selected bytes decoded as UTF-8.</summary>
	Utf8String,
	/// <summary>Selected bytes decoded as UTF-16 (Unicode).</summary>
	UnicodeString,
	/// <summary>Offset, hex bytes, ASCII and values block.</summary>
	CopySpecial,
	/// <summary>Current selection start bytes read as a little-endian UInt16.</summary>
	UInt16,
	/// <summary>Current selection start bytes read as a big-endian UInt16.</summary>
	UInt16BigEndian,
	/// <summary>Current selection start bytes read as a little-endian UInt32.</summary>
	UInt32,
	/// <summary>Current selection start bytes read as a big-endian UInt32.</summary>
	UInt32BigEndian,
	/// <summary>Current selection start bytes read as a little-endian UInt64.</summary>
	UInt64,
	/// <summary>Current selection start bytes read as a big-endian UInt64.</summary>
	UInt64BigEndian,
	/// <summary>Selected bytes as visible text (same as the ASCII column).</summary>
	Text,
}

/// <summary>How hex value cells are rendered (baseline HexValuesDisplayFormat).</summary>
public enum HexValueFormat
{
	HexByte = 0,
	Hex = HexByte,
	HexUInt16 = 1,
	HexUInt32 = 2,
	HexUInt64 = 3,
	HexSByte = 4,
	HexInt16 = 5,
	HexInt32 = 6,
	HexInt64 = 7,
	DecimalByte = 8,
	Decimal = DecimalByte,
	DecimalUInt16 = 9,
	DecimalUInt32 = 10,
	DecimalUInt64 = 11,
	DecimalSByte = 12,
	DecimalInt16 = 13,
	DecimalInt32 = 14,
	DecimalInt64 = 15,
	Single = 16,
	Double = 17,
	Bit8 = 18,
	HexUInt16BigEndian = 19,
	HexUInt32BigEndian = 20,
	HexUInt64BigEndian = 21,
	HexInt16BigEndian = 22,
	HexInt32BigEndian = 23,
	HexInt64BigEndian = 24,
	DecimalUInt16BigEndian = 25,
	DecimalUInt32BigEndian = 26,
	DecimalUInt64BigEndian = 27,
	DecimalInt16BigEndian = 28,
	DecimalInt32BigEndian = 29,
	DecimalInt64BigEndian = 30,
	SingleBigEndian = 31,
	DoubleBigEndian = 32,
}

/// <summary>How row offsets are displayed.</summary>
public enum HexOffsetFormat
{
	Hex = 0,
	Decimal = 1,
	HexCSharp = 2,
	HexVisualBasic = 3,
	HexAssembly = 4,
}

/// <summary>How hex column separator lines are drawn.</summary>
public enum HexColumnLineKind
{
	None = 0,
	Solid = 1,
	Dashed_1_1 = 2,
	Dashed_2_2 = 3,
	Dashed_3_3 = 4,
	Dashed_4_4 = 5,
}

/// <summary>Paste data interpretation format.</summary>
public enum HexPasteFormat
{
	Auto,
	Utf8,
	Unicode,
	HexBytes,
	CSharpArray,
	VbArray,
	Utf8WithLength,
	UnicodeWithLength,
	MetadataBlob,
	Utf8String,
	Utf8String7BitEncodedLengthPrefix,
	UnicodeString,
	UnicodeString7BitEncodedLengthPrefix,
	Blob,
}

/// <summary>
/// Editable document wrapper for <see cref="HexView"/>. A document can be created from an
/// in-memory byte array or from a file. File-backed documents use a read-only memory map until
/// the first edit materializes the bytes; edits support undo/redo and dirty tracking.
/// </summary>
/// <summary>Describes one edit applied to a <see cref="HexDocument"/> (byte replacement, insertion, deletion, undo or redo).</summary>
public sealed record HexDocumentEditedEventArgs(long Offset, byte[] PreviousData, byte[] NewData, bool IsUndoOrRedo);

public sealed class HexDocument : IDisposable
{
	private IHexByteSource _source;
	private byte[]? _materializedBytes;
	private bool _disposed;
	private readonly Stack<HexEdit> _undo = new();
	private readonly Stack<HexEdit> _redo = new();
	private byte[]? _savedBytes;
	private bool _dirty;

	private sealed record HexEdit(long Offset, byte[] OldData, byte[] NewData);

	/// <summary>Display title for the document (usually the file name).</summary>
	public string Title { get; set; } = string.Empty;

	/// <summary>Optional source file path. Purely descriptive for byte-array documents.</summary>
	public string? Path { get; set; }

	/// <summary>When true, edits are permitted (default true).</summary>
	public bool IsReadOnly { get; set; }

	/// <summary>Raised after the document bytes change (edit, undo, redo, replace).</summary>
	public event EventHandler? Changed;

	/// <summary>Raised when the dirty/undo state changes.</summary>
	public event EventHandler? DirtyChanged;

	/// <summary>Raised with the exact edit range after an edit, undo or redo (used to write live memory buffers back to the debuggee).</summary>
	public event EventHandler<HexDocumentEditedEventArgs>? Edited;

	/// <summary>True when there are unsaved edits.</summary>
	public bool IsDirty => _dirty;

	public bool CanUndo => _undo.Count > 0;
	public bool CanRedo => _redo.Count > 0;
	public int UndoCount => _undo.Count;

	/// <summary>Creates an empty document.</summary>
	public HexDocument()
	{
		_source = new ArrayByteSource(Array.Empty<byte>());
		_materializedBytes = Array.Empty<byte>();
	}

	/// <summary>Creates a document backed by the supplied bytes.</summary>
	public HexDocument(string title, byte[] bytes, string? path = null)
	{
		Title = title ?? string.Empty;
		Path = path;
		bytes ??= Array.Empty<byte>();
		_source = new ArrayByteSource(bytes);
		_materializedBytes = bytes;
	}

	/// <summary>Creates a document backed by the supplied bytes.</summary>
	public HexDocument(byte[] bytes, string? title = null)
		: this(title ?? Localization.T("Bytes"), bytes, null)
	{
	}

	/// <summary>Creates a document from in-memory bytes.</summary>
	public static HexDocument FromBytes(byte[] bytes, string? title = null, string? path = null)
		=> new(title ?? Localization.T("Bytes"), bytes ?? Array.Empty<byte>(), path);

	/// <summary>
	/// Opens <paramref name="path"/>. Non-empty files are memory mapped until the first edit when
	/// <paramref name="useMemoryMappedIO"/> is true, otherwise the file is read into memory.
	/// </summary>
	public static HexDocument FromFile(string path, bool useMemoryMappedIO, string? title = null)
	{
		if (string.IsNullOrWhiteSpace(path))
			throw new ArgumentException(Localization.T("A file path is required."), nameof(path));

		string fullPath = System.IO.Path.GetFullPath(path);
		var info = new FileInfo(fullPath);
		if (!info.Exists)
			throw new FileNotFoundException(Localization.T("Hex document file was not found."), fullPath);
		if (info.Length == 0)
			return new HexDocument(title ?? System.IO.Path.GetFileName(fullPath), Array.Empty<byte>(), fullPath);

		if (!useMemoryMappedIO)
			return new HexDocument(title ?? System.IO.Path.GetFileName(fullPath), File.ReadAllBytes(fullPath), fullPath);
		try {
			var source = new MemoryMappedByteSource(fullPath, info.Length);
			return new HexDocument(source, title ?? System.IO.Path.GetFileName(fullPath), fullPath);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException) {
			// Memory mapping can be unavailable (filesystem/filesystem quota/OS policy); fall back to
			// reading the file into memory so hex views still open.
			return new HexDocument(title ?? System.IO.Path.GetFileName(fullPath), File.ReadAllBytes(fullPath), fullPath);
		}
	}

	/// <summary>Opens <paramref name="path"/> using memory-mapped IO (compatibility overload).</summary>
	public static HexDocument FromFile(string path, string? title = null) => FromFile(path, useMemoryMappedIO: true, title);

	private HexDocument(IHexByteSource source, string title, string? path)
	{
		_source = source;
		Title = title;
		Path = path;
	}

	/// <summary>True when the file was opened through a memory-mapped source.</summary>
	public bool IsMemoryMapped => _source is MemoryMappedByteSource;

	/// <summary>Number of bytes in the document.</summary>
	public long Length => _source.Length;

	/// <summary>Alias for <see cref="Length"/>.</summary>
	public long ByteCount => Length;

	/// <summary>
	/// Materializes and returns the document bytes. For memory-mapped files this reads the whole file
	/// on first access and caches the array.
	/// </summary>
	public byte[] Bytes
	{
		get
		{
			ThrowIfDisposed();
			if (_materializedBytes is not null)
				return _materializedBytes;
			if (_source.Length > int.MaxValue)
				throw new InvalidOperationException(Localization.T("The document is too large to materialize as a byte array."));
			var bytes = new byte[(int)_source.Length];
			_source.Read(0, bytes);
			_materializedBytes = bytes;
			return bytes;
		}
		set
		{
			ThrowIfDisposed();
			byte[] bytes = value ?? Array.Empty<byte>();
			_source.Dispose();
			_source = new ArrayByteSource(bytes);
			_materializedBytes = bytes;
			_undo.Clear();
			_redo.Clear();
			_savedBytes = null;
			_dirty = false;
			Changed?.Invoke(this, EventArgs.Empty);
			DirtyChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private byte[] EnsureEditable()
	{
		ThrowIfDisposed();
		var bytes = Bytes;
		if (_source is not ArrayByteSource)
		{
			_source.Dispose();
			_source = new ArrayByteSource(bytes);
		}
		return bytes;
	}

	private void ThrowIfEditable()
	{
		if (IsReadOnly)
			throw new InvalidOperationException(Localization.T("The hex document is read-only."));
	}

	/// <summary>Reads the byte at <paramref name="offset"/>.</summary>
	public byte this[long offset] => ReadByte(offset);

	/// <summary>Reads the byte at <paramref name="offset"/>.</summary>
	public byte ReadByte(long offset)
	{
		ThrowIfDisposed();
		if (offset < 0 || offset >= _source.Length)
			throw new ArgumentOutOfRangeException(nameof(offset));
		return _source.ReadByte(offset);
	}

	/// <summary>Reads <paramref name="destination"/>.Length bytes starting at <paramref name="offset"/>.</summary>
	public void Read(long offset, Span<byte> destination)
	{
		ThrowIfDisposed();
		if (offset < 0 || destination.Length > _source.Length || offset > _source.Length - destination.Length)
			throw new ArgumentOutOfRangeException(nameof(offset));
		if (destination.Length > 0)
			_source.Read(offset, destination);
	}

	// ---------------------------------------------------------------------
	// Editing
	// ---------------------------------------------------------------------

	/// <summary>Overwrites one byte at <paramref name="offset"/>.</summary>
	public bool SetByte(long offset, byte value)
	{
		if (offset < 0 || offset >= Length)
			return false;
		if (ReadByte(offset) == value)
			return false;
		return ReplaceRange(offset, 1, new[] { value });
	}

	/// <summary>Inserts bytes at <paramref name="offset"/> (shifts following bytes).</summary>
	public bool InsertBytes(long offset, byte[] data)
	{
		if (data is null || data.Length == 0)
			return false;
		if (offset < 0 || offset > Length)
			return false;
		return ReplaceRange(offset, 0, data);
	}

	/// <summary>Replaces the selected range bytes with <paramref name="data"/>.</summary>
	public bool ReplaceBytes(long offset, long removeLength, byte[] data)
	{
		if (offset < 0 || removeLength < 0 || offset + removeLength > Length)
			return false;
		if (data is null)
			data = Array.Empty<byte>();
		if (removeLength == data.Length)
		{
			var same = true;
			for (long i = 0; i < removeLength; i++)
			{
				if (ReadByte(offset + i) != data[i])
				{
					same = false;
					break;
				}
			}
			if (same)
				return false;
		}
		return ReplaceRange(offset, (int)Math.Min(removeLength, int.MaxValue), data);
	}

	/// <summary>Deletes bytes starting at <paramref name="offset"/>.</summary>
	public bool DeleteBytes(long offset, long count) => count > 0 && ReplaceBytes(offset, count, Array.Empty<byte>());

	/// <summary>Fills <paramref name="count"/> bytes at <paramref name="offset"/> with <paramref name="value"/>.</summary>
	public bool Fill(long offset, long count, byte value)
	{
		if (count <= 0 || offset < 0 || offset + count > Length)
			return false;
		var data = new byte[(int)Math.Min(count, int.MaxValue)];
		Array.Fill(data, value);
		return ReplaceRange(offset, data.Length, data);
	}

	private bool ReplaceRange(long offset, int removeCount, byte[] insertData)
	{
		ThrowIfEditable();
		var bytes = EnsureEditable();
		if (offset < 0 || removeCount < 0 || offset + removeCount > bytes.Length)
			return false;
		EnsureSavedBaseline(bytes);
		var oldData = new byte[removeCount];
		if (removeCount > 0)
			Buffer.BlockCopy(bytes, (int)offset, oldData, 0, removeCount);
		var newData = (byte[])insertData.Clone();
		var replacement = new byte[bytes.Length - removeCount + newData.Length];
		if (offset > 0)
			Buffer.BlockCopy(bytes, 0, replacement, 0, (int)offset);
		if (newData.Length > 0)
			Buffer.BlockCopy(newData, 0, replacement, (int)offset, newData.Length);
		var tail = (int)offset + removeCount;
		if (tail < bytes.Length)
			Buffer.BlockCopy(bytes, tail, replacement, (int)offset + newData.Length, bytes.Length - tail);
		_undo.Push(new HexEdit(offset, oldData, newData));
		_redo.Clear();
		_dirty = !replacement.AsSpan().SequenceEqual(_savedBytes);
		ApplyBuffer(replacement);
		Edited?.Invoke(this, new HexDocumentEditedEventArgs(offset, oldData, newData, false));
		return true;
	}

	private void EnsureSavedBaseline(byte[] currentBytes)
	{
		_savedBytes ??= (byte[])currentBytes.Clone();
	}

	private void ApplyBuffer(byte[] bytes)
	{
		_materializedBytes = bytes;
		_source.Dispose();
		_source = new ArrayByteSource(bytes);
		Changed?.Invoke(this, EventArgs.Empty);
		DirtyChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Undoes the most recent edit; returns false when nothing can be undone.</summary>
	public bool Undo()
	{
		ThrowIfEditable();
		if (_undo.Count == 0)
			return false;
		var edit = _undo.Pop();
		var bytes = EnsureEditable();
		var replacement = new byte[bytes.Length - edit.NewData.Length + edit.OldData.Length];
		if (edit.Offset > 0)
			Buffer.BlockCopy(bytes, 0, replacement, 0, (int)edit.Offset);
		if (edit.OldData.Length > 0)
			Buffer.BlockCopy(edit.OldData, 0, replacement, (int)edit.Offset, edit.OldData.Length);
		var tail = (int)edit.Offset + edit.NewData.Length;
		if (tail < bytes.Length)
			Buffer.BlockCopy(bytes, tail, replacement, (int)edit.Offset + edit.OldData.Length, bytes.Length - tail);
		_redo.Push(edit);
		EnsureSavedBaseline(bytes);
		_dirty = !replacement.AsSpan().SequenceEqual(_savedBytes);
		ApplyBuffer(replacement);
		Edited?.Invoke(this, new HexDocumentEditedEventArgs(edit.Offset, edit.NewData, edit.OldData, true));
		return true;
	}

	/// <summary>Redoes the most recently undone edit; returns false when nothing can be redone.</summary>
	public bool Redo()
	{
		ThrowIfEditable();
		if (_redo.Count == 0)
			return false;
		var edit = _redo.Pop();
		var bytes = EnsureEditable();
		var replacement = new byte[bytes.Length - edit.OldData.Length + edit.NewData.Length];
		if (edit.Offset > 0)
			Buffer.BlockCopy(bytes, 0, replacement, 0, (int)edit.Offset);
		if (edit.NewData.Length > 0)
			Buffer.BlockCopy(edit.NewData, 0, replacement, (int)edit.Offset, edit.NewData.Length);
		var tail = (int)edit.Offset + edit.OldData.Length;
		if (tail < bytes.Length)
			Buffer.BlockCopy(bytes, tail, replacement, (int)edit.Offset + edit.NewData.Length, bytes.Length - tail);
		_undo.Push(edit);
		EnsureSavedBaseline(bytes);
		_dirty = !replacement.AsSpan().SequenceEqual(_savedBytes);
		ApplyBuffer(replacement);
		Edited?.Invoke(this, new HexDocumentEditedEventArgs(edit.Offset, edit.OldData, edit.NewData, true));
		return true;
	}

	/// <summary>Marks the current state as saved (clears the dirty flag).</summary>
	public void MarkSaved()
	{
		if (!_dirty)
			return;
		_savedBytes = (byte[])Bytes.Clone();
		_dirty = false;
		DirtyChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// Reloads the document from its backing file (F5 / Refresh). Returns false when the document
	/// has no file path or the file could not be read. Unsaved edits are discarded.
	/// </summary>
	public bool ReloadFromFile()
	{
		ThrowIfDisposed();
		if (string.IsNullOrWhiteSpace(Path))
			return false;
		var info = new FileInfo(Path);
		if (!info.Exists)
			return false;
		byte[] bytes;
		try
		{
			bytes = File.ReadAllBytes(Path);
		}
		catch
		{
			return false;
		}
		Bytes = bytes;
		_savedBytes = null;
		_dirty = false;
		DirtyChanged?.Invoke(this, EventArgs.Empty);
		return true;
	}

	// ---------------------------------------------------------------------
	// Search
	// ---------------------------------------------------------------------

	/// <summary>Finds the next occurrence of <paramref name="pattern"/>, wrapping when requested.</summary>
	public long Find(byte[] pattern, long start, bool forward = true, bool wrap = true)
	{
		if (pattern is null || pattern.Length == 0)
			return -1;
		long length = Length;
		if (pattern.Length > length)
			return -1;
		if (forward)
		{
			long from = Math.Clamp(start, 0, length);
			for (long i = from; i <= length - pattern.Length; i++)
			{
				if (Matches(pattern, i))
					return i;
			}
			if (wrap)
			{
				for (long i = 0; i < Math.Min(from, length - pattern.Length + 1); i++)
				{
					if (Matches(pattern, i))
						return i;
				}
			}
		}
		else
		{
			long from = Math.Clamp(start, 0, Math.Max(0, length - pattern.Length));
			for (long i = from; i >= 0; i--)
			{
				if (Matches(pattern, i))
					return i;
			}
			if (wrap)
			{
				long last = length - pattern.Length;
				for (long i = last; i > from; i--)
				{
					if (Matches(pattern, i))
						return i;
				}
			}
		}
		return -1;
	}

	/// <summary>Returns all occurrences of <paramref name="pattern"/> (up to <paramref name="maxMatches"/>).</summary>
	public IReadOnlyList<long> FindAll(byte[] pattern, int maxMatches = 10000)
	{
		var result = new List<long>();
		if (pattern is null || pattern.Length == 0 || pattern.Length > Length)
			return result;
		long limit = Length - pattern.Length;
		for (long i = 0; i <= limit && result.Count < maxMatches; i++)
		{
			if (Matches(pattern, i))
				result.Add(i);
		}
		return result;
	}

	private void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
	}

	private bool Matches(byte[] pattern, long offset)
	{
		for (int i = 0; i < pattern.Length; i++)
		{
			if (ReadByte(offset + i) != pattern[i])
				return false;
		}
		return true;
	}

	/// <summary>Returns true when <paramref name="pattern"/> matches at <paramref name="offset"/>.</summary>
	public bool MatchesInRange(byte[] pattern, long offset) => Matches(pattern, offset);

	/// <summary>Releases the document's underlying source (including a memory-mapped file handle).</summary>
	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_source.Dispose();
		_materializedBytes = null;
	}

	private interface IHexByteSource : IDisposable
	{
		long Length { get; }
		byte ReadByte(long offset);
		void Read(long offset, Span<byte> destination);
	}

	private sealed class ArrayByteSource : IHexByteSource
	{
		private readonly byte[] _bytes;

		public ArrayByteSource(byte[] bytes) => _bytes = bytes;

		public long Length => _bytes.Length;

		public byte ReadByte(long offset) => _bytes[(int)offset];

		public void Read(long offset, Span<byte> destination)
			=> _bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);

		public void Dispose() { }
	}

	private sealed class MemoryMappedByteSource : IHexByteSource
	{
		private readonly FileStream _stream;
		private readonly MemoryMappedFile _map;
		private readonly MemoryMappedViewAccessor _view;
		private readonly long _length;

		public MemoryMappedByteSource(string path, long length)
		{
			_length = length;
			_stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			try {
				_map = MemoryMappedFile.CreateFromFile(
					_stream,
					mapName: null,
					capacity: 0,
					access: MemoryMappedFileAccess.Read,
					inheritability: HandleInheritability.None,
					leaveOpen: true);
				_view = _map.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
			}
			catch {
				_stream.Dispose();
				throw;
			}
		}

		public long Length => _length;

		public byte ReadByte(long offset) => _view.ReadByte(offset);

		public void Read(long offset, Span<byte> destination)
		{
			if (destination.Length == 0)
				return;
			int bufferLength = Math.Min(destination.Length, 64 * 1024);
			byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferLength);
			try {
				int written = 0;
				while (written < destination.Length) {
					int count = Math.Min(bufferLength, destination.Length - written);
					_view.ReadArray(offset + written, buffer, 0, count);
					buffer.AsSpan(0, count).CopyTo(destination.Slice(written, count));
					written += count;
				}
			}
			finally {
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		public void Dispose()
		{
			_view.Dispose();
			_map.Dispose();
			_stream.Dispose();
		}
	}
}

/// <summary>Host-level hex editor commands raised by keyboard shortcuts.</summary>
public enum HexCommand
{
	GoToPosition,
	GoToMetadata,
	GoToCodeOrStructure,
	FollowFieldValueReference,
	SaveSelection,
	Select,
	SelectFile,
	SelectNestedFile,
	SelectStructure,
	IncrementalSearchForward,
	EditLocalSettings,
	Refresh,
	ShowOnlySelectedBytes,
	ShowAllBytes,
}

/// <summary>
/// Editable monospace hex viewer. Shows file offsets, hex values in configurable rows
/// (fit to width, 8/16/32/48/64 bytes) and an optional ASCII column. Rendering is virtualized:
/// only rows in the current viewport are formatted and drawn, so large memory-mapped files
/// scroll cheaply.
/// </summary>
public sealed class HexView : UserControl
{
	private const double TopPadding = 6;
	private const double BottomPadding = 12;
	private const double LeftPadding = 10;
	private const double RightPadding = 24;
	private const double HexColumnGapChars = 3;
	private const double AsciiColumnGapChars = 2;
	private const string FontFamilyList = "JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, Liberation Mono, monospace";

	public static readonly StyledProperty<HexDocument?> DocumentProperty =
		AvaloniaProperty.Register<HexView, HexDocument?>(nameof(Document));

	public static readonly StyledProperty<byte[]?> BytesProperty =
		AvaloniaProperty.Register<HexView, byte[]?>(nameof(Bytes));

	public static readonly StyledProperty<byte[]?> DataProperty =
		AvaloniaProperty.Register<HexView, byte[]?>(nameof(Data));

	public static readonly StyledProperty<bool> UseMemoryMappedIOProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(UseMemoryMappedIO), false);

	/// <summary>When true this view is a Debugger Memory hex buffer and uses the hex viewer background gate.</summary>
	public static readonly StyledProperty<bool> IsDebuggerMemoryViewProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(IsDebuggerMemoryView), false);

	public static readonly StyledProperty<string?> FilePathProperty =
		AvaloniaProperty.Register<HexView, string?>(nameof(FilePath));

	public static readonly StyledProperty<int> BytesPerRowProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(BytesPerRow), 16, coerce: (_, value) => value is 0 or 8 or 16 or 32 or 48 or 64 ? value : 16);

	public static readonly StyledProperty<bool> ShowOffsetProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowOffset), true);

	public static readonly StyledProperty<bool> ShowValuesProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowValues), true);

	public static readonly StyledProperty<bool> ShowAsciiProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowAscii), true);

	public static readonly StyledProperty<bool> LowerCaseHexProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(LowerCaseHex), false);

	public static readonly StyledProperty<bool> OffsetLowerCaseHexProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(OffsetLowerCaseHex), false);

	public static readonly StyledProperty<int> GroupSizeProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(GroupSize), 8, coerce: (_, value) => value <= 0 ? 8 : Math.Min(value, 1024));

	public static readonly StyledProperty<HexOffsetFormat> OffsetFormatProperty =
		AvaloniaProperty.Register<HexView, HexOffsetFormat>(nameof(OffsetFormat), HexOffsetFormat.Hex);

	public static readonly StyledProperty<HexValueFormat> ValueFormatProperty =
		AvaloniaProperty.Register<HexView, HexValueFormat>(nameof(ValueFormat), HexValueFormat.HexByte);

	public static readonly StyledProperty<bool> InsertModeProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(InsertMode), false, defaultBindingMode: BindingMode.TwoWay);

	public static readonly StyledProperty<long> CaretOffsetProperty =
		AvaloniaProperty.Register<HexView, long>(nameof(CaretOffset), 0L, defaultBindingMode: BindingMode.TwoWay, coerce: (_, value) => value < 0 ? 0 : value);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<HexView, double>(nameof(FontSize), 13.5, coerce: (_, value) => double.IsFinite(value) && value >= 4 ? value : 13.5);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<HexView, string>(nameof(EditorFontFamily), FontFamilyList);

	public static readonly StyledProperty<double> ZoomLevelProperty =
		AvaloniaProperty.Register<HexView, double>(nameof(ZoomLevel), 100.0, coerce: (_, value) => double.IsFinite(value) ? Math.Clamp(value, 20, 400) : 100.0);

	public static readonly StyledProperty<bool> EnableColorizationProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(EnableColorization), true);
	public static readonly StyledProperty<bool> EnableHighlightCurrentLineProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(EnableHighlightCurrentLine), true);
	public static readonly StyledProperty<bool> HighlightCurrentValueProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(HighlightCurrentValue), true);
	public static readonly StyledProperty<bool> HighlightActiveColumnProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(HighlightActiveColumn), false);
	public static readonly StyledProperty<bool> HighlightStructureUnderMouseCursorProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(HighlightStructureUnderMouseCursor), true);
	public static readonly StyledProperty<bool> ShowColumnLinesProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowColumnLines), true);
	public static readonly StyledProperty<HexColumnLineKind> ColumnLine0Property =
		AvaloniaProperty.Register<HexView, HexColumnLineKind>(nameof(ColumnLine0), HexColumnLineKind.Solid);
	public static readonly StyledProperty<HexColumnLineKind> ColumnLine1Property =
		AvaloniaProperty.Register<HexView, HexColumnLineKind>(nameof(ColumnLine1), HexColumnLineKind.Solid);
	public static readonly StyledProperty<HexColumnLineKind> ColumnGroupLine0Property =
		AvaloniaProperty.Register<HexView, HexColumnLineKind>(nameof(ColumnGroupLine0), HexColumnLineKind.Dashed_3_3);
	public static readonly StyledProperty<HexColumnLineKind> ColumnGroupLine1Property =
		AvaloniaProperty.Register<HexView, HexColumnLineKind>(nameof(ColumnGroupLine1), HexColumnLineKind.Dashed_3_3);
	public static readonly StyledProperty<bool> HorizontalScrollBarEnabledProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(HorizontalScrollBarEnabled), true);
	public static readonly StyledProperty<bool> VerticalScrollBarEnabledProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(VerticalScrollBarEnabled), true);
	public static readonly StyledProperty<bool> SelectionMarginProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(SelectionMargin), true);
	public static readonly StyledProperty<bool> GlyphMarginProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(GlyphMargin), true);
	public static readonly StyledProperty<bool> ShowZoomControlProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowZoomControl), true);
	public static readonly StyledProperty<bool> EnableMouseWheelZoomProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(EnableMouseWheelZoom), true);
	public static readonly StyledProperty<bool> RemoveExtraTextLineVerticalPixelsProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(RemoveExtraTextLineVerticalPixels), false);
	public static readonly StyledProperty<int> EncodingCodePageProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(EncodingCodePage), 65001, coerce: (_, value) => value > 0 ? value : 65001);
	public static readonly StyledProperty<long> BasePositionProperty =
		AvaloniaProperty.Register<HexView, long>(nameof(BasePosition), 0L);
	public static readonly StyledProperty<bool> UseRelativePositionsProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(UseRelativePositions), false);
	public static readonly StyledProperty<int> OffsetBitSizeProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(OffsetBitSize), 0, coerce: (_, value) => value <= 0 ? 0 : Math.Min(64, value));
	public static readonly StyledProperty<bool> IsFilteredProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(IsFiltered), false);

	private readonly Grid _rootGrid;
	private readonly ScrollViewer _scrollViewer;
	private readonly HexSurface _surface;
	private readonly ComboBox _zoomBox;
	private readonly Border _zoomControlHost;

	private HexDocument? _document;
	private HexDocument? _ownedDocument;
	private bool _syncingDocument;
	private bool _syncingBytes;
	private bool _syncingFilePath;
	private bool _syncingCaret;
	private bool _syncingZoom;

	private FontFamily _fontFamily = new(FontFamilyList);
	private Typeface _typeface;
	private double _fontSize = 13.5;
	private double _charWidth = 8;
	private double _rowHeight = 22;
	private double _textTopOffset = 2;
	private int _offsetDigits = 8;
	private double _offsetX;
	private double _glyphMarginWidth;
	private double _selectionMarginWidth;
	private double _hexX;
	private double _hexWidth;
	private double _asciiX;
	private double _asciiCellWidth;
	private double _hexDividerX;
	private double _asciiDividerX;
	private double _valueColumnWidth;
	private double _asciiColumnWidth;
	private int _layoutBytesPerRow = 16;

	// View filter (Show Only Selected Bytes / Show All Bytes)
	private long _filterStart;
	private long _filterEnd = -1;
	private bool _filtered;

	// Options mirroring the styled properties for fast rendering
	private bool _showOffset = true;
	private bool _showValues = true;
	private bool _showAscii = true;
	private bool _offsetLowerCase;
	private bool _enableColorization = true;
	private bool _highlightCurrentLine = true;
	private bool _highlightCurrentValue = true;
	private bool _highlightActiveColumn;
	private bool _highlightStructureUnderMouse;
	private bool _showColumnLines = true;
	private HexColumnLineKind _columnLine0 = HexColumnLineKind.Solid;
	private HexColumnLineKind _columnLine1 = HexColumnLineKind.Solid;
	private HexColumnLineKind _columnGroupLine0 = HexColumnLineKind.Dashed_3_3;
	private HexColumnLineKind _columnGroupLine1 = HexColumnLineKind.Dashed_3_3;
	private bool _selectionMargin = true;
	private bool _glyphMargin = true;
	private bool _removeExtraVerticalPixels;
	private Encoding _encoding = Encoding.UTF8;
	private long _basePosition;
	private bool _useRelativePositions;
	private int _offsetBitSize;
	private long _hoverOffset = -1;

	// Chord state for Ctrl+K (paste length-prefixed) and Ctrl+E (select special)
	private const double ChordTimeoutSeconds = 2;
	private int _chordState; // 0 = none, 1 = Ctrl+K, 2 = Ctrl+E
	private DateTime _chordUtc;

	/// <summary>Clock source for multi-key chord expiry; tests may replace it to advance time deterministically.</summary>
	public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

	/// <summary>Drops any pending multi-key chord state (focus loss, document switch, Escape).</summary>
	public void CancelPendingChord() => _chordState = 0;
	private string? _lastStatus;
	private IEnumerable<HexStructureRange> _cachedHoverRanges = Array.Empty<HexStructureRange>();
	private long _cachedHoverOffset = -2;

	// Theme brushes and pens (fall back to dark colors if ThemeManager is unavailable).
	private ImmutableSolidColorBrush _backgroundBrush = new(Color.Parse("#1E1E1E"));
	private ImmutableSolidColorBrush _offsetBrush = new(Color.Parse("#858585"));
	private ImmutableSolidColorBrush _hexBrush = new(Color.Parse("#DCDCDC"));
	private ImmutableSolidColorBrush _asciiBrush = new(Color.Parse("#DCDCDC"));
	private ImmutableSolidColorBrush _selectionBrush = new(Color.Parse("#3399FF"));
	private ImmutableSolidColorBrush _currentRowBrush = new(Color.Parse("#464646"));
	private ImmutableSolidColorBrush _searchMatchBrush = new(Color.Parse("#7A5C00"), 0.55);
	private ImmutableSolidColorBrush _caretBrush = new(Color.Parse("#007ACC"));
	private ImmutableSolidColorBrush _caretDimBrush = new(Color.Parse("#007ACC"), 0.45);
	private ImmutablePen _borderPen = new(new ImmutableSolidColorBrush(Color.Parse("#333337")), 1);
	private ImmutablePen _caretPen = new(new ImmutableSolidColorBrush(Color.Parse("#007ACC")), 1.25);
	private ImmutablePen _caretDimPen = new(new ImmutableSolidColorBrush(Color.Parse("#007ACC"), 0.45), 1);
	private ImmutableSolidColorBrush _valueHighlightBrush = new(Color.Parse("#007ACC"), 0.22);
	private ImmutableSolidColorBrush _activeColumnBrush = new(Color.Parse("#FFFFFF"), 0.05);
	private ImmutableSolidColorBrush _hoverStructureBrush = new(Color.Parse("#007ACC"), 0.16);
	private ImmutableSolidColorBrush _marginBackgroundBrush = new(Color.Parse("#252526"));
	private ImmutableSolidColorBrush _selectionMarginMarkerBrush = new(Color.Parse("#007ACC"), 0.65);
	private Color _accentColor = Color.Parse("#007ACC");
	private Color _borderColor = Color.Parse("#333337");
	private readonly Dictionary<HexColumnLineKind, IPen> _columnPens = new();
	private readonly Dictionary<HexStructureCategory, Color> _structureColors = new();
	private readonly Dictionary<string, FormattedText> _valueTextCache = new(StringComparer.Ordinal);
	private readonly Dictionary<HexColumnLineKind, IPen> _asciiColumnPens = new();

	private readonly FormattedText?[] _hexTextCache = new FormattedText?[256];
	private readonly FormattedText?[] _asciiTextCache = new FormattedText?[256];
	private readonly Dictionary<string, FormattedText> _offsetTextCache = new(StringComparer.Ordinal);
	private readonly byte[] _rowBuffer = new byte[1024];

	// Selection state. The byte at the focus offset is included in the selection, so
	// [SelectionStartOffset, SelectionEndOffset] is an inclusive byte range.
	private long _selectionAnchor;
	private long _selectionFocus;
	private bool _hasSelection;
	private bool _dragging;

	private long _pendingScrollOffset = -1;
	private bool _pendingScrollCenter;

	private int _groupSize = 4;
	private HexValueFormat _valueFormat = HexValueFormat.Hex;
	private HexOffsetFormat _offsetFormat = HexOffsetFormat.Hex;
	private bool _insertMode;
	private bool _caretInAscii;
	private int _pendingNibble = -1;
	private HexSearchMatcher? _searchMatcher;
	private readonly List<(long Start, int Length)> _searchMatches = new();
	private int _activeSearchMatch = -1;

	/// <summary>Optional host command handler for dialogs/navigation triggered by shortcuts or the menu.</summary>
	public Func<HexCommand, bool>? CommandExecutor { get; set; }

	private HexStructureMap? _structureMap;

	/// <summary>Optional structure map used for colorization, hover highlight, references and field editing.</summary>
	public HexStructureMap? StructureMap
	{
		get => _structureMap;
		set
		{
			_structureMap = value;
			_cachedHoverOffset = -2;
			_surface?.InvalidateVisual();
		}
	}

	/// <summary>Last status message produced by a built-in command (copy/paste/filter/etc.).</summary>
	public string? LastCommandStatus => _lastStatus;

	/// <summary>True while a Ctrl+K / Ctrl+E chord is waiting for its second key.</summary>
	public bool IsWaitingForChord => _chordState != 0;

	/// <summary>Raised when a built-in command updates <see cref="LastCommandStatus"/>.</summary>
	public event EventHandler? CommandStatusChanged;

	/// <summary>True when only a sub-range of the document is displayed.</summary>
	public bool IsFiltered => _filtered && DataLength > 0;

	/// <summary>First displayed physical byte offset.</summary>
	public long FilterStartOffset => IsFiltered ? Math.Clamp(_filterStart, 0, Math.Max(0, DataLength - 1)) : 0;

	/// <summary>Exclusive end physical byte offset of the displayed range.</summary>
	public long FilterEndOffset => IsFiltered ? Math.Clamp(_filterEnd, FilterStartOffset + 1, DataLength) : DataLength;

	/// <summary>Number of currently displayed bytes.</summary>
	public long VisibleLength => IsFiltered ? FilterEndOffset - FilterStartOffset : DataLength;

	/// <summary>The value format cell width in bytes.</summary>
	public int ValueByteCount => ValueFormat.GetByteCount();

	/// <summary>The current effective bytes per row (resolves Fit to width).</summary>
	public int EffectiveBytesPerRow => _layoutBytesPerRow;

	/// <summary>Encoding used for the ASCII column and ASCII typing.</summary>
	public Encoding DisplayEncoding => _encoding;

	/// <summary>Current zoom control overlay (baseline bottom-right zoom margin).</summary>
	public Control ZoomControl => _zoomControlHost;

	/// <summary>Raised when the caret offset changes.</summary>
	public event EventHandler? CaretOffsetChanged;

	/// <summary>Raised when the selection anchor/focus or selection presence changes.</summary>
	public event EventHandler? SelectionChanged;

	/// <summary>Raised when <see cref="FilePath"/> could not be opened.</summary>
	public event EventHandler<string>? FileLoadFailed;

	/// <summary>Raised when Ctrl+S is pressed in the hex viewer.</summary>
	public event EventHandler? SaveRequested;

	/// <summary>Raised when the document dirty flag changes.</summary>
	public event EventHandler? DocumentDirtyChanged;

	/// <summary>Last error from loading <see cref="FilePath"/>, or null when loading succeeded.</summary>
	public string? LastLoadError { get; private set; }

	/// <summary>
	/// Optional test/host clipboard hook. When set, all copy APIs and Ctrl+C send text through
	/// this callback instead of the TopLevel clipboard.
	/// </summary>
	public Func<string, Task>? ClipboardWriter { get; set; }

	/// <summary>Optional test/host clipboard read hook used by paste commands.</summary>
	public Func<Task<string?>>? ClipboardReader { get; set; }

	public HexView()
	{
		Focusable = true;
		IsTabStop = true;
		ClipToBounds = true;

		_typeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);

		_scrollViewer = new ScrollViewer
		{
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Stretch,
			Padding = default,
			Focusable = false,
			IsTabStop = false,
		};

		_surface = new HexSurface(this);
		_scrollViewer.Content = _surface;
		_scrollViewer.ScrollChanged += OnScrollViewerScrollChanged;
		_scrollViewer.SizeChanged += OnScrollViewerSizeChanged;
		_surface.SizeChanged += (_, _) => ApplyPendingScroll();

		_surface.PointerPressed += OnSurfacePointerPressed;
		_surface.PointerMoved += OnSurfacePointerMoved;
		_surface.PointerReleased += OnSurfacePointerReleased;
		_surface.PointerCaptureLost += OnSurfacePointerCaptureLost;
		_surface.PointerExited += (_, _) => { _hoverOffset = -1; _cachedHoverOffset = -2; _cachedHoverRanges = Array.Empty<HexStructureRange>(); _surface.InvalidateVisual(); };
		_surface.PointerWheelChanged += OnSurfacePointerWheelChanged;

		GotFocus += (_, _) => _surface.InvalidateVisual();
		LostFocus += (_, _) => { CancelPendingChord(); _surface.InvalidateVisual(); };

		_zoomBox = new ComboBox
		{
			IsEditable = true,
			Width = 92,
			MinHeight = 22,
			Padding = new Thickness(4, 0),
			FontSize = 10,
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(0, 0, 18, 16),
			ItemsSource = new[] { "100%", "125%", "150%", "200%", "300%" },
			Text = "100%",
		};
		ToolTip.SetTip(_zoomBox, Localization.T("Zoom"));
		_zoomBox.KeyDown += OnZoomBoxKeyDown;
		_zoomBox.LostFocus += (_, _) => CommitZoomText();
		_zoomBox.SelectionChanged += (_, _) => CommitZoomText();
		_zoomControlHost = new Border
		{
			Background = null,
			IsHitTestVisible = true,
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Bottom,
			Child = _zoomBox,
		};
		_rootGrid = new Grid();
		_rootGrid.Children.Add(_scrollViewer);
		_rootGrid.Children.Add(_zoomControlHost);
		Content = _rootGrid;

		_ownedDocument = new HexDocument(Localization.T("Bytes"), Array.Empty<byte>());
		_document = _ownedDocument;

		ApplyTheme();
		SyncOptionFields();
		RecomputeFontMetrics();
		RecomputeGeometry();
		SyncZoomBox();
	}

	// ---------------------------------------------------------------------
	// Public properties
	// ---------------------------------------------------------------------

	/// <summary>Currently displayed document. Assigning replaces the view content and resets the caret/scroll.</summary>
	public HexDocument? Document
	{
		get => GetValue(DocumentProperty);
		set => SetValue(DocumentProperty, value);
	}

	/// <summary>Convenience property for viewing an in-memory byte array.</summary>
	public byte[]? Bytes
	{
		get => GetValue(BytesProperty);
		set => SetValue(BytesProperty, value);
	}

	/// <summary>Alias for <see cref="Bytes"/>; both properties stay in sync.</summary>
	public byte[]? Data
	{
		get => GetValue(DataProperty);
		set => SetValue(DataProperty, value);
	}

	/// <summary>
	/// Path of a file to display. Setting this loads the file through <see cref="HexDocument.FromFile"/>
	/// (memory mapped for non-empty files). Use <see cref="LoadFile"/> to get exceptions on failure.
	/// </summary>
	public bool UseMemoryMappedIO
	{
		get => GetValue(UseMemoryMappedIOProperty);
		set => SetValue(UseMemoryMappedIOProperty, value);
	}

	/// <summary>True for Debugger Memory hex views (gated by BackgroundImageApplyToHexViewer).</summary>
	public bool IsDebuggerMemoryView
	{
		get => GetValue(IsDebuggerMemoryViewProperty);
		set => SetValue(IsDebuggerMemoryViewProperty, value);
	}

	public string? FilePath
	{
		get => GetValue(FilePathProperty);
		set => SetValue(FilePathProperty, value);
	}

	/// <summary>Bytes shown per row. Supported values are 8, 16 (default) and 32.</summary>
	public int BytesPerRow
	{
		get => GetValue(BytesPerRowProperty);
		set => SetValue(BytesPerRowProperty, value);
	}

	/// <summary>Whether the offset column is displayed.</summary>
	public bool ShowOffset
	{
		get => GetValue(ShowOffsetProperty);
		set => SetValue(ShowOffsetProperty, value);
	}

	/// <summary>Whether the values (hex/decimal/typed) column is displayed.</summary>
	public bool ShowValues
	{
		get => GetValue(ShowValuesProperty);
		set => SetValue(ShowValuesProperty, value);
	}

	/// <summary>Whether the printable ASCII column is displayed.</summary>
	public bool ShowAscii
	{
		get => GetValue(ShowAsciiProperty);
		set => SetValue(ShowAsciiProperty, value);
	}

	/// <summary>Use lower-case hexadecimal digits instead of upper-case digits for values.</summary>
	public bool LowerCaseHex
	{
		get => GetValue(LowerCaseHexProperty);
		set => SetValue(LowerCaseHexProperty, value);
	}

	/// <summary>Use lower-case hexadecimal digits for offsets.</summary>
	public bool OffsetLowerCaseHex
	{
		get => GetValue(OffsetLowerCaseHexProperty);
		set => SetValue(OffsetLowerCaseHexProperty, value);
	}

	/// <summary>When true, offsets are relative to the visible start position plus <see cref="BasePosition"/>.</summary>
	public bool UseRelativePositions
	{
		get => GetValue(UseRelativePositionsProperty);
		set => SetValue(UseRelativePositionsProperty, value);
	}

	/// <summary>Added to offsets before they are displayed.</summary>
	public long BasePosition
	{
		get => GetValue(BasePositionProperty);
		set => SetValue(BasePositionProperty, value);
	}

	/// <summary>Explicit offset bit width (4..64); 0 computes the width automatically.</summary>
	public int OffsetBitSize
	{
		get => GetValue(OffsetBitSizeProperty);
		set => SetValue(OffsetBitSizeProperty, value);
	}

	/// <summary>Optional explicit filter start (physical offset), used with <see cref="ShowOnlySelectedBytes"/>.</summary>
	public long FilterStartSetting
	{
		get => _filterStart;
		set { _filterStart = Math.Max(0, value); ApplyFilter(true); }
	}

	public bool EnableColorization
	{
		get => GetValue(EnableColorizationProperty);
		set => SetValue(EnableColorizationProperty, value);
	}

	public bool EnableHighlightCurrentLine
	{
		get => GetValue(EnableHighlightCurrentLineProperty);
		set => SetValue(EnableHighlightCurrentLineProperty, value);
	}

	public bool HighlightCurrentValue
	{
		get => GetValue(HighlightCurrentValueProperty);
		set => SetValue(HighlightCurrentValueProperty, value);
	}

	public bool HighlightActiveColumn
	{
		get => GetValue(HighlightActiveColumnProperty);
		set => SetValue(HighlightActiveColumnProperty, value);
	}

	public bool HighlightStructureUnderMouseCursor
	{
		get => GetValue(HighlightStructureUnderMouseCursorProperty);
		set => SetValue(HighlightStructureUnderMouseCursorProperty, value);
	}

	public bool ShowColumnLines
	{
		get => GetValue(ShowColumnLinesProperty);
		set => SetValue(ShowColumnLinesProperty, value);
	}

	public HexColumnLineKind ColumnLine0
	{
		get => GetValue(ColumnLine0Property);
		set => SetValue(ColumnLine0Property, value);
	}

	public HexColumnLineKind ColumnLine1
	{
		get => GetValue(ColumnLine1Property);
		set => SetValue(ColumnLine1Property, value);
	}

	public HexColumnLineKind ColumnGroupLine0
	{
		get => GetValue(ColumnGroupLine0Property);
		set => SetValue(ColumnGroupLine0Property, value);
	}

	public HexColumnLineKind ColumnGroupLine1
	{
		get => GetValue(ColumnGroupLine1Property);
		set => SetValue(ColumnGroupLine1Property, value);
	}

	public bool HorizontalScrollBarEnabled
	{
		get => GetValue(HorizontalScrollBarEnabledProperty);
		set => SetValue(HorizontalScrollBarEnabledProperty, value);
	}

	public bool VerticalScrollBarEnabled
	{
		get => GetValue(VerticalScrollBarEnabledProperty);
		set => SetValue(VerticalScrollBarEnabledProperty, value);
	}

	public bool SelectionMargin
	{
		get => GetValue(SelectionMarginProperty);
		set => SetValue(SelectionMarginProperty, value);
	}

	public bool GlyphMargin
	{
		get => GetValue(GlyphMarginProperty);
		set => SetValue(GlyphMarginProperty, value);
	}

	public bool ShowZoomControl
	{
		get => GetValue(ShowZoomControlProperty);
		set => SetValue(ShowZoomControlProperty, value);
	}

	public bool EnableMouseWheelZoom
	{
		get => GetValue(EnableMouseWheelZoomProperty);
		set => SetValue(EnableMouseWheelZoomProperty, value);
	}

	public bool RemoveExtraTextLineVerticalPixels
	{
		get => GetValue(RemoveExtraTextLineVerticalPixelsProperty);
		set => SetValue(RemoveExtraTextLineVerticalPixelsProperty, value);
	}

	public int EncodingCodePage
	{
		get => GetValue(EncodingCodePageProperty);
		set => SetValue(EncodingCodePageProperty, value);
	}

	public double ZoomLevel
	{
		get => GetValue(ZoomLevelProperty);
		set => SetValue(ZoomLevelProperty, value);
	}

	/// <summary>Zero-based active byte/caret offset. Setting it moves the caret, clears selection and scrolls it into view.</summary>
	public long CaretOffset
	{
		get => GetValue(CaretOffsetProperty);
		set => SetValue(CaretOffsetProperty, value);
	}

	/// <summary>Alias for <see cref="CaretOffset"/> (the selected/focus byte offset).</summary>
	public long SelectedOffset
	{
		get => CaretOffset;
		set => CaretOffset = value;
	}

	/// <summary>Anchor offset of the current selection (the fixed end during drag/Shift+arrow).</summary>
	public long SelectionAnchorOffset => _selectionAnchor;

	/// <summary>First selected byte offset (inclusive). Equals the caret offset when there is no selection.</summary>
	public long SelectionStartOffset => HasSelection ? Math.Min(_selectionAnchor, _selectionFocus) : _selectionFocus;

	/// <summary>Last selected byte offset (inclusive). Equals the caret offset when there is no selection.</summary>
	public long SelectionEndOffset => HasSelection ? Math.Max(_selectionAnchor, _selectionFocus) : _selectionFocus;

	/// <summary>Number of selected bytes (0 when there is no selection).</summary>
	public long SelectionLength => HasSelection ? Math.Abs(_selectionFocus - _selectionAnchor) + 1 : 0;

	/// <summary>True when a byte range is selected.</summary>
	public bool HasSelection => _hasSelection && DataLength > 0;

	/// <summary>Number of bytes in the current document.</summary>
	public long ByteLength => DataLength;

	/// <summary>Number of rows needed to display the current document.</summary>
	public long RowCount => ComputeRowCount();

	/// <summary>Current vertical scroll offset in pixels.</summary>
	public double VerticalOffset => _scrollViewer.Offset.Y;

	/// <summary>Font size used by the hex viewer.</summary>
	public new double FontSize
	{
		get => GetValue(FontSizeProperty);
		set => SetValue(FontSizeProperty, value);
	}

	/// <summary>Monospace font family list used by the hex viewer.</summary>
	public string EditorFontFamily
	{
		get => GetValue(EditorFontFamilyProperty);
		set => SetValue(EditorFontFamilyProperty, value);
	}

	/// <summary>Alias for <see cref="BytesPerRow"/> (baseline wording).</summary>
	public int BytesPerLine
	{
		get => BytesPerRow;
		set => BytesPerRow = value;
	}

	/// <summary>Resolves the structure description at <paramref name="offset"/> using the configured provider.</summary>
	public string? GetStructureTooltip(long offset)
	{
		try { return StructureTooltipProvider?.Invoke(offset); }
		catch { return null; }
	}

	/// <summary>Number of bytes between visual groups in the hex column (1 = no grouping).</summary>
	public int GroupSize
	{
		get => GetValue(GroupSizeProperty);
		set => SetValue(GroupSizeProperty, value);
	}

	/// <summary>Value format used for hex byte cells.</summary>
	public HexValueFormat ValueFormat
	{
		get => GetValue(ValueFormatProperty);
		set => SetValue(ValueFormatProperty, value);
	}

	/// <summary>Format used for row offset labels and copy-offset commands.</summary>
	public HexOffsetFormat OffsetFormat
	{
		get => GetValue(OffsetFormatProperty);
		set => SetValue(OffsetFormatProperty, value);
	}

	/// <summary>When true, typing inserts bytes instead of overwriting them.</summary>
	public bool InsertMode
	{
		get => GetValue(InsertModeProperty);
		set => SetValue(InsertModeProperty, value);
	}

	/// <summary>When false, edits through the viewer are disabled.</summary>
	public bool IsEditable { get; set; } = true;

	/// <summary>Optional tooltip provider describing the PE/metadata structure at an offset.</summary>
	public Func<long, string?>? StructureTooltipProvider { get; set; }

	/// <summary>Optional resolver returning a referenced offset (Ctrl+click/double-click navigation).</summary>
	public Func<long, long?>? StructureReferenceResolver { get; set; }

	/// <summary>Optional handler for structure ranges that navigate to metadata token or resource nodes.</summary>
	public Func<long, bool>? StructureNavigationHandler { get; set; }

	/// <summary>Last structure tooltip text resolved for the hovered byte.</summary>
	public string? LastHoverTooltip { get; private set; }

	/// <summary>Number of matches for the current search pattern.</summary>
	public int SearchMatchCount => _searchMatches.Count;

	/// <summary>Offset of the active search match, or -1.</summary>
	public long ActiveSearchOffset => _activeSearchMatch >= 0 && _activeSearchMatch < _searchMatches.Count ? _searchMatches[_activeSearchMatch].Start : -1;

	/// <summary>All current search match offsets.</summary>
	public IReadOnlyList<long> SearchMatchOffsets => _searchMatches.Select(m => m.Start).ToList();

	/// <summary>Zero-based index of the active search match, or -1.</summary>
	public int ActiveSearchMatchIndex => _activeSearchMatch;

	/// <summary>One-based number of the active search match, or 0.</summary>
	public int ActiveSearchMatchNumber => _activeSearchMatch >= 0 && _activeSearchMatch < _searchMatches.Count ? _activeSearchMatch + 1 : 0;

	/// <summary>Active data kind of the current search matcher.</summary>
	public HexDataKind SearchDataKind => _searchMatcher?.DataKind ?? HexDataKind.Bytes;
	public bool SearchMatchCase => _searchMatcher?.MatchCase ?? false;
	public bool SearchBigEndian => _searchMatcher?.BigEndian ?? false;
	public int SearchPatternByteCount => _searchMatcher?.ByteCount ?? 0;
	public bool HasActiveSearch => _searchMatcher is not null;
	/// <summary>Last search/replace validation or status error, if any.</summary>
	public string? LastSearchError { get; private set; }

	/// <summary>True when the document has unsaved edits.</summary>
	public bool IsDirty => _document?.IsDirty == true;

	private long DataLength => _document?.Length ?? 0;

	private static ImmutableSolidColorBrush Brush(Color color) => new(color);

	// ---------------------------------------------------------------------
	// Document loading
	// ---------------------------------------------------------------------

	/// <summary>
	/// Loads <paramref name="path"/> as a memory-mapped document. Throws if the file cannot be
	/// opened (unlike assigning <see cref="FilePath"/>, which records <see cref="LastLoadError"/>).
	/// </summary>
	public void LoadFile(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			throw new ArgumentException(Localization.T("A file path is required."), nameof(path));
		var document = HexDocument.FromFile(path, UseMemoryMappedIO);
		LastLoadError = null;
		_syncingFilePath = true;
		try {
			SetCurrentValue(FilePathProperty, path);
		}
		finally {
			_syncingFilePath = false;
		}
		ApplyOwnedDocument(document);
	}

	private void ApplyOwnedDocument(HexDocument document)
	{
		CancelPendingChord();
		var oldOwned = _ownedDocument;
		if (oldOwned is not null && !ReferenceEquals(oldOwned, document))
		{
			oldOwned.Changed -= OnDocumentBytesChanged;
			oldOwned.DirtyChanged -= OnDocumentDirtyChanged;
		}
		if (!ReferenceEquals(_document, document))
		{
			if (_document is not null && !ReferenceEquals(_document, oldOwned))
			{
				_document.Changed -= OnDocumentBytesChanged;
				_document.DirtyChanged -= OnDocumentDirtyChanged;
			}
		}
		_ownedDocument = document;
		_document = document;
		if (document is not null)
		{
			document.Changed -= OnDocumentBytesChanged;
			document.Changed += OnDocumentBytesChanged;
			document.DirtyChanged -= OnDocumentDirtyChanged;
			document.DirtyChanged += OnDocumentDirtyChanged;
		}
		_syncingDocument = true;
		try {
			SetCurrentValue(DocumentProperty, document);
		}
		finally {
			_syncingDocument = false;
		}
		if (oldOwned is not null && !ReferenceEquals(oldOwned, document))
			oldOwned.Dispose();
		OnDocumentContentChanged();
	}

	private void ApplyExternalDocument(HexDocument? document)
	{
		CancelPendingChord();
		var oldOwned = _ownedDocument;
		if (_document is not null && !ReferenceEquals(_document, oldOwned))
		{
			_document.Changed -= OnDocumentBytesChanged;
			_document.DirtyChanged -= OnDocumentDirtyChanged;
		}
		_ownedDocument = null;
		_document = document;
		if (document is not null)
		{
			document.Changed -= OnDocumentBytesChanged;
			document.Changed += OnDocumentBytesChanged;
			document.DirtyChanged -= OnDocumentDirtyChanged;
			document.DirtyChanged += OnDocumentDirtyChanged;
		}
		if (oldOwned is not null)
			oldOwned.Dispose();
		OnDocumentContentChanged();
	}

	private void OnDocumentBytesChanged(object? sender, EventArgs e)
	{
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(() => OnDocumentBytesChanged(sender, e));
			return;
		}
		_offsetTextCache.Clear();
		if (_filtered)
		{
			if (_filterEnd > DataLength)
				_filterEnd = DataLength;
			if (_filterStart >= DataLength)
				_filterStart = Math.Max(0, DataLength - 1);
			if (_filterEnd <= _filterStart)
			{
				_filtered = false;
				_filterStart = 0;
				_filterEnd = DataLength;
			}
		}
		RecomputeGeometry();
		if (DataLength <= 0)
		{
			_selectionAnchor = 0;
			_selectionFocus = 0;
			_hasSelection = false;
		}
		else
		{
			_selectionAnchor = ClampOffset(_selectionAnchor);
			_selectionFocus = ClampOffset(_selectionFocus);
		}
		RefreshSearchMatches();
		_surface?.InvalidateMeasure();
		_surface?.InvalidateVisual();
	}

	private void OnDocumentDirtyChanged(object? sender, EventArgs e)
	{
		if (!Dispatcher.UIThread.CheckAccess())
		{
			Dispatcher.UIThread.Post(() => OnDocumentDirtyChanged(sender, e));
			return;
		}
		DocumentDirtyChanged?.Invoke(this, EventArgs.Empty);
	}

	private void OnDocumentContentChanged()
	{
		_selectionAnchor = 0;
		_selectionFocus = 0;
		_hasSelection = false;
		_dragging = false;
		_caretInAscii = false;
		_pendingNibble = -1;
		_searchMatches.Clear();
		_activeSearchMatch = -1;
		_pendingScrollOffset = -1;
		_pendingScrollCenter = false;
		_filtered = false;
		_filterStart = 0;
		_filterEnd = DataLength;
		SetCurrentValue(IsFilteredProperty, false);

		_syncingCaret = true;
		try {
			SetCurrentValue(CaretOffsetProperty, 0L);
		}
		finally {
			_syncingCaret = false;
		}

		if (_scrollViewer is not null) {
			var offset = _scrollViewer.Offset;
			if (offset.X != 0 || offset.Y != 0)
				_scrollViewer.Offset = default;
		}
		_offsetTextCache.Clear();
		RecomputeGeometry();
		_surface?.InvalidateMeasure();
		_surface?.InvalidateVisual();
		SelectionChanged?.Invoke(this, EventArgs.Empty);
		CaretOffsetChanged?.Invoke(this, EventArgs.Empty);
	}

	// ---------------------------------------------------------------------
	// Property changes / theme / metrics
	// ---------------------------------------------------------------------

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (_surface is null || _scrollViewer is null)
			return;

		var property = change.Property;
		if (property == DocumentProperty) {
			if (!_syncingDocument)
				ApplyExternalDocument(change.GetNewValue<HexDocument?>());
		}
		else if (property == BytesProperty || property == DataProperty) {
			if (_syncingBytes)
				return;
			byte[] bytes = change.GetNewValue<byte[]?>() ?? Array.Empty<byte>();
			_syncingBytes = true;
			try {
				if (property != BytesProperty)
					SetCurrentValue(BytesProperty, bytes);
				if (property != DataProperty)
					SetCurrentValue(DataProperty, bytes);
			}
			finally {
				_syncingBytes = false;
			}
			LastLoadError = null;
			ApplyOwnedDocument(new HexDocument(Localization.T("Bytes"), bytes));
		}
		else if (property == FilePathProperty) {
			if (!_syncingFilePath)
				OnFilePathChanged(change.GetNewValue<string?>());
		}
		else if (property == BytesPerRowProperty || property == ShowAsciiProperty || property == ShowOffsetProperty ||
			property == ShowValuesProperty || property == ValueFormatProperty || property == OffsetFormatProperty ||
			property == GroupSizeProperty || property == OffsetBitSizeProperty || property == SelectionMarginProperty ||
			property == GlyphMarginProperty) {
			SyncOptionFields();
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
			if (DataLength > 0)
				EnsureOffsetVisible(_selectionFocus, center: false);
		}
		else if (property == LowerCaseHexProperty || property == OffsetLowerCaseHexProperty) {
			SyncOptionFields();
			ClearTextCaches();
			_surface.InvalidateVisual();
		}
		else if (property == InsertModeProperty) {
			_insertMode = InsertMode;
			_pendingNibble = -1;
		}
		else if (property == FontSizeProperty || property == EditorFontFamilyProperty || property == ZoomLevelProperty ||
			property == RemoveExtraTextLineVerticalPixelsProperty) {
			if (property == EditorFontFamilyProperty) {
				string family = change.GetNewValue<string>();
				try {
					_fontFamily = new FontFamily(string.IsNullOrWhiteSpace(family) ? FontFamilyList : family);
				}
				catch {
					_fontFamily = new FontFamily(FontFamilyList);
				}
			}
			SyncOptionFields();
			RecomputeFontMetrics();
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
			SyncZoomBox();
		}
		else if (property == EncodingCodePageProperty) {
			SyncOptionFields();
			ClearTextCaches();
			_surface.InvalidateVisual();
		}
		else if (property == IsDebuggerMemoryViewProperty) {
			_surface.InvalidateVisual();
		}
		else if (property == HorizontalScrollBarEnabledProperty || property == VerticalScrollBarEnabledProperty ||
			property == ShowZoomControlProperty) {
			SyncOptionFields();
			UpdateScrollBarVisibility();
		}
		else if (property == BasePositionProperty || property == UseRelativePositionsProperty) {
			SyncOptionFields();
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == EnableColorizationProperty || property == EnableHighlightCurrentLineProperty ||
			property == HighlightCurrentValueProperty || property == HighlightActiveColumnProperty ||
			property == HighlightStructureUnderMouseCursorProperty || property == ShowColumnLinesProperty ||
			property == ColumnLine0Property || property == ColumnLine1Property ||
			property == ColumnGroupLine0Property || property == ColumnGroupLine1Property) {
			SyncOptionFields();
			_surface.InvalidateVisual();
		}
		else if (property == CaretOffsetProperty) {
			if (!_syncingCaret) {
				long clamped = ClampOffset(change.GetNewValue<long>());
				UpdateSelectionState(clamped, clamped, false, ensureVisible: true, center: false);
			}
		}
	}

	private void SyncOptionFields()
	{
		_showOffset = ShowOffset;
		_showValues = ShowValues;
		_showAscii = ShowAscii;
		_offsetLowerCase = OffsetLowerCaseHex;
		_groupSize = GroupSize;
		_valueFormat = ValueFormat;
		_offsetFormat = OffsetFormat;
		_insertMode = InsertMode;
		_enableColorization = EnableColorization;
		_highlightCurrentLine = EnableHighlightCurrentLine;
		_highlightCurrentValue = HighlightCurrentValue;
		_highlightActiveColumn = HighlightActiveColumn;
		_highlightStructureUnderMouse = HighlightStructureUnderMouseCursor;
		_showColumnLines = ShowColumnLines;
		_columnLine0 = ColumnLine0;
		_columnLine1 = ColumnLine1;
		_columnGroupLine0 = ColumnGroupLine0;
		_columnGroupLine1 = ColumnGroupLine1;
		_selectionMargin = SelectionMargin;
		_glyphMargin = GlyphMargin;
		_removeExtraVerticalPixels = RemoveExtraTextLineVerticalPixels;
		_encoding = HexEncodingCatalog.GetEncoding(EncodingCodePage);
		_basePosition = BasePosition;
		_useRelativePositions = UseRelativePositions;
		_offsetBitSize = OffsetBitSize;
		UpdateScrollBarVisibility();
	}

	private void UpdateScrollBarVisibility()
	{
		if (_scrollViewer is null)
			return;
		_scrollViewer.HorizontalScrollBarVisibility = HorizontalScrollBarEnabled ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
		_scrollViewer.VerticalScrollBarVisibility = VerticalScrollBarEnabled ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
		if (_zoomControlHost is not null)
			_zoomControlHost.IsVisible = ShowZoomControl;
	}

	private void OnSurfacePointerWheelChanged(object? sender, PointerWheelEventArgs e)
	{
		if (EnableMouseWheelZoom && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
		{
			if (e.Delta.Y > 0)
				ZoomIn();
			else if (e.Delta.Y < 0)
				ZoomOut();
			e.Handled = true;
		}
	}

	private void OnZoomBoxKeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter)
		{
			CommitZoomText();
			Focus();
			e.Handled = true;
		}
		else if (e.Key == Key.Escape)
		{
			SyncZoomBox();
			Focus();
			e.Handled = true;
		}
	}

	private void SyncZoomBox()
	{
		if (_zoomBox is null)
			return;
		_syncingZoom = true;
		try {
			_zoomBox.Text = $"{Math.Round(ZoomLevel):0}%";
		}
		finally {
			_syncingZoom = false;
		}
	}

	private void CommitZoomText()
	{
		if (_syncingZoom || _zoomBox is null)
			return;
		var text = (_zoomBox.Text ?? string.Empty).Trim().TrimEnd('%');
		if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
			ZoomLevel = value;
		SyncZoomBox();
	}

	/// <summary>Zoom in by one baseline zoom step.</summary>
	public void ZoomIn() => ZoomLevel = NextZoom(ZoomLevel, true);

	/// <summary>Zoom out by one baseline zoom step.</summary>
	public void ZoomOut() => ZoomLevel = NextZoom(ZoomLevel, false);

	/// <summary>Reset zoom to 100%.</summary>
	public void ResetZoom() => ZoomLevel = 100;

	private static double NextZoom(double current, bool zoomIn)
	{
		double[] steps = { 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400 };
		if (zoomIn)
		{
			foreach (var s in steps)
				if (s > current + 0.01)
					return s;
			return 400;
		}
		for (int i = steps.Length - 1; i >= 0; i--)
			if (steps[i] < current - 0.01)
				return steps[i];
		return 20;
	}

	/// <summary>Applies local per-view settings (baseline Edit Local Settings dialog).</summary>
	public void ApplyLocalSettings(HexLocalSettings settings)
	{
		if (settings is null)
			throw new ArgumentNullException(nameof(settings));
		ShowOffset = settings.ShowOffsetColumn;
		ShowValues = settings.ShowValuesColumn;
		ShowAscii = settings.ShowAsciiColumn;
		BasePosition = settings.BasePosition;
		UseRelativePositions = settings.UseRelativePositions;
		OffsetBitSize = settings.OffsetBitSize;
		ValueFormat = settings.ValueFormat;
		BytesPerRow = HexFormatCatalog.IsSupportedBytesPerLine(settings.BytesPerLine) ? settings.BytesPerLine : 16;
		if (DataLength > 0)
		{
			long start = Math.Clamp(settings.StartPosition, 0, DataLength - 1);
			long end = Math.Clamp(settings.EndPosition, start, DataLength - 1) + 1;
			SetVisibleRange(start, end);
		}
	}

	/// <summary>Captures the current local view settings.</summary>
	public HexLocalSettings GetLocalSettings()
	{
		long start = FilterStartOffset;
		long end = Math.Max(start, FilterEndOffset - 1);
		return new HexLocalSettings
		{
			ShowOffsetColumn = ShowOffset,
			ShowValuesColumn = ShowValues,
			ShowAsciiColumn = ShowAscii,
			StartPosition = start,
			EndPosition = end,
			BasePosition = BasePosition,
			UseRelativePositions = UseRelativePositions,
			OffsetBitSize = OffsetBitSize,
			ValueFormat = ValueFormat,
			BytesPerLine = BytesPerRow,
		};
	}

	private void OnFilePathChanged(string? path)
	{
		if (string.IsNullOrWhiteSpace(path)) {
			LastLoadError = null;
			ApplyOwnedDocument(new HexDocument(Localization.T("Bytes"), Array.Empty<byte>()));
			return;
		}
		try {
			var document = HexDocument.FromFile(path, UseMemoryMappedIO);
			LastLoadError = null;
			ApplyOwnedDocument(document);
		}
		catch (Exception ex) {
			LastLoadError = ex.Message;
			ApplyOwnedDocument(new HexDocument(Path.GetFileName(path), Array.Empty<byte>(), path));
			FileLoadFailed?.Invoke(this, ex.Message);
		}
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ThemeManager.Changed -= OnThemeChanged;
		ThemeManager.Changed += OnThemeChanged;
		BackgroundImageService.Changed -= OnBackgroundImageChanged;
		BackgroundImageService.Changed += OnBackgroundImageChanged;
		ApplyTheme();
		SyncViewportConstraints();
		ApplyPendingScroll();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		ThemeManager.Changed -= OnThemeChanged;
		BackgroundImageService.Changed -= OnBackgroundImageChanged;
		_dragging = false;
		LastHoverTooltip = null;
		base.OnDetachedFromVisualTree(e);
	}

	private void OnBackgroundImageChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			_surface?.InvalidateVisual();
		else
			Dispatcher.UIThread.Post(() => _surface?.InvalidateVisual());
	}

	private void OnThemeChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			ApplyTheme();
		else
			Dispatcher.UIThread.Post(ApplyTheme);
	}

	private void ApplyTheme()
	{
		ThemePalette? palette = null;
		try {
			palette = ThemeManager.Current;
		}
		catch {
			// Fall back to the dark defaults initialized on the fields.
		}

		Color background = palette?.CodeBackground ?? Color.Parse("#1E1E1E");
		Color foreground = palette?.TextPrimary ?? Color.Parse("#DCDCDC");
		Color offset = palette?.GutterForeground ?? Color.Parse("#858585");
		Color selection = palette?.SelectionBackground ?? Color.Parse("#3399FF");
		Color currentRow = palette?.CurrentLineBackground ?? Color.Parse("#464646");
		Color accent = palette?.Accent ?? Color.Parse("#007ACC");
		Color border = palette?.BorderLight ?? Color.Parse("#333337");

		_backgroundBrush = Brush(background);
		_offsetBrush = Brush(offset);
		_hexBrush = Brush(foreground);
		_asciiBrush = Brush(foreground);
		_selectionBrush = Brush(selection);
		_currentRowBrush = Brush(currentRow);
		_caretBrush = Brush(accent);
		_caretDimBrush = new ImmutableSolidColorBrush(accent, 0.45);
		_borderPen = new ImmutablePen(Brush(border), 1);
		_caretPen = new ImmutablePen(Brush(accent), 1.25);
		_caretDimPen = new ImmutablePen(_caretDimBrush, 1);
		_accentColor = accent;
		_borderColor = border;
		_valueHighlightBrush = new ImmutableSolidColorBrush(accent, 0.22);
		_activeColumnBrush = new ImmutableSolidColorBrush(foreground, 0.055);
		_hoverStructureBrush = new ImmutableSolidColorBrush(accent, 0.16);
		_marginBackgroundBrush = new ImmutableSolidColorBrush(palette?.PanelAltBackground ?? Color.Parse("#252526"));
		_selectionMarginMarkerBrush = new ImmutableSolidColorBrush(accent, 0.65);
		_columnPens.Clear();
		_asciiColumnPens.Clear();
		_structureColors.Clear();

		ClearTextCaches();
		_scrollViewer?.Background = _backgroundBrush;
		_surface?.InvalidateVisual();
	}

	private void ClearTextCaches()
	{
		Array.Clear(_hexTextCache, 0, _hexTextCache.Length);
		Array.Clear(_asciiTextCache, 0, _asciiTextCache.Length);
		_offsetTextCache.Clear();
		_valueTextCache.Clear();
	}

	private static ImmutableSolidColorBrush Tint(Color color, double alpha) =>
		new(Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B));

	private IPen GetColumnPen(HexColumnLineKind kind, double alpha = 1.0)
	{
		if (kind == HexColumnLineKind.None)
			return _borderPen;
		var cache = alpha >= 1.0 ? _columnPens : _asciiColumnPens;
		if (cache.TryGetValue(kind, out var pen))
			return pen;
		Color c = _borderColor;
		var brush = new ImmutableSolidColorBrush(Color.FromArgb((byte)Math.Clamp(255 * alpha, 0, 255), c.R, c.G, c.B));
		IDashStyle? dash = kind switch
		{
			HexColumnLineKind.Dashed_1_1 => new DashStyle(new double[] { 1, 1 }, 0),
			HexColumnLineKind.Dashed_2_2 => new DashStyle(new double[] { 2, 2 }, 0),
			HexColumnLineKind.Dashed_3_3 => new DashStyle(new double[] { 3, 3 }, 0),
			HexColumnLineKind.Dashed_4_4 => new DashStyle(new double[] { 4, 4 }, 0),
			_ => null,
		};
		pen = new Pen(brush, 1, dash, PenLineCap.Flat);
		cache[kind] = pen;
		return pen;
	}

	private Color GetStructureColor(HexStructureCategory category)
	{
		if (_structureColors.TryGetValue(category, out var c))
			return c;
		c = category switch
		{
			HexStructureCategory.DosHeader or HexStructureCategory.PeHeader or HexStructureCategory.OptionalHeader or
				HexStructureCategory.SectionHeader or HexStructureCategory.CorHeader => Color.Parse("#4FC1FF"),
			HexStructureCategory.Section => Color.Parse("#6A9955"),
			HexStructureCategory.Metadata or HexStructureCategory.MetadataTable => Color.Parse("#C586C0"),
			HexStructureCategory.MetadataHeap => Color.Parse("#DCDCAA"),
			HexStructureCategory.Method => Color.Parse("#DCDCAA"),
			HexStructureCategory.Field => Color.Parse("#CE9178"),
			HexStructureCategory.Resource => Color.Parse("#B5CEA8"),
			_ => Color.Parse("#9CDCFE"),
		};
		_structureColors[category] = c;
		return c;
	}

	private void RecomputeFontMetrics()
	{
		double baseSize = FontSize >= 4 && double.IsFinite(FontSize) ? FontSize : 13.5;
		double zoom = ZoomLevel > 0 && double.IsFinite(ZoomLevel) ? ZoomLevel : 100;
		double size = baseSize * zoom / 100.0;
		_fontSize = size;
		_typeface = new Typeface(_fontFamily, FontStyle.Normal, FontWeight.Normal);

		var probe = new FormattedText("Mg", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _hexBrush);
		var widthProbe = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _hexBrush);
		double charWidth = widthProbe.WidthIncludingTrailingWhitespace / 10.0;
		if (double.IsNaN(charWidth) || double.IsInfinity(charWidth) || charWidth <= 0)
			charWidth = _fontSize * 0.6;
		_charWidth = charWidth;

		double probeHeight = probe.Height;
		if (double.IsNaN(probeHeight) || double.IsInfinity(probeHeight) || probeHeight <= 0)
			probeHeight = _fontSize * 1.2;
		double padding = _removeExtraVerticalPixels ? 0 : 4;
		_rowHeight = Math.Max(Math.Round(_fontSize * 1.55), Math.Ceiling(probeHeight + padding));
		_textTopOffset = Math.Max(0, (_rowHeight - probeHeight) / 2.0);
		ClearTextCaches();
	}

	private int ValueByteCountForLayout => _valueFormat.GetByteCount();
	private int ValueFormattedLengthForLayout => _valueFormat.GetFormattedLength();
	private int ValueCellsPerRow => Math.Max(1, _layoutBytesPerRow / Math.Max(1, ValueByteCountForLayout));
	private int ValueCellsPerGroup
	{
		get
		{
			int vb = Math.Max(1, ValueByteCountForLayout);
			int groupBytes = _groupSize > 0 ? _groupSize : 8;
			groupBytes = Math.Max(vb, (groupBytes + vb - 1) / vb * vb);
			return Math.Max(1, groupBytes / vb);
		}
	}

	private double GetValueCellX(int cellIndex)
	{
		int vl = ValueFormattedLengthForLayout;
		double x = _hexX + cellIndex * (vl + 1) * _charWidth;
		int cpg = ValueCellsPerGroup;
		if (cellIndex >= cpg)
			x += (cellIndex / cpg) * _charWidth;
		return x;
	}

	private double GetHexColumnX(int column)
	{
		int vb = Math.Max(1, ValueByteCountForLayout);
		int cellIndex = column / vb;
		int within = column % vb;
		int vl = ValueFormattedLengthForLayout;
		// Center the value cell text: byte columns inside a multi-byte cell map across formatted digits.
		double baseX = GetValueCellX(cellIndex);
		if (vb == 1)
			return baseX;
		return baseX + (within * vl / vb) * _charWidth;
	}

	private double GetValueCellWidthChars() => ValueFormattedLengthForLayout;

	private void RecomputeGeometry()
	{
		long length = DataLength;
		int vb = Math.Max(1, _valueFormat.GetByteCount());
		int vl = Math.Max(1, _valueFormat.GetFormattedLength());
		_layoutBytesPerRow = ComputeBytesPerRow(vb, vl);

		long maxLogical = ComputeMaxLogicalOffset();
		_offsetDigits = HexOffsetFormatting.AutoOffsetDigits(maxLogical, _offsetBitSize);
		if (_offsetFormat == HexOffsetFormat.Decimal && _offsetBitSize == 0)
			_offsetDigits = Math.Max(_offsetDigits, Math.Max(1, maxLogical.ToString(CultureInfo.InvariantCulture).Length));
		int offsetWidthChars = HexOffsetFormatting.GetDisplayWidth(_offsetDigits, _offsetFormat);

		_glyphMarginWidth = _glyphMargin ? _charWidth * 1.6 : 0;
		_selectionMarginWidth = _selectionMargin ? _charWidth * 1.6 : 0;
		_offsetX = LeftPadding + _glyphMarginWidth + _selectionMarginWidth;
		double x = _offsetX;
		if (_showOffset)
			x += offsetWidthChars * _charWidth + HexColumnGapChars * _charWidth;
		_hexDividerX = x - 1.5 * _charWidth;
		_hexX = x;
		int cells = Math.Max(1, _layoutBytesPerRow / vb);
		_asciiCellWidth = _charWidth;
		if (_showValues)
		{
			double valuesWidth = cells * vl * _charWidth + Math.Max(0, cells - 1) * _charWidth;
			int cpg = ValueCellsPerGroup;
			int groups = cells > 0 ? (cells - 1) / cpg : 0;
			valuesWidth += groups * _charWidth;
			_valueColumnWidth = valuesWidth;
			_hexWidth = valuesWidth;
			_hexX = x;
		}
		else
		{
			_valueColumnWidth = 0;
			_hexWidth = 0;
			_hexX = x;
		}
		double afterValues = _hexX + _hexWidth;
		_asciiX = afterValues + AsciiColumnGapChars * _charWidth;
		_asciiDividerX = _asciiX - 0.75 * _charWidth;
		_asciiColumnWidth = _layoutBytesPerRow * _asciiCellWidth;
	}

	private int ComputeBytesPerRow(int valueByteCount, int valueFormattedLength)
	{
		int requested = BytesPerRow;
		if (requested > 0)
		{
			int rounded = Math.Max(valueByteCount, requested / valueByteCount * valueByteCount);
			if (rounded <= 0)
				rounded = valueByteCount;
			return rounded;
		}
		// Fit to width calculation (baseline HexBufferLineFormatterImpl.CalculateBytesPerLine).
		double viewport = EffectiveViewportWidth();
		if (viewport <= 0)
			viewport = Bounds.Width > 0 ? Bounds.Width : 700;
		int charsPerLine = Math.Max(1, (int)Math.Floor((viewport - LeftPadding - _glyphMarginWidth - _selectionMarginWidth - RightPadding) / Math.Max(1, _charWidth)));
		int columnCount = (_showOffset ? 1 : 0) + (_showValues ? 1 : 0) + (_showAscii ? 1 : 0);
		int fixedLength = Math.Max(0, columnCount - 1);
		if (_showOffset)
		{
			long maxLogical = ComputeMaxLogicalOffset();
			int digits = HexOffsetFormatting.AutoOffsetDigits(maxLogical, _offsetBitSize);
			fixedLength += HexOffsetFormatting.GetDisplayWidth(digits, _offsetFormat);
		}
		if (fixedLength >= charsPerLine)
			return valueByteCount;
		int remaining = charsPerLine - fixedLength;
		int vl = valueFormattedLength;
		int vb = valueByteCount;
		int vc;
		if (_showValues && _showAscii)
			vc = (remaining + 1) / (vl + 1 + vb);
		else if (_showValues)
			vc = (remaining + 1) / (vl + 1);
		else if (_showAscii)
			vc = remaining / vb;
		else
			vc = 1;
		vc = Math.Max(1, vc);
		int bytes = vc * vb;
		return Math.Clamp(bytes, 1, 1024);
	}

	private long ComputeMaxLogicalOffset()
	{
		long length = DataLength;
		long lastPhysical = length > 0 ? length - 1 : 0;
		long logicalMax = ToLogicalOffset(lastPhysical);
		return Math.Max(0, logicalMax);
	}

	/// <summary>Maps a physical byte offset to the displayed logical offset.</summary>
	public long ToLogicalOffset(long physicalOffset)
	{
		long start = IsFiltered ? FilterStartOffset : 0;
		long rel = physicalOffset - (_useRelativePositions ? start : 0);
		return rel + _basePosition;
	}

	/// <summary>Maps a displayed logical offset back to a physical byte offset.</summary>
	public long ToPhysicalOffset(long logicalOffset)
	{
		long start = IsFiltered ? FilterStartOffset : 0;
		return logicalOffset - _basePosition + (_useRelativePositions ? start : 0);
	}

	private long ComputeRowCount()
	{
		long length = VisibleLength;
		int bytesPerRow = Math.Max(1, _layoutBytesPerRow);
		if (length <= 0 || bytesPerRow <= 0)
			return 0;
		return (length + bytesPerRow - 1) / bytesPerRow;
	}

	private double ComputeContentHeight()
	{
		long rows = ComputeRowCount();
		double height = TopPadding + rows * _rowHeight + BottomPadding;
		if (double.IsNaN(height) || double.IsInfinity(height) || height < 0)
			height = TopPadding + BottomPadding;
		return height;
	}

	private double ComputeContentWidth()
	{
		double contentRight;
		if (_showAscii)
			contentRight = _asciiX + _asciiColumnWidth;
		else if (_showValues)
			contentRight = _hexX + _hexWidth;
		else if (_showOffset)
			contentRight = _offsetX + HexOffsetFormatting.GetDisplayWidth(_offsetDigits, _offsetFormat) * _charWidth;
		else
			contentRight = _offsetX;
		double width = contentRight + RightPadding;
		return double.IsFinite(width) && width > 0 ? width : 0;
	}

	// ---------------------------------------------------------------------
	// Selection / caret API
	// ---------------------------------------------------------------------

	private long ClampOffset(long offset)
	{
		long length = DataLength;
		if (length <= 0)
			return 0;
		long start = IsFiltered ? FilterStartOffset : 0;
		long end = IsFiltered ? FilterEndOffset - 1 : length - 1;
		if (offset < start)
			return start;
		if (offset > end)
			return Math.Max(start, end);
		return offset;
	}

	private void UpdateSelectionState(long anchor, long focus, bool hasSelection, bool ensureVisible, bool center)
	{
		long length = DataLength;
		if (length <= 0) {
			anchor = 0;
			focus = 0;
			hasSelection = false;
		}
		else {
			anchor = ClampOffset(anchor);
			focus = ClampOffset(focus);
		}
		hasSelection = hasSelection && length > 0;

		bool selectionChanged = anchor != _selectionAnchor || focus != _selectionFocus || hasSelection != _hasSelection;
		_selectionAnchor = anchor;
		_selectionFocus = focus;
		_hasSelection = hasSelection;
		long caret = focus;

		if (CaretOffset != caret) {
			_syncingCaret = true;
			try {
				SetCurrentValue(CaretOffsetProperty, caret);
			}
			finally {
				_syncingCaret = false;
			}
			CaretOffsetChanged?.Invoke(this, EventArgs.Empty);
		}

		if (ensureVisible && length > 0)
			EnsureOffsetVisible(caret, center);
		_surface?.InvalidateVisual();
		if (selectionChanged)
			SelectionChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// Moves the caret to <paramref name="offset"/> (clamped to the data), clears the selection and
	/// scrolls the target byte into view.
	/// </summary>
	public void GoToOffset(long offset)
	{
		long clamped = ClampOffset(offset);
		UpdateSelectionState(clamped, clamped, false, ensureVisible: true, center: true);
	}

	/// <summary>Moves the caret, optionally extending the current selection.</summary>
	public void SetCaretOffset(long offset, bool extendSelection = false)
	{
		long target = ClampOffset(offset);
		if (extendSelection && DataLength > 0) {
			long anchor = _hasSelection ? _selectionAnchor : _selectionFocus;
			UpdateSelectionState(anchor, target, anchor != target, ensureVisible: true, center: false);
		}
		else {
			UpdateSelectionState(target, target, false, ensureVisible: true, center: false);
		}
	}

	/// <summary>
	/// Selects <paramref name="length"/> bytes starting at <paramref name="startOffset"/> (inclusive).
	/// A non-positive length clears the selection.
	/// </summary>
	public void SelectRange(long startOffset, long length)
	{
		long dataLength = DataLength;
		if (length <= 0 || dataLength <= 0) {
			ClearSelection();
			return;
		}
		long start = ClampOffset(startOffset);
		if (startOffset < 0)
			start = 0;
		long maxLength = dataLength - start;
		if (length > maxLength)
			length = maxLength;
		long end = start + length - 1;
		UpdateSelectionState(start, end, true, ensureVisible: true, center: false);
	}

	/// <summary>Selects every visible byte (the whole document when no filter is active).</summary>
	public void SelectAll()
	{
		long length = VisibleLength;
		if (length <= 0) {
			ClearSelection();
			return;
		}
		long start = IsFiltered ? FilterStartOffset : 0;
		UpdateSelectionState(start, start + length - 1, true, ensureVisible: false, center: false);
	}

	/// <summary>Shows only the currently selected bytes (baseline Ctrl+D).</summary>
	public bool ShowOnlySelectedBytes()
	{
		if (!HasSelection || DataLength <= 0)
		{
			SetCommandStatus(Localization.T("Select bytes to show."));
			return false;
		}
		GetSelectionRange(out long start, out long end);
		SetVisibleRange(start, end);
		SetCommandStatus(string.Format(Localization.T("Showing bytes 0x{0:X}..0x{1:X}"), start, end - 1));
		return true;
	}

	/// <summary>Shows every byte of the document again (baseline Ctrl+Shift+D).</summary>
	public bool ShowAllBytes()
	{
		if (!_filtered && _filterStart == 0 && _filterEnd < 0)
			return false;
		_filtered = false;
		_filterStart = 0;
		_filterEnd = -1;
		_filterEnd = DataLength;
		OnFilterChanged(DataLength > 0 ? FilterStartOffset : 0);
		SetCommandStatus(string.Format(Localization.T("Showing all {0:N0} bytes"), DataLength));
		return true;
	}

	/// <summary>Filters the view to the physical range [start, endExclusive).</summary>
	public void SetVisibleRange(long start, long endExclusive)
	{
		long length = DataLength;
		if (length <= 0)
		{
			_filtered = false;
			_filterStart = 0;
			_filterEnd = 0;
			return;
		}
		start = Math.Clamp(start, 0, length - 1);
		endExclusive = Math.Clamp(endExclusive, start + 1, length);
		if (start == 0 && endExclusive == length)
		{
			_filtered = false;
			_filterStart = 0;
			_filterEnd = length;
			OnFilterChanged(0);
			return;
		}
		_filtered = true;
		_filterStart = start;
		_filterEnd = endExclusive;
		OnFilterChanged(start);
	}

	private void OnFilterChanged(long newVisibleStart)
	{
		_selectionAnchor = ClampOffset(_selectionAnchor);
		_selectionFocus = ClampOffset(_selectionFocus);
		SetCurrentValue(IsFilteredProperty, _filtered);
		RecomputeGeometry();
		ClearTextCaches();
		RefreshSearchMatches();
		if (_scrollViewer is not null)
			_scrollViewer.Offset = default;
		_pendingScrollOffset = -1;
		_surface?.InvalidateMeasure();
		_surface?.InvalidateVisual();
		EnsureOffsetVisible(_selectionFocus, center: false);
		SelectionChanged?.Invoke(this, EventArgs.Empty);
	}

	private void ApplyFilter(bool _) => OnFilterChanged(IsFiltered ? FilterStartOffset : 0);

	/// <summary>Selects the outer file span (baseline Ctrl+E, Ctrl+F).</summary>
	public bool SelectFile()
	{
		if (DataLength <= 0)
			return false;
		if (IsFiltered)
			ShowAllBytes();
		UpdateSelectionState(0, DataLength - 1, true, ensureVisible: true, center: false);
		SetCommandStatus(string.Format(Localization.T("Selected file ({0:N0} bytes)"), DataLength));
		return true;
	}

	/// <summary>Selects the innermost nested file (resource) containing the caret (baseline Ctrl+E, Ctrl+N).</summary>
	public bool SelectNestedFile()
	{
		if (DataLength <= 0)
			return false;
		if (StructureMap is { } map && map.TryGetContainingNestedFile(CaretOffset, out long start, out long end))
		{
			SelectRangeIncludingFilter(start, end);
			SetCommandStatus(string.Format(Localization.T("Selected nested file 0x{0:X}..0x{1:X}"), start, end - 1));
			return true;
		}
		SetCommandStatus(Localization.T("No nested file at the caret."));
		return false;
	}

	/// <summary>Selects the structure/field at the caret (baseline Ctrl+E, Ctrl+S).</summary>
	public bool SelectStructure()
	{
		if (DataLength <= 0)
			return false;
		long caret = CaretOffset;
		if (StructureMap is { } map)
		{
			if (map.TryGetMetadataFieldSpan(caret, out long fStart, out long fLength) && fLength > 0)
			{
				SelectRangeIncludingFilter(fStart, fStart + fLength);
				SetCommandStatus(string.Format(Localization.T("Selected field 0x{0:X}..0x{1:X}"), fStart, fStart + fLength - 1));
				return true;
			}
			var range = map.Find(caret);
			if (range is not null)
			{
				SelectRangeIncludingFilter(range.Start, range.End);
				SetCommandStatus(string.Format(Localization.T("Selected {0}"), range.Description));
				return true;
			}
		}
		SelectRangeIncludingFilter(caret, caret + 1);
		return true;
	}

	private void SelectRangeIncludingFilter(long start, long endExclusive)
	{
		if (IsFiltered && (start < FilterStartOffset || endExclusive > FilterEndOffset))
			ShowAllBytes();
		SelectRange(start, Math.Max(1, endExclusive - start));
	}

	/// <summary>Follows the field value reference at the caret (baseline Ctrl+F12).</summary>
	public bool FollowFieldValueReference()
	{
		if (DataLength <= 0)
			return false;
		var bytes = _document?.Bytes ?? Array.Empty<byte>();
		if (StructureMap is { } map && map.TryResolveReference(bytes, CaretOffset, out var reference))
		{
			if (reference.TargetOffset >= 0 && reference.TargetOffset < DataLength)
			{
				if (IsFiltered && (reference.TargetOffset < FilterStartOffset || reference.TargetOffset >= FilterEndOffset))
					ShowAllBytes();
				GoToOffset(reference.TargetOffset);
				SetCommandStatus(string.Format(Localization.T("Followed reference to 0x{0:X} ({1})"), reference.TargetOffset, reference.Description));
				return true;
			}
		}
		if (StructureReferenceResolver?.Invoke(CaretOffset) is { } resolved && resolved >= 0 && resolved < DataLength)
		{
			GoToOffset(resolved);
			SetCommandStatus(string.Format(Localization.T("Followed reference to 0x{0:X}"), resolved));
			return true;
		}
		SetCommandStatus(Localization.T("No field value reference at the caret."));
		return false;
	}

	/// <summary>Navigates to the code or structure under the caret (baseline F12).</summary>
	public bool GoToCodeOrStructure()
	{
		if (DataLength <= 0)
			return false;
		var bytes = _document?.Bytes ?? Array.Empty<byte>();
		long caret = CaretOffset;
		if (StructureMap is { } map)
		{
			if (map.TryResolveReference(bytes, caret, out var reference))
			{
				if (reference.Token is { } token && StructureNavigationHandler is not null)
				{
					var tokenRange = new HexStructureRange(caret, 1, reference.Description, Token: token);
					if (StructureNavigationHandler(caret) || NavigateToken(token, reference.Description))
						return true;
				}
				if (!string.IsNullOrEmpty(reference.ResourceName) && StructureNavigationHandler is not null)
				{
					if (StructureNavigationHandler(caret))
						return true;
				}
				if (reference.TargetOffset >= 0 && reference.TargetOffset < DataLength)
				{
					if (IsFiltered && (reference.TargetOffset < FilterStartOffset || reference.TargetOffset >= FilterEndOffset))
						ShowAllBytes();
					GoToOffset(reference.TargetOffset);
					SetCommandStatus(string.Format(Localization.T("Navigated to 0x{0:X} ({1})"), reference.TargetOffset, reference.Description));
					return true;
				}
			}
			var range = map.Find(caret);
			if (range is not null)
			{
				if (range.HasNavigationTarget && StructureNavigationHandler is not null && StructureNavigationHandler(caret))
					return true;
				if (range.ReferenceOffset is { } refOffset && refOffset >= 0 && refOffset < DataLength)
				{
					GoToOffset(refOffset);
					SetCommandStatus(string.Format(Localization.T("Navigated to 0x{0:X} ({1})"), refOffset, range.Description));
					return true;
				}
			}
		}
		if (StructureNavigationHandler is not null && StructureNavigationHandler(caret))
			return true;
		SetCommandStatus(Localization.T("No code or structure at the caret."));
		return false;
	}

	private bool NavigateToken(uint token, string description)
	{
		if (StructureMap is { } map && map.TryTokenRowOffset(token, out long rowOffset))
		{
			if (IsFiltered && (rowOffset < FilterStartOffset || rowOffset >= FilterEndOffset))
				ShowAllBytes();
			GoToOffset(rowOffset);
			SetCommandStatus(string.Format(Localization.T("Navigated to metadata token 0x{0:X8} ({1})"), token, description));
			return true;
		}
		return false;
	}

	private void SetCommandStatus(string message)
	{
		_lastStatus = message;
		CommandStatusChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Clears the selection while keeping the caret at the focus byte.</summary>
	public void ClearSelection()
	{
		UpdateSelectionState(_selectionFocus, _selectionFocus, false, ensureVisible: false, center: false);
	}

	/// <summary>Restores a saved anchor/focus selection state (used by incremental search cancel).</summary>
	public void RestoreSelectionState(long anchor, long focus, bool hasSelection, bool ensureVisible = true)
	{
		UpdateSelectionState(anchor, focus, hasSelection, ensureVisible, center: false);
	}

	/// <summary>
	/// Highlights and selects the next/previous match of <paramref name="pattern"/> starting at
	/// <paramref name="startOffset"/> (used by incremental search to search from its origin).
	/// </summary>
	public long FindFrom(byte[] pattern, long startOffset, bool forward = true, bool wrap = true)
	{
		SetSearchPattern(pattern);
		return FindFrom(startOffset, forward, wrap);
	}

	/// <summary>Finds and selects the next/previous match of the active search matcher from an absolute offset.</summary>
	public long FindFrom(long startOffset, bool forward = true, bool wrap = true)
	{
		if (_searchMatcher is null || _searchMatches.Count == 0)
			return -1;
		int chosen = -1;
		long clampedStart = ClampOffset(startOffset);
		if (forward)
		{
			for (int i = 0; i < _searchMatches.Count; i++)
			{
				if (_searchMatches[i].Start >= clampedStart)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0 && wrap)
				chosen = 0;
		}
		else
		{
			for (int i = _searchMatches.Count - 1; i >= 0; i--)
			{
				if (_searchMatches[i].Start <= clampedStart)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0 && wrap)
				chosen = _searchMatches.Count - 1;
		}
		if (chosen < 0)
			return -1;
		_activeSearchMatch = chosen;
		var match = _searchMatches[chosen];
		SelectRange(match.Start, match.Length);
		_surface?.InvalidateVisual();
		return match.Start;
	}

	private void GetSelectionRange(out long start, out long endExclusive)
	{
		if (!HasSelection) {
			start = 0;
			endExclusive = 0;
			return;
		}
		start = Math.Min(_selectionAnchor, _selectionFocus);
		endExclusive = Math.Max(_selectionAnchor, _selectionFocus) + 1;
	}

	// ---------------------------------------------------------------------
	// Copy APIs
	// ---------------------------------------------------------------------

	/// <summary>Returns the selected bytes as space-separated hex pairs, respecting <see cref="LowerCaseHex"/>.</summary>
	public string GetSelectedHexBytes()
	{
		if (!HasSelection)
			return string.Empty;
		GetSelectionRange(out long start, out long end);
		var sb = new StringBuilder();
		byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
		try {
			long position = start;
			bool first = true;
			while (position < end) {
				int count = (int)Math.Min(buffer.Length, end - position);
				ReadDocument(position, buffer.AsSpan(0, count));
				for (int i = 0; i < count; i++) {
					if (!first)
						sb.Append(' ');
					AppendHexByte(sb, buffer[i]);
					first = false;
				}
				position += count;
			}
		}
		finally {
			ArrayPool<byte>.Shared.Return(buffer);
		}
		return sb.ToString();
	}

	/// <summary>Returns the selected bytes as printable ASCII; non-printable bytes become <c>.</c>.</summary>
	public string GetSelectedAscii()
	{
		if (!HasSelection)
			return string.Empty;
		GetSelectionRange(out long start, out long end);
		var sb = new StringBuilder((int)Math.Min(int.MaxValue - 16, Math.Max(0, end - start)));
		byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
		try {
			long position = start;
			while (position < end) {
				int count = (int)Math.Min(buffer.Length, end - position);
				ReadDocument(position, buffer.AsSpan(0, count));
				for (int i = 0; i < count; i++)
					sb.Append(AsciiChar(buffer[i]));
				position += count;
			}
		}
		finally {
			ArrayPool<byte>.Shared.Return(buffer);
		}
		return sb.ToString();
	}

	/// <summary>Returns the selected bytes as text decoded with the selected encoding.</summary>
	public string GetSelectedDecodedText()
	{
		if (!HasSelection)
			return string.Empty;
		var bytes = GetSelectedBytes();
		try { return _encoding.GetString(bytes); }
		catch { return Encoding.UTF8.GetString(bytes); }
	}

	/// <summary>Returns the selected bytes as comma-separated C-style literals, e.g. <c>0x48, 0x65</c>.</summary>
	public string GetSelectedCStyleBytes()
	{
		if (!HasSelection)
			return string.Empty;
		GetSelectionRange(out long start, out long end);
		var sb = new StringBuilder();
		byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
		try {
			long position = start;
			bool first = true;
			while (position < end) {
				int count = (int)Math.Min(buffer.Length, end - position);
				ReadDocument(position, buffer.AsSpan(0, count));
				for (int i = 0; i < count; i++) {
					if (!first)
						sb.Append(", ");
					sb.Append("0x");
					AppendHexByte(sb, buffer[i]);
					first = false;
				}
				position += count;
			}
		}
		finally {
			ArrayPool<byte>.Shared.Return(buffer);
		}
		return sb.ToString();
	}

	/// <summary>Returns the selected bytes as a C# byte array expression.</summary>
	public string GetSelectedCSharpByteArray()
	{
		if (!HasSelection)
			return string.Empty;
		string body = GetSelectedCStyleBytes();
		return "new byte[] { " + body + " }";
	}

	/// <summary>Returns the selected bytes in the requested copy format (empty string without a selection).</summary>
	public string GetSelectedText(HexCopyFormat format) => format switch
	{
		HexCopyFormat.Ascii => GetSelectedAscii(),
		HexCopyFormat.CStyleBytes => GetSelectedCStyleBytes(),
		HexCopyFormat.CSharpByteArray => GetSelectedCSharpByteArray(),
		HexCopyFormat.VbByteArray => GetSelectedVbByteArray(),
		HexCopyFormat.Offset => GetSelectedOffsetString(),
		HexCopyFormat.Rva => GetSelectedRvaString(),
		HexCopyFormat.FileOffset => GetSelectedFileOffsetString(),
		HexCopyFormat.AbsoluteFileOffset => GetSelectedAbsoluteFileOffsetString(),
		HexCopyFormat.Value => GetSelectedValueString(),
		HexCopyFormat.Utf8String => GetSelectedUtf8String(),
		HexCopyFormat.UnicodeString => GetSelectedUnicodeString(),
		HexCopyFormat.CopySpecial => GetSelectedCopySpecial(),
		HexCopyFormat.UInt16 => GetSelectedIntegerString(2, false),
		HexCopyFormat.UInt16BigEndian => GetSelectedIntegerString(2, true),
		HexCopyFormat.UInt32 => GetSelectedIntegerString(4, false),
		HexCopyFormat.UInt32BigEndian => GetSelectedIntegerString(4, true),
		HexCopyFormat.UInt64 => GetSelectedIntegerString(8, false),
		HexCopyFormat.UInt64BigEndian => GetSelectedIntegerString(8, true),
		HexCopyFormat.Text => GetSelectedAscii(),
		_ => GetSelectedHexBytes(),
	};

	/// <summary>Text that Ctrl+C copies (selected hex bytes, or empty when there is no selection).</summary>
	public string GetCopyText() => GetSelectedHexBytes();

	// ---------------------------------------------------------------------
	// Editing / search / paste / fill / copy helpers
	// ---------------------------------------------------------------------

	/// <summary>Reads the currently selected bytes (empty without selection).</summary>
	public byte[] GetSelectedBytes()
	{
		if (!HasSelection)
			return Array.Empty<byte>();
		GetSelectionRange(out long start, out long end);
		long length = end - start;
		if (length <= 0 || length > int.MaxValue)
			return Array.Empty<byte>();
		var data = new byte[(int)length];
		ReadDocument(start, data);
		return data;
	}

	public string GetSelectedOffsetString()
	{
		long offset = HasSelection ? SelectionStartOffset : CaretOffset;
		int digits = _offsetDigits > 0 ? _offsetDigits : HexOffsetFormatting.AutoOffsetDigits(ComputeMaxLogicalOffset(), OffsetBitSize);
		return HexOffsetFormatting.FormatCopy(ToLogicalOffset(offset), digits, OffsetFormat, OffsetLowerCaseHex);
	}

	/// <summary>Returns the selected start offset formatted as an absolute hex value (baseline Copy Absolute Offset).</summary>
	public string GetSelectedAbsoluteFileOffsetString()
	{
		long offset = HasSelection ? SelectionStartOffset : CaretOffset;
		return "0x" + offset.ToString("X", CultureInfo.InvariantCulture);
	}

	/// <summary>Returns the selected start offset relative to its containing nested file (or absolute when none).</summary>
	public string GetSelectedFileOffsetString()
	{
		long offset = HasSelection ? SelectionStartOffset : CaretOffset;
		long value = offset;
		if (StructureMap is { } map && map.TryGetContainingNestedFile(offset, out long start, out _))
			value = offset - start;
		return "0x" + value.ToString("X", CultureInfo.InvariantCulture);
	}

	public long GetSelectedRva()
	{
		long offset = HasSelection ? SelectionStartOffset : CaretOffset;
		try
		{
			return HexAddressing.FileOffsetToRva(_document?.Bytes ?? Array.Empty<byte>(), offset);
		}
		catch
		{
			return offset;
		}
	}

	public string GetSelectedRvaString()
	{
		long rva = GetSelectedRva();
		return "0x" + rva.ToString("X", CultureInfo.InvariantCulture);
	}

	/// <summary>Returns bytes at the caret interpreted as a little/big-endian unsigned integer as 0x-hex.</summary>
	public string GetSelectedIntegerString(int byteCount, bool bigEndian)
	{
		long offset = CaretOffset;
		var data = new byte[byteCount];
		for (int i = 0; i < byteCount; i++)
		{
			long pos = offset + i;
			if (pos >= 0 && pos < DataLength)
				data[i] = _document!.ReadByte(pos);
		}
		ulong value = 0;
		if (bigEndian)
		{
			for (int i = 0; i < byteCount; i++)
				value = (value << 8) | data[i];
		}
		else
		{
			for (int i = byteCount - 1; i >= 0; i--)
				value = (value << 8) | data[i];
		}
		return "0x" + value.ToString("X", CultureInfo.InvariantCulture);
	}

	public string GetSelectedValueString()
	{
		long selectionStart = HasSelection ? SelectionStartOffset : CaretOffset;
		var format = ValueFormat;
		if (format == HexValueFormat.HexByte || format == HexValueFormat.DecimalByte)
		{
			var bytes = GetSelectedBytes();
			if (bytes.Length == 0)
			{
				if (DataLength > 0)
					bytes = new[] { _document!.ReadByte(ClampOffset(CaretOffset)) };
				else
					return string.Empty;
			}
			if (bytes.Length > 8)
				bytes = bytes[..8];
			ulong value = 0;
			for (int i = bytes.Length - 1; i >= 0; i--)
				value = (value << 8) | bytes[i];
			return format == HexValueFormat.DecimalByte
				? value.ToString(CultureInfo.InvariantCulture)
				: "0x" + value.ToString(LowerCaseHex ? "x" : "X", CultureInfo.InvariantCulture);
		}
		int byteCount = format.GetByteCount();
		var cell = new byte[byteCount];
		for (int i = 0; i < byteCount; i++)
		{
			long pos = ClampValueCellStart(selectionStart) + i;
			if (pos >= 0 && pos < DataLength)
				cell[i] = _document!.ReadByte(pos);
		}
		return format.FormatValue(cell, LowerCaseHex).Trim();
	}

	private long ClampValueCellStart(long offset)
	{
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		int bpr = Math.Max(1, _layoutBytesPerRow);
		int vb = Math.Max(1, ValueByteCount);
		long rel = Math.Max(0, offset - visibleStart);
		long row = rel / bpr;
		int col = (int)(rel % bpr);
		col = col / vb * vb;
		return Math.Min(DataLength >= vb ? DataLength - vb : 0, visibleStart + row * bpr + col);
	}

	public string GetSelectedUtf8String() => Encoding.UTF8.GetString(GetSelectedBytes());

	public string GetSelectedUnicodeString() => Encoding.Unicode.GetString(GetSelectedBytes());

	public string GetSelectedVbByteArray()
	{
		var bytes = GetSelectedBytes();
		if (bytes.Length == 0)
			return string.Empty;
		var sb = new StringBuilder("New Byte() { ");
		for (int i = 0; i < bytes.Length; i++)
		{
			if (i > 0)
				sb.Append(", ");
			sb.Append(LowerCaseHex ? "&h" : "&H");
			sb.Append(bytes[i].ToString(LowerCaseHex ? "x2" : "X2", CultureInfo.InvariantCulture));
		}
		sb.Append(" }");
		return sb.ToString();
	}

	public string GetSelectedCopySpecial()
	{
		if (!HasSelection)
			return string.Empty;
		var bytes = GetSelectedBytes();
		long start = SelectionStartOffset;
		var sb = new StringBuilder();
		sb.AppendLine(Localization.T("Offset: ") + FormatAddress(ToLogicalOffset(start), LowerCaseHex));
		sb.AppendLine(Localization.T("RVA: ") + FormatAddress(GetSelectedRva(), LowerCaseHex));
		sb.AppendLine(Localization.T("File offset: ") + GetSelectedFileOffsetString());
		sb.AppendLine(Localization.T("Bytes: ") + GetSelectedHexBytes());
		sb.AppendLine(Localization.T("ASCII: ") + GetSelectedAscii());
		sb.AppendLine(Localization.T("UTF8: ") + Encoding.UTF8.GetString(bytes));
		sb.AppendLine(Localization.T("Value: ") + GetSelectedValueString());
		return sb.ToString();
	}

	/// <summary>Types one hex nibble in overwrite mode (two nibbles form one byte).</summary>
	public bool TypeHexDigit(int digit)
	{
		if (!IsEditable || digit < 0 || digit > 15 || _document is null || DataLength <= 0)
			return false;
		if (_document.IsReadOnly)
			return false;
		long offset = ClampOffset(_selectionFocus);
		if (_pendingNibble >= 0)
		{
			byte value = (byte)((_pendingNibble << 4) | digit);
			_pendingNibble = -1;
			_document.SetByte(offset, value);
			MoveToOffset(ClampOffset(offset + 1), false);
		}
		else
		{
			if (InsertMode)
			{
				if (!_document.InsertBytes(offset, new byte[] { 0 }))
					return false;
			}
			byte old = _document.ReadByte(offset);
			_document.SetByte(offset, (byte)((old & 0x0F) | (digit << 4)));
			_pendingNibble = digit;
			_surface?.InvalidateVisual();
		}
		return true;
	}

	/// <summary>Types a string of hex digits at the caret (programmatic convenience).</summary>
	public bool TypeHexString(string hex)
	{
		if (string.IsNullOrWhiteSpace(hex))
			return false;
		var digits = hex.Where(Uri.IsHexDigit).Select(c => Convert.ToInt32(c.ToString(), 16)).ToList();
		if (digits.Count % 2 != 0)
			digits.Add(0);
		var bytes = new byte[digits.Count / 2];
		for (int i = 0; i < bytes.Length; i++)
			bytes[i] = (byte)((digits[i * 2] << 4) | digits[i * 2 + 1]);
		return ApplyPastedBytes(bytes, insert: InsertMode);
	}

	/// <summary>Types one printable ASCII character into the ASCII pane.</summary>
	public bool TypeAsciiChar(char ch)
	{
		if (!IsEditable || _document is null || _document.IsReadOnly)
			return false;
		if (DataLength <= 0)
			return false;
		byte[] data;
		try { data = _encoding.GetBytes(ch.ToString()); }
		catch { data = new[] { (byte)(ch & 0xFF) }; }
		if (data.Length == 0)
			return false;
		long offset = ClampOffset(_selectionFocus);
		if (InsertMode)
		{
			if (!_document.InsertBytes(offset, data))
				return false;
			MoveToOffset(ClampOffset(offset + data.Length), false);
		}
		else
		{
			if (!_document.ReplaceBytes(offset, Math.Min(data.Length, Math.Max(0, DataLength - offset)), data))
				return false;
			MoveToOffset(ClampOffset(offset + data.Length), false);
		}
		_pendingNibble = -1;
		return true;
	}

	/// <summary>Deletes the selected range or one byte at the caret (shifting following bytes).</summary>
	public bool DeleteSelection()
	{
		if (!IsEditable || _document is null || _document.IsReadOnly)
			return false;
		if (HasSelection)
		{
			GetSelectionRange(out long start, out long end);
			if (!_document.DeleteBytes(start, end - start))
				return false;
			UpdateSelectionState(ClampOffset(start), ClampOffset(start), false, true, false);
			return true;
		}
		if (DataLength <= 0)
			return false;
		long offset = ClampOffset(_selectionFocus);
		if (!_document.DeleteBytes(offset, 1))
			return false;
		UpdateSelectionState(ClampOffset(offset), ClampOffset(offset), false, true, false);
		return true;
	}

	/// <summary>
	/// Clears (zero-fills) the selected bytes, or the current value cell/byte when there is no
	/// selection (baseline Delete / Clear Byte / Clear Selected Bytes commands).
	/// </summary>
	public bool ClearData()
	{
		if (!IsEditable || _document is null || _document.IsReadOnly || DataLength <= 0)
			return false;
		long start, length;
		if (HasSelection)
		{
			GetSelectionRange(out start, out long end);
			length = end - start;
		}
		else
		{
			// No selection: clear the whole value cell (or one byte in the ASCII column).
			if (_caretInAscii && ShowAscii)
			{
				start = ClampOffset(CaretOffset);
				length = 1;
			}
			else
			{
				int vb = Math.Max(1, ValueByteCount);
				long cellStart = ClampValueCellStart(CaretOffset);
				start = cellStart;
				length = Math.Min(vb, DataLength - cellStart);
			}
		}
		if (length <= 0)
			return false;
		var zeros = new byte[(int)Math.Min(length, int.MaxValue)];
		if (!_document.ReplaceBytes(start, length, zeros))
			return false;
		if (HasSelection)
			UpdateSelectionState(ClampOffset(start), ClampOffset(start), false, true, false);
		else
			UpdateSelectionState(ClampOffset(start + length), ClampOffset(start + length), false, true, false);
		SetCommandStatus(string.Format(Localization.T("Cleared {0} byte(s) at 0x{1:X}"), length, start));
		return true;
	}

	/// <summary>Fills the selected range with <paramref name="value"/>.</summary>
	public bool FillSelection(byte value)
	{
		if (!IsEditable || _document is null || _document.IsReadOnly || !HasSelection)
			return false;
		GetSelectionRange(out long start, out long end);
		long length = end - start;
		if (length <= 0)
			return false;
		if (!_document.Fill(start, length, value))
			return false;
		UpdateSelectionState(start, end - 1, true, true, false);
		return true;
	}

	/// <summary>Replaces the selection or inserts/replaces at the caret with pasted bytes.</summary>
	public bool ApplyPastedBytes(byte[] bytes, bool insert = false)
	{
		if (!IsEditable || _document is null || _document.IsReadOnly || bytes is null || bytes.Length == 0)
			return false;
		if (HasSelection && !insert)
		{
			GetSelectionRange(out long start, out long end);
			if (!_document.ReplaceBytes(start, end - start, bytes))
				return false;
			long caret = ClampOffset(start + bytes.Length);
			UpdateSelectionState(caret, caret, false, true, false);
			_pendingNibble = -1;
			return true;
		}
		long offset = ClampOffset(_selectionFocus);
		if (insert || InsertMode)
		{
			if (!_document.InsertBytes(offset, bytes))
				return false;
		}
		else
		{
			long tail = Math.Min(bytes.Length, Math.Max(0, DataLength - offset));
			if (!_document.ReplaceBytes(offset, tail, bytes))
				return false;
		}
		long newCaret = ClampOffset(offset + bytes.Length);
		UpdateSelectionState(newCaret, newCaret, false, true, false);
		_pendingNibble = -1;
		return true;
	}

	/// <summary>Parses <paramref name="text"/> according to <paramref name="format"/> and pastes it.</summary>
	public bool PasteText(string? text, bool insert = false, HexPasteFormat format = HexPasteFormat.Auto)
	{
		if (text is null)
			return false;
		bool allowEmpty = format is HexPasteFormat.Utf8WithLength or HexPasteFormat.UnicodeWithLength or
			HexPasteFormat.Utf8String7BitEncodedLengthPrefix or HexPasteFormat.UnicodeString7BitEncodedLengthPrefix or
			HexPasteFormat.MetadataBlob or HexPasteFormat.Blob;
		if (text.Length == 0 && !allowEmpty)
			return false;
		byte[]? bytes = format switch
		{
			HexPasteFormat.Utf8 or HexPasteFormat.Utf8String => Encoding.UTF8.GetBytes(text),
			HexPasteFormat.Unicode or HexPasteFormat.UnicodeString => Encoding.Unicode.GetBytes(text),
			HexPasteFormat.HexBytes => ParseHexBytes(text),
			HexPasteFormat.CSharpArray => ParseByteLiterals(text, "0x"),
			HexPasteFormat.VbArray => ParseByteLiterals(text, "&H"),
			HexPasteFormat.Utf8WithLength or HexPasteFormat.Utf8String7BitEncodedLengthPrefix => Prefix7BitLength(Encoding.UTF8.GetBytes(text)),
			HexPasteFormat.UnicodeWithLength or HexPasteFormat.UnicodeString7BitEncodedLengthPrefix => Prefix7BitLength(Encoding.Unicode.GetBytes(text)),
			HexPasteFormat.MetadataBlob or HexPasteFormat.Blob => ParseMetadataBlob(text),
			_ => ParseAutoPaste(text),
		};
		if (bytes is null)
			return false;
		if (bytes.Length == 0)
			return true;
		return ApplyPastedBytes(bytes, insert);
	}

	/// <summary>Prefixes <paramref name="data"/> with a 7-bit encoded length (baseline 7-bit length prefix).</summary>
	public static byte[] Prefix7BitLength(byte[] data)
	{
		uint len = (uint)data.Length;
		var prefix = new List<byte>(5);
		uint v = len;
		while (v >= 0x80)
		{
			prefix.Add((byte)(v | 0x80));
			v >>= 7;
		}
		prefix.Add((byte)v);
		var result = new byte[prefix.Count + data.Length];
		prefix.CopyTo(result, 0);
		data.CopyTo(result, prefix.Count);
		return result;
	}

	/// <summary>Prefixes <paramref name="data"/> with an ECMA-335 compressed unsigned length.</summary>
	public static byte[] PrefixCompressedUInt32(byte[] data)
	{
		uint len = (uint)data.Length;
		byte[] prefix;
		if (len <= 0x7F)
			prefix = new[] { (byte)len };
		else if (len <= 0x3FFF)
			prefix = new[] { (byte)((len >> 8) | 0x80), (byte)len };
		else if (len <= 0x1FFFFFFF)
			prefix = new[] { (byte)((len >> 24) | 0xC0), (byte)(len >> 16), (byte)(len >> 8), (byte)len };
		else
			throw new InvalidOperationException(Localization.T("Data is too large for a metadata blob."));
		var result = new byte[prefix.Length + data.Length];
		prefix.CopyTo(result, 0);
		data.CopyTo(result, prefix.Length);
		return result;
	}

	/// <summary>Parses a metadata #Blob style payload (compressed length prefix + bytes) or hex bytes.</summary>
	public static byte[] ParseMetadataBlob(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return Array.Empty<byte>();
		var bytes = ParseAutoPaste(text) ?? Array.Empty<byte>();
		if (bytes.Length == 0)
			return bytes;
		// If the clipboard already contains a compressed-length blob, keep it as-is when the
		// declared length matches; otherwise wrap the bytes with an ECMA-335 compressed length.
		if (TryReadCompressedLength(bytes, 0, out int declared, out int headerLength) &&
			declared == bytes.Length - headerLength)
			return bytes;
		return PrefixCompressedUInt32(bytes);
	}

	private static bool TryReadCompressedLength(byte[] bytes, int offset, out int length, out int headerLength)
	{
		length = 0;
		headerLength = 0;
		if (offset >= bytes.Length)
			return false;
		byte b0 = bytes[offset];
		if ((b0 & 0x80) == 0)
		{
			length = b0;
			headerLength = 1;
			return true;
		}
		if (offset + 1 < bytes.Length && (b0 & 0xC0) == 0x80)
		{
			length = ((b0 & 0x3F) << 8) | bytes[offset + 1];
			headerLength = 2;
			return true;
		}
		if (offset + 3 < bytes.Length && (b0 & 0xE0) == 0xC0)
		{
			length = ((b0 & 0x1F) << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
			headerLength = 4;
			return true;
		}
		return false;
	}

	public async Task<bool> PasteFromClipboardAsync(bool insert = false, HexPasteFormat format = HexPasteFormat.Auto)
	{
		var text = await ReadClipboardTextAsync().ConfigureAwait(true);
		if (text is null)
			return false;
		if (text.Length == 0)
		{
			bool allowEmpty = format is HexPasteFormat.Utf8WithLength or HexPasteFormat.UnicodeWithLength or
				HexPasteFormat.Utf8String7BitEncodedLengthPrefix or HexPasteFormat.UnicodeString7BitEncodedLengthPrefix or
				HexPasteFormat.MetadataBlob or HexPasteFormat.Blob;
			if (!allowEmpty)
				return false;
		}
		bool result = PasteText(text, insert, format);
		SetCommandStatus(result ? string.Format(Localization.T("Pasted ({0})"), format) : string.Format(Localization.T("Paste ({0}) failed"), format));
		return result;
	}

	/// <summary>Performs a special paste from the clipboard (Ctrl+8/Ctrl+U/Ctrl+K chords/Ctrl+B).</summary>
	public Task<bool> PasteSpecialFromClipboardAsync(HexPasteFormat format) =>
		PasteFromClipboardAsync(InsertMode, format);

	private async Task<string?> ReadClipboardTextAsync()
	{
		if (ClipboardReader is { } reader)
		{
			try { return await reader().ConfigureAwait(true); }
			catch { return null; }
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is null)
			return null;
		try
		{
			return await clipboard.TryGetTextAsync().ConfigureAwait(true);
		}
		catch
		{
			return null;
		}
	}

	private static byte[]? ParseAutoPaste(string text)
	{
		var trimmed = text.Trim();
		if (trimmed.Contains("new byte[]", StringComparison.OrdinalIgnoreCase) ||
			trimmed.Contains("New Byte()", StringComparison.OrdinalIgnoreCase))
		{
			if (trimmed.Contains("&H", StringComparison.OrdinalIgnoreCase))
				return ParseByteLiterals(trimmed, "&H");
			if (trimmed.Contains("0x", StringComparison.OrdinalIgnoreCase))
				return ParseByteLiterals(trimmed, "0x");
		}
		var hex = ParseHexBytes(trimmed);
		if (hex is { Length: > 0 } && LooksLikeHexBytes(trimmed))
			return hex;
		return Encoding.UTF8.GetBytes(text);
	}

	private static bool LooksLikeHexBytes(string text)
	{
		foreach (var ch in text)
		{
			if (!char.IsWhiteSpace(ch) && ch is not (',' or ';' or '-' or ':' or 'x' or 'X') && !Uri.IsHexDigit(ch))
				return false;
		}
		return text.Any(Uri.IsHexDigit);
	}

	private static byte[]? ParseHexBytes(string text)
	{
		var digits = new StringBuilder();
		for (int i = 0; i < text.Length; i++)
		{
			char ch = text[i];
			if (ch == '0' && i + 1 < text.Length && (text[i + 1] == 'x' || text[i + 1] == 'X'))
			{
				i++;
				continue;
			}
			if (Uri.IsHexDigit(ch))
				digits.Append(ch);
		}
		if (digits.Length == 0)
			return Array.Empty<byte>();
		if (digits.Length % 2 != 0)
			digits.Insert(0, '0');
		var result = new byte[digits.Length / 2];
		for (int i = 0; i < result.Length; i++)
			result[i] = Convert.ToByte(digits.ToString(i * 2, 2), 16);
		return result;
	}

	private static byte[]? ParseByteLiterals(string text, string prefix)
	{
		var result = new List<byte>();
		int index = 0;
		while (true)
		{
			int start = text.IndexOf(prefix, index, StringComparison.OrdinalIgnoreCase);
			if (start < 0)
				break;
			start += prefix.Length;
			int end = start;
			while (end < text.Length && Uri.IsHexDigit(text[end]) && end - start < 2)
				end++;
			if (end > start)
				result.Add(Convert.ToByte(text[start..end], 16));
			index = Math.Max(end, start + 1);
		}
		return result.ToArray();
	}

	public bool UndoEdit()
	{
		if (_document is null || !_document.CanUndo)
			return false;
		_pendingNibble = -1;
		return _document.Undo();
	}

	public bool RedoEdit()
	{
		if (_document is null || !_document.CanRedo)
			return false;
		_pendingNibble = -1;
		return _document.Redo();
	}

	// ---------------------------------------------------------------------
	// Search / Replace (baseline data kinds, masks, encodings and endianness)
	// ---------------------------------------------------------------------

	/// <summary>Legacy exact byte pattern search (Bytes data kind).</summary>
	public void SetSearchPattern(byte[]? pattern)
	{
		LastSearchError = null;
		if (pattern is not { Length: > 0 })
		{
			_searchMatcher = null;
			_searchMatches.Clear();
			_activeSearchMatch = -1;
			_surface?.InvalidateVisual();
			return;
		}
		var mask = new byte[pattern.Length];
		Array.Fill(mask, (byte)0xFF);
		_searchMatcher = HexSearchMatcher.CreateMasked(HexDataKind.Bytes, (byte[])pattern.Clone(), mask, matchCase: false, bigEndian: false);
		RefreshSearchMatches();
		_surface?.InvalidateVisual();
	}

	/// <summary>
	/// Configures the active search from the baseline hex search data kinds (Hex mask pattern,
	/// UTF-8/UTF-16 strings with optional case folding/endianness, or numeric values).
	/// </summary>
	public bool TrySetSearch(HexDataKind dataKind, string? searchString, bool matchCase, bool bigEndian, out string? error)
	{
		if (!HexSearchDataParser.TryParseSearchString(searchString, dataKind, matchCase, bigEndian, out var matcher, out error))
		{
			LastSearchError = error;
			_searchMatcher = null;
			_searchMatches.Clear();
			_activeSearchMatch = -1;
			_surface?.InvalidateVisual();
			return false;
		}
		_searchMatcher = matcher;
		LastSearchError = null;
		RefreshSearchMatches();
		_surface?.InvalidateVisual();
		return true;
	}

	/// <summary>Configures and executes Find Next/Previous with the given baseline search options.</summary>
	public long FindNext(HexDataKind dataKind, string? searchString, bool matchCase, bool bigEndian, bool forward = true, bool wrap = true)
	{
		if (!TrySetSearch(dataKind, searchString, matchCase, bigEndian, out _))
			return -1;
		return FindNext(forward, wrap);
	}

	/// <summary>Finds all occurrences in the visible range with the given baseline search options.</summary>
	public IReadOnlyList<long> SearchAll(HexDataKind dataKind, string? searchString, bool matchCase, bool bigEndian)
	{
		if (!TrySetSearch(dataKind, searchString, matchCase, bigEndian, out _))
			return Array.Empty<long>();
		return SearchMatchOffsets;
	}

	private void RefreshSearchMatches()
	{
		_searchMatches.Clear();
		_activeSearchMatch = -1;
		if (_searchMatcher is null || _document is null || DataLength <= 0)
			return;
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		long visibleEnd = IsFiltered ? FilterEndOffset : DataLength;
		if (visibleEnd <= visibleStart)
			return;
		// Search only within the currently visible byte range (baseline buffer span).
		foreach (long offset in _searchMatcher.FindAll(_document, visibleStart, visibleEnd, noOverlaps: false, maxMatches: 10000))
			_searchMatches.Add((offset, _searchMatcher.ByteCount));
	}

	/// <summary>Finds all occurrences of <paramref name="pattern"/> and highlights them.</summary>
	public IReadOnlyList<long> SearchAll(byte[] pattern)
	{
		SetSearchPattern(pattern);
		return SearchMatchOffsets;
	}

	/// <summary>Finds and selects the next/previous occurrence of the pattern.</summary>
	public long FindNext(byte[] pattern, bool forward = true, bool wrap = true)
	{
		SetSearchPattern(pattern);
		return FindNext(forward, wrap);
	}

	/// <summary>Finds and selects the next/previous occurrence of the active search pattern.</summary>
	public long FindNext(bool forward = true, bool wrap = true)
	{
		if (_searchMatcher is null || _document is null || DataLength <= 0)
			return -1;
		if (_searchMatches.Count == 0)
			RefreshSearchMatches();
		if (_searchMatches.Count == 0)
			return -1;
		long reference = HasSelection ? SelectionStartOffset : CaretOffset;
		int chosen = -1;
		if (forward)
		{
			long min = HasSelection ? reference + 1 : reference;
			for (int i = 0; i < _searchMatches.Count; i++)
			{
				if (_searchMatches[i].Start >= min)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0 && wrap)
				chosen = 0;
		}
		else
		{
			long max = HasSelection ? reference - 1 : reference;
			for (int i = _searchMatches.Count - 1; i >= 0; i--)
			{
				if (_searchMatches[i].Start <= max)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0 && wrap)
				chosen = _searchMatches.Count - 1;
		}
		if (chosen < 0)
			return -1;
		_activeSearchMatch = chosen;
		var match = _searchMatches[chosen];
		SelectRange(match.Start, match.Length);
		_surface?.InvalidateVisual();
		return match.Start;
	}

	/// <summary>
	/// Baseline Find Next/Previous Selected (Ctrl+F3/Ctrl+Shift+F3): derives the search text from
	/// the current selection (hex for Bytes or decoded text for string kinds) and finds the next match.
	/// </summary>
	public long FindNextSelected(bool forward = true)
	{
		if (_document is null || !HasSelection || SelectionLength <= 0)
			return -1;
		int maxBytes = 1024;
		int count = (int)Math.Min(SelectionLength, maxBytes);
		byte[] selected = ArrayPool<byte>.Shared.Rent(count);
		try
		{
			_document.Read(SelectionStartOffset, selected.AsSpan(0, count));
			var kind = _searchMatcher?.DataKind ?? HexDataKind.Bytes;
			bool bigEndian = _searchMatcher?.BigEndian ?? false;
			string search = HexSearchDataParser.FormatSelectionForSearch(kind, selected.AsSpan(0, count), bigEndian);
			if (string.IsNullOrEmpty(search) || search.IndexOf((char)13) >= 0 || search.IndexOf((char)10) >= 0)
				return -1;
			if (!HexSearchDataParser.TryParseSearchString(search, kind, matchCase: true, bigEndian, out var matcher, out var error))
			{
				LastSearchError = error;
				return -1;
			}
			_searchMatcher = matcher;
			LastSearchError = null;
			RefreshSearchMatches();
			_surface?.InvalidateVisual();
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(selected);
		}
		if (_searchMatches.Count == 0)
			return -1;
		long start = forward
			? (SelectionStartOffset + 1 <= DataLength - 1 ? SelectionStartOffset + 1 : 0)
			: (SelectionStartOffset > 0 ? SelectionStartOffset - 1 : Math.Max(0, DataLength - 1));
		int chosen = -1;
		if (forward)
		{
			for (int i = 0; i < _searchMatches.Count; i++)
			{
				if (_searchMatches[i].Start >= start)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0)
				chosen = 0;
		}
		else
		{
			for (int i = _searchMatches.Count - 1; i >= 0; i--)
			{
				if (_searchMatches[i].Start <= start)
				{
					chosen = i;
					break;
				}
			}
			if (chosen < 0)
				chosen = _searchMatches.Count - 1;
		}
		_activeSearchMatch = chosen;
		var match = _searchMatches[chosen];
		SelectRange(match.Start, match.Length);
		_surface?.InvalidateVisual();
		return match.Start;
	}

	/// <summary>
	/// Baseline Replace Next: if the current selection is a match it is replaced in place and the
	/// next match is selected; otherwise the next match is selected for replacement.
	/// </summary>
	public long ReplaceNext(HexDataKind dataKind, string? searchString, string? replaceString, bool matchCase, bool bigEndian, out bool replaced, out string? error)
	{
		replaced = false;
		if (_document is null || _document.IsReadOnly)
		{
			error = Localization.T("The hex document is read-only.");
			LastSearchError = error;
			return -1;
		}
		if (!HexSearchDataParser.TryParseSearchString(searchString, dataKind, matchCase, bigEndian, out var matcher, out error) || matcher is null)
		{
			LastSearchError = error;
			return -1;
		}
		if (!HexSearchDataParser.TryParseReplaceData(replaceString, dataKind, bigEndian, out var replaceData, out error) || replaceData is null)
		{
			LastSearchError = error;
			return -1;
		}
		_searchMatcher = matcher;
		LastSearchError = null;
		RefreshSearchMatches();

		bool selectionMatches = HasSelection && SelectionLength == matcher.ByteCount &&
			matcher.MatchesAt(_document, SelectionStartOffset);
		long currentOffset = -1;
		if (selectionMatches)
		{
			currentOffset = SelectionStartOffset;
			var adapted = HexSearchDataParser.AdaptReplaceData(replaceData, matcher.ByteCount);
			if (_document.ReplaceBytes(currentOffset, matcher.ByteCount, adapted))
			{
				replaced = true;
				RefreshSearchMatches();
			}
			ClearSelection();
			long nextCaret = currentOffset + matcher.ByteCount - 1;
			GoToOffset(Math.Clamp(nextCaret, 0, Math.Max(0, DataLength - 1)));
			long next = FindFrom(Math.Clamp(nextCaret, 0, Math.Max(0, DataLength - 1)), forward: true, wrap: true);
			if (next < 0)
			{
				ClearSelection();
				_surface?.InvalidateVisual();
			}
			return currentOffset;
		}

		long reference = HasSelection ? SelectionStartOffset : CaretOffset;
		long found = FindFrom(reference, forward: true, wrap: true);
		if (found < 0 && reference > 0)
			found = FindFrom(0, forward: true, wrap: true);
		_surface?.InvalidateVisual();
		return found;
	}

	/// <summary>
	/// Baseline Replace All: replaces non-overlapping matches in the visible range, keeping each
	/// match's byte length (replace data is padded with zero or truncated like baseline).
	/// </summary>
	public int ReplaceAll(HexDataKind dataKind, string? searchString, string? replaceString, bool matchCase, bool bigEndian, out string? error)
	{
		if (_document is null || _document.IsReadOnly)
		{
			error = Localization.T("The hex document is read-only.");
			LastSearchError = error;
			return 0;
		}
		if (!HexSearchDataParser.TryParseSearchString(searchString, dataKind, matchCase, bigEndian, out var matcher, out error) || matcher is null)
		{
			LastSearchError = error;
			return 0;
		}
		if (!HexSearchDataParser.TryParseReplaceData(replaceString, dataKind, bigEndian, out var replaceData, out error) || replaceData is null)
		{
			LastSearchError = error;
			return 0;
		}
		_searchMatcher = matcher;
		LastSearchError = null;
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		long visibleEnd = IsFiltered ? FilterEndOffset : DataLength;
		var matches = matcher.FindAll(_document, visibleStart, visibleEnd, noOverlaps: true, maxMatches: int.MaxValue);
		int replaced = 0;
		if (matches.Count > 0)
		{
			var adapted = HexSearchDataParser.AdaptReplaceData(replaceData, matcher.ByteCount);
			foreach (long offset in matches)
			{
				if (_document.ReplaceBytes(offset, matcher.ByteCount, adapted))
					replaced++;
			}
			ClearSelection();
			GoToOffset(Math.Clamp(matches[0], 0, Math.Max(0, DataLength - 1)));
		}
		RefreshSearchMatches();
		_surface?.InvalidateVisual();
		return replaced;
	}

	public void ClearSearch()
	{
		_searchMatcher = null;
		LastSearchError = null;
		_searchMatches.Clear();
		_activeSearchMatch = -1;
		_surface?.InvalidateVisual();
	}

	private void UpdateHover(long offset)
	{
		if (_hoverOffset != offset)
		{
			_hoverOffset = offset;
			_cachedHoverOffset = -2;
			_surface?.InvalidateVisual();
		}
		string? tooltip = null;
		try
		{
			tooltip = StructureTooltipProvider?.Invoke(offset);
		}
		catch
		{
			tooltip = null;
		}
		if (string.Equals(LastHoverTooltip, tooltip, StringComparison.Ordinal))
			return;
		LastHoverTooltip = tooltip;
		if (_surface is not null)
			ToolTip.SetTip(_surface, string.IsNullOrWhiteSpace(tooltip) ? null : tooltip);
	}

	private void AppendHexByte(StringBuilder sb, byte value)
	{
		if (LowerCaseHex)
			sb.Append(value.ToString("x2", CultureInfo.InvariantCulture));
		else
			sb.Append(value.ToString("X2", CultureInfo.InvariantCulture));
	}

	private void ReadDocument(long offset, Span<byte> destination)
	{
		if (_document is null) {
			destination.Clear();
			return;
		}
		_document.Read(offset, destination);
	}

	private char AsciiChar(byte value)
	{
		if (value >= 0x20 && value <= 0x7E)
			return (char)value;
		if (_encoding.CodePage == 65001 || _encoding.CodePage == 20127)
			return '.';
		try
		{
			string s = _encoding.GetString(new[] { value });
			if (s.Length == 1 && s[0] >= 0x20 && s[0] != 0x7F && !char.IsControl(s[0]) && s[0] != '\uFFFD')
				return s[0];
		}
		catch { }
		return '.';
	}

	/// <summary>Copies the selected bytes as hex bytes. Returns the copied text.</summary>
	public Task<string> CopySelectedHexBytesAsync() => CopySelectionAsync(HexCopyFormat.HexBytes);

	/// <summary>Copies the selected bytes as printable ASCII. Returns the copied text.</summary>
	public Task<string> CopySelectedAsciiAsync() => CopySelectionAsync(HexCopyFormat.Ascii);

	/// <summary>Copies the selected bytes as comma-separated 0xNN literals. Returns the copied text.</summary>
	public Task<string> CopySelectedCStyleBytesAsync() => CopySelectionAsync(HexCopyFormat.CStyleBytes);

	/// <summary>Copies the selection in the requested format and returns the copied text.</summary>
	public async Task<string> CopySelectionAsync(HexCopyFormat format = HexCopyFormat.HexBytes)
	{
		string text = GetSelectedText(format);
		if (text.Length == 0)
			return text;
		await SetClipboardTextAsync(text).ConfigureAwait(true);
		return text;
	}

	/// <summary>
	/// Starts copying the selection to the clipboard without awaiting (used by Ctrl+C). Prefer the
	/// async CopySelected* APIs from host commands so copy completion can be awaited.
	/// </summary>
	public void CopySelectionToClipboard(HexCopyFormat format = HexCopyFormat.HexBytes)
	{
		string text = GetSelectedText(format);
		if (text.Length == 0)
			return;
		if (ClipboardWriter is { } writer) {
			try {
				var task = writer(text);
				if (task is not null)
					_ = ObserveClipboardAsync(task);
			}
			catch {
				// Clipboard failures do not crash the viewer.
			}
			return;
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is null)
			return;
		try {
			var task = clipboard.SetTextAsync(text);
			if (task is not null)
				_ = ObserveClipboardAsync(task);
		}
		catch {
			// Clipboard access can be unavailable (for example headless without a clipboard).
		}
	}

	private Task SetClipboardTextAsync(string text)
	{
		if (ClipboardWriter is { } writer)
			return writer(text) ?? Task.CompletedTask;
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is null)
			return Task.CompletedTask;
		try {
			return clipboard.SetTextAsync(text) ?? Task.CompletedTask;
		}
		catch {
			return Task.CompletedTask;
		}
	}

	private static async Task ObserveClipboardAsync(Task task)
	{
		try {
			await task.ConfigureAwait(false);
		}
		catch {
			// Ignore clipboard failures.
		}
	}

	// ---------------------------------------------------------------------
	// Keyboard / pointer handling
	// ---------------------------------------------------------------------

	protected override void OnKeyDown(KeyEventArgs e)
	{
		if (HandleKey(e))
			e.Handled = true;
		else
			base.OnKeyDown(e);
	}

	protected override void OnTextInput(TextInputEventArgs e)
	{
		if (_document is not null && IsEditable && !_document.IsReadOnly &&
			!string.IsNullOrEmpty(e.Text) && !string.IsNullOrEmpty(e.Text) && DataLength > 0)
		{
			bool handled = true;
			foreach (char ch in e.Text)
			{
				if (_caretInAscii && ShowAscii)
				{
					if (ch < 0x20 || ch == 0x7F)
						handled = false;
					else
						handled &= TypeAsciiChar(ch);
				}
				else if (Uri.IsHexDigit(ch))
				{
					TypeHexDigit(Convert.ToInt32(ch.ToString(), 16));
				}
				else if (ch is >= ' ' and <= '~')
				{
					_caretInAscii = true;
					handled &= TypeAsciiChar(ch);
				}
				else
					handled = false;
			}
			if (handled)
			{
				e.Handled = true;
				return;
			}
		}
		base.OnTextInput(e);
	}

	private static bool TryGetTypedChar(KeyEventArgs e, out char ch)
	{
		ch = '\0';
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		if (e.Key is >= Key.A and <= Key.Z)
		{
			ch = (char)((shift ? 'A' : 'a') + (e.Key - Key.A));
			return true;
		}
		if (e.Key is >= Key.D0 and <= Key.D9)
		{
			ch = (char)('0' + (e.Key - Key.D0));
			return true;
		}
		if (e.Key is >= Key.NumPad0 and <= Key.NumPad9)
		{
			ch = (char)('0' + (e.Key - Key.NumPad0));
			return true;
		}
		if (e.Key == Key.Space)
		{
			ch = ' ';
			return true;
		}
		return false;
	}

	/// <summary>Public entry point used by the hosting document view tunnel key handler.</summary>
	public bool HandleCommandKey(KeyEventArgs e) => HandleKey(e);

	private bool HandleKey(KeyEventArgs e)
	{
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
		bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
		long length = DataLength;
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		long visibleEnd = IsFiltered ? FilterEndOffset : length;
		int bpr = Math.Max(1, EffectiveBytesPerRow);

		// Chord completion for Ctrl+K (paste length) and Ctrl+E (select special).
		if (_chordState != 0)
		{
			int chord = _chordState;
			bool expired = (UtcNowProvider() - _chordUtc).TotalSeconds > ChordTimeoutSeconds;
			_chordState = 0;
			if (!expired && !alt && !shift)
			{
				if (chord == 1)
				{
					if (e.Key == Key.D8)
					{
						_ = PasteSpecialFromClipboardAsync(HexPasteFormat.Utf8String7BitEncodedLengthPrefix);
						return true;
					}
					if (e.Key == Key.U)
					{
						_ = PasteSpecialFromClipboardAsync(HexPasteFormat.UnicodeString7BitEncodedLengthPrefix);
						return true;
					}
				}
				else if (chord == 2)
				{
					if (e.Key == Key.F)
						return ExecuteHexCommand(HexCommand.SelectFile);
					if (e.Key == Key.N)
						return ExecuteHexCommand(HexCommand.SelectNestedFile);
					if (e.Key == Key.S)
						return ExecuteHexCommand(HexCommand.SelectStructure);
				}
			}
		}

		// Global baseline hex editor commands
		if (ctrl && !alt && !shift && e.Key == Key.S) {
			SaveRequested?.Invoke(this, EventArgs.Empty);
			return true;
		}
		if (ctrl && e.Key == Key.Z) {
			if (shift)
				RedoEdit();
			else
				UndoEdit();
			return true;
		}
		if (ctrl && e.Key == Key.Y) {
			RedoEdit();
			return true;
		}
		if (ctrl && !shift && !alt && e.Key == Key.G)
			return ExecuteHexCommand(HexCommand.GoToPosition);
		if (ctrl && !shift && !alt && e.Key == Key.M)
			return ExecuteHexCommand(HexCommand.GoToMetadata);
		if (ctrl && !shift && !alt && e.Key == Key.L)
			return ExecuteHexCommand(HexCommand.Select);
		if (ctrl && alt && !shift && e.Key == Key.S)
			return ExecuteHexCommand(HexCommand.SaveSelection);
		if (ctrl && !shift && !alt && e.Key == Key.R) {
			UseRelativePositions = !UseRelativePositions;
			SetCommandStatus(Localization.T(UseRelativePositions ? "Relative positions enabled" : "Relative positions disabled"));
			return true;
		}
		if (ctrl && !alt && e.Key == Key.D) {
			if (shift)
				ShowAllBytes();
			else
				ShowOnlySelectedBytes();
			return true;
		}
		if (ctrl && !shift && !alt && e.Key == Key.F) {
			if (_searchMatches.Count > 0)
				FindNext(true);
			return true;
		}
		if (ctrl && !shift && !alt && e.Key == Key.I)
			return ExecuteHexCommand(HexCommand.IncrementalSearchForward);
		if (e.Key == Key.F5)
			return ExecuteHexCommand(HexCommand.Refresh);
		if (!ctrl && !alt && !shift && e.Key == Key.F12)
			return ExecuteHexCommand(HexCommand.GoToCodeOrStructure);
		if (ctrl && !alt && !shift && e.Key == Key.F12)
			return ExecuteHexCommand(HexCommand.FollowFieldValueReference);
		if (e.Key == Key.F3) {
			FindNext(!shift, wrap: true);
			return true;
		}
		if (ctrl && !alt && !shift && e.Key == Key.E) {
			_chordState = 2;
			_chordUtc = UtcNowProvider();
			return true;
		}
		if (ctrl && !alt && !shift && e.Key == Key.K) {
			_chordState = 1;
			_chordUtc = UtcNowProvider();
			return true;
		}

		// Copy Special shortcuts
		if (ctrl && alt && !shift && e.Key == Key.O) {
			CopySelectionToClipboard(HexCopyFormat.Offset);
			return true;
		}
		if (ctrl && shift && !alt)
		{
			switch (e.Key)
			{
				case Key.D8:
					CopySelectionToClipboard(HexCopyFormat.Utf8String); return true;
				case Key.U:
					CopySelectionToClipboard(HexCopyFormat.UnicodeString); return true;
				case Key.H:
					CopySelectionToClipboard(HexCopyFormat.CSharpByteArray); return true;
				case Key.B:
					CopySelectionToClipboard(HexCopyFormat.VbByteArray); return true;
				case Key.C:
					CopySelectionToClipboard(HexCopyFormat.Text); return true;
				case Key.V:
					CopySelectionToClipboard(HexCopyFormat.Value); return true;
				case Key.Q:
					CopySelectionToClipboard(HexCopyFormat.UInt32); return true;
				case Key.O:
					CopySelectionToClipboard(HexCopyFormat.FileOffset); return true;
				case Key.A:
					CopySelectionToClipboard(HexCopyFormat.AbsoluteFileOffset); return true;
				case Key.R:
					CopySelectionToClipboard(HexCopyFormat.Rva); return true;
			}
		}

		// Paste Special shortcuts
		if (ctrl && !alt && !shift)
		{
			switch (e.Key)
			{
				case Key.V:
					_ = PasteFromClipboardAsync(InsertMode);
					return true;
				case Key.D8:
					_ = PasteSpecialFromClipboardAsync(HexPasteFormat.Utf8String);
					return true;
				case Key.U:
					_ = PasteSpecialFromClipboardAsync(HexPasteFormat.UnicodeString);
					return true;
				case Key.B:
					_ = PasteSpecialFromClipboardAsync(HexPasteFormat.Blob);
					return true;
			}
		}

		// Zoom shortcuts
		if (ctrl && !alt && (e.Key == Key.OemPlus || e.Key == Key.Add)) {
			ZoomIn();
			return true;
		}
		if (ctrl && !alt && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) {
			ZoomOut();
			return true;
		}
		if (ctrl && !alt && (e.Key == Key.D0 || e.Key == Key.NumPad0)) {
			ResetZoom();
			return true;
		}

		if (e.Key == Key.Insert) {
			InsertMode = !InsertMode;
			return true;
		}
		if (!ctrl && !alt) {
			if (e.Key == Key.Back) {
				if (HasSelection)
					return DeleteSelection();
				if (length > 0 && IsEditable && _document is { IsReadOnly: false } && _selectionFocus > visibleStart) {
					long target = _selectionFocus - 1;
					if (_document.DeleteBytes(target, 1))
					{
						MoveToOffset(ClampOffset(target), false);
						return true;
					}
				}
				return true;
			}
			if (e.Key == Key.Delete) {
				ClearData();
				return true;
			}
			if (TryGetTypedChar(e, out char typed) && IsEditable && _document is not null && !_document.IsReadOnly && length > 0) {
				if ((_caretInAscii && ShowAscii) && typed >= 0x20 && typed <= 0x7E) {
					TypeAsciiChar(typed);
					return true;
				}
				if (!_caretInAscii && Uri.IsHexDigit(typed)) {
					TypeHexDigit(Convert.ToInt32(typed.ToString(), 16));
					return true;
				}
			}
		}

		switch (e.Key) {
			case Key.Left:
				if (length > 0) {
					if (ctrl)
						MoveBy(-ValueByteCount, shift);
					else
						MoveBy(-1, shift);
				}
				return length > 0;
			case Key.Right:
				if (length > 0) {
					if (ctrl)
						MoveBy(ValueByteCount, shift);
					else
						MoveBy(1, shift);
				}
				return length > 0;
			case Key.Up:
				if (length > 0)
					MoveBy(-bpr, shift);
				return length > 0;
			case Key.Down:
				if (length > 0)
					MoveBy(bpr, shift);
				return length > 0;
			case Key.PageUp:
				if (length > 0)
					MoveBy(-PageBytes(), shift);
				return length > 0;
			case Key.PageDown:
				if (length > 0)
					MoveBy(PageBytes(), shift);
				return length > 0;
			case Key.Home:
				if (length > 0) {
					long target;
					if (ctrl)
						target = visibleStart;
					else {
						long rel = ClampOffset(_selectionFocus) - visibleStart;
						target = visibleStart + (rel / bpr) * bpr;
					}
					MoveToOffset(target, shift);
				}
				return length > 0;
			case Key.End:
				if (length > 0) {
					long target;
					if (ctrl)
						target = Math.Max(visibleStart, visibleEnd - 1);
					else {
						long rel = ClampOffset(_selectionFocus) - visibleStart;
						long rowStart = visibleStart + (rel / bpr) * bpr;
						target = Math.Min(visibleEnd - 1, rowStart + bpr - 1);
					}
					MoveToOffset(target, shift);
				}
				return length > 0;
			case Key.C:
				if (ctrl && !shift && !alt) {
					CopySelectionToClipboard(HexCopyFormat.HexBytes);
					return true;
				}
				break;
			case Key.A:
				if (ctrl && !shift && !alt) {
					SelectAll();
					return true;
				}
				break;
			case Key.W:
				if (ctrl) {
					SelectCurrentValue();
					return true;
				}
				break;
			case Key.Escape:
				if (_chordState != 0) {
					CancelPendingChord();
					return true;
				}
				if (HasSelection) {
					ClearSelection();
					return true;
				}
				break;
		}
		return false;
	}

	private bool ExecuteHexCommand(HexCommand command)
	{
		if (CommandExecutor is { } executor)
			return executor(command);
		switch (command)
		{
			case HexCommand.ShowOnlySelectedBytes:
				return ShowOnlySelectedBytes();
			case HexCommand.ShowAllBytes:
				return ShowAllBytes();
			case HexCommand.GoToCodeOrStructure:
				return GoToCodeOrStructure();
			case HexCommand.FollowFieldValueReference:
				return FollowFieldValueReference();
			case HexCommand.SelectFile:
				return SelectFile();
			case HexCommand.SelectNestedFile:
				return SelectNestedFile();
			case HexCommand.SelectStructure:
				return SelectStructure();
			case HexCommand.Refresh:
				return RefreshView();
			default:
				return false;
		}
	}

	/// <summary>Refreshes the viewer (reloads from the backing file when present, then redraws).</summary>
	public bool RefreshView(bool reloadFromFile = true)
	{
		bool reloaded = reloadFromFile && _document?.ReloadFromFile() == true;
		RecomputeGeometry();
		ClearTextCaches();
		_surface?.InvalidateMeasure();
		_surface?.InvalidateVisual();
		SetCommandStatus(Localization.T(reloaded ? "Refreshed from file" : "Refreshed"));
		return true;
	}

	/// <summary>Selects the active value cell or ASCII byte (baseline Ctrl+W).</summary>
	public void SelectCurrentValue()
	{
		if (DataLength <= 0)
			return;
		if (_caretInAscii && ShowAscii)
		{
			SelectRange(CaretOffset, 1);
			return;
		}
		int vb = Math.Max(1, ValueByteCount);
		long start = ClampValueCellStart(CaretOffset);
		SelectRange(start, Math.Min(vb, DataLength - start));
	}

	private long PageBytes()
	{
		double viewportHeight = EffectiveViewportHeight();
		int rows = Math.Max(1, (int)Math.Floor(viewportHeight / _rowHeight) - 1);
		return (long)rows * Math.Max(1, EffectiveBytesPerRow);
	}

	private void MoveBy(long delta, bool extend)
	{
		long length = DataLength;
		if (length <= 0)
			return;
		long target = ClampOffset(_selectionFocus + delta);
		MoveToOffset(target, extend);
	}

	private void MoveToOffset(long target, bool extend)
	{
		long length = DataLength;
		if (length <= 0)
			return;
		target = ClampOffset(target);
		if (extend) {
			long anchor = _hasSelection ? _selectionAnchor : ClampOffset(_selectionFocus);
			UpdateSelectionState(anchor, target, anchor != target, ensureVisible: true, center: false);
		}
		else {
			UpdateSelectionState(target, target, false, ensureVisible: true, center: false);
		}
	}

	private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
	{
		var point = e.GetCurrentPoint(_surface);
		if (!point.Properties.IsLeftButtonPressed)
			return;
		Focus(NavigationMethod.Pointer);
		if (DataLength <= 0) {
			e.Handled = true;
			return;
		}
		var clickPoint = e.GetPosition(_surface);
		double leftMargins = LeftPadding + _glyphMarginWidth + _selectionMarginWidth;
		if ((_selectionMargin || _glyphMargin) && clickPoint.X < leftMargins)
		{
			// Selection/glyph margin: select the clicked row.
			long rows = ComputeRowCount();
			double rowValue = Math.Floor((clickPoint.Y - TopPadding) / _rowHeight);
			if (!double.IsFinite(rowValue) || rowValue < 0)
				rowValue = 0;
			long row = (long)Math.Min(rowValue, Math.Max(0, rows - 1));
			long rowStart = (IsFiltered ? FilterStartOffset : 0) + row * Math.Max(1, EffectiveBytesPerRow);
			long rowCount = Math.Min(Math.Max(1, EffectiveBytesPerRow), DataLength - rowStart);
			SelectRange(rowStart, rowCount);
			e.Handled = true;
			return;
		}
		long hit = HitTestOffset(clickPoint);
		if (e.ClickCount >= 2 && StructureNavigationHandler is not null && StructureNavigationHandler(hit)) {
			e.Handled = true;
			return;
		}
		if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && StructureNavigationHandler is not null && StructureNavigationHandler(hit)) {
			e.Handled = true;
			return;
		}
		if (e.ClickCount >= 2 && StructureReferenceResolver is not null) {
			long? target = StructureReferenceResolver(hit);
			if (target is { } t) {
				GoToOffset(t);
				e.Handled = true;
				return;
			}
		}
		if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && StructureReferenceResolver is not null) {
			long? target = StructureReferenceResolver(hit);
			if (target is { } t) {
				GoToOffset(t);
				e.Handled = true;
				return;
			}
		}
		_pendingNibble = -1;
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		if (shift) {
			long anchor = _hasSelection ? _selectionAnchor : ClampOffset(_selectionFocus);
			UpdateSelectionState(anchor, hit, anchor != hit, ensureVisible: false, center: false);
		}
		else {
			UpdateSelectionState(hit, hit, false, ensureVisible: false, center: false);
		}
		_dragging = true;
		e.Pointer.Capture(_surface);
		e.Handled = true;
	}

	private void OnSurfacePointerMoved(object? sender, PointerEventArgs e)
	{
		if (!_dragging && DataLength > 0) {
			long hoverOffset = HitTestOffset(e.GetPosition(_surface));
			UpdateHover(hoverOffset);
		}
		if (!_dragging)
			return;
		if (!e.GetCurrentPoint(_surface).Properties.IsLeftButtonPressed) {
			EndDrag(e.Pointer);
			return;
		}
		if (DataLength <= 0)
			return;
		long hit = HitTestOffset(e.GetPosition(_surface));
		if (hit != _selectionFocus || !_hasSelection) {
			long anchor = _selectionAnchor;
			UpdateSelectionState(anchor, hit, hit != anchor, ensureVisible: false, center: false);
		}
		e.Handled = true;
	}

	private void OnSurfacePointerReleased(object? sender, PointerReleasedEventArgs e)
	{
		if (_dragging) {
			EndDrag(e.Pointer);
			e.Handled = true;
		}
	}

	private void OnSurfacePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
	{
		_dragging = false;
	}

	private void EndDrag(IPointer pointer)
	{
		_dragging = false;
		pointer.Capture(null);
	}

	private long HitTestOffset(Point point)
	{
		long length = DataLength;
		if (length <= 0)
			return 0;
		long rows = ComputeRowCount();
		double rowValue = Math.Floor((point.Y - TopPadding) / _rowHeight);
		if (!double.IsFinite(rowValue) || rowValue < 0)
			rowValue = 0;
		long row = (long)Math.Min(rowValue, Math.Max(0, rows - 1));
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		int bytesPerRow = Math.Max(1, EffectiveBytesPerRow);
		bool inAscii = ShowAscii && point.X >= _asciiX - _asciiCellWidth * 0.5;
		_caretInAscii = inAscii;
		int column;
		if (inAscii) {
			double columnValue = Math.Floor((point.X - _asciiX) / _asciiCellWidth);
			if (!double.IsFinite(columnValue))
				columnValue = 0;
			column = (int)Math.Clamp(columnValue, 0, bytesPerRow - 1);
		}
		else {
			column = 0;
			double bestDistance = double.MaxValue;
			for (int c = 0; c < bytesPerRow; c++) {
				double cellLeft = GetHexColumnX(c);
				double center = cellLeft + _charWidth;
				double distance = Math.Abs(point.X - center);
				if (distance < bestDistance) {
					bestDistance = distance;
					column = c;
				}
			}
		}

		long offset = visibleStart + row * bytesPerRow + column;
		return ClampOffset(offset);
	}

	/// <summary>
	/// Returns the point (relative to the HexView viewport) at the center of the cell for
	/// <paramref name="offset"/>. Pass <paramref name="asciiColumn"/> to target the ASCII column.
	/// Useful for hosts and pointer tests placing the mouse over a specific byte.
	/// </summary>
	public Point GetPointForOffset(long offset, bool asciiColumn = false)
	{
		if (DataLength <= 0)
			return default;
		offset = ClampOffset(offset);
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		int bytesPerRow = Math.Max(1, EffectiveBytesPerRow);
		long rel = offset - visibleStart;
		long row = rel / bytesPerRow;
		int column = (int)(rel % bytesPerRow);
		double x;
		if (asciiColumn && ShowAscii)
			x = _asciiX + column * _asciiCellWidth + _asciiCellWidth / 2;
		else
			x = GetHexColumnX(column) + _charWidth;
		double y = TopPadding + row * _rowHeight + _rowHeight / 2;
		var offsetScroll = _scrollViewer.Offset;
		return new Point(x - offsetScroll.X, y - offsetScroll.Y);
	}

	// ---------------------------------------------------------------------
	// Scrolling
	// ---------------------------------------------------------------------

	private double EffectiveViewportHeight()
	{
		double viewport = _scrollViewer.Viewport.Height;
		if (viewport > 0 && double.IsFinite(viewport))
			return viewport;
		double bounds = _scrollViewer.Bounds.Height;
		return bounds > 0 && double.IsFinite(bounds) ? bounds : 0;
	}

	private double EffectiveViewportWidth()
	{
		double viewport = _scrollViewer.Viewport.Width;
		if (viewport > 0 && double.IsFinite(viewport))
			return viewport;
		double bounds = _scrollViewer.Bounds.Width;
		return bounds > 0 && double.IsFinite(bounds) ? bounds : 0;
	}

	private void EnsureOffsetVisible(long offset, bool center)
	{
		long length = DataLength;
		if (length <= 0)
			return;
		double viewportHeight = EffectiveViewportHeight();
		if (viewportHeight <= 0) {
			_pendingScrollOffset = offset;
			_pendingScrollCenter = center;
			return;
		}

		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		int bpr = Math.Max(1, EffectiveBytesPerRow);
		long row = Math.Max(0, ClampOffset(offset) - visibleStart) / bpr;
		double rowTop = TopPadding + row * _rowHeight;
		double rowBottom = rowTop + _rowHeight;
		double maxY = Math.Max(0, ComputeContentHeight() - viewportHeight);
		var current = _scrollViewer.Offset;
		double targetY;
		if (center)
			targetY = rowTop + _rowHeight / 2 - viewportHeight / 2;
		else if (rowTop < current.Y)
			targetY = rowTop - TopPadding;
		else if (rowBottom > current.Y + viewportHeight)
			targetY = rowBottom - viewportHeight;
		else
			targetY = current.Y;
		targetY = Math.Clamp(targetY, 0, maxY);

		double extentHeight = _scrollViewer.Extent.Height;
		double currentMaxScrollY = extentHeight > 0 ? Math.Max(0, extentHeight - viewportHeight) : 0;
		if (targetY > currentMaxScrollY + 0.5) {
			_pendingScrollOffset = offset;
			_pendingScrollCenter = center;
			targetY = currentMaxScrollY;
		}
		else {
			_pendingScrollOffset = -1;
			_pendingScrollCenter = false;
		}

		if (Math.Abs(targetY - current.Y) > 0.01)
			_scrollViewer.Offset = new Vector(0, targetY);
		_surface?.InvalidateVisual();
	}

	private void ApplyPendingScroll()
	{
		if (_pendingScrollOffset < 0)
			return;
		if (EffectiveViewportHeight() <= 0 || _scrollViewer.Extent.Height <= 0)
			return;
		long offset = _pendingScrollOffset;
		bool center = _pendingScrollCenter;
		_pendingScrollOffset = -1;
		_pendingScrollCenter = false;
		EnsureOffsetVisible(offset, center);
	}

	private void OnScrollViewerScrollChanged(object? sender, ScrollChangedEventArgs e)
	{
		SyncViewportConstraints();
		ApplyPendingScroll();
		_surface.InvalidateVisual();
	}

	private void OnScrollViewerSizeChanged(object? sender, SizeChangedEventArgs e)
	{
		SyncViewportConstraints();
		if (BytesPerRow == 0)
		{
			int old = _layoutBytesPerRow;
			RecomputeGeometry();
			if (old != _layoutBytesPerRow)
			{
				ClearTextCaches();
				_surface.InvalidateMeasure();
			}
		}
		ApplyPendingScroll();
		_surface.InvalidateVisual();
	}

	private void SyncViewportConstraints()
	{
		if (_surface is null)
			return;
		double width = EffectiveViewportWidth();
		double height = EffectiveViewportHeight();
		if (width > 0 && Math.Abs(_surface.MinWidth - width) > 0.01)
			_surface.MinWidth = width;
		if (height > 0 && Math.Abs(_surface.MinHeight - height) > 0.01)
			_surface.MinHeight = height;
	}

	// ---------------------------------------------------------------------
	// Rendering
	// ---------------------------------------------------------------------

	private string FormatOffset(long physicalOffset)
	{
		long logical = ToLogicalOffset(physicalOffset);
		return HexOffsetFormatting.FormatDisplay(logical, _offsetDigits, _offsetFormat, _offsetLowerCase);
	}

	private static string FormatAddress(long offset, bool lowerCase = false) =>
		"0x" + offset.ToString(lowerCase ? "x" : "X", CultureInfo.InvariantCulture);

	private FormattedText GetOffsetText(string text)
	{
		if (_offsetTextCache.TryGetValue(text, out var formatted))
			return formatted;
		if (_offsetTextCache.Count > 2048)
			_offsetTextCache.Clear();
		formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _offsetBrush);
		_offsetTextCache[text] = formatted;
		return formatted;
	}

	private FormattedText GetValueText(string text)
	{
		if (_valueTextCache.TryGetValue(text, out var formatted))
			return formatted;
		if (_valueTextCache.Count > 4096)
			_valueTextCache.Clear();
		formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _hexBrush);
		_valueTextCache[text] = formatted;
		return formatted;
	}

	private FormattedText GetAsciiText(byte value)
	{
		var formatted = _asciiTextCache[value];
		if (formatted is not null)
			return formatted;
		string text = AsciiChar(value).ToString();
		formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _asciiBrush);
		_asciiTextCache[value] = formatted;
		return formatted;
	}

	private (double Left, double Right) GetValueColumnsBounds(int firstColumn, int lastColumn)
	{
		int vb = Math.Max(1, ValueByteCount);
		int vl = ValueFormattedLengthForLayout;
		int firstCell = firstColumn / vb;
		int lastCell = lastColumn / vb;
		double left = GetValueCellX(firstCell);
		double right = GetValueCellX(lastCell) + vl * _charWidth;
		return (left, right);
	}

	private void RenderSurface(DrawingContext context, HexSurface surface)
	{
		var bounds = surface.Bounds;
		double width = Math.Max(0, bounds.Width);
		double height = Math.Max(0, bounds.Height);
		if (width <= 0 || height <= 0)
			return;

		context.FillRectangle(_backgroundBrush, new Rect(0, 0, width, height));
		try { BackgroundImageService.DrawHex(context, new Rect(0, 0, width, height), IsDebuggerMemoryView); } catch { }

		double offsetY = _scrollViewer.Offset.Y;
		double offsetX = _scrollViewer.Offset.X;
		double viewportHeight = EffectiveViewportHeight();
		if (!(viewportHeight > 0) || double.IsNaN(viewportHeight) || double.IsInfinity(viewportHeight))
			viewportHeight = height;
		if (!(viewportHeight > 0))
			viewportHeight = 200;
		double viewportWidth = EffectiveViewportWidth();
		if (!(viewportWidth > 0) || double.IsNaN(viewportWidth) || double.IsInfinity(viewportWidth))
			viewportWidth = width;


		long length = DataLength;
		long rowCount = ComputeRowCount();
		if (_document is null || length <= 0 || rowCount <= 0)
			return;

		int firstRow = Math.Max(0, (int)Math.Floor((offsetY - TopPadding) / _rowHeight));
		int lastRow = Math.Min((int)Math.Min(int.MaxValue, rowCount - 1),
			(int)Math.Ceiling((offsetY + viewportHeight - TopPadding) / _rowHeight));
		if (lastRow < firstRow)
			return;
		firstRow = Math.Max(0, firstRow - 1);
		lastRow = Math.Min((int)Math.Min(int.MaxValue, rowCount - 1), lastRow + 1);

		int bytesPerRow = Math.Max(1, _layoutBytesPerRow);
		int valueBytes = Math.Max(1, ValueByteCount);
		int valueChars = Math.Max(1, ValueFormattedLengthForLayout);
		long visibleStart = IsFiltered ? FilterStartOffset : 0;
		long visibleEnd = IsFiltered ? FilterEndOffset : length;
		long selectionStart = 0;
		long selectionEnd = 0; // exclusive
		bool hasSelection = HasSelection;
		if (hasSelection) {
			GetSelectionRange(out selectionStart, out selectionEnd);
			selectionStart = Math.Max(selectionStart, visibleStart);
			selectionEnd = Math.Min(selectionEnd, visibleEnd);
			hasSelection = selectionEnd > selectionStart;
		}
		long caret = DataLength > 0 ? ClampOffset(_selectionFocus) : 0;
		bool focused = IsKeyboardFocusWithin || IsFocused;

		// Margins (glyph + selection margin).
		double marginRight = LeftPadding + _glyphMarginWidth + _selectionMarginWidth;
		if ((_glyphMargin || _selectionMargin) && offsetX < marginRight)
		{
			double mw = marginRight - offsetX;
			context.FillRectangle(_marginBackgroundBrush, new Rect(offsetX, offsetY, mw, viewportHeight));
		}

		// Active column highlight.
		double dividerTop = Math.Max(0, offsetY);
		double dividerHeight = Math.Min(viewportHeight, Math.Max(0, height - dividerTop));
		if (_highlightActiveColumn && dividerHeight > 0)
		{
			if (_caretInAscii && _showAscii)
				context.FillRectangle(_activeColumnBrush, new Rect(_asciiX, dividerTop, _asciiColumnWidth, dividerHeight));
			else if (!_caretInAscii && _showValues)
				context.FillRectangle(_activeColumnBrush, new Rect(_hexX, dividerTop, _valueColumnWidth, dividerHeight));
		}

		// Column separator lines (offset/values/ascii and value groups).
		if (_showColumnLines && dividerHeight > 0)
		{
			bool needSep = false;
			bool prevColumn = false;
			if (_showOffset)
			{
				needSep = true;
				prevColumn = true;
			}
			if (_showValues)
			{
				if (needSep)
					context.DrawLine(GetColumnPen(prevColumn ? _columnLine0 : _columnLine1), new Point(_hexDividerX, dividerTop), new Point(_hexDividerX, dividerTop + dividerHeight));
				needSep = true;
				prevColumn = true;
				// Group separators between value groups (alternating group line kinds).
				int cells = Math.Max(1, bytesPerRow / valueBytes);
				int cpg = Math.Max(1, ValueCellsPerGroup);
				for (int cell = cpg; cell < cells; cell += cpg)
				{
					int groupIndex = cell / cpg;
					var kind = groupIndex % 2 == 1 ? _columnGroupLine0 : _columnGroupLine1;
					if (kind == HexColumnLineKind.None)
						continue;
					double gx = GetValueCellX(cell) - 0.5 * _charWidth;
					context.DrawLine(GetColumnPen(kind), new Point(Math.Round(gx) + 0.5, dividerTop), new Point(Math.Round(gx) + 0.5, dividerTop + dividerHeight));
				}
			}
			if (_showAscii)
			{
				if (needSep)
					context.DrawLine(GetColumnPen(prevColumn ? _columnLine1 : _columnLine0), new Point(_asciiDividerX, dividerTop), new Point(_asciiDividerX, dividerTop + dividerHeight));
			}
		}

		HexStructureRange? hoverRange = null;
		if (_highlightStructureUnderMouse && _hoverOffset >= 0 && StructureMap is { } smap)
		{
			if (_cachedHoverOffset != _hoverOffset)
			{
				hoverRange = smap.Find(_hoverOffset);
				_cachedHoverOffset = _hoverOffset;
			}
			else
				hoverRange = smap.Find(_hoverOffset);
		}

		for (int row = firstRow; row <= lastRow; row++) {
			long rowStart = visibleStart + (long)row * bytesPerRow;
			if (rowStart >= visibleEnd)
				break;
			int count = (int)Math.Min(bytesPerRow, visibleEnd - rowStart);
			_document.Read(rowStart, _rowBuffer.AsSpan(0, count));

			double rowTop = TopPadding + row * _rowHeight;
			double textY = rowTop + _textTopOffset;

			// Colorization: category tint and marker for rows inside recognized structures.
			if (_enableColorization && StructureMap is { } cmap)
			{
				var catRange = cmap.Find(rowStart);
				if (catRange is not null)
				{
					var catColor = GetStructureColor(catRange.Category);
					using (context.PushOpacity(0.07))
						context.FillRectangle(new ImmutableSolidColorBrush(catColor), new Rect(_selectionMarginWidth + LeftPadding, rowTop, Math.Max(0, width - _selectionMarginWidth - LeftPadding), _rowHeight));
				}
			}

			// Current caret row tint.
			if (_highlightCurrentLine && caret >= rowStart && caret < rowStart + count)
				context.FillRectangle(_currentRowBrush, new Rect(0, rowTop, width, _rowHeight));

			// Hovered structure highlight.
			if (hoverRange is not null && hoverRange.End > rowStart && hoverRange.Start < rowStart + count)
			{
				long overlapStart = Math.Max(rowStart, hoverRange.Start);
				long overlapEnd = Math.Min(rowStart + count, hoverRange.End);
				if (overlapEnd > overlapStart)
				{
					int firstColumn = (int)(overlapStart - rowStart);
					int lastColumn = (int)(overlapEnd - rowStart - 1);
					int selectedColumns = lastColumn - firstColumn + 1;
					if (_showValues)
					{
						var vbounds = GetValueColumnsBounds(firstColumn, lastColumn);
						context.FillRectangle(_hoverStructureBrush, new Rect(vbounds.Left, rowTop, Math.Max(1, vbounds.Right - vbounds.Left), _rowHeight));
					}
					if (_showAscii)
					{
						double aLeft = _asciiX + firstColumn * _asciiCellWidth;
						context.FillRectangle(_hoverStructureBrush, new Rect(aLeft, rowTop, selectedColumns * _asciiCellWidth, _rowHeight));
					}
				}
			}

			// Current value highlight (whole value cell or ASCII byte).
			if (_highlightCurrentValue && caret >= rowStart && caret < rowStart + count)
			{
				int caretColumn = (int)(caret - rowStart);
				if (!_caretInAscii && _showValues)
				{
					int cellIndex = caretColumn / valueBytes;
					double cellX = GetValueCellX(cellIndex);
					context.FillRectangle(_valueHighlightBrush, new Rect(cellX, rowTop, valueChars * _charWidth + _charWidth, _rowHeight));
				}
				else if (_caretInAscii && _showAscii)
				{
					context.FillRectangle(_valueHighlightBrush, new Rect(_asciiX + caretColumn * _asciiCellWidth, rowTop, _asciiCellWidth, _rowHeight));
				}
			}

			// Selection highlight (value cells and ASCII cells).
			if (hasSelection) {
				long overlapStart = Math.Max(rowStart, selectionStart);
				long overlapEnd = Math.Min(rowStart + count, selectionEnd);
				if (overlapEnd > overlapStart) {
					int firstColumn = (int)(overlapStart - rowStart);
					int lastColumn = (int)(overlapEnd - rowStart - 1);
					int selectedColumns = lastColumn - firstColumn + 1;
					if (_showValues)
					{
						var vbounds = GetValueColumnsBounds(firstColumn, lastColumn);
						context.FillRectangle(_selectionBrush, new Rect(vbounds.Left, rowTop, Math.Max(1, vbounds.Right - vbounds.Left), _rowHeight));
					}
					if (_showAscii) {
						double asciiLeft = _asciiX + firstColumn * _asciiCellWidth;
						context.FillRectangle(_selectionBrush, new Rect(asciiLeft, rowTop, selectedColumns * _asciiCellWidth, _rowHeight));
					}
				}
			}

			// Search match highlight.
			for (int mi = 0; mi < _searchMatches.Count; mi++) {
				var match = _searchMatches[mi];
				long matchEnd = match.Start + match.Length;
				long overlapStart = Math.Max(rowStart, match.Start);
				long overlapEnd = Math.Min(rowStart + count, matchEnd);
				if (overlapEnd <= overlapStart)
					continue;
				int firstColumn = (int)(overlapStart - rowStart);
				int lastColumn = (int)(overlapEnd - rowStart - 1);
				if (_showValues)
				{
					var mbounds = GetValueColumnsBounds(firstColumn, lastColumn);
					context.FillRectangle(_searchMatchBrush, new Rect(mbounds.Left, rowTop, Math.Max(1, mbounds.Right - mbounds.Left), _rowHeight));
				}
				if (_showAscii) {
					double aLeft = _asciiX + firstColumn * _asciiCellWidth;
					context.FillRectangle(_searchMatchBrush, new Rect(aLeft, rowTop, (lastColumn - firstColumn + 1) * _asciiCellWidth, _rowHeight));
				}
			}

			// Glyph / selection margin markers.
			if (_glyphMargin && StructureMap is { } gmap && gmap.RangeStartsInRange(rowStart, rowStart + count))
			{
				var catRange = gmap.Find(rowStart);
				Color c = catRange is not null ? GetStructureColor(catRange.Category) : _accentColor;
				context.FillRectangle(new ImmutableSolidColorBrush(c, 0.85), new Rect(LeftPadding + _glyphMarginWidth * 0.35, rowTop + _rowHeight * 0.3, Math.Max(3, _charWidth * 0.6), Math.Max(3, _rowHeight * 0.4)));
			}
			if (_selectionMargin && _highlightCurrentLine && caret >= rowStart && caret < rowStart + count)
			{
				context.FillRectangle(_selectionMarginMarkerBrush, new Rect(LeftPadding + _glyphMarginWidth + 1, rowTop + 1, Math.Max(2, _charWidth * 0.35), Math.Max(0, _rowHeight - 2)));
			}

			// Offset.
			if (_showOffset)
			{
				string offsetLabel = FormatOffset(rowStart);
				context.DrawText(GetOffsetText(offsetLabel), new Point(_offsetX, textY));
			}

			// Value cells.
			if (_showValues)
			{
				int cells = (count + valueBytes - 1) / valueBytes;
				for (int cell = 0; cell < cells; cell++)
				{
					int col = cell * valueBytes;
					int avail = Math.Min(valueBytes, count - col);
					string valueText = _valueFormat.FormatValue(_rowBuffer.AsSpan(col, avail), LowerCaseHex);
					double x = GetValueCellX(cell);
					context.DrawText(GetValueText(valueText), new Point(x, textY));
				}
			}

			// ASCII column.
			if (_showAscii) {
				for (int column = 0; column < count; column++) {
					double x = _asciiX + column * _asciiCellWidth;
					context.DrawText(GetAsciiText(_rowBuffer[column]), new Point(x, textY));
				}
			}

			// Caret cell outline.
			if (caret >= rowStart && caret < rowStart + count) {
				int column = (int)(caret - rowStart);
				IPen pen = focused ? _caretPen : _caretDimPen;
				if (!_caretInAscii && _showValues) {
					int cellIndex = column / valueBytes;
					double cellX = GetValueCellX(cellIndex);
					var hexRect = new Rect(
						cellX + 0.5,
						rowTop + 1.5,
						Math.Max(0, valueChars * _charWidth - 1),
						Math.Max(0, _rowHeight - 3));
					context.DrawRectangle(null, pen, hexRect);
				}
				if (_showAscii && _caretInAscii) {
					var asciiRect = new Rect(
						_asciiX + column * _asciiCellWidth + 0.5,
						rowTop + 1.5,
						Math.Max(0, _asciiCellWidth - 1),
						Math.Max(0, _rowHeight - 3));
					context.DrawRectangle(null, pen, asciiRect);
				}
			}
		}
	}

	// ---------------------------------------------------------------------
	// Surface control
	// ---------------------------------------------------------------------

	private sealed class HexSurface : Control
	{
		private readonly HexView _view;

		public HexSurface(HexView view)
		{
			_view = view;
			ClipToBounds = true;
			Focusable = false;
			IsTabStop = false;
			HorizontalAlignment = HorizontalAlignment.Stretch;
			VerticalAlignment = VerticalAlignment.Stretch;
		}

		protected override Size MeasureOverride(Size availableSize)
		{
			double width = _view.ComputeContentWidth();
			double height = _view.ComputeContentHeight();
			if (double.IsNaN(width) || double.IsInfinity(width) || width < 0)
				width = 0;
			if (double.IsNaN(height) || double.IsInfinity(height) || height < 0)
				height = 0;
			return new Size(width, height);
		}

		public override void Render(DrawingContext context)
		{
			_view.RenderSurface(context, this);
		}
	}
}


/// <summary>PE/RVA and metadata token address conversion helpers for the hex viewer.</summary>
public static partial class HexAddressing
{
	public static long FileOffsetToRva(byte[] bytes, long fileOffset)
	{
		if (bytes is null || bytes.Length == 0 || fileOffset < 0)
			return fileOffset;
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			var headers = pe.PEHeaders;
			foreach (var section in headers.SectionHeaders)
			{
				long start = section.PointerToRawData;
				long end = start + section.SizeOfRawData;
				if (fileOffset >= start && fileOffset < end)
					return section.VirtualAddress + (fileOffset - start);
			}
			if (fileOffset < headers.PEHeader?.SizeOfHeaders)
				return fileOffset;
		}
		catch
		{
			// non-PE data uses identity mapping
		}
		return fileOffset;
	}

	public static long RvaToFileOffset(byte[] bytes, long rva)
	{
		if (bytes is null || bytes.Length == 0 || rva < 0)
			return rva;
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			var headers = pe.PEHeaders;
			foreach (var section in headers.SectionHeaders)
			{
				long start = section.VirtualAddress;
				long end = start + Math.Max(section.VirtualSize, section.SizeOfRawData);
				if (rva >= start && rva < end)
					return section.PointerToRawData + (rva - start);
			}
			if (rva < (headers.PEHeader?.SizeOfHeaders ?? 0))
				return rva;
		}
		catch
		{
			// non-PE data
		}
		return rva;
	}
}
