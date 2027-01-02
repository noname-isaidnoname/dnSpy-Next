using System.Buffers.Binary;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace DnSpy.Core;

/// <summary>Describes one file produced when saving resources from an assembly.</summary>
public sealed record ResourceSaveFile(string ResourceName, string RelativePath, byte[] Data);

/// <summary>One deserialized/serialized resource payload selected for saving.</summary>
public sealed record ResourceSaveData(string Name, byte[] Data);

/// <summary>Decompiles a BAML resource element into XAML for deserialized saving.</summary>
public delegate bool ResourceBamlDecompiler(LoadedAssembly assembly, string resourceName, string elementName, byte[] bamlBytes, out string? xaml, out string? outputName);

/// <summary>Result of reading one resource element for saving.</summary>
public sealed record ResourceElementSaveData(string OutputName, byte[] Data);

/// <summary>
/// Resource creation/save helpers used by the explorer commands. Save scope and deserialized
/// output follow baseline dnSpy's resource node accessors: selected elements save just their own
/// payload, .resources containers enumerate their child elements for deserialized saves, and
/// serialized images / ImageListStreamer / BAML emit extracted image or decompiled XAML bytes.
/// </summary>
public static class ResourceOperations
{
	public static bool IsBamlHeader(byte[]? data)
	{
		if (data is null || data.Length < 10)
			return false;
		try
		{
			uint len = BinaryPrimitives.ReadUInt32LittleEndian(data);
			if ((len >> 1) != 6)
				return false;
			if (data.Length < 4 + 12)
				return false;
			var sig = Encoding.Unicode.GetString(data, 4, 12);
			return sig == "MSBAML";
		}
		catch
		{
			return false;
		}
	}

	private static readonly string[] ImageExtensions =
	{
		".png", ".gif", ".bmp", ".dib", ".jpg", ".jpeg", ".jpe", ".jif", ".jfif", ".jfi", ".ico", ".cur",
	};

	public static bool IsImageResourceName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return false;
		foreach (var ext in ImageExtensions)
			if (name!.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
				return true;
		return false;
	}

	public static bool IsImageListStreamerElement(ResourceElementOptions element) =>
		element.Type == ResourceElementType.SerializedType &&
		ImageListStreamerCodec.IsImageListStreamerType(element.TypeName);

	public static bool IsSerializedImageElement(ResourceElementOptions element) =>
		element.Type == ResourceElementType.SerializedType &&
		SerializedImageUtilities.IsSerializedImageType(element.TypeName);

	public static bool IsRawImageElement(ResourceElementOptions element) =>
		element.Type is ResourceElementType.ByteArray or ResourceElementType.Stream &&
		(IsImageResourceName(element.Name) || SimpleImageCodec.IsRecognizedImage(element.Data, out _));

	public static bool IsBamlElement(ResourceElementOptions element) =>
		element.Type is ResourceElementType.ByteArray or ResourceElementType.Stream && IsBamlHeader(element.Data);

	private static ResourceElementType FixUserType(ResourceElementType type) =>
		type == ResourceElementType.SerializedType ? ResourceElementType.SerializedType : type;

	/// <summary>Ports baseline ResourceElementNode.CheckCanUpdateData semantics.</summary>
	public static string ValidateElementUpdate(ResourceElementOptions existing, ResourceElementOptions updated)
	{
		ArgumentNullException.ThrowIfNull(existing);
		ArgumentNullException.ThrowIfNull(updated);
		if (FixUserType(existing.Type) != FixUserType(updated.Type))
			return "Resource type can't be changed";
		if (IsImageListStreamerElement(existing))
		{
			var err = ImageListStreamerCodec.CheckCanUpdateData(updated.Data ?? Array.Empty<byte>(), updated.TypeName);
			return string.IsNullOrEmpty(err) ? string.Empty : err;
		}
		if (IsSerializedImageElement(existing))
		{
			if (!SerializedImageUtilities.TryGetImageData(updated.TypeName, updated.Data ?? Array.Empty<byte>(), updated.Format, out var imageData, out _) ||
				!SimpleImageCodec.IsRecognizedImage(imageData, out _))
				return "The new data is not an image.";
			return string.Empty;
		}
		if (IsRawImageElement(existing))
		{
			if (!SimpleImageCodec.IsRecognizedImage(updated.Data, out _))
				return "The new data is not an image.";
			return string.Empty;
		}
		return string.Empty;
	}

	/// <summary>Ports baseline BuiltInResourceData/resource Node string-to-stream (UTF-8 with BOM).</summary>
	public static byte[] StringToStreamBytes(string? value)
	{
		using var stream = new MemoryStream();
		using (var writer = new StreamWriter(stream, Encoding.UTF8, bufferSize: 1024, leaveOpen: true))
			writer.Write(value ?? string.Empty);
		return stream.ToArray();
	}

	/// <summary>Ports baseline ResourceElementNode.GetSerializedData (serialized element payload, not the container).</summary>
	public static byte[] GetElementSerializedBytes(ResourceElementOptions element)
	{
		ArgumentNullException.ThrowIfNull(element);
		using var outStream = new MemoryStream();
		using var writer = new BinaryWriter(outStream, Encoding.UTF8, leaveOpen: true);
		switch (element.Type)
		{
			case ResourceElementType.Null:
				break;
			case ResourceElementType.String:
				writer.Write(element.StringValue ?? string.Empty);
				break;
			case ResourceElementType.Boolean:
				writer.Write(ToBool(element.Value));
				break;
			case ResourceElementType.Char:
				writer.Write((ushort)ToChar(element.Value));
				break;
			case ResourceElementType.Byte:
				writer.Write(ToByte(element.Value));
				break;
			case ResourceElementType.SByte:
				writer.Write(ToSByte(element.Value));
				break;
			case ResourceElementType.Int16:
				writer.Write(ToInt16(element.Value));
				break;
			case ResourceElementType.UInt16:
				writer.Write(ToUInt16(element.Value));
				break;
			case ResourceElementType.Int32:
				writer.Write(ToInt32(element.Value));
				break;
			case ResourceElementType.UInt32:
				writer.Write(ToUInt32(element.Value));
				break;
			case ResourceElementType.Int64:
				writer.Write(ToInt64(element.Value));
				break;
			case ResourceElementType.UInt64:
				writer.Write(ToUInt64(element.Value));
				break;
			case ResourceElementType.Single:
				writer.Write(ToSingle(element.Value));
				break;
			case ResourceElementType.Double:
				writer.Write(ToDouble(element.Value));
				break;
			case ResourceElementType.Decimal:
				writer.Write(ToDecimal(element.Value));
				break;
			case ResourceElementType.DateTime:
				writer.Write(ToDateTime(element.Value).ToBinary());
				break;
			case ResourceElementType.TimeSpan:
				writer.Write(ToTimeSpan(element.Value).Ticks);
				break;
			case ResourceElementType.ByteArray:
			case ResourceElementType.Stream:
				writer.Write(element.Data ?? Array.Empty<byte>());
				break;
			default:
				writer.Write(element.Data ?? Array.Empty<byte>());
				break;
		}
		writer.Flush();
		return outStream.ToArray();
	}

	/// <summary>
	/// Ports baseline ResourceElementNode.GetDeserializedData: strings/primitives become UTF-8 text,
	/// ByteArray/Stream are raw bytes (BAML decompiles to XAML when a decompiler is available),
	/// serialized images extract image bytes and ImageListStreamer extracts its inner data.
	/// </summary>
	public static byte[] GetElementDeserializedBytes(LoadedAssembly? assembly, string resourceName, ResourceElementOptions element,
		ResourceBamlDecompiler? baml, out string outputName)
	{
		ArgumentNullException.ThrowIfNull(element);
		outputName = element.Name ?? string.Empty;
		switch (element.Type)
		{
			case ResourceElementType.Null:
				return Array.Empty<byte>();
			case ResourceElementType.String:
				return StringToStreamBytes(element.StringValue ?? string.Empty);
			case ResourceElementType.ByteArray:
			case ResourceElementType.Stream:
			{
				var data = element.Data ?? Array.Empty<byte>();
				if (baml is not null && assembly is not null && IsBamlHeader(data))
				{
					try
					{
						if (baml(assembly, resourceName, element.Name ?? string.Empty, data, out var xaml, out var name) && xaml is not null)
						{
							if (!string.IsNullOrWhiteSpace(name))
								outputName = name!;
							return StringToStreamBytes(xaml);
						}
					}
					catch
					{
						// Fall back to raw bytes when BAML decompilation fails.
					}
				}
				return (byte[])data.Clone();
			}
			case ResourceElementType.SerializedType:
			{
				var data = element.Data ?? Array.Empty<byte>();
				if (IsImageListStreamerElement(element))
				{
					if (ImageListStreamerCodec.TryGetSerializedData(data, element.TypeName, out var inner, out _) && inner is not null)
						return inner;
					return (byte[])data.Clone();
				}
				if (IsSerializedImageElement(element))
				{
					if (SerializedImageUtilities.TryGetImageData(element.TypeName, data, element.Format, out var image, out _) && image is not null)
						return image;
					return (byte[])data.Clone();
				}
				return (byte[])data.Clone();
			}
			default:
				return StringToStreamBytes(ResourceElementCodec.FormatValueText(element));
		}
	}

	/// <summary>Convenience overload returning the deserialized element payload bytes.</summary>
	public static byte[] GetElementFileBytes(ResourceElementOptions element)
	{
		return GetElementDeserializedBytes(null, string.Empty, element, null, out _);
	}

	public static ResourceElementSaveData GetElementSaveData(LoadedAssembly? assembly, string resourceName, ResourceElementOptions element,
		bool raw, ResourceBamlDecompiler? baml = null)
	{
		if (raw)
			return new ResourceElementSaveData(SafeUnescape(element.Name ?? string.Empty), GetElementSerializedBytes(element));
		var bytes = GetElementDeserializedBytes(assembly, resourceName, element, baml, out var outputName);
		return new ResourceElementSaveData(SafeUnescape(outputName), bytes);
	}

	private static string SafeUnescape(string name)
	{
		try { return Uri.UnescapeDataString(name); }
		catch { return name; }
	}

	/// <summary>Returns the save payloads for one resource node (deserialized elements or raw bytes).</summary>
	public static IReadOnlyList<ResourceSaveData> GetResourceSaveData(LoadedAssembly assembly, string resourceName,
		bool raw, ResourceBamlDecompiler? baml = null, ModuleDef? module = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var targetModule = MetadataEditor.ResolveCurrentModule(assembly, module);
		var resource = targetModule.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal));
		if (resource is not EmbeddedResource embedded)
			return Array.Empty<ResourceSaveData>();
		byte[] bytes;
		try { bytes = embedded.CreateReader().ToArray(); }
		catch { return Array.Empty<ResourceSaveData>(); }
		if (raw)
			return new[] { new ResourceSaveData(SafeUnescape(resourceName), bytes) };
		if (ResourceElementCodec.IsResourcesContainer(bytes))
		{
			var read = ResourceElementCodec.Read(targetModule, bytes, resourceName);
			if (read.Success)
			{
				var list = new List<ResourceSaveData>(read.Elements.Count);
				foreach (var element in read.Elements)
				{
					var bytesForElement = GetElementDeserializedBytes(assembly, resourceName, element, baml, out var outputName);
					list.Add(new ResourceSaveData(SafeUnescape(outputName), bytesForElement));
				}
				return list;
			}
		}
		// Non-.resources embedded resources (images, unknown files) deserialize to themselves.
		return new[] { new ResourceSaveData(SafeUnescape(resourceName), bytes) };
	}

	/// <summary>Returns file payloads for the selected resources (deserialized .resources elements or raw bytes).</summary>
	public static IReadOnlyList<ResourceSaveFile> GetSaveFiles(LoadedAssembly assembly, IEnumerable<string> resourceNames, bool raw, bool useSubDirectories, ModuleDef? module = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(resourceNames);
		var result = new List<ResourceSaveFile>();
		foreach (var name in resourceNames.Distinct(StringComparer.Ordinal))
		{
			foreach (var data in GetResourceSaveData(assembly, name, raw, module: module))
			{
				var baseName = useSubDirectories ? NormalizeRelativePath(data.Name) : SafeFileName(data.Name);
				result.Add(new ResourceSaveFile(name, baseName, data.Data));
			}
		}
		return result;
	}

	/// <summary>Writes save payloads into a directory using baseline sanitization/subdirectory rules.</summary>
	public static IReadOnlyList<string> SaveResourceData(IEnumerable<ResourceSaveData> data, string directory, bool useSubDirectories)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);
		var root = Path.GetFullPath(directory);
		Directory.CreateDirectory(root);
		var written = new List<string>();
		var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in data)
		{
			var rel = useSubDirectories ? NormalizeRelativePath(item.Name) : SafeFileName(item.Name);
			if (string.IsNullOrWhiteSpace(rel))
				rel = "resource.bin";
			if (!used.Add(rel))
			{
				var ext = Path.GetExtension(rel);
				var stem = ext.Length > 0 ? rel[..^ext.Length] : rel;
				for (var i = 2; ; i++)
				{
					var candidate = stem + "." + i + ext;
					if (used.Add(candidate))
					{
						rel = candidate;
						break;
					}
				}
			}
			var target = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
			var targetDir = Path.GetDirectoryName(target);
			if (!string.IsNullOrEmpty(targetDir))
				Directory.CreateDirectory(targetDir);
			File.WriteAllBytes(target, item.Data);
			written.Add(target);
		}
		return written;
	}

	/// <summary>Writes the selected resources into <paramref name="directory"/>.</summary>
	public static IReadOnlyList<string> SaveResources(LoadedAssembly assembly, IEnumerable<string> resourceNames, string directory, bool raw, bool useSubDirectories, ModuleDef? module = null)
	{
		var data = new List<ResourceSaveData>();
		foreach (var name in resourceNames.Distinct(StringComparer.Ordinal))
			data.AddRange(GetResourceSaveData(assembly, name, raw, module: module));
		return SaveResourceData(data, directory, useSubDirectories);
	}

	/// <summary>Creates an embedded resource from a file (raw bytes).</summary>
	public static MetadataEditResult CreateResourceFromFile(LoadedAssembly assembly, string resourceName, string filePath, bool asStreamElement = false, string? elementName = null, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
		ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
		byte[] data;
		try { data = File.ReadAllBytes(filePath); }
		catch (Exception ex) { return MetadataEditResult.Fail($"Could not read '{filePath}': {ex.Message}"); }
		if (!asStreamElement)
		{
			return new MetadataEditor().CreateResource(assembly, new ResourceOptions
			{
				Kind = MetadataResourceKind.Embedded,
				Name = resourceName,
				Data = data,
				Attributes = ManifestResourceAttributes.Public,
			}, targetModule);
		}
		var options = new ResourceElementOptions
		{
			Name = elementName ?? Path.GetFileName(filePath),
			Type = ResourceElementType.Stream,
			Data = data,
		};
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = ManifestResourceAttributes.Public,
			Elements = new List<ResourceElementOptions> { options },
		}, targetModule);
	}

	/// <summary>Creates a multi-file .resources container with one ByteArray element per input file.</summary>
	public static MetadataEditResult CreateMultiFileResource(LoadedAssembly assembly, string resourceName, IEnumerable<string> filePaths,
		bool asStream = false, ManifestResourceAttributes attributes = ManifestResourceAttributes.Public, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
		ArgumentNullException.ThrowIfNull(filePaths);
		var elements = new List<ResourceElementOptions>();
		foreach (var path in filePaths)
		{
			byte[] data;
			try { data = File.ReadAllBytes(path); }
			catch (Exception ex) { return MetadataEditResult.Fail($"Could not read '{path}': {ex.Message}"); }
			elements.Add(new ResourceElementOptions
			{
				Name = Path.GetFileName(path),
				Type = asStream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
				Data = data,
			});
		}
		if (elements.Count == 0)
			return MetadataEditResult.Fail("Select at least one file.");
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = elements,
		}, targetModule);
	}

	/// <summary>Creates a .resources container with one serialized System.Drawing image element.</summary>
	public static MetadataEditResult CreateImageResource(LoadedAssembly assembly, string resourceName, string elementName, byte[] imageBytes,
		bool stream = true, ManifestResourceAttributes attributes = ManifestResourceAttributes.Public, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(imageBytes);
		var element = SerializedImageUtilities.CreateSerializedImage(imageBytes, elementName);
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = new List<ResourceElementOptions> { element },
		}, targetModule);
	}

	/// <summary>Creates a .resources container with one serialized ImageListStreamer element.</summary>
	public static MetadataEditResult CreateImageListStreamerResource(LoadedAssembly assembly, string resourceName, ResourceElementOptions element,
		ManifestResourceAttributes attributes = ManifestResourceAttributes.Public, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(element);
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = new List<ResourceElementOptions> { element },
		}, targetModule);
	}

	/// <summary>Creates an empty .resources container (elements can be added later).</summary>
	public static MetadataEditResult CreateEmptyResourcesResource(LoadedAssembly assembly, string resourceName,
		ManifestResourceAttributes attributes = ManifestResourceAttributes.Public, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = new List<ResourceElementOptions>(),
		}, targetModule);
	}

	private static string NormalizeRelativePath(string name)
	{
		var normalized = (name ?? string.Empty).Replace('\\', '/').TrimStart('/');
		var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries)
			.Select(p => SafeFileNamePart(p))
			.Where(p => p.Length > 0)
			.ToList();
		if (parts.Count == 0)
			return "resource.bin";
		if (string.IsNullOrEmpty(Path.GetExtension(parts[^1])))
			parts[^1] += ".bin";
		return string.Join('/', parts);
	}

	public static string GetSuggestedFileName(string name) => SafeFileName(SafeUnescape(name));

	private static string SafeFileName(string name)
	{
		var normalized = (name ?? string.Empty).Replace('\\', '/');
		var last = normalized.Split('/').LastOrDefault() ?? "";
		var safe = SafeFileNamePart(last);
		if (string.IsNullOrWhiteSpace(safe))
			safe = "resource.bin";
		return safe;
	}

	private static string SafeFileNamePart(string part)
	{
		var sb = new StringBuilder(part.Length);
		foreach (var ch in part)
		{
			if (ch < 32 || Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
				sb.Append('_');
			else
				sb.Append(ch);
		}
		return sb.ToString().Trim().TrimEnd('.');
	}

	private static bool ToBool(object? v) => v switch { bool b => b, string s when bool.TryParse(s, out var r) => r, _ => Convert.ToBoolean(v) };
	private static char ToChar(object? v) => v switch { char c => c, string s when s.Length == 1 => s[0], _ => Convert.ToChar(v!) };
	private static byte ToByte(object? v) => Convert.ToByte(v);
	private static sbyte ToSByte(object? v) => Convert.ToSByte(v);
	private static short ToInt16(object? v) => Convert.ToInt16(v);
	private static ushort ToUInt16(object? v) => Convert.ToUInt16(v);
	private static int ToInt32(object? v) => Convert.ToInt32(v);
	private static uint ToUInt32(object? v) => Convert.ToUInt32(v);
	private static long ToInt64(object? v) => Convert.ToInt64(v);
	private static ulong ToUInt64(object? v) => Convert.ToUInt64(v);
	private static float ToSingle(object? v) => Convert.ToSingle(v);
	private static double ToDouble(object? v) => Convert.ToDouble(v);
	private static decimal ToDecimal(object? v) => Convert.ToDecimal(v);
	private static DateTime ToDateTime(object? v) => v is DateTime dt ? dt : Convert.ToDateTime(v);
	private static TimeSpan ToTimeSpan(object? v) => v is TimeSpan ts ? ts : TimeSpan.Parse(v?.ToString() ?? "0");
}
