using System.Globalization;
using System.Text;

namespace DnSpy.App.Controls;

/// <summary>One entry in the baseline Hex Editor value format list.</summary>
public sealed record HexValueFormatInfo(HexValueFormat Format, string Text);

/// <summary>One entry in the baseline Hex Editor offset format list.</summary>
public sealed record HexOffsetFormatInfo(HexOffsetFormat Format, string Text);

/// <summary>Hex Editor formatting catalog ported from dnSpy's SettingsConstants and HexValueFormatter.</summary>
public static class HexFormatCatalog
{
	/// <summary>Full baseline value format list (byte/uint/int/single/double LE+BE, bits) in baseline menu order.</summary>
	public static readonly HexValueFormatInfo[] ValueFormatList =
	{
		new(HexValueFormat.HexByte, "Byte (hex)"),
		new(HexValueFormat.DecimalByte, "Byte (decimal)"),
		new(HexValueFormat.HexUInt16, "UInt16 (hex)"),
		new(HexValueFormat.DecimalUInt16, "UInt16 (decimal)"),
		new(HexValueFormat.HexUInt16BigEndian, "UInt16 (hex, big endian)"),
		new(HexValueFormat.DecimalUInt16BigEndian, "UInt16 (decimal, big endian)"),
		new(HexValueFormat.HexUInt32, "UInt32 (hex)"),
		new(HexValueFormat.DecimalUInt32, "UInt32 (decimal)"),
		new(HexValueFormat.HexUInt32BigEndian, "UInt32 (hex, big endian)"),
		new(HexValueFormat.DecimalUInt32BigEndian, "UInt32 (decimal, big endian)"),
		new(HexValueFormat.HexUInt64, "UInt64 (hex)"),
		new(HexValueFormat.DecimalUInt64, "UInt64 (decimal)"),
		new(HexValueFormat.HexUInt64BigEndian, "UInt64 (hex, big endian)"),
		new(HexValueFormat.DecimalUInt64BigEndian, "UInt64 (decimal, big endian)"),
		new(HexValueFormat.HexSByte, "SByte (hex)"),
		new(HexValueFormat.DecimalSByte, "SByte (decimal)"),
		new(HexValueFormat.HexInt16, "Int16 (hex)"),
		new(HexValueFormat.DecimalInt16, "Int16 (decimal)"),
		new(HexValueFormat.HexInt16BigEndian, "Int16 (hex, big endian)"),
		new(HexValueFormat.DecimalInt16BigEndian, "Int16 (decimal, big endian)"),
		new(HexValueFormat.HexInt32, "Int32 (hex)"),
		new(HexValueFormat.DecimalInt32, "Int32 (decimal)"),
		new(HexValueFormat.HexInt32BigEndian, "Int32 (hex, big endian)"),
		new(HexValueFormat.DecimalInt32BigEndian, "Int32 (decimal, big endian)"),
		new(HexValueFormat.HexInt64, "Int64 (hex)"),
		new(HexValueFormat.DecimalInt64, "Int64 (decimal)"),
		new(HexValueFormat.HexInt64BigEndian, "Int64 (hex, big endian)"),
		new(HexValueFormat.DecimalInt64BigEndian, "Int64 (decimal, big endian)"),
		new(HexValueFormat.Single, "Single"),
		new(HexValueFormat.SingleBigEndian, "Single (big endian)"),
		new(HexValueFormat.Double, "Double"),
		new(HexValueFormat.DoubleBigEndian, "Double (big endian)"),
		new(HexValueFormat.Bit8, "8 Bits"),
	};

	public static readonly HexOffsetFormatInfo[] OffsetFormatList =
	{
		new(HexOffsetFormat.Hex, "Hex"),
		new(HexOffsetFormat.HexCSharp, "0x Hex"),
		new(HexOffsetFormat.HexVisualBasic, "&H Hex"),
		new(HexOffsetFormat.HexAssembly, "Hex (h)"),
		new(HexOffsetFormat.Decimal, "Decimal"),
	};

	public static readonly (int Bytes, string Text)[] BytesPerLineChoices =
	{
		(0, "Fit to width"),
		(8, "8"),
		(16, "16"),
		(32, "32"),
		(48, "48"),
		(64, "64"),
	};

	public static readonly string[] ColumnLineKindNames =
	{
		"None", "Solid lines", "Dashed lines (1px)", "Dashed lines (2px)", "Dashed lines (3px)", "Dashed lines (4px)",
	};

	public static bool IsSupportedBytesPerLine(int bytes) =>
		bytes is 0 or 8 or 16 or 32 or 48 or 64;

	public static int IndexOfBytesPerLine(int bytes)
	{
		for (int i = 0; i < BytesPerLineChoices.Length; i++)
			if (BytesPerLineChoices[i].Bytes == bytes)
				return i;
		return 2;
	}

	public static int BytesPerLineFromIndex(int index) =>
		BytesPerLineChoices[Math.Clamp(index, 0, BytesPerLineChoices.Length - 1)].Bytes;

	public static int IndexOfValueFormat(HexValueFormat format)
	{
		for (int i = 0; i < ValueFormatList.Length; i++)
			if (ValueFormatList[i].Format == format)
				return i;
		return 0;
	}

	public static HexValueFormat ValueFormatFromIndex(int index) =>
		ValueFormatList[Math.Clamp(index, 0, ValueFormatList.Length - 1)].Format;

	public static int IndexOfOffsetFormat(HexOffsetFormat format)
	{
		for (int i = 0; i < OffsetFormatList.Length; i++)
			if (OffsetFormatList[i].Format == format)
				return i;
		return 0;
	}

	public static HexOffsetFormat OffsetFormatFromIndex(int index) =>
		OffsetFormatList[Math.Clamp(index, 0, OffsetFormatList.Length - 1)].Format;
}

public static class HexValueFormatExtensions
{
	private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

	public static int GetByteCount(this HexValueFormat format) => format switch
	{
		HexValueFormat.HexByte or HexValueFormat.DecimalByte or HexValueFormat.HexSByte or HexValueFormat.DecimalSByte or HexValueFormat.Bit8 => 1,
		HexValueFormat.HexUInt16 or HexValueFormat.DecimalUInt16 or HexValueFormat.HexInt16 or HexValueFormat.DecimalInt16 or
			HexValueFormat.HexUInt16BigEndian or HexValueFormat.DecimalUInt16BigEndian or HexValueFormat.HexInt16BigEndian or
			HexValueFormat.DecimalInt16BigEndian => 2,
		HexValueFormat.Single or HexValueFormat.SingleBigEndian or
			HexValueFormat.HexUInt32 or HexValueFormat.DecimalUInt32 or HexValueFormat.HexInt32 or HexValueFormat.DecimalInt32 or
			HexValueFormat.HexUInt32BigEndian or HexValueFormat.DecimalUInt32BigEndian or HexValueFormat.HexInt32BigEndian or
			HexValueFormat.DecimalInt32BigEndian => 4,
		HexValueFormat.Double or HexValueFormat.DoubleBigEndian or
			HexValueFormat.HexUInt64 or HexValueFormat.DecimalUInt64 or HexValueFormat.HexInt64 or HexValueFormat.DecimalInt64 or
			HexValueFormat.HexUInt64BigEndian or HexValueFormat.DecimalUInt64BigEndian or HexValueFormat.HexInt64BigEndian or
			HexValueFormat.DecimalInt64BigEndian => 8,
		_ => 1,
	};

	public static int GetFormattedLength(this HexValueFormat format) => format switch
	{
		HexValueFormat.HexByte => 2,
		HexValueFormat.HexUInt16 or HexValueFormat.HexUInt16BigEndian => 4,
		HexValueFormat.HexUInt32 or HexValueFormat.HexUInt32BigEndian => 8,
		HexValueFormat.HexUInt64 or HexValueFormat.HexUInt64BigEndian => 16,
		HexValueFormat.HexSByte => 3,
		HexValueFormat.HexInt16 or HexValueFormat.HexInt16BigEndian => 5,
		HexValueFormat.HexInt32 or HexValueFormat.HexInt32BigEndian => 9,
		HexValueFormat.HexInt64 or HexValueFormat.HexInt64BigEndian => 17,
		HexValueFormat.DecimalByte => 3,
		HexValueFormat.DecimalUInt16 or HexValueFormat.DecimalUInt16BigEndian => 5,
		HexValueFormat.DecimalUInt32 or HexValueFormat.DecimalUInt32BigEndian => 10,
		HexValueFormat.DecimalUInt64 or HexValueFormat.DecimalUInt64BigEndian => 20,
		HexValueFormat.DecimalSByte => 4,
		HexValueFormat.DecimalInt16 or HexValueFormat.DecimalInt16BigEndian => 6,
		HexValueFormat.DecimalInt32 or HexValueFormat.DecimalInt32BigEndian => 11,
		HexValueFormat.DecimalInt64 or HexValueFormat.DecimalInt64BigEndian => 20,
		HexValueFormat.Single or HexValueFormat.SingleBigEndian => 13,
		HexValueFormat.Double or HexValueFormat.DoubleBigEndian => 22,
		HexValueFormat.Bit8 => 8,
		_ => 2,
	};

	public static string FormatValue(this HexValueFormat format, ReadOnlySpan<byte> bytes, bool lowerCaseHex)
	{
		int byteCount = format.GetByteCount();
		int length = format.GetFormattedLength();
		if (bytes.Length < byteCount)
			return new string('?', length);
		bool bigEndian = format is HexValueFormat.HexUInt16BigEndian or HexValueFormat.DecimalUInt16BigEndian or
			HexValueFormat.HexUInt32BigEndian or HexValueFormat.DecimalUInt32BigEndian or
			HexValueFormat.HexUInt64BigEndian or HexValueFormat.DecimalUInt64BigEndian or
			HexValueFormat.HexInt16BigEndian or HexValueFormat.DecimalInt16BigEndian or
			HexValueFormat.HexInt32BigEndian or HexValueFormat.DecimalInt32BigEndian or
			HexValueFormat.HexInt64BigEndian or HexValueFormat.DecimalInt64BigEndian or
			HexValueFormat.SingleBigEndian or HexValueFormat.DoubleBigEndian;

		string Hex(ulong value, int digits)
		{
			string s = value.ToString((lowerCaseHex ? "x" : "X") + digits.ToString(Invariant), Invariant);
			return s;
		}

		string SignedHex(long value, int digits)
		{
			bool negative = value < 0;
			ulong mag = negative ? (ulong)(-value) : (ulong)value;
			return (negative ? "-" : " ") + Hex(mag, digits);
		}

		string Pad(string s) => s.Length >= length ? s[..length] : s.PadLeft(length);

		switch (format)
		{
			case HexValueFormat.HexByte:
				return Hex(bytes[0], 2);
			case HexValueFormat.DecimalByte:
				return Pad(bytes[0].ToString(Invariant));
			case HexValueFormat.HexUInt16:
				return Hex(ReadUInt16(bytes, false), 4);
			case HexValueFormat.HexUInt16BigEndian:
				return Hex(ReadUInt16(bytes, true), 4);
			case HexValueFormat.DecimalUInt16:
				return Pad(ReadUInt16(bytes, false).ToString(Invariant));
			case HexValueFormat.DecimalUInt16BigEndian:
				return Pad(ReadUInt16(bytes, true).ToString(Invariant));
			case HexValueFormat.HexUInt32:
				return Hex(ReadUInt32(bytes, false), 8);
			case HexValueFormat.HexUInt32BigEndian:
				return Hex(ReadUInt32(bytes, true), 8);
			case HexValueFormat.DecimalUInt32:
				return Pad(ReadUInt32(bytes, false).ToString(Invariant));
			case HexValueFormat.DecimalUInt32BigEndian:
				return Pad(ReadUInt32(bytes, true).ToString(Invariant));
			case HexValueFormat.HexUInt64:
				return Hex(ReadUInt64(bytes, false), 16);
			case HexValueFormat.HexUInt64BigEndian:
				return Hex(ReadUInt64(bytes, true), 16);
			case HexValueFormat.DecimalUInt64:
				return Pad(ReadUInt64(bytes, false).ToString(Invariant));
			case HexValueFormat.DecimalUInt64BigEndian:
				return Pad(ReadUInt64(bytes, true).ToString(Invariant));
			case HexValueFormat.HexSByte:
				return SignedHex(unchecked((sbyte)bytes[0]), 2);
			case HexValueFormat.DecimalSByte:
				return Pad(unchecked((sbyte)bytes[0]).ToString(Invariant));
			case HexValueFormat.HexInt16:
				return SignedHex(unchecked((short)ReadUInt16(bytes, false)), 4);
			case HexValueFormat.HexInt16BigEndian:
				return SignedHex(unchecked((short)ReadUInt16(bytes, true)), 4);
			case HexValueFormat.DecimalInt16:
				return Pad(unchecked((short)ReadUInt16(bytes, false)).ToString(Invariant));
			case HexValueFormat.DecimalInt16BigEndian:
				return Pad(unchecked((short)ReadUInt16(bytes, true)).ToString(Invariant));
			case HexValueFormat.HexInt32:
				return SignedHex(unchecked((int)ReadUInt32(bytes, false)), 8);
			case HexValueFormat.HexInt32BigEndian:
				return SignedHex(unchecked((int)ReadUInt32(bytes, true)), 8);
			case HexValueFormat.DecimalInt32:
				return Pad(unchecked((int)ReadUInt32(bytes, false)).ToString(Invariant));
			case HexValueFormat.DecimalInt32BigEndian:
				return Pad(unchecked((int)ReadUInt32(bytes, true)).ToString(Invariant));
			case HexValueFormat.HexInt64:
				return SignedHex(unchecked((long)ReadUInt64(bytes, false)), 16);
			case HexValueFormat.HexInt64BigEndian:
				return SignedHex(unchecked((long)ReadUInt64(bytes, true)), 16);
			case HexValueFormat.DecimalInt64:
				return Pad(unchecked((long)ReadUInt64(bytes, false)).ToString(Invariant));
			case HexValueFormat.DecimalInt64BigEndian:
				return Pad(unchecked((long)ReadUInt64(bytes, true)).ToString(Invariant));
			case HexValueFormat.Single:
				return FormatSingle(unchecked((float)BitConverter.UInt32BitsToSingle(ReadUInt32(bytes, false))), length);
			case HexValueFormat.SingleBigEndian:
				return FormatSingle(unchecked((float)BitConverter.UInt32BitsToSingle(ReadUInt32(bytes, true))), length);
			case HexValueFormat.Double:
				return FormatDouble(BitConverter.UInt64BitsToDouble(ReadUInt64(bytes, false)), length);
			case HexValueFormat.DoubleBigEndian:
				return FormatDouble(BitConverter.UInt64BitsToDouble(ReadUInt64(bytes, true)), length);
			case HexValueFormat.Bit8:
				return Convert.ToString(bytes[0], 2).PadLeft(8, '0');
			default:
				return Hex(bytes[0], 2);
		}
	}

	private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool bigEndian) =>
		bigEndian ? (ushort)((bytes[0] << 8) | bytes[1]) : (ushort)(bytes[0] | (bytes[1] << 8));

	private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool bigEndian)
	{
		if (bigEndian)
			return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
		return bytes[0] | ((uint)bytes[1] << 8) | ((uint)bytes[2] << 16) | ((uint)bytes[3] << 24);
	}

	private static ulong ReadUInt64(ReadOnlySpan<byte> bytes, bool bigEndian)
	{
		ulong hi = ReadUInt32(bytes, bigEndian);
		ulong lo = ReadUInt32(bytes[4..], bigEndian);
		return bigEndian ? (hi << 32) | lo : (lo << 32) | hi;
	}

	private static string FormatSingle(float value, int length)
	{
		string s = float.IsNaN(value) ? "NaN" : float.IsPositiveInfinity(value) ? "Inf" : float.IsNegativeInfinity(value) ? "-Inf" : value.ToString("G7", Invariant);
		return s.Length >= length ? s[..length] : s.PadLeft(length);
	}

	private static string FormatDouble(double value, int length)
	{
		string s = double.IsNaN(value) ? "NaN" : double.IsPositiveInfinity(value) ? "Inf" : double.IsNegativeInfinity(value) ? "-Inf" : value.ToString("G15", Invariant);
		return s.Length >= length ? s[..length] : s.PadLeft(length);
	}
}

public static class HexOffsetFormatting
{
	public static string FormatDisplay(long logicalPosition, int digits, HexOffsetFormat format, bool lowerCase)
	{
		if (format == HexOffsetFormat.Decimal)
			return logicalPosition.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
		string hex = FormatHex(logicalPosition, digits, lowerCase);
		return format switch
		{
			HexOffsetFormat.HexCSharp => "0x" + hex,
			HexOffsetFormat.HexVisualBasic => "&H" + hex,
			HexOffsetFormat.HexAssembly => hex + "h",
			_ => hex,
		};
	}

	public static string FormatCopy(long logicalPosition, int digits, HexOffsetFormat format, bool lowerCase)
	{
		if (format == HexOffsetFormat.Decimal)
			return logicalPosition.ToString(CultureInfo.InvariantCulture);
		string hex = FormatHex(logicalPosition, digits, lowerCase);
		return format switch
		{
			HexOffsetFormat.HexVisualBasic => "&H" + hex,
			HexOffsetFormat.HexAssembly => hex + "h",
			_ => "0x" + hex,
		};
	}

	public static int GetDisplayWidth(int digits, HexOffsetFormat format) => format switch
	{
		HexOffsetFormat.HexCSharp => digits + 2,
		HexOffsetFormat.HexVisualBasic => digits + 2,
		HexOffsetFormat.HexAssembly => digits + 1,
		_ => digits,
	};

	public static string FormatHex(long value, int digits, bool lowerCase)
	{
		ulong v = unchecked((ulong)value);
		int width = Math.Max(1, Math.Min(16, digits));
		string s = v.ToString(lowerCase ? "x" : "X", CultureInfo.InvariantCulture);
		if (s.Length < width)
			s = s.PadLeft(width, '0');
		return s;
	}

	public static int AutoOffsetDigits(long maxLogicalPosition, int offsetBitSize)
	{
		if (offsetBitSize > 0)
		{
			int bits = Math.Clamp(offsetBitSize, 4, 64);
			return Math.Max(1, (bits + 3) / 4);
		}
		// Keep the baseline-friendly 32-bit minimum width used by the existing viewer.
		int digits = 8;
		ulong max = unchecked((ulong)Math.Max(0, maxLogicalPosition));
		int needed = max == 0 ? 1 : (64 - System.Numerics.BitOperations.LeadingZeroCount(max) + 3) / 4;
		return Math.Max(digits, needed);
	}
}

/// <summary>A selectable text encoding for the Hex Editor ASCII column.</summary>
public sealed class HexEncodingInfo
{
	public string DisplayName { get; }
	public int CodePage { get; }
	public Encoding Encoding { get; }

	public HexEncodingInfo(string displayName, int codePage, Encoding encoding)
	{
		DisplayName = displayName;
		CodePage = codePage;
		Encoding = encoding;
	}

	public override string ToString() => DisplayName;
}

/// <summary>List of encodings available to the Hex Editor encoding option.</summary>
public static class HexEncodingCatalog
{
	private static readonly object Gate = new();
	private static IReadOnlyList<HexEncodingInfo>? _all;

	public static IReadOnlyList<HexEncodingInfo> All
	{
		get
		{
			lock (Gate)
			{
				if (_all is not null)
					return _all;
				var list = new List<HexEncodingInfo>();
				var seen = new HashSet<int>();
				void Add(string name, int cp, Encoding enc)
				{
					if (seen.Add(cp))
						list.Add(new HexEncodingInfo(name, cp, enc));
				}
				try
				{
					foreach (var info in Encoding.GetEncodings().OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase))
					{
						try { Add(info.DisplayName, info.CodePage, info.GetEncoding()); }
						catch { }
					}
				}
				catch
				{
					// Fall back to the always-present encodings below.
				}
				Add("Unicode (UTF-8)", 65001, Encoding.UTF8);
				Add("Unicode", 1200, Encoding.Unicode);
				Add("Unicode (Big-Endian)", 1201, Encoding.BigEndianUnicode);
				Add("Unicode (UTF-32)", 12000, Encoding.UTF32);
				Add("US-ASCII", 20127, Encoding.ASCII);
				try { Add("Western European (ISO-8859-1)", 28591, Encoding.Latin1); } catch { }
				_all = list.OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
				return _all;
			}
		}
	}

	public static int IndexOfCodePage(int codePage)
	{
		var all = All;
		for (int i = 0; i < all.Count; i++)
			if (all[i].CodePage == codePage)
				return i;
		// Fall back to UTF-8 when the requested codepage is unavailable.
		for (int i = 0; i < all.Count; i++)
			if (all[i].CodePage == 65001)
				return i;
		return 0;
	}

	public static int CodePageAtIndex(int index)
	{
		var all = All;
		if (all.Count == 0)
			return 65001;
		return all[Math.Clamp(index, 0, all.Count - 1)].CodePage;
	}

	public static Encoding GetEncoding(int codePage)
	{
		try { return Encoding.GetEncoding(codePage); }
		catch
		{
			foreach (var info in All)
				if (info.CodePage == codePage)
					return info.Encoding;
			return Encoding.UTF8;
		}
	}

	public static bool IsValidCodePage(int codePage)
	{
		try
		{
			_ = Encoding.GetEncoding(codePage);
			return codePage > 0;
		}
		catch
		{
			return codePage == 65001 || codePage == 1200 || codePage == 20127;
		}
	}
}

/// <summary>Per-view local Hex Editor options (baseline LocalSettingsVM / LocalGroupOptions).</summary>
public sealed class HexLocalSettings
{
	public bool ShowOffsetColumn { get; set; } = true;
	public bool ShowValuesColumn { get; set; } = true;
	public bool ShowAsciiColumn { get; set; } = true;
	public long StartPosition { get; set; }
	public long EndPosition { get; set; }
	public long BasePosition { get; set; }
	public bool UseRelativePositions { get; set; }
	public int OffsetBitSize { get; set; }
	public HexValueFormat ValueFormat { get; set; } = HexValueFormat.HexByte;
	public int BytesPerLine { get; set; } = 16;
}
