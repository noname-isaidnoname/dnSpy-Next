using System.Collections;
using System.Resources;

namespace DnSpy.Extension.BamlDecompiler;

/// <summary>
/// Enumerates and extracts entries from .resources / .g.resources bundles using the
/// standard .NET ResourceReader binary format.
/// </summary>
static class BamlResourceBundle
{
	public static List<string> ListKeys(byte[] data)
	{
		var keys = new List<string>();
		try {
			using var ms = new MemoryStream(data, writable: false);
			using var reader = new ResourceReader(ms);
			var enumerator = reader.GetEnumerator();
			while (enumerator.MoveNext()) {
				if (enumerator is IDictionaryEnumerator dict && dict.Key is string key)
					keys.Add(key);
			}
		}
		catch {
			// Not a valid .resources bundle.
		}
		return keys;
	}

	public static List<string> ListBamlEntries(byte[] data)
	{
		var result = new List<string>();
		foreach (var key in ListKeys(data)) {
			if (key.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
				result.Add(key);
		}
		return result;
	}

	public static bool TryGetEntry(byte[] data, string entryName, out byte[] bytes, out string? error)
	{
		bytes = Array.Empty<byte>();
		error = null;
		try {
			using var ms = new MemoryStream(data, writable: false);
			using var reader = new ResourceReader(ms);
			var keys = new List<string>();
			var enumerator = reader.GetEnumerator();
			while (enumerator.MoveNext()) {
				if (enumerator is IDictionaryEnumerator dict && dict.Key is string key)
					keys.Add(key);
			}

			var actualKey = keys.FirstOrDefault(k => string.Equals(k, entryName, StringComparison.Ordinal))
				?? keys.FirstOrDefault(k => string.Equals(k, entryName, StringComparison.OrdinalIgnoreCase));
			if (actualKey is null) {
				error = $"Resource entry '{entryName}' was not found in the bundle.";
				return false;
			}

			reader.GetResourceData(actualKey, out var resourceType, out var raw);
			if (resourceType is "ResourceTypeCode.Stream" or "ResourceTypeCode.ByteArray") {
				if (raw.Length >= 4) {
					int length = BitConverter.ToInt32(raw, 0);
					if (length >= 0 && length == raw.Length - 4) {
						bytes = new byte[length];
						Buffer.BlockCopy(raw, 4, bytes, 0, length);
						return true;
					}
				}
			}
			bytes = raw;
			if (bytes.Length == 0) {
				error = $"Resource entry '{entryName}' is empty.";
				return false;
			}
			return true;
		}
		catch (Exception ex) {
			error = ex.Message;
			return false;
		}
	}
}
