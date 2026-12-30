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
	/// <summary>Selected bytes interpreted as little-endian integer values.</summary>
	Value,
	/// <summary>Selected bytes decoded as UTF-8.</summary>
	Utf8String,
	/// <summary>Selected bytes decoded as UTF-16 (Unicode).</summary>
	UnicodeString,
	/// <summary>Offset, hex bytes, ASCII and values block.</summary>
	CopySpecial,
}

/// <summary>How hex byte cells are rendered.</summary>
public enum HexValueFormat
{
	Hex,
	Decimal,
}

/// <summary>How row offsets are displayed.</summary>
public enum HexOffsetFormat
{
	Hex,
	Decimal,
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
}

/// <summary>
/// Editable document wrapper for <see cref="HexView"/>. A document can be created from an
/// in-memory byte array or from a file. File-backed documents use a read-only memory map until
/// the first edit materializes the bytes; edits support undo/redo and dirty tracking.
/// </summary>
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
		: this(title ?? "Bytes", bytes, null)
	{
	}

	/// <summary>Creates a document from in-memory bytes.</summary>
	public static HexDocument FromBytes(byte[] bytes, string? title = null, string? path = null)
		=> new(title ?? "Bytes", bytes ?? Array.Empty<byte>(), path);

	/// <summary>
	/// Opens <paramref name="path"/>. Non-empty files are memory mapped until the first edit when
	/// <paramref name="useMemoryMappedIO"/> is true, otherwise the file is read into memory.
	/// </summary>
	public static HexDocument FromFile(string path, bool useMemoryMappedIO, string? title = null)
	{
		if (string.IsNullOrWhiteSpace(path))
			throw new ArgumentException("A file path is required.", nameof(path));

		string fullPath = System.IO.Path.GetFullPath(path);
		var info = new FileInfo(fullPath);
		if (!info.Exists)
			throw new FileNotFoundException("Hex document file was not found.", fullPath);
		if (info.Length == 0)
			return new HexDocument(title ?? System.IO.Path.GetFileName(fullPath), Array.Empty<byte>(), fullPath);

		if (!useMemoryMappedIO)
			return new HexDocument(title ?? System.IO.Path.GetFileName(fullPath), File.ReadAllBytes(fullPath), fullPath);
		var source = new MemoryMappedByteSource(fullPath, info.Length);
		return new HexDocument(source, title ?? System.IO.Path.GetFileName(fullPath), fullPath);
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
				throw new InvalidOperationException("The document is too large to materialize as a byte array.");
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
			throw new InvalidOperationException("The hex document is read-only.");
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

/// <summary>
/// Read-only monospace hex viewer. Shows file offsets, hex bytes in configurable rows
/// (8/16/32 bytes) and an optional ASCII column. Rendering is virtualized: only rows in the
/// current viewport are formatted and drawn, so large memory-mapped files scroll cheaply.
/// </summary>
/// <remarks>
/// Host integration is deliberately isolated from <c>MainWindow</c>/<c>DocumentViewModel</c>.
/// Create a <see cref="HexDocument"/> from bytes or a file and assign it to <see cref="Document"/>
/// (or use the <see cref="Bytes"/>/<see cref="Data"/>/<see cref="FilePath"/> convenience
/// properties), then call <see cref="GoToOffset"/> and wire <see cref="CopySelectionToClipboard"/>
/// into the host's Copy command. All offsets are zero-based byte offsets.
/// </remarks>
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

	public static readonly StyledProperty<string?> FilePathProperty =
		AvaloniaProperty.Register<HexView, string?>(nameof(FilePath));

	public static readonly StyledProperty<int> BytesPerRowProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(BytesPerRow), 16, coerce: (_, value) => value is 8 or 16 or 32 ? value : 16);

	public static readonly StyledProperty<bool> ShowAsciiProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(ShowAscii), true);

	public static readonly StyledProperty<bool> LowerCaseHexProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(LowerCaseHex), false);
	public static readonly StyledProperty<int> GroupSizeProperty =
		AvaloniaProperty.Register<HexView, int>(nameof(GroupSize), 4, coerce: (_, value) => value <= 0 ? 1 : Math.Min(value, 64));

	public static readonly StyledProperty<HexOffsetFormat> OffsetFormatProperty =
		AvaloniaProperty.Register<HexView, HexOffsetFormat>(nameof(OffsetFormat), HexOffsetFormat.Hex);

	public static readonly StyledProperty<HexValueFormat> ValueFormatProperty =
		AvaloniaProperty.Register<HexView, HexValueFormat>(nameof(ValueFormat), HexValueFormat.Hex);

	public static readonly StyledProperty<bool> InsertModeProperty =
		AvaloniaProperty.Register<HexView, bool>(nameof(InsertMode), false, defaultBindingMode: BindingMode.TwoWay);

	public static readonly StyledProperty<long> CaretOffsetProperty =
		AvaloniaProperty.Register<HexView, long>(nameof(CaretOffset), 0L, defaultBindingMode: BindingMode.TwoWay, coerce: (_, value) => value < 0 ? 0 : value);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<HexView, double>(nameof(FontSize), 13.5, coerce: (_, value) => double.IsFinite(value) && value >= 4 ? value : 13.5);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<HexView, string>(nameof(EditorFontFamily), FontFamilyList);

	private readonly ScrollViewer _scrollViewer;
	private readonly HexSurface _surface;

	private HexDocument? _document;
	private HexDocument? _ownedDocument;
	private bool _syncingDocument;
	private bool _syncingBytes;
	private bool _syncingFilePath;
	private bool _syncingCaret;

	private FontFamily _fontFamily = new(FontFamilyList);
	private Typeface _typeface;
	private double _fontSize = 13.5;
	private double _charWidth = 8;
	private double _rowHeight = 22;
	private double _textTopOffset = 2;
	private int _offsetDigits = 8;
	private double _offsetX;
	private double _hexX;
	private double _hexCellWidth;
	private double _hexWidth;
	private double _asciiX;
	private double _asciiCellWidth;
	private double _hexDividerX;
	private double _asciiDividerX;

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

	private readonly FormattedText?[] _hexTextCache = new FormattedText?[256];
	private readonly FormattedText?[] _asciiTextCache = new FormattedText?[256];
	private readonly Dictionary<string, FormattedText> _offsetTextCache = new(StringComparer.Ordinal);
	private readonly byte[] _rowBuffer = new byte[32];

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
	private byte[]? _searchPattern;
	private readonly List<(long Start, int Length)> _searchMatches = new();
	private int _activeSearchMatch = -1;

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

		GotFocus += (_, _) => _surface.InvalidateVisual();
		LostFocus += (_, _) => _surface.InvalidateVisual();

		Content = _scrollViewer;

		_ownedDocument = new HexDocument("Bytes", Array.Empty<byte>());
		_document = _ownedDocument;

		ApplyTheme();
		RecomputeFontMetrics();
		RecomputeGeometry();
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

	/// <summary>Whether the printable ASCII column is displayed.</summary>
	public bool ShowAscii
	{
		get => GetValue(ShowAsciiProperty);
		set => SetValue(ShowAsciiProperty, value);
	}

	/// <summary>Use lower-case hexadecimal digits instead of upper-case digits.</summary>
	public bool LowerCaseHex
	{
		get => GetValue(LowerCaseHexProperty);
		set => SetValue(LowerCaseHexProperty, value);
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
			throw new ArgumentException("A file path is required.", nameof(path));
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
			ApplyOwnedDocument(new HexDocument("Bytes", bytes));
		}
		else if (property == FilePathProperty) {
			if (!_syncingFilePath)
				OnFilePathChanged(change.GetNewValue<string?>());
		}
		else if (property == BytesPerRowProperty || property == ShowAsciiProperty) {
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
			if (DataLength > 0)
				EnsureOffsetVisible(_selectionFocus, center: false);
		}
		else if (property == LowerCaseHexProperty) {
			ClearTextCaches();
			_surface.InvalidateVisual();
		}
		else if (property == GroupSizeProperty) {
			_groupSize = GroupSize;
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == OffsetFormatProperty) {
			_offsetFormat = OffsetFormat;
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == ValueFormatProperty) {
			_valueFormat = ValueFormat;
			ClearTextCaches();
			_surface.InvalidateVisual();
		}
		else if (property == InsertModeProperty) {
			_insertMode = InsertMode;
			_pendingNibble = -1;
		}
		else if (property == FontSizeProperty || property == EditorFontFamilyProperty) {
			if (property == EditorFontFamilyProperty) {
				string family = change.GetNewValue<string>();
				try {
					_fontFamily = new FontFamily(string.IsNullOrWhiteSpace(family) ? FontFamilyList : family);
				}
				catch {
					_fontFamily = new FontFamily(FontFamilyList);
				}
			}
			RecomputeFontMetrics();
			RecomputeGeometry();
			ClearTextCaches();
			_surface.InvalidateMeasure();
			_surface.InvalidateVisual();
		}
		else if (property == CaretOffsetProperty) {
			if (!_syncingCaret) {
				long clamped = ClampOffset(change.GetNewValue<long>());
				UpdateSelectionState(clamped, clamped, false, ensureVisible: true, center: false);
			}
		}
	}

	private void OnFilePathChanged(string? path)
	{
		if (string.IsNullOrWhiteSpace(path)) {
			LastLoadError = null;
			ApplyOwnedDocument(new HexDocument("Bytes", Array.Empty<byte>()));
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

		ClearTextCaches();
		if (_scrollViewer is not null)
			_scrollViewer.Background = _backgroundBrush;
		_surface?.InvalidateVisual();
	}

	private void ClearTextCaches()
	{
		Array.Clear(_hexTextCache, 0, _hexTextCache.Length);
		Array.Clear(_asciiTextCache, 0, _asciiTextCache.Length);
		_offsetTextCache.Clear();
	}

	private void RecomputeFontMetrics()
	{
		double size = FontSize >= 4 && double.IsFinite(FontSize) ? FontSize : 13.5;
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
		_rowHeight = Math.Max(Math.Round(_fontSize * 1.55), Math.Ceiling(probeHeight + 4));
		_textTopOffset = Math.Max(0, (_rowHeight - probeHeight) / 2.0);
		ClearTextCaches();
	}

	private double GroupGap => _groupSize > 0 && _groupSize < BytesPerRow ? _charWidth : 0;

	private double GetHexColumnX(int column)
	{
		return _hexX + column * _hexCellWidth + (GroupGap > 0 ? (column / _groupSize) * GroupGap : 0);
	}

	private void RecomputeGeometry()
	{
		long length = DataLength;
		long maxOffset = length > 0 ? length - 1 : 0;
		_offsetDigits = OffsetFormat == HexOffsetFormat.Decimal
			? Math.Max(8, maxOffset.ToString(CultureInfo.InvariantCulture).Length)
			: Math.Max(8, maxOffset.ToString("X", CultureInfo.InvariantCulture).Length);
		int bytesPerRow = BytesPerRow;

		_offsetX = LeftPadding;
		_hexX = _offsetX + _offsetDigits * _charWidth + HexColumnGapChars * _charWidth;
		_hexCellWidth = 3 * _charWidth;
		int groups = GroupGap > 0 ? (bytesPerRow + _groupSize - 1) / _groupSize : 1;
		_hexWidth = bytesPerRow * _hexCellWidth + Math.Max(0, groups - 1) * GroupGap;
		_asciiX = _hexX + _hexWidth + AsciiColumnGapChars * _charWidth;
		_asciiCellWidth = _charWidth;
		_hexDividerX = _hexX - 1.5 * _charWidth;
		_asciiDividerX = _asciiX - 0.75 * _charWidth;
	}

	private long ComputeRowCount()
	{
		long length = DataLength;
		int bytesPerRow = BytesPerRow;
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
		double contentRight = ShowAscii
			? _asciiX + BytesPerRow * _asciiCellWidth
			: _hexX + _hexWidth;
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
		if (offset < 0)
			return 0;
		if (offset >= length)
			return length - 1;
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

	/// <summary>Selects every byte in the document.</summary>
	public void SelectAll()
	{
		long dataLength = DataLength;
		if (dataLength <= 0) {
			ClearSelection();
			return;
		}
		UpdateSelectionState(0, dataLength - 1, true, ensureVisible: false, center: false);
	}

	/// <summary>Clears the selection while keeping the caret at the focus byte.</summary>
	public void ClearSelection()
	{
		UpdateSelectionState(_selectionFocus, _selectionFocus, false, ensureVisible: false, center: false);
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
		HexCopyFormat.Value => GetSelectedValueString(),
		HexCopyFormat.Utf8String => GetSelectedUtf8String(),
		HexCopyFormat.UnicodeString => GetSelectedUnicodeString(),
		HexCopyFormat.CopySpecial => GetSelectedCopySpecial(),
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
		return OffsetFormat == HexOffsetFormat.Decimal
			? offset.ToString(CultureInfo.InvariantCulture)
			: FormatAddress(offset, LowerCaseHex);
	}

	public string GetSelectedFileOffsetString() => GetSelectedOffsetString();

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
		return OffsetFormat == HexOffsetFormat.Decimal
			? rva.ToString(CultureInfo.InvariantCulture)
			: FormatAddress(rva, LowerCaseHex);
	}

	public string GetSelectedValueString()
	{
		var bytes = GetSelectedBytes();
		if (bytes.Length == 0)
			return string.Empty;
		if (bytes.Length > 8)
			bytes = bytes[..8];
		ulong value = 0;
		for (int i = bytes.Length - 1; i >= 0; i--)
			value = (value << 8) | bytes[i];
		return ValueFormat == HexValueFormat.Decimal
			? value.ToString(CultureInfo.InvariantCulture)
			: "0x" + value.ToString(LowerCaseHex ? "x" : "X", CultureInfo.InvariantCulture);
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
			sb.Append(bytes[i].ToString(LowerCaseHex ? "X2" : "X2", CultureInfo.InvariantCulture));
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
		sb.AppendLine("Offset: " + FormatAddress(start, LowerCaseHex));
		sb.AppendLine("RVA: " + FormatAddress(GetSelectedRva(), LowerCaseHex));
		sb.AppendLine("File offset: " + FormatAddress(start, LowerCaseHex));
		sb.AppendLine("Bytes: " + GetSelectedHexBytes());
		sb.AppendLine("ASCII: " + GetSelectedAscii());
		sb.AppendLine("UTF8: " + Encoding.UTF8.GetString(bytes));
		sb.AppendLine("Value: " + GetSelectedValueString());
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
		long offset = ClampOffset(_selectionFocus);
		byte[] data = { (byte)(ch & 0xFF) };
		if (InsertMode)
		{
			if (!_document.InsertBytes(offset, data))
				return false;
			MoveToOffset(offset + 1, false);
		}
		else
		{
			_document.SetByte(offset, data[0]);
			MoveToOffset(ClampOffset(offset + 1), false);
		}
		_pendingNibble = -1;
		return true;
	}

	/// <summary>Deletes the selected range or one byte at the caret.</summary>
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
		if (string.IsNullOrEmpty(text))
			return false;
		byte[]? bytes = format switch
		{
			HexPasteFormat.Utf8 => Encoding.UTF8.GetBytes(text),
			HexPasteFormat.Unicode => Encoding.Unicode.GetBytes(text),
			HexPasteFormat.HexBytes => ParseHexBytes(text),
			HexPasteFormat.CSharpArray => ParseByteLiterals(text, "0x"),
			HexPasteFormat.VbArray => ParseByteLiterals(text, "&H"),
			HexPasteFormat.Utf8WithLength => PrefixLength(Encoding.UTF8.GetBytes(text)),
			HexPasteFormat.UnicodeWithLength => PrefixLength(Encoding.Unicode.GetBytes(text)),
			HexPasteFormat.MetadataBlob => ParseMetadataBlob(text),
			_ => ParseAutoPaste(text),
		};
		return bytes is { Length: > 0 } && ApplyPastedBytes(bytes, insert);
	}

	private static byte[] PrefixLength(byte[] data)
	{
		var result = new byte[data.Length + 4];
		BitConverter.GetBytes(data.Length).CopyTo(result, 0);
		data.CopyTo(result, 4);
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
		// declared length matches; otherwise wrap the bytes with a 4-byte little-endian length.
		if (TryReadCompressedLength(bytes, 0, out int declared, out int headerLength) &&
			declared == bytes.Length - headerLength)
			return bytes;
		return PrefixLength(bytes);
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
		if (string.IsNullOrEmpty(text))
			return false;
		return PasteText(text, insert, format);
	}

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
	// Search
	// ---------------------------------------------------------------------

	public void SetSearchPattern(byte[]? pattern)
	{
		_searchPattern = pattern is { Length: > 0 } ? (byte[])pattern.Clone() : null;
		RefreshSearchMatches();
		_surface?.InvalidateVisual();
	}

	private void RefreshSearchMatches()
	{
		_searchMatches.Clear();
		_activeSearchMatch = -1;
		if (_searchPattern is not { Length: > 0 } || _document is null || DataLength <= 0)
			return;
		foreach (var offset in _document.FindAll(_searchPattern, 10000))
			_searchMatches.Add((offset, _searchPattern.Length));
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
		if (_searchPattern is not { Length: > 0 } || _document is null || DataLength <= 0)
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

	public void ClearSearch()
	{
		_searchPattern = null;
		_searchMatches.Clear();
		_activeSearchMatch = -1;
		_surface?.InvalidateVisual();
	}

	private void UpdateHover(long offset)
	{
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

	private static char AsciiChar(byte value)
		=> value >= 0x20 && value <= 0x7E ? (char)value : '.';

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

	private bool HandleKey(KeyEventArgs e)
	{
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
		bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
		long length = DataLength;

		if (ctrl && e.Key == Key.S) {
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
		if (ctrl && e.Key == Key.V) {
			_ = PasteFromClipboardAsync(InsertMode);
			return true;
		}
		if (ctrl && e.Key == Key.F) {
			if (_searchMatches.Count > 0)
				FindNext(true);
			return true;
		}
		if (e.Key == Key.F3) {
			FindNext(!shift, wrap: true);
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
				if (length > 0 && IsEditable && _document is { IsReadOnly: false } && _selectionFocus > 0) {
					long target = _selectionFocus >= length ? length - 1 : _selectionFocus - 1;
					_document.DeleteBytes(ClampOffset(target), 1);
					MoveToOffset(ClampOffset(target), false);
				}
				return true;
			}
			if (e.Key == Key.Delete) {
				DeleteSelection();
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
				if (length > 0)
					MoveBy(-1, shift);
				return length > 0;
			case Key.Right:
				if (length > 0)
					MoveBy(1, shift);
				return length > 0;
			case Key.Up:
				if (length > 0)
					MoveBy(-BytesPerRow, shift);
				return length > 0;
			case Key.Down:
				if (length > 0)
					MoveBy(BytesPerRow, shift);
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
					long target = ctrl ? 0 : (ClampOffset(_selectionFocus) / BytesPerRow) * BytesPerRow;
					MoveToOffset(target, shift);
				}
				return length > 0;
			case Key.End:
				if (length > 0) {
					long target;
					if (ctrl)
						target = length - 1;
					else {
						long rowStart = (ClampOffset(_selectionFocus) / BytesPerRow) * BytesPerRow;
						target = Math.Min(length - 1, rowStart + BytesPerRow - 1);
					}
					MoveToOffset(target, shift);
				}
				return length > 0;
			case Key.C:
				if (ctrl) {
					CopySelectionToClipboard(HexCopyFormat.HexBytes);
					return true;
				}
				break;
			case Key.A:
				if (ctrl) {
					SelectAll();
					return true;
				}
				break;
			case Key.Escape:
				if (HasSelection) {
					ClearSelection();
					return true;
				}
				break;
		}
		return false;
	}

	private long PageBytes()
	{
		double viewportHeight = EffectiveViewportHeight();
		int rows = Math.Max(1, (int)Math.Floor(viewportHeight / _rowHeight) - 1);
		return (long)rows * BytesPerRow;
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
		long hit = HitTestOffset(e.GetPosition(_surface));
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

		int bytesPerRow = BytesPerRow;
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

		long offset = row * bytesPerRow + column;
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
		int bytesPerRow = BytesPerRow;
		long row = offset / bytesPerRow;
		int column = (int)(offset % bytesPerRow);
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

		long row = ClampOffset(offset) / BytesPerRow;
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

	private string FormatOffset(long offset)
	{
		if (OffsetFormat == HexOffsetFormat.Decimal)
			return offset.ToString("D" + _offsetDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
		return offset.ToString((LowerCaseHex ? "x" : "X") + _offsetDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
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

	private FormattedText GetHexText(byte value)
	{
		var formatted = _hexTextCache[value];
		if (formatted is not null)
			return formatted;
		string text = ValueFormat == HexValueFormat.Decimal
			? value.ToString("D3", CultureInfo.InvariantCulture)
			: value.ToString(LowerCaseHex ? "x2" : "X2", CultureInfo.InvariantCulture);
		formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, _hexBrush);
		_hexTextCache[value] = formatted;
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

	private void RenderSurface(DrawingContext context, HexSurface surface)
	{
		var bounds = surface.Bounds;
		double width = Math.Max(0, bounds.Width);
		double height = Math.Max(0, bounds.Height);
		if (width <= 0 || height <= 0)
			return;

		context.FillRectangle(_backgroundBrush, new Rect(0, 0, width, height));
		try { BackgroundImageService.Draw(context, new Rect(0, 0, width, height), BackgroundImageTarget.HexEditor); } catch { }

		long length = DataLength;
		long rowCount = ComputeRowCount();
		if (_document is null || length <= 0 || rowCount <= 0)
			return;

		double offsetY = _scrollViewer.Offset.Y;
		double viewportHeight = EffectiveViewportHeight();
		if (!(viewportHeight > 0) || double.IsNaN(viewportHeight) || double.IsInfinity(viewportHeight))
			viewportHeight = height;
		if (!(viewportHeight > 0))
			viewportHeight = 200;

		int firstRow = Math.Max(0, (int)Math.Floor((offsetY - TopPadding) / _rowHeight));
		int lastRow = Math.Min((int)Math.Min(int.MaxValue, rowCount - 1),
			(int)Math.Ceiling((offsetY + viewportHeight - TopPadding) / _rowHeight));
		if (lastRow < firstRow)
			return;
		firstRow = Math.Max(0, firstRow - 1);
		lastRow = Math.Min((int)Math.Min(int.MaxValue, rowCount - 1), lastRow + 1);

		int bytesPerRow = BytesPerRow;
		long selectionStart = 0;
		long selectionEnd = 0; // exclusive
		bool hasSelection = HasSelection;
		if (hasSelection) {
			GetSelectionRange(out selectionStart, out selectionEnd);
		}
		long caret = DataLength > 0 ? ClampOffset(_selectionFocus) : 0;
		bool focused = IsKeyboardFocusWithin || IsFocused;

		// Column dividers for the visible viewport only.
		double dividerTop = Math.Max(0, offsetY);
		double dividerHeight = Math.Min(viewportHeight, Math.Max(0, height - dividerTop));
		if (dividerHeight > 0) {
			context.DrawLine(_borderPen, new Point(_hexDividerX, dividerTop), new Point(_hexDividerX, dividerTop + dividerHeight));
			if (ShowAscii)
				context.DrawLine(_borderPen, new Point(_asciiDividerX, dividerTop), new Point(_asciiDividerX, dividerTop + dividerHeight));
		}

		for (int row = firstRow; row <= lastRow; row++) {
			long rowStart = (long)row * bytesPerRow;
			if (rowStart >= length)
				break;
			int count = (int)Math.Min(bytesPerRow, length - rowStart);
			_document.Read(rowStart, _rowBuffer.AsSpan(0, count));

			double rowTop = TopPadding + row * _rowHeight;
			double textY = rowTop + _textTopOffset;

			// Current caret row tint.
			if (caret >= rowStart && caret < rowStart + count)
				context.FillRectangle(_currentRowBrush, new Rect(0, rowTop, width, _rowHeight));

			// Selection highlight (hex bytes and ASCII cells).
			if (hasSelection) {
				long overlapStart = Math.Max(rowStart, selectionStart);
				long overlapEnd = Math.Min(rowStart + count, selectionEnd);
				if (overlapEnd > overlapStart) {
					int firstColumn = (int)(overlapStart - rowStart);
					int lastColumn = (int)(overlapEnd - rowStart - 1);
					int selectedColumns = lastColumn - firstColumn + 1;
					double hexLeft = GetHexColumnX(firstColumn);
					double hexRight = GetHexColumnX(lastColumn) + 2 * _charWidth;
					context.FillRectangle(_selectionBrush, new Rect(hexLeft, rowTop, Math.Max(1, hexRight - hexLeft), _rowHeight));
					if (ShowAscii) {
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
				double left = GetHexColumnX(firstColumn);
				double right = GetHexColumnX(lastColumn) + 2 * _charWidth;
				context.FillRectangle(_searchMatchBrush, new Rect(left, rowTop, Math.Max(1, right - left), _rowHeight));
				if (ShowAscii) {
					double aLeft = _asciiX + firstColumn * _asciiCellWidth;
					context.FillRectangle(_searchMatchBrush, new Rect(aLeft, rowTop, (lastColumn - firstColumn + 1) * _asciiCellWidth, _rowHeight));
				}
			}

			// Offset.
			string offsetLabel = FormatOffset(rowStart);
			context.DrawText(GetOffsetText(offsetLabel), new Point(_offsetX, textY));

			// Hex bytes.
			for (int column = 0; column < count; column++) {
				double x = GetHexColumnX(column);
				context.DrawText(GetHexText(_rowBuffer[column]), new Point(x, textY));
			}

			// ASCII column.
			if (ShowAscii) {
				for (int column = 0; column < count; column++) {
					double x = _asciiX + column * _asciiCellWidth;
					context.DrawText(GetAsciiText(_rowBuffer[column]), new Point(x, textY));
				}
			}

			// Caret cell outline.
			if (caret >= rowStart && caret < rowStart + count) {
				int column = (int)(caret - rowStart);
				IPen pen = focused ? _caretPen : _caretDimPen;
				if (!_caretInAscii) {
					var hexRect = new Rect(
						GetHexColumnX(column) + 0.5,
						rowTop + 1.5,
						Math.Max(0, 2 * _charWidth - 1),
						Math.Max(0, _rowHeight - 3));
					context.DrawRectangle(null, pen, hexRect);
				}
				if (ShowAscii && _caretInAscii) {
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
