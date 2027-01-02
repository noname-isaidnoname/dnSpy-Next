// GPLv3-compatible classic dnSpy Hex contracts (adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).

using System;

using System.Collections;

using System.Collections.Generic;

using System.Collections.ObjectModel;

using System.ComponentModel;

using System.Diagnostics;

using System.Diagnostics.CodeAnalysis;

using System.Globalization;

using System.IO;

using System.Linq;

using System.Text;

using dnSpy.Contracts.Hex.Text;

using VST = Microsoft.VisualStudio.Text;

using VSUTIL = Microsoft.VisualStudio.Utilities;
using System.Windows;
using dnSpy.Contracts.Hex.Files;
using dnSpy.Contracts.Hex.Files.PE;
using dnSpy.Contracts.Hex.Editor;
using dnSpy.Contracts.Command;
using Microsoft.VisualStudio.Text.Editor;
using dnSpy.Contracts.Hex.Formatting;

namespace System.Diagnostics {
    internal static class Debug2 {
        [Conditional("DEBUG")]
        public static void Assert(bool condition) => Debug.Assert(condition);
        [Conditional("DEBUG")]
        public static void Assert(bool condition, string? message) => Debug.Assert(condition, message);
    }
}



namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A position in a <see cref="HexBufferStream"/>
	/// </summary>
	[TypeConverter(typeof(HexPositionConverter))]
	public readonly struct HexPosition : IEquatable<HexPosition>, IComparable<HexPosition> {
		/// <summary>
		/// Gets the value 0
		/// </summary>
		public static readonly HexPosition Zero = new HexPosition(0);

		static readonly HexPosition One = new HexPosition(1);

		/// <summary>
		/// Gets the minimum value (0)
		/// </summary>
		public static readonly HexPosition MinValue = new HexPosition(0);

		/// <summary>
		/// Gets the maximum value (2^128-1)
		/// </summary>
		public static readonly HexPosition MaxValue = new HexPosition(ulong.MaxValue, ulong.MaxValue);

		/// <summary>
		/// Max end position (2^64)
		/// </summary>
		public static readonly HexPosition MaxEndPosition = new HexPosition(1, 0);

		readonly ulong lo;
		readonly ulong hi;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="highValue">High 64 bits of the value</param>
		/// <param name="lowValue">Low 64 bits of the value</param>
		public HexPosition(ulong highValue, ulong lowValue) {
			hi = highValue;
			lo = lowValue;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="value">Value</param>
		public HexPosition(ulong value) {
			lo = value;
			hi = 0;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="value">Value</param>
		public HexPosition(long value) {
			lo = (ulong)value;
			hi = value < 0 ? ulong.MaxValue : 0;
		}

		/// <summary>
		/// Converts the value to a <see cref="ulong"/>, truncating the result if it doesn't fit in 64 bits.
		/// </summary>
		/// <returns></returns>
		public ulong ToUInt64() => lo;

		/// <summary>
		/// Returns the larger of two values
		/// </summary>
		/// <param name="val1">First value</param>
		/// <param name="val2">Second value</param>
		/// <returns></returns>
		public static HexPosition Max(HexPosition val1, HexPosition val2) => val1 >= val2 ? val1 : val2;

		/// <summary>
		/// Returns the smaller of two values
		/// </summary>
		/// <param name="val1">First value</param>
		/// <param name="val2">Second value</param>
		/// <returns></returns>
		public static HexPosition Min(HexPosition val1, HexPosition val2) => val1 <= val2 ? val1 : val2;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
		public static implicit operator HexPosition(ulong value) => new HexPosition(value);
		public static implicit operator HexPosition(uint value) => new HexPosition((ulong)value);
		public static implicit operator HexPosition(long value) => new HexPosition(value);
		public static implicit operator HexPosition(int value) => new HexPosition(value);

		public static bool operator <(HexPosition a, HexPosition b) => a.CompareTo(b) < 0;
		public static bool operator <=(HexPosition a, HexPosition b) => a.CompareTo(b) <= 0;
		public static bool operator >(HexPosition a, HexPosition b) => a.CompareTo(b) > 0;
		public static bool operator >=(HexPosition a, HexPosition b) => a.CompareTo(b) >= 0;
		public static bool operator ==(HexPosition a, HexPosition b) => a.Equals(b);
		public static bool operator !=(HexPosition a, HexPosition b) => !a.Equals(b);

		public static HexPosition operator +(HexPosition a, HexPosition b) => Add(a, b);
		public static HexPosition operator -(HexPosition a, HexPosition b) => Subtract(a, b);
		public static HexPosition operator -(HexPosition a) => Subtract(Zero, a);
		public static HexPosition operator ++(HexPosition a) => Add(a, One);
		public static HexPosition operator --(HexPosition a) => Subtract(a, One);
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member

		static HexPosition Add(HexPosition a, HexPosition b) {
			ulong lo = a.lo + b.lo;
			ulong hi = a.hi + b.hi;
			if (lo < a.lo)
				hi++;
			return new HexPosition(hi, lo);
		}

		static HexPosition Subtract(HexPosition a, HexPosition b) {
			var lo = a.lo - b.lo;
			var hi = a.hi - b.hi;
			if (a.lo < b.lo)
				hi--;
			return new HexPosition(hi, lo);
		}

		/// <summary>
		/// Compares this instance with <paramref name="other"/>. Returns less than 0, 0, or greater
		/// than 0 depending on whether this instance is less than, equal to, or greather than
		/// <paramref name="other"/>.
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public int CompareTo(HexPosition other) {
			if (hi != other.hi)
				return hi.CompareTo(other.hi);
			return lo.CompareTo(other.lo);
		}

		/// <summary>
		/// Compares this instance with <paramref name="other"/>
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexPosition other) => lo == other.lo && hi == other.hi;

		/// <summary>
		/// Compares this instance with <paramref name="obj"/>
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexPosition && Equals((HexPosition)obj);

		/// <summary>
		/// Gets the hash code of this instance
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => (lo ^ hi).GetHashCode();

		/// <summary>
		/// Gets the value as a string
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			if (hi == 0)
				return "0x" + lo.ToString("X");
			return "0x" + hi.ToString("X") + lo.ToString("X16");
		}

		/// <summary>
		/// Parses a string and creates new <see cref="HexPosition"/>
		/// </summary>
		/// <param name="value">String</param>
		/// <returns></returns>
		public static HexPosition Parse(string value) {
			if (value is null)
				throw new ArgumentNullException(nameof(value));
			if (!TryParse(value, out var result))
				throw new FormatException($"Invalid {nameof(HexPosition)} value: {value}");
			return result;
		}

		/// <summary>
		/// Tries to parse a string and creates a <see cref="HexPosition"/>
		/// </summary>
		/// <param name="value">String</param>
		/// <param name="result">Result</param>
		/// <returns></returns>
		public static bool TryParse(string value, out HexPosition result) {
			result = default;
			if (value is null)
				throw new ArgumentNullException(nameof(value));
			const string digitSeparator = "_";
			value = value.Trim();
			value = value.Replace(digitSeparator, string.Empty);
			if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || value.StartsWith("&H", StringComparison.OrdinalIgnoreCase)) {
				int hexLength = value.Length - 2;
				if (hexLength == 0 || hexLength > 32)
					return false;
				ulong? lo = null;
				ulong? hi = null;
				if (hexLength <= 16) {
					lo = TryParse(value, 2, value.Length - 2);
					hi = 0;
				}
				else {
					lo = TryParse(value, value.Length - 16, 16);
					hi = TryParse(value, 2, value.Length - 16 - 2);
				}
				if (lo is null || hi is null)
					return false;
				result = new HexPosition(hi.Value, lo.Value);
				return true;
			}
			else {
				if (!ulong.TryParse(value, out ulong v))
					return false;
				result = new HexPosition(v);
				return true;
			}
		}

		static ulong? TryParse(string value, int index, int length) {
			if (length < 0 || length > 16)
				return null;
			ulong res = 0;
			for (int i = 0; i < length; i++) {
				res <<= 4;
				int nibble = HexToBin(value[index + i]);
				if (nibble < 0)
					return null;
				res |= (uint)nibble;
			}
			return res;
		}

		static int HexToBin(char c) {
			if ('0' <= c && c <= '9')
				return c - '0';
			if ('A' <= c && c <= 'F')
				return c - 'A' + 10;
			if ('a' <= c && c <= 'f')
				return c - 'a' + 10;
			return -1;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// <see cref="HexPosition"/> converter
	/// </summary>
	public sealed class HexPositionConverter : TypeConverter {
		/// <summary>
		///
		/// </summary>
		/// <param name="context"></param>
		/// <param name="sourceType"></param>
		/// <returns></returns>
		public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
			sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

		/// <summary>
		///
		/// </summary>
		/// <param name="context"></param>
		/// <param name="culture"></param>
		/// <param name="value"></param>
		/// <returns></returns>
		public override object ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) {
			if (value is string s)
				return HexPosition.Parse(s);
			return base.ConvertFrom(context, culture, value)!;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A span in a <see cref="HexBuffer"/>
	/// </summary>
	public readonly struct HexSpan : IEquatable<HexSpan> {
		readonly HexPosition start, end;

		/// <summary>
		/// Gets a <see cref="HexSpan"/> instance that covers everything from 0 to 2^64-1, inclusive
		/// </summary>
		public static readonly HexSpan FullSpan = new HexSpan(HexPosition.Zero, HexPosition.MaxEndPosition);

		/// <summary>
		/// true if this span covers everything from 0 to 2^64-1, inclusive
		/// </summary>
		public bool IsFull => start == HexPosition.Zero && end == HexPosition.MaxEndPosition;

		/// <summary>
		/// true if it's an empty span
		/// </summary>
		public bool IsEmpty => start == end;

		/// <summary>
		/// Gets the length
		/// </summary>
		public HexPosition Length => end - start;

		/// <summary>
		/// Gets the start of the span
		/// </summary>
		public HexPosition Start => start;

		/// <summary>
		/// Gets the end of the span
		/// </summary>
		public HexPosition End => end;

		// It's not public because public ctors should only take start and length params
		HexSpan(HexPosition start, HexPosition end) {
			if (start > end)
				throw new ArgumentOutOfRangeException(nameof(end));
			if (end > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(end));
			this.start = start;
			this.end = end;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="start">Position</param>
		/// <param name="length">Length</param>
		public HexSpan(HexPosition start, ulong length) {
			if (start > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(start));
			if ((start + length) > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(length));
			this.start = start;
			end = start + length;
		}

		/// <summary>
		/// Creates a <see cref="HexSpan"/>
		/// </summary>
		/// <param name="start">Start position</param>
		/// <param name="end">End position</param>
		/// <returns></returns>
		public static HexSpan FromBounds(HexPosition start, HexPosition end) => new HexSpan(start, end);

		/// <summary>
		/// Returns true if <paramref name="span"/> lies within this span
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool Contains(HexSpan span) =>
			span.Start >= Start && span.End <= End;

		/// <summary>
		/// Returns true if <paramref name="position"/> lies within this span
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public bool Contains(HexPosition position) =>
			position >= Start && position < End;

		/// <summary>
		/// Returns the intersection or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexSpan? Intersection(HexSpan span) {
			var newStart = HexPosition.Max(Start, span.Start);
			var newEnd = HexPosition.Min(End, span.End);
			if (newStart <= newEnd)
				return FromBounds(newStart, newEnd);
			return null;
		}

		/// <summary>
		/// Returns true if <paramref name="span"/> intersects with this instance
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool IntersectsWith(HexSpan span) =>
			Start <= span.End && End >= span.Start;

		/// <summary>
		/// Gets the overlap with <paramref name="span"/> or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexSpan? Overlap(HexSpan span) {
			var newStart = HexPosition.Max(Start, span.Start);
			var newEnd = HexPosition.Min(End, span.End);
			if (newStart < newEnd)
				return FromBounds(newStart, newEnd);
			return null;
		}

		/// <summary>
		/// Returns true if this instances overlaps with <paramref name="span"/>
		/// </summary>
		/// <param name="span"></param>
		/// <returns></returns>
		public bool OverlapsWith(HexSpan span) => Overlap(span) is not null;

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="left">Left</param>
		/// <param name="right">Right</param>
		/// <returns></returns>
		public static bool operator ==(HexSpan left, HexSpan right) => left.Equals(right);

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="left">Left</param>
		/// <param name="right">Right</param>
		/// <returns></returns>
		public static bool operator !=(HexSpan left, HexSpan right) => !left.Equals(right);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexSpan other) => start == other.start && end == other.end;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Other instance</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexSpan && Equals((HexSpan)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => start.GetHashCode() ^ end.GetHashCode();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() => IsFull ? "[full]" : "[" + Start.ToString() + "," + End.ToString() + ")";
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// <see cref="HexSpanInfo"/> flags
	/// </summary>
	[Flags]
	public enum HexSpanInfoFlags {
		/// <summary>
		/// No bit is set
		/// </summary>
		None							= 0,

		/// <summary>
		/// Set if the span contains data, clear if the span doesn't contain any data
		/// </summary>
		HasData							= 0x00000001,
	}

	/// <summary>
	/// Information about a span in a <see cref="HexBuffer"/>
	/// </summary>
	public readonly struct HexSpanInfo {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Gets the flags
		/// </summary>
		public HexSpanInfoFlags Flags { get; }

		/// <summary>
		/// true if <see cref="Span"/> contains data
		/// </summary>
		public bool HasData => (Flags & HexSpanInfoFlags.HasData) != 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="flags">Flags</param>
		public HexSpanInfo(HexSpan span, HexSpanInfoFlags flags) {
			Span = span;
			Flags = flags;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Span selection flags
	/// </summary>
	[Flags]
	public enum HexSpanSelectionFlags {
		/// <summary>
		/// No bit is set
		/// </summary>
		None					= 0,

		/// <summary>
		/// Offset column
		/// </summary>
		Offset					= 0x00000001,

		/// <summary>
		/// Values column
		/// </summary>
		Values					= 0x00000002,

		/// <summary>
		/// ASCII column
		/// </summary>
		Ascii					= 0x00000004,

		/// <summary>
		/// Cells in group #0
		/// </summary>
		Group0					= 0x00000008,

		/// <summary>
		/// Cells in group #1
		/// </summary>
		Group1					= 0x00000010,

		/// <summary>
		/// Select the full cell instead of only the text
		/// </summary>
		Cell					= 0x00000020,

		/// <summary>
		/// Include the cell separator, if any
		/// </summary>
		Separator				= 0x00000040,

		/// <summary>
		/// One value at a time
		/// </summary>
		OneValue				= 0x00000080,

		/// <summary>
		/// Select all cells in the values/ASCII column
		/// </summary>
		AllCells				= 0x00000100,

		/// <summary>
		/// Select all visible cells in the values/ASCII column
		/// </summary>
		AllVisibleCells			= 0x00000200,

		/// <summary>
		/// Same as selection, select full cells and cells in values and ASCII columns
		/// </summary>
		Selection				= Values | Ascii | Cell,
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex column
	/// </summary>
	public enum HexColumnType {
		/// <summary>
		/// Offset column
		/// </summary>
		Offset,

		/// <summary>
		/// Values column
		/// </summary>
		Values,

		/// <summary>
		/// ASCII column
		/// </summary>
		Ascii,
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex offset format
	/// </summary>
	public enum HexOffsetFormat {
		/// <summary>
		/// Show just the hex digits
		/// </summary>
		Hex,

		/// <summary>
		/// Use a 0x prefix
		/// </summary>
		HexCSharp,

		/// <summary>
		/// Use a &amp;H prefix
		/// </summary>
		HexVisualBasic,

		/// <summary>
		/// Use a h suffix
		/// </summary>
		HexAssembly,
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex bytes display format
	/// </summary>
	public enum HexValuesDisplayFormat {
		/// <summary>
		/// Hex, <see cref="byte"/>
		/// </summary>
		HexByte,

		/// <summary>
		/// Hex, <see cref="ushort"/>
		/// </summary>
		HexUInt16,

		/// <summary>
		/// Hex, <see cref="uint"/>
		/// </summary>
		HexUInt32,

		/// <summary>
		/// Hex, <see cref="ulong"/>
		/// </summary>
		HexUInt64,

		/// <summary>
		/// Hex, <see cref="sbyte"/>
		/// </summary>
		HexSByte,

		/// <summary>
		/// Hex, <see cref="short"/>
		/// </summary>
		HexInt16,

		/// <summary>
		/// Hex, <see cref="int"/>
		/// </summary>
		HexInt32,

		/// <summary>
		/// Hex, <see cref="long"/>
		/// </summary>
		HexInt64,

		/// <summary>
		/// Decimal, <see cref="byte"/>
		/// </summary>
		DecimalByte,

		/// <summary>
		/// Decimal, <see cref="ushort"/>
		/// </summary>
		DecimalUInt16,

		/// <summary>
		/// Decimal, <see cref="uint"/>
		/// </summary>
		DecimalUInt32,

		/// <summary>
		/// Decimal, <see cref="ulong"/>
		/// </summary>
		DecimalUInt64,

		/// <summary>
		/// Decimal, <see cref="sbyte"/>
		/// </summary>
		DecimalSByte,

		/// <summary>
		/// Decimal, <see cref="short"/>
		/// </summary>
		DecimalInt16,

		/// <summary>
		/// Decimal, <see cref="int"/>
		/// </summary>
		DecimalInt32,

		/// <summary>
		/// Decimal, <see cref="long"/>
		/// </summary>
		DecimalInt64,

		/// <summary>
		/// <see cref="float"/>
		/// </summary>
		Single,

		/// <summary>
		/// <see cref="double"/>
		/// </summary>
		Double,

		/// <summary>
		/// 8 bits
		/// </summary>
		Bit8,

		/// <summary>
		/// Hex, <see cref="ushort"/>, Big Endian
		/// </summary>
		HexUInt16BigEndian,

		/// <summary>
		/// Hex, <see cref="uint"/>, Big Endian
		/// </summary>
		HexUInt32BigEndian,

		/// <summary>
		/// Hex, <see cref="ulong"/>, Big Endian
		/// </summary>
		HexUInt64BigEndian,

		/// <summary>
		/// Hex, <see cref="short"/>, Big Endian
		/// </summary>
		HexInt16BigEndian,

		/// <summary>
		/// Hex, <see cref="int"/>, Big Endian
		/// </summary>
		HexInt32BigEndian,

		/// <summary>
		/// Hex, <see cref="long"/>, Big Endian
		/// </summary>
		HexInt64BigEndian,

		/// <summary>
		/// Decimal, <see cref="ushort"/>, Big Endian
		/// </summary>
		DecimalUInt16BigEndian,

		/// <summary>
		/// Decimal, <see cref="uint"/>, Big Endian
		/// </summary>
		DecimalUInt32BigEndian,

		/// <summary>
		/// Decimal, <see cref="ulong"/>, Big Endian
		/// </summary>
		DecimalUInt64BigEndian,

		/// <summary>
		/// Decimal, <see cref="short"/>, Big Endian
		/// </summary>
		DecimalInt16BigEndian,

		/// <summary>
		/// Decimal, <see cref="int"/>, Big Endian
		/// </summary>
		DecimalInt32BigEndian,

		/// <summary>
		/// Decimal, <see cref="long"/>, Big Endian
		/// </summary>
		DecimalInt64BigEndian,

		/// <summary>
		/// <see cref="float"/>, Big Endian
		/// </summary>
		SingleBigEndian,

		/// <summary>
		/// <see cref="double"/>, Big Endian
		/// </summary>
		DoubleBigEndian,
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Contains a <see cref="HexBuffer"/> and a position
	/// </summary>
	public readonly struct HexBufferPoint : IEquatable<HexBufferPoint>, IComparable<HexBufferPoint> {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => Buffer is null;

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public HexBuffer Buffer { get; }

		/// <summary>
		/// Gets the position
		/// </summary>
		public HexPosition Position { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public HexBufferPoint(HexBuffer buffer, HexPosition position) {
			if (position > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
			Position = position;
		}

		/// <summary>
		/// Converts <paramref name="point"/> to a <see cref="HexPosition"/>
		/// </summary>
		/// <param name="point">Point</param>
		public static implicit operator HexPosition(HexBufferPoint point) => point.Position;

		/// <summary>
		/// Gets the byte
		/// </summary>
		/// <returns></returns>
		public byte GetByte() => Buffer.ReadByte(Position);

		/// <summary>
		/// Gets the <see cref="byte"/> or a value less than 0 if there's no data at <see cref="Position"/>
		/// </summary>
		/// <returns></returns>
		public int TryGetByte() => Position >= HexPosition.MaxEndPosition ? -1 : Buffer.TryReadByte(Position);

		/// <summary>
		/// Add <paramref name="value"/>
		/// </summary>
		/// <param name="value">Value to add</param>
		/// <returns></returns>
		public HexBufferPoint Add(HexPosition value) => new HexBufferPoint(Buffer, Position + value);

		/// <summary>
		/// Subtract <paramref name="value"/>
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public HexBufferPoint Subtract(HexPosition value) => new HexBufferPoint(Buffer, Position - value);

		/// <summary>
		/// Returns the difference of <paramref name="other"/> with this instance
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public HexPosition Difference(HexBufferPoint other) => other - this;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
		public static HexPosition operator -(HexBufferPoint left, HexBufferPoint right) => left.Position - right.Position;
		public static HexBufferPoint operator -(HexBufferPoint point, HexPosition value) => point.Subtract(value);
		public static HexBufferPoint operator +(HexBufferPoint point, HexPosition value) => point.Add(value);
		public static bool operator ==(HexBufferPoint a, HexBufferPoint b) => a.Equals(b);
		public static bool operator !=(HexBufferPoint a, HexBufferPoint b) => !a.Equals(b);
		public static bool operator <(HexBufferPoint a, HexBufferPoint b) => a.CompareTo(b) < 0;
		public static bool operator <=(HexBufferPoint a, HexBufferPoint b) => a.CompareTo(b) <= 0;
		public static bool operator >(HexBufferPoint a, HexBufferPoint b) => a.CompareTo(b) > 0;
		public static bool operator >=(HexBufferPoint a, HexBufferPoint b) => a.CompareTo(b) >= 0;
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member

		/// <summary>
		/// Compares this instance with <paramref name="other"/>
		/// </summary>
		/// <param name="other">Ohter instance</param>
		/// <returns></returns>
		public int CompareTo(HexBufferPoint other) {
			if (Buffer != other.Buffer)
				throw new ArgumentException();
			return Position.CompareTo(other.Position);
		}

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexBufferPoint other) => Buffer == other.Buffer && Position == other.Position;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexBufferPoint && Equals((HexBufferPoint)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => (Buffer?.GetHashCode() ?? 0) ^ Position.GetHashCode();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			if (Buffer is null)
				return "uninit";
			var b = TryGetByte();
			var bs = b < 0 ? "??" : b.ToString("X2");
			return Position.ToString() + "_'" + bs + "'";
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Contains a <see cref="HexBuffer"/> and a <see cref="HexSpan"/>
	/// </summary>
	public readonly struct HexBufferSpan : IEquatable<HexBufferSpan> {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => Buffer is null;

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public HexBuffer Buffer { get; }

		/// <summary>
		/// Gets the span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Gets the length
		/// </summary>
		public HexPosition Length => Span.Length;

		/// <summary>
		/// true if this span covers everything from 0 to 2^64-1, inclusive
		/// </summary>
		public bool IsFull => Span.IsFull;

		/// <summary>
		/// true if it's an empty span
		/// </summary>
		public bool IsEmpty => Span.IsEmpty;

		/// <summary>
		/// Gets the start point
		/// </summary>
		public HexBufferPoint Start => new HexBufferPoint(Buffer, Span.Start);

		/// <summary>
		/// Gets the end point. This can be 0 if the last byte is at position 2^64-1
		/// </summary>
		public HexBufferPoint End => new HexBufferPoint(Buffer, Span.End);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="span">Span</param>
		public HexBufferSpan(HexBuffer buffer, HexSpan span) {
			Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
			Span = span;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="start">Start point</param>
		/// <param name="length">Length</param>
		public HexBufferSpan(HexBuffer buffer, HexPosition start, ulong length) {
			Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
			Span = new HexSpan(start, length);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="start">Start position</param>
		/// <param name="end">End position</param>
		public HexBufferSpan(HexBufferPoint start, HexBufferPoint end) {
			if (start.Buffer != end.Buffer || start.Buffer is null)
				throw new ArgumentException();
			if (end.Position < start.Position)
				throw new ArgumentOutOfRangeException(nameof(end));
			Buffer = start.Buffer;
			Span = HexSpan.FromBounds(start, end);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="start">Start point</param>
		/// <param name="length">Length</param>
		public HexBufferSpan(HexBufferPoint start, ulong length) {
			if (start.Buffer is null)
				throw new ArgumentException();
			Buffer = start.Buffer;
			Span = new HexSpan(start, length);
		}

		/// <summary>
		/// Creates a new <see cref="HexBufferSpan"/> instance
		/// </summary>
		/// <param name="start">Start point</param>
		/// <param name="end">End point</param>
		public static HexBufferSpan FromBounds(HexBufferPoint start, HexBufferPoint end) => new HexBufferSpan(start, end);

		/// <summary>
		/// Converts this instance to a <see cref="HexSpan"/>
		/// </summary>
		/// <param name="hexBufferSpan"></param>
		public static implicit operator HexSpan(HexBufferSpan hexBufferSpan) => hexBufferSpan.Span;

		/// <summary>
		/// Gets the data
		/// </summary>
		/// <returns></returns>
		public byte[] GetData() => Buffer.ReadBytes(Span);

		/// <summary>
		/// Returns true if <paramref name="point"/> lies within this span
		/// </summary>
		/// <param name="point">Point</param>
		/// <returns></returns>
		public bool Contains(HexBufferPoint point) {
			if (point.Buffer != Buffer)
				throw new ArgumentException();
			return Span.Contains(point);
		}

		/// <summary>
		/// Returns true if <paramref name="span"/> lies within this span
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool Contains(HexSpan span) => Span.Contains(span);

		/// <summary>
		/// Returns true if <paramref name="span"/> lies within this span
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool Contains(HexBufferSpan span) {
			if (span.Buffer != Buffer)
				throw new ArgumentException();
			return Span.Contains(span.Span);
		}

		/// <summary>
		/// Returns true if <paramref name="position"/> lies within this span
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public bool Contains(HexPosition position) => Span.Contains(position);

		/// <summary>
		/// Returns true if this instances overlaps with <paramref name="span"/>
		/// </summary>
		/// <param name="span"></param>
		/// <returns></returns>
		public bool OverlapsWith(HexSpan span) => Span.OverlapsWith(span);

		/// <summary>
		/// Returns true if this instances overlaps with <paramref name="span"/>
		/// </summary>
		/// <param name="span"></param>
		/// <returns></returns>
		public bool OverlapsWith(HexBufferSpan span) {
			if (span.Buffer != Buffer)
				throw new ArgumentException();
			return Span.OverlapsWith(span.Span);
		}

		/// <summary>
		/// Gets the overlap with <paramref name="span"/> or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexBufferSpan? Overlap(HexSpan span) {
			var res = Span.Overlap(span);
			if (res is null)
				return null;
			return new HexBufferSpan(Buffer, res.Value);
		}

		/// <summary>
		/// Gets the overlap with <paramref name="span"/> or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexBufferSpan? Overlap(HexBufferSpan span) {
			if (span.Buffer != Buffer)
				throw new ArgumentException();
			var res = Span.Overlap(span.Span);
			if (res is null)
				return null;
			return new HexBufferSpan(Buffer, res.Value);
		}

		/// <summary>
		/// Returns true if <paramref name="span"/> intersects with this instance
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool IntersectsWith(HexSpan span) => Span.IntersectsWith(span);

		/// <summary>
		/// Returns true if <paramref name="span"/> intersects with this instance
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool IntersectsWith(HexBufferSpan span) {
			if (span.Buffer != Buffer)
				throw new ArgumentException();
			return Span.IntersectsWith(span.Span);
		}

		/// <summary>
		/// Returns the intersection or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexBufferSpan? Intersection(HexSpan span) {
			var res = Span.Intersection(span);
			if (res is null)
				return null;
			return new HexBufferSpan(Buffer, res.Value);
		}

		/// <summary>
		/// Returns the intersection or null if there's none
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public HexBufferSpan? Intersection(HexBufferSpan span) {
			if (span.Buffer != Buffer)
				throw new ArgumentException();
			var res = Span.Intersection(span.Span);
			if (res is null)
				return null;
			return new HexBufferSpan(Buffer, res.Value);
		}

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator ==(HexBufferSpan a, HexBufferSpan b) => a.Equals(b);

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator !=(HexBufferSpan a, HexBufferSpan b) => !a.Equals(b);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexBufferSpan other) => Buffer == other.Buffer && Span == other.Span;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexBufferSpan && Equals((HexBufferSpan)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => (Buffer?.GetHashCode() ?? 0) ^ Span.GetHashCode();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			if (Buffer is null)
				return "uninit";
			const int maxBytes = 16;
			const string ellipsis = "...";
			bool tooMuchData = Length > maxBytes;
			var sb = new StringBuilder();
			sb.Append(Span.ToString());
			sb.Append("_'");
			var pos = Span.Start;
			for (int i = 0; i < Length && i < maxBytes; i++) {
				var c = pos < HexPosition.MaxEndPosition ? Buffer.TryReadByte(pos++) : -1;
				sb.Append(c < 0 ? "??" : c.ToString("X2"));
			}
			if (tooMuchData)
				sb.Append(ellipsis);
			sb.Append('\'');
			return sb.ToString();
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex buffer span event args
	/// </summary>
	public sealed class HexBufferSpanEventArgs : EventArgs {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexBufferSpan Span { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public HexBufferSpanEventArgs(HexBufferSpan span) {
			if (span.IsDefault)
				throw new ArgumentException();
			Span = span;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Buffer span and selection flags
	/// </summary>
	public readonly struct HexBufferSpanSelection : IEquatable<HexBufferSpanSelection> {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => BufferSpan.IsDefault;

		/// <summary>
		/// Buffer span
		/// </summary>
		public HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Selection flags
		/// </summary>
		public HexSpanSelectionFlags SelectionFlags { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bufferSpan">Buffer span</param>
		/// <param name="flags">Flags</param>
		public HexBufferSpanSelection(HexBufferSpan bufferSpan, HexSpanSelectionFlags flags) {
			if (bufferSpan.IsDefault)
				throw new ArgumentException();
			BufferSpan = bufferSpan;
			SelectionFlags = flags;
		}

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexBufferSpanSelection other) => BufferSpan == other.BufferSpan && SelectionFlags == other.SelectionFlags;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexBufferSpanSelection && Equals((HexBufferSpanSelection)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => BufferSpan.GetHashCode() ^ (int)SelectionFlags;

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() => BufferSpan.ToString() + ": " + SelectionFlags.ToString();
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Cell information
	/// </summary>
	public sealed class HexCell {
		/// <summary>
		/// true if there's data in the cell even if there's no memory there; false if it's a blank cell
		/// </summary>
		public bool HasData { get; }

		/// <summary>
		/// Index in <see cref="HexCellCollection"/>
		/// </summary>
		public int Index { get; }

		/// <summary>
		/// Group index
		/// </summary>
		public int GroupIndex { get; }

		/// <summary>
		/// Gets the buffer span. It's valid if <see cref="HasData"/> is true
		/// </summary>
		public HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Gets the start position. It's valid if <see cref="HasData"/> is true
		/// </summary>
		public HexBufferPoint BufferStart => BufferSpan.Start;

		/// <summary>
		/// Gets the end position. It's valid if <see cref="HasData"/> is true
		/// </summary>
		public HexBufferPoint BufferEnd => BufferSpan.End;

		/// <summary>
		/// Span of the text
		/// </summary>
		public VST.Span TextSpan { get; }

		/// <summary>
		/// Span of the cell, some of the span could be whitespace
		/// </summary>
		public VST.Span CellSpan { get; }

		/// <summary>
		/// Span of the cell separator
		/// </summary>
		public VST.Span SeparatorSpan { get; }

		/// <summary>
		/// Includes the whole cell and separator span
		/// </summary>
		public VST.Span FullSpan { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="index">Cell index</param>
		/// <param name="groupIndex">Group index</param>
		/// <param name="bufferSpan">Buffer span or the default value if there's no data</param>
		/// <param name="textSpan">Span of the text. This span doesn't include any whitespace before and after the text.</param>
		/// <param name="cellSpan">Span of the cell, some of the span could be whitespace</param>
		/// <param name="separatorSpan">Span of the cell separator</param>
		/// <param name="fullSpan">Includes the whole cell and separator span</param>
		public HexCell(int index, int groupIndex, HexBufferSpan bufferSpan, VST.Span textSpan, VST.Span cellSpan, VST.Span separatorSpan, VST.Span fullSpan) {
			if (index < 0)
				throw new ArgumentOutOfRangeException(nameof(index));
			if (groupIndex < 0 || groupIndex > 1)
				throw new ArgumentOutOfRangeException(nameof(groupIndex));
			if (cellSpan.Length == 0)
				throw new ArgumentOutOfRangeException(nameof(cellSpan));
			if (!fullSpan.Contains(cellSpan))
				throw new ArgumentOutOfRangeException(nameof(cellSpan));
			HasData = !bufferSpan.IsDefault;
			Index = index;
			GroupIndex = groupIndex;
			BufferSpan = bufferSpan;
			TextSpan = textSpan;
			CellSpan = cellSpan;
			SeparatorSpan = separatorSpan;
			FullSpan = fullSpan;
		}

		/// <summary>
		/// Gets a text span
		/// </summary>
		/// <param name="flags">Flags, only <see cref="HexSpanSelectionFlags.Cell"/> and
		/// <see cref="HexSpanSelectionFlags.Separator"/> are checked</param>
		/// <returns></returns>
		public VST.Span GetSpan(HexSpanSelectionFlags flags) {
			if ((flags & HexSpanSelectionFlags.Cell) == 0) {
				if ((flags & HexSpanSelectionFlags.Separator) != 0)
					throw new ArgumentOutOfRangeException(nameof(flags));
				return TextSpan;
			}
			if ((flags & HexSpanSelectionFlags.Separator) != 0)
				return FullSpan;
			return CellSpan;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex cell collection
	/// </summary>
	public readonly struct HexCellCollection {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => cells is null;

		/// <summary>
		/// Gets the empty collection
		/// </summary>
		public static readonly HexCellCollection Empty = new HexCellCollection(Array.Empty<HexCell>());

		readonly HexCell[] cells;
		readonly int validStart, validEnd;

		/// <summary>
		/// Gets the number of elements in this collection
		/// </summary>
		public int Count => cells.Length;

		/// <summary>
		/// Gets the span of cells in the collection that have data (<see cref="HexCell.HasData"/> is true)
		/// </summary>
		public VST.Span HasDataSpan => VST.Span.FromBounds(validStart, validEnd);

		/// <summary>
		/// Gets a cell
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public HexCell this[int index] => cells[index];

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="cells">All cells</param>
		public HexCellCollection(HexCell[] cells) {
			if (cells is null)
				throw new ArgumentNullException(nameof(cells));
			for (int i = 0; i < cells.Length; i++) {
				if (cells[i].HasData) {
					validStart = i;
					int j = cells.Length - 1;
					while (!cells[j].HasData)
						j--;
					validEnd = j + 1;
					goto done;
				}
			}
			validStart = 0;
			validEnd = 0;
done:;
#if DEBUG
			for (int i = 0; i < cells.Length; i++) {
				if (cells[i].Index != i)
					throw new ArgumentException();
				if (cells[i].HasData != (validStart <= i && i < validEnd))
					throw new ArgumentException();
			}
			for (int i = validStart + 1; i < validEnd; i++) {
				if (cells[i - 1].BufferEnd != cells[i].BufferStart)
					throw new ArgumentException();
				if (cells[i - 1].BufferSpan.Length != cells[i].BufferSpan.Length && i + 1 != validEnd)
					throw new ArgumentException();
			}
#endif
			this.cells = cells;
		}

		/// <summary>
		/// Gets the cell that contains <paramref name="point"/>
		/// </summary>
		/// <param name="point">Point</param>
		/// <returns></returns>
		public HexCell? GetCell(HexBufferPoint point) {
			int index = GetStartIndex(point);
			if (validStart <= index && index < validEnd)
				return cells[index];
			return null;
		}

		/// <summary>
		/// Gets all cells, including unused cells
		/// </summary>
		/// <returns></returns>
		public IEnumerable<HexCell> GetCells() {
			foreach (var cell in cells)
				yield return cell;
		}

		/// <summary>
		/// Gets all visible cells
		/// </summary>
		/// <returns></returns>
		public IEnumerable<HexCell> GetVisibleCells() {
			for (int i = validStart; i < validEnd; i++)
				yield return cells[i];
		}

		/// <summary>
		/// Gets all cells that are contained in <paramref name="span"/>. The returned cells
		/// are ordered by index.
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public IEnumerable<HexCell> GetCells(HexBufferSpan span) {
			int index = GetStartIndex(span.Start);
			if (index >= validStart) {
				while (index < validEnd) {
					var cell = cells[index];
					Debug.Assert(cell.HasData);
					if (span.End <= cell.BufferStart)
						break;
					yield return cell;
					index++;
				}
			}
		}

		int GetStartIndex(HexBufferPoint position) {
			var cellsLocal = cells;
			int lo = validStart, hi = validEnd;
			if (lo >= hi)
				return -1;
			var cellFirst = cellsLocal[lo];
			var cellLast = cellsLocal[hi - 1];
			if (position < cellFirst.BufferStart || position >= cellLast.BufferEnd)
				return -1;
			return lo + (int)((position - cellFirst.BufferStart).ToUInt64() / cellFirst.BufferSpan.Length.ToUInt64());
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A position within a cell
	/// </summary>
	public readonly struct HexCellPosition : IEquatable<HexCellPosition> {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => BufferPosition.IsDefault;

		/// <summary>
		/// Gets the column
		/// </summary>
		public HexColumnType Column { get; }

		/// <summary>
		/// Gets the buffer position
		/// </summary>
		public HexBufferPoint BufferPosition { get; }

		/// <summary>
		/// Gets the position within the cell
		/// </summary>
		public int CellPosition { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="column">Column</param>
		/// <param name="bufferPosition">Buffer position</param>
		/// <param name="cellPosition">Position within the cell</param>
		public HexCellPosition(HexColumnType column, HexBufferPoint bufferPosition, int cellPosition) {
			if (column != HexColumnType.Values && column != HexColumnType.Ascii)
				throw new ArgumentOutOfRangeException(nameof(column));
			if (bufferPosition.IsDefault)
				throw new ArgumentException();
			if (cellPosition < 0)
				throw new ArgumentOutOfRangeException(nameof(cellPosition));
			Column = column;
			BufferPosition = bufferPosition;
			CellPosition = cellPosition;
		}

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator ==(HexCellPosition a, HexCellPosition b) => a.Equals(b);

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator !=(HexCellPosition a, HexCellPosition b) => !a.Equals(b);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexCellPosition other) => Column == other.Column && BufferPosition == other.BufferPosition && CellPosition == other.CellPosition;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexCellPosition && Equals((HexCellPosition)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => (int)Column ^ BufferPosition.GetHashCode() ^ CellPosition.GetHashCode();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() => "[" + Column.ToString() + "," + BufferPosition.ToString() + "," + CellPosition.ToString() + "]";
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A position in a hex column
	/// </summary>
	public readonly struct HexColumnPosition : IEquatable<HexColumnPosition> {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => ValuePosition.IsDefault;

		/// <summary>
		/// Active column
		/// </summary>
		public HexColumnType ActiveColumn { get; }

		/// <summary>
		/// Position in the values column
		/// </summary>
		public HexCellPosition ValuePosition { get; }

		/// <summary>
		/// Position in the ASCII column
		/// </summary>
		public HexCellPosition AsciiPosition { get; }

		/// <summary>
		/// Gets the active position (<see cref="ValuePosition"/> or <see cref="AsciiPosition"/>)
		/// </summary>
		public HexCellPosition ActivePosition {
			get {
				switch (ActiveColumn) {
				case HexColumnType.Values:	return ValuePosition;
				case HexColumnType.Ascii:	return AsciiPosition;
				case HexColumnType.Offset:
				default:
					throw new InvalidOperationException();
				}
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="activeColumn">Active column</param>
		/// <param name="valuePosition">Position in the values column</param>
		/// <param name="asciiPosition">Position in the ASCII column</param>
		public HexColumnPosition(HexColumnType activeColumn, HexCellPosition valuePosition, HexCellPosition asciiPosition) {
			if (activeColumn != HexColumnType.Values && activeColumn != HexColumnType.Ascii)
				throw new ArgumentOutOfRangeException(nameof(activeColumn));
			if (valuePosition.IsDefault || valuePosition.Column != HexColumnType.Values)
				throw new ArgumentException();
			if (asciiPosition.IsDefault || asciiPosition.Column != HexColumnType.Ascii)
				throw new ArgumentException();
			ActiveColumn = activeColumn;
			ValuePosition = valuePosition;
			AsciiPosition = asciiPosition;
		}

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator ==(HexColumnPosition a, HexColumnPosition b) => a.Equals(b);

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static bool operator !=(HexColumnPosition a, HexColumnPosition b) => !a.Equals(b);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexColumnPosition other) => ActiveColumn == other.ActiveColumn && ValuePosition.Equals(other.ValuePosition) && AsciiPosition.Equals(other.AsciiPosition);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexColumnPosition && Equals((HexColumnPosition)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() => (int)ActiveColumn ^ ValuePosition.GetHashCode() ^ AsciiPosition.GetHashCode();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() => "[" + ActiveColumn.ToString() + ",V=" + ValuePosition.ToString() + ",A=" + AsciiPosition.ToString() + "]";
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A <see cref="HexBuffer"/> change
	/// </summary>
	public abstract class HexChange {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexChange() { }

		/// <summary>
		/// Gets the difference in buffer length after the change
		/// </summary>
		public abstract long Delta { get; }

		/// <summary>
		/// Gets the new data
		/// </summary>
		public abstract byte[] NewData { get; }

		/// <summary>
		/// Gets the new position after the hex change
		/// </summary>
		public abstract HexPosition NewPosition { get; }

		/// <summary>
		/// Gets the new end position after the hex change
		/// </summary>
		public abstract HexPosition NewEnd { get; }

		/// <summary>
		/// Gets the new length
		/// </summary>
		public abstract HexPosition NewLength { get; }

		/// <summary>
		/// Gets the span after the hex change
		/// </summary>
		public abstract HexSpan NewSpan { get; }

		/// <summary>
		/// Gets the old data
		/// </summary>
		public abstract byte[] OldData { get; }

		/// <summary>
		/// Gets the old position before the hex change
		/// </summary>
		public abstract HexPosition OldPosition { get; }

		/// <summary>
		/// Gets the old end position before the hex change
		/// </summary>
		public abstract HexPosition OldEnd { get; }

		/// <summary>
		/// Gets the old length
		/// </summary>
		public abstract HexPosition OldLength { get; }

		/// <summary>
		/// Gets the span before the hex change
		/// </summary>
		public abstract HexSpan OldSpan { get; }
	}
}

namespace dnSpy.Contracts.Hex {
	sealed class HexChangeImpl : HexChange {
		readonly HexPosition oldPosition;
		readonly HexPosition newPosition;
		readonly byte[] oldData;
		readonly byte[] newData;

		public override long Delta => newData.LongLength - oldData.LongLength;

		public override byte[] NewData => newData;
		public override HexPosition NewPosition => newPosition;
		public override HexPosition NewEnd => newPosition + newData.LongLength;
		public override HexPosition NewLength => newData.LongLength;
		public override HexSpan NewSpan => new HexSpan(newPosition, (ulong)newData.LongLength);

		public override byte[] OldData => oldData;
		public override HexPosition OldPosition => oldPosition;
		public override HexPosition OldEnd => oldPosition + oldData.LongLength;
		public override HexPosition OldLength => oldData.LongLength;
		public override HexSpan OldSpan => new HexSpan(oldPosition, (ulong)oldData.LongLength);

		public HexChangeImpl(HexPosition position, byte[] oldData, byte[] newData) {
			if (position > HexPosition.MaxEndPosition || position + oldData.LongLength > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (position + newData.LongLength > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			oldPosition = position;
			newPosition = position;
			this.oldData = oldData ?? throw new ArgumentNullException(nameof(oldData));
			this.newData = newData ?? throw new ArgumentNullException(nameof(newData));
		}

		public HexChangeImpl(HexPosition oldPosition, byte[] oldData, HexPosition newPosition, byte[] newData) {
			if (oldPosition > HexPosition.MaxEndPosition || oldPosition + oldData.LongLength > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(oldPosition));
			if (newPosition > HexPosition.MaxEndPosition || newPosition + newData.LongLength > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(newPosition));
			this.oldPosition = oldPosition;
			this.newPosition = newPosition;
			this.oldData = oldData ?? throw new ArgumentNullException(nameof(oldData));
			this.newData = newData ?? throw new ArgumentNullException(nameof(newData));
		}

		public override string ToString() => $"old={OldSpan}:'{GetString(OldData)}' new={NewSpan}:'{GetString(NewData)}'";

		static string GetString(byte[] d) {
			const int maxBytes = 16;
			const string ellipsis = "...";
			bool tooMuchData = d.LongLength > maxBytes;
			var sb = new StringBuilder((tooMuchData ? maxBytes + ellipsis.Length : d.Length) * 2);
			for (int i = 0; i < d.Length && i < maxBytes; i++)
				sb.Append(d[i].ToString("X2"));
			if (tooMuchData)
				sb.Append(ellipsis);
			return sb.ToString();
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A normalized read-only <see cref="HexChange"/> collection
	/// </summary>
	public sealed class NormalizedHexChangeCollection : IList<HexChange> {
		/// <summary>
		/// Gets
		/// </summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public HexChange this[int index] {
			get => changes[index];
			set => throw new NotSupportedException();
		}

		/// <summary>
		/// Gets the number of elements in this collection
		/// </summary>
		public int Count => changes.Length;

		bool ICollection<HexChange>.IsReadOnly => true;

		readonly HexChange[] changes;

		NormalizedHexChangeCollection(HexChange[] changes) => this.changes = changes;

		/// <summary>
		/// Creates an instance
		/// </summary>
		/// <param name="change">Change</param>
		/// <returns></returns>
		public static NormalizedHexChangeCollection Create(HexChange change) {
			if (change is null)
				throw new ArgumentNullException(nameof(change));
			return new NormalizedHexChangeCollection(new[] { change });
		}

		/// <summary>
		/// Creates an instance
		/// </summary>
		/// <param name="changes">Changes</param>
		/// <returns></returns>
		public static NormalizedHexChangeCollection Create(IList<HexChange> changes) {
			if (changes is null)
				throw new ArgumentNullException(nameof(changes));
			if (changes.Count == 0)
				return new NormalizedHexChangeCollection(Array.Empty<HexChange>());
			if (changes.Count == 1)
				return new NormalizedHexChangeCollection(new[] { changes[0] });
			return new NormalizedHexChangeCollection(CreateNormalizedList(changes).ToArray());
		}

		static IList<HexChange> CreateNormalizedList(IList<HexChange> changes) {
			if (changes.Count == 0)
				return Array.Empty<HexChange>();

			var list = new List<HexChange>(changes.Count);
			list.AddRange(changes);
			list.Sort(Comparer.Instance);
			for (int i = list.Count - 2; i >= 0; i--) {
				var a = list[i];
				var b = list[i + 1];
				// We'll fix these in the next loop, and they must not have been normalized yet
				Debug.Assert(a.OldPosition == a.NewPosition && b.OldPosition == b.NewPosition);
				if (a.OldSpan.OverlapsWith(b.OldSpan))
					throw new NotSupportedException($"Overlapping {nameof(HexChange)}s is not supported");
				if (a.OldSpan.IntersectsWith(b.OldSpan)) {
					list[i] = new HexChangeImpl(a.OldPosition, Add(a.OldData, b.OldData), Add(a.NewData, b.NewData));
					list.RemoveAt(i + 1);
				}
			}

			long deletedBytes = 0;
			for (int i = 0; i < list.Count; i++) {
				var change = list[i];
				if (deletedBytes != 0) {
					var newChange = new HexChangeImpl(change.OldPosition, change.OldData, change.NewPosition - deletedBytes, change.NewData);
					list[i] = newChange;
				}
				deletedBytes += -change.Delta;
			}
			return new NormalizedHexChangeCollection(list.ToArray());
		}

		static byte[] Add(byte[] a, byte[] b) {
			if (a.Length == 0)
				return b;
			if (b.Length == 0)
				return a;
			var res = new byte[a.Length + b.Length];
			Array.Copy(a, 0, res, 0, a.Length);
			Array.Copy(b, 0, res, a.Length, b.Length);
			return res;
		}

		sealed class Comparer : IComparer<HexChange> {
			public static readonly Comparer Instance = new Comparer();
			public int Compare([AllowNull] HexChange x, [AllowNull] HexChange y) {
				if ((object?)x == y)
					return 0;
				if (x is null)
					return -1;
				if (y is null)
					return 1;
				return x.OldPosition.CompareTo(y.OldPosition);
			}
		}

		/// <summary>
		/// Returns true if <paramref name="item"/> is a part of this collection
		/// </summary>
		/// <param name="item">Item</param>
		/// <returns></returns>
		public bool Contains(HexChange item) => Array.IndexOf(changes, item) >= 0;

		/// <summary>
		/// Returns the index of <paramref name="item"/> in this collection or a value less than 0 if it's not a part of this collection
		/// </summary>
		/// <param name="item">Item</param>
		/// <returns></returns>
		public int IndexOf(HexChange item) => Array.IndexOf(changes, item);

		/// <summary>
		/// Copies this collection to an array
		/// </summary>
		/// <param name="array">Destination array</param>
		/// <param name="arrayIndex">Destination array index</param>
		public void CopyTo(HexChange[] array, int arrayIndex) => Array.Copy(changes, 0, array, arrayIndex, changes.Length);

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary>
		/// Returns an enumerator
		/// </summary>
		/// <returns></returns>
		public IEnumerator<HexChange> GetEnumerator() {
			foreach (var c in changes)
				yield return c;
		}

		void ICollection<HexChange>.Add(HexChange item) => throw new NotSupportedException();

		void ICollection<HexChange>.Clear() => throw new NotSupportedException();

		void IList<HexChange>.Insert(int index, HexChange item) => throw new NotSupportedException();

		bool ICollection<HexChange>.Remove(HexChange item) => throw new NotSupportedException();

		void IList<HexChange>.RemoveAt(int index) => throw new NotSupportedException();
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Normalized <see cref="HexSpan"/> collection
	/// </summary>
	public sealed class NormalizedHexSpanCollection : ReadOnlyCollection<HexSpan>, IEquatable<NormalizedHexSpanCollection?> {
		/// <summary>
		/// An empty collection
		/// </summary>
		public new static readonly NormalizedHexSpanCollection Empty = new NormalizedHexSpanCollection();

		/// <summary>
		/// Constructor
		/// </summary>
		public NormalizedHexSpanCollection()
			: base(Array.Empty<HexSpan>()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public NormalizedHexSpanCollection(HexSpan span)
			: base(new HexSpan[1] { span }) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="spans">Spans</param>
		public NormalizedHexSpanCollection(IEnumerable<HexSpan> spans)
			: base(Normalize(spans)) {
		}

		static HexSpan[] Normalize(IEnumerable<HexSpan> spans) {
			if (spans is null)
				throw new ArgumentNullException(nameof(spans));
			var list = new List<HexSpan>(spans);
			if (list.Count <= 1)
				return list.ToArray();
			list.Sort(HexSpanComparer.Instance);
			int index = 0;
			var start = list[0].Start;
			var end = list[0].End;
			for (int i = 1; i < list.Count; i++) {
				var span = list[i];
				if (end < span.Start) {
					list[index++] = HexSpan.FromBounds(start, end);
					start = span.Start;
					end = span.End;
				}
				else
					end = HexPosition.Max(end, span.End);
			}
			list[index++] = HexSpan.FromBounds(start, end);
			var ary = new HexSpan[index];
			list.CopyTo(0, ary, 0, ary.Length);
			return ary;
		}

		sealed class HexSpanComparer : IComparer<HexSpan> {
			public static readonly HexSpanComparer Instance = new HexSpanComparer();
			public int Compare([AllowNull] HexSpan x, [AllowNull] HexSpan y) => x.Start.CompareTo(y.Start);
		}

		/// <summary>
		/// Returns true if any of the spans in this instance overlaps with <paramref name="span"/>
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool OverlapsWith(HexSpan span) {
			for (int i = 0; i < Count; i++) {
				if (this[i].OverlapsWith(span))
					return true;
			}
			return false;
		}

		/// <summary>
		/// Returns true if any of the spans in this instance intersects with <paramref name="span"/>
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool IntersectsWith(HexSpan span) {
			for (int i = 0; i < Count; i++) {
				if (this[i].IntersectsWith(span))
					return true;
			}
			return false;
		}

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="left"></param>
		/// <param name="right"></param>
		/// <returns></returns>
		public static bool operator ==(NormalizedHexSpanCollection? left, NormalizedHexSpanCollection? right) {
			if ((object?)left == right)
				return true;
			if (left is null || right is null)
				return false;
			return left.Equals(right);
		}

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="left"></param>
		/// <param name="right"></param>
		/// <returns></returns>
		public static bool operator !=(NormalizedHexSpanCollection? left, NormalizedHexSpanCollection? right) => !(left == right);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(NormalizedHexSpanCollection? other) {
			if (other is null)
				return false;
			if (Count != other.Count)
				return false;
			for (int i = 0; i < Count; i++) {
				if (this[i] != other[i])
					return false;
			}
			return true;
		}

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => Equals(obj as NormalizedHexSpanCollection);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() {
			int hc = 0;
			for (int i = 0; i < Count; i++)
				hc ^= this[i].GetHashCode();
			return hc;
		}

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			var sb = new StringBuilder();
			sb.Append('{');
			foreach (var span in this)
				sb.Append(span.ToString());
			sb.Append('}');
			return sb.ToString();
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Normalized <see cref="HexBufferSpan"/> collection
	/// </summary>
	public sealed class NormalizedHexBufferSpanCollection : IList<HexBufferSpan>, IList, IEquatable<NormalizedHexBufferSpanCollection?> {
		/// <summary>
		/// An empty collection
		/// </summary>
		public static readonly NormalizedHexBufferSpanCollection Empty = new NormalizedHexBufferSpanCollection();

		readonly NormalizedHexSpanCollection coll;
		readonly HexBuffer? buffer;

		/// <summary>
		/// Constructor
		/// </summary>
		public NormalizedHexBufferSpanCollection() {
			coll = NormalizedHexSpanCollection.Empty;
			buffer = null;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="spans">Spans</param>
		public NormalizedHexBufferSpanCollection(HexBuffer buffer, NormalizedHexSpanCollection spans) {
			coll = spans ?? throw new ArgumentNullException(nameof(spans));
			this.buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="spans">Spans</param>
		public NormalizedHexBufferSpanCollection(HexBuffer buffer, IEnumerable<HexSpan> spans) {
			if (spans is null)
				throw new ArgumentNullException(nameof(spans));
			coll = new NormalizedHexSpanCollection(spans);
			this.buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="span">Span</param>
		public NormalizedHexBufferSpanCollection(HexBuffer buffer, HexSpan span) {
			coll = new NormalizedHexSpanCollection(span);
			this.buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public NormalizedHexBufferSpanCollection(HexBufferSpan span) {
			if (span.IsDefault)
				throw new ArgumentException();
			coll = new NormalizedHexSpanCollection(span.Span);
			buffer = span.Buffer;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="spans">Spans</param>
		public NormalizedHexBufferSpanCollection(IEnumerable<HexBufferSpan> spans) {
			if (spans is null)
				throw new ArgumentNullException(nameof(spans));
			var list = new List<HexSpan>();
			HexBuffer? buffer = null;
			foreach (var span in spans) {
				if (span.IsDefault)
					throw new ArgumentException();
				if (buffer is not null && buffer != span.Buffer)
					throw new ArgumentException();
				buffer = span.Buffer;
				list.Add(span.Span);
			}
			this.buffer = buffer;
			coll = new NormalizedHexSpanCollection(list);
		}

		/// <summary>
		/// implicit operator NormalizedHexSpanCollection
		/// </summary>
		/// <param name="spans"></param>
		public static implicit operator NormalizedHexSpanCollection(NormalizedHexBufferSpanCollection spans) {
			if (spans is null)
				throw new ArgumentNullException(nameof(spans));
			return spans.coll;
		}

		/// <summary>
		/// Returns true if any of the spans in this instance overlaps with <paramref name="span"/>
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool OverlapsWith(HexBufferSpan span) {
			if (span.IsDefault)
				throw new ArgumentException();
			// buffer could be null if Count is 0
			if (Count == 0)
				return false;
			if (span.Buffer != buffer)
				throw new ArgumentException();
			return coll.OverlapsWith(span.Span);
		}

		/// <summary>
		/// Returns true if any of the spans in this instance intersects with <paramref name="span"/>
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public bool IntersectsWith(HexBufferSpan span) {
			if (span.IsDefault)
				throw new ArgumentException();
			// buffer could be null if Count is 0
			if (Count == 0)
				return false;
			if (span.Buffer != buffer)
				throw new ArgumentException();
			return coll.IntersectsWith(span.Span);
		}

		/// <summary>
		/// Gets the span at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public HexBufferSpan this[int index] {
			get => new HexBufferSpan(buffer!, coll[index]);// if buffer's null, coll is empty and throws
			set => throw new NotSupportedException();
		}

		object? IList.this[int index] {
			get => this[index];
			set => throw new NotSupportedException();
		}

		/// <summary>
		/// Gets the number of elements in the collection
		/// </summary>
		public int Count => coll.Count;

		bool IList.IsFixedSize => true;
		bool ICollection<HexBufferSpan>.IsReadOnly => true;
		bool IList.IsReadOnly => true;
		bool ICollection.IsSynchronized => false;
		object ICollection.SyncRoot => ((IList)coll).SyncRoot;

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary>
		/// Gets the enumerator
		/// </summary>
		/// <returns></returns>
		public IEnumerator<HexBufferSpan> GetEnumerator() {
			foreach (var span in coll) {
				Debug2.Assert(buffer is not null);// Can't be null if coll is non-empty
				yield return new HexBufferSpan(buffer!, span);
			}
		}

		// These don't seem very useful
		bool ICollection<HexBufferSpan>.Contains(HexBufferSpan item) => throw new NotImplementedException();
		void ICollection<HexBufferSpan>.CopyTo(HexBufferSpan[] array, int arrayIndex) => throw new NotImplementedException();
		int IList<HexBufferSpan>.IndexOf(HexBufferSpan item) => throw new NotImplementedException();
		void ICollection.CopyTo(Array array, int index) => throw new NotImplementedException();
		bool IList.Contains(object? value) => throw new NotImplementedException();
		int IList.IndexOf(object? value) => throw new NotImplementedException();

		// It's a read-only collection
		int IList.Add(object? value) => throw new NotSupportedException();
		void ICollection<HexBufferSpan>.Add(HexBufferSpan item) => throw new NotSupportedException();
		void IList.Clear() => throw new NotSupportedException();
		void ICollection<HexBufferSpan>.Clear() => throw new NotSupportedException();
		void IList.Insert(int index, object? value) => throw new NotSupportedException();
		void IList<HexBufferSpan>.Insert(int index, HexBufferSpan item) => throw new NotSupportedException();
		void IList.Remove(object? value) => throw new NotSupportedException();
		bool ICollection<HexBufferSpan>.Remove(HexBufferSpan item) => throw new NotSupportedException();
		void IList.RemoveAt(int index) => throw new NotSupportedException();
		void IList<HexBufferSpan>.RemoveAt(int index) => throw new NotSupportedException();

		/// <summary>
		/// operator ==()
		/// </summary>
		/// <param name="left"></param>
		/// <param name="right"></param>
		/// <returns></returns>
		public static bool operator ==(NormalizedHexBufferSpanCollection? left, NormalizedHexBufferSpanCollection? right) {
			if ((object?)left == right)
				return true;
			if (left is null || right is null)
				return false;
			return left.Equals(right);
		}

		/// <summary>
		/// operator !=()
		/// </summary>
		/// <param name="left"></param>
		/// <param name="right"></param>
		/// <returns></returns>
		public static bool operator !=(NormalizedHexBufferSpanCollection? left, NormalizedHexBufferSpanCollection? right) => !(left == right);

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(NormalizedHexBufferSpanCollection? other) {
			if (other is null)
				return false;
			if (Count != other.Count)
				return false;
			if (buffer != other.buffer)
				return false;
			for (int i = 0; i < Count; i++) {
				if (coll[i] != other.coll[i])
					return false;
			}
			return true;
		}

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => Equals(obj as NormalizedHexBufferSpanCollection);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() {
			int hc = buffer?.GetHashCode() ?? 0;
			for (int i = 0; i < Count; i++)
				hc ^= this[i].GetHashCode();
			return hc;
		}

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			if (Count == 1)
				return coll[0].ToString();
			return coll.ToString();
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// <see cref="Buffer"/> version
	/// </summary>
	public abstract class HexVersion {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexVersion() { }

		/// <summary>
		/// Gets the <see cref="Buffer"/>
		/// </summary>
		public abstract HexBuffer Buffer { get; }

		/// <summary>
		/// Gets all hex changes or null if this is the latest version
		/// </summary>
		public abstract NormalizedHexChangeCollection? Changes { get; }

		/// <summary>
		/// Next version or null if this is the latest version
		/// </summary>
		public abstract HexVersion? Next { get; }

		/// <summary>
		/// Version number
		/// </summary>
		public abstract int VersionNumber { get; }

		/// <summary>
		/// Re-iterated version number used by undo/redo
		/// </summary>
		public abstract int ReiteratedVersionNumber { get; }
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex version changed event args
	/// </summary>
	public abstract class HexVersionChangedEventArgs : EventArgs {
		/// <summary>
		/// Version before the change
		/// </summary>
		public HexVersion BeforeVersion { get; }

		/// <summary>
		/// Version after the change
		/// </summary>
		public HexVersion AfterVersion { get; }

		/// <summary>
		/// Edit tag passed to <see cref="HexBuffer.CreateEdit(int?, object)"/>
		/// </summary>
		public object? EditTag { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="beforeVersion">Version before the change</param>
		/// <param name="afterVersion">Version after the change</param>
		/// <param name="editTag">Edit tag</param>
		protected HexVersionChangedEventArgs(HexVersion beforeVersion, HexVersion afterVersion, object? editTag) {
			BeforeVersion = beforeVersion ?? throw new ArgumentNullException(nameof(beforeVersion));
			AfterVersion = afterVersion ?? throw new ArgumentNullException(nameof(afterVersion));
			EditTag = editTag;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex content changed event args
	/// </summary>
	public sealed class HexContentChangedEventArgs : HexVersionChangedEventArgs {
		/// <summary>
		/// Gets the changes
		/// </summary>
		public NormalizedHexChangeCollection Changes => BeforeVersion.Changes!;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="beforeVersion">Version before the change</param>
		/// <param name="afterVersion">Version after the change</param>
		/// <param name="editTag">Edit tag</param>
		public HexContentChangedEventArgs(HexVersion beforeVersion, HexVersion afterVersion, object? editTag)
			: base(beforeVersion, afterVersion, editTag) {
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex content changing event args
	/// </summary>
	public sealed class HexContentChangingEventArgs : EventArgs {
		/// <summary>
		/// true if <see cref="Cancel"/> has been called
		/// </summary>
		public bool Canceled { get; private set; }

		/// <summary>
		/// Version before the change
		/// </summary>
		public HexVersion BeforeVersion { get; }

		/// <summary>
		/// Edit tag
		/// </summary>
		public object? EditTag { get; }

		readonly Action<HexContentChangingEventArgs>? cancelAction;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="beforeVersion">Version before the change</param>
		/// <param name="editTag">Edit tag</param>
		/// <param name="cancelAction">Called when <see cref="Cancel"/> gets called</param>
		public HexContentChangingEventArgs(HexVersion beforeVersion, object? editTag, Action<HexContentChangingEventArgs>? cancelAction) {
			BeforeVersion = beforeVersion;
			EditTag = editTag;
			this.cancelAction = cancelAction;
		}

		/// <summary>
		/// Cancels the edit
		/// </summary>
		public void Cancel() {
			if (!Canceled) {
				Canceled = true;
				cancelAction?.Invoke(this);
			}
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex buffer tags
	/// </summary>
	public sealed class HexTags : IEnumerable<string> {
		readonly HashSet<string> tags;

		internal HexTags(IEnumerable<string> tags) {
			if (tags is null)
				throw new ArgumentNullException(nameof(tags));
			this.tags = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Checks whether <paramref name="tag"/> exists in the collection
		/// </summary>
		/// <param name="tag">Tag</param>
		/// <returns></returns>
		public bool Contains(string tag) => tags.Contains(tag);

		/// <summary>
		/// Gets all tags
		/// </summary>
		/// <returns></returns>
		public IEnumerator<string> GetEnumerator() {
			foreach (var tag in tags)
				yield return tag;
		}

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Contains bytes and information about whether a byte exists in the stream
	/// </summary>
	public readonly struct HexBytes {
		/// <summary>
		/// Gets the empty instance
		/// </summary>
		public static readonly HexBytes Empty = new HexBytes(Array.Empty<byte>());

		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => bytes is null;

		/// <summary>
		/// Gets the length in bytes
		/// </summary>
		public int Length => bytes.Length;

		/// <summary>
		/// Returns true if all bytes are valid, false if all bytes are invalid, or null
		/// if it's not known (use <see cref="IsValid(int)"/>)
		/// </summary>
		public bool? AllValid => validBytes is not null ? (bool?)null : allValid;

		readonly byte[] bytes;
		readonly bool allValid;// Only used if the bit array is null
		readonly BitArray? validBytes;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bytes">All bytes and all of them are valid</param>
		public HexBytes(byte[] bytes) {
			this.bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
			validBytes = null;
			allValid = true;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bytes">All bytes</param>
		/// <param name="allValid">true if all bytes are valid, false if all bytes are invalid</param>
		public HexBytes(byte[] bytes, bool allValid) {
			this.bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
			validBytes = null;
			this.allValid = allValid;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bytes">All bytes. All invalid bytes should be cleared</param>
		/// <param name="validBytes">Valid bytes</param>
		public HexBytes(byte[] bytes, BitArray validBytes) {
			if (bytes is null)
				throw new ArgumentNullException(nameof(bytes));
			if (validBytes is null)
				throw new ArgumentNullException(nameof(validBytes));
			if (validBytes.Length != bytes.LongLength)
				throw new ArgumentOutOfRangeException(nameof(bytes));
			this.bytes = bytes;
			allValid = false;// This field isn't used if the bit array is non-null
			this.validBytes = validBytes;
		}

		/// <summary>
		/// Checks whether the byte at <paramref name="index"/> is valid
		/// </summary>
		/// <param name="index">Index of byte</param>
		/// <returns></returns>
		public bool IsValid(int index) {
			if (validBytes is null)
				return allValid;
			return index < validBytes.Length && validBytes.Get(index);
		}

		/// <summary>
		/// Checks whether the byte at <paramref name="index"/> is valid
		/// </summary>
		/// <param name="index">Index of byte</param>
		/// <returns></returns>
		public bool IsValid(long index) {
			if (validBytes is null)
				return allValid;
			return index <= int.MaxValue && (int)index < validBytes.Length ? validBytes.Get((int)index) : true;
		}

		/// <summary>
		/// Returns the byte at <paramref name="index"/> or a value less than 0 if the byte is invalid
		/// </summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public int TryReadByte(int index) {
			if (!IsValid(index))
				return -1;
			return bytes[index];
		}

		/// <summary>
		/// Returns the <see cref="byte"/> at <paramref name="index"/> or a value less than 0 if the byte is invalid
		/// </summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public int TryReadByte(long index) {
			if (!IsValid(index))
				return -1;
			return bytes[index];
		}

		/// <summary>
		/// Reads the byte at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index of byte</param>
		/// <returns></returns>
		public byte this[int index] => bytes[index];

		/// <summary>
		/// Reads the byte at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index of byte</param>
		/// <returns></returns>
		public byte this[long index] => bytes[index];

		/// <summary>
		/// Returns the <see cref="sbyte"/> at <paramref name="index"/> or null if the byte is invalid
		/// </summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public sbyte? TryReadSByte(long index) {
			if (!IsValid(index))
				return null;
			return (sbyte)bytes[index];
		}

		/// <summary>
		/// Returns the <see cref="ushort"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public ushort? TryReadUInt16(long index) {
			if (!IsValid(index) && !IsValid(index + 1))
				return null;
			var d = bytes;
			if ((ulong)index + 1 >= (ulong)d.LongLength)
				return null;
			return (ushort)(d[index] | (d[index + 1] << 8));
		}

		/// <summary>
		/// Returns the <see cref="short"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public short? TryReadInt16(long index) {
			if (!IsValid(index) && !IsValid(index + 1))
				return null;
			var d = bytes;
			if ((ulong)index + 1 >= (ulong)d.LongLength)
				return null;
			return (short)(d[index] | (d[index + 1] << 8));
		}

		/// <summary>
		/// Returns the <see cref="uint"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public uint? TryReadUInt32(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3))
				return null;
			var d = bytes;
			if ((ulong)index + 3 >= (ulong)d.LongLength)
				return null;
			return (uint)(d[index] | (d[index + 1] << 8) | (d[index + 2] << 16) | (d[index + 3] << 24));
		}

		/// <summary>
		/// Returns the <see cref="int"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public int? TryReadInt32(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3))
				return null;
			var d = bytes;
			if ((ulong)index + 3 >= (ulong)d.LongLength)
				return null;
			return d[index] | (d[index + 1] << 8) | (d[index + 2] << 16) | (d[index + 3] << 24);
		}

		/// <summary>
		/// Returns the <see cref="ulong"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public ulong? TryReadUInt64(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3) && !IsValid(index + 4) && !IsValid(index + 5) && !IsValid(index + 6) && !IsValid(index + 7))
				return null;
			var d = bytes;
			if ((ulong)index + 7 >= (ulong)d.LongLength)
				return null;
			return d[index] |
					((ulong)d[index + 1] << 8) |
					((ulong)d[index + 2] << 16) |
					((ulong)d[index + 3] << 24) |
					((ulong)d[index + 4] << 32) |
					((ulong)d[index + 5] << 40) |
					((ulong)d[index + 6] << 48) |
					((ulong)d[index + 7] << 56);
		}

		/// <summary>
		/// Returns the <see cref="long"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public long? TryReadInt64(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3) && !IsValid(index + 4) && !IsValid(index + 5) && !IsValid(index + 6) && !IsValid(index + 7))
				return null;
			var d = bytes;
			if ((ulong)index + 7 >= (ulong)d.LongLength)
				return null;
			return d[index] |
					((long)d[index + 1] << 8) |
					((long)d[index + 2] << 16) |
					((long)d[index + 3] << 24) |
					((long)d[index + 4] << 32) |
					((long)d[index + 5] << 40) |
					((long)d[index + 6] << 48) |
					((long)d[index + 7] << 56);
		}

		/// <summary>
		/// Returns the <see cref="float"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public unsafe float? TryReadSingle(long index) {
			var v = TryReadInt32(index);
			if (v is null)
				return null;
			int v2 = v.Value;
			return *(float*)&v2;
		}

		/// <summary>
		/// Returns the <see cref="double"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public unsafe double? TryReadDouble(long index) {
			var v = TryReadInt64(index);
			if (v is null)
				return null;
			long v2 = v.Value;
			return *(double*)&v2;
		}

		/// <summary>
		/// Returns the <see cref="ushort"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public ushort? TryReadUInt16BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1))
				return null;
			var d = bytes;
			if ((ulong)index + 1 >= (ulong)d.LongLength)
				return null;
			return (ushort)(d[index + 1] | (d[index] << 8));
		}

		/// <summary>
		/// Returns the <see cref="short"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public short? TryReadInt16BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1))
				return null;
			var d = bytes;
			if ((ulong)index + 1 >= (ulong)d.LongLength)
				return null;
			return (short)(d[index + 1] | (d[index] << 8));
		}

		/// <summary>
		/// Returns the <see cref="uint"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public uint? TryReadUInt32BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3))
				return null;
			var d = bytes;
			if ((ulong)index + 3 >= (ulong)d.LongLength)
				return null;
			return (uint)(d[index + 3] | (d[index + 2] << 8) | (d[index + 1] << 16) | (d[index] << 24));
		}

		/// <summary>
		/// Returns the <see cref="int"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public int? TryReadInt32BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3))
				return null;
			var d = bytes;
			if ((ulong)index + 3 >= (ulong)d.LongLength)
				return null;
			return d[index + 3] | (d[index + 2] << 8) | (d[index + 1] << 16) | (d[index] << 24);
		}

		/// <summary>
		/// Returns the <see cref="ulong"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public ulong? TryReadUInt64BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3) && !IsValid(index + 4) && !IsValid(index + 5) && !IsValid(index + 6) && !IsValid(index + 7))
				return null;
			var d = bytes;
			if ((ulong)index + 7 >= (ulong)d.LongLength)
				return null;
			return d[index + 7] |
					((ulong)d[index + 6] << 8) |
					((ulong)d[index + 5] << 16) |
					((ulong)d[index + 4] << 24) |
					((ulong)d[index + 3] << 32) |
					((ulong)d[index + 2] << 40) |
					((ulong)d[index + 1] << 48) |
					((ulong)d[index] << 56);
		}

		/// <summary>
		/// Returns the <see cref="long"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public long? TryReadInt64BigEndian(long index) {
			if (!IsValid(index) && !IsValid(index + 1) && !IsValid(index + 2) && !IsValid(index + 3) && !IsValid(index + 4) && !IsValid(index + 5) && !IsValid(index + 6) && !IsValid(index + 7))
				return null;
			var d = bytes;
			if ((ulong)index + 7 >= (ulong)d.LongLength)
				return null;
			return d[index + 7] |
					((long)d[index + 6] << 8) |
					((long)d[index + 5] << 16) |
					((long)d[index + 4] << 24) |
					((long)d[index + 3] << 32) |
					((long)d[index + 2] << 40) |
					((long)d[index + 1] << 48) |
					((long)d[index] << 56);
		}

		/// <summary>
		/// Returns the <see cref="float"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public unsafe float? TryReadSingleBigEndian(long index) {
			var v = TryReadInt32BigEndian(index);
			if (v is null)
				return null;
			int v2 = v.Value;
			return *(float*)&v2;
		}

		/// <summary>
		/// Returns the <see cref="double"/> at <paramref name="index"/> or null if all bytes are invalid
		/// </summary>
		/// <param name="index">Index of value</param>
		/// <returns></returns>
		public unsafe double? TryReadDoubleBigEndian(long index) {
			var v = TryReadInt64BigEndian(index);
			if (v is null)
				return null;
			long v2 = v.Value;
			return *(double*)&v2;
		}

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="index">Index of data</param>
		/// <param name="destination">Destination array</param>
		/// <param name="destinationIndex">Index in <paramref name="destination"/></param>
		/// <param name="length">Number of bytes to copy</param>
		public void ReadBytes(long index, byte[] destination, long destinationIndex, long length) {
			if (index >= bytes.LongLength)
				throw new ArgumentOutOfRangeException(nameof(index));
			long bytesToRead = length;
			if (index + bytesToRead > bytes.LongLength)
				bytesToRead = bytes.LongLength - index;
			Array.Copy(bytes, index, destination, destinationIndex, bytesToRead);
			while (bytesToRead < length)
				destination[bytesToRead++] = 0;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Edits a <see cref="HexBuffer"/>
	/// </summary>
	public abstract class HexEdit : IDisposable {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexEdit() { }

		/// <summary>
		/// true if this edit has been canceled
		/// </summary>
		public abstract bool Canceled { get; }

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public abstract HexBuffer Buffer { get; }

		/// <summary>
		/// true if the edit has changes in non-read-only regions
		/// </summary>
		public abstract bool HasEffectiveChanges { get; }

		/// <summary>
		/// true if any changes failed to be added to this edit due to read-only regions
		/// </summary>
		public abstract bool HasFailedChanges { get; }

		/// <summary>
		/// Replaces the <see cref="byte"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, byte value);

		/// <summary>
		/// Replaces the <see cref="sbyte"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, sbyte value);

		/// <summary>
		/// Replaces the <see cref="short"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, short value);

		/// <summary>
		/// Replaces the <see cref="ushort"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, ushort value);

		/// <summary>
		/// Replaces the <see cref="int"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, int value);

		/// <summary>
		/// Replaces the <see cref="uint"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, uint value);

		/// <summary>
		/// Replaces the <see cref="long"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, long value);

		/// <summary>
		/// Replaces the <see cref="ulong"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, ulong value);

		/// <summary>
		/// Replaces the <see cref="float"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, float value);

		/// <summary>
		/// Replaces the <see cref="double"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, double value);

		/// <summary>
		/// Replaces the data at <paramref name="position"/> with <paramref name="data"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="data">New data</param>
		/// <returns></returns>
		public bool Replace(HexPosition position, byte[] data) {
			if (data is null)
				throw new ArgumentNullException(nameof(data));
			return Replace(position, data, 0, data.LongLength);
		}

		/// <summary>
		/// Replaces the data at <paramref name="position"/> with <paramref name="data"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="data">New data</param>
		/// <param name="index">Index</param>
		/// <param name="length">Length</param>
		/// <returns></returns>
		public abstract bool Replace(HexPosition position, byte[] data, long index, long length);

		/// <summary>
		/// Commits all the modifications
		/// </summary>
		public abstract void Apply();

		/// <summary>
		/// Cancels all modifications
		/// </summary>
		public abstract void Cancel();

		/// <summary>
		/// Disposes this instance. If <see cref="Apply"/> hasn't been called, the hex edit operation is canceled
		/// </summary>
		public abstract void Dispose();
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A stream used by a <see cref="HexBuffer"/>
	/// </summary>
	public abstract class HexBufferStream : IDisposable {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferStream() { }

		/// <summary>
		/// true if the content can change at any time
		/// </summary>
		public abstract bool IsVolatile { get; }

		/// <summary>
		/// true if it's a read-only stream
		/// </summary>
		public abstract bool IsReadOnly { get; }

		/// <summary>
		/// Gets the span
		/// </summary>
		public abstract HexSpan Span { get; }

		/// <summary>
		/// Gets the name. This could be the filename if the data was read from a file
		/// </summary>
		public abstract string Name { get; }

		/// <summary>
		/// Raised when a span of data got modified by other code
		/// </summary>
		public abstract event EventHandler<HexBufferStreamSpanInvalidatedEventArgs>? BufferStreamSpanInvalidated;

		/// <summary>
		/// Clears the cache if it uses a cache
		/// </summary>
		public virtual void ClearCache() { }

		/// <summary>
		/// Gets information about a position in the stream
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexSpanInfo GetSpanInfo(HexPosition position);

		/// <summary>
		/// Gets information about a position in the stream
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="validSpan">Span of all valid data</param>
		/// <returns></returns>
		protected HexSpanInfo GetSpanInfo(HexPosition position, HexSpan validSpan) {
			if (position >= HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (position >= validSpan.End)
				return new HexSpanInfo(HexSpan.FromBounds(validSpan.End, HexPosition.MaxEndPosition), HexSpanInfoFlags.None);
			else if (position < validSpan.Start)
				return new HexSpanInfo(HexSpan.FromBounds(HexPosition.Zero, validSpan.Start), HexSpanInfoFlags.None);
			else
				return new HexSpanInfo(validSpan, HexSpanInfoFlags.HasData);
		}

		/// <summary>
		/// Tries to read a <see cref="byte"/>. If there's no data, a value less than 0 is returned.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int TryReadByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="byte"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract byte ReadByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="sbyte"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract sbyte ReadSByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="short"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract short ReadInt16(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ushort"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ushort ReadUInt16(HexPosition position);

		/// <summary>
		/// Reads a <see cref="int"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int ReadInt32(HexPosition position);

		/// <summary>
		/// Reads a <see cref="uint"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract uint ReadUInt32(HexPosition position);

		/// <summary>
		/// Reads a <see cref="long"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract long ReadInt64(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ulong"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ulong ReadUInt64(HexPosition position);

		/// <summary>
		/// Reads a <see cref="float"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract float ReadSingle(HexPosition position);

		/// <summary>
		/// Reads a <see cref="double"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract double ReadDouble(HexPosition position);

		/// <summary>
		/// Reads a <see cref="short"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract short ReadInt16BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ushort"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ushort ReadUInt16BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="int"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int ReadInt32BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="uint"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract uint ReadUInt32BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="long"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract long ReadInt64BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ulong"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ulong ReadUInt64BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="float"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract float ReadSingleBigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="double"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract double ReadDoubleBigEndian(HexPosition position);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="length">Number of bytes to read</param>
		/// <returns></returns>
		public abstract byte[] ReadBytes(HexPosition position, long length);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="destination">Destination array</param>
		/// <param name="destinationIndex">Index</param>
		/// <param name="length">Length</param>
		public abstract void ReadBytes(HexPosition position, byte[] destination, long destinationIndex, long length);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="length">Length</param>
		/// <returns></returns>
		public abstract HexBytes ReadHexBytes(HexPosition position, long length);

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="source">Data</param>
		public void Write(HexPosition position, byte[] source) {
			if (source is null)
				throw new ArgumentNullException(nameof(source));
			Write(position, source, 0, source.LongLength);
		}

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="source">Data</param>
		/// <param name="sourceIndex">Index</param>
		/// <param name="length">Length</param>
		public abstract void Write(HexPosition position, byte[] source, long sourceIndex, long length);

		/// <summary>
		/// Raised after it is disposed
		/// </summary>
		public event EventHandler? Disposed;

		/// <summary>
		/// true if the instance has been disposed
		/// </summary>
		public bool IsDisposed { get; private set; }

		/// <summary>
		/// Disposes this instance
		/// </summary>
		public void Dispose() {
			if (IsDisposed)
				return;
			IsDisposed = true;
			DisposeCore();
			Disposed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Disposes this instance
		/// </summary>
		protected virtual void DisposeCore() { }
	}

	/// <summary>
	/// Invalidated span event args
	/// </summary>
	public sealed class HexBufferStreamSpanInvalidatedEventArgs : EventArgs {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public HexBufferStreamSpanInvalidatedEventArgs(HexSpan span) => Span = span;
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A buffer stream with less methods
	/// </summary>
	public abstract class HexSimpleBufferStream : IDisposable {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexSimpleBufferStream() { }

		/// <summary>
		/// true if the content can change at any time
		/// </summary>
		public abstract bool IsVolatile { get; }

		/// <summary>
		/// true if it's a read-only stream
		/// </summary>
		public abstract bool IsReadOnly { get; }

		/// <summary>
		/// Gets the span
		/// </summary>
		public abstract HexSpan Span { get; }

		/// <summary>
		/// Gets the name. This could be the filename if the data was read from a file
		/// </summary>
		public abstract string Name { get; }

		/// <summary>
		/// Gets the page size of the underlying data store or 0 if it's unknown. Eg. if it's
		/// memory in some process, <see cref="Environment.SystemPageSize"/> can be returned
		/// here. The returned value must be 0 or a power of 2.
		/// </summary>
		public virtual ulong PageSize => 0;

		/// <summary>
		/// Gets information about a position in the stream
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexSpanInfo GetSpanInfo(HexPosition position);

		/// <summary>
		/// Gets information about a position in the stream
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="validSpan">Span of all valid data</param>
		/// <returns></returns>
		protected HexSpanInfo GetSpanInfo(HexPosition position, HexSpan validSpan) {
			if (position >= HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (position >= validSpan.End)
				return new HexSpanInfo(HexSpan.FromBounds(validSpan.End, HexPosition.MaxEndPosition), HexSpanInfoFlags.None);
			else if (position < validSpan.Start)
				return new HexSpanInfo(HexSpan.FromBounds(HexPosition.Zero, validSpan.Start), HexSpanInfoFlags.None);
			else
				return new HexSpanInfo(validSpan, HexSpanInfoFlags.HasData);
		}

		/// <summary>
		/// Reads bytes. Returns number of bytes read.
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="destination">Destination array</param>
		/// <param name="destinationIndex">Index</param>
		/// <param name="length">Length</param>
		/// <returns></returns>
		public abstract HexPosition Read(HexPosition position, byte[] destination, long destinationIndex, long length);

		/// <summary>
		/// Writes bytes. Returns number of bytes written.
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="source">Data</param>
		/// <param name="sourceIndex">Index</param>
		/// <param name="length">Length</param>
		/// <returns></returns>
		public abstract HexPosition Write(HexPosition position, byte[] source, long sourceIndex, long length);

		/// <summary>
		/// Clears the cache if it uses a cache
		/// </summary>
		public virtual void ClearCache() { }

		/// <summary>
		/// Raised after it is disposed
		/// </summary>
		public event EventHandler? Disposed;

		/// <summary>
		/// true if the instance has been disposed
		/// </summary>
		public bool IsDisposed { get; private set; }

		/// <summary>
		/// Disposes this instance
		/// </summary>
		public void Dispose() {
			if (IsDisposed)
				return;
			IsDisposed = true;
			DisposeCore();
			Disposed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Disposes this instance
		/// </summary>
		protected virtual void DisposeCore() { }
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// A cached buffer stream
	/// </summary>
	public abstract class HexCachedBufferStream : HexBufferStream {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexCachedBufferStream() { }

		/// <summary>
		/// Invalidates all memory
		/// </summary>
		public void InvalidateAll() => Invalidate(Span);

		/// <summary>
		/// Invalidates a region of memory
		/// </summary>
		/// <param name="span">Span</param>
		public abstract void Invalidate(HexSpan span);
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex buffer
	/// </summary>
	public abstract class HexBuffer : VSUTIL.IPropertyOwner, IDisposable {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBuffer(HexTags tags) {
			Properties = new VSUTIL.PropertyCollection();
			Tags = tags ?? throw new ArgumentNullException(nameof(tags));
		}

		/// <summary>
		/// Gets all properties
		/// </summary>
		public VSUTIL.PropertyCollection Properties { get; }

		/// <summary>
		/// Gets the tags
		/// </summary>
		public HexTags Tags { get; }

		/// <summary>
		/// true if the underlying stream reads data from some process' memory
		/// </summary>
		public bool IsMemory => Tags.Contains(PredefinedHexBufferTags.Memory);

		/// <summary>
		/// true if the content can change at any time
		/// </summary>
		public abstract bool IsVolatile { get; }

		/// <summary>
		/// true if the buffer is read-only
		/// </summary>
		public abstract bool IsReadOnly { get; }

		/// <summary>
		/// Gets the span
		/// </summary>
		public abstract HexSpan Span { get; }

		/// <summary>
		/// Gets the name. This could be the filename if the data was read from a file
		/// </summary>
		public abstract string Name { get; }

		/// <summary>
		/// Raised when a span of data got modified by other code
		/// </summary>
		public abstract event EventHandler<HexBufferSpanInvalidatedEventArgs>? BufferSpanInvalidated;

		/// <summary>
		/// Clears any read caches and raises <see cref="BufferSpanInvalidated"/> if needed
		/// </summary>
		public abstract void Refresh();

		/// <summary>
		/// Gets the version
		/// </summary>
		public abstract HexVersion Version { get; }

		/// <summary>
		/// true if an edit is in progress
		/// </summary>
		public abstract bool EditInProgress { get; }

		/// <summary>
		/// Returns true if the current thread is allowed to modify the buffer
		/// </summary>
		/// <returns></returns>
		public abstract bool CheckEditAccess();

		/// <summary>
		/// Claims ownership of this buffer for the current thread
		/// </summary>
		public abstract void TakeThreadOwnership();

		/// <summary>
		/// Gets information about a position in the buffer. The returned info isn't
		/// normalized, there may be consecutive spans with the same flags. It's the
		/// responsibility of the caller to merge such spans.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexSpanInfo GetSpanInfo(HexPosition position);

		/// <summary>
		/// Gets the next valid span or null if there's none left. This includes the input
		/// (<paramref name="position"/>) if it happens to lie within this valid span.
		/// This method merges all consecutive valid spans.
		/// </summary>
		/// <param name="position">Start position to check</param>
		/// <param name="fullSpan">true if positions before <paramref name="position"/> should be included
		/// in the returned result. This could result in worse performance.</param>
		/// <returns></returns>
		public HexSpan? GetNextValidSpan(HexPosition position, bool fullSpan) => GetNextValidSpan(position, HexPosition.MaxEndPosition, fullSpan);

		/// <summary>
		/// Gets the next valid span or null if there's none left. This includes the input
		/// (<paramref name="position"/>) if it happens to lie within this valid span.
		/// This method merges all consecutive valid spans.
		/// </summary>
		/// <param name="position">Start position to check</param>
		/// <param name="upperBounds">End position</param>
		/// <param name="fullSpan">true if positions before <paramref name="position"/> should be included
		/// in the returned result. This could result in worse performance.</param>
		/// <returns></returns>
		public HexSpan? GetNextValidSpan(HexPosition position, HexPosition upperBounds, bool fullSpan) {
			if (position >= HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (upperBounds > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(upperBounds));
			bool checkBackwards = true;
			while (position < upperBounds) {
				var info = GetSpanInfo(position);
				if (info.HasData) {
					var start = info.Span.Start;
					var end = info.Span.End;
					// We use MaxEndPosition and not upperBounds here since we must merge
					// all consecutive spans even if some of them happen to be outside the
					// requested range.
					while (end < HexPosition.MaxEndPosition) {
						info = GetSpanInfo(end);
						if (!info.HasData)
							break;
						end = info.Span.End;
					}
					if (fullSpan && checkBackwards)
						start = GetStartOfData(start, validData: true);
					return HexSpan.FromBounds(start, end);
				}
				checkBackwards = false;
				position = info.Span.End;
			}
			return null;
		}

		/// <summary>
		/// Gets the previous valid span or null if there's none left. This includes the input
		/// (<paramref name="position"/>) if it happens to lie within this valid span.
		/// This method merges all consecutive valid spans.
		/// </summary>
		/// <param name="position">Start position to check</param>
		/// <param name="fullSpan">true if positions after <paramref name="position"/> should be included
		/// in the returned result. This could result in worse performance.</param>
		/// <returns></returns>
		public HexSpan? GetPreviousValidSpan(HexPosition position, bool fullSpan) => GetPreviousValidSpan(position, HexPosition.Zero, fullSpan);

		/// <summary>
		/// Gets the previous valid span or null if there's none left. This includes the input
		/// (<paramref name="position"/>) if it happens to lie within this valid span.
		/// This method merges all consecutive valid spans.
		/// </summary>
		/// <param name="position">Start position to check</param>
		/// <param name="lowerBounds">End position</param>
		/// <param name="fullSpan">true if positions after <paramref name="position"/> should be included
		/// in the returned result. This could result in worse performance.</param>
		/// <returns></returns>
		public HexSpan? GetPreviousValidSpan(HexPosition position, HexPosition lowerBounds, bool fullSpan) {
			if (position >= HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(position));
			if (lowerBounds > HexPosition.MaxEndPosition)
				throw new ArgumentOutOfRangeException(nameof(lowerBounds));
			bool checkForwards = true;
			while (position >= lowerBounds) {
				var info = GetSpanInfo(position);
				if (info.HasData) {
					var start = GetStartOfData(info.Span.Start, validData: true);
					var end = info.Span.End;
					if (fullSpan && checkForwards) {
						while (end < HexPosition.MaxEndPosition) {
							info = GetSpanInfo(end);
							if (!info.HasData)
								break;
							end = info.Span.End;
						}
					}
					return HexSpan.FromBounds(start, end);
				}
				checkForwards = false;
				position = GetStartOfData(info.Span.Start, validData: false);
				if (position == HexPosition.Zero)
					break;
				position = position - 1;
			}
			return null;
		}

		HexPosition GetStartOfData(HexPosition start, bool validData) {
			var pos = GetStartOfDataCore(start, validData);
			Debug.Assert(pos == HexPosition.Zero || GetSpanInfo(pos - 1).HasData != validData);
			return pos;
		}

		// If the underlying stream is a memory stream, VirtualQueryEx() gets called but it only
		// scans forward and a simple loop results in extremely poor PERF, and the code appears
		// to have hung if the input position is in a big block with lots of data or lots of no data.
		HexPosition GetStartOfDataCore(HexPosition start, bool validData) {
			var bestGuess = start;
			var pos = start;
			ulong d = 0x10000;
			while (pos > HexPosition.Zero) {
				var testPos = pos >= d ? pos - d : HexPosition.Zero;
				var info = GetSpanInfo(testPos);
				if (d < 0x8000_0000_0000_0000)
					d <<= 1;
				if (info.HasData == validData && info.Span.End >= bestGuess) {
					bestGuess = info.Span.Start;
					pos = info.Span.Start;
					continue;
				}
				if (info.HasData != validData && info.Span.End == bestGuess)
					return bestGuess;
				pos = info.Span.End;
				var lastCorrectDataPos = info.HasData == validData ? info.Span.Start : (HexPosition?)null;
				bool foundOppositeData = info.HasData != validData;
				for (;;) {
					if (pos >= bestGuess)
						return lastCorrectDataPos ?? bestGuess;
					info = GetSpanInfo(pos);
					if (info.HasData == validData) {
						if (lastCorrectDataPos is null)
							lastCorrectDataPos = info.Span.Start;
					}
					else {
						lastCorrectDataPos = null;
						foundOppositeData = true;
					}
					if (info.Span.End >= bestGuess) {
						pos = lastCorrectDataPos ?? bestGuess;
						if (foundOppositeData)
							return pos;
						bestGuess = pos;
						break;
					}
					pos = info.Span.End;
				}
			}
			return bestGuess;
		}

		/// <summary>
		/// Gets all valid spans. This could be empty if it's a 0-byte buffer stream.
		/// This method merges all consecutive valid spans.
		/// </summary>
		/// <returns></returns>
		public IEnumerable<HexSpan> GetValidSpans() => GetValidSpans(HexSpan.FullSpan, fullSpan: false);

		/// <summary>
		/// Gets all valid spans overlapping <paramref name="span"/>. This method merges all
		/// consecutive valid spans.
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="fullSpan">true if positions before <paramref name="span"/> should be included
		/// in the returned result. This could result in worse performance.</param>
		/// <returns></returns>
		public IEnumerable<HexSpan> GetValidSpans(HexSpan span, bool fullSpan) {
			var pos = span.Start;
			for (;;) {
				var info = GetNextValidSpan(pos, span.End, fullSpan);
				if (info is null)
					break;
				yield return info.Value;
				pos = info.Value.End;
				fullSpan = false;
			}
		}

		/// <summary>
		/// Creates a <see cref="HexEdit"/> object
		/// </summary>
		/// <returns></returns>
		public abstract HexEdit CreateEdit();

		/// <summary>
		/// Creates a <see cref="HexEdit"/> object
		/// </summary>
		/// <param name="reiteratedVersionNumber">Use by undo/redo to restore a previous version</param>
		/// <param name="editTag">Edit tag, can be anything</param>
		/// <returns></returns>
		public abstract HexEdit CreateEdit(int? reiteratedVersionNumber, object? editTag);

		/// <summary>
		/// Replaces the <see cref="byte"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, byte value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="sbyte"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, sbyte value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="short"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, short value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="ushort"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, ushort value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="int"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, int value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="uint"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, uint value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="long"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, long value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="ulong"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, ulong value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="float"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, float value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the <see cref="double"/> at <paramref name="position"/> with <paramref name="value"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="value">New value</param>
		public void Replace(HexPosition position, double value) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, value);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the data at <paramref name="position"/> with <paramref name="data"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="data">New data</param>
		public void Replace(HexPosition position, byte[] data) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, data);
				ed.Apply();
			}
		}

		/// <summary>
		/// Replaces the data at <paramref name="position"/> with <paramref name="data"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="data">New data</param>
		/// <param name="index">Index</param>
		/// <param name="length">Length</param>
		public void Replace(HexPosition position, byte[] data, long index, long length) {
			using (var ed = CreateEdit()) {
				ed.Replace(position, data, index, length);
				ed.Apply();
			}
		}

		/// <summary>
		/// Tries to read a <see cref="byte"/>. If there's no data, a value less than 0 is returned.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int TryReadByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="char"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public char ReadChar(HexPosition position) => (char)ReadUInt16(position);

		/// <summary>
		/// Reads a <see cref="byte"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract byte ReadByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="sbyte"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract sbyte ReadSByte(HexPosition position);

		/// <summary>
		/// Reads a <see cref="short"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract short ReadInt16(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ushort"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ushort ReadUInt16(HexPosition position);

		/// <summary>
		/// Reads a <see cref="int"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int ReadInt32(HexPosition position);

		/// <summary>
		/// Reads a <see cref="uint"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract uint ReadUInt32(HexPosition position);

		/// <summary>
		/// Reads a <see cref="long"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract long ReadInt64(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ulong"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ulong ReadUInt64(HexPosition position);

		/// <summary>
		/// Reads a <see cref="float"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract float ReadSingle(HexPosition position);

		/// <summary>
		/// Reads a <see cref="double"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract double ReadDouble(HexPosition position);

		/// <summary>
		/// Reads a <see cref="char"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public char ReadCharBigEndian(HexPosition position) => (char)ReadUInt16BigEndian(position);

		/// <summary>
		/// Reads a <see cref="short"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract short ReadInt16BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ushort"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ushort ReadUInt16BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="int"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract int ReadInt32BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="uint"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract uint ReadUInt32BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="long"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract long ReadInt64BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="ulong"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ulong ReadUInt64BigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="float"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract float ReadSingleBigEndian(HexPosition position);

		/// <summary>
		/// Reads a <see cref="double"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract double ReadDoubleBigEndian(HexPosition position);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="length">Number of bytes to read</param>
		/// <returns></returns>
		public abstract byte[] ReadBytes(HexPosition position, long length);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="length">Number of bytes to read</param>
		/// <returns></returns>
		public abstract byte[] ReadBytes(HexPosition position, ulong length);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public abstract byte[] ReadBytes(HexSpan span);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="destination">Destination array</param>
		public void ReadBytes(HexPosition position, byte[] destination) {
			if (destination is null)
				throw new ArgumentNullException(nameof(destination));
			ReadBytes(position, destination, 0, destination.LongLength);
		}

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="destination">Destination array</param>
		/// <param name="destinationIndex">Index</param>
		/// <param name="length">Length</param>
		public abstract void ReadBytes(HexPosition position, byte[] destination, long destinationIndex, long length);

		/// <summary>
		/// Reads bytes
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="length">Length</param>
		/// <returns></returns>
		public abstract HexBytes ReadHexBytes(HexPosition position, long length);

		/// <summary>
		/// Raised before the text buffer gets changed
		/// </summary>
		public abstract event EventHandler<HexContentChangingEventArgs>? Changing;

		/// <summary>
		/// Raised when the buffer has changed
		/// </summary>
		public abstract event EventHandler<HexContentChangedEventArgs>? ChangedHighPriority;

		/// <summary>
		/// Raised when the buffer has changed
		/// </summary>
		public abstract event EventHandler<HexContentChangedEventArgs>? Changed;

		/// <summary>
		/// Raised when the buffer has changed
		/// </summary>
		public abstract event EventHandler<HexContentChangedEventArgs>? ChangedLowPriority;

		/// <summary>
		/// Raised after an edit operation has completed or after it has been canceled
		/// </summary>
		public abstract event EventHandler? PostChanged;

		/// <summary>
		/// Raised after it is disposed
		/// </summary>
		public event EventHandler? Disposed;

		/// <summary>
		/// true if the instance has been disposed
		/// </summary>
		public bool IsDisposed { get; private set; }

		/// <summary>
		/// Disposes this instance
		/// </summary>
		public void Dispose() {
			if (IsDisposed)
				return;
			IsDisposed = true;
			DisposeCore();
			Disposed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Disposes this instance
		/// </summary>
		protected virtual void DisposeCore() { }
	}

	/// <summary>
	/// Invalidated span event args
	/// </summary>
	public sealed class HexBufferSpanInvalidatedEventArgs : EventArgs {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public HexBufferSpanInvalidatedEventArgs(HexSpan span) => Span = span;
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Creates <see cref="HexBuffer"/>s
	/// </summary>
	public abstract class HexBufferFactoryService {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferFactoryService() {
			EmptyTags = new HexTags(Array.Empty<string>());
			DefaultMemoryTags = new HexTags(defaultMemoryTags);
			DefaultFileTags = new HexTags(defaultFileTags);
		}

		static readonly string[] defaultMemoryTags = new string[] {
			PredefinedHexBufferTags.Memory,
		};

		static readonly string[] defaultFileTags = new string[] {
			PredefinedHexBufferTags.File,
		};

		/// <summary>
		/// Gets the empty tags collection
		/// </summary>
		public HexTags EmptyTags { get; }

		/// <summary>
		/// Default memory tags
		/// </summary>
		public HexTags DefaultMemoryTags { get; }

		/// <summary>
		/// Default file / byte array tags
		/// </summary>
		public HexTags DefaultFileTags { get; }

		/// <summary>
		/// Creates a new <see cref="HexTags"/> instance
		/// </summary>
		/// <param name="tags">Tags</param>
		/// <returns></returns>
		public HexTags CreateTags(IEnumerable<string> tags) => new HexTags(tags);

		/// <summary>
		/// Raised when a new <see cref="HexBuffer"/> has been created
		/// </summary>
		public abstract event EventHandler<HexBufferCreatedEventArgs>? HexBufferCreated;

		/// <summary>
		/// Creates a new <see cref="HexBuffer"/>
		/// </summary>
		/// <param name="filename">Filename</param>
		/// <param name="tags">Tags or null to use the default file tags</param>
		/// <returns></returns>
		public abstract HexBuffer Create(string filename, HexTags? tags = null);

		/// <summary>
		/// Creates a new <see cref="HexBuffer"/>
		/// </summary>
		/// <param name="data">Data</param>
		/// <param name="name">Name, can be anything and is usually the filename</param>
		/// <param name="tags">Tags or null to use the default file tags</param>
		/// <returns></returns>
		public abstract HexBuffer Create(byte[] data, string name, HexTags? tags = null);

		/// <summary>
		/// Creates a new <see cref="HexBuffer"/>
		/// </summary>
		/// <param name="stream">Stream to use</param>
		/// <param name="tags">Tags</param>
		/// <param name="disposeStream">true if the returned buffer owns <paramref name="stream"/> and
		/// disposes it when the buffer gets disposed</param>
		/// <returns></returns>
		public abstract HexBuffer Create(HexBufferStream stream, HexTags tags, bool disposeStream);
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Creates <see cref="HexBufferStream"/>s
	/// </summary>
	public abstract class HexBufferStreamFactoryService {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferStreamFactoryService() { }

		/// <summary>
		/// Creates a <see cref="HexBufferStream"/>
		/// </summary>
		/// <param name="filename">Filename</param>
		/// <returns></returns>
		public HexBufferStream Create(string filename) {
			if (filename is null)
				throw new ArgumentNullException(nameof(filename));
			return Create(File.ReadAllBytes(filename), filename);
		}

		/// <summary>
		/// Creates a <see cref="HexBufferStream"/>
		/// </summary>
		/// <param name="data">Data</param>
		/// <param name="name">Name, can be anything and is usually the filename</param>
		/// <returns></returns>
		public abstract HexBufferStream Create(byte[] data, string name);

		/// <summary>
		/// Creates a <see cref="HexBufferStream"/>
		/// </summary>
		/// <param name="simpleStream">Underlying stream</param>
		/// <param name="disposeStream">true if the returned stream owns <paramref name="simpleStream"/> and
		/// disposes it when the returned stream gets disposed</param>
		/// <returns></returns>
		public abstract HexCachedBufferStream CreateCached(HexSimpleBufferStream simpleStream, bool disposeStream);

		/// <summary>
		/// Creates a process stream
		/// </summary>
		/// <param name="hProcess">Process handle</param>
		/// <param name="name">Name or null to use the default name</param>
		/// <param name="isReadOnly">true if it's read only</param>
		/// <param name="isVolatile">true if the memory can be changed by other code</param>
		/// <returns></returns>
		public HexCachedBufferStream CreateCachedProcessStream(IntPtr hProcess, string? name = null, bool isReadOnly = false, bool isVolatile = true) {
			var simpleStream = CreateSimpleProcessStream(hProcess, name, isReadOnly, isVolatile);
			return CreateCached(simpleStream, disposeStream: true);
		}

		/// <summary>
		/// Creates a process stream
		/// </summary>
		/// <param name="hProcess">Process handle</param>
		/// <param name="name">Name or null to use the default name</param>
		/// <param name="isReadOnly">true if it's read only</param>
		/// <param name="isVolatile">true if the memory can be changed by other code</param>
		/// <returns></returns>
		public abstract HexSimpleBufferStream CreateSimpleProcessStream(IntPtr hProcess, string? name = null, bool isReadOnly = false, bool isVolatile = true);
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex buffer created event args
	/// </summary>
	public sealed class HexBufferCreatedEventArgs : EventArgs {
		/// <summary>
		/// Gets the buffer
		/// </summary>
		public HexBuffer Buffer { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		public HexBufferCreatedEventArgs(HexBuffer buffer) => Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Options passed to <see cref="HexBufferLineFormatterFactoryService.Create(HexBuffer, HexBufferLineFormatterOptions)"/>
	/// </summary>
	public sealed class HexBufferLineFormatterOptions : IEquatable<HexBufferLineFormatterOptions?> {
		/// <summary>
		/// Number of visible characters per line
		/// </summary>
		public int CharsPerLine { get; set; }

		/// <summary>
		/// Number of bytes per line or 0 to fit to width
		/// </summary>
		public int BytesPerLine { get; set; }

		/// <summary>
		/// Size of a group in bytes or 0 to use the default value
		/// </summary>
		public int GroupSizeInBytes { get; set; }

		/// <summary>
		/// true to show the offset
		/// </summary>
		public bool ShowOffset { get; set; }

		/// <summary>
		/// true to use lower case hex
		/// </summary>
		public bool OffsetLowerCaseHex { get; set; }

		/// <summary>
		/// Offset format
		/// </summary>
		public HexOffsetFormat OffsetFormat { get; set; }

		/// <summary>
		/// First position to show
		/// </summary>
		public HexPosition StartPosition { get; set; }

		/// <summary>
		/// End position
		/// </summary>
		public HexPosition EndPosition { get; set; }

		/// <summary>
		/// Base position. The real position is added to this value which is then
		/// shown in the offset column.
		/// </summary>
		public HexPosition BasePosition { get; set; }

		/// <summary>
		/// true if all visible positions are relative to <see cref="StartPosition"/>
		/// </summary>
		public bool UseRelativePositions { get; set; }

		/// <summary>
		/// true to show the values
		/// </summary>
		public bool ShowValues { get; set; }

		/// <summary>
		/// true to use lower case hex
		/// </summary>
		public bool ValuesLowerCaseHex { get; set; }

		/// <summary>
		/// Number of bits of the offset to show. Must be a multiple of 4. If it's 0, the default
		/// value is used.
		/// </summary>
		public int OffsetBitSize { get; set; }

		/// <summary>
		/// Values format
		/// </summary>
		public HexValuesDisplayFormat ValuesFormat { get; set; }

		/// <summary>
		/// true to show ASCII chars
		/// </summary>
		public bool ShowAscii { get; set; }

		/// <summary>
		/// Column order or null to use the default order
		/// </summary>
		public HexColumnType[]? ColumnOrder { get; set; }

		/// <summary>
		/// Minimum <see cref="OffsetBitSize"/> value
		/// </summary>
		public static readonly int MinOffsetBitSize = 0;

		/// <summary>
		/// Maximum <see cref="OffsetBitSize"/> value
		/// </summary>
		public static readonly int MaxOffsetBitSize = 64;

		/// <summary>
		/// Min bytes per line
		/// </summary>
		public static readonly int MinBytesPerLine = 0;

		/// <summary>
		/// Max bytes per line
		/// </summary>
		public static readonly int MaxBytesPerLine = 1024;

		/// <summary>
		/// First valid <see cref="HexValuesDisplayFormat"/> value
		/// </summary>
		public const HexValuesDisplayFormat HexValuesDisplayFormat_First = HexValuesDisplayFormat.HexByte;

		/// <summary>
		/// Last valid <see cref="HexValuesDisplayFormat"/> value
		/// </summary>
		public const HexValuesDisplayFormat HexValuesDisplayFormat_Last = HexValuesDisplayFormat.DoubleBigEndian;

		/// <summary>
		/// First valid <see cref="HexOffsetFormat"/> value
		/// </summary>
		public const HexOffsetFormat HexOffsetFormat_First = HexOffsetFormat.Hex;

		/// <summary>
		/// Last valid <see cref="HexOffsetFormat"/> value
		/// </summary>
		public const HexOffsetFormat HexOffsetFormat_Last = HexOffsetFormat.HexAssembly;

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="other">Other instance</param>
		/// <returns></returns>
		public bool Equals(HexBufferLineFormatterOptions? other) =>
			other is not null &&
			CharsPerLine == other.CharsPerLine &&
			BytesPerLine == other.BytesPerLine &&
			GroupSizeInBytes == other.GroupSizeInBytes &&
			ShowOffset == other.ShowOffset &&
			OffsetLowerCaseHex == other.OffsetLowerCaseHex &&
			OffsetFormat == other.OffsetFormat &&
			StartPosition == other.StartPosition &&
			EndPosition == other.EndPosition &&
			BasePosition == other.BasePosition &&
			UseRelativePositions == other.UseRelativePositions &&
			ShowValues == other.ShowValues &&
			ValuesLowerCaseHex == other.ValuesLowerCaseHex &&
			OffsetBitSize == other.OffsetBitSize &&
			ValuesFormat == other.ValuesFormat &&
			ShowAscii == other.ShowAscii &&
			HexColumnTypeArraysEquals(ColumnOrder, other.ColumnOrder);

		static bool HexColumnTypeArraysEquals(HexColumnType[]? a, HexColumnType[]? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (a.Length != b.Length)
				return false;
			for (int i = 0; i < a.Length; i++) {
				if (a[i] != b[i])
					return false;
			}
			return true;
		}

		/// <summary>
		/// Equals()
		/// </summary>
		/// <param name="obj">Other object</param>
		/// <returns></returns>
		public override bool Equals(object? obj) => obj is HexBufferLineFormatterOptions && Equals((HexBufferLineFormatterOptions)obj);

		/// <summary>
		/// GetHashCode()
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode() =>
			CharsPerLine.GetHashCode() ^
			BytesPerLine.GetHashCode() ^
			GroupSizeInBytes.GetHashCode() ^
			ShowOffset.GetHashCode() ^
			OffsetLowerCaseHex.GetHashCode() ^
			(int)OffsetFormat ^
			StartPosition.GetHashCode() ^
			EndPosition.GetHashCode() ^
			BasePosition.GetHashCode() ^
			UseRelativePositions.GetHashCode() ^
			ShowValues.GetHashCode() ^
			ValuesLowerCaseHex.GetHashCode() ^
			OffsetBitSize.GetHashCode() ^
			(int)ValuesFormat ^
			ShowAscii.GetHashCode() ^
			GetHexColumnTypeArrayHashCode(ColumnOrder);

		int GetHexColumnTypeArrayHashCode(HexColumnType[]? a) {
			if (a is null)
				return 0;
			int hc = 0;
			foreach (var t in a)
				hc ^= (int)t;
			return hc;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Group information
	/// </summary>
	public readonly struct HexGroupInformation {
		/// <summary>
		/// Group index
		/// </summary>
		public int GroupIndex { get; }

		/// <summary>
		/// Gets the full span including a possible separator at the end of the span
		/// </summary>
		public VST.Span FullSpan { get; }

		/// <summary>
		/// Gets the span without the separator at the end of the span
		/// </summary>
		public VST.Span Span { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="groupIndex">Group index</param>
		/// <param name="fullSpan">Full span including a possible separator at the end of the span</param>
		/// <param name="span">Span without the separator at the end of the span</param>
		public HexGroupInformation(int groupIndex, VST.Span fullSpan, VST.Span span) {
			if (groupIndex < 0 || groupIndex > 1)
				throw new ArgumentOutOfRangeException(nameof(groupIndex));
			if (!fullSpan.Contains(span))
				throw new ArgumentOutOfRangeException(nameof(span));
			GroupIndex = groupIndex;
			FullSpan = fullSpan;
			Span = span;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Line position info
	/// </summary>
	public readonly struct HexLinePositionInfo {
		/// <summary>
		/// Gets the type
		/// </summary>
		public HexLinePositionInfoType Type { get; }

		/// <summary>
		/// true if it's a position within the offset column
		/// </summary>
		public bool IsOffset => Type == HexLinePositionInfoType.Offset;

		/// <summary>
		/// true if it's a position within a value cell
		/// </summary>
		public bool IsValueCell => Type == HexLinePositionInfoType.ValueCell;

		/// <summary>
		/// true if it's a position within an ASCII cell
		/// </summary>
		public bool IsAsciiCell => Type == HexLinePositionInfoType.AsciiCell;

		/// <summary>
		/// true if it's a value cell separator position
		/// </summary>
		public bool IsValueCellSeparator => Type == HexLinePositionInfoType.ValueCellSeparator;

		/// <summary>
		/// true if it's a position between two columns
		/// </summary>
		public bool IsColumnSeparator => Type == HexLinePositionInfoType.ColumnSeparator;

		/// <summary>
		/// true if it's a position greater than or equal to the line length
		/// </summary>
		public bool IsVirtualSpace => Type == HexLinePositionInfoType.VirtualSpace;

		/// <summary>
		/// Gets the line position
		/// </summary>
		public int Position { get; }

		/// <summary>
		/// Gets the position within the cell, offset column
		/// </summary>
		public int CellPosition { get; }

		/// <summary>
		/// Gets the cell if any
		/// </summary>
		public HexCell? Cell { get; }

		HexLinePositionInfo(HexLinePositionInfoType type, int position, int cellPosition) {
			Type = type;
			Position = position;
			CellPosition = cellPosition;
			Cell = null;
		}

		HexLinePositionInfo(HexLinePositionInfoType type, int position, HexCell cell) {
			Type = type;
			Position = position;
			CellPosition = position - cell.CellSpan.Start;
			if (CellPosition < 0)
				throw new ArgumentOutOfRangeException(nameof(position));
			Cell = cell;
		}

		/// <summary>
		/// Creates a position within the offset column
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="offsetIndex">Offset character index</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateOffset(int linePosition, int offsetIndex) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			if (offsetIndex < 0)
				throw new ArgumentOutOfRangeException(nameof(offsetIndex));
			if (linePosition < offsetIndex)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			return new HexLinePositionInfo(HexLinePositionInfoType.Offset, linePosition, offsetIndex);
		}

		/// <summary>
		/// Creates a position within a value cell
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="cell">Cell</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateValue(int linePosition, HexCell cell) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			if (cell is null)
				throw new ArgumentNullException(nameof(cell));
			return new HexLinePositionInfo(HexLinePositionInfoType.ValueCell, linePosition, cell);
		}

		/// <summary>
		/// Creates a value cell separator position
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="cell">Cell</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateValueCellSeparator(int linePosition, HexCell cell) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			if (cell is null)
				throw new ArgumentNullException(nameof(cell));
			return new HexLinePositionInfo(HexLinePositionInfoType.ValueCellSeparator, linePosition, cell);
		}

		/// <summary>
		/// Creates a position within an ASCII cell
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="cell">Cell</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateAscii(int linePosition, HexCell cell) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			if (cell is null)
				throw new ArgumentNullException(nameof(cell));
			return new HexLinePositionInfo(HexLinePositionInfoType.AsciiCell, linePosition, cell);
		}

		/// <summary>
		/// Creates a column separator position
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateColumnSeparator(int linePosition) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			return new HexLinePositionInfo(HexLinePositionInfoType.ColumnSeparator, linePosition, 0);
		}

		/// <summary>
		/// Creates a virtual space position
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="lineLength">Length of line</param>
		/// <returns></returns>
		public static HexLinePositionInfo CreateVirtualSpace(int linePosition, int lineLength) {
			if (linePosition < 0)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			if (lineLength < 0)
				throw new ArgumentOutOfRangeException(nameof(lineLength));
			if (linePosition < lineLength)
				throw new ArgumentOutOfRangeException(nameof(linePosition));
			return new HexLinePositionInfo(HexLinePositionInfoType.VirtualSpace, linePosition, linePosition - lineLength);
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// <see cref="HexLinePositionInfo"/> type
	/// </summary>
	public enum HexLinePositionInfoType {
		/// <summary>
		/// Offset column
		/// </summary>
		Offset,

		/// <summary>
		/// Value cell
		/// </summary>
		ValueCell,

		/// <summary>
		/// Value cell separator
		/// </summary>
		ValueCellSeparator,

		/// <summary>
		/// ASCII cell
		/// </summary>
		AsciiCell,

		/// <summary>
		/// Column separator
		/// </summary>
		ColumnSeparator,

		/// <summary>
		/// Virtual space (a position greater than or equal to the line length)
		/// </summary>
		VirtualSpace,
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Hex line span
	/// </summary>
	public readonly struct HexLineSpan {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => BufferSpan.IsDefault;

		/// <summary>
		/// Buffer span
		/// </summary>
		public HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Selection flags or null
		/// </summary>
		public HexSpanSelectionFlags? SelectionFlags { get; }

		/// <summary>
		/// Line span or null
		/// </summary>
		public VST.Span? TextSpan { get; }

		/// <summary>
		/// true if it's a text span
		/// </summary>
		public bool IsTextSpan => TextSpan is not null;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bufferSpan">Buffer span</param>
		/// <param name="flags">Flags</param>
		public HexLineSpan(HexBufferSpan bufferSpan, HexSpanSelectionFlags flags) {
			if (bufferSpan.IsDefault)
				throw new ArgumentException();
			BufferSpan = bufferSpan;
			SelectionFlags = flags;
			TextSpan = null;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="line">Line</param>
		/// <param name="textSpan">Text span</param>
		public HexLineSpan(HexBufferLine line, VST.Span textSpan) {
			if (line is null)
				throw new ArgumentNullException(nameof(line));
			BufferSpan = line.BufferSpan;
			SelectionFlags = null;
			TextSpan = textSpan;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Position and data
	/// </summary>
	public readonly struct PositionAndData {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => Data is null;

		/// <summary>
		/// Gets the position
		/// </summary>
		public HexBufferPoint Position { get; }

		/// <summary>
		/// Gets the data
		/// </summary>
		public byte[] Data { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="data">Data</param>
		public PositionAndData(HexBufferPoint position, byte[] data) {
			if (position.IsDefault)
				throw new ArgumentException();
			Position = position;
			Data = data ?? throw new ArgumentNullException(nameof(data));
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Text span and hex span
	/// </summary>
	public readonly struct TextAndHexSpan {
		/// <summary>
		/// Gets the text span
		/// </summary>
		public VST.Span TextSpan { get; }

		/// <summary>
		/// Gets the buffer span
		/// </summary>
		public HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="textSpan">Text span</param>
		/// <param name="bufferSpan">Buffer span</param>
		public TextAndHexSpan(VST.Span textSpan, HexBufferSpan bufferSpan) {
			TextSpan = textSpan;
			BufferSpan = bufferSpan;
		}
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Line information
	/// </summary>
	public abstract class HexBufferLine {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferLine() { }

		/// <summary>
		/// Gets the <see cref="HexBufferLineFormatter"/> instance that created this line
		/// </summary>
		public abstract HexBufferLineFormatter LineProvider { get; }

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public HexBuffer Buffer => LineProvider.Buffer;

		/// <summary>
		/// Gets the line number
		/// </summary>
		public abstract HexPosition LineNumber { get; }

		/// <summary>
		/// Gets the column order
		/// </summary>
		public abstract ReadOnlyCollection<HexColumnType> ColumnOrder { get; }

		/// <summary>
		/// Buffer span
		/// </summary>
		public abstract HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Gets the start position
		/// </summary>
		public HexBufferPoint BufferStart => BufferSpan.Start;

		/// <summary>
		/// Gets the end position
		/// </summary>
		public HexBufferPoint BufferEnd => BufferSpan.End;

		/// <summary>
		/// All raw bytes
		/// </summary>
		public abstract HexBytes HexBytes { get; }

		/// <summary>
		/// Text shown in the UI. The positions of the offset column, values column
		/// and ASCII column are not fixed, use one of the GetXXX methods to get
		/// the spans.
		/// </summary>
		public abstract string Text { get; }

		/// <summary>
		/// Gets a span covering <see cref="Text"/>
		/// </summary>
		public VST.Span TextSpan => new VST.Span(0, Text.Length);

		/// <summary>
		/// true if the offset column is present
		/// </summary>
		public abstract bool IsOffsetColumnPresent { get; }

		/// <summary>
		/// true if the values column is present
		/// </summary>
		public abstract bool IsValuesColumnPresent { get; }

		/// <summary>
		/// true if the ASCII column is present
		/// </summary>
		public abstract bool IsAsciiColumnPresent { get; }

		/// <summary>
		/// Returns true if a column is present
		/// </summary>
		/// <param name="column">Column</param>
		/// <returns></returns>
		public bool IsColumnPresent(HexColumnType column) {
			switch (column) {
			case HexColumnType.Offset:	return IsOffsetColumnPresent;
			case HexColumnType.Values:	return IsValuesColumnPresent;
			case HexColumnType.Ascii:	return IsAsciiColumnPresent;
			default: throw new ArgumentOutOfRangeException(nameof(column));
			}
		}

		/// <summary>
		/// Gets the value of the offset shown in <see cref="Text"/>. The real offset
		/// is stored in <see cref="BufferSpan"/>
		/// </summary>
		public abstract HexPosition LogicalOffset { get; }

		/// <summary>
		/// Gets the span of a column
		/// </summary>
		/// <param name="column">Colum</param>
		/// <param name="onlyVisibleCells">true to only include visible values, false to include the full column</param>
		/// <returns></returns>
		public VST.Span GetSpan(HexColumnType column, bool onlyVisibleCells) {
			switch (column) {
			case HexColumnType.Offset:	return GetOffsetSpan();
			case HexColumnType.Values:	return GetValuesSpan(onlyVisibleCells);
			case HexColumnType.Ascii:	return GetAsciiSpan(onlyVisibleCells);
			default: throw new ArgumentOutOfRangeException(nameof(column));
			}
		}

		/// <summary>
		/// Gets the span of the offset in <see cref="Text"/>. This can be an empty span if
		/// the offset column isn't shown.
		/// </summary>
		/// <returns></returns>
		public abstract VST.Span GetOffsetSpan();

		/// <summary>
		/// Gets the span of the values column
		/// </summary>
		/// <param name="onlyVisibleCells">true to only include visible values, false to include the full column</param>
		/// <returns></returns>
		public abstract VST.Span GetValuesSpan(bool onlyVisibleCells);

		/// <summary>
		/// Gets values spans
		/// </summary>
		/// <param name="span">Span and selection flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetValuesSpans(HexBufferSpanSelection span) =>
			GetValuesSpans(span.BufferSpan, span.SelectionFlags);

		/// <summary>
		/// Gets values spans
		/// </summary>
		/// <param name="span">Buffer span</param>
		/// <param name="flags">Flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetValuesSpans(HexBufferSpan span, HexSpanSelectionFlags flags) =>
			GetTextAndHexSpans(IsValuesColumnPresent, ValueCells, span, flags, GetValuesSpan(onlyVisibleCells: true), GetValuesSpan(onlyVisibleCells: false));

		/// <summary>
		/// Gets the span of the ASCII column. This can be an empty span
		/// if the ASCII column isn't shown.
		/// </summary>
		/// <param name="onlyVisibleCells">true to only include visible characters, false to include the full column</param>
		/// <returns></returns>
		public abstract VST.Span GetAsciiSpan(bool onlyVisibleCells);

		/// <summary>
		/// Gets ASCII spans
		/// </summary>
		/// <param name="span">Span and selection flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetAsciiSpans(HexBufferSpanSelection span) =>
			GetAsciiSpans(span.BufferSpan, span.SelectionFlags);

		/// <summary>
		/// Gets ASCII spans
		/// </summary>
		/// <param name="span">Buffer span</param>
		/// <param name="flags">Flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetAsciiSpans(HexBufferSpan span, HexSpanSelectionFlags flags) =>
			GetTextAndHexSpans(IsAsciiColumnPresent, AsciiCells, span, flags, GetAsciiSpan(onlyVisibleCells: true), GetAsciiSpan(onlyVisibleCells: false));

		/// <summary>
		/// Gets column spans in column order
		/// </summary>
		/// <param name="span">Span and selection flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetSpans(HexBufferSpanSelection span) =>
			GetSpans(span.BufferSpan, span.SelectionFlags);

		/// <summary>
		/// Gets column spans in column order
		/// </summary>
		/// <param name="span">Buffer span</param>
		/// <param name="flags">Flags</param>
		/// <returns></returns>
		public IEnumerable<TextAndHexSpan> GetSpans(HexBufferSpan span, HexSpanSelectionFlags flags) {
			if (span.IsDefault)
				throw new ArgumentException();
			if (span.Buffer != Buffer)
				throw new ArgumentException();

			var overlapSpan = BufferSpan.Overlap(span);
			if (overlapSpan is null)
				yield break;

			foreach (var column in ColumnOrder) {
				switch (column) {
				case HexColumnType.Offset:
					if ((flags & HexSpanSelectionFlags.Offset) != 0 && IsOffsetColumnPresent) {
						if (BufferSpan.Contains(overlapSpan.Value))
							yield return new TextAndHexSpan(GetOffsetSpan(), BufferSpan);
					}
					break;

				case HexColumnType.Values:
					if ((flags & HexSpanSelectionFlags.Values) != 0) {
						foreach (var info in GetValuesSpans(overlapSpan.Value, flags))
							yield return info;
					}
					break;

				case HexColumnType.Ascii:
					if ((flags & HexSpanSelectionFlags.Ascii) != 0) {
						foreach (var info in GetAsciiSpans(overlapSpan.Value, flags))
							yield return info;
					}
					break;

				default:
					throw new InvalidOperationException();
				}
			}
		}

		/// <summary>
		/// Gets the value cell collection
		/// </summary>
		public abstract HexCellCollection ValueCells { get; }

		/// <summary>
		/// Gets the ASCII cell collection
		/// </summary>
		public abstract HexCellCollection AsciiCells { get; }

		TextAndHexSpan Create(HexCellCollection collection, HexCell first, HexCell last, HexBufferSpan bufferSpan) {
			var firstCellSpan = first.FullSpan;
			var lastCellSpan = last.FullSpan;
			var startPos = HexPosition.MaxEndPosition;
			var endPos = HexPosition.Zero;
			for (int i = first.Index; i <= last.Index; i++) {
				var cell = collection[i];
				if (!cell.HasData)
					continue;
				startPos = HexPosition.Min(startPos, cell.BufferStart);
				endPos = HexPosition.Max(endPos, cell.BufferEnd);
			}
			var resultBufferSpan = startPos <= endPos ?
				new HexBufferSpan(new HexBufferPoint(Buffer, startPos), new HexBufferPoint(Buffer, endPos)) :
				bufferSpan;
			return new TextAndHexSpan(VST.Span.FromBounds(firstCellSpan.Start, lastCellSpan.End), resultBufferSpan);
		}

		IEnumerable<TextAndHexSpan> GetTextAndHexSpans(bool isColumnPresent, HexCellCollection collection, HexBufferSpan span, HexSpanSelectionFlags flags, VST.Span visibleSpan, VST.Span fullSpan) {
			if (span.IsDefault)
				throw new ArgumentException();
			if (span.Buffer != Buffer)
				throw new ArgumentException();

			if (!isColumnPresent)
				yield break;

			var overlapSpan = BufferSpan.Overlap(span);
			if (overlapSpan is null)
				yield break;

			if ((flags & (HexSpanSelectionFlags.Group0 | HexSpanSelectionFlags.Group1)) != 0) {
				bool group0 = (flags & HexSpanSelectionFlags.Group0) != 0;
				bool group1 = (flags & HexSpanSelectionFlags.Group1) != 0;

				IEnumerable<HexCell> cells;
				if ((flags & HexSpanSelectionFlags.AllCells) != 0) {
					cells = collection.GetCells();
					overlapSpan = BufferSpan;
				}
				else if ((flags & HexSpanSelectionFlags.AllVisibleCells) != 0) {
					cells = collection.GetVisibleCells();
					overlapSpan = BufferSpan;
				}
				else
					cells = collection.GetCells(overlapSpan.Value);
				HexCell? firstCell = null;
				HexCell? lastCell = null;
				foreach (var cell in cells) {
					if (!((cell.GroupIndex == 0 && group0) || (cell.GroupIndex == 1 && group1)))
						continue;
					if (firstCell is null) {
						firstCell = cell;
						lastCell = cell;
					}
					else if (lastCell!.Index + 1 == cell.Index && lastCell.GroupIndex == cell.GroupIndex)
						lastCell = cell;
					else {
						yield return Create(collection, firstCell, lastCell, overlapSpan.Value);
						firstCell = lastCell = cell;
					}
				}
				if (firstCell is not null)
					yield return Create(collection, firstCell, lastCell!, overlapSpan.Value);
				yield break;
			}
			if ((flags & HexSpanSelectionFlags.AllVisibleCells) != 0) {
				yield return new TextAndHexSpan(visibleSpan, BufferSpan);
				yield break;
			}
			if ((flags & HexSpanSelectionFlags.AllCells) != 0) {
				yield return new TextAndHexSpan(fullSpan, BufferSpan);
				yield break;
			}

			if ((flags & HexSpanSelectionFlags.OneValue) != 0) {
				foreach (var cell in collection.GetCells(overlapSpan.Value)) {
					if (!cell.HasData)
						continue;
					var cellSpan = cell.GetSpan(flags);
					yield return new TextAndHexSpan(cellSpan, new HexBufferSpan(Buffer, cell.BufferSpan));
				}
			}
			else {
				int textStart = int.MaxValue;
				int textEnd = int.MinValue;
				var posStart = HexPosition.MaxValue;
				var posEnd = HexPosition.MinValue;
				foreach (var cell in collection.GetCells(overlapSpan.Value)) {
					if (!cell.HasData)
						continue;
					var cellSpan = cell.GetSpan(flags);
					textStart = Math.Min(textStart, cellSpan.Start);
					textEnd = Math.Max(textEnd, cellSpan.End);

					posStart = HexPosition.Min(posStart, cell.BufferStart);
					posEnd = HexPosition.Max(posEnd, cell.BufferEnd);
				}

				if (textStart > textEnd || posStart > posEnd)
					yield break;
				yield return new TextAndHexSpan(VST.Span.FromBounds(textStart, textEnd), new HexBufferSpan(Buffer, HexSpan.FromBounds(posStart, posEnd)));
			}
		}

		/// <summary>
		/// Gets a text line position or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public int? GetLinePosition(HexCellPosition position) {
			if (position.IsDefault)
				throw new ArgumentException();

			HexCellCollection collection;
			switch (position.Column) {
			case HexColumnType.Values:		collection = ValueCells; break;
			case HexColumnType.Ascii:		collection = AsciiCells; break;
			case HexColumnType.Offset:
			default:
				throw new ArgumentOutOfRangeException(nameof(position));
			}

			var cell = collection.GetCell(position.BufferPosition);
			if (cell is null)
				return null;
			if (position.CellPosition >= cell.CellSpan.Length)
				return null;
			return cell.CellSpan.Start + position.CellPosition;
		}

		/// <summary>
		/// Creates a <see cref="HexLinePositionInfo"/>
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <returns></returns>
		public HexLinePositionInfo GetLinePositionInfo(int linePosition) {
			if (linePosition >= Text.Length)
				return HexLinePositionInfo.CreateVirtualSpace(linePosition, Text.Length);

			if (IsOffsetColumnPresent) {
				var span = GetOffsetSpan();
				if (span.Contains(linePosition))
					return HexLinePositionInfo.CreateOffset(linePosition, linePosition - span.Start);
			}

			if (IsValuesColumnPresent) {
				var valuesSpan = GetValuesSpan(onlyVisibleCells: false);
				if (valuesSpan.Contains(linePosition)) {
					int cellIndex = (linePosition - valuesSpan.Start) / LineProvider.GetCharsPerCellIncludingSeparator(HexColumnType.Values);
					var cell = ValueCells[cellIndex];
					if (cell.SeparatorSpan.Contains(linePosition))
						return HexLinePositionInfo.CreateValueCellSeparator(linePosition, cell);
					return HexLinePositionInfo.CreateValue(linePosition, cell);
				}
			}

			if (IsAsciiColumnPresent) {
				var asciiSpan = GetAsciiSpan(onlyVisibleCells: false);
				if (asciiSpan.Contains(linePosition)) {
					int cellIndex = linePosition - asciiSpan.Start;
					var cell = AsciiCells[cellIndex];
					return HexLinePositionInfo.CreateAscii(linePosition, cell);
				}
			}

			foreach (var column in ColumnOrder) {
				var span = GetSpan(column, onlyVisibleCells: false);
				if (span.End == linePosition)
					return HexLinePositionInfo.CreateColumnSeparator(linePosition);
			}

			throw new InvalidOperationException();
		}

		/// <summary>
		/// Gets the closest cell position
		/// </summary>
		/// <param name="linePosition">Line position</param>
		/// <param name="onlyVisibleCells">true to only return cells with data</param>
		/// <returns></returns>
		public HexCellPosition? GetClosestCellPosition(int linePosition, bool onlyVisibleCells) {
			var posInfo = GetLinePositionInfo(linePosition);
			return GetClosestCellPosition(posInfo, onlyVisibleCells);
		}

		/// <summary>
		/// Gets the closest cell position
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="onlyVisibleCells">true to only return cells with data</param>
		/// <returns></returns>
		public HexCellPosition? GetClosestCellPosition(HexLinePositionInfo position, bool onlyVisibleCells) {
			switch (position.Type) {
			case HexLinePositionInfoType.ValueCell:
			case HexLinePositionInfoType.AsciiCell:
				break;

			case HexLinePositionInfoType.ValueCellSeparator: {
				HexCell separatedCell = position.Cell ?? throw new InvalidOperationException();
				Debug.Assert(separatedCell.CellSpan.End == position.Position);
				position = HexLinePositionInfo.CreateValue(separatedCell.CellSpan.End - 1, separatedCell);
				break;
			}

			case HexLinePositionInfoType.Offset:
			case HexLinePositionInfoType.ColumnSeparator:
			case HexLinePositionInfoType.VirtualSpace:
				var closestPos = GetClosestCellPosition(position.Position);
				if (closestPos is null)
					return null;
				Debug.Assert(closestPos.Value.IsAsciiCell || closestPos.Value.IsValueCell);
				position = closestPos.Value;
				break;

			default:
				throw new InvalidOperationException();
			}

			HexCell cell = position.Cell ?? throw new InvalidOperationException();
			int cellPosition = position.CellPosition;
			switch (position.Type) {
			case HexLinePositionInfoType.AsciiCell:
				if (!IsAsciiColumnPresent)
					return null;
				if (onlyVisibleCells && !cell.HasData) {
					var visible = GetVisible(AsciiCells, cell);
					if (visible is null)
						return null;
					cell = visible.Value.cell;
					cellPosition = visible.Value.cellPosition;
				}
				return new HexCellPosition(HexColumnType.Ascii, cell.BufferStart, cellPosition);

			case HexLinePositionInfoType.ValueCell:
				if (!IsValuesColumnPresent)
					return null;
				if (onlyVisibleCells && !cell.HasData) {
					var visible = GetVisible(ValueCells, cell);
					if (visible is null)
						return null;
					cell = visible.Value.cell;
					cellPosition = visible.Value.cellPosition;
				}
				return new HexCellPosition(HexColumnType.Values, LineProvider.GetValueBufferSpan(cell, cellPosition).Start, cellPosition);

			case HexLinePositionInfoType.Offset:
			case HexLinePositionInfoType.ValueCellSeparator:
			case HexLinePositionInfoType.ColumnSeparator:
			case HexLinePositionInfoType.VirtualSpace:
			default:
				throw new InvalidOperationException();
			}
		}

		static (HexCell cell, int cellPosition)? GetVisible(HexCellCollection collection, HexCell cell) {
			if (cell.HasData)
				throw new ArgumentException();
			for (int i = cell.Index + 1; i < collection.Count; i++) {
				var c = collection[i];
				if (!c.HasData)
					continue;
				return (c, 0);
			}
			for (int i = cell.Index - 1; i >= 0; i--) {
				var c = collection[i];
				if (!c.HasData)
					continue;
				return (c, c.CellSpan.Length - 1);
			}
			return null;
		}

		HexLinePositionInfo? GetClosestCellPosition(int linePosition) {
			(HexColumnType columnType, HexCell cell)? closest = null;
			int cellPosition = -1;
			foreach (var info in GetCells()) {
				var cell = info.cell;
				if (closest is null || Compare(linePosition, cell, closest.Value.cell) < 0) {
					closest = info;
					cellPosition = linePosition - info.cell.CellSpan.Start;
					if (cellPosition < 0)
						cellPosition = 0;
					else if (cellPosition >= info.cell.CellSpan.Length)
						cellPosition = info.cell.CellSpan.Length - 1;
				}
			}
			if (closest is null)
				return null;
			if (cellPosition < 0 || cellPosition >= closest.Value.cell.CellSpan.Length)
				throw new InvalidOperationException();
			int pos = closest.Value.cell.CellSpan.Start + cellPosition;
			if (closest.Value.columnType == HexColumnType.Values)
				return HexLinePositionInfo.CreateValue(pos, closest.Value.cell);
			if (closest.Value.columnType == HexColumnType.Ascii)
				return HexLinePositionInfo.CreateAscii(pos, closest.Value.cell);
			throw new InvalidOperationException();
		}

		static int Compare(int linePosition, HexCell a, HexCell b) {
			int da = GetLength(linePosition, a);
			int db = GetLength(linePosition, b);
			return da - db;
		}

		static int GetLength(int linePosition, HexCell a) {
			int sl = Math.Abs(linePosition - a.FullSpan.Start);
			int el = Math.Abs(linePosition - (a.FullSpan.End - 1));
			return Math.Min(sl, el);
		}

		IEnumerable<(HexColumnType columnType, HexCell cell)> GetCells() {
			foreach (var column in ColumnOrder) {
				switch (column) {
				case HexColumnType.Offset:
					break;

				case HexColumnType.Values:
					if (IsValuesColumnPresent) {
						foreach (var cell in ValueCells.GetCells())
							yield return (HexColumnType.Values, cell);
					}
					break;

				case HexColumnType.Ascii:
					if (IsAsciiColumnPresent) {
						foreach (var cell in AsciiCells.GetCells())
							yield return (HexColumnType.Ascii, cell);
					}
					break;

				default:
					throw new InvalidOperationException();
				}
			}
		}

		/// <summary>
		/// Gets the text. All cells outside the input range are cleared.
		/// </summary>
		/// <param name="visibleBytes">Visible bytes</param>
		/// <returns></returns>
		public string GetText(HexBufferSpan visibleBytes) {
			if (visibleBytes.Contains(BufferSpan))
				return Text;

			var chars = Text.ToCharArray();

			ClearCells(chars, IsValuesColumnPresent, ValueCells, visibleBytes);
			ClearCells(chars, IsAsciiColumnPresent, AsciiCells, visibleBytes);

			return new string(chars);
		}

		void ClearCells(char[] chars, bool isColumnPresent, HexCellCollection cells, HexBufferSpan visibleBytes) {
			if (!isColumnPresent)
				return;
			foreach (var cell in cells.GetVisibleCells()) {
				// Don't clear it if the cell is in the visible bytes span, this includes the case
				// where only some of its bytes are visible.
				if (visibleBytes.Contains(cell.BufferSpan))
					continue;

				for (int i = cell.TextSpan.Start; i < cell.TextSpan.End; i++)
					chars[i] = ' ';
			}
		}

		/// <summary>
		/// Returns <see cref="Text"/>
		/// </summary>
		/// <returns></returns>
		public override string ToString() => Text;
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Creates <see cref="HexBufferLine"/>s
	/// </summary>
	public abstract class HexBufferLineFormatter {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferLineFormatter() { }

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public abstract HexBuffer Buffer { get; }

		/// <summary>
		/// Gets the buffer span
		/// </summary>
		public abstract HexBufferSpan BufferSpan { get; }

		/// <summary>
		/// Gets the start position
		/// </summary>
		public HexBufferPoint BufferStart => BufferSpan.Start;

		/// <summary>
		/// Gets the end position
		/// </summary>
		public HexBufferPoint BufferEnd => BufferSpan.End;

		/// <summary>
		/// Number of lines. There's always at least one line.
		/// </summary>
		public abstract HexPosition LineCount { get; }

		/// <summary>
		/// Gets the span of the offset column. This is empty if the column isn't present.
		/// </summary>
		public abstract VST.Span OffsetSpan { get; }

		/// <summary>
		/// Gets the span of the values column. This is empty if the column isn't present.
		/// </summary>
		public abstract VST.Span ValuesSpan { get; }

		/// <summary>
		/// Gets the span of the ASCII column. This is empty if the column isn't present.
		/// </summary>
		public abstract VST.Span AsciiSpan { get; }

		/// <summary>
		/// Gets the span of a column. This is empty if the column isn't present.
		/// </summary>
		/// <param name="column">Column</param>
		/// <returns></returns>
		public VST.Span GetColumnSpan(HexColumnType column) {
			switch (column) {
			case HexColumnType.Offset:	return OffsetSpan;
			case HexColumnType.Values:	return ValuesSpan;
			case HexColumnType.Ascii:	return AsciiSpan;
			default: throw new ArgumentOutOfRangeException(nameof(column));
			}
		}

		/// <summary>
		/// Values group collection. It's empty if the values column isn't present.
		/// </summary>
		public abstract ReadOnlyCollection<HexGroupInformation> ValuesGroup { get; }

		/// <summary>
		/// ASCII group collection. It's empty if the ASCII column isn't present.
		/// </summary>
		public abstract ReadOnlyCollection<HexGroupInformation> AsciiGroup { get; }

		/// <summary>
		/// Number of characters per line
		/// </summary>
		public abstract int CharsPerLine { get; }

		/// <summary>
		/// Number of bytes per line or 0 to fit to width
		/// </summary>
		public abstract int BytesPerLine { get; }

		/// <summary>
		/// Number of bytes per group
		/// </summary>
		public abstract int GroupSizeInBytes { get; }

		/// <summary>
		/// true to show the offset
		/// </summary>
		public abstract bool ShowOffset { get; }

		/// <summary>
		/// true to use lower case hex
		/// </summary>
		public abstract bool OffsetLowerCaseHex { get; }

		/// <summary>
		/// Offset format
		/// </summary>
		public abstract HexOffsetFormat OffsetFormat { get; }

		/// <summary>
		/// First position to show
		/// </summary>
		public abstract HexPosition StartPosition { get; }

		/// <summary>
		/// End position
		/// </summary>
		public abstract HexPosition EndPosition { get; }

		/// <summary>
		/// Base position
		/// </summary>
		public abstract HexPosition BasePosition { get; }

		/// <summary>
		/// true if all visible positions are relative to <see cref="StartPosition"/>
		/// </summary>
		public abstract bool UseRelativePositions { get; }

		/// <summary>
		/// true to show the values
		/// </summary>
		public abstract bool ShowValues { get; }

		/// <summary>
		/// true to use lower case hex
		/// </summary>
		public abstract bool ValuesLowerCaseHex { get; }

		/// <summary>
		/// Number of bits of the offset to show
		/// </summary>
		public abstract int OffsetBitSize { get; }

		/// <summary>
		/// Values format
		/// </summary>
		public abstract HexValuesDisplayFormat ValuesFormat { get; }

		/// <summary>
		/// Number of bytes per value in the values column
		/// </summary>
		public abstract int BytesPerValue { get; }

		/// <summary>
		/// true to show ASCII chars
		/// </summary>
		public abstract bool ShowAscii { get; }

		/// <summary>
		/// Column order
		/// </summary>
		public abstract ReadOnlyCollection<HexColumnType> ColumnOrder { get; }

		/// <summary>
		/// Gets the number of characters per cell value. This value doesn't include any cell separators
		/// </summary>
		/// <returns></returns>
		public abstract int GetCharsPerCell(HexColumnType column);

		/// <summary>
		/// Gets the total number of characters per cell. This includes cell separators if any.
		/// </summary>
		/// <returns></returns>
		public abstract int GetCharsPerCellIncludingSeparator(HexColumnType column);

		/// <summary>
		/// Gets the buffer position of a line
		/// </summary>
		/// <param name="lineNumber">Line number</param>
		/// <returns></returns>
		public abstract HexBufferPoint GetBufferPositionFromLineNumber(HexPosition lineNumber);

		/// <summary>
		/// Returns a line
		/// </summary>
		/// <param name="lineNumber">Line number</param>
		/// <returns></returns>
		public abstract HexBufferLine GetLineFromLineNumber(HexPosition lineNumber);

		/// <summary>
		/// Creates a line
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexBufferLine GetLineFromPosition(HexBufferPoint position);

		/// <summary>
		/// Gets the line number
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexPosition GetLineNumberFromPosition(HexBufferPoint position);

		/// <summary>
		/// Converts a physical (stream) position to a logical position
		/// </summary>
		/// <param name="physicalPosition">Physical (stream) position</param>
		/// <returns></returns>
		public abstract HexPosition ToLogicalPosition(HexPosition physicalPosition);

		/// <summary>
		/// Converts a logical position to a physical (stream) position
		/// </summary>
		/// <param name="logicalPosition">Logical position</param>
		/// <returns></returns>
		public abstract HexPosition ToPhysicalPosition(HexPosition logicalPosition);

		/// <summary>
		/// Returns true if <paramref name="position"/> is a valid position that can be passed to
		/// methods expecting a (physical) position.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public bool IsValidPosition(HexBufferPoint position) {
			if (position.Buffer != Buffer)
				return false;
			// Allow the last position since it's so easy to accidentally pass in the end position.
			// The text editor API also allows this so to make everything easier, also allow it here,
			// but treat it as Max(StartPosition, EndPosition - 1) (treating them as signed integers)
			return BufferStart <= position && position <= BufferEnd;
		}

		/// <summary>
		/// Filters the position so it's less than <see cref="EndPosition"/> if it equals <see cref="EndPosition"/>.
		/// It will throw if <see cref="IsValidPosition(HexBufferPoint)"/> returns false.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public HexBufferPoint FilterAndVerify(HexBufferPoint position) {
			if (!IsValidPosition(position))
				throw new ArgumentOutOfRangeException(nameof(position));
			if (position != BufferEnd)
				return position;
			return BufferStart == BufferEnd ? position : position - 1;
		}

		/// <summary>
		/// Gets a buffer span within a cell
		/// </summary>
		/// <param name="cell">Cell</param>
		/// <param name="cellPosition">Position within the cell</param>
		/// <returns></returns>
		public abstract HexBufferSpan GetValueBufferSpan(HexCell cell, int cellPosition);

		/// <summary>
		/// true if <see cref="EditValueCell(HexCell, int, char)"/> can be called
		/// </summary>
		public abstract bool CanEditValueCell { get; }

		/// <summary>
		/// Edits a value cell. Returns null if editing isn't supported or if the character
		/// isn't a valid input character (eg. it's not a hex digit character), else it
		/// returns the position in the buffer and new value.
		/// </summary>
		/// <param name="cell">Cell</param>
		/// <param name="cellPosition">Position within the cell</param>
		/// <param name="c">Character</param>
		/// <returns></returns>
		public abstract PositionAndData? EditValueCell(HexCell cell, int cellPosition, char c);

		/// <summary>
		/// Returns the offset as a string
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract string GetFormattedOffset(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Creates <see cref="HexBufferLineFormatter"/> instances
	/// </summary>
	public abstract class HexBufferLineFormatterFactoryService {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferLineFormatterFactoryService() { }

		/// <summary>
		/// Creates a new <see cref="HexBufferLineFormatter"/> instance
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="options">Options</param>
		/// <returns></returns>
		public abstract HexBufferLineFormatter Create(HexBuffer buffer, HexBufferLineFormatterOptions options);
	}
}

namespace dnSpy.Contracts.Hex {
	/// <summary>
	/// Predefined <see cref="HexBuffer"/> tags
	/// </summary>
	public static class PredefinedHexBufferTags {
		/// <summary>
		/// The underlying stream is a memory stream
		/// </summary>
		public const string Memory = nameof(Memory);

		/// <summary>
		/// The underlying stream is a file or a byte array stream
		/// </summary>
		public const string File = nameof(File);
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// A <see cref="bool"/>
	/// </summary>
	public class BooleanData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public BooleanData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public BooleanData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 1))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public bool ReadValue() => Span.Buffer.ReadByte(Span.Start) != 0;

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteBoolean(ReadValue());
	}

	/// <summary>
	/// A <see cref="char"/>
	/// </summary>
	public class CharData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public CharData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public CharData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public char ReadValue() => Span.Buffer.ReadChar(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteChar(ReadValue());
	}

	/// <summary>
	/// A <see cref="byte"/>
	/// </summary>
	public class ByteData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public ByteData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public ByteData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 1))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public byte ReadValue() => Span.Buffer.ReadByte(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteByte(ReadValue());
	}

	/// <summary>
	/// A <see cref="ushort"/>
	/// </summary>
	public class UInt16Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public UInt16Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public UInt16Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ushort ReadValue() => Span.Buffer.ReadUInt16(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt16(ReadValue());
	}

	/// <summary>
	/// A 24-bit <see cref="uint"/>
	/// </summary>
	public class UInt24Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public UInt24Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 3)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public UInt24Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 3))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public uint ReadValue() => Span.Buffer.ReadUInt16(Span.Start) | ((uint)Span.Buffer.ReadByte(Span.Start + 2) << 16);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt24(ReadValue());
	}

	/// <summary>
	/// A <see cref="uint"/>
	/// </summary>
	public class UInt32Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public UInt32Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public UInt32Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public uint ReadValue() => Span.Buffer.ReadUInt32(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt32(ReadValue());
	}

	/// <summary>
	/// A <see cref="ulong"/>
	/// </summary>
	public class UInt64Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public UInt64Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public UInt64Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ulong ReadValue() => Span.Buffer.ReadUInt64(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt64(ReadValue());
	}

	/// <summary>
	/// A <see cref="sbyte"/>
	/// </summary>
	public class SByteData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public SByteData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public SByteData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 1))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public sbyte ReadValue() => Span.Buffer.ReadSByte(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteSByte(ReadValue());
	}

	/// <summary>
	/// A <see cref="short"/>
	/// </summary>
	public class Int16Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public Int16Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public Int16Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public short ReadValue() => Span.Buffer.ReadInt16(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteInt16(ReadValue());
	}

	/// <summary>
	/// A <see cref="int"/>
	/// </summary>
	public class Int32Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public Int32Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public Int32Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public int ReadValue() => Span.Buffer.ReadInt32(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteInt32(ReadValue());
	}

	/// <summary>
	/// A <see cref="long"/>
	/// </summary>
	public class Int64Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public Int64Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public Int64Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public long ReadValue() => Span.Buffer.ReadInt64(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteInt64(ReadValue());
	}

	/// <summary>
	/// A <see cref="float"/>
	/// </summary>
	public class SingleData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public SingleData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public SingleData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public float ReadValue() => Span.Buffer.ReadSingle(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteSingle(ReadValue());
	}

	/// <summary>
	/// A <see cref="double"/>
	/// </summary>
	public class DoubleData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public DoubleData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public DoubleData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public double ReadValue() => Span.Buffer.ReadDouble(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteDouble(ReadValue());
	}

	/// <summary>
	/// A <see cref="decimal"/>
	/// </summary>
	public class DecimalData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public DecimalData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 16)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public DecimalData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 16))) {
		}

		static decimal ReadDecimal(HexBuffer buffer, HexPosition position) {
			var bits = new int[4] {
				buffer.ReadInt32(position),			// lo
				buffer.ReadInt32(position + 4),		// mid
				buffer.ReadInt32(position + 8),		// hi
				buffer.ReadInt32(position + 0x0C),	// flags
			};
			try {
				return new decimal(bits);
			}
			catch (ArgumentException) {
			}
			return decimal.Zero;
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public decimal ReadValue() => ReadDecimal(Span.Buffer, Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteDecimal(ReadValue());
	}

	/// <summary>
	/// Flags data
	/// </summary>
	public abstract class FlagsData : SimpleData {
		/// <summary>
		/// Gets all flag infos
		/// </summary>
		public ReadOnlyCollection<FlagInfo> FlagInfos { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="flagInfos">Flag infos</param>
		protected FlagsData(HexBufferSpan span, ReadOnlyCollection<FlagInfo> flagInfos)
			: base(span) => FlagInfos = flagInfos ?? throw new ArgumentNullException(nameof(flagInfos));
	}

	/// <summary>
	/// A <see cref="byte"/> flags field
	/// </summary>
	public class ByteFlagsData : FlagsData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="flagInfos">Flag infos</param>
		public ByteFlagsData(HexBufferSpan span, ReadOnlyCollection<FlagInfo> flagInfos)
			: base(span, flagInfos) {
			if (span.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="flagInfos">Flag infos</param>
		public ByteFlagsData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<FlagInfo> flagInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 1)), flagInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public byte ReadValue() => Span.Buffer.ReadByte(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteFlags(ReadValue(), FlagInfos);
	}

	/// <summary>
	/// A <see cref="ushort"/> flags field
	/// </summary>
	public class UInt16FlagsData : FlagsData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt16FlagsData(HexBufferSpan span, ReadOnlyCollection<FlagInfo> flagInfos)
			: base(span, flagInfos) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt16FlagsData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<FlagInfo> flagInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2)), flagInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ushort ReadValue() => Span.Buffer.ReadUInt16(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteFlags(ReadValue(), FlagInfos);
	}

	/// <summary>
	/// A <see cref="uint"/> flags field
	/// </summary>
	public class UInt32FlagsData : FlagsData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt32FlagsData(HexBufferSpan span, ReadOnlyCollection<FlagInfo> flagInfos)
			: base(span, flagInfos) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt32FlagsData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<FlagInfo> flagInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4)), flagInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public uint ReadValue() => Span.Buffer.ReadUInt32(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteFlags(ReadValue(), FlagInfos);
	}

	/// <summary>
	/// A <see cref="ulong"/> flags field
	/// </summary>
	public class UInt64FlagsData : FlagsData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt64FlagsData(HexBufferSpan span, ReadOnlyCollection<FlagInfo> flagInfos)
			: base(span, flagInfos) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="flagInfos">Flag infos</param>
		public UInt64FlagsData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<FlagInfo> flagInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8)), flagInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ulong ReadValue() => Span.Buffer.ReadUInt64(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteFlags(ReadValue(), FlagInfos);
	}

	/// <summary>
	/// Enum data
	/// </summary>
	public abstract class EnumData : SimpleData {
		/// <summary>
		/// Gets all enum field infos
		/// </summary>
		public ReadOnlyCollection<EnumFieldInfo> EnumFieldInfos { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		protected EnumData(HexBufferSpan span, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: base(span) => EnumFieldInfos = enumFieldInfos ?? throw new ArgumentNullException(nameof(enumFieldInfos));
	}

	/// <summary>
	/// A <see cref="byte"/> enum field
	/// </summary>
	public class ByteEnumData : EnumData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public ByteEnumData(HexBufferSpan span, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: base(span, enumFieldInfos) {
			if (span.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public ByteEnumData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 1)), enumFieldInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public byte ReadValue() => Span.Buffer.ReadByte(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteEnum(ReadValue(), EnumFieldInfos);
	}

	/// <summary>
	/// A <see cref="ushort"/> enum field
	/// </summary>
	public class UInt16EnumData : EnumData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt16EnumData(HexBufferSpan span, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: base(span, enumFieldInfos) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt16EnumData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2)), enumFieldInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ushort ReadValue() => Span.Buffer.ReadUInt16(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteEnum(ReadValue(), EnumFieldInfos);
	}

	/// <summary>
	/// A <see cref="uint"/> enum field
	/// </summary>
	public class UInt32EnumData : EnumData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt32EnumData(HexBufferSpan span, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: base(span, enumFieldInfos) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt32EnumData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4)), enumFieldInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public uint ReadValue() => Span.Buffer.ReadUInt32(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteEnum(ReadValue(), EnumFieldInfos);
	}

	/// <summary>
	/// A <see cref="ulong"/> enum field
	/// </summary>
	public class UInt64EnumData : EnumData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt64EnumData(HexBufferSpan span, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: base(span, enumFieldInfos) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="enumFieldInfos">Enum field infos</param>
		public UInt64EnumData(HexBuffer buffer, HexPosition position, ReadOnlyCollection<EnumFieldInfo> enumFieldInfos)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8)), enumFieldInfos) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public ulong ReadValue() => Span.Buffer.ReadUInt64(Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteEnum(ReadValue(), EnumFieldInfos);
	}

	/// <summary>
	/// A <see cref="string"/>
	/// </summary>
	public class StringData : SimpleData {
		/// <summary>
		/// Gets the encoding
		/// </summary>
		public Encoding Encoding { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="encoding">Encoding</param>
		public StringData(HexBufferSpan span, Encoding encoding)
			: base(span) => Encoding = encoding ?? throw new ArgumentNullException(nameof(encoding));

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="byteLength">String length in bytes</param>
		/// <param name="encoding">Encoding</param>
		public StringData(HexBuffer buffer, HexPosition position, int byteLength, Encoding encoding)
			: this(new HexBufferSpan(buffer, new HexSpan(position, (uint)byteLength)), encoding) {
		}

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public string ReadValue() => Encoding.GetString(Span.GetData());

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteString(ReadValue());
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Any data
	/// </summary>
	public abstract class BufferData {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexBufferSpan Span { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		protected BufferData(HexBufferSpan span) {
			if (span.IsDefault)
				throw new ArgumentException();
			Span = span;
		}
	}

	/// <summary>
	/// Simple data that contains no fields
	/// </summary>
	public abstract class SimpleData : BufferData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		protected SimpleData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public abstract void WriteValue(HexFieldFormatter formatter);

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public virtual HexSpan? GetFieldReferenceSpan(HexBufferFile file) => null;
	}

	/// <summary>
	/// Base class of structures and arrays
	/// </summary>
	public abstract class ComplexData : BufferData {
		/// <summary>
		/// Gets the name or an empty string
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected ComplexData(string name, HexBufferSpan span)
			: base(span) => Name = name ?? throw new ArgumentNullException(nameof(name));

		/// <summary>
		/// Gets a field
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public BufferField this[int index] => GetFieldByIndex(index);

		/// <summary>
		/// Gets a field
		/// </summary>
		/// <param name="name">Name</param>
		/// <returns></returns>
		public BufferField? this[string name] => GetFieldByName(name);

		/// <summary>
		/// Gets the field count
		/// </summary>
		public abstract int FieldCount { get; }

		/// <summary>
		/// Gets a field by index
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public abstract BufferField GetFieldByIndex(int index);

		/// <summary>
		/// Gets a field by position
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract BufferField? GetFieldByPosition(HexPosition position);

		/// <summary>
		/// Gets a field
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns></returns>
		public abstract BufferField? GetFieldByName(string name);

		/// <summary>
		/// Writes the name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public abstract void WriteName(HexFieldFormatter formatter);

		/// <summary>
		/// Returns the first field (recursively) that contains a <see cref="SimpleData"/> or null if none was found.
		/// This field could be contained in a nested <see cref="ComplexData"/> instance.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public BufferField? GetSimpleField(HexPosition position) {
			ComplexData? structure = this;
			for (;;) {
				var field = structure.GetFieldByPosition(position);
				if (field is null)
					return null;
				structure = field.Data as ComplexData;
				if (structure is null) {
					Debug.Assert(field.Data is SimpleData);
					return field.Data is SimpleData ? field : null;
				}
			}
		}
	}

	/// <summary>
	/// A structure
	/// </summary>
	public abstract class StructureData : ComplexData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected StructureData(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected abstract BufferField[] Fields { get; }

		/// <summary>
		/// Gets the field count
		/// </summary>
		public sealed override int FieldCount => Fields.Length;

		/// <summary>
		/// Gets a field by index
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public sealed override BufferField GetFieldByIndex(int index) => Fields[index];

		/// <summary>
		/// Gets a field by position
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public sealed override BufferField? GetFieldByPosition(HexPosition position) {
			foreach (var field in Fields) {
				if (field.Data.Span.Span.Contains(position))
					return field;
			}
			return null;
		}

		/// <summary>
		/// Gets a field
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns></returns>
		public override BufferField? GetFieldByName(string name) {
			if (name is null)
				throw new ArgumentNullException(nameof(name));
			foreach (var field in Fields) {
				if (field.Name == name)
					return field;
			}
			return null;
		}

		/// <summary>
		/// Writes the name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteName(HexFieldFormatter formatter) => formatter.WriteStructure(Name);
	}

	/// <summary>
	/// An array
	/// </summary>
	public abstract class ArrayData : ComplexData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected ArrayData(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// Creates a virtual <see cref="byte"/> array
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static VirtualArrayData<ByteData> CreateVirtualByteArray(HexBufferSpan span, string? name = null) =>
			new VirtualArrayData<ByteData>(name ?? string.Empty, span, 1, createByteData);
		static readonly Func<HexBufferPoint, ByteData> createByteData = p => new ByteData(p.Buffer, p.Position);

		/// <summary>
		/// Creates a virtual <see cref="ushort"/> array
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static VirtualArrayData<UInt16Data> CreateVirtualUInt16Array(HexBufferSpan span, string? name = null) {
			if ((span.Length.ToUInt64() & 1) != 0)
				throw new ArgumentOutOfRangeException(nameof(span));
			return new VirtualArrayData<UInt16Data>(name ?? string.Empty, span, 2, createUInt16Data);
		}
		static readonly Func<HexBufferPoint, UInt16Data> createUInt16Data = p => new UInt16Data(p.Buffer, p.Position);

		/// <summary>
		/// Creates a virtual <see cref="uint"/> array
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static VirtualArrayData<UInt32Data> CreateVirtualUInt32Array(HexBufferSpan span, string? name = null) {
			if ((span.Length.ToUInt64() & 3) != 0)
				throw new ArgumentOutOfRangeException(nameof(span));
			return new VirtualArrayData<UInt32Data>(name ?? string.Empty, span, 4, createUInt32Data);
		}
		static readonly Func<HexBufferPoint, UInt32Data> createUInt32Data = p => new UInt32Data(p.Buffer, p.Position);

		/// <summary>
		/// Creates a <see cref="byte"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<ByteData> CreateByteArray(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<ByteData>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<ByteData>(new ByteData(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<ByteData>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="ushort"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<UInt16Data> CreateUInt16Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<UInt16Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<UInt16Data>(new UInt16Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<UInt16Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="uint"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<UInt32Data> CreateUInt32Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<UInt32Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<UInt32Data>(new UInt32Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<UInt32Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="ulong"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<UInt64Data> CreateUInt64Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<UInt64Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<UInt64Data>(new UInt64Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<UInt64Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="sbyte"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<SByteData> CreateSByteArray(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<SByteData>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<SByteData>(new SByteData(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<SByteData>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="short"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<Int16Data> CreateInt16Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<Int16Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<Int16Data>(new Int16Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<Int16Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="int"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<Int32Data> CreateInt32Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<Int32Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<Int32Data>(new Int32Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<Int32Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Creates a <see cref="long"/> array
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="elements">Number of elements</param>
		/// <param name="name">Array name or null</param>
		/// <returns></returns>
		public static ArrayData<Int64Data> CreateInt64Array(HexBuffer buffer, HexPosition position, int elements, string? name = null) {
			var fields = new ArrayField<Int64Data>[elements];
			var currPos = position;
			for (int i = 0; i < fields.Length; i++) {
				var field = new ArrayField<Int64Data>(new Int64Data(buffer, currPos), (uint)i);
				fields[i] = field;
				currPos = field.Data.Span.End;
			}
			return new ArrayData<Int64Data>(name ?? string.Empty, new HexBufferSpan(buffer, HexSpan.FromBounds(position, currPos)), fields);
		}

		/// <summary>
		/// Gets a field
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns></returns>
		public override BufferField? GetFieldByName(string name) {
			if (name is null)
				throw new ArgumentNullException(nameof(name));
			if (!int.TryParse(name, out int index))
				return null;
			// Don't throw if it's outside the range, it's a look up by name that should return null if the name doesn't exist
			if ((uint)index >= (uint)FieldCount)
				return null;
			return GetFieldByIndex(index);
		}

		/// <summary>
		/// Writes the name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteName(HexFieldFormatter formatter) => formatter.WriteArray(Name);
	}

	/// <summary>
	/// An array whose elements all have the same size
	/// </summary>
	/// <typeparam name="TData">Type of data</typeparam>
	public class ArrayData<TData> : ArrayData where TData : BufferData {
		readonly ArrayField<TData>[] fields;

		/// <summary>
		/// Gets the field at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public new ArrayField<TData> this[int index] => fields[index];

		/// <summary>
		/// Gets the field count
		/// </summary>
		public override int FieldCount => fields.Length;

		/// <summary>
		/// Constructor, see eg. <see cref="ArrayData.CreateByteArray(HexBuffer, HexPosition, int, string)"/>
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Array span</param>
		/// <param name="fields">Array elements</param>
		public ArrayData(string name, HexBufferSpan span, ArrayField<TData>[] fields)
			: base(name, span) {
			if (fields is null)
				throw new ArgumentNullException(nameof(fields));
#if DEBUG
			for (int i = 1; i < fields.Length; i++) {
				if (fields[i - 1].Data.Span.Length != fields[i].Data.Span.Length)
					throw new ArgumentException();
				if (fields[i - 1].Data.Span.End != fields[i].Data.Span.Start)
					throw new ArgumentException();
			}
			if (fields.Length > 0) {
				if (fields[0].Data.Span.Start != span.Start || fields[fields.Length - 1].Data.Span.End != span.End)
					throw new ArgumentException();
			}
#endif
			this.fields = fields;
		}

		/// <summary>
		/// Gets a field by index
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public override BufferField GetFieldByIndex(int index) => fields[index];

		/// <summary>
		/// Gets a field by position
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public override BufferField? GetFieldByPosition(HexPosition position) {
			if (!Span.Contains(position))
				return null;
			int index = (int)((position - Span.Start).ToUInt64() / fields[0].Data.Span.Length.ToUInt64());
			return fields[index];
		}
	}

	/// <summary>
	/// An array whose elements have different sizes
	/// </summary>
	/// <typeparam name="TData">Type of data</typeparam>
	public class VariableLengthArrayData<TData> : ArrayData where TData : BufferData {
		readonly ArrayField<TData>[] fields;

		/// <summary>
		/// Gets the field at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public new ArrayField<TData> this[int index] => fields[index];

		/// <summary>
		/// Gets the field count
		/// </summary>
		public override int FieldCount => fields.Length;

		/// <summary>
		/// Constructor, see eg. <see cref="ArrayData.CreateByteArray(HexBuffer, HexPosition, int, string)"/>
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Array span</param>
		/// <param name="fields">Array elements</param>
		public VariableLengthArrayData(string name, HexBufferSpan span, ArrayField<TData>[] fields)
			: base(name, span) => this.fields = fields ?? throw new ArgumentNullException(nameof(fields));

		/// <summary>
		/// Gets a field by index
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public override BufferField GetFieldByIndex(int index) => fields[index];

		/// <summary>
		/// Gets a field by position
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public override BufferField? GetFieldByPosition(HexPosition position) {
			if (!Span.Contains(position))
				return null;
			foreach (var field in fields) {
				if (field.Data.Span.Span.Contains(position))
					return field;
			}
			return null;
		}
	}

	/// <summary>
	/// An array whose elements all have the same size and where each element is only created when needed.
	/// The elements aren't cached so calling eg. <see cref="GetFieldByIndex(int)"/> multiple times with
	/// the same input will always return new instances.
	/// </summary>
	/// <typeparam name="TData">Type of data</typeparam>
	public class VirtualArrayData<TData> : ArrayData where TData : BufferData {
		/// <summary>
		/// Gets the field at <paramref name="index"/>
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public new ArrayField<TData> this[int index] {
			get {
				if ((uint)index >= (uint)FieldCount)
					throw new ArgumentOutOfRangeException(nameof(index));
				return new ArrayField<TData>(createElement(Span.Start + elementLength * (uint)index), (uint)index);
			}
		}

		/// <summary>
		/// Gets the field count
		/// </summary>
		public override int FieldCount { get; }

		readonly ulong elementLength;
		readonly Func<HexBufferPoint, TData> createElement;

		/// <summary>
		/// Constructor, see eg. <see cref="ArrayData.CreateByteArray(HexBuffer, HexPosition, int, string)"/>
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Array span</param>
		/// <param name="elementLength">Size of each element in bytes</param>
		/// <param name="createElement">Creates new elements; input parameter is the position of the data</param>
		public VirtualArrayData(string name, HexBufferSpan span, ulong elementLength, Func<HexBufferPoint, TData> createElement)
			: base(name, span) {
			if (elementLength == 0)
				throw new ArgumentOutOfRangeException(nameof(elementLength));
			this.elementLength = elementLength;
			this.createElement = createElement ?? throw new ArgumentNullException(nameof(createElement));
			ulong fieldCount = span.Length.ToUInt64() / elementLength;
			if (fieldCount * elementLength != span.Length)
				throw new ArgumentOutOfRangeException(nameof(span));
			if (fieldCount > int.MaxValue)
				throw new ArgumentOutOfRangeException(nameof(span));
			FieldCount = (int)fieldCount;
		}

		/// <summary>
		/// Gets a field by index
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public override BufferField GetFieldByIndex(int index) => this[index];

		/// <summary>
		/// Gets a field by position
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public override BufferField? GetFieldByPosition(HexPosition position) {
			if (!Span.Contains(position))
				return null;
			int index = (int)((position - Span.Start).ToUInt64() / elementLength);
			return this[index];
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// A field
	/// </summary>
	public abstract class BufferField {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">Data type</param>
		protected BufferField(BufferData data) => Data = data ?? throw new ArgumentNullException(nameof(data));

		/// <summary>
		/// Gets the name
		/// </summary>
		public abstract string Name { get; }

		/// <summary>
		/// Gets the data type
		/// </summary>
		public BufferData Data { get; }

		/// <summary>
		/// Writes the field name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public abstract void WriteName(HexFieldFormatter formatter);
	}

	/// <summary>
	/// A field in a structure
	/// </summary>
	public class StructField : BufferField {
		/// <summary>
		/// Gets the field name
		/// </summary>
		public sealed override string Name => name;
		readonly string name;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="data">Data type</param>
		public StructField(string name, BufferData data)
			: base(data) => this.name = name ?? throw new ArgumentNullException(nameof(name));

		/// <summary>
		/// Writes the field name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public sealed override void WriteName(HexFieldFormatter formatter) => formatter.WriteField(Name);
	}

	/// <summary>
	/// A field in a structure
	/// </summary>
	public class StructField<TData> : StructField where TData : BufferData {
		/// <summary>
		/// Gets the data type
		/// </summary>
		public new TData Data => (TData)base.Data;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="data">Data type</param>
		public StructField(string name, TData data)
			: base(name, data) {
		}
	}

	/// <summary>
	/// An array field
	/// </summary>
	public class ArrayField : BufferField {
		readonly uint index;

		/// <summary>
		/// Gets the name
		/// </summary>
		public sealed override string Name => index.ToString();

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">Data type</param>
		/// <param name="index">Array index</param>
		public ArrayField(BufferData data, uint index)
			: base(data) => this.index = index;

		/// <summary>
		/// Writes the field name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public sealed override void WriteName(HexFieldFormatter formatter) => formatter.WriteArrayField(index);
	}

	/// <summary>
	/// An array field
	/// </summary>
	public class ArrayField<TData> : ArrayField where TData : BufferData {
		/// <summary>
		/// Gets the data type
		/// </summary>
		public new TData Data => (TData)base.Data;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">Data type</param>
		/// <param name="index">Array index</param>
		public ArrayField(TData data, uint index)
			: base(data, index) {
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// <see cref="HexBufferFile"/> options
	/// </summary>
	public readonly struct BufferFileOptions {
		/// <summary>
		/// true if this is a default instance that hasn't been initialized
		/// </summary>
		public bool IsDefault => Name is null;

		/// <summary>
		/// Span of file
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Filename if possible, otherwise any name
		/// </summary>
		public string Filename { get; }

		/// <summary>
		/// Tags, see eg. <see cref="PredefinedBufferFileTags"/>
		/// </summary>
		public string[] Tags { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span of file</param>
		/// <param name="name">Name</param>
		/// <param name="filename">Filename if possible, otherwise any name</param>
		/// <param name="tags">Tags, see eg. <see cref="PredefinedBufferFileTags"/></param>
		public BufferFileOptions(HexSpan span, string name, string filename, string[] tags) {
			Span = span;
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Filename = filename ?? throw new ArgumentNullException(nameof(filename));
			Tags = tags ?? throw new ArgumentNullException(nameof(tags));
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Buffer files event args base class
	/// </summary>
	public abstract class BufferFilesEventArgs : EventArgs {
		/// <summary>
		/// Gets the files
		/// </summary>
		public HexBufferFile[] Files { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="files">Files</param>
		protected BufferFilesEventArgs(HexBufferFile[] files) => Files = files ?? throw new ArgumentNullException(nameof(files));
	}

	/// <summary>
	/// <see cref="HexBufferFile"/>s added event args
	/// </summary>
	public sealed class BufferFilesAddedEventArgs : BufferFilesEventArgs {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="files">Added files</param>
		public BufferFilesAddedEventArgs(HexBufferFile[] files)
			: base(files) {
		}
	}

	/// <summary>
	/// <see cref="HexBufferFile"/>s removed event args
	/// </summary>
	public sealed class BufferFilesRemovedEventArgs : BufferFilesEventArgs {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="files">Removed files</param>
		public BufferFilesRemovedEventArgs(HexBufferFile[] files)
			: base(files) {
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Enum field info
	/// </summary>
	public readonly struct EnumFieldInfo {
		/// <summary>
		/// Gets the enum field value
		/// </summary>
		public ulong Value { get; }

		/// <summary>
		/// Gets the enum field name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Enum field info
		/// </summary>
		/// <param name="value">Enum field value</param>
		/// <param name="name">Enum field name</param>
		public EnumFieldInfo(ulong value, string name) {
			Value = value;
			Name = name ?? throw new ArgumentNullException(nameof(name));
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Flag info
	/// </summary>
	public readonly struct FlagInfo {
		const ulong EnumNameValue = ulong.MaxValue;

		/// <summary>
		/// Name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Mask
		/// </summary>
		public ulong Mask { get; }

		/// <summary>
		/// Value
		/// </summary>
		public ulong Value { get; }

		/// <summary>
		/// true if it only stores the name of the enum and the enum mask. <see cref="Value"/> is not used
		/// and should be ignored.
		/// </summary>
		public bool IsEnumName => (Value & ~Mask) != 0 && Value == EnumNameValue;

		/// <summary>
		/// Creates an instance that only holds the name of the embedded enum value
		/// </summary>
		/// <param name="mask">Enum mask</param>
		/// <param name="name">Name of enum</param>
		/// <returns></returns>
		public static FlagInfo CreateEnumName(ulong mask, string name) => new FlagInfo(mask, name, false);

		FlagInfo(ulong mask, string name, bool dummy) {
			if (mask == 0)
				throw new ArgumentOutOfRangeException(nameof(mask));
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Mask = mask;
			Value = EnumNameValue;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bitMask">Bit mask</param>
		/// <param name="name">Name</param>
		public FlagInfo(ulong bitMask, string name)
			: this(bitMask, bitMask, name) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="mask">Mask</param>
		/// <param name="value">Value</param>
		/// <param name="name">Name</param>
		public FlagInfo(ulong mask, ulong value, string name) {
			if (mask == 0)
				throw new ArgumentOutOfRangeException(nameof(mask));
			if ((value & ~mask) != 0)
				throw new ArgumentOutOfRangeException(nameof(value));
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Mask = mask;
			Value = value;
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Formats fields and values
	/// </summary>
	public abstract class HexFieldFormatter : HexTextWriter {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexFieldFormatter() { }

		/// <summary>
		/// Writes an equals sign and optional spaces
		/// </summary>
		public abstract void WriteEquals();

		/// <summary>
		/// Writes an array name
		/// </summary>
		/// <param name="name">Name</param>
		public void WriteArray(string name) => Write(name, PredefinedClassifiedTextTags.ArrayName);

		/// <summary>
		/// Writes a structure name
		/// </summary>
		/// <param name="name">Name</param>
		public void WriteStructure(string name) => Write(name, PredefinedClassifiedTextTags.StructureName);

		/// <summary>
		/// Writes a field name
		/// </summary>
		/// <param name="name">Name</param>
		public abstract void WriteField(string name);

		/// <summary>
		/// Writes an array field
		/// </summary>
		/// <param name="index">Index</param>
		public abstract void WriteArrayField(uint index);

		/// <summary>
		/// Writes the field at <paramref name="position"/>
		/// </summary>
		/// <param name="structure">Owner structure</param>
		/// <param name="position">Position of field within <paramref name="structure"/></param>
		public abstract void WriteField(ComplexData structure, HexPosition position);

		/// <summary>
		/// Writes the field value
		/// </summary>
		/// <param name="structure">Owner structure</param>
		/// <param name="position">Position of field within <paramref name="structure"/></param>
		public abstract void WriteValue(ComplexData structure, HexPosition position);

		/// <summary>
		/// Writes the field and value
		/// </summary>
		/// <param name="structure">Owner structure</param>
		/// <param name="position">Position of field within <paramref name="structure"/></param>
		public virtual void WriteFieldAndValue(ComplexData structure, HexPosition position) {
			WriteField(structure, position);
			WriteEquals();
			WriteValue(structure, position);
		}

		/// <summary>
		/// Writes a .NET metadata token
		/// </summary>
		/// <param name="token">Token</param>
		public abstract void WriteToken(uint token);

		/// <summary>
		/// Writes a <see cref="bool"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteBoolean(bool value);

		/// <summary>
		/// Writes a <see cref="char"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteChar(char value);

		/// <summary>
		/// Writes a <see cref="byte"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteByte(byte value);

		/// <summary>
		/// Writes a <see cref="ushort"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteUInt16(ushort value);

		/// <summary>
		/// Writes a 24-bit <see cref="uint"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteUInt24(uint value);

		/// <summary>
		/// Writes a <see cref="uint"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteUInt32(uint value);

		/// <summary>
		/// Writes a <see cref="ulong"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteUInt64(ulong value);

		/// <summary>
		/// Writes a <see cref="sbyte"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteSByte(sbyte value);

		/// <summary>
		/// Writes a <see cref="short"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteInt16(short value);

		/// <summary>
		/// Writes a <see cref="int"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteInt32(int value);

		/// <summary>
		/// Writes a <see cref="long"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteInt64(long value);

		/// <summary>
		/// Writes a <see cref="float"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteSingle(float value);

		/// <summary>
		/// Writes a <see cref="double"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteDouble(double value);

		/// <summary>
		/// Writes a <see cref="decimal"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteDecimal(decimal value);

		/// <summary>
		/// Writes a <see cref="string"/> value
		/// </summary>
		/// <param name="value">Value</param>
		public abstract void WriteString(string value);

		/// <summary>
		/// Writes flags
		/// </summary>
		/// <param name="value">Value</param>
		/// <param name="infos">Flag infos</param>
		public abstract void WriteFlags(ulong value, ReadOnlyCollection<FlagInfo> infos);

		/// <summary>
		/// Writes an enum value
		/// </summary>
		/// <param name="value">Value</param>
		/// <param name="infos">Enum field infos</param>
		public abstract void WriteEnum(ulong value, ReadOnlyCollection<EnumFieldInfo> infos);

		/// <summary>
		/// Writes a filename which could contain path separators
		/// </summary>
		/// <param name="filename">Filename with or without path separators</param>
		public abstract void WriteFilename(string filename);

		/// <summary>
		/// Writes an unknown value, eg. "???"
		/// </summary>
		public abstract void WriteUnknownValue();
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// <see cref="HexFieldFormatter"/> options
	/// </summary>
	[Flags]
	public enum HexFieldFormatterOptions {
		/// <summary>
		/// No bit is set
		/// </summary>
		None							= 0,

		/// <summary>
		/// Don't show the decimal value in parentheses
		/// </summary>
		DontPrintDecimalValueInParens	= 0x00000001,

		/// <summary>
		/// Don't show the value of the flag in parentheses
		/// </summary>
		DontPrintFlagValueInParens		= 0x00000002,

		/// <summary>
		/// Don't show the value of the enum in parentheses
		/// </summary>
		DontPrintEnumValueInParens		= 0x00000004,
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Formatted number options
	/// </summary>
	[Flags]
	public enum HexNumberOptions {
		/// <summary>
		/// No bit is set
		/// </summary>
		None							= 0,

		/// <summary>
		/// C# hex numbers (0x56789ABC)
		/// </summary>
		HexCSharp						= 0x00000000,

		/// <summary>
		/// Visual Basic hex numbers (&amp;H56789ABC)
		/// </summary>
		HexVisualBasic					= 0x00000001,

		/// <summary>
		/// Assembly language hex numbers (56789ABCh)
		/// </summary>
		HexAssembly						= 0x00000002,

		/// <summary>
		/// Hex numbers (56789ABC)
		/// </summary>
		Hex								= 0x00000003,

		/// <summary>
		/// Decimal numbers
		/// </summary>
		Decimal							= 0x00000004,

		/// <summary>
		/// Number base mask
		/// </summary>
		NumberBaseMask					= 0x00000007,

		/// <summary>
		/// Lower case hex
		/// </summary>
		LowerCaseHex					= 0x40000000,

		/// <summary>
		/// Use as few digits as possible
		/// </summary>
		MinimumDigits					= int.MinValue,
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Predefined <see cref="HexBufferFile"/> tags
	/// </summary>
	public static class PredefinedBufferFileTags {
		/// <summary>
		/// Normal file layout, eg. a PE file on disk
		/// </summary>
		public static readonly string FileLayout = nameof(FileLayout);

		/// <summary>
		/// Memory layout, eg. a PE file loaded by the OS
		/// </summary>
		public static readonly string MemoryLayout = nameof(MemoryLayout);

		/// <summary>
		/// The file is part of .NET resources
		/// </summary>
		public static readonly string DotNetResources = nameof(DotNetResources);

		/// <summary>
		/// This file is part of a multi-file .NET resource
		/// </summary>
		public static readonly string DotNetMultiFileResource = nameof(DotNetMultiFileResource);

		/// <summary>
		/// The content is serialized data
		/// </summary>
		public static readonly string SerializedData = nameof(SerializedData);
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// A file in a <see cref="HexBuffer"/>
	/// </summary>
	public abstract class HexBufferFile : VSUTIL.IPropertyOwner {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="span">Span of file</param>
		/// <param name="name">Name</param>
		/// <param name="filename">Filename if possible, otherwise any name</param>
		/// <param name="tags">Tags, see eg. <see cref="PredefinedBufferFileTags"/></param>
		protected HexBufferFile(HexBuffer buffer, HexSpan span, string name, string filename, string[] tags) {
			if (tags is null)
				throw new ArgumentNullException(nameof(tags));
			Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
			Span = span;
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Filename = filename ?? throw new ArgumentNullException(nameof(filename));
			Tags = new ReadOnlyCollection<string>(tags.ToArray());
			Properties = new VSUTIL.PropertyCollection();
		}

		/// <summary>
		/// Gets the properties
		/// </summary>
		public VSUTIL.PropertyCollection Properties { get; }

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public HexBuffer Buffer { get; }

		/// <summary>
		/// Gets the file span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Gets the name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Gets the filename if possible, otherwise it could be any name
		/// </summary>
		public string Filename { get; }

		/// <summary>
		/// Gets all the tags, see eg. <see cref="PredefinedBufferFileTags"/>
		/// </summary>
		public ReadOnlyCollection<string> Tags { get; }

		/// <summary>
		/// Parent file or null if it's not a nested file
		/// </summary>
		public abstract HexBufferFile? ParentFile { get; }

		/// <summary>
		/// true if it's a nested file (<see cref="ParentFile"/> is not null)
		/// </summary>
		public bool IsNestedFile => ParentFile is not null;

		/// <summary>
		/// Gets all nested files
		/// </summary>
		public abstract IEnumerable<HexBufferFile> Files { get; }

		/// <summary>
		/// Creates a file. Overlapping files isn't supported.
		/// </summary>
		/// <param name="span">Span of file</param>
		/// <returns></returns>
		public HexBufferFile CreateFile(HexSpan span) =>
			CreateFiles(new BufferFileOptions(span, string.Empty, string.Empty, Array.Empty<string>())).Single();

		/// <summary>
		/// Creates a file. Overlapping files isn't supported.
		/// </summary>
		/// <param name="span">Span of file</param>
		/// <param name="name">Name</param>
		/// <param name="filename">Filename if possible, otherwise any name</param>
		/// <param name="tags">Tags, see eg. <see cref="PredefinedBufferFileTags"/></param>
		/// <returns></returns>
		public HexBufferFile CreateFile(HexSpan span, string name, string filename, string[] tags) =>
			CreateFiles(new BufferFileOptions(span, name, filename, tags)).Single();

		/// <summary>
		/// Creates files. Overlapping files isn't supported.
		/// </summary>
		/// <param name="options">File options</param>
		/// <returns></returns>
		public abstract HexBufferFile[] CreateFiles(params BufferFileOptions[] options);

		/// <summary>
		/// Raised after files are added
		/// </summary>
		public abstract event EventHandler<BufferFilesAddedEventArgs>? BufferFilesAdded;

		/// <summary>
		/// Finds a file
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="checkNestedFiles">true to check nested files</param>
		/// <returns></returns>
		public abstract HexBufferFile? GetFile(HexPosition position, bool checkNestedFiles);

		/// <summary>
		/// true if it has been removed
		/// </summary>
		public abstract bool IsRemoved { get; }

		/// <summary>
		/// Raised after it is removed
		/// </summary>
		public abstract event EventHandler? Removed;

		/// <summary>
		/// Gets a structure
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="checkNestedFiles">true to check nested files, false to only check this file</param>
		/// <returns></returns>
		public ComplexData? GetStructure(HexPosition position, bool checkNestedFiles = true) =>
			GetFileAndStructure(position, checkNestedFiles)?.Structure;

		/// <summary>
		/// Gets a structure
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="checkNestedFiles">true to check nested files, false to only check this file</param>
		/// <returns></returns>
		public abstract FileAndStructure? GetFileAndStructure(HexPosition position, bool checkNestedFiles = true);

		/// <summary>
		/// Gets a structure. Nested files aren't checked.
		/// </summary>
		/// <param name="id">Id, see eg. <see cref="PE.PredefinedPeDataIds"/></param>
		/// <returns></returns>
		public abstract ComplexData? GetStructure(string id);

		/// <summary>
		/// true if <see cref="StructuresInitialized"/> has been raised
		/// </summary>
		public abstract bool IsStructuresInitialized { get; }

		/// <summary>
		/// Raised after the default structures have been added
		/// </summary>
		public abstract event EventHandler? StructuresInitialized;

		/// <summary>
		/// Gets headers. Nested files aren't checked.
		/// </summary>
		/// <typeparam name="THeaders">Type</typeparam>
		/// <returns></returns>
		public abstract THeaders? GetHeaders<THeaders>() where THeaders : class, IBufferFileHeaders;

		/// <summary>
		/// Aligns <paramref name="position"/> up. The returned position is aligned relative to the
		/// start of the file, not relative to buffer position 0. I.e., if the file starts at position
		/// 2, <paramref name="position"/> is 3 and <paramref name="alignment"/> is 4, the returned
		/// value is 6, not 4.
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="alignment">Alignment, must be a power of 2</param>
		/// <returns></returns>
		public HexPosition AlignUp(HexPosition position, uint alignment) {
			if (!Span.Contains(position))
				throw new ArgumentOutOfRangeException(nameof(position));
			if (!IsPowerOfTwo(alignment))
				throw new ArgumentOutOfRangeException(nameof(alignment));
			return Span.Start + (((position - Span.Start).ToUInt64() + alignment - 1) & ~(alignment - 1UL));
		}

		static bool IsPowerOfTwo(uint v) => v != 0 && (v & (v - 1)) == 0;
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Creates and removes <see cref="HexBufferFile"/>s from a <see cref="HexBuffer"/>
	/// </summary>
	public abstract class HexBufferFileService {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferFileService() { }

		/// <summary>
		/// Gets the buffer
		/// </summary>
		public abstract HexBuffer Buffer { get; }

		/// <summary>
		/// Gets all files
		/// </summary>
		public abstract IEnumerable<HexBufferFile> Files { get; }

		/// <summary>
		/// Creates a file. Overlapping files isn't supported.
		/// </summary>
		/// <param name="span">Span of file</param>
		/// <param name="name">Name</param>
		/// <param name="filename">Filename if possible, otherwise any name</param>
		/// <param name="tags">Tags, see eg. <see cref="PredefinedBufferFileTags"/></param>
		/// <returns></returns>
		public HexBufferFile CreateFile(HexSpan span, string name, string filename, string[] tags) =>
			CreateFiles(new BufferFileOptions(span, name, filename, tags)).Single();

		/// <summary>
		/// Creates files. Overlapping files isn't supported.
		/// </summary>
		/// <param name="options">File options</param>
		/// <returns></returns>
		public abstract HexBufferFile[] CreateFiles(params BufferFileOptions[] options);

		/// <summary>
		/// Removes all files
		/// </summary>
		public void RemoveAllFiles() => RemoveFiles(HexSpan.FullSpan);

		/// <summary>
		/// Removes all files overlapping with <paramref name="span"/>
		/// </summary>
		/// <param name="span">Span</param>
		public abstract void RemoveFiles(HexSpan span);

		/// <summary>
		/// Removes a file
		/// </summary>
		/// <param name="file">File to remove</param>
		public abstract void RemoveFile(HexBufferFile file);

		/// <summary>
		/// Removes files
		/// </summary>
		/// <param name="files">Files to remove</param>
		public abstract void RemoveFiles(IEnumerable<HexBufferFile> files);

		/// <summary>
		/// Raised after files are added
		/// </summary>
		public abstract event EventHandler<BufferFilesAddedEventArgs>? BufferFilesAdded;

		/// <summary>
		/// Raised after files are removed
		/// </summary>
		public abstract event EventHandler<BufferFilesRemovedEventArgs>? BufferFilesRemoved;

		/// <summary>
		/// Finds a file
		/// </summary>
		/// <param name="position">Position</param>
		/// <param name="checkNestedFiles">true to check nested files</param>
		/// <returns></returns>
		public abstract HexBufferFile? GetFile(HexPosition position, bool checkNestedFiles);

		/// <summary>
		/// Gets a <see cref="HexBufferFile"/> and structure at <paramref name="position"/> or null if
		/// there's no structure
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public FileAndStructure? GetFileAndStructure(HexPosition position) {
			// Don't get the inner-most file since if it doesn't contain any structures,
			// nothing will be returned.
			var file = GetFile(position, checkNestedFiles: false);
			return file?.GetFileAndStructure(position, checkNestedFiles: true);
		}
	}

	/// <summary>
	/// File and structure
	/// </summary>
	public readonly struct FileAndStructure {
		/// <summary>
		/// Gets the file
		/// </summary>
		public HexBufferFile File { get; }

		/// <summary>
		/// Gets the structure
		/// </summary>
		public ComplexData Structure { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="file">File</param>
		/// <param name="structure">Structure</param>
		public FileAndStructure(HexBufferFile file, ComplexData structure) {
			File = file ?? throw new ArgumentNullException(nameof(file));
			Structure = structure ?? throw new ArgumentNullException(nameof(structure));
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Creates <see cref="HexBufferFileService"/> instances
	/// </summary>
	public abstract class HexBufferFileServiceFactory {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexBufferFileServiceFactory() { }

		/// <summary>
		/// Gets or creates a <see cref="HexBufferFileService"/>
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <returns></returns>
		public abstract HexBufferFileService Create(HexBuffer buffer);

		/// <summary>
		/// Raised after a new <see cref="HexBufferFileService"/> is created
		/// </summary>
		public abstract event EventHandler<BufferFileServiceCreatedEventArgs>? BufferFileServiceCreated;
	}

	/// <summary>
	/// <see cref="HexBufferFileService"/> created event args
	/// </summary>
	public sealed class BufferFileServiceCreatedEventArgs : EventArgs {
		/// <summary>
		/// Gets the created instance
		/// </summary>
		public HexBufferFileService BufferFileService { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bufferFileService">Created instance</param>
		public BufferFileServiceCreatedEventArgs(HexBufferFileService bufferFileService) => BufferFileService = bufferFileService ?? throw new ArgumentNullException(nameof(bufferFileService));
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Provides tooltips and references
	/// </summary>
	public abstract class HexFileStructureInfoProvider {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexFileStructureInfoProvider() { }

		/// <summary>
		/// Gets indexes of sub structures or null. The returned array must be sorted. If the array
		/// is empty, every field is a sub structure.
		/// </summary>
		/// <param name="file">File</param>
		/// <param name="structure">Structure</param>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public virtual HexIndexes[]? GetSubStructureIndexes(HexBufferFile file, ComplexData structure, HexPosition position) => null;

		/// <summary>
		/// Returns a tooltip or null
		/// </summary>
		/// <param name="file">File</param>
		/// <param name="structure">Structure</param>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public virtual object? GetToolTip(HexBufferFile file, ComplexData structure, HexPosition position) => null;

		/// <summary>
		/// Returns a reference or null
		/// </summary>
		/// <param name="file">File</param>
		/// <param name="structure">Structure</param>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public virtual object? GetReference(HexBufferFile file, ComplexData structure, HexPosition position) => null;

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <param name="structure">Structure</param>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public virtual HexSpan? GetFieldReferenceSpan(HexBufferFile file, ComplexData structure, HexPosition position) => null;
	}

	/// <summary>
	/// Indexes
	/// </summary>
	public readonly struct HexIndexes {
		/// <summary>
		/// Gets the start index
		/// </summary>
		public int Start { get; }

		/// <summary>
		/// Gets the end index
		/// </summary>
		public int End { get; }

		/// <summary>
		/// true if it's empty
		/// </summary>
		public bool IsEmpty => Start == End;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="start">Start index</param>
		/// <param name="length">Length</param>
		public HexIndexes(int start, int length) {
			if (start < 0)
				throw new ArgumentOutOfRangeException(nameof(start));
			if (length < 0)
				throw new ArgumentOutOfRangeException(nameof(length));
			if (start + length < start)
				throw new ArgumentOutOfRangeException(nameof(length));
			Start = start;
			End = start + length;
		}
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Creates <see cref="HexFileStructureInfoProvider"/> instances. Export an instance with a
	/// <see cref="VSUTIL.NameAttribute"/> and an optional <see cref="VSUTIL.OrderAttribute"/>.
	/// See <see cref="PredefinedHexFileStructureInfoProviderFactoryNames"/>/
	/// </summary>
	public abstract class HexFileStructureInfoProviderFactory {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexFileStructureInfoProviderFactory() { }

		/// <summary>
		/// Creates a <see cref="HexFileStructureInfoProvider"/> or returns null
		/// </summary>
		/// <param name="hexView">Hex view</param>
		/// <returns></returns>
		public abstract HexFileStructureInfoProvider? Create(HexView hexView);
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Buffer file headers iface
	/// </summary>
	public interface IBufferFileHeaders {
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Provides tooltips and references
	/// </summary>
	public abstract class HexFileStructureInfoService {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexFileStructureInfoService() { }

		/// <summary>
		/// Gets indexes of sub structures or null. The returned array must be sorted. If the array
		/// is empty, every field is a sub structure.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexIndexes[]? GetSubStructureIndexes(HexPosition position);

		/// <summary>
		/// Returns a tooltip or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract object? GetToolTip(HexPosition position);

		/// <summary>
		/// Returns a reference or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract object? GetReference(HexPosition position);

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract HexSpan? GetFieldReferenceSpan(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Creates <see cref="HexFileStructureInfoService"/> instances
	/// </summary>
	public abstract class HexFileStructureInfoServiceFactory {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexFileStructureInfoServiceFactory() { }

		/// <summary>
		/// Creates a <see cref="HexFileStructureInfoService"/> or returns an existing one
		/// </summary>
		/// <param name="hexView">Hex view</param>
		/// <returns></returns>
		public abstract HexFileStructureInfoService Create(HexView hexView);
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Provides <see cref="HexBufferFile"/> headers
	/// </summary>
	public abstract class BufferFileHeadersProvider {
		/// <summary>
		/// Constructor
		/// </summary>
		protected BufferFileHeadersProvider() { }

		/// <summary>
		/// Returns headers or null. This method is called after <see cref="StructureProvider.GetHeaders{THeader}"/>
		/// </summary>
		/// <returns></returns>
		public abstract THeader? GetHeaders<THeader>() where THeader : class, IBufferFileHeaders;
	}
}

namespace dnSpy.Contracts.Hex.Files {
	/// <summary>
	/// Creates <see cref="BufferFileHeadersProvider"/>s
	/// </summary>
	public abstract class BufferFileHeadersProviderFactory {
		/// <summary>
		/// Constructor
		/// </summary>
		protected BufferFileHeadersProviderFactory() { }

		/// <summary>
		/// Creates a <see cref="BufferFileHeadersProvider"/> or returns null
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public abstract BufferFileHeadersProvider? Create(HexBufferFile file);
	}
}

namespace dnSpy.Contracts.Hex.Text {
	/// <summary>
	/// Writes text
	/// </summary>
	public abstract class HexTextWriter {
		/// <summary>
		/// Constructor
		/// </summary>
		protected HexTextWriter() { }

		/// <summary>
		/// Writes text
		/// </summary>
		/// <param name="text">Text</param>
		/// <param name="tag">Tag, see <see cref="PredefinedClassifiedTextTags"/></param>
		public abstract void Write(string text, string tag);

		/// <summary>
		/// Writes a space
		/// </summary>
		public void WriteSpace() => Write(" ", PredefinedClassifiedTextTags.Text);

		/// <summary>
		/// Writes a new line
		/// </summary>
		public void WriteLine() => Write(Environment.NewLine, PredefinedClassifiedTextTags.Text);
	}
}

namespace dnSpy.Contracts.Hex.Text {
	/// <summary>
	/// <see cref="HexClassifiedText"/> tags
	/// </summary>
	public static class PredefinedClassifiedTextTags {
		/// <summary>Normal text</summary>
		public const string Text = nameof(Text);
		/// <summary>Error</summary>
		public const string Error = nameof(Error);
		/// <summary>Keyword</summary>
		public const string Keyword = nameof(Keyword);
		/// <summary>Number</summary>
		public const string Number = nameof(Number);
		/// <summary>String</summary>
		public const string String = nameof(String);
		/// <summary>Char</summary>
		public const string Char = nameof(Char);
		/// <summary>Operator</summary>
		public const string Operator = nameof(Operator);
		/// <summary>Punctuation</summary>
		public const string Punctuation = nameof(Punctuation);
		/// <summary>Array name</summary>
		public const string ArrayName = nameof(ArrayName);
		/// <summary>Structure name</summary>
		public const string StructureName = nameof(StructureName);
		/// <summary>Value type</summary>
		public const string ValueType = nameof(ValueType);
		/// <summary>Enum type</summary>
		public const string Enum = nameof(Enum);
		/// <summary>Enum field</summary>
		public const string EnumField = nameof(EnumField);
		/// <summary>Field</summary>
		public const string Field = nameof(Field);
		/// <summary>Path name</summary>
		public const string PathName = nameof(PathName);
		/// <summary>Path separator</summary>
		public const string PathSeparator = nameof(PathSeparator);
		/// <summary>Filename without extension</summary>
		public const string Filename = nameof(Filename);
		/// <summary>Dot between filename and extension</summary>
		public const string FileDot = nameof(FileDot);
		/// <summary>File extension</summary>
		public const string FileExtension = nameof(FileExtension);
		/// <summary>.NET heap name, eg. #GUID</summary>
		public const string DotNetHeapName = nameof(DotNetHeapName);
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// Data directory
	/// </summary>
	public class DataDirectoryData : StructureData {
		const string NAME = "IMAGE_DATA_DIRECTORY";

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public DataDirectoryData(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
			var buffer = span.Buffer;
			var pos = span.Start;
			VirtualAddress = new StructField<RvaData>("VirtualAddress", new RvaData(buffer, pos));
			Size = new StructField<UInt32Data>("Size", new UInt32Data(buffer, pos + 4));
			Fields = new BufferField[] {
				VirtualAddress,
				Size,
			};
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public DataDirectoryData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		/// <summary>IMAGE_DATA_DIRECTORY.VirtualAddress</summary>
		public StructField<RvaData> VirtualAddress { get; }
		/// <summary>IMAGE_DATA_DIRECTORY.Size</summary>
		public StructField<UInt32Data> Size { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// DOS header
	/// </summary>
	public abstract class PeDosHeaderData : StructureData {
		const string NAME = "IMAGE_DOS_HEADER";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PeDosHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>IMAGE_DOS_HEADER.e_magic</summary>
		public abstract StructField<UInt16Data> Magic { get; }
		/// <summary>IMAGE_DOS_HEADER.e_cblp</summary>
		public abstract StructField<UInt16Data> Cblp { get; }
		/// <summary>IMAGE_DOS_HEADER.e_cp</summary>
		public abstract StructField<UInt16Data> Cp { get; }
		/// <summary>IMAGE_DOS_HEADER.e_crlc</summary>
		public abstract StructField<UInt16Data> Crlc { get; }
		/// <summary>IMAGE_DOS_HEADER.e_cparhdr</summary>
		public abstract StructField<UInt16Data> Cparhdr { get; }
		/// <summary>IMAGE_DOS_HEADER.e_minalloc</summary>
		public abstract StructField<UInt16Data> Minalloc { get; }
		/// <summary>IMAGE_DOS_HEADER.e_maxalloc</summary>
		public abstract StructField<UInt16Data> Maxalloc { get; }
		/// <summary>IMAGE_DOS_HEADER.e_ss</summary>
		public abstract StructField<UInt16Data> Ss { get; }
		/// <summary>IMAGE_DOS_HEADER.e_sp</summary>
		public abstract StructField<UInt16Data> Sp { get; }
		/// <summary>IMAGE_DOS_HEADER.e_csum</summary>
		public abstract StructField<UInt16Data> Csum { get; }
		/// <summary>IMAGE_DOS_HEADER.e_ip</summary>
		public abstract StructField<UInt16Data> Ip { get; }
		/// <summary>IMAGE_DOS_HEADER.e_cs</summary>
		public abstract StructField<UInt16Data> Cs { get; }
		/// <summary>IMAGE_DOS_HEADER.e_lfarlc</summary>
		public abstract StructField<UInt16Data> Lfarlc { get; }
		/// <summary>IMAGE_DOS_HEADER.e_ovno</summary>
		public abstract StructField<UInt16Data> Ovno { get; }
		/// <summary>IMAGE_DOS_HEADER.e_res[4]</summary>
		public abstract StructField<ArrayData<UInt16Data>> Res { get; }
		/// <summary>IMAGE_DOS_HEADER.e_oemid</summary>
		public abstract StructField<UInt16Data> Oemid { get; }
		/// <summary>IMAGE_DOS_HEADER.e_oeminfo</summary>
		public abstract StructField<UInt16Data> Oeminfo { get; }
		/// <summary>IMAGE_DOS_HEADER.e_res2[10]</summary>
		public abstract StructField<ArrayData<UInt16Data>> Res2 { get; }
		/// <summary>IMAGE_DOS_HEADER.e_lfanew</summary>
		public abstract StructField<FileOffsetData> Lfanew { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// File header
	/// </summary>
	public abstract class PeFileHeaderData : StructureData {
		const string NAME = "IMAGE_FILE_HEADER";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PeFileHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>IMAGE_FILE_HEADER.Machine</summary>
		public abstract StructField<UInt16EnumData> Machine { get; }
		/// <summary>IMAGE_FILE_HEADER.NumberOfSections</summary>
		public abstract StructField<UInt16Data> NumberOfSections { get; }
		/// <summary>IMAGE_FILE_HEADER.TimeDateStamp</summary>
		public abstract StructField<UnixTime32Data> TimeDateStamp { get; }
		/// <summary>IMAGE_FILE_HEADER.PointerToSymbolTable</summary>
		public abstract StructField<FileOffsetData> PointerToSymbolTable { get; }
		/// <summary>IMAGE_FILE_HEADER.NumberOfSymbols</summary>
		public abstract StructField<UInt32Data> NumberOfSymbols { get; }
		/// <summary>IMAGE_FILE_HEADER.SizeOfOptionalHeader</summary>
		public abstract StructField<UInt16Data> SizeOfOptionalHeader { get; }
		/// <summary>IMAGE_FILE_HEADER.Characteristics</summary>
		public abstract StructField<UInt16FlagsData> Characteristics { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// Detects whether a PE file was loaded by the OS PE loader. Export an instance with
	/// a <see cref="VSUTIL.NameAttribute"/> and an optional <see cref="VSUTIL.OrderAttribute"/>
	/// </summary>
	public abstract class PeFileLayoutProvider {
		/// <summary>
		/// Constructor
		/// </summary>
		protected PeFileLayoutProvider() { }

		/// <summary>
		/// Gets the PE file layout
		/// </summary>
		/// <param name="file">File. This can be a nested file.</param>
		/// <returns></returns>
		public abstract PeFileLayout GetLayout(HexBufferFile file);
	}

	/// <summary>
	/// PE file layout
	/// </summary>
	public enum PeFileLayout {
		/// <summary>
		/// Unknown layout
		/// </summary>
		Unknown,

		/// <summary>
		/// File layout
		/// </summary>
		File,

		/// <summary>
		/// Memory layout, the OS loader has loaded the file into memory
		/// </summary>
		Memory,
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// PE headers
	/// </summary>
	public abstract class PeHeaders : IBufferFileHeaders {
		/// <summary>
		/// Constructor
		/// </summary>
		protected PeHeaders() { }

		/// <summary>
		/// Gets the DOS header
		/// </summary>
		public abstract PeDosHeaderData DosHeader { get; }

		/// <summary>
		/// Gets the file header
		/// </summary>
		public abstract PeFileHeaderData FileHeader { get; }

		/// <summary>
		/// Gets the optional header
		/// </summary>
		public abstract PeOptionalHeaderData OptionalHeader { get; }

		/// <summary>
		/// Gets the sections
		/// </summary>
		public abstract PeSectionsData Sections { get; }

		/// <summary>
		/// true if file layout, false if memory layout
		/// </summary>
		public abstract bool IsFileLayout { get; }

		/// <summary>
		/// Converts <paramref name="rva"/> to a buffer position. This method uses data
		/// from cached section headers.
		/// </summary>
		/// <param name="rva">RVA</param>
		/// <returns></returns>
		public abstract HexPosition RvaToBufferPosition(uint rva);

		/// <summary>
		/// Converts a buffer position to an RVA. If the input is invalid, 0 is returned.
		/// This method uses data from cached section headers.
		/// </summary>
		/// <param name="position">Buffer position</param>
		/// <returns></returns>
		public abstract uint BufferPositionToRva(HexPosition position);

		/// <summary>
		/// Converts a buffer position to a file position in the PE file. If the input is invalid, 0 is returned.
		/// This method uses data from cached section headers.
		/// </summary>
		/// <param name="position">Buffer position</param>
		/// <returns></returns>
		public abstract ulong BufferPositionToFilePosition(HexPosition position);

		/// <summary>
		/// Converts a file position in the PE file to a buffer position. If the input is invalid, 0 is returned.
		/// This method uses data from cached section headers.
		/// </summary>
		/// <param name="position">File position</param>
		/// <returns></returns>
		public abstract HexPosition FilePositionToBufferPosition(ulong position);
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// Optional header
	/// </summary>
	public abstract class PeOptionalHeaderData : StructureData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Structure name</param>
		/// <param name="span">Span</param>
		protected PeOptionalHeaderData(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// true if it's a <see cref="PeOptionalHeader32Data"/>, false if it's a <see cref="PeOptionalHeader64Data"/>
		/// </summary>
		public abstract bool Is32Bit { get; }

		/// <summary>IMAGE_OPTIONAL_HEADER.Magic</summary>
		public abstract StructField<UInt16EnumData> Magic { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MajorLinkerVersion</summary>
		public abstract StructField<ByteData> MajorLinkerVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MinorLinkerVersion</summary>
		public abstract StructField<ByteData> MinorLinkerVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SizeOfCode</summary>
		public abstract StructField<UInt32Data> SizeOfCode { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SizeOfInitializedData</summary>
		public abstract StructField<UInt32Data> SizeOfInitializedData { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SizeOfUninitializedData</summary>
		public abstract StructField<UInt32Data> SizeOfUninitializedData { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.AddressOfEntryPoint</summary>
		public abstract StructField<RvaData> AddressOfEntryPoint { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.BaseOfCode</summary>
		public abstract StructField<RvaData> BaseOfCode { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SectionAlignment</summary>
		public abstract StructField<UInt32Data> SectionAlignment { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.FileAlignment</summary>
		public abstract StructField<UInt32Data> FileAlignment { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MajorOperatingSystemVersion</summary>
		public abstract StructField<UInt16Data> MajorOperatingSystemVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MinorOperatingSystemVersion</summary>
		public abstract StructField<UInt16Data> MinorOperatingSystemVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MajorImageVersion</summary>
		public abstract StructField<UInt16Data> MajorImageVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MinorImageVersion</summary>
		public abstract StructField<UInt16Data> MinorImageVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MajorSubsystemVersion</summary>
		public abstract StructField<UInt16Data> MajorSubsystemVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.MinorSubsystemVersion</summary>
		public abstract StructField<UInt16Data> MinorSubsystemVersion { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.Win32VersionValue</summary>
		public abstract StructField<UInt32Data> Win32VersionValue { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SizeOfImage</summary>
		public abstract StructField<UInt32Data> SizeOfImage { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.SizeOfHeaders</summary>
		public abstract StructField<UInt32Data> SizeOfHeaders { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.CheckSum</summary>
		public abstract StructField<UInt32Data> CheckSum { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.Subsystem</summary>
		public abstract StructField<UInt16EnumData> Subsystem { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.DllCharacteristics</summary>
		public abstract StructField<UInt16FlagsData> DllCharacteristics { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.LoaderFlags</summary>
		public abstract StructField<UInt32Data> LoaderFlags { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.NumberOfRvaAndSizes</summary>
		public abstract StructField<UInt32Data> NumberOfRvaAndSizes { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER.DataDirectory</summary>
		public abstract StructField<ArrayData<DataDirectoryData>> DataDirectory { get; }
	}

	/// <summary>
	/// 32-bit optional header
	/// </summary>
	public abstract class PeOptionalHeader32Data : PeOptionalHeaderData {
		const string NAME = "IMAGE_OPTIONAL_HEADER32";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PeOptionalHeader32Data(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>
		/// This is true, since it's a 32-bit optional header
		/// </summary>
		public sealed override bool Is32Bit => true;

		/// <summary>IMAGE_OPTIONAL_HEADER32.BaseOfData</summary>
		public abstract StructField<RvaData> BaseOfData { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER32.ImageBase</summary>
		public abstract StructField<UInt32Data> ImageBase { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER32.SizeOfStackReserve</summary>
		public abstract StructField<UInt32Data> SizeOfStackReserve { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER32.SizeOfStackCommit</summary>
		public abstract StructField<UInt32Data> SizeOfStackCommit { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER32.SizeOfHeapReserve</summary>
		public abstract StructField<UInt32Data> SizeOfHeapReserve { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER32.SizeOfHeapCommit</summary>
		public abstract StructField<UInt32Data> SizeOfHeapCommit { get; }
	}

	/// <summary>
	/// 64-bit optional header
	/// </summary>
	public abstract class PeOptionalHeader64Data : PeOptionalHeaderData {
		const string NAME = "IMAGE_OPTIONAL_HEADER64";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PeOptionalHeader64Data(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>
		/// This is false, since it's a 64-bit optional header
		/// </summary>
		public sealed override bool Is32Bit => false;

		/// <summary>IMAGE_OPTIONAL_HEADER64.ImageBase</summary>
		public abstract StructField<UInt64Data> ImageBase { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER64.SizeOfStackReserve</summary>
		public abstract StructField<UInt64Data> SizeOfStackReserve { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER64.SizeOfStackCommit</summary>
		public abstract StructField<UInt64Data> SizeOfStackCommit { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER64.SizeOfHeapReserve</summary>
		public abstract StructField<UInt64Data> SizeOfHeapReserve { get; }
		/// <summary>IMAGE_OPTIONAL_HEADER64.SizeOfHeapCommit</summary>
		public abstract StructField<UInt64Data> SizeOfHeapCommit { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// Sections array
	/// </summary>
	public class PeSectionsData : ArrayData<PeSectionData> {
		const string NAME = "Sections";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		/// <param name="fields">Array elements</param>
		public PeSectionsData(HexBufferSpan span, ArrayField<PeSectionData>[] fields)
			: base(NAME, span, fields) {
		}
	}

	/// <summary>
	/// Section header
	/// </summary>
	public abstract class PeSectionData : StructureData {
		const string NAME = "IMAGE_SECTION_HEADER";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PeSectionData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>IMAGE_SECTION_HEADER.Name</summary>
		public abstract StructField<StringData> SectionName { get; }
		/// <summary>IMAGE_SECTION_HEADER.VirtualSize</summary>
		public abstract StructField<UInt32Data> VirtualSize { get; }
		/// <summary>IMAGE_SECTION_HEADER.VirtualAddress</summary>
		public abstract StructField<RvaData> VirtualAddress { get; }
		/// <summary>IMAGE_SECTION_HEADER.SizeOfRawData</summary>
		public abstract StructField<UInt32Data> SizeOfRawData { get; }
		/// <summary>IMAGE_SECTION_HEADER.PointerToRawData</summary>
		public abstract StructField<FileOffsetData> PointerToRawData { get; }
		/// <summary>IMAGE_SECTION_HEADER.PointerToRelocations</summary>
		public abstract StructField<FileOffsetData> PointerToRelocations { get; }
		/// <summary>IMAGE_SECTION_HEADER.PointerToLinenumbers</summary>
		public abstract StructField<FileOffsetData> PointerToLinenumbers { get; }
		/// <summary>IMAGE_SECTION_HEADER.NumberOfRelocations</summary>
		public abstract StructField<UInt16Data> NumberOfRelocations { get; }
		/// <summary>IMAGE_SECTION_HEADER.NumberOfLinenumbers</summary>
		public abstract StructField<UInt16Data> NumberOfLinenumbers { get; }
		/// <summary>IMAGE_SECTION_HEADER.Characteristics</summary>
		public abstract StructField<UInt32FlagsData> Characteristics { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// Predefined PE <see cref="BufferData"/> ids
	/// </summary>
	public static class PredefinedPeDataIds {
		/// <summary><see cref="PeDosHeaderData"/></summary>
		public const string PeDosHeader = nameof(PeDosHeader);

		/// <summary><see cref="PeFileHeaderData"/></summary>
		public const string PeFileHeader = nameof(PeFileHeader);

		/// <summary><see cref="PeOptionalHeaderData"/></summary>
		public const string PeOptionalHeader = nameof(PeOptionalHeader);

		/// <summary><see cref="PeSectionsData"/></summary>
		public const string PeSections = nameof(PeSections);
	}
}

namespace dnSpy.Contracts.Hex.Files.PE {
	/// <summary>
	/// 32-bit Unix (epoch) time
	/// </summary>
	public class UnixTime32Data : UInt32Data {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public UnixTime32Data(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public UnixTime32Data(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Reads the value as a <see cref="DateTime"/>
		/// </summary>
		/// <returns></returns>
		public DateTime ReadDateTime() => Epoch.AddSeconds(ReadValue());

		static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			formatter.WriteUInt32(ReadValue());
			formatter.WriteSpace();
			formatter.Write("(", PredefinedClassifiedTextTags.Punctuation);
			formatter.Write(ReadDateTime().ToLocalTime().ToString(CultureInfo.CurrentCulture.DateTimeFormat), PredefinedClassifiedTextTags.Text);
			formatter.Write(")", PredefinedClassifiedTextTags.Punctuation);
		}
	}

	/// <summary>
	/// RVA data
	/// </summary>
	public class RvaData : UInt32Data {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public RvaData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public RvaData(HexBuffer buffer, HexPosition position)
			: base(buffer, position) {
		}

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var peHeaders = file.GetHeaders<PeHeaders>();
			if (peHeaders is null)
				return null;
			var rva = ReadValue();
			if (rva == 0)
				return null;
			return new HexSpan(peHeaders.RvaToBufferPosition(rva), 0);
		}
	}

	/// <summary>
	/// 32-bit file offset
	/// </summary>
	public class FileOffsetData : UInt32Data {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public FileOffsetData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public FileOffsetData(HexBuffer buffer, HexPosition position)
			: base(buffer, position) {
		}

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var offset = ReadValue();
			if (offset == 0)
				return null;
			var pos = file.GetHeaders<PeHeaders>()?.FilePositionToBufferPosition(offset) ?? HexPosition.Min(HexPosition.MaxEndPosition - 1, file.Span.Start + offset);
			return new HexSpan(pos, 0);
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// 7-bit encoded integer
	/// </summary>
	public sealed class Bit7EncodedInt32Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span of data</param>
		public Bit7EncodedInt32Data(HexBufferSpan span)
			: base(span) {
			if (span.IsEmpty || span.Length > 5)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var pos = Span.Span.Start;
			var value = Utils.Read7BitEncodedInt32(Span.Buffer, ref pos);
			if (value is null)
				formatter.WriteUnknownValue();
			else
				formatter.WriteInt32(value.Value);
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// 7-bit encoded string (UTF-8)
	/// </summary>
	public sealed class Bit7EncodedStringData : StructureData {
		const string NAME = "Bit7EncString";

		/// <summary>
		/// Gets the length
		/// </summary>
		public StructField<Bit7EncodedInt32Data> Length { get; }

		/// <summary>
		/// Gets the string data
		/// </summary>
		public StructField<StringData> String { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="lengthSpan">Span of length</param>
		/// <param name="stringSpan">Span of string data</param>
		/// <param name="encoding">Encoding</param>
		public Bit7EncodedStringData(HexBuffer buffer, HexSpan lengthSpan, HexSpan stringSpan, Encoding encoding)
			: base(NAME, new HexBufferSpan(buffer, HexSpan.FromBounds(lengthSpan.Start, stringSpan.End))) {
			if (lengthSpan.End != stringSpan.Start)
				throw new ArgumentOutOfRangeException(nameof(stringSpan));
			Length = new StructField<Bit7EncodedInt32Data>("Length", new Bit7EncodedInt32Data(new HexBufferSpan(buffer, lengthSpan)));
			String = new StructField<StringData>("String", new StringData(new HexBufferSpan(buffer, stringSpan), encoding));
			Fields = new BufferField[] {
				Length,
				String,
			};
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Compressed integer stored in #Blob and #US heaps
	/// </summary>
	public sealed class BlobEncodedUInt32Data : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span of data</param>
		public BlobEncodedUInt32Data(HexBufferSpan span)
			: base(span) {
			if (span.IsEmpty || span.Length > 5)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var pos = Span.Span.Start;
			var value = Utils.ReadCompressedUInt32(Span.Buffer, ref pos);
			if (pos > Span.Span.End)
				formatter.WriteUnknownValue();
			else
				formatter.WriteUInt32(value);
		}
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Contains all possible coded token classes
	/// </summary>
	public sealed class CodedToken {
		/// <summary>TypeDefOrRef coded token</summary>
		public static readonly CodedToken TypeDefOrRef = new CodedToken(2, new Table[3] {
			Table.TypeDef, Table.TypeRef, Table.TypeSpec,
		});

		/// <summary>HasConstant coded token</summary>
		public static readonly CodedToken HasConstant = new CodedToken(2, new Table[3] {
			Table.Field, Table.Param, Table.Property,
		});

		/// <summary>HasCustomAttribute coded token</summary>
		public static readonly CodedToken HasCustomAttribute = new CodedToken(5, new Table[24] {
			Table.Method, Table.Field, Table.TypeRef, Table.TypeDef,
			Table.Param, Table.InterfaceImpl, Table.MemberRef, Table.Module,
			Table.DeclSecurity, Table.Property, Table.Event, Table.StandAloneSig,
			Table.ModuleRef, Table.TypeSpec, Table.Assembly, Table.AssemblyRef,
			Table.File, Table.ExportedType, Table.ManifestResource, Table.GenericParam,
			Table.GenericParamConstraint, Table.MethodSpec, 0, 0,
		});

		/// <summary>HasFieldMarshal coded token</summary>
		public static readonly CodedToken HasFieldMarshal = new CodedToken(1, new Table[2] {
			Table.Field, Table.Param,
		});

		/// <summary>HasDeclSecurity coded token</summary>
		public static readonly CodedToken HasDeclSecurity = new CodedToken(2, new Table[3] {
			Table.TypeDef, Table.Method, Table.Assembly,
		});

		/// <summary>MemberRefParent coded token</summary>
		public static readonly CodedToken MemberRefParent = new CodedToken(3, new Table[5] {
			Table.TypeDef, Table.TypeRef, Table.ModuleRef, Table.Method,
			Table.TypeSpec,
		});

		/// <summary>HasSemantic coded token</summary>
		public static readonly CodedToken HasSemantic = new CodedToken(1, new Table[2] {
			Table.Event, Table.Property,
		});

		/// <summary>MethodDefOrRef coded token</summary>
		public static readonly CodedToken MethodDefOrRef = new CodedToken(1, new Table[2] {
			Table.Method, Table.MemberRef,
		});

		/// <summary>MemberForwarded coded token</summary>
		public static readonly CodedToken MemberForwarded = new CodedToken(1, new Table[2] {
			Table.Field, Table.Method,
		});

		/// <summary>Implementation coded token</summary>
		public static readonly CodedToken Implementation = new CodedToken(2, new Table[3] {
			Table.File, Table.AssemblyRef, Table.ExportedType,
		});

		/// <summary>CustomAttributeType coded token</summary>
		public static readonly CodedToken CustomAttributeType = new CodedToken(3, new Table[5] {
			0, 0, Table.Method, Table.MemberRef, 0,
		});

		/// <summary>ResolutionScope coded token</summary>
		public static readonly CodedToken ResolutionScope = new CodedToken(2, new Table[4] {
			Table.Module, Table.ModuleRef, Table.AssemblyRef, Table.TypeRef,
		});

		/// <summary>TypeOrMethodDef coded token</summary>
		public static readonly CodedToken TypeOrMethodDef = new CodedToken(1, new Table[2] {
			Table.TypeDef, Table.Method,
		});

		/// <summary>HasCustomDebugInformation coded token</summary>
		public static readonly CodedToken HasCustomDebugInformation = new CodedToken(5, new Table[27] {
			Table.Method, Table.Field, Table.TypeRef, Table.TypeDef,
			Table.Param, Table.InterfaceImpl, Table.MemberRef, Table.Module,
			Table.DeclSecurity, Table.Property, Table.Event, Table.StandAloneSig,
			Table.ModuleRef, Table.TypeSpec, Table.Assembly, Table.AssemblyRef,
			Table.File, Table.ExportedType, Table.ManifestResource, Table.GenericParam,
			Table.GenericParamConstraint, Table.MethodSpec, Table.Document, Table.LocalScope,
			Table.LocalVariable, Table.LocalConstant, Table.ImportScope,
		});

		readonly int mask;

		/// <summary>
		/// Returns all types of tables
		/// </summary>
		public ReadOnlyCollection<Table> TableTypes { get; }

		/// <summary>
		/// Returns the number of bits that is used to encode table type
		/// </summary>
		public int Bits { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="bits">Number of bits used to encode token type</param>
		/// <param name="tableTypes">All table types</param>
		public CodedToken(int bits, Table[] tableTypes) {
			if (tableTypes is null)
				throw new ArgumentNullException(nameof(tableTypes));
			Bits = bits;
			mask = (1 << bits) - 1;
			TableTypes = new ReadOnlyCollection<Table>(tableTypes);
		}

		/// <summary>
		/// Encodes a token
		/// </summary>
		/// <param name="token">The token</param>
		/// <returns>Coded token</returns>
		/// <seealso cref="Encode(MDToken,out uint)"/>
		public uint Encode(MDToken token) => Encode(token.Raw);

		/// <summary>
		/// Encodes a token
		/// </summary>
		/// <param name="token">The token</param>
		/// <returns>Coded token</returns>
		/// <seealso cref="Encode(uint,out uint)"/>
		public uint Encode(uint token) {
			Encode(token, out uint codedToken);
			return codedToken;
		}

		/// <summary>
		/// Encodes a token
		/// </summary>
		/// <param name="token">The token</param>
		/// <param name="codedToken">Coded token</param>
		/// <returns><c>true</c> if successful</returns>
		public bool Encode(MDToken token, out uint codedToken) => Encode(token.Raw, out codedToken);

		/// <summary>
		/// Encodes a token
		/// </summary>
		/// <param name="token">The token</param>
		/// <param name="codedToken">Coded token</param>
		/// <returns><c>true</c> if successful</returns>
		public bool Encode(uint token, out uint codedToken) {
			int index = TableTypes.IndexOf(MDToken.ToTable(token));
			if (index < 0) {
				codedToken = uint.MaxValue;
				return false;
			}
			// This shift can never overflow a uint since bits < 8 (it's at most 5), and
			// ToRid() returns an integer <= 0x00FFFFFF.
			codedToken = (MDToken.ToRID(token) << Bits) | (uint)index;
			return true;
		}

		/// <summary>
		/// Decodes a coded token
		/// </summary>
		/// <param name="codedToken">The coded token</param>
		/// <returns>Decoded token or 0 on failure</returns>
		/// <seealso cref="Decode(uint,out MDToken)"/>
		public MDToken Decode2(uint codedToken) {
			Decode(codedToken, out uint token);
			return new MDToken(token);
		}

		/// <summary>
		/// Decodes a coded token
		/// </summary>
		/// <param name="codedToken">The coded token</param>
		/// <returns>Decoded token or 0 on failure</returns>
		/// <seealso cref="Decode(uint,out uint)"/>
		public uint Decode(uint codedToken) {
			Decode(codedToken, out uint token);
			return token;
		}

		/// <summary>
		/// Decodes a coded token
		/// </summary>
		/// <param name="codedToken">The coded token</param>
		/// <param name="token">Decoded token</param>
		/// <returns><c>true</c> if successful</returns>
		public bool Decode(uint codedToken, out MDToken token) {
			bool result = Decode(codedToken, out uint decodedToken);
			token = new MDToken(decodedToken);
			return result;
		}

		/// <summary>
		/// Decodes a coded token
		/// </summary>
		/// <param name="codedToken">The coded token</param>
		/// <param name="token">Decoded token</param>
		/// <returns><c>true</c> if successful</returns>
		public bool Decode(uint codedToken, out uint token) {
			uint rid = codedToken >> Bits;
			int index = (int)(codedToken & mask);
			if (rid > MDToken.RID_MAX || index >= TableTypes.Count) {
				token = 0;
				return false;
			}

			token = ((uint)TableTypes[index] << MDToken.TABLE_SHIFT) | rid;
			return true;
		}
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Info about one column in a MD table
	/// </summary>
	public sealed class ColumnInfo {
		/// <summary>
		/// Gets the column index
		/// </summary>
		public int Index { get; }

		/// <summary>
		/// Returns the column offset within the table row
		/// </summary>
		public int Offset { get; }

		/// <summary>
		/// Returns the column size
		/// </summary>
		public int Size { get; }

		/// <summary>
		/// Returns the column name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Returns the ColumnSize enum value
		/// </summary>
		public ColumnSize ColumnSize { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="index">Column index</param>
		/// <param name="name">The column name</param>
		/// <param name="columnSize">Column size</param>
		/// <param name="offset">Offset of column</param>
		/// <param name="size">Size of column</param>
		public ColumnInfo(int index, string name, ColumnSize columnSize, int offset = 0, int size = 0) {
			if (index < 0)
				throw new ArgumentOutOfRangeException(nameof(index));
			if (offset < 0)
				throw new ArgumentOutOfRangeException(nameof(offset));
			if (size < 0)
				throw new ArgumentOutOfRangeException(nameof(size));
			Index = index;
			Name = name ?? throw new ArgumentNullException(nameof(name));
			ColumnSize = columnSize;
			Offset = offset;
			Size = size;
		}
	}
}

// from dnlib

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// MD table column size
	/// </summary>
	public enum ColumnSize : byte {
		/// <summary>RID into Module table</summary>
		Module,
		/// <summary>RID into TypeRef table</summary>
		TypeRef,
		/// <summary>RID into TypeDef table</summary>
		TypeDef,
		/// <summary>RID into FieldPtr table</summary>
		FieldPtr,
		/// <summary>RID into Field table</summary>
		Field,
		/// <summary>RID into MethodPtr table</summary>
		MethodPtr,
		/// <summary>RID into Method table</summary>
		Method,
		/// <summary>RID into ParamPtr table</summary>
		ParamPtr,
		/// <summary>RID into Param table</summary>
		Param,
		/// <summary>RID into InterfaceImpl table</summary>
		InterfaceImpl,
		/// <summary>RID into MemberRef table</summary>
		MemberRef,
		/// <summary>RID into Constant table</summary>
		Constant,
		/// <summary>RID into CustomAttribute table</summary>
		CustomAttribute,
		/// <summary>RID into FieldMarshal table</summary>
		FieldMarshal,
		/// <summary>RID into DeclSecurity table</summary>
		DeclSecurity,
		/// <summary>RID into ClassLayout table</summary>
		ClassLayout,
		/// <summary>RID into FieldLayout table</summary>
		FieldLayout,
		/// <summary>RID into StandAloneSig table</summary>
		StandAloneSig,
		/// <summary>RID into EventMap table</summary>
		EventMap,
		/// <summary>RID into EventPtr table</summary>
		EventPtr,
		/// <summary>RID into Event table</summary>
		Event,
		/// <summary>RID into PropertyMap table</summary>
		PropertyMap,
		/// <summary>RID into PropertyPtr table</summary>
		PropertyPtr,
		/// <summary>RID into Property table</summary>
		Property,
		/// <summary>RID into MethodSemantics table</summary>
		MethodSemantics,
		/// <summary>RID into MethodImpl table</summary>
		MethodImpl,
		/// <summary>RID into ModuleRef table</summary>
		ModuleRef,
		/// <summary>RID into TypeSpec table</summary>
		TypeSpec,
		/// <summary>RID into ImplMap table</summary>
		ImplMap,
		/// <summary>RID into FieldRVA table</summary>
		FieldRVA,
		/// <summary>RID into ENCLog table</summary>
		ENCLog,
		/// <summary>RID into ENCMap table</summary>
		ENCMap,
		/// <summary>RID into Assembly table</summary>
		Assembly,
		/// <summary>RID into AssemblyProcessor table</summary>
		AssemblyProcessor,
		/// <summary>RID into AssemblyOS table</summary>
		AssemblyOS,
		/// <summary>RID into AssemblyRef table</summary>
		AssemblyRef,
		/// <summary>RID into AssemblyRefProcessor table</summary>
		AssemblyRefProcessor,
		/// <summary>RID into AssemblyRefOS table</summary>
		AssemblyRefOS,
		/// <summary>RID into File table</summary>
		File,
		/// <summary>RID into ExportedType table</summary>
		ExportedType,
		/// <summary>RID into ManifestResource table</summary>
		ManifestResource,
		/// <summary>RID into NestedClass table</summary>
		NestedClass,
		/// <summary>RID into GenericParam table</summary>
		GenericParam,
		/// <summary>RID into MethodSpec table</summary>
		MethodSpec,
		/// <summary>RID into GenericParamConstraint table</summary>
		GenericParamConstraint,
		/// <summary>RID into Document table</summary>
		Document = 0x30,
		/// <summary>RID into MethodDebugInformation table</summary>
		MethodDebugInformation,
		/// <summary>RID into LocalScope table</summary>
		LocalScope,
		/// <summary>RID into LocalVariable table</summary>
		LocalVariable,
		/// <summary>RID into LocalConstant table</summary>
		LocalConstant,
		/// <summary>RID into ImportScope table</summary>
		ImportScope,
		/// <summary>RID into StateMachineMethod table</summary>
		StateMachineMethod,
		/// <summary>RID into CustomDebugInformation table</summary>
		CustomDebugInformation,
		/// <summary>8-bit byte</summary>
		Byte = 0x40,
		/// <summary>16-bit signed int</summary>
		Int16,
		/// <summary>16-bit unsigned int</summary>
		UInt16,
		/// <summary>32-bit signed int</summary>
		Int32,
		/// <summary>32-bit unsigned int</summary>
		UInt32,
		/// <summary>Index into #Strings stream</summary>
		Strings,
		/// <summary>Index into #GUID stream</summary>
		GUID,
		/// <summary>Index into #Blob stream</summary>
		Blob,
		/// <summary>TypeDefOrRef encoded token</summary>
		TypeDefOrRef,
		/// <summary>HasConstant encoded token</summary>
		HasConstant,
		/// <summary>HasCustomAttribute encoded token</summary>
		HasCustomAttribute,
		/// <summary>HasFieldMarshal encoded token</summary>
		HasFieldMarshal,
		/// <summary>HasDeclSecurity encoded token</summary>
		HasDeclSecurity,
		/// <summary>MemberRefParent encoded token</summary>
		MemberRefParent,
		/// <summary>HasSemantic encoded token</summary>
		HasSemantic,
		/// <summary>MethodDefOrRef encoded token</summary>
		MethodDefOrRef,
		/// <summary>MemberForwarded encoded token</summary>
		MemberForwarded,
		/// <summary>Implementation encoded token</summary>
		Implementation,
		/// <summary>CustomAttributeType encoded token</summary>
		CustomAttributeType,
		/// <summary>ResolutionScope encoded token</summary>
		ResolutionScope,
		/// <summary>TypeOrMethodDef encoded token</summary>
		TypeOrMethodDef,
		/// <summary>HasCustomDebugInformation encoded token</summary>
		HasCustomDebugInformation,
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// COR20 header
	/// </summary>
	public abstract class DotNetCor20Data : StructureData {
		const string NAME = "IMAGE_COR20_HEADER";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected DotNetCor20Data(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>IMAGE_COR20_HEADER.cb</summary>
		public abstract StructField<UInt32Data> Cb { get; }
		/// <summary>IMAGE_COR20_HEADER.MajorRuntimeVersion</summary>
		public abstract StructField<UInt16Data> MajorRuntimeVersion { get; }
		/// <summary>IMAGE_COR20_HEADER.MinorRuntimeVersion</summary>
		public abstract StructField<UInt16Data> MinorRuntimeVersion { get; }
		/// <summary>IMAGE_COR20_HEADER.MetaData</summary>
		public abstract StructField<DataDirectoryData> Metadata { get; }
		/// <summary>IMAGE_COR20_HEADER.Flags</summary>
		public abstract StructField<UInt32FlagsData> Flags { get; }
		/// <summary>IMAGE_COR20_HEADER.EntryPointToken / IMAGE_COR20_HEADER.EntryPointRVA</summary>
		public abstract StructField<UInt32Data> EntryPointTokenOrRVA { get; }
		/// <summary>IMAGE_COR20_HEADER.Resources</summary>
		public abstract StructField<DataDirectoryData> Resources { get; }
		/// <summary>IMAGE_COR20_HEADER.StrongNameSignature</summary>
		public abstract StructField<DataDirectoryData> StrongNameSignature { get; }
		/// <summary>IMAGE_COR20_HEADER.CodeManagerTable</summary>
		public abstract StructField<DataDirectoryData> CodeManagerTable { get; }
		/// <summary>IMAGE_COR20_HEADER.VTableFixups</summary>
		public abstract StructField<DataDirectoryData> VTableFixups { get; }
		/// <summary>IMAGE_COR20_HEADER.ExportAddressTableJumps</summary>
		public abstract StructField<DataDirectoryData> ExportAddressTableJumps { get; }
		/// <summary>IMAGE_COR20_HEADER.ManagedNativeHeader</summary>
		public abstract StructField<DataDirectoryData> ManagedNativeHeader { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET embedded resource
	/// </summary>
	public abstract class DotNetEmbeddedResource : StructureData {
		const string NAME = "DotNetResource";

		/// <summary>
		/// Gets the owner <see cref="DotNetResourceProvider"/> instance
		/// </summary>
		public DotNetResourceProvider ResourceProvider { get; }

		/// <summary>
		/// Gets the token
		/// </summary>
		public MDToken Token { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="span">Span</param>
		/// <param name="token">Token</param>
		protected DotNetEmbeddedResource(DotNetResourceProvider resourceProvider, HexBufferSpan span, uint token)
			: base(NAME, span) {
			ResourceProvider = resourceProvider ?? throw new ArgumentNullException(nameof(resourceProvider));
			Token = new MDToken(token);
		}

		/// <summary>
		/// Gets the size of the resource
		/// </summary>
		public abstract StructField<UInt32Data> Size { get; }

		/// <summary>
		/// Gets the resource content
		/// </summary>
		public abstract StructField<VirtualArrayData<ByteData>> Content { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET headers, present if the COR20 header exists in a PE file. The .NET metadata could still be null.
	/// </summary>
	public abstract class DotNetHeaders : IBufferFileHeaders {
		/// <summary>
		/// Constructor
		/// </summary>
		protected DotNetHeaders() { }

		/// <summary>
		/// Gets the PE headers
		/// </summary>
		public abstract PeHeaders PeHeaders { get; }

		/// <summary>
		/// Gets the COR20 header
		/// </summary>
		public abstract DotNetCor20Data Cor20 { get; }

		/// <summary>
		/// Gets the .NET metadata-only headers or null if none
		/// </summary>
		public abstract DotNetMetadataHeaders? MetadataHeaders { get; }

		/// <summary>
		/// Gets the strong name signature or null if none
		/// </summary>
		public abstract VirtualArrayData<ByteData>? StrongNameSignature { get; }

		/// <summary>
		/// Gets the method provider
		/// </summary>
		public abstract DotNetMethodProvider MethodProvider { get; }

		/// <summary>
		/// Gets the .NET resource provider
		/// </summary>
		public abstract DotNetResourceProvider ResourceProvider { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// A .NET heap
	/// </summary>
	public abstract class DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		/// <param name="heapKind">Heap kind</param>
		protected DotNetHeap(HexBufferSpan span, DotNetHeapKind heapKind) {
			if (span.IsDefault)
				throw new ArgumentException();
			Span = span;
			HeapKind = heapKind;
		}

		/// <summary>
		/// Gets the heap span
		/// </summary>
		public HexBufferSpan Span { get; }

		/// <summary>
		/// Gets the heap kind
		/// </summary>
		public DotNetHeapKind HeapKind { get; }

		/// <summary>
		/// Gets the metadata headers
		/// </summary>
		public abstract DotNetMetadataHeaders Metadata { get; }

		/// <summary>
		/// Gets a structure or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public virtual ComplexData? GetStructure(HexPosition position) => null;

		/// <summary>
		/// Checks whether <paramref name="offset"/> is valid. Note that some heaps
		/// treat <paramref name="offset"/> as an index, eg. <see cref="GUIDHeap"/>.
		/// </summary>
		/// <param name="offset">Offset (or index if #GUID heap)</param>
		/// <returns></returns>
		public virtual bool IsValidOffset(uint offset) => offset == 0 || offset < Span.Length;

		/// <summary>
		/// Reads a compressed <see cref="uint"/> and increments <paramref name="position"/>
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		protected int? ReadCompressedUInt32(ref HexPosition position) {
			if (!Span.Contains(position))
				return null;
			var res = Utils.ReadCompressedUInt32(Span.Buffer, ref position);
			if (position > Span.Span.End)
				return null;
			return (int)res;
		}
	}

	/// <summary>
	/// .NET tables (#~ or #-) heap
	/// </summary>
	public abstract class TablesHeap : DotNetHeap {
		/// <summary>
		/// Gets the metadata type
		/// </summary>
		public TablesHeapType TablesHeapType { get; }

		/// <summary>
		/// Gets all metadata table infos
		/// </summary>
		public abstract ReadOnlyCollection<MDTable> MDTables { get; }

		/// <summary>
		/// Span of header
		/// </summary>
		public abstract HexSpan HeaderSpan { get; }

		/// <summary>
		/// Span of all tables
		/// </summary>
		public abstract HexSpan TablesSpan { get; }

		/// <summary>
		/// Gets the header
		/// </summary>
		public abstract TablesHeaderData Header { get; }

		/// <summary>
		/// Gets the major version, this value is cached
		/// </summary>
		public abstract byte MajorVersion { get; }

		/// <summary>
		/// Gets the minor version, this value is cached
		/// </summary>
		public abstract byte MinorVersion { get; }

		/// <summary>
		/// Gets the flags, this value is cached
		/// </summary>
		public abstract MDStreamFlags Flags { get; }

		/// <summary>
		/// Gets the valid mask, this value is cached
		/// </summary>
		public abstract ulong ValidMask { get; }

		/// <summary>
		/// Gets the sorted mask, this value is cached
		/// </summary>
		public abstract ulong SortedMask { get; }

		/// <summary>
		/// All columns that can be 2 or 4 bytes are forced to be 4 bytes.
		/// </summary>
		public abstract bool ForceAllBigColumns { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		/// <param name="tablesHeapType">Tables heap type</param>
		protected TablesHeap(HexBufferSpan span, TablesHeapType tablesHeapType)
			: base(span, DotNetHeapKind.Tables) => TablesHeapType = tablesHeapType;

		/// <summary>
		/// Gets a record or null if <paramref name="token"/> is invalid
		/// </summary>
		/// <param name="token">Token</param>
		/// <returns></returns>
		public TableRecordData? GetRecord(uint token) => GetRecord(new MDToken(token));

		/// <summary>
		/// Gets a record or null if <paramref name="token"/> is invalid
		/// </summary>
		/// <param name="token">Token</param>
		/// <returns></returns>
		public abstract TableRecordData? GetRecord(MDToken token);
	}

	/// <summary>
	/// .NET #Strings heap
	/// </summary>
	public abstract class StringsHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected StringsHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.Strings) {
		}

		/// <summary>
		/// Gets the span of the string, not including the terminating zero byte.
		/// Returns an empty span if <paramref name="offset"/> is invalid.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public HexBufferSpan GetStringSpan(uint offset) => GetStringSpan(offset, int.MaxValue);

		/// <summary>
		/// Gets the span of the string, not including the terminating zero byte.
		/// Returns an empty span if <paramref name="offset"/> is invalid.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <param name="maxByteLength">Maximum number of bytes to read</param>
		/// <returns></returns>
		public HexBufferSpan GetStringSpan(uint offset, int maxByteLength) {
			var start = Span.Span.Start + offset;
			var pos = start;
			var buffer = Span.Buffer;
			var end = HexPosition.Min(Span.Span.End, start + maxByteLength);
			while (pos < end && buffer.ReadByte(pos) != 0)
				pos++;
			if (start <= pos)
				return new HexBufferSpan(buffer, HexSpan.FromBounds(start, pos));
			return new HexBufferSpan(buffer, Span.Span.Start, 0);
		}

		/// <summary>
		/// Reads string data which should be a UTF-8 encoded string. The array doesn't include the terminating zero.
		/// Returns an empty array if <paramref name="offset"/> is invalid
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public byte[] ReadBytes(uint offset) => ReadBytes(offset, int.MaxValue);

		/// <summary>
		/// Reads string data which should be a UTF-8 encoded string. The array doesn't include the terminating zero.
		/// Returns an empty array if <paramref name="offset"/> is invalid
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <param name="maxByteLength">Maximum number of bytes to read</param>
		/// <returns></returns>
		public byte[] ReadBytes(uint offset, int maxByteLength) => GetStringSpan(offset, maxByteLength).GetData();

		/// <summary>
		/// Reads a string. Returns an empty string if <paramref name="offset"/> is invalid
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public string Read(uint offset) => Read(offset, int.MaxValue);

		/// <summary>
		/// Reads a string. Returns an empty string if <paramref name="offset"/> is invalid
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <param name="maxByteLength">Maximum number of bytes to read</param>
		/// <returns></returns>
		public string Read(uint offset, int maxByteLength) => Encoding.UTF8.GetString(ReadBytes(offset, maxByteLength));
	}

	/// <summary>
	/// .NET #US heap
	/// </summary>
	public abstract class USHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected USHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.US) {
		}

		/// <summary>
		/// Returns the span of the string data or an empty span if <paramref name="offset"/> is 0 or invalid.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public HexBufferSpan GetStringSpan(uint offset) {
			// The CLR assumes offset 0 contains byte 0x00
			if (offset == 0 || !IsValidOffset(offset))
				return new HexBufferSpan(Span.Start, 0);
			var pos = Span.Start.Position + offset;
			int length = ReadCompressedUInt32(ref pos) ?? -1;
			if (length < 0)
				return new HexBufferSpan(Span.Start, 0);
			if (pos + length > Span.End.Position)
				return new HexBufferSpan(Span.Start, 0);
			return new HexBufferSpan(Span.Buffer, new HexSpan(pos, (ulong)length));
		}

		/// <summary>
		/// Reads data at <paramref name="offset"/>. Returns an empty array if <paramref name="offset"/> is invalid.
		/// The returned data doesn't include the compressed data length at <paramref name="offset"/>.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public byte[] ReadData(uint offset) => GetStringSpan(offset).GetData();

		/// <summary>
		/// Reads the string at <paramref name="offset"/>. Returns an empty string if
		/// <paramref name="offset"/> is 0 or invalid.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public string Read(uint offset) => Encoding.Unicode.GetString(ReadData(offset));
	}

	/// <summary>
	/// .NET #GUID heap
	/// </summary>
	public abstract class GUIDHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected GUIDHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.GUID) {
		}

		/// <summary>
		/// Checks whether <paramref name="index"/> is valid. This method is identical to <see cref="IsValidOffset(uint)"/>
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public bool IsValidIndex(uint index) => IsValidOffset(index);

		/// <summary>
		/// Checks whether <paramref name="index"/> is valid
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public override bool IsValidOffset(uint index) => index == 0 || (ulong)index * 16 <= Span.Length;

		/// <summary>
		/// Reads a <see cref="Guid"/>. Returns null if <paramref name="index"/> is 0 or invalid
		/// </summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public Guid? Read(uint index) {
			if (index == 0 || !IsValidIndex(index))
				return null;
			return new Guid(Span.Buffer.ReadBytes(Span.Start.Position + (index - 1) * 16, 16));
		}
	}

	/// <summary>
	/// .NET #Blob heap
	/// </summary>
	public abstract class BlobHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected BlobHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.Blob) {
		}

		/// <summary>
		/// Gets the span of data in this heap. The span doesn't include the compressed data length
		/// at <paramref name="offset"/>. An empty span is returned if <paramref name="offset"/>
		/// is invalid or 0.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public HexBufferSpan GetDataSpan(uint offset) {
			// The CLR assumes offset 0 contains byte 0x00
			if (offset == 0 || !IsValidOffset(offset))
				return new HexBufferSpan(Span.Start, 0);
			var pos = Span.Start.Position + offset;
			int length = ReadCompressedUInt32(ref pos) ?? -1;
			if (length < 0)
				return new HexBufferSpan(Span.Start, 0);
			if (pos + length > Span.End.Position)
				return new HexBufferSpan(Span.Start, 0);
			return new HexBufferSpan(Span.Buffer, new HexSpan(pos, (ulong)length));
		}

		/// <summary>
		/// Reads data at <paramref name="offset"/>. Returns an empty array if <paramref name="offset"/> is invalid.
		/// The returned data doesn't include the compressed data length at <paramref name="offset"/>.
		/// </summary>
		/// <param name="offset">Offset</param>
		/// <returns></returns>
		public byte[] Read(uint offset) => GetDataSpan(offset).GetData();
	}

	/// <summary>
	/// .NET #! heap
	/// </summary>
	public abstract class HotHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected HotHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.Hot) {
		}
	}

	/// <summary>
	/// .NET #Pdb heap
	/// </summary>
	public abstract class PdbHeap : DotNetHeap {
		/// <summary>
		/// Gets the header
		/// </summary>
		public abstract PdbStreamHeaderData Header { get; }

		/// <summary>
		/// Gets the PDB id, this value is cached
		/// </summary>
		public abstract ReadOnlyCollection<byte> PdbId { get; }

		/// <summary>
		/// Gets the entry point, this value is cached
		/// </summary>
		public abstract MDToken EntryPoint { get; }

		/// <summary>
		/// Gets a bit mask of all referenced type system tables, this value is cached
		/// </summary>
		public abstract ulong ReferencedTypeSystemTables { get; }

		/// <summary>
		/// Gets the rows, this value is cached
		/// </summary>
		public abstract ReadOnlyCollection<uint> TypeSystemTableRows { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected PdbHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.Pdb) {
		}
	}

	/// <summary>
	/// Unknown .NET heap
	/// </summary>
	public abstract class UnknownHeap : DotNetHeap {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Heap span</param>
		protected UnknownHeap(HexBufferSpan span)
			: base(span, DotNetHeapKind.Unknown) {
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET heap kind
	/// </summary>
	public enum DotNetHeapKind {
		/// <summary>
		/// Unknown
		/// </summary>
		Unknown,

		/// <summary>
		/// Tables heap (#~ or #-)
		/// </summary>
		Tables,

		/// <summary>
		/// #Strings
		/// </summary>
		Strings,

		/// <summary>
		/// #US
		/// </summary>
		US,

		/// <summary>
		/// #GUID
		/// </summary>
		GUID,

		/// <summary>
		/// #Blob
		/// </summary>
		Blob,

		/// <summary>
		/// #!
		/// </summary>
		Hot,

		/// <summary>
		/// #Pdb
		/// </summary>
		Pdb,
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET metadata header
	/// </summary>
	public abstract class DotNetMetadataHeaderData : StructureData {
		const string NAME = "MetadataHeader";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected DotNetMetadataHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>STORAGESIGNATURE.lSignature</summary>
		public abstract StructField<UInt32Data> Signature { get; }
		/// <summary>STORAGESIGNATURE.iMajorVer</summary>
		public abstract StructField<UInt16Data> MajorVersion { get; }
		/// <summary>STORAGESIGNATURE.iMinorVer</summary>
		public abstract StructField<UInt16Data> MinorVersion { get; }
		/// <summary>STORAGESIGNATURE.iExtraData</summary>
		public abstract StructField<UInt32Data> ExtraData { get; }
		/// <summary>STORAGESIGNATURE.iVersionString</summary>
		public abstract StructField<UInt32Data> VersionStringCount { get; }
		/// <summary>STORAGESIGNATURE.VersionString</summary>
		public abstract StructField<StringData> VersionString { get; }

		/// <summary>STORAGEHEADER.fFlags</summary>
		public abstract StructField<ByteFlagsData> Flags { get; }
		/// <summary>STORAGEHEADER.pad</summary>
		public abstract StructField<ByteData> Pad { get; }
		/// <summary>STORAGEHEADER.iStreams</summary>
		public abstract StructField<UInt16Data> StreamCount { get; }

		/// <summary>Streams following STORAGEHEADER.iStreams</summary>
		public abstract StructField<VariableLengthArrayData<DotNetStorageStream>> StreamHeaders { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET metadata-only headers, present if the file is a .NET PE file or a .NET metadata only file (eg. portable pdb file)
	/// </summary>
	public abstract class DotNetMetadataHeaders : IBufferFileHeaders {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadataSpan">Metadata span</param>
		protected DotNetMetadataHeaders(HexSpan metadataSpan) => MetadataSpan = metadataSpan;

		/// <summary>
		/// Gets the metadata span
		/// </summary>
		public HexSpan MetadataSpan { get; }

		/// <summary>
		/// Gets the metadata header
		/// </summary>
		public abstract DotNetMetadataHeaderData MetadataHeader { get; }

		/// <summary>
		/// Gets the tables stream (#~ or #-) or null if none
		/// </summary>
		public abstract TablesHeap? TablesStream { get; }

		/// <summary>
		/// Gets the #Strings stream or null if none
		/// </summary>
		public abstract StringsHeap? StringsStream { get; }

		/// <summary>
		/// Gets the #US stream or null if none
		/// </summary>
		public abstract USHeap? USStream { get; }

		/// <summary>
		/// Gets the #GUID stream or null if none
		/// </summary>
		public abstract GUIDHeap? GUIDStream { get; }

		/// <summary>
		/// Gets the #Blob stream or null if none
		/// </summary>
		public abstract BlobHeap? BlobStream { get; }

		/// <summary>
		/// Gets the #Pdb stream or null if none
		/// </summary>
		public abstract PdbHeap? PdbStream { get; }

		/// <summary>
		/// Gets all heaps
		/// </summary>
		public abstract ReadOnlyCollection<DotNetHeap> Streams { get; }

		/// <summary>
		/// Returns a structure at <paramref name="position"/> or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ComplexData? GetStructure(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// <see cref="DotNetMethodBody"/> kind
	/// </summary>
	public enum DotNetMethodBodyKind {
		/// <summary>
		/// Invalid method body (<see cref="InvalidMethodBody"/>)
		/// </summary>
		Invalid,

		/// <summary>
		/// Tiny method body (<see cref="TinyMethodBody"/>)
		/// </summary>
		Tiny,

		/// <summary>
		/// Fat method body (<see cref="FatMethodBody"/>)
		/// </summary>
		Fat,
	}

	/// <summary>
	/// .NET method body
	/// </summary>
	public abstract class DotNetMethodBody : StructureData {
		/// <summary>
		/// Gets tokens of all methods that reference this method body
		/// </summary>
		public ReadOnlyCollection<uint> Tokens { get; }

		/// <summary>
		/// Gets the owner <see cref="DotNetMethodProvider"/> instance
		/// </summary>
		public DotNetMethodProvider MethodProvider { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodProvider">Owner</param>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		/// <param name="tokens">Tokens of all methods that reference this method body</param>
		protected DotNetMethodBody(DotNetMethodProvider methodProvider, string name, HexBufferSpan span, ReadOnlyCollection<uint> tokens)
			: base(name, span) {
			if (tokens is null)
				throw new ArgumentOutOfRangeException(nameof(tokens));
			if (tokens.Count == 0)
				throw new ArgumentOutOfRangeException(nameof(tokens));
			MethodProvider = methodProvider ?? throw new ArgumentNullException(nameof(methodProvider));
			Tokens = tokens;
		}

		/// <summary>
		/// Gets the kind
		/// </summary>
		public abstract DotNetMethodBodyKind Kind { get; }

		/// <summary>
		/// Gets the instruction bytes
		/// </summary>
		public abstract StructField<VirtualArrayData<ByteData>> Instructions { get; }
	}

	/// <summary>
	/// Invalid .NET method body
	/// </summary>
	public abstract class InvalidMethodBody : DotNetMethodBody {
		const string NAME = "IMAGE_COR_ILMETHOD_???";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodProvider">Owner</param>
		/// <param name="span">Span</param>
		/// <param name="tokens">Tokens of all methods that reference this method body</param>
		protected InvalidMethodBody(DotNetMethodProvider methodProvider, HexBufferSpan span, ReadOnlyCollection<uint> tokens)
			: base(methodProvider, NAME, span, tokens) {
		}

		/// <summary>
		/// Gets the kind
		/// </summary>
		public sealed override DotNetMethodBodyKind Kind => DotNetMethodBodyKind.Invalid;
	}

	/// <summary>
	/// Tiny .NET method body
	/// </summary>
	public abstract class TinyMethodBody : DotNetMethodBody {
		const string NAME = "IMAGE_COR_ILMETHOD_TINY";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodProvider">Owner</param>
		/// <param name="span">Span</param>
		/// <param name="tokens">Tokens of all methods that reference this method body</param>
		protected TinyMethodBody(DotNetMethodProvider methodProvider, HexBufferSpan span, ReadOnlyCollection<uint> tokens)
			: base(methodProvider, NAME, span, tokens) {
		}

		/// <summary>
		/// Gets the kind
		/// </summary>
		public sealed override DotNetMethodBodyKind Kind => DotNetMethodBodyKind.Tiny;

		/// <summary>IMAGE_COR_ILMETHOD_TINY.Flags_CodeSize</summary>
		public abstract StructField<ByteFlagsData> Flags_CodeSize { get; }
	}

	/// <summary>
	/// Fat .NET method body
	/// </summary>
	public abstract class FatMethodBody : DotNetMethodBody {
		const string NAME = "IMAGE_COR_ILMETHOD_FAT";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodProvider">Owner</param>
		/// <param name="span">Span</param>
		/// <param name="tokens">Tokens of all methods that reference this method body</param>
		protected FatMethodBody(DotNetMethodProvider methodProvider, HexBufferSpan span, ReadOnlyCollection<uint> tokens)
			: base(methodProvider, NAME, span, tokens) {
		}

		/// <summary>
		/// Gets the kind
		/// </summary>
		public sealed override DotNetMethodBodyKind Kind => DotNetMethodBodyKind.Fat;

		/// <summary>IMAGE_COR_ILMETHOD_FAT.Flags / Size</summary>
		public abstract StructField<UInt16FlagsData> Flags_Size { get; }

		/// <summary>IMAGE_COR_ILMETHOD_FAT.MaxStack</summary>
		public abstract StructField<UInt16Data> MaxStack { get; }

		/// <summary>IMAGE_COR_ILMETHOD_FAT.CodeSize</summary>
		public abstract StructField<UInt32Data> CodeSize { get; }

		/// <summary>IMAGE_COR_ILMETHOD_FAT.LocalVarSigTok</summary>
		public abstract StructField<TokenData> LocalVarSigTok { get; }

		/// <summary>
		/// Padding between <see cref="DotNetMethodBody.Instructions"/> and <see cref="EHTable"/>.
		/// It's null if <see cref="EHTable"/> isn't present.
		/// </summary>
		public abstract StructField<VirtualArrayData<ByteData>>? Padding { get; }

		/// <summary>
		/// Gets the exception handler table or null if there's none
		/// </summary>
		public abstract StructField<ExceptionHandlerTable>? EHTable { get; }
	}

	/// <summary>
	/// .NET method body section
	/// </summary>
	public abstract class DotNetMethodSection : StructureData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected DotNetMethodSection(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// Returns true if this is a small section
		/// </summary>
		public abstract bool IsSmall { get; }
	}

	/// <summary>
	/// Small section
	/// </summary>
	public abstract class SmallSection : DotNetMethodSection {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_SMALL";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected SmallSection(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Returns true since this is a small section
		/// </summary>
		public override bool IsSmall => true;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_SMALL.Kind</summary>
		public abstract StructField<ByteFlagsData> Kind { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_SMALL.DataSize</summary>
		public abstract StructField<ByteData> DataSize { get; }
	}

	/// <summary>
	/// Fat section
	/// </summary>
	public abstract class FatSection : DotNetMethodSection {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_FAT";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected FatSection(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Returns false since this is a fat section
		/// </summary>
		public override bool IsSmall => false;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_FAT.Kind</summary>
		public abstract StructField<ByteFlagsData> Kind { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_FAT.DataSize</summary>
		public abstract StructField<UInt24Data> DataSize { get; }
	}

	/// <summary>
	/// Exception handler table
	/// </summary>
	public abstract class ExceptionHandlerTable : StructureData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected ExceptionHandlerTable(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// true if it's a small exception handler table
		/// </summary>
		public abstract bool IsSmall { get; }
	}

	/// <summary>
	/// Small exception handler table
	/// </summary>
	public abstract class SmallExceptionHandlerTable : ExceptionHandlerTable {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_EH_SMALL";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected SmallExceptionHandlerTable(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>
		/// Returns true since this is a small exception handler table
		/// </summary>
		public override bool IsSmall => true;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_SMALL.SectSmall</summary>
		public abstract StructField<SmallSection> SectSmall { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_SMALL.Reserved</summary>
		public abstract StructField<UInt16Data> Reserved { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_SMALL.Clauses</summary>
		public abstract StructField<ArrayData<SmallExceptionClause>> Clauses { get; }
	}

	/// <summary>
	/// Fat exception handler table
	/// </summary>
	public abstract class FatExceptionHandlerTable : ExceptionHandlerTable {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_EH_FAT";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected FatExceptionHandlerTable(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>
		/// Returns false since this is a fat exception handler table
		/// </summary>
		public override bool IsSmall => false;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_FAT.SectFat</summary>
		public abstract StructField<FatSection> SectFat { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_FAT.Clauses</summary>
		public abstract StructField<ArrayData<FatExceptionClause>> Clauses { get; }
	}

	/// <summary>
	/// Exception clause
	/// </summary>
	public abstract class ExceptionClause : StructureData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="span">Span</param>
		protected ExceptionClause(string name, HexBufferSpan span)
			: base(name, span) {
		}

		/// <summary>
		/// true if it's a small exception clause
		/// </summary>
		public abstract bool IsSmall { get; }
	}

	/// <summary>
	/// Small exception clause
	/// </summary>
	public abstract class SmallExceptionClause : ExceptionClause {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL";

		/// <summary>
		/// Constructor
		/// </summary>
		protected SmallExceptionClause(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 12)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Returns true since this is a small exception clause
		/// </summary>
		public override bool IsSmall => true;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.Flags</summary>
		public abstract StructField<UInt16FlagsData> Flags { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.TryOffset</summary>
		public abstract StructField<UInt16Data> TryOffset { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.TryLength</summary>
		public abstract StructField<ByteData> TryLength { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.HandlerOffset</summary>
		public abstract StructField<UInt16Data> HandlerOffset { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.HandlerLength</summary>
		public abstract StructField<ByteData> HandlerLength { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_SMALL.ClassToken/FilterOffset</summary>
		public abstract StructField<UInt32Data> ClassTokenOrFilterOffset { get; }
	}

	/// <summary>
	/// Fat exception clause
	/// </summary>
	public abstract class FatExceptionClause : ExceptionClause {
		const string NAME = "IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT";

		/// <summary>
		/// Constructor
		/// </summary>
		protected FatExceptionClause(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 24)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Returns false since this is a fat exception clause
		/// </summary>
		public override bool IsSmall => false;

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.Flags</summary>
		public abstract StructField<UInt32FlagsData> Flags { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.TryOffset</summary>
		public abstract StructField<UInt32Data> TryOffset { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.TryLength</summary>
		public abstract StructField<UInt32Data> TryLength { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.HandlerOffset</summary>
		public abstract StructField<UInt32Data> HandlerOffset { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.HandlerLength</summary>
		public abstract StructField<UInt32Data> HandlerLength { get; }

		/// <summary>IMAGE_COR_ILMETHOD_SECT_EH_CLAUSE_FAT.ClassToken / FilterOffset</summary>
		public abstract StructField<UInt32Data> ClassTokenOrFilterOffset { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Provides <see cref="DotNetMethodBody"/> instances
	/// </summary>
	public abstract class DotNetMethodProvider : IBufferFileHeaders {
		/// <summary>
		/// Constructor
		/// </summary>
		protected DotNetMethodProvider(HexBufferFile file) => File = file ?? throw new ArgumentNullException(nameof(file));

		/// <summary>
		/// Gets the file
		/// </summary>
		public HexBufferFile File { get; }

		/// <summary>
		/// Returns true if <paramref name="position"/> is probably within a method body
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract bool IsMethodPosition(HexPosition position);

		/// <summary>
		/// Gets a method or null if <paramref name="position"/> isn't within a method body
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract DotNetMethodBody? GetMethodBody(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET multi-file resource header
	/// </summary>
	public abstract class DotNetMultiFileResourceHeaderData : StructureData {
		const string NAME = "MultiFileResource";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected DotNetMultiFileResourceHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>Magic number</summary>
		public abstract StructField<UInt32Data> MagicNum { get; }
		/// <summary>Header version</summary>
		public abstract StructField<UInt32Data> ResMgrHeaderVersion { get; }
		/// <summary>Header size</summary>
		public abstract StructField<UInt32Data> HeaderSize { get; }
		/// <summary>Unknown header or null if it's a known header (see <see cref="ReaderType"/> and <see cref="ResourceSetType"/>)</summary>
		public abstract StructField<VirtualArrayData<ByteData>>? UnknownHeader { get; }
		/// <summary>Reader type or null if unknown header</summary>
		public abstract StructField<Bit7EncodedStringData>? ReaderType { get; }
		/// <summary>ResourceSet type or null if unknown header</summary>
		public abstract StructField<Bit7EncodedStringData>? ResourceSetType { get; }
		/// <summary>Version</summary>
		public abstract StructField<UInt32Data> Version { get; }
		/// <summary>NumResources</summary>
		public abstract StructField<UInt32Data> NumResources { get; }
		/// <summary>NumTypes</summary>
		public abstract StructField<UInt32Data> NumTypes { get; }
		/// <summary>TypeNames</summary>
		public abstract StructField<VariableLengthArrayData<Bit7EncodedStringData>> TypeNames { get; }
		/// <summary>8-byte alignment</summary>
		public abstract StructField<ArrayData<ByteData>> Alignment8 { get; }
		/// <summary>Name hashes</summary>
		public abstract StructField<VirtualArrayData<UInt32Data>> NameHashes { get; }
		/// <summary>Name positions</summary>
		public abstract StructField<VirtualArrayData<UInt32Data>> NamePositions { get; }
		/// <summary>DataSectionOffset</summary>
		public abstract StructField<FileOffsetData> DataSectionOffset { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Present if the file is a .NET multi-file resource file
	/// </summary>
	public abstract class DotNetMultiFileResources : IBufferFileHeaders {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="file">File</param>
		protected DotNetMultiFileResources(HexBufferFile file) => File = file ?? throw new ArgumentNullException(nameof(file));

		/// <summary>
		/// Gets the file
		/// </summary>
		public HexBufferFile File { get; }

		/// <summary>
		/// Position of data section
		/// </summary>
		public abstract HexPosition DataSectionPosition { get; }

		/// <summary>
		/// Gets the header
		/// </summary>
		public abstract DotNetMultiFileResourceHeaderData Header { get; }

		/// <summary>
		/// Returns a structure at <paramref name="position"/> or null
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract ComplexData? GetStructure(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Provides <see cref="DotNetEmbeddedResource"/> instances
	/// </summary>
	public abstract class DotNetResourceProvider {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="file">File</param>
		protected DotNetResourceProvider(HexBufferFile file) => File = file ?? throw new ArgumentNullException(nameof(file));

		/// <summary>
		/// Gets the file
		/// </summary>
		public HexBufferFile File { get; }

		/// <summary>
		/// Gets the span of the .NET resources or an empty span if there are no .NET resources
		/// </summary>
		public abstract HexSpan ResourcesSpan { get; }

		/// <summary>
		/// Returns true if <paramref name="position"/> is probably within a resource
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract bool IsResourcePosition(HexPosition position);

		/// <summary>
		/// Gets a resource or null if <paramref name="position"/> isn't within a resource
		/// </summary>
		/// <param name="position">Position</param>
		/// <returns></returns>
		public abstract DotNetEmbeddedResource? GetResource(HexPosition position);
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET metadata header storage stream
	/// </summary>
	public abstract class DotNetStorageStream : StructureData {
		const string NAME = "STORAGESTREAM";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected DotNetStorageStream(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>STORAGESTREAM.iOffset</summary>
		public abstract StructField<UInt32Data> Offset { get; }
		/// <summary>STORAGESTREAM.iSize</summary>
		public abstract StructField<UInt32Data> Size { get; }
		/// <summary>STORAGESTREAM.rcName</summary>
		public abstract StructField<StringData> StreamName { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// #GUID heap record data
	/// </summary>
	public sealed class GuidHeapRecordData : GuidData {
		/// <summary>
		/// Gets the heap
		/// </summary>
		public GUIDHeap Heap { get; }

		/// <summary>
		/// Gets the GUID index (1-based)
		/// </summary>
		public uint Index { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="heap">Owner heap</param>
		/// <param name="index">Guid index (1-based)</param>
		public GuidHeapRecordData(HexBuffer buffer, HexPosition position, GUIDHeap heap, uint index)
			: base(buffer, position) {
			if (index == 0)
				throw new ArgumentOutOfRangeException(nameof(index));
			Heap = heap ?? throw new ArgumentNullException(nameof(heap));
			Index = index;
		}
	}

	/// <summary>
	/// #Strings heap record data
	/// </summary>
	public sealed class StringsHeapRecordData : StructureData {
		const string NAME = "StringZ";

		/// <summary>
		/// Gets the owner heap
		/// </summary>
		public StringsHeap Heap { get; }

		/// <summary>
		/// Gets tokens of records referencing this string
		/// </summary>
		public ReadOnlyCollection<uint> Tokens { get; }

		/// <summary>
		/// Gets the string
		/// </summary>
		public StructField<StringData> String { get; }

		/// <summary>
		/// Gets the terminator or null if there's none
		/// </summary>
		public StructField<ByteData>? Terminator { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="stringSpan">Span of string, not including the terminating zero</param>
		/// <param name="hasTerminatingZero">true if there's a terminating zero, false if there's no terminating zero
		/// or if the string is too long</param>
		/// <param name="heap">Owner heap</param>
		/// <param name="tokens">Tokens of records referencing this string</param>
		public StringsHeapRecordData(HexBuffer buffer, HexSpan stringSpan, bool hasTerminatingZero, StringsHeap heap, uint[] tokens)
			: base(NAME, new HexBufferSpan(buffer, HexSpan.FromBounds(stringSpan.Start, stringSpan.End + (hasTerminatingZero ? 1 : 0)))) {
			if (tokens is null)
				throw new ArgumentNullException(nameof(tokens));
			Heap = heap ?? throw new ArgumentNullException(nameof(heap));
			Tokens = new ReadOnlyCollection<uint>(tokens);
			String = new StructField<StringData>("String", new StringData(new HexBufferSpan(buffer, stringSpan), Encoding.UTF8));
			if (hasTerminatingZero)
				Terminator = new StructField<ByteData>("Terminator", new ByteData(buffer, stringSpan.End));
			if (Terminator is not null) {
				Fields = new BufferField[] {
					String,
					Terminator,
				};
			}
			else {
				Fields = new BufferField[] {
					String,
				};
			}
		}
	}

	/// <summary>
	/// #US heap record data
	/// </summary>
	public sealed class USHeapRecordData : StructureData {
		const string NAME = "US";

		/// <summary>
		/// Gets the owner heap
		/// </summary>
		public USHeap Heap { get; }

		/// <summary>
		/// Gets the length
		/// </summary>
		public StructField<BlobEncodedUInt32Data> Length { get; }

		/// <summary>
		/// Gets the string data
		/// </summary>
		public StructField<StringData> String { get; }

		/// <summary>
		/// Gets the terminal byte or null if none exists
		/// </summary>
		public StructField<ByteData>? TerminalByte { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="lengthSpan">Span of length</param>
		/// <param name="stringSpan">Span of string data</param>
		/// <param name="terminalByteSpan">Span of terminal byte (0 or 1 byte)</param>
		/// <param name="heap">Owner heap</param>
		public USHeapRecordData(HexBuffer buffer, HexSpan lengthSpan, HexSpan stringSpan, HexSpan terminalByteSpan, USHeap heap)
			: base(NAME, new HexBufferSpan(buffer, HexSpan.FromBounds(lengthSpan.Start, terminalByteSpan.End))) {
			if (lengthSpan.End != stringSpan.Start)
				throw new ArgumentOutOfRangeException(nameof(stringSpan));
			if (stringSpan.End != terminalByteSpan.Start)
				throw new ArgumentOutOfRangeException(nameof(stringSpan));
			if (!terminalByteSpan.IsEmpty && terminalByteSpan.Length != 1)
				throw new ArgumentOutOfRangeException(nameof(terminalByteSpan));
			Heap = heap ?? throw new ArgumentNullException(nameof(heap));
			Length = new StructField<BlobEncodedUInt32Data>("Length", new BlobEncodedUInt32Data(new HexBufferSpan(buffer, lengthSpan)));
			String = new StructField<StringData>("String", new StringData(new HexBufferSpan(buffer, stringSpan), Encoding.Unicode));
			if (!terminalByteSpan.IsEmpty)
				TerminalByte = new StructField<ByteData>("TerminalByte", new ByteData(new HexBufferSpan(buffer, terminalByteSpan)));
			if (TerminalByte is not null) {
				Fields = new BufferField[] {
					Length,
					String,
					TerminalByte,
				};
			}
			else {
				Fields = new BufferField[] {
					Length,
					String,
				};
			}
		}
	}

	/// <summary>
	/// #Blob heap record data
	/// </summary>
	public sealed class BlobHeapRecordData : StructureData {
		const string NAME = "Blob";

		/// <summary>
		/// Gets the owner heap
		/// </summary>
		public BlobHeap Heap { get; }

		/// <summary>
		/// Gets the tokens referencing the blob or an empty collection if none (eg. referenced from data in the #Blob)
		/// </summary>
		public ReadOnlyCollection<uint> Tokens { get; }

		/// <summary>
		/// Gets the length
		/// </summary>
		public StructField<BlobEncodedUInt32Data> Length { get; }

		/// <summary>
		/// Gets the data
		/// </summary>
		public StructField<BufferData> Data { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="span">Span</param>
		/// <param name="lengthSpan">Span of length</param>
		/// <param name="data">Data</param>
		/// <param name="tokens">Tokens referencing this blob or an empty collection</param>
		/// <param name="heap">Owner heap</param>
		public BlobHeapRecordData(HexBuffer buffer, HexSpan span, HexSpan lengthSpan, BufferData data, ReadOnlyCollection<uint> tokens, BlobHeap heap)
			: base(NAME, new HexBufferSpan(buffer, span)) {
			if (lengthSpan.Start != span.Start)
				throw new ArgumentOutOfRangeException(nameof(lengthSpan));
			if (data is null)
				throw new ArgumentNullException(nameof(data));
			Heap = heap ?? throw new ArgumentNullException(nameof(heap));
			Tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
			Length = new StructField<BlobEncodedUInt32Data>("Length", new BlobEncodedUInt32Data(new HexBufferSpan(buffer, lengthSpan)));
			Data = new StructField<BufferData>("Data", data);
			Fields = new BufferField[] {
				Length,
				Data,
			};
		}
	}

	/// <summary>
	/// #Strings heap reference
	/// </summary>
	public abstract class StringsHeapData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		protected StringsHeapData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Reads the rid
		/// </summary>
		/// <returns></returns>
		protected abstract uint ReadOffset();

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var stringsStream = file.GetHeaders<DotNetMetadataHeaders>()?.StringsStream;
			if (stringsStream is null)
				return null;
			uint offset = ReadOffset();
			if (offset >= stringsStream.Span.Length)
				return null;
			var pos = stringsStream.Span.Span.Start + offset;
			int len = GetStringLength(pos, stringsStream.Span.Span.End);
			return new HexSpan(pos, (ulong)len);
		}

		int GetStringLength(HexPosition position, HexPosition heapEnd) {
			var buffer = Span.Buffer;
			const int MAX_LEN = 0x400;
			var end = HexPosition.Min(heapEnd, position + MAX_LEN);
			var start = position;
			while (position < end) {
				if (buffer.ReadByte(position++) == 0)
					break;
			}
			return (int)(position - start).ToUInt64();
		}
	}

	/// <summary>
	/// 16-bit #Strings heap reference
	/// </summary>
	public class StringsHeapData16 : StringsHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public StringsHeapData16(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public StringsHeapData16(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt16((ushort)ReadOffset());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadOffset() => Span.Buffer.ReadUInt16(Span.Start);
	}

	/// <summary>
	/// 32-bit #Strings heap reference
	/// </summary>
	public class StringsHeapData32 : StringsHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public StringsHeapData32(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public StringsHeapData32(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt32(ReadOffset());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadOffset() => Span.Buffer.ReadUInt32(Span.Start);
	}

	/// <summary>
	/// #Blob heap reference
	/// </summary>
	public abstract class BlobHeapData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		protected BlobHeapData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Reads the rid
		/// </summary>
		/// <returns></returns>
		protected abstract uint ReadOffset();

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var blobStream = file.GetHeaders<DotNetMetadataHeaders>()?.BlobStream;
			if (blobStream is null)
				return null;
			uint offset = ReadOffset();
			if (offset >= blobStream.Span.Length)
				return null;
			var start = blobStream.Span.Span.Start + offset;
			var pos = start;
			int size = (int)Utils.ReadCompressedUInt32(Span.Buffer, ref pos);
			ulong blobSize = pos + size > blobStream.Span.Span.End ? 0 : (ulong)size + (pos - start).ToUInt64();
			return new HexSpan(start, blobSize);
		}
	}

	/// <summary>
	/// 16-bit #Blob heap reference
	/// </summary>
	public class BlobHeapData16 : BlobHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public BlobHeapData16(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public BlobHeapData16(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt16((ushort)ReadOffset());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadOffset() => Span.Buffer.ReadUInt16(Span.Start);
	}

	/// <summary>
	/// 32-bit #Blob heap reference
	/// </summary>
	public class BlobHeapData32 : BlobHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public BlobHeapData32(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public BlobHeapData32(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt32(ReadOffset());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadOffset() => Span.Buffer.ReadUInt32(Span.Start);
	}

	/// <summary>
	/// #GUID heap reference
	/// </summary>
	public abstract class GUIDHeapData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		protected GUIDHeapData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Reads the rid
		/// </summary>
		/// <returns></returns>
		protected abstract uint ReadIndex();

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var guidStream = file.GetHeaders<DotNetMetadataHeaders>()?.GUIDStream;
			if (guidStream is null)
				return null;
			uint index = ReadIndex();
			if (index == 0 || !guidStream.IsValidIndex(index))
				return null;
			return new HexSpan(guidStream.Span.Span.Start + (index - 1) * 16, 16);
		}
	}

	/// <summary>
	/// 16-bit #GUID heap reference
	/// </summary>
	public class GUIDHeapData16 : GUIDHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public GUIDHeapData16(HexBufferSpan span)
			: base(span) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public GUIDHeapData16(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt16((ushort)ReadIndex());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadIndex() => Span.Buffer.ReadUInt16(Span.Start);
	}

	/// <summary>
	/// 32-bit #GUID heap reference
	/// </summary>
	public class GUIDHeapData32 : GUIDHeapData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public GUIDHeapData32(HexBufferSpan span)
			: base(span) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public GUIDHeapData32(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteUInt32(ReadIndex());

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadIndex() => Span.Buffer.ReadUInt32(Span.Start);
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// MDStream flags
	/// </summary>
	[Flags]
	public enum MDStreamFlags : byte {
		/// <summary>#Strings stream is big and requires 4 byte offsets</summary>
		BigStrings = 1,
		/// <summary>#GUID stream is big and requires 4 byte offsets</summary>
		BigGUID = 2,
		/// <summary>#Blob stream is big and requires 4 byte offsets</summary>
		BigBlob = 4,
		/// <summary/>
		Padding = 8,
		/// <summary/>
		DeltaOnly = 0x20,
		/// <summary>Extra data follows the row counts</summary>
		ExtraData = 0x40,
		/// <summary>Set if certain tables can contain deleted rows. The name column (if present) is set to "_Deleted"</summary>
		HasDelete = 0x80,
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// A MD table (eg. Method table)
	/// </summary>
	public sealed class MDTable {
		/// <summary>
		/// Gets the span
		/// </summary>
		public HexSpan Span { get; }

		/// <summary>
		/// Gets the table
		/// </summary>
		public Table Table { get; }

		/// <summary>
		/// Gets the name of this table
		/// </summary>
		public string Name => TableInfo.Name;

		/// <summary>
		/// Returns total number of rows
		/// </summary>
		public uint Rows { get; }

		/// <summary>
		/// Gets the total size in bytes of one row in this table
		/// </summary>
		public uint RowSize => (uint)TableInfo.RowSize;

		/// <summary>
		/// Returns all the columns
		/// </summary>
		public ReadOnlyCollection<ColumnInfo> Columns => TableInfo.Columns;

		/// <summary>
		/// Returns <c>true</c> if there are no valid rows
		/// </summary>
		public bool IsEmpty => Rows == 0;

		/// <summary>
		/// Returns info about this table
		/// </summary>
		public TableInfo TableInfo { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="position">Start position</param>
		/// <param name="table">The table</param>
		/// <param name="rows">Number of rows in this table</param>
		/// <param name="tableInfo">Info about this table</param>
		public MDTable(HexPosition position, Table table, uint rows, TableInfo tableInfo) {
			Table = table;
			Rows = rows;
			TableInfo = tableInfo;
			Span = new HexSpan(position, (ulong)rows * (uint)tableInfo.RowSize);
		}

		/// <summary>
		/// Checks whether the row <paramref name="rid"/> exists
		/// </summary>
		/// <param name="rid">Row ID</param>
		public bool IsValidRID(uint rid) => rid != 0 && rid <= Rows;

		/// <summary>
		/// Checks whether the row <paramref name="rid"/> does not exist
		/// </summary>
		/// <param name="rid">Row ID</param>
		public bool IsInvalidRID(uint rid) => rid == 0 || rid > Rows;
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// MetaData token
	/// </summary>
	public readonly struct MDToken : IEquatable<MDToken>, IComparable<MDToken> {
		/// <summary>
		/// Mask to get the rid from a raw metadata token
		/// </summary>
		public const uint RID_MASK = 0x00FFFFFF;

		/// <summary>
		/// Max rid value
		/// </summary>
		public const uint RID_MAX = RID_MASK;

		/// <summary>
		/// Number of bits to right shift a raw metadata token to get the table index
		/// </summary>
		public const int TABLE_SHIFT = 24;

		readonly uint token;

		/// <summary>
		/// Returns the table type
		/// </summary>
		public Table Table => ToTable(token);

		/// <summary>
		/// Returns the row id
		/// </summary>
		public uint Rid => ToRID(token);

		/// <summary>
		/// Returns the raw token
		/// </summary>
		public uint Raw => token;

		/// <summary>
		/// Returns <c>true</c> if it's a <c>null</c> token
		/// </summary>
		public bool IsNull => Rid == 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="token">Raw token</param>
		public MDToken(uint token) => this.token = token;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="token">Raw token</param>
		public MDToken(int token)
			: this((uint)token) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">The table type</param>
		/// <param name="rid">Row id</param>
		public MDToken(Table table, uint rid)
			: this(((uint)table << TABLE_SHIFT) | rid) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">The table type</param>
		/// <param name="rid">Row id</param>
		public MDToken(Table table, int rid)
			: this(((uint)table << TABLE_SHIFT) | (uint)rid) {
		}

		/// <summary>
		/// Returns the <c>rid</c> (row ID)
		/// </summary>
		/// <param name="token">A raw metadata token</param>
		/// <returns>A <c>rid</c></returns>
		public static uint ToRID(uint token) => token & RID_MASK;

		/// <summary>
		/// Returns the <c>rid</c> (row ID)
		/// </summary>
		/// <param name="token">A raw metadata token</param>
		/// <returns>A <c>rid</c></returns>
		public static uint ToRID(int token) => ToRID((uint)token);

		/// <summary>
		/// Returns the <c>table</c>
		/// </summary>
		/// <param name="token">A raw metadata token</param>
		/// <returns>A metadata table index</returns>
		public static Table ToTable(uint token) => (Table)(token >> TABLE_SHIFT);

		/// <summary>
		/// Returns the <c>table</c>
		/// </summary>
		/// <param name="token">A raw metadata token</param>
		/// <returns>A metadata table index</returns>
		public static Table ToTable(int token) => ToTable((uint)token);

		/// <summary>
		/// Gets the token as a raw 32-bit signed integer
		/// </summary>
		public int ToInt32() => (int)token;

		/// <summary>
		/// Gets the token as a raw 32-bit unsigned integer
		/// </summary>
		public uint ToUInt32() => token;

		/// <summary>Overloaded operator</summary>
		public static bool operator ==(MDToken left, MDToken right) {
			return left.CompareTo(right) == 0;
		}

		/// <summary>Overloaded operator</summary>
		public static bool operator !=(MDToken left, MDToken right) {
			return left.CompareTo(right) != 0;
		}

		/// <summary>Overloaded operator</summary>
		public static bool operator <(MDToken left, MDToken right) {
			return left.CompareTo(right) < 0;
		}

		/// <summary>Overloaded operator</summary>
		public static bool operator >(MDToken left, MDToken right) {
			return left.CompareTo(right) > 0;
		}

		/// <summary>Overloaded operator</summary>
		public static bool operator <=(MDToken left, MDToken right) {
			return left.CompareTo(right) <= 0;
		}

		/// <summary>Overloaded operator</summary>
		public static bool operator >=(MDToken left, MDToken right) {
			return left.CompareTo(right) >= 0;
		}

		/// <inheritdoc/>
		public int CompareTo(MDToken other) => token.CompareTo(other.token);

		/// <inheritdoc/>
		public bool Equals(MDToken other) => CompareTo(other) == 0;

		/// <inheritdoc/>
		public override bool Equals(object? obj) {
			if (!(obj is MDToken))
				return false;
			return Equals((MDToken)obj);
		}

		/// <inheritdoc/>
		public override int GetHashCode() => (int)token;

		/// <inheritdoc/>
		public override string ToString() => token.ToString("X8");
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Multi file resource element info
	/// </summary>
	public readonly struct MultiResourceInfo {
		/// <summary>
		/// Gets the resource name
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Gets the type code
		/// </summary>
		public ResourceTypeCode TypeCode { get; }

		/// <summary>
		/// Gets the user type name if <see cref="TypeCode"/> is &gt;= <see cref="ResourceTypeCode.UserTypes"/>
		/// </summary>
		public string UserTypeName { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name of resource</param>
		/// <param name="typeCode">Type code</param>
		/// <param name="userTypeName">User type or null if it's not a <see cref="ResourceTypeCode.UserTypes"/></param>
		public MultiResourceInfo(string name, ResourceTypeCode typeCode, string? userTypeName) {
			Name = name ?? throw new ArgumentNullException(nameof(name));
			TypeCode = typeCode;
			UserTypeName = userTypeName ?? string.Empty;
		}
	}

	/// <summary>
	/// Multi-file resource data header base class
	/// </summary>
	public abstract class MultiResourceDataHeaderData : StructureData {
		const string NAME = "MultiResourceDataHeader";

		/// <summary>
		/// Gets the owner <see cref="DotNetMultiFileResources"/> instance
		/// </summary>
		public DotNetMultiFileResources ResourceProvider { get; }

		/// <summary>
		/// Gets resource info
		/// </summary>
		public MultiResourceInfo ResourceInfo { get; }

		/// <summary>Type code</summary>
		public abstract StructField<ResourceTypeCodeData> TypeCode { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="resourceInfo">Resource info</param>
		/// <param name="span">Span</param>
		protected MultiResourceDataHeaderData(DotNetMultiFileResources resourceProvider, MultiResourceInfo resourceInfo, HexBufferSpan span)
			: base(NAME, span) {
			ResourceProvider = resourceProvider ?? throw new ArgumentNullException(nameof(resourceProvider));
			ResourceInfo = resourceInfo;
		}
	}

	/// <summary>
	/// Multi-file resource data header (everything that's not a string, byte array, stream)
	/// </summary>
	public class MultiResourceSimplDataHeaderData : MultiResourceDataHeaderData {
		/// <summary>Type code</summary>
		public override StructField<ResourceTypeCodeData> TypeCode { get; }
		/// <summary>Content</summary>
		public StructField Content { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="resourceInfo">Resource info</param>
		/// <param name="span">Span</param>
		/// <param name="dataPosition">Position of data which immediately follows the 7-bit encoded type code</param>
		public MultiResourceSimplDataHeaderData(DotNetMultiFileResources resourceProvider, MultiResourceInfo resourceInfo, HexBufferSpan span, HexPosition dataPosition)
			: base(resourceProvider, resourceInfo, span) {
			// Don't use Contains() since data length could be 0
			if (dataPosition < span.Start || dataPosition > span.End)
				throw new ArgumentOutOfRangeException(nameof(dataPosition));
			var typeCodeSpan = new HexBufferSpan(span.Buffer, HexSpan.FromBounds(span.Start, dataPosition));
			TypeCode = new StructField<ResourceTypeCodeData>("TypeCode", ResourceTypeCodeData.Create(typeCodeSpan));

			var pos = typeCodeSpan.Span.Start;
			var typeCode = (ResourceTypeCode)(Utils.Read7BitEncodedInt32(span.Buffer, ref pos) ?? -1);
			var dataSpan = new HexBufferSpan(span.Buffer, HexSpan.FromBounds(dataPosition, span.End));
			switch (typeCode) {
			case ResourceTypeCode.String:
				Debug.Fail($"Use {nameof(MultiResourceStringDataHeaderData)}");
				goto default;

			case ResourceTypeCode.ByteArray:
			case ResourceTypeCode.Stream:
				Debug.Fail($"Use {nameof(MultiResourceArrayDataHeaderData)}");
				goto default;

			case ResourceTypeCode.Boolean:
				Content = new StructField<BooleanData>("Content", new BooleanData(dataSpan));
				break;

			case ResourceTypeCode.Char:
				Content = new StructField<CharData>("Content", new CharData(dataSpan));
				break;

			case ResourceTypeCode.Byte:
				Content = new StructField<ByteData>("Content", new ByteData(dataSpan));
				break;

			case ResourceTypeCode.SByte:
				Content = new StructField<SByteData>("Content", new SByteData(dataSpan));
				break;

			case ResourceTypeCode.Int16:
				Content = new StructField<Int16Data>("Content", new Int16Data(dataSpan));
				break;

			case ResourceTypeCode.UInt16:
				Content = new StructField<UInt16Data>("Content", new UInt16Data(dataSpan));
				break;

			case ResourceTypeCode.Int32:
				Content = new StructField<Int32Data>("Content", new Int32Data(dataSpan));
				break;

			case ResourceTypeCode.UInt32:
				Content = new StructField<UInt32Data>("Content", new UInt32Data(dataSpan));
				break;

			case ResourceTypeCode.Int64:
				Content = new StructField<Int64Data>("Content", new Int64Data(dataSpan));
				break;

			case ResourceTypeCode.UInt64:
				Content = new StructField<UInt64Data>("Content", new UInt64Data(dataSpan));
				break;

			case ResourceTypeCode.Single:
				Content = new StructField<SingleData>("Content", new SingleData(dataSpan));
				break;

			case ResourceTypeCode.Double:
				Content = new StructField<DoubleData>("Content", new DoubleData(dataSpan));
				break;

			case ResourceTypeCode.Decimal:
				Content = new StructField<DecimalData>("Content", new DecimalData(dataSpan));
				break;

			case ResourceTypeCode.DateTime:
				Content = new StructField<DateTimeData>("Content", new DateTimeData(dataSpan));
				break;

			case ResourceTypeCode.TimeSpan:
				Content = new StructField<TimeSpanData>("Content", new TimeSpanData(dataSpan));
				break;

			case ResourceTypeCode.Null:
			default:
				Content = new StructField<VirtualArrayData<ByteData>>("Content", ArrayData.CreateVirtualByteArray(dataSpan));
				break;
			}

			Fields = new BufferField[] {
				TypeCode,
				Content,
			};
		}
	}

	/// <summary>
	/// Multi-file resource data header (strings)
	/// </summary>
	public class MultiResourceStringDataHeaderData : MultiResourceDataHeaderData {
		/// <summary>Type code</summary>
		public override StructField<ResourceTypeCodeData> TypeCode { get; }
		/// <summary>Content</summary>
		public StructField<Bit7EncodedStringData> Content { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="resourceInfo">Resource info</param>
		/// <param name="span">Span</param>
		/// <param name="lengthSpan">Span of 7-bit encoded string length</param>
		/// <param name="stringSpan">Span of string data (UTF-8)</param>
		public MultiResourceStringDataHeaderData(DotNetMultiFileResources resourceProvider, MultiResourceInfo resourceInfo, HexBufferSpan span, HexSpan lengthSpan, HexSpan stringSpan)
			: base(resourceProvider, resourceInfo, span) {
			if (!span.Span.Contains(lengthSpan))
				throw new ArgumentOutOfRangeException(nameof(lengthSpan));
			if (!span.Span.Contains(stringSpan))
				throw new ArgumentOutOfRangeException(nameof(stringSpan));
			if (lengthSpan.End != stringSpan.Start)
				throw new ArgumentOutOfRangeException(nameof(stringSpan));
			var typeCodeSpan = new HexBufferSpan(span.Buffer, HexSpan.FromBounds(span.Start, lengthSpan.Start));
			TypeCode = new StructField<ResourceTypeCodeData>("TypeCode", ResourceTypeCodeData.Create(typeCodeSpan));
			Content = new StructField<Bit7EncodedStringData>("Content", new Bit7EncodedStringData(span.Buffer, lengthSpan, stringSpan, Encoding.UTF8));
			Fields = new BufferField[] {
				TypeCode,
				Content,
			};
		}
	}

	/// <summary>
	/// Multi-file resource data header (byte arrays and streams)
	/// </summary>
	public class MultiResourceArrayDataHeaderData : MultiResourceDataHeaderData {
		/// <summary>Type code</summary>
		public override StructField<ResourceTypeCodeData> TypeCode { get; }
		/// <summary>Content length</summary>
		public StructField<UInt32Data> ContentLength { get; }
		/// <summary>Content</summary>
		public StructField<VirtualArrayData<ByteData>> Content { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="resourceInfo">Resource info</param>
		/// <param name="span">Span</param>
		/// <param name="lengthPosition">Position of 32-bit content length which immediately follows the 7-bit encoded type code</param>
		public MultiResourceArrayDataHeaderData(DotNetMultiFileResources resourceProvider, MultiResourceInfo resourceInfo, HexBufferSpan span, HexPosition lengthPosition)
			: base(resourceProvider, resourceInfo, span) {
			var typeCodeSpan = new HexBufferSpan(span.Buffer, HexSpan.FromBounds(span.Start, lengthPosition));
			TypeCode = new StructField<ResourceTypeCodeData>("TypeCode", ResourceTypeCodeData.Create(typeCodeSpan));
			ContentLength = new StructField<UInt32Data>("ContentLength", new UInt32Data(span.Buffer, lengthPosition));
			var arraySpan = new HexBufferSpan(span.Buffer, HexSpan.FromBounds(lengthPosition + 4, span.End));
			Content = new StructField<VirtualArrayData<ByteData>>("Content", ArrayData.CreateVirtualByteArray(arraySpan));
			Fields = new BufferField[] {
				TypeCode,
				ContentLength,
				Content,
			};
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Multi-file .NET resource name and data offset
	/// </summary>
	public sealed class MultiResourceUnicodeNameAndOffsetData : StructureData {
		const string NAME = "MultiResourceNameData";

		/// <summary>
		/// Gets the owner <see cref="DotNetMultiFileResources"/> instance
		/// </summary>
		public DotNetMultiFileResources ResourceProvider { get; }

		/// <summary>Gets the resource name</summary>
		public StructField<Bit7EncodedStringData> ResourceName { get; }
		/// <summary>Gets the data offset</summary>
		public StructField<UInt32Data> DataOffset { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="resourceProvider">Owner</param>
		/// <param name="buffer">Buffer</param>
		/// <param name="lengthSpan">Span of 7-bit encoded length</param>
		/// <param name="stringSpan">Span of string data</param>
		public MultiResourceUnicodeNameAndOffsetData(DotNetMultiFileResources resourceProvider, HexBuffer buffer, HexSpan lengthSpan, HexSpan stringSpan)
			: base(NAME, new HexBufferSpan(buffer, HexSpan.FromBounds(lengthSpan.Start, stringSpan.End + 4))) {
			ResourceProvider = resourceProvider ?? throw new ArgumentNullException(nameof(resourceProvider));
			ResourceName = new StructField<Bit7EncodedStringData>("ResourceName", new Bit7EncodedStringData(buffer, lengthSpan, stringSpan, Encoding.Unicode));
			DataOffset = new StructField<UInt32Data>("DataOffset", new UInt32Data(buffer, stringSpan.End));
			Fields = new BufferField[] {
				ResourceName,
				DataOffset,
			};
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// #Pdb heap header
	/// </summary>
	public abstract class PdbStreamHeaderData : StructureData {
		const string NAME = "PortablePdb";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected PdbStreamHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>PDB id</summary>
		public abstract StructField<PortablePdbIdData> PdbId { get; }
		/// <summary>EntryPoint</summary>
		public abstract StructField<TokenData> EntryPoint { get; }
		/// <summary>ReferencedTypeSystemTables</summary>
		public abstract StructField<UInt64FlagsData> ReferencedTypeSystemTables { get; }
		/// <summary>TypeSystemTableRows</summary>
		public abstract StructField<ArrayData<UInt32Data>> TypeSystemTableRows { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Predefined .NET <see cref="BufferData"/> ids
	/// </summary>
	public static class PredefinedDotNetDataIds {
		/// <summary><see cref="DotNetCor20Data"/></summary>
		public const string Cor20 = nameof(Cor20);

		/// <summary><see cref="DotNetMetadataHeaderData"/></summary>
		public const string MetadataHeader = nameof(MetadataHeader);

		/// <summary><see cref="VirtualArrayData{TData}"/> of bytes (<see cref="ByteData"/>)</summary>
		public const string StrongNameSignature = nameof(StrongNameSignature);

		/// <summary><see cref="DotNetMultiFileResourceHeaderData"/></summary>
		public const string MultiFileResource = nameof(MultiFileResource);
	}
}

// from dnlib

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Type of resource
	/// </summary>
	public enum ResourceTypeCode {
		/// <summary>
		/// null
		/// </summary>
		Null		= 0,

		/// <summary>
		/// <see cref="string"/>
		/// </summary>
		String		= 1,

		/// <summary>
		/// <see cref="bool"/>
		/// </summary>
		Boolean		= 2,

		/// <summary>
		/// <see cref="char"/>
		/// </summary>
		Char		= 3,

		/// <summary>
		/// <see cref="byte"/>
		/// </summary>
		Byte		= 4,

		/// <summary>
		/// <see cref="sbyte"/>
		/// </summary>
		SByte		= 5,

		/// <summary>
		/// <see cref="short"/>
		/// </summary>
		Int16		= 6,

		/// <summary>
		/// <see cref="ushort"/>
		/// </summary>
		UInt16		= 7,

		/// <summary>
		/// <see cref="int"/>
		/// </summary>
		Int32		= 8,

		/// <summary>
		/// <see cref="uint"/>
		/// </summary>
		UInt32		= 9,

		/// <summary>
		/// <see cref="long"/>
		/// </summary>
		Int64		= 0x0A,

		/// <summary>
		/// <see cref="ulong"/>
		/// </summary>
		UInt64		= 0x0B,

		/// <summary>
		/// <see cref="float"/>
		/// </summary>
		Single		= 0x0C,

		/// <summary>
		/// <see cref="double"/>
		/// </summary>
		Double		= 0x0D,

		/// <summary>
		/// <see cref="decimal"/>
		/// </summary>
		Decimal		= 0x0E,

		/// <summary>
		/// <see cref="DateTime"/>
		/// </summary>
		DateTime	= 0x0F,

		/// <summary>
		/// <see cref="TimeSpan"/>
		/// </summary>
		TimeSpan	= 0x10,

		/// <summary>
		/// <see cref="byte"/> array
		/// </summary>
		ByteArray	= 0x20,

		/// <summary>
		/// <see cref="Stream"/>
		/// </summary>
		Stream		= 0x21,

		/// <summary>
		/// Start of user types
		/// </summary>
		UserTypes	= 0x40,
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// <see cref="ResourceTypeCode"/> data
	/// </summary>
	public abstract class ResourceTypeCodeData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected ResourceTypeCodeData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Creates a <see cref="ResourceTypeCodeData"/>
		/// </summary>
		/// <param name="span">Span</param>
		/// <returns></returns>
		public static ResourceTypeCodeData Create(HexBufferSpan span) {
			var pos = span.Start.Position;
			var value = Utils.Read7BitEncodedInt32(span.Buffer, ref pos);
			if (value is null || value.Value < (int)ResourceTypeCode.UserTypes)
				return new KnownResourceTypeCodeData(span);
			return new UserTypeResourceTypeCodeData(span);
		}
	}

	/// <summary>
	/// Known <see cref="ResourceTypeCode"/> data (not a user type)
	/// </summary>
	public sealed class KnownResourceTypeCodeData : ResourceTypeCodeData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public KnownResourceTypeCodeData(HexBufferSpan span)
			: base(span) {
		}

		static readonly ReadOnlyCollection<EnumFieldInfo> typeCodeEnumFieldInfos = new ReadOnlyCollection<EnumFieldInfo>(new EnumFieldInfo[] {
			new EnumFieldInfo((ulong)ResourceTypeCode.Null, "Null"),
			new EnumFieldInfo((ulong)ResourceTypeCode.String, "String"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Boolean, "Boolean"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Char, "Char"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Byte, "Byte"),
			new EnumFieldInfo((ulong)ResourceTypeCode.SByte, "SByte"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Int16, "Int16"),
			new EnumFieldInfo((ulong)ResourceTypeCode.UInt16, "UInt16"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Int32, "Int32"),
			new EnumFieldInfo((ulong)ResourceTypeCode.UInt32, "UInt32"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Int64, "Int64"),
			new EnumFieldInfo((ulong)ResourceTypeCode.UInt64, "UInt64"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Single, "Single"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Double, "Double"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Decimal, "Decimal"),
			new EnumFieldInfo((ulong)ResourceTypeCode.DateTime, "DateTime"),
			new EnumFieldInfo((ulong)ResourceTypeCode.TimeSpan, "TimeSpan"),
			new EnumFieldInfo((ulong)ResourceTypeCode.ByteArray, "ByteArray"),
			new EnumFieldInfo((ulong)ResourceTypeCode.Stream, "Stream"),
		});

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var pos = Span.Start.Position;
			var value = Utils.Read7BitEncodedInt32(Span.Buffer, ref pos);
			if (value is null)
				formatter.WriteUnknownValue();
			else
				formatter.WriteEnum((ulong)value.Value, typeCodeEnumFieldInfos);
		}
	}

	/// <summary>
	/// <see cref="ResourceTypeCode.UserTypes"/> data
	/// </summary>
	public sealed class UserTypeResourceTypeCodeData : ResourceTypeCodeData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		public UserTypeResourceTypeCodeData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var pos = Span.Start.Position;
			var value = Utils.Read7BitEncodedInt32(Span.Buffer, ref pos);
			if (value is null || value.Value < (int)ResourceTypeCode.UserTypes)
				formatter.WriteUnknownValue();
			else
				formatter.Write("UserType" + (value.Value - (int)ResourceTypeCode.UserTypes).ToString(), PredefinedClassifiedTextTags.EnumField);
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// A <see cref="DateTime"/>
	/// </summary>
	public class DateTimeData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public DateTimeData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public DateTimeData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		static DateTime ReadDateTime(HexBuffer buffer, HexPosition position) =>
			DateTime.FromBinary(buffer.ReadInt64(position));

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public DateTime ReadValue() => ReadDateTime(Span.Buffer, Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			formatter.WriteUInt64(Span.Buffer.ReadUInt64(Span.Start));
			formatter.WriteSpace();
			formatter.Write("(", PredefinedClassifiedTextTags.Punctuation);
			formatter.Write(ReadValue().ToString(), PredefinedClassifiedTextTags.Text);
			formatter.Write(")", PredefinedClassifiedTextTags.Punctuation);
		}
	}

	/// <summary>
	/// A <see cref="TimeSpan"/>
	/// </summary>
	public class TimeSpanData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public TimeSpanData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 8)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public TimeSpanData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 8))) {
		}

		static TimeSpan ReadTimeSpan(HexBuffer buffer, HexPosition position) =>
			new TimeSpan(buffer.ReadInt64(position));

		/// <summary>
		/// Reads the value
		/// </summary>
		/// <returns></returns>
		public TimeSpan ReadValue() => ReadTimeSpan(Span.Buffer, Span.Start);

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			formatter.WriteUInt64(Span.Buffer.ReadUInt64(Span.Start));
			formatter.WriteSpace();
			formatter.Write("(", PredefinedClassifiedTextTags.Punctuation);
			formatter.Write(ReadValue().ToString(), PredefinedClassifiedTextTags.Text);
			formatter.Write(")", PredefinedClassifiedTextTags.Punctuation);
		}
	}

	/// <summary>
	/// Portable PDB Id (20 bytes)
	/// </summary>
	public sealed class PortablePdbIdData : SimpleData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public PortablePdbIdData(HexBufferSpan span)
			: base(span) {
			if (span.Length != 20)
				throw new ArgumentOutOfRangeException();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public PortablePdbIdData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 20))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var buffer = Span.Buffer;
			var pos = Span.Span.Start;
			var end = Span.Span.End;
			while (pos < end)
				formatter.Write(buffer.ReadByte(pos++).ToString("X2"), PredefinedClassifiedTextTags.Number);
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// A <see cref="Guid"/>
	/// </summary>
	public class GuidData : StructureData {
		const string NAME = "Guid";

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>Guid.A</summary>
		public StructField<UInt32Data> A { get; }
		/// <summary>Guid.B</summary>
		public StructField<UInt16Data> B { get; }
		/// <summary>Guid.C</summary>
		public StructField<UInt16Data> C { get; }
		/// <summary>Guid.D</summary>
		public StructField<ByteData> D { get; }
		/// <summary>Guid.E</summary>
		public StructField<ByteData> E { get; }
		/// <summary>Guid.F</summary>
		public StructField<ByteData> F { get; }
		/// <summary>Guid.G</summary>
		public StructField<ByteData> G { get; }
		/// <summary>Guid.H</summary>
		public StructField<ByteData> H { get; }
		/// <summary>Guid.I</summary>
		public StructField<ByteData> I { get; }
		/// <summary>Guid.J</summary>
		public StructField<ByteData> J { get; }
		/// <summary>Guid.K</summary>
		public StructField<ByteData> K { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public GuidData(HexBufferSpan span)
			: base(NAME, span) {
			if (span.Length != 16)
				throw new ArgumentOutOfRangeException(nameof(span));
			var buffer = span.Buffer;
			var pos = span.Span.Start;
			A = new StructField<UInt32Data>("A", new UInt32Data(buffer, pos));
			B = new StructField<UInt16Data>("B", new UInt16Data(buffer, pos + 4));
			C = new StructField<UInt16Data>("C", new UInt16Data(buffer, pos + 6));
			D = new StructField<ByteData>("D", new ByteData(buffer, pos + 8));
			E = new StructField<ByteData>("E", new ByteData(buffer, pos + 9));
			F = new StructField<ByteData>("F", new ByteData(buffer, pos + 0x0A));
			G = new StructField<ByteData>("G", new ByteData(buffer, pos + 0x0B));
			H = new StructField<ByteData>("H", new ByteData(buffer, pos + 0x0C));
			I = new StructField<ByteData>("I", new ByteData(buffer, pos + 0x0D));
			J = new StructField<ByteData>("J", new ByteData(buffer, pos + 0x0E));
			K = new StructField<ByteData>("K", new ByteData(buffer, pos + 0x0F));
			Fields = new BufferField[] {
				A,
				B,
				C,
				D,
				E,
				F,
				G,
				H,
				I,
				J,
				K,
			};
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public GuidData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 16))) {
		}
	}
}

// from dnlib

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// The metadata tables
	/// </summary>
	public enum Table : byte {
		/// <summary>Module table (00h)</summary>
		Module,
		/// <summary>TypeRef table (01h)</summary>
		TypeRef,
		/// <summary>TypeDef table (02h)</summary>
		TypeDef,
		/// <summary>FieldPtr table (03h)</summary>
		FieldPtr,
		/// <summary>Field table (04h)</summary>
		Field,
		/// <summary>MethodPtr table (05h)</summary>
		MethodPtr,
		/// <summary>Method table (06h)</summary>
		Method,
		/// <summary>ParamPtr table (07h)</summary>
		ParamPtr,
		/// <summary>Param table (08h)</summary>
		Param,
		/// <summary>InterfaceImpl table (09h)</summary>
		InterfaceImpl,
		/// <summary>MemberRef table (0Ah)</summary>
		MemberRef,
		/// <summary>Constant table (0Bh)</summary>
		Constant,
		/// <summary>CustomAttribute table (0Ch)</summary>
		CustomAttribute,
		/// <summary>FieldMarshal table (0Dh)</summary>
		FieldMarshal,
		/// <summary>DeclSecurity table (0Eh)</summary>
		DeclSecurity,
		/// <summary>ClassLayout table (0Fh)</summary>
		ClassLayout,
		/// <summary>FieldLayout table (10h)</summary>
		FieldLayout,
		/// <summary>StandAloneSig table (11h)</summary>
		StandAloneSig,
		/// <summary>EventMap table (12h)</summary>
		EventMap,
		/// <summary>EventPtr table (13h)</summary>
		EventPtr,
		/// <summary>Event table (14h)</summary>
		Event,
		/// <summary>PropertyMap table (15h)</summary>
		PropertyMap,
		/// <summary>PropertyPtr table (16h)</summary>
		PropertyPtr,
		/// <summary>Property table (17h)</summary>
		Property,
		/// <summary>MethodSemantics table (18h)</summary>
		MethodSemantics,
		/// <summary>MethodImpl table (19h)</summary>
		MethodImpl,
		/// <summary>ModuleRef table (1Ah)</summary>
		ModuleRef,
		/// <summary>TypeSpec table (1Bh)</summary>
		TypeSpec,
		/// <summary>ImplMap table (1Ch)</summary>
		ImplMap,
		/// <summary>FieldRVA table (1Dh)</summary>
		FieldRVA,
		/// <summary>ENCLog table (1Eh)</summary>
		ENCLog,
		/// <summary>ENCMap table (1Fh)</summary>
		ENCMap,
		/// <summary>Assembly table (20h)</summary>
		Assembly,
		/// <summary>AssemblyProcessor table (21h)</summary>
		AssemblyProcessor,
		/// <summary>AssemblyOS table (22h)</summary>
		AssemblyOS,
		/// <summary>AssemblyRef table (23h)</summary>
		AssemblyRef,
		/// <summary>AssemblyRefProcessor table (24h)</summary>
		AssemblyRefProcessor,
		/// <summary>AssemblyRefOS table (25h)</summary>
		AssemblyRefOS,
		/// <summary>File table (26h)</summary>
		File,
		/// <summary>ExportedType table (27h)</summary>
		ExportedType,
		/// <summary>ManifestResource table (28h)</summary>
		ManifestResource,
		/// <summary>NestedClass table (29h)</summary>
		NestedClass,
		/// <summary>GenericParam table (2Ah)</summary>
		GenericParam,
		/// <summary>MethodSpec table (2Bh)</summary>
		MethodSpec,
		/// <summary>GenericParamConstraint table (2Ch)</summary>
		GenericParamConstraint,

		/// <summary>(Portable PDB) Document table (30h)</summary>
		Document = 0x30,
		/// <summary>(Portable PDB) MethodDebugInformation table (31h)</summary>
		MethodDebugInformation,
		/// <summary>(Portable PDB) LocalScope table (32h)</summary>
		LocalScope,
		/// <summary>(Portable PDB) LocalVariable table (33h)</summary>
		LocalVariable,
		/// <summary>(Portable PDB) LocalConstant table (34h)</summary>
		LocalConstant,
		/// <summary>(Portable PDB) ImportScope table (35h)</summary>
		ImportScope,
		/// <summary>(Portable PDB) StateMachineMethod table (36h)</summary>
		StateMachineMethod,
		/// <summary>(Portable PDB) CustomDebugInformation table (37h)</summary>
		CustomDebugInformation,
	}
}

// from dnlib


namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Info about one MD table
	/// </summary>
	public sealed class TableInfo {
		/// <summary>
		/// Returns the table type
		/// </summary>
		public Table Table { get; }

		/// <summary>
		/// Returns the total size of a row in bytes
		/// </summary>
		public int RowSize { get; }

		/// <summary>
		/// Returns all the columns
		/// </summary>
		public ReadOnlyCollection<ColumnInfo> Columns { get; }

		/// <summary>
		/// Returns the name of the table
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">Table type</param>
		/// <param name="name">Table name</param>
		/// <param name="columns">All columns</param>
		/// <param name="rowSize">Row size</param>
		public TableInfo(Table table, string name, ColumnInfo[] columns, int rowSize = 0) {
			if (columns is null)
				throw new ArgumentNullException(nameof(columns));
			Table = table;
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Columns = new ReadOnlyCollection<ColumnInfo>(columns);
			RowSize = rowSize;
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET table record
	/// </summary>
	public sealed class TableRecordData : StructureData {
		/// <summary>
		/// Gets the token
		/// </summary>
		public MDToken Token { get; }

		/// <summary>
		/// Gets the fields
		/// </summary>
		protected override BufferField[] Fields { get; }

		/// <summary>
		/// Gets the owner heap
		/// </summary>
		public TablesHeap TablesHeap { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="tableName">Name of table</param>
		/// <param name="token">Token</param>
		/// <param name="span">Span</param>
		/// <param name="fields">Fields</param>
		/// <param name="tablesHeap">Owner heap</param>
		public TableRecordData(string tableName, MDToken token, HexBufferSpan span, BufferField[] fields, TablesHeap tablesHeap)
			: base(tableName, span) {
			if (fields is null)
				throw new ArgumentNullException(nameof(fields));
			if (fields.Length == 0)
				throw new ArgumentOutOfRangeException(nameof(fields));
			Token = token;
			Fields = fields;
			TablesHeap = tablesHeap ?? throw new ArgumentNullException(nameof(tablesHeap));
		}

		/// <summary>
		/// Writes the name
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteName(HexFieldFormatter formatter) {
			formatter.Write(Token.Table.ToString(), PredefinedClassifiedTextTags.ValueType);
			formatter.WriteArrayField(Token.Rid);
		}

		/// <summary>
		/// Reads a column, treating the column value as an unsigned integer
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint ReadColumn(int index) {
			var mdTable = TablesHeap.MDTables[(int)Token.Table];
			if ((uint)index >= (uint)mdTable.Columns.Count)
				throw new ArgumentOutOfRangeException(nameof(index));
			var column = mdTable.Columns[index];
			switch (column.Size) {
			case 1: return Span.Buffer.ReadByte(Span.Start + column.Offset);
			case 2: return Span.Buffer.ReadUInt16(Span.Start + column.Offset);
			case 4: return Span.Buffer.ReadUInt32(Span.Start + column.Offset);
			default: throw new InvalidOperationException();
			}
		}
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET tables stream header
	/// </summary>
	public abstract class TablesHeaderData : StructureData {
		const string NAME = "MiniMdSchema";

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Span</param>
		protected TablesHeaderData(HexBufferSpan span)
			: base(NAME, span) {
		}

		/// <summary>m_ulReserved</summary>
		public abstract StructField<UInt32Data> Reserved { get; }
		/// <summary>m_major</summary>
		public abstract StructField<ByteData> MajorVersion { get; }
		/// <summary>m_minor</summary>
		public abstract StructField<ByteData> MinorVersion { get; }
		/// <summary>m_heaps</summary>
		public abstract StructField<ByteFlagsData> Flags { get; }
		/// <summary>m_rid</summary>
		public abstract StructField<ByteData> Log2Rid { get; }
		/// <summary>m_maskvalid</summary>
		public abstract StructField<UInt64FlagsData> ValidMask { get; }
		/// <summary>m_sorted</summary>
		public abstract StructField<UInt64FlagsData> SortedMask { get; }
		/// <summary>Extra data or null if there was no extra data</summary>
		public abstract StructField<UInt32Data>? ExtraData { get; }
		/// <summary>true if <see cref="ExtraData"/> field exists in header and isn't null</summary>
		public bool HasExtraData => ExtraData is not null;
		/// <summary>Rows</summary>
		public abstract StructField<ArrayData<UInt32Data>> Rows { get; }
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// Metadata tables type
	/// </summary>
	public enum TablesHeapType {
		/// <summary>
		/// Compressed (#~)
		/// </summary>
		Compressed,

		/// <summary>
		/// Edit n' Continue (#-)
		/// </summary>
		ENC,
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	/// <summary>
	/// .NET metadata token
	/// </summary>
	public class TokenData : UInt32Data {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		public TokenData(HexBufferSpan span)
			: base(span) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		public TokenData(HexBuffer buffer, HexPosition position)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4))) {
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteToken(ReadValue());

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var mdHeaders = file.GetHeaders<DotNetMetadataHeaders>();
			if (mdHeaders is null)
				return null;
			var tablesStream = mdHeaders.TablesStream;
			if (tablesStream is null)
				return null;
			var token = new MDToken(ReadValue());
			if ((uint)token.Table >= (uint)tablesStream.MDTables.Count)
				return null;
			var mdTable = tablesStream.MDTables[(int)token.Table];
			if (!mdTable.IsValidRID(token.Rid))
				return null;
			return new HexSpan(mdTable.Span.Start + (token.Rid - 1) * mdTable.RowSize, mdTable.RowSize);
		}
	}

	/// <summary>
	/// Coded .NET metadata token
	/// </summary>
	public abstract class CodedTokenData : SimpleData {
		readonly CodedToken codedToken;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="codedToken">Coded token info</param>
		protected CodedTokenData(HexBufferSpan span, CodedToken codedToken)
			: base(span) => this.codedToken = codedToken ?? throw new ArgumentNullException(nameof(codedToken));

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected abstract uint ReadTokenValue();

		/// <summary>
		/// Writes an error
		/// </summary>
		/// <param name="formatter">Formatter</param>
		protected abstract void WriteValueError(HexFieldFormatter formatter);

		MDToken? ReadToken() {
			if (!codedToken.Decode(ReadTokenValue(), out MDToken token))
				return null;
			return token;
		}

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) {
			var token = ReadToken();
			if (token is not null)
				formatter.WriteToken(token.Value.Raw);
			else
				WriteValueError(formatter);
		}

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var tablesStream = file.GetHeaders<DotNetMetadataHeaders>()?.TablesStream;
			if (tablesStream is null)
				return null;
			var token = ReadToken();
			if (token is null)
				return null;
			if ((uint)token.Value.Table >= (uint)tablesStream.MDTables.Count)
				return null;
			var mdTable = tablesStream.MDTables[(int)token.Value.Table];
			if (!mdTable.IsValidRID(token.Value.Rid))
				return null;
			return new HexSpan(mdTable.Span.Start + (token.Value.Rid - 1) * mdTable.RowSize, mdTable.RowSize);
		}
	}

	/// <summary>
	/// 16-bit coded .NET metadata token
	/// </summary>
	public class CodedToken16Data : CodedTokenData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="codedToken">Coded token info</param>
		public CodedToken16Data(HexBufferSpan span, CodedToken codedToken)
			: base(span, codedToken) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="codedToken">Coded token info</param>
		public CodedToken16Data(HexBuffer buffer, HexPosition position, CodedToken codedToken)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2)), codedToken) {
		}

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadTokenValue() => Span.Buffer.ReadUInt16(Span.Start);

		/// <summary>
		/// Writes an error
		/// </summary>
		/// <param name="formatter">Formatter</param>
		protected override void WriteValueError(HexFieldFormatter formatter) => formatter.WriteUInt16((ushort)ReadTokenValue());
	}

	/// <summary>
	/// 32-bit coded .NET metadata token
	/// </summary>
	public class CodedToken32Data : CodedTokenData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="codedToken">Coded token info</param>
		public CodedToken32Data(HexBufferSpan span, CodedToken codedToken)
			: base(span, codedToken) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="codedToken">Coded token info</param>
		public CodedToken32Data(HexBuffer buffer, HexPosition position, CodedToken codedToken)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4)), codedToken) {
		}

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadTokenValue() => Span.Buffer.ReadUInt32(Span.Start);

		/// <summary>
		/// Writes an error
		/// </summary>
		/// <param name="formatter">Formatter</param>
		protected override void WriteValueError(HexFieldFormatter formatter) => formatter.WriteUInt32(ReadTokenValue());
	}

	/// <summary>
	/// .NET table rid
	/// </summary>
	public abstract class RidData : SimpleData {
		readonly Table table;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="table">Table</param>
		protected RidData(HexBufferSpan span, Table table)
			: base(span) => this.table = table;

		/// <summary>
		/// Reads the rid
		/// </summary>
		/// <returns></returns>
		protected abstract uint ReadRidValue();

		MDToken ReadToken() => new MDToken(table, ReadRidValue());

		/// <summary>
		/// Writes the value
		/// </summary>
		/// <param name="formatter">Formatter</param>
		public override void WriteValue(HexFieldFormatter formatter) => formatter.WriteToken(ReadToken().Raw);

		/// <summary>
		/// Returns the span the field value references or null. The span can be empty.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns></returns>
		public override HexSpan? GetFieldReferenceSpan(HexBufferFile file) {
			var tablesStream = file.GetHeaders<DotNetMetadataHeaders>()?.TablesStream;
			if (tablesStream is null)
				return null;
			var token = ReadToken();
			if ((uint)token.Table >= (uint)tablesStream.MDTables.Count)
				return null;
			var mdTable = tablesStream.MDTables[(int)token.Table];
			if (!mdTable.IsValidRID(token.Rid))
				return null;
			return new HexSpan(mdTable.Span.Start + (token.Rid - 1) * mdTable.RowSize, mdTable.RowSize);
		}
	}

	/// <summary>
	/// 16-bit .NET table rid
	/// </summary>
	public class Rid16Data : RidData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="table">Table</param>
		public Rid16Data(HexBufferSpan span, Table table)
			: base(span, table) {
			if (span.Length != 2)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="table">Table</param>
		public Rid16Data(HexBuffer buffer, HexPosition position, Table table)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 2)), table) {
		}

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadRidValue() => Span.Buffer.ReadUInt16(Span.Start);
	}

	/// <summary>
	/// 32-bit .NET table rid
	/// </summary>
	public class Rid32Data : RidData {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="span">Data span</param>
		/// <param name="table">Table</param>
		public Rid32Data(HexBufferSpan span, Table table)
			: base(span, table) {
			if (span.Length != 4)
				throw new ArgumentOutOfRangeException(nameof(span));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="buffer">Buffer</param>
		/// <param name="position">Position</param>
		/// <param name="table">Table</param>
		public Rid32Data(HexBuffer buffer, HexPosition position, Table table)
			: this(new HexBufferSpan(buffer, new HexSpan(position, 4)), table) {
		}

		/// <summary>
		/// Reads the token value
		/// </summary>
		/// <returns></returns>
		protected override uint ReadRidValue() => Span.Buffer.ReadUInt32(Span.Start);
	}
}

namespace dnSpy.Contracts.Hex.Files.DotNet {
	static class Utils {
		public static int? Read7BitEncodedInt32(HexBuffer buffer, ref HexPosition position) {
			uint val = 0;
			int bits = 0;
			for (int i = 0; i < 5; i++) {
				byte b = buffer.ReadByte(position++);
				val |= (uint)(b & 0x7F) << bits;
				if ((b & 0x80) == 0)
					return (int)val;
				bits += 7;
			}
			return null;
		}

		// #US / #Blob
		public static uint ReadCompressedUInt32(HexBuffer buffer, ref HexPosition position) {
			byte b = buffer.ReadByte(position++);
			if ((b & 0x80) == 0)
				return b;

			if ((b & 0xC0) == 0x80)
				return (uint)((b & 0x3F) << 8) | buffer.ReadByte(position++);

			// The encoding 111x isn't allowed but the CLR sometimes doesn't verify this
			// and just assumes it's 110x. Don't fail if it's 111x, just assume it's 110x.

			return (uint)(((b & 0x1F) << 24) | (buffer.ReadByte(position++) << 16) |
					(buffer.ReadByte(position++) << 8) | buffer.ReadByte(position++));
		}
	}
}

namespace dnSpy.Contracts.Hex.Editor
{
    using System;
    using Microsoft.VisualStudio.Text.Editor;

    [Flags]
    public enum DisplayHexLineOptions
    {
        None = 0,
        CanRecreateBufferLines = 0x00000001,
    }

    public enum HexColumnLineKind
    {
        None = 0,
        Solid = 1,
        Dashed_1_1 = 2,
        Dashed_2_2 = 3,
        Dashed_3_3 = 4,
        Dashed_4_4 = 5,
    }

    [Flags]
    public enum HexMoveToFlags
    {
        None = 0,
        CaptureHorizontalPosition = 1,
        InsertionPosition = 2,
    }

    public readonly struct HexCaretPosition : IEquatable<HexCaretPosition>
    {
        public bool IsDefault => Position.IsDefault;
        public HexColumnPosition Position { get; }
        public HexCaretPosition(HexColumnPosition position) => Position = position;
        public static bool operator ==(HexCaretPosition a, HexCaretPosition b) => a.Equals(b);
        public static bool operator !=(HexCaretPosition a, HexCaretPosition b) => !a.Equals(b);
        public bool Equals(HexCaretPosition other) => Position.Equals(other.Position);
        public override bool Equals(object? obj) => obj is HexCaretPosition other && Equals(other);
        public override int GetHashCode() => Position.GetHashCode();
        public override string ToString() => Position.ToString();
    }

    public abstract class HexCaret
    {
        protected HexCaret() { }
        public abstract bool IsValuesCaretPresent { get; }
        public virtual bool IsAsciiCaretPresent => false;
        public virtual double ValuesTop => 0;
        public virtual double ValuesBottom => 0;
        public virtual double ValuesLeft => 0;
        public virtual double ValuesRight => 0;
        public virtual double ValuesWidth => 0;
        public virtual double ValuesHeight => 0;
        public virtual double AsciiTop => 0;
        public virtual double AsciiBottom => 0;
        public virtual double AsciiLeft => 0;
        public virtual double AsciiRight => 0;
        public virtual double AsciiWidth => 0;
        public virtual double AsciiHeight => 0;
        public abstract bool IsHidden { get; set; }
        public virtual Formatting.HexViewLine? ContainingHexViewLine => null;
        public abstract bool OverwriteMode { get; }
        public abstract HexCaretPosition Position { get; }
        public abstract event EventHandler<HexCaretPositionChangedEventArgs>? PositionChanged;
        public abstract void EnsureVisible();
        public abstract HexCaretPosition ToggleActiveColumn();
        public HexCaretPosition MoveTo(HexBufferPoint position) => MoveTo(Position.Position.ActiveColumn, position);
        public HexCaretPosition MoveTo(HexColumnType column, HexBufferPoint position) => MoveTo(column, position, HexMoveToFlags.CaptureHorizontalPosition);
        public abstract HexCaretPosition MoveTo(HexColumnType column, HexBufferPoint position, HexMoveToFlags flags);
        public HexCaretPosition MoveTo(HexCellPosition position) => MoveTo(position, HexMoveToFlags.CaptureHorizontalPosition);
        public abstract HexCaretPosition MoveTo(HexCellPosition position, HexMoveToFlags flags);
        public HexCaretPosition MoveTo(HexColumnPosition position) => MoveTo(position, HexMoveToFlags.CaptureHorizontalPosition);
        public abstract HexCaretPosition MoveTo(HexColumnPosition position, HexMoveToFlags flags);
        public virtual HexCaretPosition MoveTo(Formatting.HexViewLine hexLine) => MoveTo(hexLine, HexMoveToFlags.CaptureHorizontalPosition);
        public abstract HexCaretPosition MoveTo(Formatting.HexViewLine hexLine, HexMoveToFlags flags);
        public virtual HexCaretPosition MoveTo(Formatting.HexViewLine hexLine, double xCoordinate) => MoveTo(hexLine, xCoordinate, HexMoveToFlags.CaptureHorizontalPosition);
        public abstract HexCaretPosition MoveTo(Formatting.HexViewLine hexLine, double xCoordinate, HexMoveToFlags flags);
        public abstract HexCaretPosition MoveToPreviousCaretPosition();
        public abstract HexCaretPosition MoveToNextCaretPosition();
        public abstract HexCaretPosition MoveToPreferredCoordinates();
    }

    public sealed class HexCaretPositionChangedEventArgs : EventArgs
    {
        public HexCaretPosition Position { get; }
        public HexCaretPositionChangedEventArgs(HexCaretPosition position) => Position = position;
    }

    public abstract class HexSelection
    {
        protected HexSelection() { }
        public abstract HexView HexView { get; }
        public abstract void Select(HexBufferSpan selectionSpan, bool isReversed, bool alignPoints);
        public abstract void Select(HexBufferPoint anchorPoint, HexBufferPoint activePoint, bool alignPoints);
        public abstract NormalizedHexBufferSpanCollection SelectedSpans { get; }
        public abstract IEnumerable<VST.Span> GetSelectionOnHexViewLine(Formatting.HexViewLine line);
        public HexBufferSpan StreamSelectionSpan => new HexBufferSpan(Start, End);
        public bool IsReversed => ActivePoint < AnchorPoint;
        public abstract void Clear();
        public bool IsEmpty => AnchorPoint == ActivePoint;
        public abstract bool IsActive { get; set; }
        public abstract bool ActivationTracksFocus { get; set; }
        public abstract event EventHandler? SelectionChanged;
        public abstract HexBufferPoint ActivePoint { get; }
        public abstract HexBufferPoint AnchorPoint { get; }
        public HexBufferPoint Start => AnchorPoint < ActivePoint ? AnchorPoint : ActivePoint;
        public HexBufferPoint End => AnchorPoint < ActivePoint ? ActivePoint : AnchorPoint;
    }

    public abstract class HexView : VSUTIL.IPropertyOwner
    {
        public VSUTIL.PropertyCollection Properties { get; } = new VSUTIL.PropertyCollection();
        public abstract HexBufferLineFormatter BufferLines { get; }
        public virtual ICommandTargetCollection? CommandTarget => null;
        public abstract HexCaret Caret { get; }
        public abstract HexSelection Selection { get; }
        public virtual bool HasAggregateFocus => false;
        public virtual bool IsMouseOverViewOrAdornments => false;
        public virtual double LineHeight => 0;
        public virtual double MaxTextRightCoordinate => 0;
        public virtual bool InLayout => false;
        public abstract bool IsClosed { get; }
        public abstract IEditorOptions Options { get; }
        public abstract ITextViewRoleSet Roles { get; }
        public virtual HexBufferSpan? ProvisionalTextHighlight { get; set; }
        public abstract HexBuffer Buffer { get; }
        public virtual double ViewportTop => 0;
        public virtual double ViewportBottom => ViewportTop + ViewportHeight;
        public abstract double ViewportLeft { get; set; }
        public virtual double ViewportRight => ViewportLeft + ViewportWidth;
        public virtual double ViewportWidth => 0;
        public virtual double ViewportHeight => 0;
        public abstract HexViewScroller ViewScroller { get; }
        public abstract HexViewLineCollection HexViewLines { get; }
        public abstract void Close();
        public void DisplayHexLineContainingBufferPosition(HexBufferPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo) =>
            DisplayHexLineContainingBufferPosition(bufferPosition, verticalDistance, relativeTo, null, null, DisplayHexLineOptions.None);
        public void DisplayHexLineContainingBufferPosition(HexBufferPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo, double? viewportWidthOverride, double? viewportHeightOverride) =>
            DisplayHexLineContainingBufferPosition(bufferPosition, verticalDistance, relativeTo, viewportWidthOverride, viewportHeightOverride, DisplayHexLineOptions.None);
        public abstract void DisplayHexLineContainingBufferPosition(HexBufferPoint bufferPosition, double verticalDistance, ViewRelativePosition relativeTo, double? viewportWidthOverride, double? viewportHeightOverride, DisplayHexLineOptions options);
        public abstract Formatting.HexViewLine? GetHexViewLineContainingBufferPosition(HexBufferPoint bufferPosition);
        public abstract void QueueSpaceReservationStackRefresh();
        public abstract void Refresh();
    }

    public abstract class HexViewLineCollection : IEnumerable<Formatting.HexViewLine>
    {
        protected HexViewLineCollection() { }
        public abstract bool IsValid { get; }
        public abstract int Count { get; }
        public abstract Formatting.HexViewLine this[int index] { get; }
        public abstract HexBufferSpan FormattedSpan { get; }
        public abstract Formatting.HexViewLine FirstVisibleLine { get; }
        public abstract Formatting.HexViewLine LastVisibleLine { get; }
        public abstract bool ContainsBufferPosition(HexBufferPoint bufferPosition);
        public abstract bool IntersectsBufferSpan(HexBufferSpan bufferSpan);
        public abstract Formatting.HexViewLine? GetHexViewLineContainingBufferPosition(HexBufferPoint bufferPosition);
        public abstract Formatting.HexViewLine? GetHexViewLineContainingYCoordinate(double y);
        public abstract IEnumerator<Formatting.HexViewLine> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public abstract class HexViewScroller
    {
        protected HexViewScroller() { }
        public void EnsureSpanVisible(HexLineSpan lineSpan) => EnsureSpanVisible(lineSpan, EnsureSpanVisibleOptions.None);
        public abstract void EnsureSpanVisible(HexLineSpan lineSpan, EnsureSpanVisibleOptions options);
        public void EnsureSpanVisible(HexBufferSpan span, HexSpanSelectionFlags flags) => EnsureSpanVisible(span, flags, EnsureSpanVisibleOptions.None);
        public abstract void EnsureSpanVisible(HexBufferSpan span, HexSpanSelectionFlags flags, EnsureSpanVisibleOptions options);
        public abstract void ScrollViewportHorizontallyByPixels(double distanceToScroll);
        public abstract void ScrollViewportVerticallyByPixels(double distanceToScroll);
        public void ScrollViewportVerticallyByLine(ScrollDirection direction) => ScrollViewportVerticallyByLines(direction, 1);
        public abstract void ScrollViewportVerticallyByLines(ScrollDirection direction, int count);
        public abstract bool ScrollViewportVerticallyByPage(ScrollDirection direction);
    }

    public abstract class WpfHexView : HexView
    {
        protected WpfHexView() { }
        public abstract FrameworkElement VisualElement { get; }
        public virtual System.Windows.Media.Brush? Background { get; set; }
        public abstract double ZoomLevel { get; set; }
    }

    public abstract class WpfHexViewHost
    {
        protected WpfHexViewHost() { }
        public abstract void Close();
        public abstract bool IsClosed { get; }
        public abstract event EventHandler? Closed;
        public abstract WpfHexView HexView { get; }
        public abstract System.Windows.Controls.Control HostControl { get; }
    }

    public abstract class HexReferenceConverter
    {
        protected HexReferenceConverter() { }
        public abstract object? Convert(HexView hexView, object reference);
    }

    public static class DefaultHexViewOptions
    {
        public const string ShowOffsetColumnName = "HexView/ShowOffsetColumn";
        public static readonly EditorOptionKey<bool> ShowOffsetColumnId = new EditorOptionKey<bool>(ShowOffsetColumnName);
        public const string ShowValuesColumnName = "HexView/ShowValuesColumn";
        public static readonly EditorOptionKey<bool> ShowValuesColumnId = new EditorOptionKey<bool>(ShowValuesColumnName);
        public const string ShowAsciiColumnName = "HexView/ShowAsciiColumn";
        public static readonly EditorOptionKey<bool> ShowAsciiColumnId = new EditorOptionKey<bool>(ShowAsciiColumnName);
        public const string StartPositionName = "HexView/StartPosition";
        public static readonly EditorOptionKey<HexPosition> StartPositionId = new EditorOptionKey<HexPosition>(StartPositionName);
        public const string EndPositionName = "HexView/EndPosition";
        public static readonly EditorOptionKey<HexPosition> EndPositionId = new EditorOptionKey<HexPosition>(EndPositionName);
        public const string BasePositionName = "HexView/BasePosition";
        public static readonly EditorOptionKey<HexPosition> BasePositionId = new EditorOptionKey<HexPosition>(BasePositionName);
        public const string UseRelativePositionsName = "HexView/UseRelativePositions";
        public static readonly EditorOptionKey<bool> UseRelativePositionsId = new EditorOptionKey<bool>(UseRelativePositionsName);
        public const string OffsetBitSizeName = "HexView/OffsetBitSize";
        public static readonly EditorOptionKey<int> OffsetBitSizeId = new EditorOptionKey<int>(OffsetBitSizeName);
        public const string HexValuesDisplayFormatName = "HexView/HexValuesDisplayFormat";
        public static readonly EditorOptionKey<HexValuesDisplayFormat> HexValuesDisplayFormatId = new EditorOptionKey<HexValuesDisplayFormat>(HexValuesDisplayFormatName);
        public const string HexOffsetFormatName = "HexView/HexOffsetFormat";
        public static readonly EditorOptionKey<HexOffsetFormat> HexOffsetFormatId = new EditorOptionKey<HexOffsetFormat>(HexOffsetFormatName);
        public const string ValuesLowerCaseHexName = "HexView/ValuesLowerCaseHex";
        public static readonly EditorOptionKey<bool> ValuesLowerCaseHexId = new EditorOptionKey<bool>(ValuesLowerCaseHexName);
        public const string OffsetLowerCaseHexName = "HexView/OffsetLowerCaseHex";
        public static readonly EditorOptionKey<bool> OffsetLowerCaseHexId = new EditorOptionKey<bool>(OffsetLowerCaseHexName);
        public const string BytesPerLineName = "HexView/BytesPerLine";
        public static readonly EditorOptionKey<int> BytesPerLineId = new EditorOptionKey<int>(BytesPerLineName);
        public const string GroupSizeInBytesName = "HexView/GroupSizeInBytes";
        public static readonly EditorOptionKey<int> GroupSizeInBytesId = new EditorOptionKey<int>(GroupSizeInBytesName);
        public const string EnableColorizationName = "HexView/EnableColorization";
        public static readonly EditorOptionKey<bool> EnableColorizationId = new EditorOptionKey<bool>(EnableColorizationName);
        public const string ViewProhibitUserInputName = "HexView/ProhibitUserInput";
        public static readonly EditorOptionKey<bool> ViewProhibitUserInputId = new EditorOptionKey<bool>(ViewProhibitUserInputName);
        public const string RefreshScreenOnChangeName = "HexView/RefreshScreenOnChange";
        public static readonly EditorOptionKey<bool> RefreshScreenOnChangeId = new EditorOptionKey<bool>(RefreshScreenOnChangeName);
        public const string RefreshScreenOnChangeWaitMilliSecondsName = "HexView/RefreshScreenOnChangeWaitMilliSeconds";
        public static readonly EditorOptionKey<int> RefreshScreenOnChangeWaitMilliSecondsId = new EditorOptionKey<int>(RefreshScreenOnChangeWaitMilliSecondsName);
        public const int DefaultRefreshScreenOnChangeWaitMilliSeconds = 150;
        public const string RemoveExtraTextLineVerticalPixelsName = "HexView/RemoveExtraTextLineVerticalPixels";
        public static readonly EditorOptionKey<bool> RemoveExtraTextLineVerticalPixelsId = new EditorOptionKey<bool>(RemoveExtraTextLineVerticalPixelsName);
        public const string ShowColumnLinesName = "HexView/ShowColumnLines";
        public static readonly EditorOptionKey<bool> ShowColumnLinesId = new EditorOptionKey<bool>(ShowColumnLinesName);
        public const string ColumnLine0Name = "HexView/ColumnLine0";
        public static readonly EditorOptionKey<HexColumnLineKind> ColumnLine0Id = new EditorOptionKey<HexColumnLineKind>(ColumnLine0Name);
        public const string ColumnLine1Name = "HexView/ColumnLine1";
        public static readonly EditorOptionKey<HexColumnLineKind> ColumnLine1Id = new EditorOptionKey<HexColumnLineKind>(ColumnLine1Name);
        public const string ColumnGroupLine0Name = "HexView/ColumnGroupLine0";
        public static readonly EditorOptionKey<HexColumnLineKind> ColumnGroupLine0Id = new EditorOptionKey<HexColumnLineKind>(ColumnGroupLine0Name);
        public const string ColumnGroupLine1Name = "HexView/ColumnGroupLine1";
        public static readonly EditorOptionKey<HexColumnLineKind> ColumnGroupLine1Id = new EditorOptionKey<HexColumnLineKind>(ColumnGroupLine1Name);
        public const string HighlightActiveColumnName = "HexView/HighlightActiveColumn";
        public static readonly EditorOptionKey<bool> HighlightActiveColumnId = new EditorOptionKey<bool>(HighlightActiveColumnName);
        public const string HighlightCurrentValueName = "HexView/HighlightCurrentValue";
        public static readonly EditorOptionKey<bool> HighlightCurrentValueId = new EditorOptionKey<bool>(HighlightCurrentValueName);
        public const string HighlightCurrentValueDelayMilliSecondsName = "HexView/HighlightCurrentValueDelayMilliSeconds";
        public static readonly EditorOptionKey<int> HighlightCurrentValueDelayMilliSecondsId = new EditorOptionKey<int>(HighlightCurrentValueDelayMilliSecondsName);
        public const int DefaultHighlightCurrentValueDelayMilliSeconds = 100;
        public const string EncodingCodePageName = "HexView/EncodingCodePage";
        public static readonly EditorOptionKey<int> EncodingCodePageId = new EditorOptionKey<int>(EncodingCodePageName);
        public const string HighlightStructureUnderMouseCursorName = "HexView/HighlightStructureUnderMouseCursor";
        public static readonly EditorOptionKey<bool> HighlightStructureUnderMouseCursorId = new EditorOptionKey<bool>(HighlightStructureUnderMouseCursorName);
    }
}

namespace dnSpy.Contracts.Hex.Editor.HexGroups
{
    public abstract class HexEditorGroupFactoryService
    {
        protected HexEditorGroupFactoryService() { }
        public abstract WpfHexViewHost Create(HexBuffer buffer, string group, string subGroup, System.Guid? menuGuid);
    }
}

namespace dnSpy.Contracts.Hex.Editor.OptionsExtensionMethods
{
    using Microsoft.VisualStudio.Text.Editor;

    public static class DefaultHexViewOptionsExtensions
    {
        public static bool ShowOffsetColumn(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ShowOffsetColumnId);
        }
        public static bool ShowValuesColumn(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ShowValuesColumnId);
        }
        public static bool ShowAsciiColumn(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ShowAsciiColumnId);
        }
        public static HexPosition GetStartPosition(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.StartPositionId);
        }
        public static HexPosition GetEndPosition(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.EndPositionId);
        }
        public static HexPosition GetBasePosition(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.BasePositionId);
        }
        public static bool UseRelativePositions(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.UseRelativePositionsId);
        }
        public static int GetOffsetBitSize(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.OffsetBitSizeId);
        }
        public static HexValuesDisplayFormat GetValuesDisplayFormat(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HexValuesDisplayFormatId);
        }
        public static HexOffsetFormat GetOffsetFormat(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HexOffsetFormatId);
        }
        public static bool IsValuesLowerCaseHexEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ValuesLowerCaseHexId);
        }
        public static bool IsOffsetLowerCaseHexEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.OffsetLowerCaseHexId);
        }
        public static int GetBytesPerLine(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.BytesPerLineId);
        }
        public static int GetGroupSizeInBytes(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.GroupSizeInBytesId);
        }
        public static bool IsColorizationEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.EnableColorizationId);
        }
        public static bool DoesViewProhibitUserInput(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ViewProhibitUserInputId);
        }
        public static bool IsRefreshScreenOnChangeEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.RefreshScreenOnChangeId);
        }
        public static int GetRefreshScreenOnChangeWaitMilliSeconds(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.RefreshScreenOnChangeWaitMilliSecondsId);
        }
        public static bool IsRemoveExtraTextLineVerticalPixelsEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.RemoveExtraTextLineVerticalPixelsId);
        }
        public static bool ShowColumnLines(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ShowColumnLinesId);
        }
        public static HexColumnLineKind GetColumnLine0Kind(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ColumnLine0Id);
        }
        public static HexColumnLineKind GetColumnLine1Kind(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ColumnLine1Id);
        }
        public static HexColumnLineKind GetColumnGroupLine0Kind(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ColumnGroupLine0Id);
        }
        public static HexColumnLineKind GetColumnGroupLine1Kind(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.ColumnGroupLine1Id);
        }
        public static bool IsHighlightActiveColumnEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HighlightActiveColumnId);
        }
        public static bool IsHighlightCurrentValueEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HighlightCurrentValueId);
        }
        public static int GetHighlightCurrentValueDelayMilliSeconds(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HighlightCurrentValueDelayMilliSecondsId);
        }
        public static int GetEncodingCodePage(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.EncodingCodePageId);
        }
        public static bool IsHighlightStructureUnderMouseCursorEnabled(this IEditorOptions options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            return options.GetOptionValue(DefaultHexViewOptions.HighlightStructureUnderMouseCursorId);
        }
    }
}

namespace dnSpy.Contracts.Hex.Formatting
{
    public abstract class HexViewLine
    {
        protected HexViewLine() { }
        public abstract HexBufferPoint BufferStart { get; }
        public abstract double Top { get; }
        public virtual double Bottom => Top;
        public virtual HexBufferLine? BufferLine => null;
        public virtual HexBufferSpan BufferSpan => new HexBufferSpan(BufferStart, 0);
        public virtual bool IsValid => true;
        public virtual bool ContainsBufferPosition(HexBufferPoint bufferPosition) => BufferSpan.Contains(bufferPosition);
        public virtual bool IntersectsBufferSpan(HexBufferSpan bufferSpan) => false;
    }
}

namespace dnSpy.Contracts.Hex.Tagging
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using VST = Microsoft.VisualStudio.Text;
    using VSTC = Microsoft.VisualStudio.Text.Classification;
    using VSUTIL = Microsoft.VisualStudio.Utilities;

    public abstract class HexTag
    {
        protected HexTag() { }
    }

    public sealed class HexClassificationTag : HexTag
    {
        public VSTC.IClassificationType ClassificationType { get; }
        public HexClassificationTag(VSTC.IClassificationType classificationType) => ClassificationType = classificationType ?? throw new ArgumentNullException(nameof(classificationType));
    }

    public interface IHexTagSpan<out T> where T : HexTag
    {
        HexBufferSpan Span { get; }
        HexSpanSelectionFlags Flags { get; }
        T Tag { get; }
    }

    public class HexTagSpan<T> : IHexTagSpan<T> where T : HexTag
    {
        public HexBufferSpan Span { get; }
        public HexSpanSelectionFlags Flags { get; }
        public T Tag { get; }
        public HexTagSpan(HexBufferSpan span, HexSpanSelectionFlags flags, T tag)
        {
            if (span.IsDefault)
                throw new ArgumentException();
            Span = span;
            Flags = flags;
            Tag = tag ?? throw new ArgumentNullException(nameof(tag));
        }
    }

    public interface IHexTextTagSpan<out T> where T : HexTag
    {
        VST.Span Span { get; }
        T Tag { get; }
    }

    public class HexTextTagSpan<T> : IHexTextTagSpan<T> where T : HexTag
    {
        public VST.Span Span { get; }
        public T Tag { get; }
        public HexTextTagSpan(VST.Span span, T tag)
        {
            Span = span;
            Tag = tag ?? throw new ArgumentNullException(nameof(tag));
        }
    }

    public interface IHexTagger<out T> where T : HexTag
    {
        event EventHandler<HexBufferSpanEventArgs>? TagsChanged;
        IEnumerable<IHexTagSpan<T>> GetTags(NormalizedHexBufferSpanCollection spans);
        IEnumerable<IHexTagSpan<T>> GetTags(NormalizedHexBufferSpanCollection spans, CancellationToken cancellationToken);
        IEnumerable<IHexTextTagSpan<T>> GetTags(HexTaggerContext context);
        IEnumerable<IHexTextTagSpan<T>> GetTags(HexTaggerContext context, CancellationToken cancellationToken);
    }

    public abstract class HexTagger<T> : IHexTagger<T> where T : HexTag
    {
        protected HexTagger() { }
        public abstract event EventHandler<HexBufferSpanEventArgs>? TagsChanged;
        public abstract IEnumerable<IHexTagSpan<T>> GetTags(NormalizedHexBufferSpanCollection spans);
        public virtual IEnumerable<IHexTagSpan<T>> GetTags(NormalizedHexBufferSpanCollection spans, CancellationToken cancellationToken) => GetTags(spans);
        public abstract IEnumerable<IHexTextTagSpan<T>> GetTags(HexTaggerContext context);
        public virtual IEnumerable<IHexTextTagSpan<T>> GetTags(HexTaggerContext context, CancellationToken cancellationToken) => GetTags(context);
    }

    public readonly struct HexTaggerContext
    {
        public bool IsDefault => Line is null;
        public HexBufferLine? Line { get; }
        public VST.Span LineSpan { get; }
        public HexTaggerContext(HexBufferLine line, VST.Span lineSpan)
        {
            if (line is null)
                throw new ArgumentNullException(nameof(line));
            if (!line.TextSpan.Contains(lineSpan))
                throw new ArgumentOutOfRangeException(nameof(lineSpan));
            Line = line;
            LineSpan = lineSpan;
        }
    }

    public abstract class HexTaggerProvider
    {
        protected HexTaggerProvider() { }
        public abstract IHexTagger<T>? CreateTagger<T>(HexBuffer buffer) where T : HexTag;
    }

    public sealed class HexTagTypeAttribute : VSUTIL.MultipleBaseMetadataAttribute
    {
        public Type TagTypes { get; }
        public HexTagTypeAttribute(Type tagType)
        {
            if (tagType is null)
                throw new ArgumentNullException(nameof(tagType));
            if (!typeof(HexTag).IsAssignableFrom(tagType))
                throw new ArgumentOutOfRangeException(nameof(tagType));
            TagTypes = tagType;
        }
    }
}
