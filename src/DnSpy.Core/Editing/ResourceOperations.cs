using System.Text;
using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Describes one file produced when saving resources from an assembly.</summary>
public sealed record ResourceSaveFile(string ResourceName, string RelativePath, byte[] Data);

/// <summary>
/// Resource creation/save helpers used by the explorer commands: save resource(s) raw or
/// deserialized, save resp. raw with subdirectories, and create embedded resources from files
/// (including multi-file .resources containers and image resources).
/// </summary>
public static class ResourceOperations
{
	/// <summary>Returns file payloads for the selected resources (deserialized .resources elements or raw bytes).</summary>
	public static IReadOnlyList<ResourceSaveFile> GetSaveFiles(LoadedAssembly assembly, IEnumerable<string> resourceNames, bool raw, bool useSubDirectories)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(resourceNames);
		var result = new List<ResourceSaveFile>();
		foreach (var name in resourceNames.Distinct(StringComparer.Ordinal))
		{
			var resource = assembly.Module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal));
			if (resource is not EmbeddedResource embedded)
				continue;
			byte[] bytes;
			try { bytes = embedded.CreateReader().ToArray(); }
			catch { continue; }
			var baseName = useSubDirectories ? NormalizeRelativePath(name) : SafeFileName(name);
			if (raw)
			{
				result.Add(new ResourceSaveFile(name, baseName, bytes));
				continue;
			}
			var read = ResourceElementCodec.Read(assembly.Module, bytes, name);
			if (!read.Success)
			{
				// Invalid .resources containers are saved raw.
				result.Add(new ResourceSaveFile(name, baseName, bytes));
				continue;
			}
			foreach (var element in read.Elements)
			{
				var elementName = element.Name ?? "element";
				var rel = useSubDirectories
					? NormalizeRelativePath(elementName)
					: SafeFileName(elementName);
				if (string.IsNullOrWhiteSpace(rel))
					rel = "element.bin";
				result.Add(new ResourceSaveFile(elementName, rel, GetElementFileBytes(element)));
			}
		}
		return result;
	}

	/// <summary>Writes the selected resources into <paramref name="directory"/>.</summary>
	public static IReadOnlyList<string> SaveResources(LoadedAssembly assembly, IEnumerable<string> resourceNames, string directory, bool raw, bool useSubDirectories)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);
		var root = Path.GetFullPath(directory);
		Directory.CreateDirectory(root);
		var written = new List<string>();
		var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in GetSaveFiles(assembly, resourceNames, raw, useSubDirectories))
		{
			var rel = string.IsNullOrWhiteSpace(file.RelativePath) ? "resource.bin" : file.RelativePath;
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
			File.WriteAllBytes(target, file.Data);
			written.Add(target);
		}
		return written;
	}

	/// <summary>Returns the bytes used when saving one resource element to disk.</summary>
	public static byte[] GetElementFileBytes(ResourceElementOptions element)
	{
		if (element.Data is not null && element.Type is ResourceElementType.ByteArray or ResourceElementType.Stream or ResourceElementType.SerializedType)
			return (byte[])element.Data.Clone();
		if (element.Type == ResourceElementType.String)
			return Encoding.UTF8.GetBytes(element.StringValue ?? string.Empty);
		if (element.Type == ResourceElementType.Null)
			return Array.Empty<byte>();
		return Encoding.UTF8.GetBytes(ResourceElementCodec.FormatValueText(element));
	}

	/// <summary>Creates an embedded resource from a file (raw bytes).</summary>
	public static MetadataEditResult CreateResourceFromFile(LoadedAssembly assembly, string resourceName, string filePath, bool asStreamElement = false, string? elementName = null)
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
			});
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
		});
	}

	/// <summary>Creates a multi-file .resources container with one ByteArray element per input file.</summary>
	public static MetadataEditResult CreateMultiFileResource(LoadedAssembly assembly, string resourceName, IEnumerable<string> filePaths,
		bool asStream = false, ManifestResourceAttributes attributes = ManifestResourceAttributes.Public)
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
		});
	}

	/// <summary>Creates a .resources container with one image (ByteArray/Stream) element.</summary>
	public static MetadataEditResult CreateImageResource(LoadedAssembly assembly, string resourceName, string elementName, byte[] imageBytes,
		bool stream = true, ManifestResourceAttributes attributes = ManifestResourceAttributes.Public)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(imageBytes);
		var element = new ResourceElementOptions
		{
			Name = elementName,
			Type = stream ? ResourceElementType.Stream : ResourceElementType.ByteArray,
			Data = imageBytes,
		};
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = new List<ResourceElementOptions> { element },
		});
	}

	/// <summary>Creates an empty .resources container (ByteArray/Stream elements can be added later).</summary>
	public static MetadataEditResult CreateEmptyResourcesResource(LoadedAssembly assembly, string resourceName,
		ManifestResourceAttributes attributes = ManifestResourceAttributes.Public)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		return new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = resourceName,
			Attributes = attributes,
			Elements = new List<ResourceElementOptions>(),
		});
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
}
