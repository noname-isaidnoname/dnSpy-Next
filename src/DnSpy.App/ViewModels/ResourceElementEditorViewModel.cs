using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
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

	public ResourceElementRowViewModel(ResourceElementOptions options)
	{
		_options = options.Clone();
		_name = _options.Name ?? string.Empty;
		_typeIndex = Math.Max(0, Array.IndexOf(TypeValues, _options.Type));
		_valueText = ResourceElementCodec.FormatValueText(_options);
		_dataHex = _options.Data is null ? string.Empty : Convert.ToHexString(_options.Data);
		_serializedTypeName = _options.TypeName ?? string.Empty;
		_formatIndex = (int)_options.Format;
	}

	public ResourceElementOptions Options => _options;
	public string Name { get => _name; set { if (SetProperty(ref _name, value ?? "")) _options.Name = _name; } }
	public int TypeIndex
	{
		get => _typeIndex;
		set
		{
			if (IsReadOnlyElement)
				return;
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
		set { if (!IsReadOnlyElement && SetProperty(ref _valueText, value ?? "")) { _options.IsUnchanged = false; } }
	}
	public string DataHex
	{
		get => _dataHex;
		set { if (!IsReadOnlyElement && SetProperty(ref _dataHex, value ?? "")) { _options.IsUnchanged = false; OnPropertyChanged(nameof(ImagePreview)); } }
	}
	public string SerializedTypeName
	{
		get => _serializedTypeName;
		set
		{
			if (IsReadOnlyElement)
				return;
			if (SetProperty(ref _serializedTypeName, value ?? ""))
			{
				_options.IsUnchanged = false;
				OnPropertyChanged(nameof(IsImageListStreamer));
				OnPropertyChanged(nameof(ReadOnlyReason));
			}
		}
	}
	public int FormatIndex
	{
		get => _formatIndex;
		set
		{
			if (IsReadOnlyElement)
				return;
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
	public bool IsImageLike =>
		IsRawBytes || (IsSerialized && !string.IsNullOrEmpty(SerializedTypeName) &&
			(SerializedTypeName.Contains("System.Drawing.Bitmap", StringComparison.Ordinal) ||
			 SerializedTypeName.Contains("System.Drawing.Image", StringComparison.Ordinal) ||
			 SerializedTypeName.Contains("System.Drawing.Icon", StringComparison.Ordinal)));
	public string ReadOnlyReason => IsImageListStreamer
		? ImageListStreamerSupport.ReadOnlyReason
		: IsSerialized && IsImageLike
			? "Serialized System.Drawing image payloads are preserved raw and shown read-only (no System.Drawing on this platform)."
			: string.Empty;
	public bool IsReadOnlyElement => IsImageListStreamer || (IsSerialized && IsImageLike);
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
					error = "Serialized type name is required.";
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
					error = $"Invalid hexadecimal data near '{token}'.";
					return false;
				}
				clean.Append(ch);
			}
		}
		if (clean.Length % 2 != 0)
		{
			error = "Hexadecimal data must contain an even number of digits.";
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

	public ResourceElementEditorViewModel(LoadedAssembly assembly, string? resourceName = null, string? newResourceName = null)
	{
		Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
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

	private void LoadExisting(string resourceName)
	{
		var read = MetadataEditor.ReadResourceElements(Assembly, resourceName);
		if (!read.Success)
		{
			_rawFallback = true;
			_rawFallbackReason = read.Error ?? "The resource is not a valid .resources container.";
			var resource = Assembly.Module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal));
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
		if (SelectedElement.IsReadOnlyElement)
		{
			Error = SelectedElement.ReadOnlyReason;
			return false;
		}
		SelectedElement.SetType(imageStream ? ResourceElementType.Stream : ResourceElementType.ByteArray);
		SelectedElement.DataHex = Convert.ToHexString(data);
		if (!string.IsNullOrWhiteSpace(name))
			SelectedElement.Name = name;
		SelectedElement.Options.Data = data;
		OnPropertyChanged(nameof(SelectedImagePreview));
		return true;
	}

	public async Task<bool> LoadImageFileAsync(string path, bool asStream = true)
	{
		if (!File.Exists(path))
		{
			Error = $"File not found: {path}";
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
		return SetSelectedData(data, asStream, Path.GetFileName(path));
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
				errors.Add($"{row.Name}: {error}");
			else if (!names.Add(row.Options.Name))
				errors.Add($"Duplicate element name '{row.Options.Name}'.");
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
			return MetadataEditResult.Fail(RawFallbackReason ?? "The resource cannot be parsed as .resources.");
		if (!CommitSelected())
			return MetadataEditResult.Fail(Error ?? "Invalid resource elements.");
		var name = string.IsNullOrWhiteSpace(ResourceName) ? "my.resources" : ResourceName.Trim();
		if (!name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
			name += ".resources";
		if (ExistingResourceName is not null)
		{
			var result = _editor.SetResourceElements(Assembly, ExistingResourceName, Elements.Select(e => e.Options).ToList());
			if (!result.Success)
				Error = result.Error;
			return result;
		}
		if (Assembly.Module.Resources.Any(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal)))
		{
			Error = $"A resource named '{name}' already exists.";
			return MetadataEditResult.Fail(Error);
		}
		var create = _editor.CreateResource(Assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = name,
			Attributes = ManifestResourceAttributes.Public,
			Elements = Elements.Select(e => e.Options).ToList(),
		});
		if (!create.Success)
			Error = create.Error;
		return create;
	}
}
