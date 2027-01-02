using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace DnSpy.Core;

/// <summary>
/// Parses/rebuilds the BinaryFormatter object wrappers used by .resx and .resources for
/// serialized images and ImageListStreamer values. The wrapper bytes (header, type/library
/// strings, member references and message end) are preserved exactly; only the length field and
/// the byte[] payload are updated when the payload changes.
/// </summary>
public sealed class SerializedBinaryObject
{
	public string TypeName { get; }
	public string FieldName { get; }
	public byte[] OriginalBytes { get; }
	public byte[] Data { get; }
	private readonly byte[] _prefix;
	private readonly byte[] _middle;
	private readonly byte[] _suffix;
	private readonly byte[] _originalData;

	public IReadOnlyList<string> MemberNames { get; }

	private SerializedBinaryObject(string typeName, string fieldName, byte[] originalBytes, byte[] prefix, byte[] middle, byte[] suffix, byte[] data, IReadOnlyList<string> memberNames)
	{
		TypeName = typeName;
		FieldName = fieldName;
		MemberNames = memberNames;
		OriginalBytes = originalBytes;
		_prefix = prefix;
		_middle = middle;
		_suffix = suffix;
		_originalData = data;
		Data = (byte[])data.Clone();
	}

	public static bool TryParse(byte[] bytes, out SerializedBinaryObject? result, out string? error)
	{
		result = null;
		error = null;
		if (bytes is null || bytes.Length < 18)
		{
			error = "Serialized payload is empty or truncated.";
			return false;
		}
		try
		{
			// SerializationHeader: 0x00, rootId=1, headerId=-1, major=1, minor=0.
			if (bytes[0] != 0)
			{
				error = "Not a BinaryFormatter payload.";
				return false;
			}
			int pos = 17;
			string? typeName = null;
			string? fieldName = null;
			List<string>? rootMemberNames = null;
			while (pos < bytes.Length)
			{
				byte recordType = bytes[pos++];
				if (recordType == 0x0C) // BinaryLibrary
				{
					pos += 4;
					if (!TrySkipBinaryString(bytes, ref pos))
						break;
				}
				else if (recordType == 0x05) // ClassWithMembersAndTypes
				{
					if (pos + 4 > bytes.Length)
						break;
					pos += 4; // class id
					if (!TryReadBinaryString(bytes, ref pos, out var className))
						break;
					if (pos + 4 > bytes.Length)
						break;
					int memberCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos));
					pos += 4;
					if (memberCount < 0 || memberCount > 1024)
						break;
					var memberNames = new List<string>();
					for (int i = 0; i < memberCount; i++)
					{
						if (!TryReadBinaryString(bytes, ref pos, out var memberName))
							break;
						memberNames.Add(memberName);
					}
					if (memberNames.Count != memberCount)
						break;
					// MemberTypeInfo: all BinaryTypeEnum bytes first, then the additional infos.
					var binaryTypes = new byte[memberCount];
					for (int i = 0; i < memberCount && pos < bytes.Length; i++)
						binaryTypes[i] = bytes[pos++];
					for (int i = 0; i < memberCount; i++)
					{
						if (pos >= bytes.Length)
							break;
						switch (binaryTypes[i])
						{
							case 0: // Primitive
							case 7: // PrimitiveArray
								pos++;
								break;
							case 1: // String
							case 2: // Object
							case 6: // StringArray
								break;
							case 3: // SystemClass
								TrySkipBinaryString(bytes, ref pos);
								break;
							case 4: // Class
								TrySkipBinaryString(bytes, ref pos);
								pos += 4;
								break;
							case 5: // ObjectArray
								pos++;
								break;
						}
					}
					pos += 4; // library id
					if (typeName is null)
					{
						typeName = className;
						fieldName = memberNames.FirstOrDefault(n => n is "Data" or "IconData") ?? memberNames.FirstOrDefault();
						rootMemberNames = memberNames;
					}
					break;
				}
				else if (recordType == 0x09)
				{
					pos += 4;
				}
				else
				{
					break;
				}
			}

			// Locate the byte[] ArraySinglePrimitive record. Validate its shape and trailing
			// MessageEnd so nested records (e.g. System.Drawing.Size in Icon wrappers) are skipped.
			int searchStart = Math.Max(17, pos);
			for (int i = searchStart; i + 10 <= bytes.Length; i++)
			{
				if (bytes[i] != 0x0F)
					continue;
				int arrayId = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 1));
				int length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 5));
				if (arrayId < 0 || length < 0 || i + 10L + length > bytes.Length)
					continue;
				if (bytes[i + 9] != 2) // PrimitiveType.Byte
					continue;
				int after = i + 10 + length;
				if (after < bytes.Length && bytes[after] != 0x0B)
					continue;
				var prefix = bytes.AsSpan(0, i + 5).ToArray();
				var middle = bytes.AsSpan(i + 9, 1).ToArray();
				var suffix = bytes.AsSpan(after).ToArray();
				var data = bytes.AsSpan(i + 10, length).ToArray();
				result = new SerializedBinaryObject(typeName ?? string.Empty, fieldName ?? string.Empty, (byte[])bytes.Clone(), prefix, middle, suffix, data, rootMemberNames ?? new List<string>());
				return true;
			}
			error = "No serialized byte[] payload was found.";
			return false;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			error = ex.Message;
			return false;
		}
	}

	public byte[] ToBytes(byte[]? newData = null)
	{
		if (newData is null || newData.AsSpan().SequenceEqual(_originalData))
			return (byte[])OriginalBytes.Clone();
		var output = new byte[_prefix.Length + 4 + _middle.Length + newData.Length + _suffix.Length];
		int offset = 0;
		Buffer.BlockCopy(_prefix, 0, output, offset, _prefix.Length);
		offset += _prefix.Length;
		BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset), newData.Length);
		offset += 4;
		Buffer.BlockCopy(_middle, 0, output, offset, _middle.Length);
		offset += _middle.Length;
		Buffer.BlockCopy(newData, 0, output, offset, newData.Length);
		offset += newData.Length;
		Buffer.BlockCopy(_suffix, 0, output, offset, _suffix.Length);
		return output;
	}

	public byte[] ReplaceData(byte[] newData) => ToBytes(newData);

	/// <summary>Serializes a single byte[] field wrapper using the same layout as dnSpy's SerializationUtilities.</summary>
	public static byte[] Serialize(string typeName, string fieldName, string assemblyName, byte[] data)
	{
		ArgumentNullException.ThrowIfNull(data);
		using var ms = new MemoryStream();
		using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
		// SerializationHeader
		writer.Write((byte)0);
		writer.Write(1);
		writer.Write(-1);
		writer.Write(1);
		writer.Write(0);
		// BinaryLibrary
		writer.Write((byte)0x0C);
		writer.Write(2);
		writer.Write(assemblyName ?? "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
		// ClassWithMembersAndTypes
		writer.Write((byte)0x05);
		writer.Write(1);
		writer.Write(typeName);
		writer.Write(1);
		writer.Write(fieldName);
		writer.Write((byte)7); // PrimitiveArray
		writer.Write((byte)2); // Byte
		writer.Write(2); // library id
		// MemberReference + ArraySinglePrimitive
		writer.Write((byte)0x09);
		writer.Write(3);
		writer.Write((byte)0x0F);
		writer.Write(3);
		writer.Write(data.Length);
		writer.Write((byte)2);
		writer.Write(data);
		writer.Write((byte)0x0B);
		writer.Flush();
		return ms.ToArray();
	}

	private static bool TryReadBinaryString(byte[] bytes, ref int pos, out string value)
	{
		value = string.Empty;
		if (pos < 0 || pos >= bytes.Length)
			return false;
		int length = 0;
		int shift = 0;
		while (true)
		{
			if (pos >= bytes.Length || shift > 28)
				return false;
			byte b = bytes[pos++];
			length |= (b & 0x7F) << shift;
			if ((b & 0x80) == 0)
				break;
			shift += 7;
		}
		if (length < 0 || pos + length > bytes.Length)
			return false;
		value = Encoding.UTF8.GetString(bytes, pos, length);
		pos += length;
		return true;
	}

	private static bool TrySkipBinaryString(byte[] bytes, ref int pos)
	{
		return TryReadBinaryString(bytes, ref pos, out _);
	}
}

/// <summary>Result of locating a serialized System.Drawing image stream.</summary>
public sealed record SerializedImageInfo(
	SerializedBinaryObject Wrapper,
	int ImageOffset,
	int ImageLength,
	byte[] Prefix,
	byte[] Suffix,
	string ImageFormat)
{
	public byte[] GetImageBytes() => Wrapper.Data.AsSpan(ImageOffset, ImageLength).ToArray();

	public byte[] ReplaceImage(byte[] newImageBytes)
	{
		var inner = new byte[Prefix.Length + newImageBytes.Length + Suffix.Length];
		Buffer.BlockCopy(Prefix, 0, inner, 0, Prefix.Length);
		Buffer.BlockCopy(newImageBytes, 0, inner, Prefix.Length, newImageBytes.Length);
		Buffer.BlockCopy(Suffix, 0, inner, Prefix.Length + newImageBytes.Length, Suffix.Length);
		return Wrapper.ReplaceData(inner);
	}
}

/// <summary>Cross-platform System.Drawing.Bitmap/Icon/Image wrapper parsing and image replacement.</summary>
public static class SerializedImageUtilities
{
	public const string BitmapTypeName = "System.Drawing.Bitmap";
	public const string IconTypeName = "System.Drawing.Icon";
	public const string ImageTypeName = "System.Drawing.Image";
	public const string ImageListStreamerTypeName = "System.Windows.Forms.ImageListStreamer";

	public static bool MatchesType(string? typeName, string expectedFullName, string? expectedAssemblySimpleName = null)
	{
		if (string.IsNullOrWhiteSpace(typeName))
			return false;
		var parts = typeName!.Split(',', 2);
		var fullName = parts[0].Trim();
		if (!string.Equals(fullName, expectedFullName, StringComparison.Ordinal))
			return false;
		if (expectedAssemblySimpleName is null || parts.Length < 2)
			return true;
		var assembly = parts[1].Trim();
		return assembly.StartsWith(expectedAssemblySimpleName, StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsSerializedImageType(string? typeName) =>
		MatchesType(typeName, BitmapTypeName, "System.Drawing") ||
		MatchesType(typeName, IconTypeName, "System.Drawing") ||
		MatchesType(typeName, ImageTypeName, "System.Drawing");

	public static bool TryParse(byte[] serializedData, string? typeName, out SerializedImageInfo? info, out string? error)
	{
		info = null;
		error = null;
		if (serializedData is null || serializedData.Length == 0)
		{
			error = "Image payload is empty.";
			return false;
		}
		if (!SerializedBinaryObject.TryParse(serializedData, out var wrapper, out error) || wrapper is null)
		{
			error ??= "Could not parse serialized image wrapper.";
			return false;
		}
		if (!string.IsNullOrEmpty(typeName) && !IsSerializedImageType(typeName) && !MatchesType(wrapper.TypeName, BitmapTypeName) && !MatchesType(wrapper.TypeName, IconTypeName))
		{
			error = $"Unsupported serialized image type '{typeName}'.";
			return false;
		}
		var inner = wrapper.Data;
		if (!TryLocateImage(inner, out int offset, out int length, out var format, out error))
			return false;
		var prefix = inner.AsSpan(0, offset).ToArray();
		var suffix = inner.AsSpan(offset + length).ToArray();
		info = new SerializedImageInfo(wrapper, offset, length, prefix, suffix, format);
		return true;
	}

	public static bool TryReplaceImage(byte[] serializedData, string? typeName, byte[] newImageBytes, out byte[]? newSerializedData, out string? error)
	{
		newSerializedData = null;
		if (!TryParse(serializedData, typeName, out var info, out error) || info is null)
			return false;
		if (!TryLocateImage(newImageBytes, out _, out _, out var format, out error))
			return false;
		if (format is not ("PNG" or "GIF" or "BMP" or "JPEG" or "TIFF" or "ICON"))
		{
			error = "New image is not a recognized PNG/GIF/BMP/JPEG/TIFF/ICO stream.";
			return false;
		}
		newSerializedData = info.ReplaceImage(newImageBytes);
		return true;
	}

	public static byte[] SerializeBitmap(byte[] imageBytes, string assemblyName = "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a") =>
		SerializedBinaryObject.Serialize(BitmapTypeName, "Data", assemblyName, imageBytes);

	public const string SystemDrawingAssemblyName = "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";

	/// <summary>Ports baseline SerializationUtilities.SerializeIcon (System.Drawing.Icon wrapper).</summary>
	public static byte[] SerializeIcon(byte[] iconBytes, int width = 0, int height = 0, string assemblyName = SystemDrawingAssemblyName)
	{
		ArgumentNullException.ThrowIfNull(iconBytes);
		using var ms = new MemoryStream();
		using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
		const int libraryId = 2;
		const int arrayId = 3;
		// SerializationHeader
		writer.Write((byte)0);
		writer.Write(1);
		writer.Write(-1);
		writer.Write(1);
		writer.Write(0);
		// BinaryLibrary
		writer.Write((byte)0x0C);
		writer.Write(libraryId);
		writer.Write(assemblyName);
		// ClassWithMembersAndTypes: System.Drawing.Icon { byte[] IconData; Size IconSize; }
		writer.Write((byte)0x05);
		writer.Write(1);
		writer.Write("System.Drawing.Icon");
		writer.Write(2);
		writer.Write("IconData");
		writer.Write("IconSize");
		writer.Write((byte)7); // BinaryType.PrimitiveArray
		writer.Write((byte)4); // BinaryType.Class
		writer.Write((byte)2); // PrimitiveType.Byte
		writer.Write("System.Drawing.Size");
		writer.Write(libraryId);
		writer.Write(libraryId);
		// MemberReference then nested ClassWithMembersAndTypes System.Drawing.Size
		writer.Write((byte)0x09);
		writer.Write(arrayId);
		writer.Write((byte)0x05);
		writer.Write(-4);
		writer.Write("System.Drawing.Size");
		writer.Write(2);
		writer.Write("width");
		writer.Write("height");
		writer.Write((byte)0); // Primitive
		writer.Write((byte)0); // Primitive
		writer.Write((byte)8); // PrimitiveType.Int32
		writer.Write((byte)8);
		writer.Write(libraryId);
		writer.Write(width);
		writer.Write(height);
		// MemberReference + ArraySinglePrimitive
		writer.Write((byte)0x09);
		writer.Write(arrayId);
		writer.Write((byte)0x0F);
		writer.Write(arrayId);
		writer.Write(iconBytes.Length);
		writer.Write((byte)2);
		writer.Write(iconBytes);
		writer.Write((byte)0x0B);
		writer.Flush();
		return ms.ToArray();
	}

	public static byte[] SerializeImage(byte[] imageBytes, SerializationFormat format, string assemblyName = SystemDrawingAssemblyName)
	{
		ArgumentNullException.ThrowIfNull(imageBytes);
		bool isIcon = imageBytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(imageBytes) == 0x00010000;
		switch (format)
		{
			case SerializationFormat.BinaryFormatter:
				return isIcon ? SerializeIcon(imageBytes, 0, 0, assemblyName) : SerializeBitmap(imageBytes, assemblyName);
			case SerializationFormat.ActivatorStream:
				return (byte[])imageBytes.Clone();
			case SerializationFormat.TypeConverterByteArray:
				return isIcon ? (byte[])imageBytes.Clone() : WrapLegacyBitmapConverterBytes(imageBytes);
			default:
				throw new ArgumentOutOfRangeException(nameof(format));
		}
	}

	/// <summary>Inverse of <see cref="GetBitmapData"/>: wraps raw image bytes in the legacy ImageConverter PBrush container.</summary>
	public static byte[] WrapLegacyBitmapConverterBytes(byte[] imageBytes)
	{
		ArgumentNullException.ThrowIfNull(imageBytes);
		const int headerSize = 78;
		var output = new byte[headerSize + imageBytes.Length];
		output[0] = 0x15;
		output[1] = 0x1C;
		output[2] = 0x02;
		output[3] = 0x00;
		// PBrush marker at headerSize candidate + 12 (= 14)
		Encoding.ASCII.GetBytes("PBrush").CopyTo(output, 14);
		Buffer.BlockCopy(imageBytes, 0, output, headerSize, imageBytes.Length);
		return output;
	}

	public static byte[]? GetBitmapData(byte[] rawData)
	{
		if (rawData.Length <= 18)
			return null;
		short sig = (short)(rawData[0] | rawData[1] << 8);
		if (sig != 0x1C15)
			return null;
		short headerSize = (short)(rawData[2] | rawData[3] << 8);
		if (headerSize < 0 || rawData.Length <= headerSize + 18)
			return null;
		if (headerSize + 18 > rawData.Length || Encoding.ASCII.GetString(rawData, headerSize + 12, 6) != "PBrush")
			return null;
		if (rawData.Length < 78)
			return null;
		var newData = new byte[rawData.Length - 78];
		Buffer.BlockCopy(rawData, 78, newData, 0, newData.Length);
		return newData;
	}

	/// <summary>
	/// Ports baseline SerializedImageUtilities.GetImageData: returns the embedded image bytes for
	/// BinaryFormatter Bitmap/Icon wrappers and raw/legacy-converter streams.
	/// </summary>
	public static bool TryGetImageData(string? typeName, byte[] serializedData, SerializationFormat format, out byte[]? imageData, out string? error)
	{
		imageData = null;
		error = null;
		if (serializedData is null || serializedData.Length == 0)
		{
			error = "Image payload is empty.";
			return false;
		}
		if (MatchesType(typeName, BitmapTypeName, "System.Drawing") || MatchesType(typeName, ImageTypeName, "System.Drawing"))
		{
			switch (format)
			{
				case SerializationFormat.BinaryFormatter:
					if (!TryReadWrapperField(serializedData, "System.Drawing.Bitmap", "Data", ignoreCase: true, out imageData, out error))
						return false;
					return true;
				case SerializationFormat.ActivatorStream:
					imageData = (byte[])serializedData.Clone();
					return true;
				case SerializationFormat.TypeConverterByteArray:
					imageData = GetBitmapData(serializedData) ?? (byte[])serializedData.Clone();
					return true;
			}
		}
		if (MatchesType(typeName, IconTypeName, "System.Drawing"))
		{
			switch (format)
			{
				case SerializationFormat.BinaryFormatter:
					return TryReadWrapperField(serializedData, "System.Drawing.Icon", "IconData", ignoreCase: false, out imageData, out error);
				case SerializationFormat.ActivatorStream:
				case SerializationFormat.TypeConverterByteArray:
					imageData = (byte[])serializedData.Clone();
					return true;
			}
		}
		error = $"Unsupported serialized image type '{typeName}'.";
		return false;
	}

	public static bool TryReadWrapperField(byte[] serializedData, string expectedTypeFullName, string fieldName, bool ignoreCase, out byte[]? data, out string? error)
	{
		data = null;
		error = null;
		if (!SerializedBinaryObject.TryParse(serializedData, out var wrapper, out error) || wrapper is null)
		{
			error ??= "Could not parse BinaryFormatter wrapper.";
			return false;
		}
		if (!string.Equals(wrapper.TypeName, expectedTypeFullName, StringComparison.Ordinal))
		{
			error = $"Serialized object is '{wrapper.TypeName}', expected '{expectedTypeFullName}'.";
			return false;
		}
		var fields = wrapper.MemberNames;
		var matched = fields.FirstOrDefault(n => string.Equals(n, fieldName, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
		if (matched is null)
		{
			error = $"Serialized object has no '{fieldName}' field.";
			return false;
		}
		data = (byte[])wrapper.Data.Clone();
		return true;
	}

	/// <summary>Creates a serialized System.Drawing.Bitmap or Icon resource element from a file path.</summary>
	public static ResourceElementOptions CreateSerializedImage(string filename)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(filename);
		var data = File.ReadAllBytes(filename);
		return CreateSerializedImage(data, filename);
	}

	public static ResourceElementOptions CreateSerializedImage(byte[] data, string filename)
	{
		ArgumentNullException.ThrowIfNull(data);
		string typeName;
		byte[] serializedData;
		bool isIcon = filename.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
			(data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 0x00010000);
		if (isIcon)
		{
			serializedData = SerializeIcon(data, 0, 0, SystemDrawingAssemblyName);
			typeName = IconTypeName + ", " + SystemDrawingAssemblyName;
		}
		else
		{
			serializedData = SerializeBitmap(data, SystemDrawingAssemblyName);
			typeName = BitmapTypeName + ", " + SystemDrawingAssemblyName;
		}
		return new ResourceElementOptions
		{
			Name = Path.GetFileName(filename),
			Type = ResourceElementType.SerializedType,
			TypeName = typeName,
			Data = serializedData,
			Format = SerializationFormat.BinaryFormatter,
		};
	}

	internal static bool TryLocateImage(byte[] data, out int offset, out int length, out string format, out string? error)
	{
		offset = 0;
		length = 0;
		format = string.Empty;
		error = null;
		if (data is null || data.Length < 4)
		{
			error = "Serialized image data is empty.";
			return false;
		}
		int start = FindSignature(data);
		if (start < 0)
		{
			error = "No recognizable PNG/GIF/BMP/JPEG/TIFF/ICO stream was found in the serialized image payload.";
			return false;
		}
		format = GetFormatName(data, start);
		int end = FindImageEnd(data, start, format);
		if (end <= start || end > data.Length)
			end = data.Length;
		offset = start;
		length = end - start;
		return true;
	}

	private static int FindSignature(byte[] data)
	{
		byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
		for (int i = 0; i <= data.Length - 4; i++)
		{
			if (i + png.Length <= data.Length && data.AsSpan(i, png.Length).SequenceEqual(png))
				return i;
			if (data[i] == (byte)'B' && data[i + 1] == (byte)'M')
				return i;
			if (data[i] == (byte)'G' && data[i + 1] == (byte)'I' && data[i + 2] == (byte)'F' && data[i + 3] == (byte)'8')
				return i;
			if (data[i] == 0xFF && data[i + 1] == 0xD8 && data[i + 2] == 0xFF)
				return i;
			if (data[i] == (byte)'I' && data[i + 1] == (byte)'I' && data[i + 2] == 0x2A && data[i + 3] == 0)
				return i;
			if (data[i] == (byte)'M' && data[i + 1] == (byte)'M' && data[i + 2] == 0 && data[i + 3] == 0x2A)
				return i;
			if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && data[i + 3] == 0)
				return i;
		}
		return -1;
	}

	private static string GetFormatName(byte[] data, int start)
	{
		if (data[start] == 0x89) return "PNG";
		if (data[start] == (byte)'B' && data[start + 1] == (byte)'M') return "BMP";
		if (data[start] == (byte)'G') return "GIF";
		if (data[start] == 0xFF) return "JPEG";
		if (data[start] is (byte)'I' or (byte)'M') return "TIFF";
		return "ICON";
	}

	private static int FindImageEnd(byte[] data, int start, string format)
	{
		switch (format)
		{
			case "PNG":
			{
				int pos = start + 8;
				while (pos + 12 <= data.Length)
				{
					int chunkLen = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos)));
					if (chunkLen < 0 || pos + 12L + chunkLen > data.Length)
						return data.Length;
					bool iend = data[pos + 4] == (byte)'I' && data[pos + 5] == (byte)'E' && data[pos + 6] == (byte)'N' && data[pos + 7] == (byte)'D';
					pos += 12 + chunkLen;
					if (iend)
						return pos;
				}
				return data.Length;
			}
			case "BMP":
				if (start + 6 <= data.Length)
				{
					uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 2));
					if (size > 14 && start + (long)size <= data.Length)
						return start + (int)size;
				}
				return data.Length;
			case "GIF":
			{
				for (int i = start + 6; i < data.Length; i++)
				{
					if (data[i] == 0x3B)
						return i + 1;
				}
				return data.Length;
			}
			case "JPEG":
			{
				for (int i = start + 3; i + 1 < data.Length; i++)
				{
					if (data[i] == 0xFF && data[i + 1] == 0xD9)
						return i + 2;
				}
				return data.Length;
			}
			case "ICON":
			{
				if (start + 6 <= data.Length)
				{
					int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 4));
					int dirEnd = start + 6 + count * 16;
					int end = dirEnd;
					for (int i = 0; i < count; i++)
					{
						int entry = start + 6 + i * 16;
						if (entry + 16 > data.Length)
							return data.Length;
						int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 8));
						int off = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
						if (size > 0 && off > 0 && start + off + size <= data.Length)
							end = Math.Max(end, start + off + size);
					}
					return Math.Min(end, data.Length);
				}
				return data.Length;
			}
			default:
				return data.Length;
		}
	}
}

/// <summary>One decoded frame of an ImageListStreamer payload (top-down BGRA).</summary>
public sealed class ImageListFrame
{
	public int Index { get; internal set; }
	public int Width { get; internal set; }
	public int Height { get; internal set; }
	public byte[] Bgra { get; internal set; } = Array.Empty<byte>();
	public int AtlasX { get; internal set; }
	public int AtlasY { get; internal set; }
	/// <summary>Byte offset of the frame atlas tile in the (uncompressed) native image list stream.</summary>
	public long PixelOffset { get; internal set; }
}

/// <summary>
/// Cross-platform parser/writer for the binary payload serialized by WinForms
/// System.Windows.Forms.ImageListStreamer. Verified layout: outer BinaryFormatter wrapper (field
/// "Data" byte[]), inner optional "MSFt" RLE compression, 28-byte COMCTL32 ILHEAD, color
/// BITMAPFILEHEADER+BITMAPINFOHEADER DIB atlas (4 tiles per row) and optional 1bpp mask DIB.
/// Frames are exposed as top-down 32-bit BGRA; replacing/adding/removing frames rebuilds the DIB
/// atlas while unchanged data is returned byte-identically.
/// </summary>
public sealed class ImageListStreamerDocument
{
	private readonly SerializedBinaryObject _wrapper;
	private readonly byte[] _innerUncompressed;
	private readonly byte[] _trailer;
	private readonly bool _hadMask;
	private readonly int _tileColumns;
	private readonly int _colorBitsOffset;
	private readonly int _maskBitsOffset;
	private readonly byte[] _header;
	private readonly int _colorBitCount;
	private readonly List<ImageListFrame> _frames = new();
	private bool _modified;

	public byte[] OriginalBytes { get; }
	public byte[] InnerData => (byte[])_wrapper.Data.Clone();
	public int ColorBitCount => _colorBitCount;
	public int ColorDepth => _colorBitCount switch { <= 4 => 4, <= 8 => 8, <= 16 => 16, <= 24 => 24, _ => 32 };
	public int ImageWidth { get; }
	public int ImageHeight { get; }
	public int FrameCount => _frames.Count;
	public IReadOnlyList<ImageListFrame> Frames => _frames;
	public bool IsCompressed { get; }
	public uint BackgroundColor { get; }
	public int TileColumns => _tileColumns;
	public int ColorAtlasWidth { get; }
	public int ColorAtlasHeight { get; }
	public int ColorDibBitsOffset => _colorBitsOffset;
	public int MaskDibBitsOffset => _maskBitsOffset;
	public bool IsModified => _modified;

	private ImageListStreamerDocument(byte[] originalBytes, SerializedBinaryObject wrapper, byte[] innerUncompressed, bool compressed,
		byte[] header, int cx, int cy, uint bkColor, ushort flags, byte[] trailer, int colorBitsOffset, int maskBitsOffset,
		int colorWidth, int colorHeight, int colorBitCount, List<ImageListFrame> frames)
	{
		_colorBitCount = colorBitCount;
		OriginalBytes = originalBytes;
		_wrapper = wrapper;
		_innerUncompressed = innerUncompressed;
		IsCompressed = compressed;
		_header = header;
		ImageWidth = cx;
		ImageHeight = cy;
		BackgroundColor = bkColor;
		_trailer = trailer;
		_hadMask = (flags & 0x1) != 0;
		_colorBitsOffset = colorBitsOffset;
		_maskBitsOffset = maskBitsOffset;
		ColorAtlasWidth = colorWidth;
		ColorAtlasHeight = colorHeight;
		_tileColumns = cx > 0 && colorWidth >= cx && colorWidth % cx == 0 ? colorWidth / cx : Math.Max(1, frames.Count);
		_frames.AddRange(frames);
		RenumberFrames();
	}

	public static bool TryParse(byte[] serializedData, out ImageListStreamerDocument? document, out string? error)
	{
		document = null;
		error = null;
		if (serializedData is null || serializedData.Length == 0)
		{
			error = "ImageListStreamer payload is empty.";
			return false;
		}
		if (!SerializedBinaryObject.TryParse(serializedData, out var wrapper, out error) || wrapper is null)
		{
			error ??= "Could not parse ImageListStreamer BinaryFormatter wrapper.";
			return false;
		}
		if (!ImageListDataCodec.TryParseInner(wrapper.Data, out var innerData, out error) || innerData is null)
			return false;
		document = new ImageListStreamerDocument(serializedData, wrapper, innerData.InnerBytes, innerData.Compressed,
			innerData.Header, innerData.ImageWidth, innerData.ImageHeight, innerData.BackgroundColor, innerData.Flags,
			innerData.Trailer, innerData.ColorBitsOffset, innerData.MaskBitsOffset, innerData.ColorWidth, innerData.ColorHeight,
			innerData.ColorBitCount, innerData.Frames);
		return true;
	}

	public static bool TryParseSerializedData(byte[] serializedData, out ImageListStreamerDocument? document, out string? error) =>
		TryParse(serializedData, out document, out error);

	public ImageListFrame ReplaceFrame(int index, byte[] bgra, int width, int height)
	{
		if (index < 0 || index >= _frames.Count)
			throw new ArgumentOutOfRangeException(nameof(index));
		var scaled = ScaleToFrame(bgra, width, height, ImageWidth, ImageHeight);
		_frames[index].Bgra = scaled;
		_frames[index].Width = ImageWidth;
		_frames[index].Height = ImageHeight;
		_modified = true;
		return _frames[index];
	}

	public ImageListFrame AddFrame(byte[] bgra, int width, int height)
	{
		var scaled = ScaleToFrame(bgra, width, height, ImageWidth, ImageHeight);
		var frame = new ImageListFrame { Index = _frames.Count, Width = ImageWidth, Height = ImageHeight, Bgra = scaled };
		_frames.Add(frame);
		_modified = true;
		RenumberFrames();
		return frame;
	}

	public void RemoveFrame(int index)
	{
		if (index < 0 || index >= _frames.Count)
			throw new ArgumentOutOfRangeException(nameof(index));
		if (_frames.Count <= 1)
			throw new InvalidOperationException("It's not possible to remove the last image from an image list.");
		_frames.RemoveAt(index);
		_modified = true;
		RenumberFrames();
	}

	public ImageListFrame ReplaceFrameFromImageBytes(int index, byte[] imageFileBytes)
	{
		if (!SimpleImageCodec.TryDecode(imageFileBytes, out int w, out int h, out var bgra, out var error))
			throw new InvalidDataException(error ?? "Could not decode image.");
		return ReplaceFrame(index, bgra, w, h);
	}

	public ImageListFrame AddFrameFromImageBytes(byte[] imageFileBytes)
	{
		if (!SimpleImageCodec.TryDecode(imageFileBytes, out int w, out int h, out var bgra, out var error))
			throw new InvalidDataException(error ?? "Could not decode image.");
		return AddFrame(bgra, w, h);
	}

	public byte[] ToBytes()
	{
		if (!_modified)
			return (byte[])OriginalBytes.Clone();
		if (_frames.Count == 0)
			throw new InvalidOperationException("It's not possible to create an empty image list.");
		var inner = ImageListDataCodec.RebuildInner(_header, _frames, ImageWidth, ImageHeight, _tileColumns, _hadMask, _trailer, ColorDepth);
		var bytes = _wrapper.ReplaceData(inner);
		// Optional compressed bytes were fed to RebuildInner as uncompressed; compress here.
		if (IsCompressed)
		{
			var compressedInner = ImageListDataCodec.EncodeInnerBytes(inner, compressed: true);
			bytes = _wrapper.ReplaceData(compressedInner);
		}
		return bytes;
	}

	private void RenumberFrames()
	{
		for (int i = 0; i < _frames.Count; i++)
		{
			_frames[i].Index = i;
			_frames[i].AtlasX = (i % Math.Max(1, _tileColumns)) * ImageWidth;
			_frames[i].AtlasY = (i / Math.Max(1, _tileColumns)) * ImageHeight;
		}
	}

	private static byte[] ScaleToFrame(byte[] bgra, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
	{
		if (bgra is null || srcWidth <= 0 || srcHeight <= 0 || bgra.Length < srcWidth * srcHeight * 4)
			throw new ArgumentException("Frame pixels must be top-down BGRA with width*height*4 bytes.", nameof(bgra));
		var dst = new byte[dstWidth * dstHeight * 4];
		for (int y = 0; y < dstHeight; y++)
		{
			int sy = Math.Min(srcHeight - 1, y * srcHeight / Math.Max(1, dstHeight));
			for (int x = 0; x < dstWidth; x++)
			{
				int sx = Math.Min(srcWidth - 1, x * srcWidth / Math.Max(1, dstWidth));
				int si = (sy * srcWidth + sx) * 4;
				int di = (y * dstWidth + x) * 4;
				dst[di] = bgra[si];
				dst[di + 1] = bgra[si + 1];
				dst[di + 2] = bgra[si + 2];
				dst[di + 3] = bgra[si + 3];
			}
		}
		return dst;
	}
}

internal sealed class ParsedImageListInner
{
	public byte[] InnerBytes { get; init; } = Array.Empty<byte>();
	public bool Compressed { get; init; }
	public byte[] Header { get; init; } = Array.Empty<byte>();
	public ushort Flags { get; init; }
	public int ImageWidth { get; init; }
	public int ImageHeight { get; init; }
	public uint BackgroundColor { get; init; }
	public byte[] Trailer { get; init; } = Array.Empty<byte>();
	public int ColorBitsOffset { get; init; }
	public int MaskBitsOffset { get; init; }
	public int ColorWidth { get; init; }
	public int ColorHeight { get; init; }
	public int ColorBitCount { get; init; } = 32;
	public List<ImageListFrame> Frames { get; init; } = new();
}

internal sealed class ParsedDib
{
	public int Width;
	public int Height;
	public int BitCount;
	public bool TopDown;
	public uint Compression;
	public int BitsOffset;
	public int Stride;
	public byte[] Bits = Array.Empty<byte>();
	public (byte B, byte G, byte R, byte A)[] Palette = Array.Empty<(byte, byte, byte, byte)>();
	public int TotalSize;
	public byte[] Raw = Array.Empty<byte>();
	public (byte B, byte G, byte R, byte A) GetPixel(int x, int y)
	{
		if (x < 0 || y < 0 || x >= Width || y >= Height)
			return (0, 0, 0, 0);
		int row = TopDown ? y : Height - 1 - y;
		int rowStart = row * Stride;
		switch (BitCount)
		{
			case 32:
			{
				int i = rowStart + x * 4;
				return (Bits[i], Bits[i + 1], Bits[i + 2], Bits[i + 3] == 0 ? (byte)255 : Bits[i + 3]);
			}
			case 24:
			{
				int i = rowStart + x * 3;
				return (Bits[i], Bits[i + 1], Bits[i + 2], 255);
			}
			case 16:
			{
				int i = rowStart + x * 2;
				ushort v = BinaryPrimitives.ReadUInt16LittleEndian(Bits.AsSpan(i));
				byte r = (byte)(((v >> 10) & 0x1F) * 255 / 31);
				byte g = (byte)(((v >> 5) & 0x1F) * 255 / 31);
				byte b = (byte)((v & 0x1F) * 255 / 31);
				return (b, g, r, 255);
			}
			case 8:
			case 4:
			case 1:
			{
				int index;
				if (BitCount == 8)
					index = Bits[rowStart + x];
				else if (BitCount == 4)
				{
					byte b = Bits[rowStart + x / 2];
					index = (x % 2 == 0) ? (b >> 4) : (b & 0x0F);
				}
				else
				{
					byte b = Bits[rowStart + x / 8];
					index = (b >> (7 - x % 8)) & 1;
				}
				if (index >= 0 && index < Palette.Length)
					return Palette[index];
				return (0, 0, 0, 255);
			}
			default:
				return (0, 0, 0, 255);
		}
	}
	public bool GetMaskBit(int x, int y)
	{
		if (x < 0 || y < 0 || x >= Width || y >= Height)
			return false;
		int row = TopDown ? y : Height - 1 - y;
		byte b = Bits[row * Stride + x / 8];
		return ((b >> (7 - x % 8)) & 1) != 0;
	}
}

internal static class ImageListDataCodec
{
	public static bool TryParseInner(byte[] input, out ParsedImageListInner? result, out string? error)
	{
		result = null;
		error = null;
		if (input is null || input.Length < 28)
		{
			error = "ImageListStreamer data is truncated.";
			return false;
		}
		bool compressed = input.Length >= 4 && input[0] == (byte)'M' && input[1] == (byte)'S' && input[2] == (byte)'F' && input[3] == (byte)'t';
		byte[] raw;
		if (compressed)
		{
			raw = DecodeRle(input.AsSpan(4));
			if (raw.Length < 28)
			{
				error = "Compressed ImageListStreamer data is invalid.";
				return false;
			}
		}
		else
			raw = input;
		try
		{
			ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(raw);
			ushort version = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2));
			if (magic != 0x4C49 || version != 0x0101)
			{
				error = "ImageListStreamer data does not start with the IL 1.1 header.";
				return false;
			}
			int count = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(4));
			int cx = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(10));
			int cy = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(12));
			uint bk = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(14));
			ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(18));
			if (cx <= 0 || cy <= 0 || cx > 1024 || cy > 1024)
			{
				error = "Invalid ImageListStreamer image dimensions.";
				return false;
			}
			int pos = 28;
			if (!TryParseDib(raw, ref pos, out var color, out error))
				return false;
			ParsedDib? mask = null;
			if ((flags & 0x1) != 0)
			{
				if (!TryParseDib(raw, ref pos, out mask, out error))
					return false;
			}
			var trailer = raw.AsSpan(pos).ToArray();
			int tileColumns = color.Width >= cx && color.Width % cx == 0 ? color.Width / cx : Math.Max(1, count);
			if (tileColumns <= 0)
				tileColumns = 1;
			var frames = new List<ImageListFrame>();
			for (int i = 0; i < count; i++)
			{
				int tileX = (i % tileColumns) * cx;
				int tileY = (i / tileColumns) * cy;
				var bgra = new byte[cx * cy * 4];
				for (int y = 0; y < cy; y++)
				{
					for (int x = 0; x < cx; x++)
					{
						int ax = tileX + x;
						int ay = tileY + y;
						var p = color.GetPixel(ax, ay);
						byte alpha = p.A;
						if (mask is not null && mask.GetMaskBit(ax, ay))
							alpha = 0;
						int di = (y * cx + x) * 4;
						bgra[di] = p.B;
						bgra[di + 1] = p.G;
						bgra[di + 2] = p.R;
						bgra[di + 3] = alpha;
					}
				}
				frames.Add(new ImageListFrame
				{
					Index = i,
					Width = cx,
					Height = cy,
					Bgra = bgra,
					AtlasX = tileX,
					AtlasY = tileY,
					PixelOffset = color.BitsOffset,
				});
			}
			result = new ParsedImageListInner
			{
				InnerBytes = raw,
				Compressed = compressed,
				Header = raw.AsSpan(0, 28).ToArray(),
				Flags = flags,
				ImageWidth = cx,
				ImageHeight = cy,
				BackgroundColor = bk,
				Trailer = trailer,
				ColorBitsOffset = color.BitsOffset,
				MaskBitsOffset = mask?.BitsOffset ?? -1,
				ColorWidth = color.Width,
				ColorHeight = color.Height,
				ColorBitCount = color.BitCount,
				Frames = frames,
			};
			return true;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			error = ex.Message;
			return false;
		}
	}

	private static bool TryParseDib(byte[] raw, ref int pos, [NotNullWhen(true)] out ParsedDib? dib, out string? error)
	{
		dib = null;
		error = null;
		if (pos + 14 + 40 > raw.Length)
		{
			error = "ImageListStreamer bitmap header is truncated.";
			return false;
		}
		if (raw[pos] != (byte)'B' || raw[pos + 1] != (byte)'M')
		{
			error = "ImageListStreamer bitmap is missing the BM file header.";
			return false;
		}
		int dibStart = pos;
		uint offBits = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 10));
		int headerStart = pos + 14;
		uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart));
		if (biSize < 40 || headerStart + biSize > raw.Length)
		{
			error = "ImageListStreamer DIB header size is invalid.";
			return false;
		}
		int width = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(headerStart + 4));
		int height = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(headerStart + 8));
		ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(headerStart + 14));
		uint compression = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 16));
		uint sizeImage = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 20));
		uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 32));
		if (width <= 0 || height == 0 || (bitCount != 1 && bitCount != 4 && bitCount != 8 && bitCount != 16 && bitCount != 24 && bitCount != 32) || compression != 0)
		{
			error = $"Unsupported ImageListStreamer DIB format (width={width}, height={height}, bpp={bitCount}, compression={compression}).";
			return false;
		}
		int paletteCount = bitCount <= 8 ? (clrUsed > 0 ? (int)clrUsed : 1 << bitCount) : (int)clrUsed;
		int paletteOffset = headerStart + (int)biSize;
		int paletteBytes = paletteCount * 4;
		if (paletteOffset + paletteBytes > raw.Length)
		{
			error = "ImageListStreamer DIB palette is truncated.";
			return false;
		}
		var palette = new (byte B, byte G, byte R, byte A)[paletteCount];
		for (int i = 0; i < paletteCount; i++)
		{
			int p = paletteOffset + i * 4;
			palette[i] = (raw[p], raw[p + 1], raw[p + 2], 255);
		}
		int absHeight = Math.Abs(height);
		int stride = ((width * bitCount + 31) / 32) * 4;
		int bitsOffset = offBits > 0 && offBits >= (uint)(headerStart - dibStart + biSize + paletteBytes) && dibStart + offBits < raw.Length
			? dibStart + (int)offBits
			: paletteOffset + paletteBytes;
		int computedSize = stride * absHeight;
		int bitsLength = sizeImage > 0 && sizeImage >= computedSize && bitsOffset + sizeImage <= raw.Length ? (int)sizeImage : computedSize;
		if (bitsOffset + bitsLength > raw.Length)
		{
			error = "ImageListStreamer DIB bits are truncated.";
			return false;
		}
		dib = new ParsedDib
		{
			Width = width,
			Height = absHeight,
			BitCount = bitCount,
			TopDown = height < 0,
			Compression = compression,
			BitsOffset = bitsOffset,
			Stride = stride,
			Bits = raw.AsSpan(bitsOffset, bitsLength).ToArray(),
			Palette = palette,
			TotalSize = bitsOffset + bitsLength - dibStart,
			Raw = raw.AsSpan(dibStart, bitsOffset + bitsLength - dibStart).ToArray(),
		};
		pos = bitsOffset + bitsLength;
		return true;
	}

	public static byte[] RebuildInner(byte[] originalHeader, IReadOnlyList<ImageListFrame> frames, int cx, int cy,
		int tileColumns, bool hadMask, byte[] trailer, int colorDepth = 32)
	{
		if (frames.Count == 0)
			throw new InvalidOperationException("It's not possible to create an empty image list.");
		if (cx < 1 || cx > 256 || cy < 1 || cy > 256)
			throw new ArgumentOutOfRangeException(nameof(cx), "ImageList dimensions must be between 1 and 256 pixels.");
		tileColumns = Math.Max(1, tileColumns);
		colorDepth = colorDepth is 4 or 8 or 16 or 24 ? colorDepth : 32;
		int atlasWidth = cx * tileColumns;
		int rows = Math.Max(1, (frames.Count + tileColumns - 1) / tileColumns);
		int atlasHeight = cy * rows;
		var header = (byte[])originalHeader.Clone();
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)frames.Count);
		ushort oldMax = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
		ushort newMax = (ushort)Math.Max(oldMax, frames.Count);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), newMax);
		ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(18));
		ushort newFlags = (ushort)((flags & ~0x00FE) | (ushort)(colorDepth & 0xFE) | (hadMask ? 0x0001 : 0));
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), newFlags);

		// Build a top-down atlas of BGRA pixels from the frames.
		var atlas = new byte[atlasWidth * atlasHeight * 4];
		for (int fi = 0; fi < frames.Count; fi++)
		{
			var frame = frames[fi];
			if (frame.Width != cx || frame.Height != cy)
				throw new ArgumentException($"Frame {fi} is {frame.Width}x{frame.Height} pixels, expected {cx}x{cy}. Scale frames before rebuilding the image list.");
			if (frame.Bgra is null || frame.Bgra.Length != cx * cy * 4)
				throw new ArgumentException($"Frame {fi} must contain exactly {cx * cy * 4} BGRA bytes for a {cx}x{cy} image list.");
			int tileX = (fi % tileColumns) * cx;
			int tileY = (fi / tileColumns) * cy;
			for (int y = 0; y < cy; y++)
				Buffer.BlockCopy(frame.Bgra, y * cx * 4, atlas, ((tileY + y) * atlasWidth + tileX) * 4, cx * 4);
		}
		var color = EncodeDibAtlas(atlas, atlasWidth, atlasHeight, colorDepth);

		byte[]? mask = null;
		if (hadMask)
		{
			int stride = ((atlasWidth + 31) / 32) * 4;
			int maskBitsSize = stride * atlasHeight;
			mask = new byte[62 + maskBitsSize];
			WriteDibHeader(mask, atlasWidth, atlasHeight, 1, 62, maskBitsSize);
			// bit 1 = transparent
			mask[54] = 0; mask[55] = 0; mask[56] = 0; mask[57] = 0;
			mask[58] = 0xFF; mask[59] = 0xFF; mask[60] = 0xFF; mask[61] = 0;
			for (int y = 0; y < atlasHeight; y++)
			{
				int dstRow = atlasHeight - 1 - y;
				int rowStart = 62 + dstRow * stride;
				for (int x = 0; x < atlasWidth; x++)
				{
					byte alpha = atlas[(y * atlasWidth + x) * 4 + 3];
					if (alpha == 0)
					{
						int byteIndex = rowStart + x / 8;
						mask[byteIndex] |= (byte)(0x80 >> (x % 8));
					}
				}
			}
		}

		using var ms = new MemoryStream();
		ms.Write(header);
		ms.Write(color);
		if (mask is not null)
			ms.Write(mask);
		if (trailer is { Length: > 0 })
			ms.Write(trailer);
		return ms.ToArray();
	}

	private static byte[] EncodeDibAtlas(byte[] topDownBgra, int width, int height, int bpp)
	{
		if (bpp == 32)
		{
			int bitsSize = width * height * 4;
			var dib = new byte[54 + bitsSize];
			WriteDibHeader(dib, width, height, 32, 54, bitsSize);
			for (int y = 0; y < height; y++)
			{
				int dstRow = height - 1 - y;
				Buffer.BlockCopy(topDownBgra, y * width * 4, dib, 54 + dstRow * width * 4, width * 4);
			}
			return dib;
		}
		if (bpp == 24)
		{
			int stride = ((width * 24 + 31) / 32) * 4;
			int bitsSize = stride * height;
			var dib = new byte[54 + bitsSize];
			WriteDibHeader(dib, width, height, 24, 54, bitsSize);
			for (int y = 0; y < height; y++)
			{
				int dstRow = height - 1 - y;
				int rowStart = 54 + dstRow * stride;
				for (int x = 0; x < width; x++)
				{
					int si = (y * width + x) * 4;
					int di = rowStart + x * 3;
					dib[di] = topDownBgra[si];
					dib[di + 1] = topDownBgra[si + 1];
					dib[di + 2] = topDownBgra[si + 2];
				}
			}
			return dib;
		}
		if (bpp == 16)
		{
			int stride = ((width * 16 + 31) / 32) * 4;
			int bitsSize = stride * height;
			var dib = new byte[54 + bitsSize];
			WriteDibHeader(dib, width, height, 16, 54, bitsSize);
			for (int y = 0; y < height; y++)
			{
				int dstRow = height - 1 - y;
				int rowStart = 54 + dstRow * stride;
				for (int x = 0; x < width; x++)
				{
					int si = (y * width + x) * 4;
					byte b = topDownBgra[si], g = topDownBgra[si + 1], r = topDownBgra[si + 2];
					ushort v = (ushort)(((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3));
					BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(rowStart + x * 2), v);
				}
			}
			return dib;
		}
		// 4/8 bpp indexed palette built from the atlas colors (<= 2^bpp distinct colors kept exact).
		int paletteSize = bpp == 8 ? 256 : 16;
		var colors = new List<(byte B, byte G, byte R, byte A)>();
		var exact = new Dictionary<uint, int>();
		for (int i = 0; i < topDownBgra.Length && colors.Count < paletteSize; i += 4)
		{
			byte b = topDownBgra[i], g = topDownBgra[i + 1], r = topDownBgra[i + 2], a = topDownBgra[i + 3];
			if (a == 0) continue;
			uint key = ((uint)r << 16) | ((uint)g << 8) | b;
			if (!exact.ContainsKey(key))
			{
				exact[key] = colors.Count;
				colors.Add((b, g, r, 255));
			}
		}
		if (colors.Count == 0)
			colors.Add((0, 0, 0, 255));
		while (colors.Count < paletteSize)
			colors.Add(colors[colors.Count - 1]);
		Int32 stride2 = ((width * bpp + 31) / 32) * 4;
		int bitsSize2 = stride2 * height;
		int paletteOffset = 54;
		var dib2 = new byte[paletteOffset + paletteSize * 4 + bitsSize2];
		WriteDibHeader(dib2, width, height, bpp, paletteSize * 4 + paletteOffset, bitsSize2);
		for (int p = 0; p < paletteSize; p++)
		{
			int po = paletteOffset + p * 4;
			dib2[po] = colors[p].B;
			dib2[po + 1] = colors[p].G;
			dib2[po + 2] = colors[p].R;
			dib2[po + 3] = 0;
		}
		int bitsOffset = paletteOffset + paletteSize * 4;
		for (int y = 0; y < height; y++)
		{
			int dstRow = height - 1 - y;
			int rowStart = bitsOffset + dstRow * stride2;
			for (int x = 0; x < width; x++)
			{
				int si = (y * width + x) * 4;
				byte b = topDownBgra[si], g = topDownBgra[si + 1], r = topDownBgra[si + 2], a = topDownBgra[si + 3];
				int idx;
				if (a == 0) idx = 0;
				else
				{
					uint key = ((uint)r << 16) | ((uint)g << 8) | b;
					if (exact.TryGetValue(key, out var found)) idx = found;
					else idx = FindNearestColor(colors, b, g, r);
				}
				if (bpp == 8)
					dib2[rowStart + x] = (byte)Math.Clamp(idx, 0, 255);
				else
				{
					int byteIndex = rowStart + x / 2;
					if ((x & 1) == 0)
						dib2[byteIndex] = (byte)((dib2[byteIndex] & 0x0F) | ((idx & 0x0F) << 4));
					else
						dib2[byteIndex] = (byte)((dib2[byteIndex] & 0xF0) | (idx & 0x0F));
				}
			}
		}
		return dib2;
	}

	private static int FindNearestColor(List<(byte B, byte G, byte R, byte A)> colors, byte b, byte g, byte r)
	{
		int best = 0;
		long bestDist = long.MaxValue;
		for (int i = 0; i < colors.Count; i++)
		{
			int db = colors[i].B - b, dg = colors[i].G - g, dr = colors[i].R - r;
			long dist = (long)db * db + (long)dg * dg + (long)dr * dr;
			if (dist < bestDist) { bestDist = dist; best = i; }
		}
		return best;
	}

	private static void WriteDibHeader(byte[] data, int width, int height, int bpp, int offBits, int sizeImage)
	{
		data[0] = (byte)'B';
		data[1] = (byte)'M';
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), (uint)offBits);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), (uint)offBits);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
		BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
		BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), (ushort)bpp);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(30), 0);
		BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(34), (uint)sizeImage);
	}

	public static byte[] EncodeInnerBytes(byte[] inner, bool compressed)
	{
		if (!compressed)
			return inner;
		var encoded = EncodeRle(inner);
		var output = new byte[4 + encoded.Length];
		output[0] = (byte)'M'; output[1] = (byte)'S'; output[2] = (byte)'F'; output[3] = (byte)'t';
		Buffer.BlockCopy(encoded, 0, output, 4, encoded.Length);
		return output;
	}

	public static byte[] DecodeRle(ReadOnlySpan<byte> encoded)
	{
		var output = new List<byte>(Math.Max(16, encoded.Length * 2));
		for (int i = 0; i + 1 < encoded.Length; i += 2)
		{
			byte count = encoded[i];
			byte value = encoded[i + 1];
			for (int j = 0; j < count; j++)
				output.Add(value);
		}
		return output.ToArray();
	}

	public static byte[] EncodeRle(ReadOnlySpan<byte> data)
	{
		var output = new List<byte>(data.Length);
		int i = 0;
		while (i < data.Length)
		{
			byte value = data[i];
			int count = 1;
			while (i + count < data.Length && data[i + count] == value && count < 255 * 2)
				count++;
			int remaining = count;
			while (remaining > 0)
			{
				int chunk = Math.Min(255, remaining);
				output.Add((byte)chunk);
				output.Add(value);
				remaining -= chunk;
			}
			i += count;
		}
		if (output.Count % 2 != 0)
			output.Add(0);
		return output.ToArray();
	}
}

/// <summary>Public helper to build/parse ImageListStreamer resource payloads.</summary>
public static class ImageListStreamerCodec
{
	public const string AssemblyName = "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

	public static bool TryParse(byte[] serializedData, out ImageListStreamerDocument? document, out string? error) =>
		ImageListStreamerDocument.TryParse(serializedData, out document, out error);

	public static bool TryParseRawInner(byte[] innerBytes, out IReadOnlyList<ImageListFrame>? frames, out string? error)
	{
		frames = null;
		if (!ImageListDataCodec.TryParseInner(innerBytes, out var parsed, out error) || parsed is null)
			return false;
		frames = parsed.Frames;
		return true;
	}

	public const string ImageListStreamerTypeName = "System.Windows.Forms.ImageListStreamer";
	public const string ImageListStreamerAssemblyQualifiedTypeName = "System.Windows.Forms.ImageListStreamer, " + AssemblyName;

	public static bool IsImageListStreamerType(string? typeName) =>
		SerializedImageUtilities.MatchesType(typeName, ImageListStreamerTypeName, "System.Windows.Forms");

	public static bool TryGetSerializedData(byte[] serializedData, string? typeName, out byte[]? innerData, out string? error)
	{
		innerData = null;
		error = null;
		if (!string.IsNullOrEmpty(typeName) && !IsImageListStreamerType(typeName))
		{
			error = $"Unsupported serialized type '{typeName}'.";
			return false;
		}
		if (!SerializedBinaryObject.TryParse(serializedData, out var wrapper, out error) || wrapper is null)
		{
			error ??= "Could not parse ImageListStreamer BinaryFormatter wrapper.";
			return false;
		}
		if (!string.Equals(wrapper.TypeName, ImageListStreamerTypeName, StringComparison.Ordinal))
		{
			error = $"Serialized object is '{wrapper.TypeName}', expected '{ImageListStreamerTypeName}'.";
			return false;
		}
		if (!wrapper.MemberNames.Any(n => string.Equals(n, "Data", StringComparison.Ordinal)))
		{
			error = "Serialized ImageListStreamer has no Data field.";
			return false;
		}
		innerData = (byte[])wrapper.Data.Clone();
		return true;
	}

	public static byte[] Serialize(string typeName, byte[] wrapperData, string assemblyName = AssemblyName)
	{
		return SerializedBinaryObject.Serialize(ImageListStreamerTypeName, "Data", assemblyName, wrapperData);
	}

	public static byte[] CreateSerializedPayload(int width, int height, bool hasMask,
		IEnumerable<byte[]> framesBgra, bool compressed = false, uint backgroundColor = 0xFFFFFFFF,
		string? assemblyName = null, ushort colorFlags = 0x20) =>
		CreateSerializedPayload(width, height, hasMask, framesBgra, compressed, backgroundColor, assemblyName, colorFlags, 32);

	public static byte[] CreateSerializedPayload(int width, int height, bool hasMask,
		IEnumerable<byte[]> framesBgra, bool compressed, uint backgroundColor,
		string? assemblyName, ushort colorFlags, int colorDepth)
	{
		if (framesBgra is null)
			throw new ArgumentNullException(nameof(framesBgra));
		if (width < 1 || width > 256 || height < 1 || height > 256)
			throw new ArgumentOutOfRangeException(nameof(width), "ImageList dimensions must be between 1 and 256 pixels.");
		if (colorDepth is not (4 or 8 or 16 or 24 or 32))
			throw new ArgumentOutOfRangeException(nameof(colorDepth));
		var frames = new List<ImageListFrame>();
		foreach (var bgra in framesBgra)
		{
			if (bgra is null || bgra.Length != width * height * 4)
				throw new ArgumentException($"Every frame must contain exactly {width * height * 4} BGRA bytes for a {width}x{height} image list.", nameof(framesBgra));
			frames.Add(new ImageListFrame { Width = width, Height = height, Bgra = bgra });
		}
		if (frames.Count == 0)
			throw new InvalidOperationException("It's not possible to create an empty image list.");
		var header = new byte[28];
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0), 0x4C49);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 0x0101);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)frames.Count);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)Math.Max(8, frames.Count));
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 12);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)width);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)height);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), backgroundColor);
		ushort flags = (ushort)(0x1000 | (colorFlags & 0xFE) | (hasMask ? 1 : 0));
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), flags);
		for (int i = 0; i < 4; i++)
			BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20 + i * 2), -1);
		int tileColumns = 4;
		var inner = ImageListDataCodec.RebuildInner(header, frames, width, height, tileColumns, hasMask, Array.Empty<byte>(), colorDepth);
		var encodedInner = ImageListDataCodec.EncodeInnerBytes(inner, compressed);
		return SerializedBinaryObject.Serialize(ImageListStreamerTypeName, "Data", assemblyName ?? AssemblyName, encodedInner);
	}

	/// <summary>Creates a serialized ImageListStreamer resource element from BGRA source frames.</summary>
	public static ResourceElementOptions CreateResourceElementOptions(string name, int width, int height, int colorDepth,
		uint backgroundArgb, IEnumerable<byte[]> framesBgra, bool compressed = false)
	{
		var frames = framesBgra.ToList();
		if (frames.Count == 0)
			throw new InvalidOperationException("It's not possible to create an empty image list.");
		var payload = CreateSerializedPayload(width, height, hasMask: true, frames, compressed, backgroundArgb,
			null, (ushort)colorDepth, colorDepth);
		var options = new ResourceElementOptions
		{
			Name = name,
			Type = ResourceElementType.SerializedType,
			TypeName = ImageListStreamerAssemblyQualifiedTypeName,
			Data = payload,
			Format = SerializationFormat.BinaryFormatter,
		};
		return options;
	}

	/// <summary>
	/// Creates a serialized ImageListStreamer resource element from source frames with explicit
	/// dimensions. Each frame is scaled to the declared image-list Width/Height before encoding.
	/// </summary>
	public static ResourceElementOptions CreateResourceElementOptionsFromFrames(string name, int width, int height, int colorDepth,
		uint backgroundArgb, IEnumerable<(byte[] Bgra, int Width, int Height)> frames, bool compressed = false)
	{
		if (frames is null)
			throw new ArgumentNullException(nameof(frames));
		if (width < 1 || width > 256 || height < 1 || height > 256)
			throw new ArgumentOutOfRangeException(nameof(width), "ImageList dimensions must be between 1 and 256 pixels.");
		var scaled = new List<byte[]>();
		foreach (var frame in frames)
			scaled.Add(ScaleBgra(frame.Bgra, frame.Width, frame.Height, width, height));
		if (scaled.Count == 0)
			throw new InvalidOperationException("It's not possible to create an empty image list.");
		return CreateResourceElementOptions(name, width, height, colorDepth, backgroundArgb, scaled, compressed);
	}

	/// <summary>Creates a serialized image list element from encoded image file bytes (decoded by SimpleImageCodec).</summary>
	public static ResourceElementOptions CreateResourceElementOptionsFromImages(string name, int width, int height, int colorDepth,
		uint backgroundArgb, IEnumerable<byte[]> imageFileBytes, bool compressed = false)
	{
		var frames = new List<byte[]>();
		foreach (var image in imageFileBytes)
		{
			if (!SimpleImageCodec.TryDecode(image, out int w, out int h, out var bgra, out var error))
				throw new InvalidDataException(error ?? "Could not decode image.");
			frames.Add(ScaleBgra(bgra, w, h, width, height));
		}
		return CreateResourceElementOptions(name, width, height, colorDepth, backgroundArgb, frames, compressed);
	}

	public static bool TryReadOptions(byte[] serializedData, out int width, out int height, out int colorDepth,
		out uint backgroundArgb, out IReadOnlyList<byte[]> framesBgra, out string? error)
	{
		width = height = colorDepth = 0;
		backgroundArgb = 0xFFFFFFFF;
		framesBgra = Array.Empty<byte[]>();
		if (!ImageListStreamerDocument.TryParse(serializedData, out var document, out error) || document is null)
			return false;
		width = document.ImageWidth;
		height = document.ImageHeight;
		colorDepth = document.ColorDepth;
		backgroundArgb = document.BackgroundColor;
		framesBgra = document.Frames.Select(f => (byte[])f.Bgra.Clone()).ToList();
		return true;
	}

	public static string CheckCanUpdateData(byte[] serializedData, string? typeName)
	{
		if (!TryGetSerializedData(serializedData, typeName, out var inner, out var error) || inner is null)
			return "The new data is not an image list.";
		if (!ImageListDataCodec.TryParseInner(inner, out var parsed, out _) || parsed is null)
			return "The new data is not an image list.";
		return string.Empty;
	}

	internal static byte[] ScaleBgra(byte[] bgra, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
	{
		if (bgra is null || srcWidth <= 0 || srcHeight <= 0 || bgra.Length < srcWidth * srcHeight * 4)
			throw new ArgumentException("Frame pixels must be top-down BGRA with width*height*4 bytes.", nameof(bgra));
		if (srcWidth == dstWidth && srcHeight == dstHeight)
			return (byte[])bgra.Clone();
		var dst = new byte[dstWidth * dstHeight * 4];
		for (int y = 0; y < dstHeight; y++)
		{
			int sy = Math.Min(srcHeight - 1, (int)((long)y * srcHeight / Math.Max(1, dstHeight)));
			for (int x = 0; x < dstWidth; x++)
			{
				int sx = Math.Min(srcWidth - 1, (int)((long)x * srcWidth / Math.Max(1, dstWidth)));
				int si = (sy * srcWidth + sx) * 4;
				int di = (y * dstWidth + x) * 4;
				dst[di] = bgra[si];
				dst[di + 1] = bgra[si + 1];
				dst[di + 2] = bgra[si + 2];
				dst[di + 3] = bgra[si + 3];
			}
		}
		return dst;
	}
}

/// <summary>Minimal cross-platform BGRA decoder for PNG (8-bit, non-interlaced) and BMP.</summary>
public static class SimpleImageCodec
{
	public static bool TryDecode(byte[] data, out int width, out int height, out byte[] bgra, out string? error)
	{
		width = 0; height = 0; bgra = Array.Empty<byte>(); error = null;
		if (data is null || data.Length < 8)
		{
			error = "Image data is empty.";
			return false;
		}
		if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
			return TryDecodePng(data, out width, out height, out bgra, out error);
		if (data[0] == (byte)'B' && data[1] == (byte)'M')
			return TryDecodeBmp(data, out width, out height, out bgra, out error);
		if (data.Length >= 6 && data[0] == 0 && data[1] == 0 && (data[2] == 1 || data[2] == 2) && data[3] == 0)
			return TryDecodeIco(data, out width, out height, out bgra, out error);
		error = "Only PNG, BMP and ICO image streams can be decoded by the core codec.";
		return false;
	}

	/// <summary>Validates that the bytes look like a recognized image stream (header/dimensions/bounds).</summary>
	public static bool IsRecognizedImage(byte[]? data, out string? error)
	{
		error = null;
		if (data is null || data.Length < 8)
		{
			error = "Image data is empty.";
			return false;
		}
		if (TryDecode(data, out _, out _, out _, out _))
			return true;
		try
		{
			if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
				return HasPngDimensions(data);
			if (data[0] == (byte)'B' && data[1] == (byte)'M')
				return data.Length >= 26 && BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(18)) > 0;
			if ((data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'8') &&
				(data[4] == (byte)'7' || data[4] == (byte)'9') && data[5] == (byte)'a')
				return data.Length >= 10 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)) > 0 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)) > 0;
			if (data[0] == 0xFF && data[1] == 0xD8)
				return true;
			if (data.Length >= 26 && ((data[0] == (byte)'I' && data[1] == (byte)'I') || (data[0] == (byte)'M' && data[1] == (byte)'M')))
				return true;
		}
		catch
		{
		}
		error = "The data is not a recognized image.";
		return false;
	}

	private static bool HasPngDimensions(byte[] data) =>
		data.Length >= 24 && data[12] == (byte)'I' && data[13] == (byte)'H' && data[14] == (byte)'D' && data[15] == (byte)'R' &&
		BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) > 0 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)) > 0;

	private static bool TryDecodeIco(byte[] data, out int width, out int height, out byte[] bgra, out string? error)
	{
		width = 0; height = 0; bgra = Array.Empty<byte>(); error = null;
		try
		{
			int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
			if (count <= 0 || 6 + count * 16 > data.Length)
			{
				error = "ICO directory is invalid.";
				return false;
			}
			int best = -1, bestArea = -1;
			for (int i = 0; i < count; i++)
			{
				int entry = 6 + i * 16;
				int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 8));
				int off = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
				if (size <= 0 || off <= 0 || (long)off + size > data.Length)
					continue;
				int w = data[entry] == 0 ? 256 : data[entry];
				int h = data[entry + 1] == 0 ? 256 : data[entry + 1];
				int area = w * h;
				if (area > bestArea) { bestArea = area; best = i; }
			}
			if (best < 0)
			{
				error = "ICO has no valid image entries.";
				return false;
			}
			int e = 6 + best * 16;
			int imgSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 8));
			int imgOff = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 12));
			var img = data.AsSpan(imgOff, imgSize).ToArray();
			if (img.Length >= 8 && img[0] == 0x89 && img[1] == 0x50 && img[2] == 0x4E && img[3] == 0x47)
				return TryDecodePng(img, out width, out height, out bgra, out error);
			// BMP DIB inside ICO: 40-byte BITMAPINFOHEADER, height doubled (XOR+AND).
			if (img.Length >= 40)
			{
				int headerSize = BinaryPrimitives.ReadInt32LittleEndian(img);
				if (headerSize < 40 || headerSize > img.Length)
				{
					error = "ICO bitmap header is invalid.";
					return false;
				}
				int w = BinaryPrimitives.ReadInt32LittleEndian(img.AsSpan(4));
				int rawH = BinaryPrimitives.ReadInt32LittleEndian(img.AsSpan(8));
				int h = Math.Abs(rawH) / 2;
				ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(14));
				int paletteCount = bpp <= 8 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(32)) : 0;
				if (paletteCount == 0 && bpp <= 8) paletteCount = 1 << bpp;
				int paletteOff = headerSize;
				int stride = ((w * bpp + 31) / 32) * 4;
				int xorOff = paletteOff + paletteCount * 4;
				int andStride = ((w + 31) / 32) * 4;
				var expectedEnd = (long)xorOff + stride * h + andStride * h;
				if (w <= 0 || h <= 0 || expectedEnd > img.Length || bpp is not (1 or 4 or 8 or 16 or 24 or 32))
				{
					error = "ICO bitmap data is invalid.";
					return false;
				}
				bgra = new byte[w * h * 4];
				var palette = new (byte B, byte G, byte R, byte A)[paletteCount];
				for (int i = 0; i < paletteCount; i++)
				{
					int p = paletteOff + i * 4;
					palette[i] = (img[p], img[p + 1], img[p + 2], 255);
				}
				for (int y = 0; y < h; y++)
				{
					int srcRow = xorOff + (h - 1 - y) * stride;
					int andRow = xorOff + stride * h + (h - 1 - y) * andStride;
					for (int x = 0; x < w; x++)
					{
						byte b, g, r, a = 255;
						switch (bpp)
						{
							case 32: b = img[srcRow + x * 4]; g = img[srcRow + x * 4 + 1]; r = img[srcRow + x * 4 + 2]; a = img[srcRow + x * 4 + 3]; break;
							case 24: b = img[srcRow + x * 3]; g = img[srcRow + x * 3 + 1]; r = img[srcRow + x * 3 + 2]; break;
							case 16:
							{
								ushort v = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(srcRow + x * 2));
								r = (byte)(((v >> 10) & 0x1F) * 255 / 31); g = (byte)(((v >> 5) & 0x1F) * 255 / 31); b = (byte)((v & 0x1F) * 255 / 31); break;
							}
							default:
							{
								int idx = bpp == 8 ? img[srcRow + x] : bpp == 4 ? ((x % 2 == 0 ? img[srcRow + x / 2] >> 4 : img[srcRow + x / 2] & 0xF)) : ((img[srcRow + x / 8] >> (7 - x % 8)) & 1);
								(b, g, r) = idx < palette.Length ? (palette[idx].B, palette[idx].G, palette[idx].R) : ((byte)0, (byte)0, (byte)0); break;
							}
						}
						bool transparent = ((img[andRow + x / 8] >> (7 - x % 8)) & 1) != 0;
						if (transparent && bpp != 32) a = 0;
						int di = (y * w + x) * 4;
						bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
					}
				}
				width = w; height = h;
				return true;
			}
			error = "Unsupported ICO image entry.";
			return false;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static bool TryDecodeBmp(byte[] data, out int width, out int height, out byte[] bgra, out string? error)
	{
		width = 0; height = 0; bgra = Array.Empty<byte>(); error = null;
		try
		{
			uint offBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10));
			int h = 14;
			uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(h));
			if (biSize < 40)
			{
				error = "Unsupported BMP header.";
				return false;
			}
			int w = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(h + 4));
			int rawH = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(h + 8));
			ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(h + 14));
			uint comp = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(h + 16));
			if (w <= 0 || rawH == 0 || comp != 0 || bpp is not (1 or 4 or 8 or 16 or 24 or 32))
			{
				error = "Unsupported BMP format.";
				return false;
			}
			int absH = Math.Abs(rawH);
			bool topDown = rawH < 0;
			int paletteCount = bpp <= 8 ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(h + 32)) is var cu && cu > 0 ? cu : 1u << bpp) : 0;
			int paletteOffset = h + (int)biSize;
			var palette = new (byte B, byte G, byte R, byte A)[paletteCount];
			for (int i = 0; i < paletteCount; i++)
			{
				int p = paletteOffset + i * 4;
				palette[i] = (data[p], data[p + 1], data[p + 2], 255);
			}
			int stride = ((w * bpp + 31) / 32) * 4;
			int bits = (int)Math.Min(offBits, (uint)data.Length);
			if (bits + stride * absH > data.Length)
			{
				error = "BMP pixel data is truncated.";
				return false;
			}
			bgra = new byte[w * absH * 4];
			for (int y = 0; y < absH; y++)
			{
				int row = topDown ? y : absH - 1 - y;
				int srcRow = bits + row * stride;
				for (int x = 0; x < w; x++)
				{
					byte b, g, r, a = 255;
					switch (bpp)
					{
						case 32:
							b = data[srcRow + x * 4]; g = data[srcRow + x * 4 + 1]; r = data[srcRow + x * 4 + 2]; a = data[srcRow + x * 4 + 3]; if (a == 0) a = 255; break;
						case 24:
							b = data[srcRow + x * 3]; g = data[srcRow + x * 3 + 1]; r = data[srcRow + x * 3 + 2]; break;
						case 16:
						{
							ushort v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(srcRow + x * 2));
							r = (byte)(((v >> 10) & 0x1F) * 255 / 31); g = (byte)(((v >> 5) & 0x1F) * 255 / 31); b = (byte)((v & 0x1F) * 255 / 31);
							break;
						}
						default:
						{
							int idx = bpp == 8 ? data[srcRow + x] : bpp == 4 ? ((x % 2 == 0 ? data[srcRow + x / 2] >> 4 : data[srcRow + x / 2] & 0xF)) : ((data[srcRow + x / 8] >> (7 - x % 8)) & 1);
							(b, g, r, a) = idx < palette.Length ? (palette[idx].B, palette[idx].G, palette[idx].R, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255);
							break;
						}
					}
					int di = (y * w + x) * 4;
					bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
				}
			}
			width = w; height = absH;
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static bool TryDecodePng(byte[] data, out int width, out int height, out byte[] bgra, out string? error)
	{
		width = 0; height = 0; bgra = Array.Empty<byte>(); error = null;
		try
		{
			int pos = 8;
			int bitDepth = 8, colorType = 6, interlace = 0;
			byte[]? palette = null;
			byte[]? trns = null;
			using var idat = new MemoryStream();
			while (pos + 12 <= data.Length)
			{
				int len = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
				string type = Encoding.ASCII.GetString(data, pos + 4, 4);
				int chunk = pos + 8;
				if (chunk + len + 4 > data.Length)
					break;
				if (type == "IHDR")
				{
					width = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk));
					height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk + 4));
					bitDepth = data[chunk + 8];
					colorType = data[chunk + 9];
					interlace = data[chunk + 12];
				}
				else if (type == "PLTE")
					palette = data.AsSpan(chunk, len).ToArray();
				else if (type == "tRNS")
					trns = data.AsSpan(chunk, len).ToArray();
				else if (type == "IDAT")
					idat.Write(data, chunk, len);
				else if (type == "IEND")
					break;
				pos = chunk + len + 4;
			}
			if (width <= 0 || height <= 0 || interlace != 0 || bitDepth != 8 || colorType is not (0 or 2 or 3 or 4 or 6))
			{
				error = "Unsupported PNG format (only 8-bit non-interlaced PNG is supported by the core codec).";
				return false;
			}
			int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
			int bpp = channels;
			int stride = width * bpp;
			idat.Position = 0;
			using var z = new ZLibStream(idat, CompressionMode.Decompress);
			using var rawStream = new MemoryStream();
			z.CopyTo(rawStream);
			var raw = rawStream.ToArray();
			if (raw.Length < (stride + 1) * height)
			{
				error = "PNG image data is truncated.";
				return false;
			}
			var unfiltered = new byte[stride * height];
			for (int y = 0; y < height; y++)
			{
				int filter = raw[y * (stride + 1)];
				int src = y * (stride + 1) + 1;
				int dst = y * stride;
				for (int x = 0; x < stride; x++)
				{
					byte left = x >= bpp ? unfiltered[dst + x - bpp] : (byte)0;
					byte up = y > 0 ? unfiltered[dst - stride + x] : (byte)0;
					byte upLeft = y > 0 && x >= bpp ? unfiltered[dst - stride + x - bpp] : (byte)0;
					byte val = filter switch
					{
						0 => raw[src + x],
						1 => (byte)(raw[src + x] + left),
						2 => (byte)(raw[src + x] + up),
						3 => (byte)(raw[src + x] + ((left + up) >> 1)),
						4 => (byte)(raw[src + x] + Paeth(left, up, upLeft)),
						_ => raw[src + x],
					};
					unfiltered[dst + x] = val;
				}
			}
			bgra = new byte[width * height * 4];
			for (int y = 0; y < height; y++)
			{
				for (int x = 0; x < width; x++)
				{
					int si = y * stride + x * channels;
					byte r, g, b, a = 255;
					switch (colorType)
					{
						case 0:
							r = g = b = unfiltered[si];
							if (trns is { Length: >= 2 } && unfiltered[si] == trns[1]) a = 0;
							break;
						case 2:
							r = unfiltered[si]; g = unfiltered[si + 1]; b = unfiltered[si + 2];
							break;
						case 3:
						{
							int idx = unfiltered[si];
							int pi = idx * 3;
							if (palette is not null && pi + 2 < palette.Length)
							{
								r = palette[pi]; g = palette[pi + 1]; b = palette[pi + 2];
							}
							else r = g = b = 0;
							if (trns is not null && idx < trns.Length) a = trns[idx];
							break;
						}
						case 4:
							r = g = b = unfiltered[si]; a = unfiltered[si + 1];
							break;
						default:
							r = unfiltered[si]; g = unfiltered[si + 1]; b = unfiltered[si + 2]; a = unfiltered[si + 3];
							break;
					}
					int di = (y * width + x) * 4;
					bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
				}
			}
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static byte Paeth(byte a, byte b, byte c)
	{
		int p = a + b - c;
		int pa = Math.Abs(p - a);
		int pb = Math.Abs(p - b);
		int pc = Math.Abs(p - c);
		if (pa <= pb && pa <= pc)
			return a;
		if (pb <= pc)
			return b;
		return c;
	}
}
