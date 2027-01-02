using DnSpy.App.Controls;

namespace DnSpy.App.ViewModels;

/// <summary>
/// One of the four baseline debugger memory windows (Memory 1-4). Holds the address/count boxes,
/// editable byte buffer and status for a single process.
/// </summary>
public sealed class MemoryBufferViewModel : ObservableObject, IDisposable
{
	private string _addressText = "";
	private string _readCountText = "256";
	private HexDocument? _document;
	private string _statusText = "";
	private string _errorText = "";
	private string _sourceText = "";
	private bool _isActive;
	private bool _isLocalOnly;

	public MemoryBufferViewModel(int index)
	{
		Index = index;
	}

	public int Index { get; }
	public string Title => $"Memory {Index}";

	public string AddressText
	{
		get => _addressText;
		set => SetProperty(ref _addressText, value ?? "");
	}

	public string ReadCountText
	{
		get => _readCountText;
		set => SetProperty(ref _readCountText, value ?? "");
	}

	public HexDocument? Document
	{
		get => _document;
		set
		{
			var old = _document;
			if (!SetProperty(ref _document, value))
				return;
			if (!ReferenceEquals(old, value))
				old?.Dispose();
			OnPropertyChanged(nameof(HasDocument));
			OnPropertyChanged(nameof(IsEmpty));
		}
	}

	public bool HasDocument => _document is not null && _document.ByteCount > 0;
	public bool IsEmpty => !HasDocument;

	public string StatusText
	{
		get => _statusText;
		set => SetProperty(ref _statusText, value ?? "");
	}

	public string ErrorText
	{
		get => _errorText;
		set
		{
			if (SetProperty(ref _errorText, value ?? ""))
				OnPropertyChanged(nameof(HasError));
		}
	}

	public bool HasError => !string.IsNullOrEmpty(_errorText);

	public string SourceText
	{
		get => _sourceText;
		set => SetProperty(ref _sourceText, value ?? "");
	}

	public bool IsActive
	{
		get => _isActive;
		set => SetProperty(ref _isActive, value);
	}

	/// <summary>True when edits exist only in the local snapshot because the debuggee could not be written.</summary>
	public bool IsLocalOnly
	{
		get => _isLocalOnly;
		set => SetProperty(ref _isLocalOnly, value);
	}

	/// <summary>Address of the first byte in <see cref="Document"/>.</summary>
	public ulong BaseAddress { get; set; }

	/// <summary>Last found search offset in <see cref="Document"/>.</summary>
	public long LastSearchOffset { get; set; } = -1;

	/// <summary>Lifetime-bound edit handler stored for clean unsubscribe when the document is replaced.</summary>
	public object? Tag { get; set; }

	/// <summary>Optional title prefix shown for module/reads.</summary>
	public string? Description { get; set; }

	public void Dispose()
	{
		Document = null;
	}
}

/// <summary>Saved state of one memory buffer for a process (switching processes restores its buffers).</summary>
public sealed class MemoryBufferSnapshot
{
	public string AddressText { get; init; } = "";
	public string ReadCountText { get; init; } = "256";
	public byte[]? Bytes { get; init; }
	public ulong BaseAddress { get; init; }
	public string StatusText { get; init; } = "";
	public string ErrorText { get; init; } = "";
	public string SourceText { get; init; } = "";
	public bool IsLocalOnly { get; init; }
}

/// <summary>Per-process storage for the four Memory windows.</summary>
public sealed class MemoryProcessState
{
	public MemoryBufferSnapshot[] Buffers { get; } = new MemoryBufferSnapshot[4];
	public int ActiveIndex { get; set; }
	public bool Initialized { get; set; }
}
