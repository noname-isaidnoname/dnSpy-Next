using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace DnSpy.App.ViewModels;

/// <summary>One editable row in the .resources element editor.</summary>
public sealed class ResourceElementRowViewModel : ObservableObject
{
	private static readonly ResourceElementType[] TypeValues = Enum.GetValues<ResourceElementType>();
	private ResourceElementOptions _options;
	private string _name;
	private int _typeIndex;
	private string _valueText;
	private string _dataHex;
	private string _serializedTypeName;
	private int _formatIndex;
	private string? _error;
	private SerializedImageInfo? _serializedImageInfo;
	private ImageListStreamerDocument? _imageListDocument;
	private string? _serializedParseError;

	public ResourceElementRowViewModel(ResourceElementOptions options)
	{
		_options = options.Clone();
		_name = _options.Name ?? string.Empty;
		_typeIndex = Math.Max(0, Array.IndexOf(TypeValues, _options.Type));
		_valueText = ResourceElementCodec.FormatValueText(_options);
		_dataHex = _options.Data is null ? string.Empty : Convert.ToHexString(_options.Data);
		_serializedTypeName = _options.TypeName ?? string.Empty;
		_formatIndex = (int)_options.Format;
		RefreshSerializedState();
	}

	public ResourceElementOptions Options => _options;
	public string Name { get => _name; set { if (SetProperty(ref _name, value ?? "")) _options.Name = _name; } }
	public int TypeIndex
	{
		get => _typeIndex;
		set
		{
			var clamped = Math.Clamp(value, 0, TypeValues.Length - 1);
			if (SetProperty(ref _typeIndex, clamped))
			{
				_options.Type = TypeValues[clamped];
				_options.IsUnchanged = false;
				OnPropertyChanged(nameof(Type));
				OnPropertyChanged(nameof(IsString));
				OnPropertyChanged(nameof(IsMultiLine));
				OnPropertyChanged(nameof(IsRawBytes));
				OnPropertyChanged(nameof(IsSerialized));
				OnPropertyChanged(nameof(IsPrimitive));
				OnPropertyChanged(nameof(IsImageListStreamer));
				OnPropertyChanged(nameof(IsSerializedImage));
				RefreshSerializedState();
			}
		}
	}
	public ResourceElementType Type => TypeValues[Math.Clamp(_typeIndex, 0, TypeValues.Length - 1)];
	public void SetType(ResourceElementType type) => TypeIndex = Math.Max(0, Array.IndexOf(TypeValues, type));
	public bool IsString => Type == ResourceElementType.String;
	public bool IsMultiLine => IsString;
	public bool IsRawBytes => Type is ResourceElementType.ByteArray or ResourceElementType.Stream;
	public bool IsSerialized => Type == ResourceElementType.SerializedType;
	public bool IsPrimitive => !IsString && !IsRawBytes && !IsSerialized && Type != ResourceElementType.Null;
	public string ValueText
	{
		get => _valueText;
		set { if (SetProperty(ref _valueText, value ?? "")) { _options.IsUnchanged = false; } }
	}
	public string DataHex
	{
		get => _dataHex;
		set
		{
			if (SetProperty(ref _dataHex, value ?? ""))
			{
				_options.IsUnchanged = false;
				RefreshSerializedState();
				OnPropertyChanged(nameof(ImagePreview));
				OnPropertyChanged(nameof(SerializedImageBytes));
				OnPropertyChanged(nameof(ImageListFrames));
				OnPropertyChanged(nameof(ReadOnlyReason));
			}
		}
	}
	public string SerializedTypeName
	{
		get => _serializedTypeName;
		set
		{
			if (SetProperty(ref _serializedTypeName, value ?? ""))
			{
				_options.IsUnchanged = false;
				RefreshSerializedState();
				OnPropertyChanged(nameof(IsImageListStreamer));
				OnPropertyChanged(nameof(IsSerializedImage));
				OnPropertyChanged(nameof(ReadOnlyReason));
				OnPropertyChanged(nameof(ImagePreview));
			}
		}
	}
	public int FormatIndex
	{
		get => _formatIndex;
		set
		{
			var clamped = Math.Clamp(value, 0, 3);
			if (SetProperty(ref _formatIndex, clamped))
			{
				_options.IsUnchanged = false;
				_options.Format = (SerializationFormat)clamped;
			}
		}
	}
	public bool IsImageListStreamer =>
		IsSerialized && ImageListStreamerSupport.IsImageListStreamer(SerializedTypeName);
	public bool IsSerializedImage =>
		IsSerialized && (_serializedImageInfo is not null || SerializedImageUtilities.IsSerializedImageType(SerializedTypeName));
	public bool IsImageLike => IsRawBytes || IsSerializedImage;
	public string ReadOnlyReason => !string.IsNullOrEmpty(_serializedParseError) && (IsImageListStreamer || IsSerializedImage)
		? _serializedParseError!
		: string.Empty;
	public bool IsReadOnlyElement => false;
	public SerializedImageInfo? SerializedImage => _serializedImageInfo;
	public ImageListStreamerDocument? ImageListDocument => _imageListDocument;
	public IReadOnlyList<ImageListFrame> ImageListFrames => _imageListDocument?.Frames ?? (IReadOnlyList<ImageListFrame>)Array.Empty<ImageListFrame>();
	public byte[]? SerializedImageBytes => _serializedImageInfo?.GetImageBytes();
	public string? SerializedParseError => _serializedParseError;

	private void RefreshSerializedState()
	{
		_serializedImageInfo = null;
		_imageListDocument = null;
		_serializedParseError = null;
		if (!IsSerialized)
			return;
		byte[]? bytes = null;
		if (!string.IsNullOrWhiteSpace(_dataHex))
		{
			if (!TryParseHex(_dataHex, out bytes, out var hexError))
			{
				_serializedParseError = hexError;
				return;
			}
		}
		bytes ??= Array.Empty<byte>();
		if (ImageListStreamerSupport.IsImageListStreamer(_serializedTypeName))
		{
			if (ImageListStreamerCodec.TryParse(bytes, out var doc, out var error) && doc is not null)
				_imageListDocument = doc;
			else
				_serializedParseError = error ?? Localization.T("ImageListStreamer payload could not be parsed.");
		}
		else if (SerializedImageUtilities.IsSerializedImageType(_serializedTypeName))
		{
			if (SerializedImageUtilities.TryParse(bytes, _serializedTypeName, out var info, out var error) && info is not null)
				_serializedImageInfo = info;
			else
				_serializedParseError = error ?? Localization.T("Serialized image payload could not be parsed.");
		}
	}

	public bool ReplaceSerializedImageBytes(byte[] imageBytes, out string? error)
	{
		error = null;
		if (!IsSerializedImage)
		{
			error = Localization.T("The selected element is not a serialized System.Drawing image.");
			return false;
		}
		var current = _serializedImageInfo?.Wrapper.ToBytes() ?? Options.Data ?? Array.Empty<byte>();
		if (!SerializedImageUtilities.TryReplaceImage(current, SerializedTypeName, imageBytes, out var replaced, out error) || replaced is null)
			return false;
		Options.Data = replaced;
		Options.IsUnchanged = false;
		_dataHex = Convert.ToHexString(replaced);
		OnPropertyChanged(nameof(DataHex));
		RefreshSerializedState();
		OnPropertyChanged(nameof(SerializedImageBytes));
		OnPropertyChanged(nameof(ImagePreview));
		OnPropertyChanged(nameof(ReadOnlyReason));
		return true;
	}

	public bool ReplaceImageListFrameBytes(int index, byte[] imageBytes, out string? error)
	{
		error = null;
		if (_imageListDocument is null)
		{
			error = _serializedParseError ?? Localization.T("ImageListStreamer payload could not be parsed.");
			return false;
		}
		try
		{
			_imageListDocument.ReplaceFrameFromImageBytes(index, imageBytes);
			uint parsed = 0;
			var updated = _imageListDocument.ToBytes();
			Options.Data = updated;
			Options.IsUnchanged = false;
			_dataHex = Convert.ToHexString(updated);
			OnPropertyChanged(nameof(DataHex));
			RefreshSerializedState();
			OnPropertyChanged(nameof(ImageListFrames));
			OnPropertyChanged(nameof(ImagePreview));
			_ = parsed;
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	public bool AddImageListFrameBytes(byte[] imageBytes, out string? error)
	{
		error = null;
		if (_imageListDocument is null)
		{
			error = _serializedParseError ?? Localization.T("ImageListStreamer payload could not be parsed.");
			return false;
		}
		try
		{
			_imageListDocument.AddFrameFromImageBytes(imageBytes);
			var updated = _imageListDocument.ToBytes();
			Options.Data = updated;
			Options.IsUnchanged = false;
			_dataHex = Convert.ToHexString(updated);
			OnPropertyChanged(nameof(DataHex));
			RefreshSerializedState();
			OnPropertyChanged(nameof(ImageListFrames));
			OnPropertyChanged(nameof(ImagePreview));
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	public bool RemoveImageListFrame(int index, out string? error)
	{
		error = null;
		if (_imageListDocument is null)
		{
			error = _serializedParseError ?? Localization.T("ImageListStreamer payload could not be parsed.");
			return false;
		}
		try
		{
			_imageListDocument.RemoveFrame(index);
			var updated = _imageListDocument.ToBytes();
			Options.Data = updated;
			Options.IsUnchanged = false;
			_dataHex = Convert.ToHexString(updated);
			OnPropertyChanged(nameof(DataHex));
			RefreshSerializedState();
			OnPropertyChanged(nameof(ImageListFrames));
			OnPropertyChanged(nameof(ImagePreview));
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	public static Bitmap? CreateBitmapFromBgra(byte[] bgra, int width, int height)
	{
		try
		{
			if (bgra is null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
				return null;
			var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
			using (var fb = bitmap.Lock())
			{
				int rowBytes = width * 4;
				for (int y = 0; y < height; y++)
				{
					int src = y * rowBytes;
					Marshal.Copy(bgra, src, IntPtr.Add(fb.Address, y * fb.RowBytes), Math.Min(rowBytes, fb.RowBytes));
				}
			}
			return bitmap;
		}
		catch
		{
			return null;
		}
	}

	public Bitmap? GetImageListFramePreview(int index)
	{
		if (_imageListDocument is null || index < 0 || index >= _imageListDocument.FrameCount)
			return null;
		var frame = _imageListDocument.Frames[index];
		return CreateBitmapFromBgra(frame.Bgra, frame.Width, frame.Height);
	}

	public string? ValidationError { get => _error; private set => SetProperty(ref _error, value); }

	/// <summary>Image preview bytes, or null when the element is not an image.</summary>
	public byte[]? ImageBytes
	{
		get
		{
			if (Type is ResourceElementType.ByteArray or ResourceElementType.Stream)
			{
				if (TryParseHex(DataHex, out var bytes, out _) && bytes.Length > 0)
					return bytes;
			}
			else if (IsSerializedImage && _serializedImageInfo is not null)
			{
				return _serializedImageInfo.GetImageBytes();
			}
			return null;
		}
	}

	public Bitmap? ImagePreview
	{
		get
		{
			var bytes = ImageBytes;
			if (bytes is null || bytes.Length == 0)
				return null;
			try
			{
				return new Bitmap(new MemoryStream(bytes, writable: false));
			}
			catch
			{
				return null;
			}
		}
	}

	public override string ToString() => $"{Name} ({Type})";

	public bool TryCommit(out string? error)
	{
		error = null;
		_options.Name = string.IsNullOrWhiteSpace(Name) ? "element" : Name.Trim();
		_options.Type = Type;
		switch (Type)
		{
			case ResourceElementType.Null:
				_options.Value = null;
				_options.StringValue = null;
				_options.Data = null;
				break;
			case ResourceElementType.String:
				_options.StringValue = ValueText;
				break;
			case ResourceElementType.ByteArray:
			case ResourceElementType.Stream:
				if (!TryParseHex(DataHex, out var bytes, out var hexError))
				{
					error = hexError;
					ValidationError = error;
					return false;
				}
				_options.Data = bytes;
				break;
			case ResourceElementType.SerializedType:
				if (!TryParseHex(DataHex, out var serialized, out var serializedError))
				{
					error = serializedError;
					ValidationError = error;
					return false;
				}
				if (string.IsNullOrWhiteSpace(SerializedTypeName))
				{
					error = Localization.T("Serialized type name is required.");
					ValidationError = error;
					return false;
				}
				_options.TypeName = SerializedTypeName.Trim();
				_options.Data = serialized;
				_options.Format = (SerializationFormat)Math.Clamp(FormatIndex, 0, 3);
				break;
			default:
				if (!ResourceElementCodec.TryParseValue(Type, ValueText, out var value, out var valueError))
				{
					error = valueError;
					ValidationError = error;
					return false;
				}
				_options.Value = value;
				break;
		}
		ValidationError = null;
		return true;
	}

	public static bool TryParseHex(string? text, out byte[] bytes, out string? error)
	{
		bytes = Array.Empty<byte>();
		error = null;
		if (string.IsNullOrWhiteSpace(text))
			return true;
		var clean = new System.Text.StringBuilder();
		foreach (var token in text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '-' }, StringSplitOptions.RemoveEmptyEntries))
		{
			var t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token;
			foreach (var ch in t)
			{
				if (!Uri.IsHexDigit(ch))
				{
					error = string.Format(Localization.T("Invalid hexadecimal data near '{0}'."), token);
					return false;
				}
				clean.Append(ch);
			}
		}
		if (clean.Length % 2 != 0)
		{
			error = Localization.T("Hexadecimal data must contain an even number of digits.");
			return false;
		}
		bytes = Convert.FromHexString(clean.ToString());
		return true;
	}
}

/// <summary>
/// View model for editing all element kinds of an embedded .resources container. Create/edit/
/// delete is applied through <see cref="MetadataEditor"/> on a cloned module.
/// </summary>
public sealed class ResourceElementEditorViewModel : ObservableObject
{
	private readonly MetadataEditor _editor = new();
	private ResourceElementRowViewModel? _selected;
	private string _resourceName;
	private string? _error;
	private bool _rawFallback;
	private byte[]? _rawFallbackData;
	private string? _rawFallbackReason;

	public ResourceElementEditorViewModel(LoadedAssembly assembly, string? resourceName = null, string? newResourceName = null, ModuleDef? targetModule = null)
	{
		Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		TargetModule = targetModule ?? FindOwningModule(assembly, resourceName) ?? assembly.Module;
		ExistingResourceName = resourceName;
		_resourceName = newResourceName ?? resourceName ?? "my.resources";
		TypeNames = Enum.GetNames<ResourceElementType>();
		SerializationFormatNames = Enum.GetNames<SerializationFormat>();
		if (!string.IsNullOrEmpty(resourceName))
			LoadExisting(resourceName);
		else if (newResourceName is not null)
		{
			Elements.Add(CreateDefaultRow());
			SelectedElement = Elements[0];
		}
	}

	public LoadedAssembly Assembly { get; }
	/// <summary>Module that owns the resource being edited (manifest module or an additional netmodule).</summary>
	public ModuleDef TargetModule { get; }
	public string? ExistingResourceName { get; }
	public IReadOnlyList<string> TypeNames { get; }
	public IReadOnlyList<string> SerializationFormatNames { get; }
	public ObservableCollection<ResourceElementRowViewModel> Elements { get; } = new();

	public string ResourceName
	{
		get => _resourceName;
		set => SetProperty(ref _resourceName, value ?? string.Empty);
	}

	public bool CanRenameResource => ExistingResourceName is null;
	public bool IsRawFallback => _rawFallback;
	public byte[]? RawFallbackData => _rawFallbackData;
	public string? RawFallbackReason => _rawFallbackReason;
	public string RawFallbackHex => _rawFallbackData is null ? string.Empty : Convert.ToHexString(_rawFallbackData);
	public bool IsRawFallbackVisible => _rawFallback;

	public ResourceElementRowViewModel? SelectedElement
	{
		get => _selected;
		set
		{
			if (SetProperty(ref _selected, value))
			{
				OnPropertyChanged(nameof(HasSelection));
				OnPropertyChanged(nameof(CanDeleteSelected));
				OnPropertyChanged(nameof(SelectedImagePreview));
				OnPropertyChanged(nameof(SelectedReadOnlyReason));
				OnPropertyChanged(nameof(IsSelectedReadOnly));
				OnPropertyChanged(nameof(SelectedImageListFrames));
				Error = null;
			}
		}
	}

	public bool HasSelection => SelectedElement is not null;
	public bool CanDeleteSelected => SelectedElement is not null;
	public Bitmap? SelectedImagePreview => SelectedElement?.ImagePreview;
	public string SelectedReadOnlyReason => SelectedElement?.ReadOnlyReason ?? string.Empty;
	public bool IsSelectedReadOnly => SelectedElement?.IsReadOnlyElement == true;
	public string? Error { get => _error; set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
	public bool HasError => !string.IsNullOrEmpty(_error);

	private static ModuleDef? FindOwningModule(LoadedAssembly assembly, string? resourceName)
	{
		if (string.IsNullOrEmpty(resourceName))
			return null;
		return assembly.Modules.FirstOrDefault(m => m.Resources.Any(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal)))
			?? assembly.Modules.FirstOrDefault(m => m.Resources.Any(r => string.Equals(r.Name?.String, resourceName, StringComparison.OrdinalIgnoreCase)));
	}

	private void LoadExisting(string resourceName)
	{
		var read = MetadataEditor.ReadResourceElements(Assembly, resourceName, TargetModule);
		if (!read.Success)
		{
			_rawFallback = true;
			_rawFallbackReason = read.Error ?? Localization.T("The resource is not a valid .resources container.");
			var resource = TargetModule.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal))
				?? TargetModule.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.OrdinalIgnoreCase));
			if (resource is EmbeddedResource embedded)
				_rawFallbackData = embedded.CreateReader().ToArray();
			return;
		}
		foreach (var element in read.Elements)
			Elements.Add(new ResourceElementRowViewModel(element));
		SelectedElement = Elements.FirstOrDefault();
	}

	private ResourceElementRowViewModel CreateDefaultRow() => new(new ResourceElementOptions
	{
		Name = "String1",
		Type = ResourceElementType.String,
		StringValue = string.Empty,
		IsUnchanged = false,
	});

	public ResourceElementRowViewModel AddElement(ResourceElementType type = ResourceElementType.String)
	{
		if (IsRawFallback)
			throw new InvalidOperationException("The resource is not a valid .resources container.");
		var name = MakeUniqueName(type == ResourceElementType.String ? "String" : type.ToString());
		var options = new ResourceElementOptions
		{
			Name = name,
			Type = type,
			IsUnchanged = false,
		};
		if (type == ResourceElementType.String)
			options.StringValue = string.Empty;
		else if (type is ResourceElementType.ByteArray or ResourceElementType.Stream)
			options.Data = Array.Empty<byte>();
		else if (type == ResourceElementType.SerializedType)
		{
			options.TypeName = "System.Object";
			options.Data = Array.Empty<byte>();
			options.Format = SerializationFormat.BinaryFormatter;
		}
		else if (type == ResourceElementType.Null)
			options.Value = null;
		else
		{
			options.Value = type switch
			{
				ResourceElementType.Boolean => false,
				ResourceElementType.Char => '\0',
				ResourceElementType.DateTime => DateTime.MinValue,
				ResourceElementType.TimeSpan => TimeSpan.Zero,
				_ => Activator.CreateInstance(TypeFor(type))!,
			};
		}
		var row = new ResourceElementRowViewModel(options) { Name = name };
		Elements.Add(row);
		SelectedElement = row;
		return row;
	}

	private static Type TypeFor(ResourceElementType type) => type switch
	{
		ResourceElementType.Boolean => typeof(bool),
		ResourceElementType.Char => typeof(char),
		ResourceElementType.Byte => typeof(byte),
		ResourceElementType.SByte => typeof(sbyte),
		ResourceElementType.Int16 => typeof(short),
		ResourceElementType.UInt16 => typeof(ushort),
		ResourceElementType.Int32 => typeof(int),
		ResourceElementType.UInt32 => typeof(uint),
		ResourceElementType.Int64 => typeof(long),
		ResourceElementType.UInt64 => typeof(ulong),
		ResourceElementType.Single => typeof(float),
		ResourceElementType.Double => typeof(double),
		ResourceElementType.Decimal => typeof(decimal),
		ResourceElementType.DateTime => typeof(DateTime),
		ResourceElementType.TimeSpan => typeof(TimeSpan),
		_ => typeof(object),
	};

	private string MakeUniqueName(string baseName)
	{
		var existing = new HashSet<string>(Elements.Select(e => e.Name), StringComparer.Ordinal);
		for (int i = 1; ; i++)
		{
			var candidate = baseName + i.ToString(CultureInfo.InvariantCulture);
			if (!existing.Contains(candidate))
				return candidate;
		}
	}

	public void DeleteSelected()
	{
		if (SelectedElement is null)
			return;
		var index = Elements.IndexOf(SelectedElement);
		Elements.Remove(SelectedElement);
		SelectedElement = Elements.Count == 0 ? null : Elements[Math.Clamp(index, 0, Elements.Count - 1)];
	}

	public bool SetSelectedData(byte[] data, bool imageStream = true, string? name = null)
	{
		if (SelectedElement is null)
			return false;
		if (SelectedElement.IsImageListStreamer)
		{
			bool ok = SelectedElement.ImageListDocument is { FrameCount: > 0 }
				? SelectedElement.ReplaceImageListFrameBytes(0, data, out var replaceError)
				: SelectedElement.AddImageListFrameBytes(data, out replaceError);
			if (!ok)
				Error = replaceError;
			return ok;
		}
		if (SelectedElement.IsSerializedImage)
		{
			bool ok = SelectedElement.ReplaceSerializedImageBytes(data, out var replacementError);
			if (!ok)
				Error = replacementError;
			if (!string.IsNullOrWhiteSpace(name))
				SelectedElement.Name = name;
			OnPropertyChanged(nameof(SelectedImagePreview));
			return ok;
		}
		SelectedElement.SetType(imageStream ? ResourceElementType.Stream : ResourceElementType.ByteArray);
		SelectedElement.DataHex = Convert.ToHexString(data);
		if (!string.IsNullOrWhiteSpace(name))
			SelectedElement.Name = name;
		SelectedElement.Options.Data = data;
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public bool ReplaceSelectedImageListFrame(int index, byte[] imageBytes)
	{
		if (SelectedElement is null) return false;
		if (!SelectedElement.ReplaceImageListFrameBytes(index, imageBytes, out var err)) { Error = err; return false; }
		OnPropertyChanged(nameof(SelectedImageListFrames));
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public bool AddSelectedImageListFrame(byte[] imageBytes)
	{
		if (SelectedElement is null) return false;
		if (!SelectedElement.AddImageListFrameBytes(imageBytes, out var err)) { Error = err; return false; }
		OnPropertyChanged(nameof(SelectedImageListFrames));
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public bool RemoveSelectedImageListFrame(int index)
	{
		if (SelectedElement is null) return false;
		if (!SelectedElement.RemoveImageListFrame(index, out var err)) { Error = err; return false; }
		OnPropertyChanged(nameof(SelectedImageListFrames));
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public bool ReplaceSelectedSerializedImage(byte[] imageBytes)
	{
		if (SelectedElement is null) return false;
		if (!SelectedElement.ReplaceSerializedImageBytes(imageBytes, out var err)) { Error = err; return false; }
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public IReadOnlyList<ImageListFrame> SelectedImageListFrames => SelectedElement?.ImageListFrames ?? (IReadOnlyList<ImageListFrame>)Array.Empty<ImageListFrame>();
	public Bitmap? GetSelectedImageListFramePreview(int index) => SelectedElement?.GetImageListFramePreview(index);

	/// <summary>Loads an image file and applies it to the selected raw, serialized, or image list element.</summary>
	public async Task<bool> LoadImageFileAsync(string path, bool asStream = true)
	{
		if (!File.Exists(path))
		{
			Error = string.Format(Localization.T("File not found: {0}"), path);
			return false;
		}
		byte[] data;
		try { data = await File.ReadAllBytesAsync(path); }
		catch (Exception ex)
		{
			Error = ex.Message;
			return false;
		}
		if (SelectedElement is null)
			AddElement(asStream ? ResourceElementType.Stream : ResourceElementType.ByteArray);
		if (SelectedElement is not null && SelectedElement.IsImageListStreamer)
		{
			return SelectedElement.ImageListDocument is { FrameCount: > 0 }
				? AddSelectedImageListFrame(data)
				: ReplaceSelectedImageListFrame(0, data);
		}
		return SetSelectedData(data, asStream, Path.GetFileName(path));
	}

	public async Task<bool> ReplaceSelectedImageListFrameAsync(int index, string path)
	{
		if (!File.Exists(path)) { Error = string.Format(Localization.T("File not found: {0}"), path); return false; }
		try { return ReplaceSelectedImageListFrame(index, await File.ReadAllBytesAsync(path)); }
		catch (Exception ex) { Error = ex.Message; return false; }
	}

	public async Task<bool> AddSelectedImageListFrameAsync(string path)
	{
		if (!File.Exists(path)) { Error = string.Format(Localization.T("File not found: {0}"), path); return false; }
		try { return AddSelectedImageListFrame(await File.ReadAllBytesAsync(path)); }
		catch (Exception ex) { Error = ex.Message; return false; }
	}

	public async Task<bool> ReplaceSelectedSerializedImageAsync(string path)
	{
		if (!File.Exists(path)) { Error = string.Format(Localization.T("File not found: {0}"), path); return false; }
		try { return ReplaceSelectedSerializedImage(await File.ReadAllBytesAsync(path)); }
		catch (Exception ex) { Error = ex.Message; return false; }
	}

	public bool SetElementBytes(string elementName, byte[] data, ResourceElementType type = ResourceElementType.ByteArray)
	{
		var row = Elements.FirstOrDefault(e => string.Equals(e.Name, elementName, StringComparison.Ordinal));
		if (row is null)
		{
			row = AddElement(type);
			row.Name = elementName;
		}
		SelectedElement = row;
		return SetSelectedData(data, type == ResourceElementType.Stream, elementName);
	}

	public bool CommitSelected()
	{
		var errors = new List<string>();
		var names = new HashSet<string>(StringComparer.Ordinal);
		foreach (var row in Elements)
		{
			if (!row.TryCommit(out var error))
				errors.Add(string.Format(Localization.T("{0}: {1}"), row.Name, error));
			else if (!names.Add(row.Options.Name))
				errors.Add(string.Format(Localization.T("Duplicate element name '{0}'."), row.Options.Name));
		}
		if (errors.Count > 0)
		{
			Error = string.Join("; ", errors);
			return false;
		}
		Error = null;
		return true;
	}

	/// <summary>Applies element changes to the assembly through <see cref="MetadataEditor"/>.</summary>
	public MetadataEditResult Save()
	{
		if (IsRawFallback)
			return MetadataEditResult.Fail(RawFallbackReason ?? Localization.T("The resource cannot be parsed as .resources."));
		if (!CommitSelected())
			return MetadataEditResult.Fail(Error ?? Localization.T("Invalid resource elements."));
		var name = string.IsNullOrWhiteSpace(ResourceName) ? "my.resources" : ResourceName.Trim();
		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
			name += ".resources";
		if (ExistingResourceName is not null)
		{
			var result = _editor.SetResourceElements(Assembly, ExistingResourceName, Elements.Select(e => e.Options).ToList(), TargetModule);
			if (!result.Success)
				Error = result.Error;
			return result;
		}
		if (TargetModule.Resources.Any(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal)))
		{
			Error = string.Format(Localization.T("A resource named '{0}' already exists."), name);
			return MetadataEditResult.Fail(Error);
		}
		var create = _editor.CreateResource(Assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = name,
			Attributes = ManifestResourceAttributes.Public,
			Elements = Elements.Select(e => e.Options).ToList(),
		}, TargetModule);
		if (!create.Success)
			Error = create.Error;
		return create;
	}
}
