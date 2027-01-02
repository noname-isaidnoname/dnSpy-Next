using System.Globalization;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace DnSpy.Core;

/// <summary>Resource element kind matching dnlib's <see cref="ResourceTypeCode"/> values.</summary>
public enum ResourceElementType
{
	Null = ResourceTypeCode.Null,
	String = ResourceTypeCode.String,
	Boolean = ResourceTypeCode.Boolean,
	Char = ResourceTypeCode.Char,
	Byte = ResourceTypeCode.Byte,
	SByte = ResourceTypeCode.SByte,
	Int16 = ResourceTypeCode.Int16,
	UInt16 = ResourceTypeCode.UInt16,
	Int32 = ResourceTypeCode.Int32,
	UInt32 = ResourceTypeCode.UInt32,
	Int64 = ResourceTypeCode.Int64,
	UInt64 = ResourceTypeCode.UInt64,
	Single = ResourceTypeCode.Single,
	Double = ResourceTypeCode.Double,
	Decimal = ResourceTypeCode.Decimal,
	DateTime = ResourceTypeCode.DateTime,
	TimeSpan = ResourceTypeCode.TimeSpan,
	ByteArray = ResourceTypeCode.ByteArray,
	Stream = ResourceTypeCode.Stream,
	SerializedType = ResourceTypeCode.UserTypes,
}

/// <summary>Options describing one element of an embedded .resources container.</summary>
public sealed class ResourceElementOptions
{
	public string Name { get; set; } = "";
	public ResourceElementType Type { get; set; }
	public string? StringValue { get; set; }
	/// <summary>Typed primitive value (bool, char, integral types, float, double, decimal, DateTime, TimeSpan).</summary>
	public object? Value { get; set; }
	/// <summary>Raw bytes for ByteArray/Stream elements or serialized payload for SerializedType elements.</summary>
	public byte[]? Data { get; set; }
	/// <summary>Assembly-qualified type name for <see cref="ResourceElementType.SerializedType"/>.</summary>
	public string? TypeName { get; set; }
	/// <summary>Serialization format for <see cref="ResourceElementType.SerializedType"/>.</summary>
	public SerializationFormat Format { get; set; } = SerializationFormat.BinaryFormatter;
	/// <summary>True when the element comes straight from a read operation and was not edited.</summary>
	public bool IsUnchanged { get; set; }
	/// <summary>Optional dnlib resource data supplied directly (baseline ResourceElementOptions shape).</summary>
	public IResourceData? ResourceData { get; set; }

	/// <summary>Copies this element into an existing dnlib <see cref="ResourceElement"/>.</summary>
	public ResourceElement CopyTo(ResourceElement other)
	{
		ArgumentNullException.ThrowIfNull(other);
		other.Name = Name;
		other.ResourceData = ResourceElementCodec.ToResourceElement(this).ResourceData;
		return other;
	}

	/// <summary>Creates a new dnlib <see cref="ResourceElement"/> from these options.</summary>
	public ResourceElement Create() => CopyTo(new ResourceElement());

	public ResourceElementOptions Clone() => new()
	{
		Name = Name,
		Type = Type,
		StringValue = StringValue,
		Value = Value,
		Data = Data is null ? null : (byte[])Data.Clone(),
		TypeName = TypeName,
		Format = Format,
		IsUnchanged = IsUnchanged,
		ResourceData = ResourceData,
	};
}

/// <summary>Result of reading a .resources byte stream into editable elements.</summary>
public sealed record ResourceElementReadResult(
	bool Success,
	ResourceElementSet? Set,
	IReadOnlyList<ResourceElementOptions> Elements,
	string? Error = null);

/// <summary>
/// Cross-platform reader/writer for .resources containers using dnlib's ResourceReader and
/// ResourceWriter. Malformed streams report an error so callers can fall back to raw bytes.
/// </summary>
public static class ResourceElementCodec
{
	public static ResourceElementReadResult Read(ModuleDef? module, byte[] data, string? resourceName = null)
	{
		if (data is null || data.Length == 0)
			return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(), "Resource data is empty.");
		try
		{
			using var stream = new MemoryStream(data, writable: false);
			return Read(module, stream, resourceName);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(), ex.Message);
		}
	}

	public static ResourceElementReadResult Read(ModuleDef? module, Stream stream, string? resourceName = null)
	{
		ArgumentNullException.ThrowIfNull(stream);
		var bytes = ReadAllBytes(stream);
		if (bytes.Length == 0)
			return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(), "Resource data is empty.");
		try
		{
			var embedded = new EmbeddedResource(resourceName ?? "resource.resources", bytes, ManifestResourceAttributes.Public);
			var reader = embedded.CreateReader();
			if (!dnlib.DotNet.Resources.ResourceReader.CouldBeResourcesFile(reader))
				return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(), "Resource is not a .resources container.");
			ResourceElementSet set;
			// ResourceReader.Read needs a module for ResourceManager type names. When no module is
			// available, synthesize a tiny module.
			if (module is null)
			{
				using var temp = new ModuleDefUser("resource-reader-temp");
				temp.Context = new ModuleContext(new AssemblyResolver());
				reader.Position = 0;
				set = dnlib.DotNet.Resources.ResourceReader.Read(temp, reader);
			}
			else
			{
				reader.Position = 0;
				set = dnlib.DotNet.Resources.ResourceReader.Read(module, reader);
			}
			var elements = set.ResourceElements.Select(ToOptions).ToList();
			return new ResourceElementReadResult(true, set, elements);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(), ex.Message);
		}
	}

	public static bool IsResourcesContainer(byte[] data)
	{
		if (data is null || data.Length < 16)
			return false;
		try
		{
			var embedded = new EmbeddedResource("probe.resources", data, ManifestResourceAttributes.Public);
			return dnlib.DotNet.Resources.ResourceReader.CouldBeResourcesFile(embedded.CreateReader());
		}
		catch
		{
			return false;
		}
	}

	public static ResourceElementOptions ToOptions(ResourceElement element)
	{
		var options = new ResourceElementOptions
		{
			Name = element.Name ?? string.Empty,
			IsUnchanged = true,
			ResourceData = element.ResourceData,
		};
		switch (element.ResourceData)
		{
			case BuiltInResourceData builtIn:
			{
				options.Type = ToResourceElementType(builtIn.Code);
				switch (builtIn.Code)
				{
					case ResourceTypeCode.Null:
						options.Value = null;
						break;
					case ResourceTypeCode.String:
						options.StringValue = builtIn.Data as string ?? string.Empty;
						break;
					case ResourceTypeCode.ByteArray:
					case ResourceTypeCode.Stream:
						options.Data = builtIn.Data as byte[] ?? Array.Empty<byte>();
						break;
					default:
						options.Value = builtIn.Data;
						break;
				}
				break;
			}
			case BinaryResourceData binary:
			{
				options.Type = ResourceElementType.SerializedType;
				options.TypeName = binary.TypeName;
				options.Data = binary.Data is null ? Array.Empty<byte>() : (byte[])binary.Data.Clone();
				options.Format = binary.Format;
				break;
			}
			default:
				options.Type = ResourceElementType.Null;
				break;
		}
		return options;
	}

	public static ResourceElement ToResourceElement(ResourceElementOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var name = options.Name ?? string.Empty;
		IResourceData data;
		if (options.ResourceData is not null && options.Type == ResourceElementType.Null && options.Value is null && options.Data is null && options.StringValue is null)
		{
			return new ResourceElement { Name = name, ResourceData = options.ResourceData };
		}
		if (options.Type == ResourceElementType.SerializedType)
		{
			var typeName = string.IsNullOrWhiteSpace(options.TypeName) ? "System.Object" : options.TypeName!;
			// BinaryResourceData requires a non-null byte array.
			data = new BinaryResourceData(new UserResourceType(typeName, ResourceTypeCode.UserTypes),
				options.Data is null ? Array.Empty<byte>() : options.Data, options.Format);
		}
		else
		{
			var code = (ResourceTypeCode)(int)options.Type;
			object? value = options.Type switch
			{
				ResourceElementType.Null => null,
				ResourceElementType.String => options.StringValue ?? string.Empty,
				ResourceElementType.ByteArray => options.Data is null ? Array.Empty<byte>() : ClampBytes(options.Data),
				ResourceElementType.Stream => options.Data is null ? Array.Empty<byte>() : ClampBytes(options.Data),
				ResourceElementType.Boolean => ToBoolean(options.Value),
				ResourceElementType.Char => ToChar(options.Value),
				ResourceElementType.Byte => ToByte(options.Value),
				ResourceElementType.SByte => ToSByte(options.Value),
				ResourceElementType.Int16 => ToInt16(options.Value),
				ResourceElementType.UInt16 => ToUInt16(options.Value),
				ResourceElementType.Int32 => ToInt32(options.Value),
				ResourceElementType.UInt32 => ToUInt32(options.Value),
				ResourceElementType.Int64 => ToInt64(options.Value),
				ResourceElementType.UInt64 => ToUInt64(options.Value),
				ResourceElementType.Single => ToSingle(options.Value),
				ResourceElementType.Double => ToDouble(options.Value),
				ResourceElementType.Decimal => ToDecimal(options.Value),
				ResourceElementType.DateTime => ToDateTime(options.Value),
				ResourceElementType.TimeSpan => ToTimeSpan(options.Value),
				_ => options.Value,
			};
			data = new BuiltInResourceData(code, value);
		}
		return new ResourceElement { Name = name, ResourceData = data };
	}

	public static ResourceElementSet CreateSet(ModuleDef module, IEnumerable<ResourceElementOptions> elements)
	{
		ArgumentNullException.ThrowIfNull(module);
		var set = ResourceElementSet.CreateForResourceReader(module);
		foreach (var options in elements)
			set.Add(ToResourceElement(options));
		return set;
	}

	/// <summary>Writes elements as .resources bytes using dnlib's ResourceWriter.</summary>
	public static byte[] Write(ModuleDef module, IEnumerable<ResourceElementOptions> elements)
	{
		ArgumentNullException.ThrowIfNull(module);
		var set = CreateSet(module, elements);
		using var stream = new MemoryStream();
		dnlib.DotNet.Resources.ResourceWriter.Write(module, stream, set);
		return stream.ToArray();
	}

	/// <summary>
	/// Writes elements but returns <paramref name="originalBytes"/> byte-for-byte when the element
	/// list is semantically identical to <paramref name="original"/>.
	/// </summary>
	public static byte[] WritePreservingUnchanged(ModuleDef module, byte[] originalBytes, ResourceElementSet? original,
		IReadOnlyList<ResourceElementOptions> elements)
	{
		if (original is not null && IsEquivalent(original, elements))
			return originalBytes;
		return Write(module, elements);
	}

	public static bool IsEquivalent(ResourceElementSet set, IReadOnlyList<ResourceElementOptions> elements)
	{
		var original = set.ResourceElements.ToList();
		if (original.Count != elements.Count)
			return false;
		for (var i = 0; i < original.Count; i++)
		{
			if (!IsEquivalent(original[i], elements[i]))
				return false;
		}
		return true;
	}

	public static bool IsEquivalent(ResourceElement existing, ResourceElementOptions options)
	{
		if (!string.Equals(existing.Name ?? string.Empty, options.Name ?? string.Empty, StringComparison.Ordinal))
			return false;
		if (existing.ResourceData is BuiltInResourceData builtIn)
		{
			if (options.IsUnchanged)
				return true;
			if ((int)builtIn.Code != (int)options.Type)
				return false;
			return builtIn.Code switch
			{
				ResourceTypeCode.Null => true,
				ResourceTypeCode.String => string.Equals(builtIn.Data as string ?? string.Empty, options.StringValue ?? string.Empty, StringComparison.Ordinal),
				ResourceTypeCode.ByteArray or ResourceTypeCode.Stream => BytesEqual(builtIn.Data as byte[] ?? Array.Empty<byte>(), options.Data ?? Array.Empty<byte>()),
				_ => ValuesEqual(builtIn.Data, options.Value),
			};
		}
		if (existing.ResourceData is BinaryResourceData binary)
		{
			if (options.IsUnchanged)
				return true;
			if (options.Type != ResourceElementType.SerializedType)
				return false;
			if (!string.Equals(binary.TypeName ?? string.Empty, options.TypeName ?? string.Empty, StringComparison.Ordinal))
				return false;
			if (binary.Format != options.Format)
				return false;
			return BytesEqual(binary.Data ?? Array.Empty<byte>(), options.Data ?? Array.Empty<byte>());
		}
		return false;
	}

	public static ResourceElementType ToResourceElementType(ResourceTypeCode code) =>
		code >= ResourceTypeCode.UserTypes ? ResourceElementType.SerializedType : (ResourceElementType)(int)code;

	/// <summary>Formats a primitive/resource value for editing UI text.</summary>
	public static string FormatValueText(ResourceElementOptions options)
	{
		if (options.Type == ResourceElementType.String)
			return options.StringValue ?? string.Empty;
		if (options.Type == ResourceElementType.SerializedType)
			return options.Data is null ? string.Empty : Convert.ToHexString(options.Data);
		if (options.Type is ResourceElementType.ByteArray or ResourceElementType.Stream)
			return options.Data is null ? string.Empty : Convert.ToHexString(options.Data);
		if (options.Value is null)
			return string.Empty;
		if (options.Type == ResourceElementType.Char)
			return ((char)options.Value).ToString();
		if (options.Type == ResourceElementType.DateTime)
			return ((DateTime)options.Value).ToString("O", CultureInfo.InvariantCulture);
		if (options.Type == ResourceElementType.TimeSpan)
			return ((TimeSpan)options.Value).ToString("c", CultureInfo.InvariantCulture);
		if (options.Value is IFormattable f)
			return f.ToString(null, CultureInfo.InvariantCulture);
		return options.Value.ToString() ?? string.Empty;
	}

	/// <summary>Parses UI text into the typed <see cref="ResourceElementOptions.Value"/> field.</summary>
	public static bool TryParseValue(ResourceElementType type, string? text, out object? value, out string? error)
	{
		value = null;
		error = null;
		text ??= string.Empty;
		try
		{
			switch (type)
			{
				case ResourceElementType.Null:
					return true;
				case ResourceElementType.String:
					value = text;
					return true;
				case ResourceElementType.Boolean:
					if (!bool.TryParse(text.Trim(), out var b)) { error = "Invalid Boolean value."; return false; }
					value = b;
					return true;
				case ResourceElementType.Char:
					if (text.Length != 1) { error = "Char value must be exactly one character."; return false; }
					value = text[0];
					return true;
				case ResourceElementType.Byte:
					if (!byte.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var by)) { error = "Invalid Byte value."; return false; }
					value = by;
					return true;
				case ResourceElementType.SByte:
					if (!sbyte.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sb)) { error = "Invalid SByte value."; return false; }
					value = sb;
					return true;
				case ResourceElementType.Int16:
					if (!short.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i16)) { error = "Invalid Int16 value."; return false; }
					value = i16;
					return true;
				case ResourceElementType.UInt16:
					if (!ushort.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u16)) { error = "Invalid UInt16 value."; return false; }
					value = u16;
					return true;
				case ResourceElementType.Int32:
					if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i32)) { error = "Invalid Int32 value."; return false; }
					value = i32;
					return true;
				case ResourceElementType.UInt32:
					if (!uint.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u32)) { error = "Invalid UInt32 value."; return false; }
					value = u32;
					return true;
				case ResourceElementType.Int64:
					if (!long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i64)) { error = "Invalid Int64 value."; return false; }
					value = i64;
					return true;
				case ResourceElementType.UInt64:
					if (!ulong.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u64)) { error = "Invalid UInt64 value."; return false; }
					value = u64;
					return true;
				case ResourceElementType.Single:
					if (!float.TryParse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var f)) { error = "Invalid Single value."; return false; }
					value = f;
					return true;
				case ResourceElementType.Double:
					if (!double.TryParse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d)) { error = "Invalid Double value."; return false; }
					value = d;
					return true;
				case ResourceElementType.Decimal:
					if (!decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var dec)) { error = "Invalid Decimal value."; return false; }
					value = dec;
					return true;
				case ResourceElementType.DateTime:
					if (!DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)) { error = "Invalid DateTime value."; return false; }
					value = dt;
					return true;
				case ResourceElementType.TimeSpan:
					if (!TimeSpan.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var ts)) { error = "Invalid TimeSpan value."; return false; }
					value = ts;
					return true;
				default:
					return true;
			}
		}
		catch (Exception ex) when (ex is FormatException or OverflowException)
		{
			error = ex.Message;
			return false;
		}
	}

	private static byte[] ReadAllBytes(Stream stream)
	{
		if (stream is MemoryStream ms)
			return ms.ToArray();
		var pos = stream.CanSeek ? stream.Position : 0;
		if (stream.CanSeek)
			stream.Position = 0;
		using var copy = new MemoryStream();
		stream.CopyTo(copy);
		if (stream.CanSeek)
			stream.Position = pos;
		return copy.ToArray();
	}

	private static byte[] ClampBytes(byte[] bytes)
	{
		// dnlib stores lengths as int; guard against > int.MaxValue.
		if (bytes.Length <= int.MaxValue)
			return bytes;
		return bytes.AsSpan(0, int.MaxValue).ToArray();
	}

	private static bool ValuesEqual(object? a, object? b)
	{
		if (a is null || b is null)
			return a is null && b is null;
		if (a is byte[] ba && b is byte[] bb)
			return BytesEqual(ba, bb);
		return Equals(a, b);
	}

	private static bool BytesEqual(byte[] a, byte[] b)
	{
		if (a.Length != b.Length)
			return false;
		for (var i = 0; i < a.Length; i++)
			if (a[i] != b[i])
				return false;
		return true;
	}

	private static bool ToBoolean(object? v) => v switch
	{
		bool b => b,
		string s when bool.TryParse(s, out var r) => r,
		_ => Convert.ToBoolean(v, CultureInfo.InvariantCulture),
	};
	private static char ToChar(object? v) => v switch
	{
		char c => c,
		string s when s.Length == 1 => s[0],
		_ => Convert.ToChar(v, CultureInfo.InvariantCulture),
	};
	private static byte ToByte(object? v) => v is string s ? byte.Parse(s, CultureInfo.InvariantCulture) : Convert.ToByte(v, CultureInfo.InvariantCulture);
	private static sbyte ToSByte(object? v) => v is string s ? sbyte.Parse(s, CultureInfo.InvariantCulture) : Convert.ToSByte(v, CultureInfo.InvariantCulture);
	private static short ToInt16(object? v) => v is string s ? short.Parse(s, CultureInfo.InvariantCulture) : Convert.ToInt16(v, CultureInfo.InvariantCulture);
	private static ushort ToUInt16(object? v) => v is string s ? ushort.Parse(s, CultureInfo.InvariantCulture) : Convert.ToUInt16(v, CultureInfo.InvariantCulture);
	private static int ToInt32(object? v) => v is string s ? int.Parse(s, CultureInfo.InvariantCulture) : Convert.ToInt32(v, CultureInfo.InvariantCulture);
	private static uint ToUInt32(object? v) => v is string s ? uint.Parse(s, CultureInfo.InvariantCulture) : Convert.ToUInt32(v, CultureInfo.InvariantCulture);
	private static long ToInt64(object? v) => v is string s ? long.Parse(s, CultureInfo.InvariantCulture) : Convert.ToInt64(v, CultureInfo.InvariantCulture);
	private static ulong ToUInt64(object? v) => v is string s ? ulong.Parse(s, CultureInfo.InvariantCulture) : Convert.ToUInt64(v, CultureInfo.InvariantCulture);
	private static float ToSingle(object? v) => v is string s ? float.Parse(s, CultureInfo.InvariantCulture) : Convert.ToSingle(v, CultureInfo.InvariantCulture);
	private static double ToDouble(object? v) => v is string s ? double.Parse(s, CultureInfo.InvariantCulture) : Convert.ToDouble(v, CultureInfo.InvariantCulture);
	private static decimal ToDecimal(object? v) => v is string s ? decimal.Parse(s, CultureInfo.InvariantCulture) : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
	private static DateTime ToDateTime(object? v) => v is string s ? DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : Convert.ToDateTime(v, CultureInfo.InvariantCulture);
	private static TimeSpan ToTimeSpan(object? v) => v is string s ? TimeSpan.Parse(s, CultureInfo.InvariantCulture) : (v is TimeSpan ts ? ts : TimeSpan.Parse(v?.ToString() ?? "0", CultureInfo.InvariantCulture));
}

/// <summary>
/// Cross-platform handling for System.Windows.Forms ImageListStreamer payloads. The binary COMCTL32
/// image-list atlas format is parsed and rebuilt by <see cref="ImageListStreamerCodec"/>; raw bytes
/// are preserved byte-identically while unchanged and frames can be created, replaced or removed.
/// </summary>
public static class ImageListStreamerSupport
{
	/// <summary>Explains how to edit an ImageListStreamer element when it cannot be decoded.</summary>
	public const string ParseErrorReason =
		"The ImageListStreamer payload could not be decoded as an image list. The raw resource data is preserved.";
	/// <summary>Compatibility alias for the parse-error message shown when decoding fails.</summary>
	public const string ReadOnlyReason = ParseErrorReason;

	public static bool IsImageListStreamer(string? typeName) =>
		!string.IsNullOrWhiteSpace(typeName) &&
		typeName!.Contains("System.Windows.Forms.ImageListStreamer", StringComparison.Ordinal);

	public static bool IsImageResourceName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return false;
		return name!.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
	}
}


/// <summary>Explorer metadata for one element inside an embedded .resources container.</summary>
public sealed class ResourceElementRef
{
	public ResourceElementRef(string resourceName, string elementName, ResourceElementOptions options)
	{
		ResourceName = resourceName;
		ElementName = elementName;
		Options = options;
	}

	public string ResourceName { get; }
	public string ElementName { get; }
	public ResourceElementOptions Options { get; }
	public ResourceElementType Type => Options.Type;
	public byte[]? Data => Options.Data;
	public bool IsBaml => ElementName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase) &&
		(Type is ResourceElementType.ByteArray or ResourceElementType.Stream);
}
