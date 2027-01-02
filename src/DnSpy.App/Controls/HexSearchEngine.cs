using System.Buffers;
using System.Globalization;
using System.Text;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>Baseline hex search data kinds (HexDataKind).</summary>
public enum HexDataKind
{
	Bytes,
	Utf8String,
	Utf16String,
	Byte,
	SByte,
	Int16,
	UInt16,
	Int32,
	UInt32,
	Int64,
	UInt64,
	Single,
	Double,
}

/// <summary>One item in the baseline hex search data-kind list.</summary>
public sealed record HexDataKindInfo(HexDataKind Kind, string DisplayName, string InputGestureText);

/// <summary>Catalog of baseline hex search data kinds shown in the search options combo box.</summary>
public static class HexSearchCatalog
{
	public static readonly HexDataKindInfo[] DataKinds =
	{
		new(HexDataKind.Bytes, "Hex", "(Alt+H)"),
		new(HexDataKind.Utf8String, "String (UTF-8)", "(Alt+8)"),
		new(HexDataKind.Utf16String, "String (Unicode)", "(Alt+U)"),
		new(HexDataKind.Byte, "Byte", ""),
		new(HexDataKind.SByte, "SByte", ""),
		new(HexDataKind.Int16, "Int16", ""),
		new(HexDataKind.UInt16, "UInt16", ""),
		new(HexDataKind.Int32, "Int32", ""),
		new(HexDataKind.UInt32, "UInt32", ""),
		new(HexDataKind.Int64, "Int64", ""),
		new(HexDataKind.UInt64, "UInt64", ""),
		new(HexDataKind.Single, "Single", ""),
		new(HexDataKind.Double, "Double", ""),
	};

	public static int IndexOf(HexDataKind kind)
	{
		for (int i = 0; i < DataKinds.Length; i++)
			if (DataKinds[i].Kind == kind)
				return i;
		return 0;
	}

	public static HexDataKind FromIndex(int index) =>
		DataKinds[Math.Clamp(index, 0, DataKinds.Length - 1)].Kind;

	public static string DisplayName(HexDataKind kind) => DataKinds[IndexOf(kind)].DisplayName;

	public static bool TryParseName(string? name, out HexDataKind kind)
	{
		if (!string.IsNullOrWhiteSpace(name) && Enum.TryParse(name.Trim(), true, out kind) && Enum.IsDefined(kind))
			return true;
		kind = HexDataKind.Bytes;
		return false;
	}
}

/// <summary>Parses proto text for hex search/replace, mirroring dnSpy's DataParser/NumberParser.</summary>
public static class HexSearchDataParser
{
	public static bool TryParseSearchString(string? text, HexDataKind dataKind, bool matchCase, bool bigEndian,
		out HexSearchMatcher? matcher, out string? error)
	{
		matcher = null;
		error = null;
		if (string.IsNullOrEmpty(text))
		{
			error = Localization.T("No pattern");
			return false;
		}
		switch (dataKind)
		{
			case HexDataKind.Bytes:
				if (!TryParseBytePattern(text, out var bytes, out var masks) || bytes is null || masks is null)
				{
					error = Localization.T("Invalid value");
					return false;
				}
				matcher = HexSearchMatcher.CreateMasked(HexDataKind.Bytes, bytes, masks, matchCase, bigEndian);
				return true;
			case HexDataKind.Utf8String:
				return CreateStringMatcher(Encoding.UTF8, dataKind, text, matchCase, bigEndian, out matcher, out error);
			case HexDataKind.Utf16String:
				return CreateStringMatcher(bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode, dataKind, text, matchCase, bigEndian, out matcher, out error);
			default:
				if (!TryParseNumericData(text, dataKind, bigEndian, out var numeric) || numeric is null)
				{
					error = Localization.T("Invalid value");
					return false;
				}
				matcher = HexSearchMatcher.CreateMasked(dataKind, numeric, AllOnes(numeric.Length), matchCase, bigEndian);
				return true;
		}
	}

	public static bool TryParseReplaceData(string? text, HexDataKind dataKind, bool bigEndian, out byte[]? data, out string? error)
	{
		data = null;
		error = null;
		text ??= string.Empty;
		switch (dataKind)
		{
			case HexDataKind.Bytes:
				if (!TryParseHexBytes(text, allowWildcard: false, out data, out _))
				{
					error = Localization.T("Invalid value");
					return false;
				}
				return true;
			case HexDataKind.Utf8String:
				data = Encoding.UTF8.GetBytes(text);
				return true;
			case HexDataKind.Utf16String:
				data = (bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(text);
				return true;
			default:
				if (!TryParseNumericData(text, dataKind, bigEndian, out data) || data is null)
				{
					error = Localization.T("Invalid value");
					data = null;
					return false;
				}
				return true;
		}
	}

	/// <summary>Adapts replace data to the matched byte length like the baseline (pad with zero/truncate).</summary>
	public static byte[] AdaptReplaceData(byte[] data, int matchLength)
	{
		if (data.Length == matchLength)
			return data;
		var result = new byte[Math.Max(0, matchLength)];
		Array.Copy(data, result, Math.Min(data.Length, result.Length));
		return result;
	}

	public static string FormatSelectionForSearch(HexDataKind dataKind, ReadOnlySpan<byte> selection, bool bigEndian)
	{
		if (selection.Length == 0)
			return string.Empty;
		switch (dataKind)
		{
			case HexDataKind.Utf8String:
				return Encoding.UTF8.GetString(selection);
			case HexDataKind.Utf16String:
				return (bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(selection);
			default:
				var chars = new char[selection.Length * 2];
				for (int i = 0; i < selection.Length; i++)
				{
					chars[i * 2] = "0123456789ABCDEF"[selection[i] >> 4];
					chars[i * 2 + 1] = "0123456789ABCDEF"[selection[i] & 0xF];
				}
				return new string(chars);
		}
	}

	private static bool CreateStringMatcher(Encoding encoding, HexDataKind dataKind, string text, bool matchCase, bool bigEndian,
		out HexSearchMatcher? matcher, out string? error)
	{
		matcher = null;
		error = null;
		if (matchCase)
		{
			var bytes = encoding.GetBytes(text);
			if (bytes.Length == 0)
			{
				error = Localization.T("No pattern");
				return false;
			}
			matcher = HexSearchMatcher.CreateMasked(dataKind, bytes, AllOnes(bytes.Length), matchCase, bigEndian);
			return true;
		}
		if (!TryBuildCaseInsensitive(encoding, text, out var lowerBytes, out var upperBytes, out var charLengths))
		{
			error = Localization.T("Invalid value");
			return false;
		}
		if (lowerBytes.Length == 0)
		{
			error = Localization.T("No pattern");
			return false;
		}
		matcher = HexSearchMatcher.CreateCaseInsensitive(dataKind, lowerBytes, upperBytes, charLengths, bigEndian);
		return true;
	}

	private static bool TryBuildCaseInsensitive(Encoding encoding, string pattern, out byte[] lowerBytes, out byte[] upperBytes, out byte[] charLengths)
	{
		lowerBytes = Array.Empty<byte>();
		upperBytes = Array.Empty<byte>();
		charLengths = Array.Empty<byte>();
		var lower = pattern.ToLowerInvariant();
		var upper = pattern.ToUpperInvariant();
		if (lower.Length != upper.Length)
			return false;
		if (!TryGetCharLengths(encoding, lower, out var lowerBytesTmp, out var lowerCharLengths))
			return false;
		if (!TryGetCharLengths(encoding, upper, out var upperBytesTmp, out var upperCharLengths))
			return false;
		if (lowerBytesTmp.Length != upperBytesTmp.Length || lowerCharLengths.Length != upperCharLengths.Length)
			return false;
		for (int i = 0; i < lowerCharLengths.Length; i++)
			if (lowerCharLengths[i] != upperCharLengths[i])
				return false;
		lowerBytes = lowerBytesTmp;
		upperBytes = upperBytesTmp;
		charLengths = lowerCharLengths;
		return true;
	}

	private static bool TryGetCharLengths(Encoding encoding, string text, out byte[] encodedBytes, out byte[] charLengths)
	{
		encodedBytes = encoding.GetBytes(text);
		if (encodedBytes.Length == 0)
		{
			charLengths = Array.Empty<byte>();
			return true;
		}
		var decoder = encoding.GetDecoder();
		var chars = new char[2];
		var bytes = new byte[1];
		var lengths = new byte[Math.Max(1, text.Length)];
		int lengthsIndex = 0;
		int charStartByteIndex = 0;
		for (int i = 0; i < encodedBytes.Length; i++)
		{
			bytes[0] = encodedBytes[i];
			bool isLast = i + 1 == encodedBytes.Length;
			decoder.Convert(bytes, 0, 1, chars, 0, 2, isLast, out _, out int charsUsed, out _);
			if (isLast && charsUsed == 0)
			{
				charLengths = Array.Empty<byte>();
				return false;
			}
			if (charsUsed > 0)
			{
				if (lengthsIndex >= lengths.Length)
				{
					charLengths = Array.Empty<byte>();
					return false;
				}
				int byteCount = i - charStartByteIndex + 1;
				if (byteCount > byte.MaxValue)
				{
					charLengths = Array.Empty<byte>();
					return false;
				}
				lengths[lengthsIndex++] = (byte)byteCount;
				charStartByteIndex = i + 1;
			}
		}
		if (lengthsIndex != lengths.Length)
			Array.Resize(ref lengths, lengthsIndex);
		charLengths = lengths;
		return true;
	}

	private static bool TryParseNumericData(string text, HexDataKind kind, bool bigEndian, out byte[]? data)
	{
		data = null;
		switch (kind)
		{
			case HexDataKind.Byte:
				if (!TryParseUnsigned(text, byte.MinValue, byte.MaxValue, out var b))
					return false;
				data = new[] { (byte)b };
				return true;
			case HexDataKind.SByte:
				if (!TryParseSigned(text, sbyte.MinValue, sbyte.MaxValue, out var sb))
					return false;
				data = new[] { (byte)sb };
				return true;
			case HexDataKind.Int16:
				if (!TryParseSigned(text, short.MinValue, short.MaxValue, out var s16))
					return false;
				data = EncodeU16((ushort)s16, bigEndian);
				return true;
			case HexDataKind.UInt16:
				if (!TryParseUnsigned(text, ushort.MinValue, ushort.MaxValue, out var u16))
					return false;
				data = EncodeU16((ushort)u16, bigEndian);
				return true;
			case HexDataKind.Int32:
				if (!TryParseSigned(text, int.MinValue, int.MaxValue, out var s32))
					return false;
				data = EncodeU32((uint)s32, bigEndian);
				return true;
			case HexDataKind.UInt32:
				if (!TryParseUnsigned(text, uint.MinValue, uint.MaxValue, out var u32))
					return false;
				data = EncodeU32((uint)u32, bigEndian);
				return true;
			case HexDataKind.Int64:
				if (!TryParseSigned(text, long.MinValue, long.MaxValue, out var s64))
					return false;
				data = EncodeU64((ulong)s64, bigEndian);
				return true;
			case HexDataKind.UInt64:
				if (!TryParseUnsigned(text, ulong.MinValue, ulong.MaxValue, out var u64))
					return false;
				data = EncodeU64(u64, bigEndian);
				return true;
			case HexDataKind.Single:
				if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var single))
					return false;
				data = EncodeU32(BitConverter.SingleToUInt32Bits(single), bigEndian);
				return true;
			case HexDataKind.Double:
				if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var dbl))
					return false;
				data = EncodeU64(BitConverter.DoubleToUInt64Bits(dbl), bigEndian);
				return true;
			default:
				return false;
		}
	}

	private static bool TryParseUnsigned(string? input, ulong min, ulong max, out ulong value)
	{
		value = 0;
		if (input is null)
			return false;
		var s = input.Trim();
		bool valid;
		if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || s.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
		{
			var hex = s[2..];
			valid = hex.Trim() == hex && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		}
		else
			valid = ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
		return valid && value >= min && value <= max;
	}

	private static bool TryParseSigned(string? input, long min, long max, out long value)
	{
		value = 0;
		if (input is null)
			return false;
		var s = input.Trim();
		bool negative = s.StartsWith('-');
		if (negative)
			s = s[1..];
		ulong raw = 0;
		bool valid;
		if (s.Trim() != s)
			valid = false;
		else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || s.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
		{
			var hex = s[2..];
			valid = hex.Trim() == hex && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out raw);
		}
		else
			valid = ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw);
		if (!valid)
			return false;
		if (negative)
		{
			if (raw > (ulong)long.MaxValue + 1)
				return false;
			value = unchecked(-(long)raw);
		}
		else
		{
			if (raw > (ulong)long.MaxValue)
				return false;
			value = (long)raw;
		}
		return value >= min && value <= max;
	}

	private static bool TryParseBytePattern(string? text, out byte[]? bytes, out byte[]? mask)
	{
		bytes = null;
		mask = null;
		if (!TryParseHexBytes(text ?? string.Empty, allowWildcard: true, out var parsed, out var parsedMask))
			return false;
		if (parsed is null || parsedMask is null || parsed.Length == 0)
			return false;
		bytes = parsed;
		mask = parsedMask;
		return true;
	}

	private static bool TryParseHexBytes(string text, bool allowWildcard, out byte[]? bytes, out byte[]? mask)
	{
		bytes = null;
		mask = null;
		var nibbles = new List<char>(text.Length);
		foreach (char c in text)
		{
			if (char.IsWhiteSpace(c))
				continue;
			if (c == '?')
			{
				if (!allowWildcard)
					return false;
				nibbles.Add(c);
				continue;
			}
			if (!Uri.IsHexDigit(c))
				return false;
			nibbles.Add(c);
		}
		int byteLength = (nibbles.Count + 1) / 2;
		var result = new byte[byteLength];
		var masks = new byte[byteLength];
		for (int i = 0; i < byteLength; i++)
		{
			char hi = nibbles[i * 2];
			int value = 0;
			int m = 0;
			if (hi != '?')
			{
				value |= HexValue(hi) << 4;
				m |= 0xF0;
			}
			if (i * 2 + 1 < nibbles.Count)
			{
				char lo = nibbles[i * 2 + 1];
				if (lo != '?')
				{
					value |= HexValue(lo);
					m |= 0x0F;
				}
			}
			result[i] = (byte)value;
			masks[i] = (byte)m;
		}
		bytes = result;
		mask = masks;
		return true;
	}

	private static int HexValue(char c) =>
		c is >= '0' and <= '9' ? c - '0' :
		c is >= 'a' and <= 'f' ? c - 'a' + 10 : c - 'A' + 10;

	private static byte[] AllOnes(int length)
	{
		var result = new byte[Math.Max(0, length)];
		Array.Fill(result, (byte)0xFF);
		return result;
	}

	private static byte[] EncodeU16(ushort value, bool bigEndian) => bigEndian
		? new[] { (byte)(value >> 8), (byte)value }
		: new[] { (byte)value, (byte)(value >> 8) };

	private static byte[] EncodeU32(uint value, bool bigEndian) => bigEndian
		? new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value }
		: new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };

	private static byte[] EncodeU64(ulong value, bool bigEndian) => bigEndian
		? new[] { (byte)(value >> 56), (byte)(value >> 48), (byte)(value >> 40), (byte)(value >> 32), (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value }
		: new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24), (byte)(value >> 32), (byte)(value >> 40), (byte)(value >> 48), (byte)(value >> 56) };
}

/// <summary>Compiled hex search matcher for masked bytes, UTF strings (case-sensitive/insensitive) and numeric values.</summary>
public sealed class HexSearchMatcher
{
	private readonly byte[] _bytes;
	private readonly byte[] _mask;
	private readonly byte[]? _lowerBytes;
	private readonly byte[]? _upperBytes;
	private readonly byte[]? _charLengths;
	private readonly bool _caseInsensitive;

	public HexDataKind DataKind { get; }
	public bool MatchCase { get; }
	public bool BigEndian { get; }
	public int ByteCount => _bytes.Length;

	private HexSearchMatcher(HexDataKind kind, byte[] bytes, byte[] mask, bool matchCase, bool bigEndian,
		byte[]? lowerBytes = null, byte[]? upperBytes = null, byte[]? charLengths = null)
	{
		DataKind = kind;
		_bytes = bytes;
		_mask = mask;
		MatchCase = matchCase;
		BigEndian = bigEndian;
		_lowerBytes = lowerBytes;
		_upperBytes = upperBytes;
		_charLengths = charLengths;
		_caseInsensitive = lowerBytes is not null;
	}

	public static HexSearchMatcher CreateMasked(HexDataKind kind, byte[] pattern, byte[] mask, bool matchCase, bool bigEndian)
	{
		if (pattern.Length != mask.Length)
			throw new ArgumentException("pattern/mask length mismatch");
		return new HexSearchMatcher(kind, pattern, mask, matchCase, bigEndian);
	}

	public static HexSearchMatcher CreateCaseInsensitive(HexDataKind kind, byte[] lowerBytes, byte[] upperBytes, byte[] charLengths, bool bigEndian) =>
		new(kind, lowerBytes, new byte[lowerBytes.Length], matchCase: false, bigEndian, lowerBytes, upperBytes, charLengths);

	public bool Matches(ReadOnlySpan<byte> data)
	{
		if (data.Length < _bytes.Length || _bytes.Length == 0)
			return false;
		if (!_caseInsensitive)
		{
			for (int i = 0; i < _bytes.Length; i++)
				if ((data[i] & _mask[i]) != _bytes[i])
					return false;
			return true;
		}
		var lower = _lowerBytes!;
		var upper = _upperBytes!;
		var lengths = _charLengths!;
		int byteIndex = 0;
		for (int c = 0; c < lengths.Length; c++)
		{
			int length = lengths[c];
			if (byteIndex + length > data.Length)
				return false;
			bool lowerMatch = true;
			bool upperMatch = true;
			for (int j = 0; j < length; j++, byteIndex++)
			{
				byte b = data[byteIndex];
				lowerMatch &= b == lower[byteIndex];
				upperMatch &= b == upper[byteIndex];
			}
			if (!lowerMatch && !upperMatch)
				return false;
		}
		return true;
	}

	/// <summary>Enumerates match offsets in [start, endExclusive). Overlapping matches are returned unless noOverlaps is true.</summary>
	public IReadOnlyList<long> FindAll(HexDocument document, long start, long endExclusive, bool noOverlaps = false, int maxMatches = 10000)
	{
		var results = new List<long>();
		if (document is null || _bytes.Length == 0 || maxMatches <= 0)
			return results;
		long length = document.Length;
		start = Math.Clamp(start, 0, length);
		endExclusive = Math.Clamp(endExclusive, start, length);
		int patternLength = _bytes.Length;
		if (endExclusive - start < patternLength)
			return results;
		long limit = endExclusive - patternLength;
		const int ChunkSize = 64 * 1024;
		int bufferSize = ChunkSize + patternLength;
		byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
		try
		{
			long position = start;
			while (position <= limit && results.Count < maxMatches)
			{
				long chunkEnd = Math.Min(endExclusive, position + ChunkSize + patternLength - 1);
				int readLength = (int)(chunkEnd - position);
				if (readLength < patternLength)
					break;
				document.Read(position, buffer.AsSpan(0, readLength));
				int localLimit = readLength - patternLength;
				long nextPosition = position + localLimit + 1;
				int i = 0;
				while (i <= localLimit && results.Count < maxMatches)
				{
					if (Matches(buffer.AsSpan(i, patternLength)))
					{
						long match = position + i;
						results.Add(match);
						if (results.Count >= maxMatches)
							break;
						if (noOverlaps)
						{
							long next = match + patternLength;
							if (next > limit)
								return results;
							if (next - position <= localLimit)
							{
								i = (int)(next - position);
								continue;
							}
							nextPosition = next;
							break;
						}
					}
					i++;
				}
				if (nextPosition <= position)
					break;
				position = nextPosition;
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
		return results;
	}

	public bool MatchesAt(HexDocument document, long offset)
	{
		if (document is null || offset < 0 || offset + _bytes.Length > document.Length)
			return false;
		byte[] buffer = ArrayPool<byte>.Shared.Rent(_bytes.Length);
		try
		{
			document.Read(offset, buffer.AsSpan(0, _bytes.Length));
			return Matches(buffer.AsSpan(0, _bytes.Length));
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}
}
