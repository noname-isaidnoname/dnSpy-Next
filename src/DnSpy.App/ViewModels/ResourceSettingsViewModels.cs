using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet.Resources;

namespace DnSpy.App.ViewModels;

/// <summary>Generic resource element settings view model (baseline ResourceElementDlg).</summary>
public sealed class ResourceElementSettingsViewModel : ObservableObject
{
	private readonly ResourceElementOptions _original;
	private ResourceElementRowViewModel _row;

	public ResourceElementSettingsViewModel(ResourceElementOptions original)
	{
		_original = original.Clone();
		_row = new ResourceElementRowViewModel(original);
		TypeNames = Enum.GetNames<ResourceElementType>();
		SerializationFormatNames = Enum.GetNames<SerializationFormat>();
	}

	public IReadOnlyList<string> TypeNames { get; }
	public IReadOnlyList<string> SerializationFormatNames { get; }
	/// <summary>Baseline disables changing the type of an existing element in the settings dialog.</summary>
	public bool CanChangeType => false;
	public ResourceElementRowViewModel Row => _row;
	public string Name { get => _row.Name; set { _row.Name = value ?? string.Empty; OnPropertyChanged(); } }
	public int TypeIndex { get => _row.TypeIndex; set { _row.TypeIndex = value; OnPropertyChanged(); } }
	public string ValueText { get => _row.ValueText; set { _row.ValueText = value ?? string.Empty; OnPropertyChanged(); } }
	public string DataHex { get => _row.DataHex; set { _row.DataHex = value ?? string.Empty; OnPropertyChanged(); } }
	public string SerializedTypeName { get => _row.SerializedTypeName; set { _row.SerializedTypeName = value ?? string.Empty; OnPropertyChanged(); } }
	public int FormatIndex { get => _row.FormatIndex; set { _row.FormatIndex = value; OnPropertyChanged(); } }
	public bool IsString => _row.IsString;
	public bool IsRawBytes => _row.IsRawBytes;
	public bool IsSerialized => _row.IsSerialized;
	public bool IsPrimitive => _row.IsPrimitive;
	public string DataString => string.Format(Localization.T("{0} bytes"), _row.Options.Data?.Length ?? 0);

	/// <summary>Restores the dialog fields to the element snapshot captured when the dialog opened.</summary>
	public void Reset()
	{
		_row = new ResourceElementRowViewModel(_original);
		OnPropertyChanged(nameof(Row));
		OnPropertyChanged(nameof(Name));
		OnPropertyChanged(nameof(TypeIndex));
		OnPropertyChanged(nameof(Type));
		OnPropertyChanged(nameof(ValueText));
		OnPropertyChanged(nameof(DataHex));
		OnPropertyChanged(nameof(SerializedTypeName));
		OnPropertyChanged(nameof(FormatIndex));
		OnPropertyChanged(nameof(IsString));
		OnPropertyChanged(nameof(IsRawBytes));
		OnPropertyChanged(nameof(IsSerialized));
		OnPropertyChanged(nameof(IsPrimitive));
		OnPropertyChanged(nameof(DataString));
		OnPropertyChanged(nameof(ValidationError));
	}

	public ResourceElementOptions? BuildOptions(out string? error)
	{
		error = null;
		if (string.IsNullOrWhiteSpace(Name))
		{
			error = Localization.T("Element name is required.");
			return null;
		}
		var options = _original.Clone();
		if (!CanChangeType)
			_row.SetType(_original.Type);
		if (!_row.TryCommit(out var commitError))
		{
			error = commitError;
			return null;
		}
		options = _row.Options.Clone();
		options.IsUnchanged = false;
		var validation = ResourceOperations.ValidateElementUpdate(_original, options);
		if (!string.IsNullOrEmpty(validation))
		{
			error = validation;
			return null;
		}
		return options;
	}

	public string? ValidationError { get => _row.ValidationError; }
}

/// <summary>Image resource element settings view model (baseline ImageResourceElementDlg).</summary>
public sealed class ImageResourceElementSettingsViewModel : ObservableObject
{
	private readonly ResourceElementOptions _original;
	private bool _isSerialized;
	private byte[]? _data;
	private string _name = string.Empty;
	private string? _error;
	private Bitmap? _preview;

	public ImageResourceElementSettingsViewModel(ResourceElementOptions original)
	{
		_original = original.Clone();
		LoadOriginal();
	}

	private void LoadOriginal()
	{
		_name = _original.Name ?? string.Empty;
		_error = null;
		_data = null;
		if (ResourceOperations.IsSerializedImageElement(_original))
		{
			_isSerialized = true;
			if (SerializedImageUtilities.TryGetImageData(_original.TypeName, _original.Data ?? Array.Empty<byte>(), _original.Format, out var image, out var err) && image is not null)
				_data = image;
			else
				_error = err ?? Localization.T("The resource data is not a serialized image.");
		}
		else
		{
			_isSerialized = false;
			_data = _original.Data is null ? Array.Empty<byte>() : (byte[])_original.Data.Clone();
		}
		RefreshPreview();
	}

	/// <summary>Restores the dialog fields to the image snapshot captured when the dialog opened.</summary>
	public void Reset()
	{
		LoadOriginal();
		OnPropertyChanged(nameof(Name));
		OnPropertyChanged(nameof(Data));
		OnPropertyChanged(nameof(DataString));
		OnPropertyChanged(nameof(DataHex));
		OnPropertyChanged(nameof(IsIcon));
		OnPropertyChanged(nameof(DisplayError));
		OnPropertyChanged(nameof(Error));
	}

	public bool IsSerializedImage => _isSerialized;
	public bool IsIcon => _data is { Length: >= 4 } && BitConverter.ToUInt32(_data, 0) == 0x00010000;
	public string Name { get => _name; set { if (SetProperty(ref _name, value ?? string.Empty)) OnPropertyChanged(nameof(DisplayError)); } }
	public byte[]? Data
	{
		get => _data;
		set
		{
			if (SetProperty(ref _data, value))
			{
				OnPropertyChanged(nameof(DataString));
				OnPropertyChanged(nameof(DisplayError));
				RefreshPreview();
			}
		}
	}
	public string DataString => string.Format(Localization.T("{0} bytes"), _data?.Length ?? 0);
	public string DataHex => _data is null ? string.Empty : Convert.ToHexString(_data);
	public Bitmap? Preview => _preview;
	public string? Error { get => _error; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(DisplayError)); } }
	public string? DisplayError => !string.IsNullOrEmpty(_error) ? _error : null;

	public bool SetImageBytes(byte[] data)
	{
		if (!SimpleImageCodec.IsRecognizedImage(data, out var err))
		{
			Error = string.Format(Localization.T("New data must be an image. Error: {0}"), err ?? Localization.T("not an image"));
			return false;
		}
		Error = null;
		Data = data;
		return true;
	}

	private void RefreshPreview()
	{
		_preview = null;
		if (_data is { Length: > 0 })
		{
			try { _preview = new Bitmap(new MemoryStream(_data, writable: false)); }
			catch { _preview = null; }
		}
		OnPropertyChanged(nameof(Preview));
	}

	public ResourceElementOptions? BuildOptions(out string? error)
	{
		error = null;
		var name = string.IsNullOrWhiteSpace(Name) ? _original.Name : Name.Trim();
		if (_data is null || _data.Length == 0)
		{
			error = Localization.T("New data must be an image.");
			return null;
		}
		ResourceElementOptions options;
		if (_isSerialized)
		{
			options = SerializeImage(_data, _original.Format, name);
		}
		else
		{
			options = _original.Clone();
			options.Name = name;
			options.Data = (byte[])_data.Clone();
			options.IsUnchanged = false;
		}
		var validation = ResourceOperations.ValidateElementUpdate(_original, options);
		if (!string.IsNullOrEmpty(validation))
		{
			error = validation;
			return null;
		}
		return options;
	}

	public static ResourceElementOptions SerializeImage(byte[] imageData, SerializationFormat format, string name)
	{
		bool isIcon = imageData.Length >= 4 && BitConverter.ToUInt32(imageData, 0) == 0x00010000;
		var data = SerializedImageUtilities.SerializeImage(imageData, format);
		var typeName = isIcon
			? SerializedImageUtilities.IconTypeName + ", " + SerializedImageUtilities.SystemDrawingAssemblyName
			: SerializedImageUtilities.BitmapTypeName + ", " + SerializedImageUtilities.SystemDrawingAssemblyName;
		return new ResourceElementOptions
		{
			Name = name,
			Type = ResourceElementType.SerializedType,
			TypeName = typeName,
			Data = data,
			Format = format,
			IsUnchanged = false,
		};
	}
}

/// <summary>One source image row in the ImageListStreamer dialog.</summary>
public sealed class ImageListSourceItemViewModel : ObservableObject
{
	public ImageListSourceItemViewModel(byte[] imageFileBytes)
	{
		if (!SimpleImageCodec.TryDecode(imageFileBytes, out int w, out int h, out var bgra, out var err))
			throw new InvalidDataException(err ?? Localization.T("Could not decode image."));
		ImageFileBytes = imageFileBytes;
		Width = w;
		Height = h;
		Bgra = bgra;
		Preview = ResourceElementRowViewModel.CreateBitmapFromBgra(bgra, w, h);
	}

	public ImageListSourceItemViewModel(byte[] bgra, int width, int height)
	{
		Bgra = (byte[])bgra.Clone();
		Width = width;
		Height = height;
		ImageFileBytes = Array.Empty<byte>();
		Preview = ResourceElementRowViewModel.CreateBitmapFromBgra(bgra, width, height);
	}

	public byte[] ImageFileBytes { get; }
	public byte[] Bgra { get; }
	public int Width { get; }
	public int Height { get; }
	public Bitmap? Preview { get; }
	public string Info => $"{Width}×{Height}";
}

/// <summary>View model for creating/editing ImageListStreamer resource elements (baseline ImageListVM).</summary>
public sealed class ImageListSettingsViewModel : ObservableObject
{
	public static readonly int[] ColorDepths = { 4, 8, 16, 24, 32 };
	public static readonly string[] ColorDepthNames = { "4-bit", "8-bit", "16-bit", "24-bit", "32-bit" };

	private readonly ResourceElementOptions? _original;
	private string _name;
	private int _colorDepthIndex;
	private string _widthText = "16";
	private string _heightText = "16";
	private string _transparentColorText = Localization.T("Transparent");
	private string? _loadError;

	public ImageListSettingsViewModel(string name = "my.ImageStream", ResourceElementOptions? original = null)
	{
		_original = original?.Clone();
		_name = original?.Name ?? name;
		ColorDepthIndex = 4;
		WidthText = "16";
		HeightText = "16";
		TransparentColorText = Localization.T("Transparent");
		if (original is not null)
			LoadFrom(original);
	}

	public IReadOnlyList<string> ColorDepthItems => ColorDepthNames;
	public ObservableCollection<ImageListSourceItemViewModel> Images { get; } = new();
	public IReadOnlyList<string>? ValidationErrors => string.IsNullOrEmpty(Error) ? null : new[] { Error };

	public string Name
	{
		get => _name;
		set { if (SetProperty(ref _name, value ?? string.Empty)) OnPropertyChanged(nameof(Error)); }
	}
	public int ColorDepthIndex
	{
		get => _colorDepthIndex;
		set { if (SetProperty(ref _colorDepthIndex, Math.Clamp(value, 0, ColorDepths.Length - 1))) { OnPropertyChanged(nameof(ColorDepth)); OnPropertyChanged(nameof(Error)); } }
	}
	public int ColorDepth => ColorDepths[Math.Clamp(_colorDepthIndex, 0, ColorDepths.Length - 1)];
	public string WidthText
	{
		get => _widthText;
		set { if (SetProperty(ref _widthText, value ?? string.Empty)) OnPropertyChanged(nameof(Error)); }
	}
	public string HeightText
	{
		get => _heightText;
		set { if (SetProperty(ref _heightText, value ?? string.Empty)) OnPropertyChanged(nameof(Error)); }
	}
	public string TransparentColorText
	{
		get => _transparentColorText;
		set { if (SetProperty(ref _transparentColorText, value ?? string.Empty)) OnPropertyChanged(nameof(Error)); }
	}
	public int ImageWidth => TryParseDimension(WidthText, out var w) ? w : 0;
	public int ImageHeight => TryParseDimension(HeightText, out var h) ? h : 0;

	public string? Error
	{
		get
		{
			if (Images.Count == 0)
				return Localization.T("It's not possible to create an empty image list");
			if (!TryParseDimension(WidthText, out _))
				return Localization.T("Invalid width (must be 1..256)");
			if (!TryParseDimension(HeightText, out _))
				return Localization.T("Invalid height (must be 1..256)");
			if (!TryParseColor(TransparentColorText, out _))
				return Localization.T("Invalid transparent color");
			if (_loadError is not null)
				return _loadError;
			return null;
		}
	}

	public bool HasError => Error is not null;
	public bool CanSave => !HasError;

	private static bool TryParseDimension(string? text, out int value)
	{
		if (!int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
			return false;
		return value is >= 1 and <= 256;
	}

	public static bool TryParseColor(string? text, out uint argb)
	{
		argb = 0x00FFFFFF;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		var t = text!.Trim();
		if (string.Equals(t, "Transparent", StringComparison.OrdinalIgnoreCase) || string.Equals(t, Localization.T("Transparent"), StringComparison.OrdinalIgnoreCase))
		{
			argb = 0x00FFFFFF;
			return true;
		}
		if (Color.TryParse(t, out var color))
		{
			argb = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
			return true;
		}
		return false;
	}

	public static string FormatColor(uint argb)
	{
		if ((argb & 0x00FFFFFF) == 0x00FFFFFF && (argb >> 24) == 0)
			return Localization.T("Transparent");
		if (argb == 0xFFFFFFFF)
			return Localization.T("Transparent");
		var color = Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
		return color.A == 255
			? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
			: $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
	}

	private void LoadFrom(ResourceElementOptions original)
	{
		if (!ImageListStreamerCodec.TryGetSerializedData(original.Data ?? Array.Empty<byte>(), original.TypeName, out var inner, out _) ||
			inner is null || !ImageListStreamerCodec.TryParse(original.Data ?? Array.Empty<byte>(), out var doc, out _) || doc is null)
		{
			_loadError = Localization.T("The ImageListStreamer data could not be parsed.");
			return;
		}
		WidthText = doc.ImageWidth.ToString(CultureInfo.InvariantCulture);
		HeightText = doc.ImageHeight.ToString(CultureInfo.InvariantCulture);
		ColorDepthIndex = Array.IndexOf(ColorDepths, doc.ColorDepth);
		if (ColorDepthIndex < 0) ColorDepthIndex = 4;
		TransparentColorText = FormatColor(doc.BackgroundColor);
		foreach (var frame in doc.Frames)
			Images.Add(new ImageListSourceItemViewModel(frame.Bgra, frame.Width, frame.Height));
	}

	public void AddImageFile(string path)
	{
		var bytes = File.ReadAllBytes(path);
		Images.Add(new ImageListSourceItemViewModel(bytes));
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(CanSave));
	}

	public void AddImageFileBytes(byte[] bytes)
	{
		Images.Add(new ImageListSourceItemViewModel(bytes));
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(CanSave));
	}

	public void RemoveImageAt(int index)
	{
		if (index < 0 || index >= Images.Count)
			return;
		Images.RemoveAt(index);
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(CanSave));
	}

	public void MoveImage(int index, int delta)
	{
		int next = index + delta;
		if (index < 0 || index >= Images.Count || next < 0 || next >= Images.Count)
			return;
		Images.Move(index, next);
	}

	public void Reset()
	{
		var fresh = _original is not null
			? new ImageListSettingsViewModel(_original.Name ?? _name, _original)
			: new ImageListSettingsViewModel(_name);
		Name = fresh.Name;
		WidthText = fresh.WidthText;
		HeightText = fresh.HeightText;
		TransparentColorText = fresh.TransparentColorText;
		ColorDepthIndex = fresh.ColorDepthIndex;
		Images.Clear();
		foreach (var item in fresh.Images)
			Images.Add(item);
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(CanSave));
	}

	public ResourceElementOptions? BuildOptions(out string? error)
	{
		error = Error;
		if (error is not null)
			return null;
		if (!TryParseColor(TransparentColorText, out var background))
		{
			error = Localization.T("Invalid transparent color");
			return null;
		}
		if (!TryParseDimension(WidthText, out int width) || !TryParseDimension(HeightText, out int height))
		{
			error = Localization.T("Invalid image size");
			return null;
		}
		if (Images.Count == 0)
		{
			error = Localization.T("It's not possible to create an empty image list");
			return null;
		}
		try
		{
			var name = string.IsNullOrWhiteSpace(Name) ? "my.ImageStream" : Name.Trim();
			var options = ImageListStreamerCodec.CreateResourceElementOptionsFromFrames(name, width, height, ColorDepth, background,
				Images.Select(i => (i.Bgra, i.Width, i.Height)), compressed: false);
			if (_original is not null)
			{
				var validation = ResourceOperations.ValidateElementUpdate(_original, options);
				if (!string.IsNullOrEmpty(validation))
				{
					error = validation;
					return null;
				}
			}
			return options;
		}
		catch (Exception ex)
		{
			error = string.Format(Localization.T("Couldn't serialize the images. Error: {0}"), ex.Message);
			return null;
		}
	}
}
