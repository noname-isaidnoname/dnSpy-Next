// GPLv3-compatible classic dnSpy MVVM contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using dnSpy.Contracts.Utilities;

namespace dnSpy.Contracts.MVVM {
	struct CachedValidationError {
		readonly Func<string?> checkError;
		bool errorMsgValid;
		string? errorMsg;

		public bool HasError {
			get {
				CheckError();
				return !string.IsNullOrEmpty(errorMsg);
			}
		}

		public string? ErrorMessage {
			get {
				CheckError();
				return errorMsg;
			}
		}

		public CachedValidationError(Func<string?> checkError) {
			this.checkError = checkError ?? throw new ArgumentNullException(nameof(checkError));
			errorMsgValid = false;
			errorMsg = null;
		}

		public void Invalidate() => errorMsgValid = false;

		void CheckError() {
			if (errorMsgValid)
				return;
			errorMsg = checkError();
			errorMsgValid = true;
		}
	}

	public abstract class DataFieldVM : ViewModelBase {
		readonly Action<DataFieldVM> onUpdated;
		CachedValidationError cachedError;

		public abstract object? ObjectValue { get; set; }

		public string StringValue {
			get => stringValue;
			set {
				if (value is null)
					throw new ArgumentNullException(nameof(value));
				if (stringValue != value)
					ForceWriteStringValue(value);
			}
		}
		string stringValue = string.Empty;

		protected void WriteStringValueFromConstructor(string value) {
			Debug.Assert(stringValue == string.Empty);
			stringValue = value;
		}

		protected void ForceWriteStringValue(string value) {
			stringValue = value;
			cachedError.Invalidate();
			OnStringValueChanged();
			OnPropertyChanged(nameof(StringValue));
			onUpdated(this);
		}

		protected void Revalidate() {
			cachedError.Invalidate();
			HasErrorUpdated();
		}

		protected virtual void OnStringValueChanged() { }

		public bool IsNull => string.IsNullOrWhiteSpace(StringValue);

		protected DataFieldVM(Action<DataFieldVM> onUpdated) {
			this.onUpdated = onUpdated ?? throw new ArgumentNullException(nameof(onUpdated));
			cachedError = new CachedValidationError(() => Validate());
		}

		protected abstract string? Validate();

		public abstract string? ConvertToObjectValue(out object value);

		protected override string? Verify(string columnName) {
			if (columnName == nameof(StringValue))
				return cachedError.ErrorMessage;

			return string.Empty;
		}

		public override bool HasError => cachedError.HasError;
	}

	public abstract class DataFieldVM<T> : DataFieldVM {
		public override object? ObjectValue {
			get => Value!;
			set => Value = (T)value!;
		}

		public T Value {
			get {
				var s = ConvertToValue(out var value);
				if (string.IsNullOrEmpty(s))
					return value;
				throw new FormatException(s);
			}
			set => SetValue(value);
		}

		protected DataFieldVM(Action<DataFieldVM> onUpdated)
			: base(onUpdated) {
		}

		protected void SetValueFromConstructor(T value) => WriteStringValueFromConstructor(OnNewValue(value));

		protected void SetValue(T value) => StringValue = OnNewValue(value);

		protected abstract string OnNewValue(T value);

		protected abstract string? ConvertToValue(out T value);

		public override string? ConvertToObjectValue(out object value) {
			var error = ConvertToValue(out var v);
			value = v!;
			return error;
		}

		protected override string? Validate() {
			try {
				return ConvertToValue(out var value);
			}
			catch (Exception ex) {
				if (!string.IsNullOrEmpty(ex.Message))
					return ex.Message;
				return string.Format("Could not convert {0}", StringValue);
			}
		}
	}

	public abstract class NumberDataFieldVM<T, U> : DataFieldVM<T> {
		public bool? UseDecimal {
			get => useDecimal;
			set {
				if (useDecimal != value) {
					useDecimal = value;
					if (!HasError)
						ForceWriteStringValue(OnNewValue(Value));
				}
			}
		}
		bool? useDecimal;

		public U Min {
			get => min;
			set {
				min = value;
				Revalidate();
			}
		}
		U min;

		public U Max {
			get => max;
			set {
				max = value;
				Revalidate();
			}
		}
		U max;

		protected NumberDataFieldVM(Action<DataFieldVM> onUpdated, U min, U max, bool? useDecimal)
			: base(onUpdated) {
			this.min = min;
			this.max = max;
			this.useDecimal = useDecimal;
		}
	}

	public class NullableGuidVM : DataFieldVM<Guid?> {
		public NullableGuidVM(Action<DataFieldVM> onUpdated)
			: this(null, onUpdated) {
		}

		public NullableGuidVM(Guid? value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(Guid? value) => value is null ? string.Empty : value.Value.ToString();

		protected override string? ConvertToValue(out Guid? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = ParseGuid(StringValue, out error);
			return error;
		}

		internal static Guid ParseGuid(string s, out string? error) {
			if (Guid.TryParse(s, out var res)) {
				error = null;
				return res;
			}

			error = "Invalid GUID";
			return Guid.Empty;
		}
	}

	public class HexStringVM : DataFieldVM<IList<byte>> {
		public bool UppercaseHex {
			get => uppercaseHex;
			set => uppercaseHex = value;
		}
		bool uppercaseHex = true;

		public HexStringVM(Action<DataFieldVM> onUpdated)
			: this(null, onUpdated) {
		}

		public HexStringVM(IList<byte>? value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value!);// can be null, but we can't use 'T?'

		protected override string OnNewValue(IList<byte> value) => SimpleTypeConverter.ByteArrayToString(value, UppercaseHex);

		protected override string? ConvertToValue(out IList<byte> value) {
			// It will be null only when there's an error, so force it with '!'. 'value' can't be nullable since it's overriding a generic method
			// with a generic parameter that can be a struct or a class.
			value = SimpleTypeConverter.ParseByteArray(StringValue, out var error)!;
			return error;
		}
	}

	public class NullableBooleanVM : DataFieldVM<bool?> {
		public NullableBooleanVM(Action<DataFieldVM> onUpdated)
			: this(false, onUpdated) {
		}

		public NullableBooleanVM(bool? value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(bool? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value);

		protected override string? ConvertToValue(out bool? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseBoolean(StringValue, out error);
			return error;
		}
	}

	public class NullableSByteVM : NumberDataFieldVM<sbyte?, sbyte> {
		public NullableSByteVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableSByteVM(sbyte? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, sbyte.MinValue, sbyte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(sbyte? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out sbyte? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseSByte(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableByteVM : NumberDataFieldVM<byte?, byte> {
		public NullableByteVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableByteVM(byte? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, byte.MinValue, byte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(byte? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out byte? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseByte(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableInt16VM : NumberDataFieldVM<short?, short> {
		public NullableInt16VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableInt16VM(short? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, short.MinValue, short.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(short? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out short? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseInt16(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableUInt16VM : NumberDataFieldVM<ushort?, ushort> {
		public NullableUInt16VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableUInt16VM(ushort? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ushort.MinValue, ushort.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(ushort? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out ushort? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseUInt16(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableInt32VM : NumberDataFieldVM<int?, int> {
		public NullableInt32VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableInt32VM(int? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, int.MinValue, int.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(int? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out int? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseInt32(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableUInt32VM : NumberDataFieldVM<uint?, uint> {
		public NullableUInt32VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableUInt32VM(uint? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, uint.MinValue, uint.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(uint? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out uint? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseUInt32(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableInt64VM : NumberDataFieldVM<long?, long> {
		public NullableInt64VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableInt64VM(long? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, long.MinValue, long.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(long? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out long? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseInt64(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class NullableUInt64VM : NumberDataFieldVM<ulong?, ulong> {
		public NullableUInt64VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(null, onUpdated, useDecimal) {
		}

		public NullableUInt64VM(ulong? value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ulong.MinValue, ulong.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(ulong? value) => value is null ? string.Empty : SimpleTypeConverter.ToString(value.Value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out ulong? value) {
			string? error = null;
			if (IsNull)
				value = null;
			else
				value = SimpleTypeConverter.ParseUInt64(StringValue, Min, Max, out error);
			return error;
		}
	}

	public class BooleanVM : DataFieldVM<bool> {
		public BooleanVM(Action<DataFieldVM> onUpdated)
			: this(false, onUpdated) {
		}

		public BooleanVM(bool value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(bool value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out bool value) {
			value = SimpleTypeConverter.ParseBoolean(StringValue, out var error);
			return error;
		}
	}

	public class CharVM : DataFieldVM<char> {
		public CharVM(Action<DataFieldVM> onUpdated)
			: this((char)0, onUpdated) {
		}

		public CharVM(char value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(char value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out char value) {
			value = SimpleTypeConverter.ParseChar(StringValue, out var error);
			return error;
		}
	}

	public class ByteVM : NumberDataFieldVM<byte, byte> {
		public ByteVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public ByteVM(byte value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, byte.MinValue, byte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(byte value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out byte value) {
			value = SimpleTypeConverter.ParseByte(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class UInt16VM : NumberDataFieldVM<ushort, ushort> {
		public UInt16VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public UInt16VM(ushort value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ushort.MinValue, ushort.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(ushort value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out ushort value) {
			value = SimpleTypeConverter.ParseUInt16(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class UInt32VM : NumberDataFieldVM<uint, uint> {
		public UInt32VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public UInt32VM(uint value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, uint.MinValue, uint.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(uint value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out uint value) {
			value = SimpleTypeConverter.ParseUInt32(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class UInt64VM : NumberDataFieldVM<ulong, ulong> {
		public UInt64VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public UInt64VM(ulong value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ulong.MinValue, ulong.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(ulong value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out ulong value) {
			value = SimpleTypeConverter.ParseUInt64(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class SByteVM : NumberDataFieldVM<sbyte, sbyte> {
		public SByteVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public SByteVM(sbyte value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, sbyte.MinValue, sbyte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(sbyte value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out sbyte value) {
			value = SimpleTypeConverter.ParseSByte(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class Int16VM : NumberDataFieldVM<short, short> {
		public Int16VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public Int16VM(short value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, short.MinValue, short.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(short value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out short value) {
			value = SimpleTypeConverter.ParseInt16(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class Int32VM : NumberDataFieldVM<int, int> {
		public Int32VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public Int32VM(int value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, int.MinValue, int.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(int value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out int value) {
			value = SimpleTypeConverter.ParseInt32(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class Int64VM : NumberDataFieldVM<long, long> {
		public Int64VM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(0, onUpdated, useDecimal) {
		}

		public Int64VM(long value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, long.MinValue, long.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(long value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out long value) {
			value = SimpleTypeConverter.ParseInt64(StringValue, Min, Max, out var error);
			return error;
		}
	}

	public class SingleVM : DataFieldVM<float> {
		public SingleVM(Action<DataFieldVM> onUpdated)
			: this(0, onUpdated) {
		}

		public SingleVM(float value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(float value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out float value) {
			value = SimpleTypeConverter.ParseSingle(StringValue, out var error);
			return error;
		}
	}

	public class DoubleVM : DataFieldVM<double> {
		public DoubleVM(Action<DataFieldVM> onUpdated)
			: this(0, onUpdated) {
		}

		public DoubleVM(double value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(double value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out double value) {
			value = SimpleTypeConverter.ParseDouble(StringValue, out var error);
			return error;
		}
	}

	public class StringVM : DataFieldVM<string> {
		readonly bool allowNullString;

		public StringVM(Action<DataFieldVM> onUpdated, bool allowNullString = false)
			: this(string.Empty, onUpdated, allowNullString) {
		}

		public StringVM(string value, Action<DataFieldVM> onUpdated, bool allowNullString = false)
			: base(onUpdated) {
			this.allowNullString = allowNullString;
			SetValueFromConstructor(value);
		}

		protected override string OnNewValue(string value) => SimpleTypeConverter.ToString(value, allowNullString);

		protected override string? ConvertToValue(out string value) {
			value = SimpleTypeConverter.ParseString(StringValue, allowNullString, out var error)!;
			return error;
		}
	}

	public class DecimalVM : DataFieldVM<decimal> {
		public DecimalVM(Action<DataFieldVM> onUpdated)
			: this(0, onUpdated) {
		}

		public DecimalVM(decimal value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(decimal value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out decimal value) {
			value = SimpleTypeConverter.ParseDecimal(StringValue, out var error);
			return error;
		}
	}

	public class DateTimeVM : DataFieldVM<DateTime> {
		public DateTimeVM(Action<DataFieldVM> onUpdated)
			: this(DateTime.Now, onUpdated) {
		}

		public DateTimeVM(DateTime value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(DateTime value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out DateTime value) {
			value = SimpleTypeConverter.ParseDateTime(StringValue, out var error);
			return error;
		}
	}

	public class TimeSpanVM : DataFieldVM<TimeSpan> {
		public TimeSpanVM(Action<DataFieldVM> onUpdated)
			: this(TimeSpan.Zero, onUpdated) {
		}

		public TimeSpanVM(TimeSpan value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(TimeSpan value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out TimeSpan value) {
			value = SimpleTypeConverter.ParseTimeSpan(StringValue, out var error);
			return error;
		}
	}

	public class GuidVM : DataFieldVM<Guid> {
		public GuidVM(Action<DataFieldVM> onUpdated)
			: this(new Guid(), onUpdated) {
		}

		public GuidVM(Guid value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(Guid value) => value.ToString();

		protected override string? ConvertToValue(out Guid value) {
			value = NullableGuidVM.ParseGuid(StringValue, out var error);
			return error;
		}
	}

	public class BooleanListDataFieldVM : DataFieldVM<IList<bool>> {
		public BooleanListDataFieldVM(Action<DataFieldVM> onUpdated)
			: this(Array.Empty<bool>(), onUpdated) {
		}

		public BooleanListDataFieldVM(IList<bool> value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<bool> value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out IList<bool> value) {
			value = SimpleTypeConverter.ParseBooleanList(StringValue, out var error)!;
			return error;
		}
	}

	public class CharListDataFieldVM : DataFieldVM<IList<char>> {
		public CharListDataFieldVM(Action<DataFieldVM> onUpdated)
			: this(Array.Empty<char>(), onUpdated) {
		}

		public CharListDataFieldVM(IList<char> value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<char> value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out IList<char> value) {
			value = SimpleTypeConverter.ParseCharList(StringValue, out var error)!;
			return error;
		}
	}

	public class ByteListDataFieldVM : NumberDataFieldVM<IList<byte>, byte> {
		public ByteListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<byte>(), onUpdated, useDecimal) {
		}

		public ByteListDataFieldVM(IList<byte> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, byte.MinValue, byte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<byte> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<byte> value) {
			value = SimpleTypeConverter.ParseByteList(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class UInt16ListDataFieldVM : NumberDataFieldVM<IList<ushort>, ushort> {
		public UInt16ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<ushort>(), onUpdated, useDecimal) {
		}

		public UInt16ListDataFieldVM(IList<ushort> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ushort.MinValue, ushort.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<ushort> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<ushort> value) {
			value = SimpleTypeConverter.ParseUInt16List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class UInt32ListDataFieldVM : NumberDataFieldVM<IList<uint>, uint> {
		public UInt32ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<uint>(), onUpdated, useDecimal) {
		}

		public UInt32ListDataFieldVM(IList<uint> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, uint.MinValue, uint.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<uint> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<uint> value) {
			value = SimpleTypeConverter.ParseUInt32List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class UInt64ListDataFieldVM : NumberDataFieldVM<IList<ulong>, ulong> {
		public UInt64ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<ulong>(), onUpdated, useDecimal) {
		}

		public UInt64ListDataFieldVM(IList<ulong> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, ulong.MinValue, ulong.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<ulong> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<ulong> value) {
			value = SimpleTypeConverter.ParseUInt64List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class SByteListDataFieldVM : NumberDataFieldVM<IList<sbyte>, sbyte> {
		public SByteListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<sbyte>(), onUpdated, useDecimal) {
		}

		public SByteListDataFieldVM(IList<sbyte> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, sbyte.MinValue, sbyte.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<sbyte> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<sbyte> value) {
			value = SimpleTypeConverter.ParseSByteList(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class Int16ListDataFieldVM : NumberDataFieldVM<IList<short>, short> {
		public Int16ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<short>(), onUpdated, useDecimal) {
		}

		public Int16ListDataFieldVM(IList<short> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, short.MinValue, short.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<short> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<short> value) {
			value = SimpleTypeConverter.ParseInt16List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class Int32ListDataFieldVM : NumberDataFieldVM<IList<int>, int> {
		public Int32ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<int>(), onUpdated, useDecimal) {
		}

		public Int32ListDataFieldVM(IList<int> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, int.MinValue, int.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<int> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<int> value) {
			value = SimpleTypeConverter.ParseInt32List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class Int64ListDataFieldVM : NumberDataFieldVM<IList<long>, long> {
		public Int64ListDataFieldVM(Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: this(Array.Empty<long>(), onUpdated, useDecimal) {
		}

		public Int64ListDataFieldVM(IList<long> value, Action<DataFieldVM> onUpdated, bool? useDecimal = null)
			: base(onUpdated, long.MinValue, long.MaxValue, useDecimal) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<long> value) => SimpleTypeConverter.ToString(value, Min, Max, UseDecimal);

		protected override string? ConvertToValue(out IList<long> value) {
			value = SimpleTypeConverter.ParseInt64List(StringValue, Min, Max, out var error)!;
			return error;
		}
	}

	public class SingleListDataFieldVM : DataFieldVM<IList<float>> {
		public SingleListDataFieldVM(Action<DataFieldVM> onUpdated)
			: this(Array.Empty<float>(), onUpdated) {
		}

		public SingleListDataFieldVM(IList<float> value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<float> value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out IList<float> value) {
			value = SimpleTypeConverter.ParseSingleList(StringValue, out var error)!;
			return error;
		}
	}

	public class DoubleListDataFieldVM : DataFieldVM<IList<double>> {
		public DoubleListDataFieldVM(Action<DataFieldVM> onUpdated)
			: this(Array.Empty<double>(), onUpdated) {
		}

		public DoubleListDataFieldVM(IList<double> value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(IList<double> value) => SimpleTypeConverter.ToString(value);

		protected override string? ConvertToValue(out IList<double> value) {
			value = SimpleTypeConverter.ParseDoubleList(StringValue, out var error)!;
			return error;
		}
	}

	public class StringListDataFieldVM : DataFieldVM<IList<string>> {
		readonly bool allowNullString;

		public StringListDataFieldVM(Action<DataFieldVM> onUpdated, bool allowNullString = true)
			: this(Array.Empty<string>(), onUpdated, allowNullString) {
		}

		public StringListDataFieldVM(IList<string> value, Action<DataFieldVM> onUpdated, bool allowNullString = true)
			: base(onUpdated) {
			this.allowNullString = allowNullString;
			SetValueFromConstructor(value);
		}

		protected override string OnNewValue(IList<string> value) => SimpleTypeConverter.ToString(value, allowNullString);

		protected override string? ConvertToValue(out IList<string> value) {
			value = SimpleTypeConverter.ParseStringList(StringValue, allowNullString, out var error)!;
			return error;
		}
	}

	public class DefaultConverterVM<T> : DataFieldVM<T> {
		static readonly TypeConverter converter = TypeDescriptor.GetConverter(typeof(T));

		static DefaultConverterVM() {
			if (!converter.CanConvertTo(null, typeof(string)))
				throw new InvalidOperationException($"Converter can't convert a {typeof(T)} to a string");
			if (!converter.CanConvertFrom(null, typeof(string)))
				throw new InvalidOperationException($"Converter can't convert a string to a {typeof(T)}");
		}

		public DefaultConverterVM(Action<DataFieldVM> onUpdated)
			: this(default!, onUpdated) {
		}

		public DefaultConverterVM(T value, Action<DataFieldVM> onUpdated)
			: base(onUpdated) => SetValueFromConstructor(value);

		protected override string OnNewValue(T value) => (string)converter.ConvertTo(null, CultureInfo.InvariantCulture, value, typeof(string))!;

		protected override string? ConvertToValue(out T value) {
			string error;
			try {
				value = (T)converter.ConvertFrom(null, CultureInfo.InvariantCulture, StringValue)!;
				error = string.Empty;
			}
			catch (Exception ex) {
				value = default!;
				error = string.Format("Value must be of type {0}: {1}", typeof(T).FullName, ex.Message);
			}
			return error;
		}
	}

	public sealed class EnumVM : ViewModelBase {
		readonly object value;
		readonly string name;

		public object Value => value;

		public string Name => name;

		public EnumVM(object value) {
			this.value = value;
			name = Enum.GetName(value.GetType(), value) ?? throw new ArgumentOutOfRangeException(nameof(value));
		}

		public EnumVM(object value, string name) {
			this.value = value;
			this.name = name;
		}

		public static EnumVM[] Create(Type enumType, params object[] values) => Create(true, enumType, values);

		public static EnumVM[] Create(bool sort, Type enumType, params object[] values) {
			var list = new List<EnumVM>();
			foreach (var value in enumType.GetEnumValues()) {
				if (values.Any(a => a.Equals(value)))
					continue;
				list.Add(new EnumVM(value));
			}
			if (sort)
				list.Sort((a, b) => StringComparer.InvariantCultureIgnoreCase.Compare(a.Name, b.Name));
			for (int i = 0; i < values.Length; i++)
				list.Insert(i, new EnumVM(values[i]));
			return list.ToArray();
		}

		public override string ToString() => name;
	}

	public sealed class EnumListVM : ListVM<EnumVM> {
		public new object? SelectedItem {
			get {
				if (Index < 0 || Index >= list.Count)
					return null;
				return list[Index].Value;
			}
			set {
				if (value is not null && !object.Equals(SelectedItem, value))
					SelectedIndex = GetIndex(value);
			}
		}

		public EnumListVM(IList<EnumVM> list)
			: this(list, null) {
		}

		public EnumListVM(IEnumerable<EnumVM> list, Action<int, int>? onChanged)
			: base(list, onChanged) {
		}

		public bool Has(object value) {
			for (int i = 0; i < list.Count; i++) {
				if (list[i].Value.Equals(value))
					return true;
			}
			return false;
		}

		public int GetIndex(object value) {
			for (int i = 0; i < list.Count; i++) {
				if (list[i].Value.Equals(value))
					return i;
			}

			list.Add(new EnumVM(value, $"0x{value:X}"));
			return list.Count - 1;
		}
	}


	public class ListVM<T> : INotifyPropertyChanged, IDataErrorInfo {
		protected ObservableCollection<T> list;
		readonly Action<int, int>? onChanged;
		int index;

		protected int Index => index;

		public IList<T> Items => list;

		public void InvalidateSelected(IEnumerable<T> newValues, bool addDefault, T defaultValue) {
			//TODO: Optimize callers. This method is slow.
			var newList = new ObservableCollection<T>();
			if (addDefault)
				newList.Add(defaultValue);
			foreach (var v in newValues)
				newList.Add(v);
			T selectedItem = SelectedItem;
			if (index < 0)
				selectedItem = defaultValue;
			int newIndex = index >= 0 && index < newList.Count &&
						object.Equals(newList[index], selectedItem) ?
						index : newList.IndexOf(selectedItem);
			if (newIndex < 0) {
				newList.Add(selectedItem);
				newIndex = newList.Count - 1;
			}
			try {
				list = newList;
				index = -1;
				OnPropertyChanged(nameof(SelectedIndex));
				OnPropertyChanged(nameof(SelectedItem));
				OnPropertyChanged(nameof(Items));
			}
			finally {
				index = newIndex;
				OnPropertyChanged(nameof(SelectedIndex));
				OnPropertyChanged(nameof(SelectedItem));
			}
		}

		public int SelectedIndex {
			get => index;
			set {
				if (index != value) {
					int oldIndex = index;
					Debug.Assert(value >= 0 && value < list.Count);
					index = value;
					OnPropertyChanged(nameof(SelectedIndex));
					OnPropertyChanged(nameof(SelectedItem));
					onChanged?.Invoke(oldIndex, index);
				}
			}
		}

		public T SelectedItem {
			get {
				if (index < 0 || index >= list.Count)
					return default!;
				return list[index];
			}
			set {
				if (index < 0 || !object.Equals(value, SelectedItem))
					SelectedIndex = GetIndex(value);
			}
		}

		public ListVM()
			: this((Action<int, int>?)null) {
		}

		public ListVM(Action<int, int>? onChanged) {
			list = new ObservableCollection<T>();
			index = -1;
			this.onChanged = onChanged;
		}

		public ListVM(IList<T> list)
			: this(list, null) {
		}

		public ListVM(IEnumerable<T> list, Action<int, int>? onChanged) {
			this.list = new ObservableCollection<T>(list);
			index = this.list.Count == 0 ? -1 : 0;
			this.onChanged = onChanged;
		}

		int GetIndex(T value) {
			int index = list.IndexOf(value);
			if (index >= 0)
				return index;

			list.Add(value);
			return list.Count - 1;
		}

		public event PropertyChangedEventHandler? PropertyChanged;
		void OnPropertyChanged(string propName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));

		string IDataErrorInfo.Error { get { throw new NotImplementedException(); } }

		string IDataErrorInfo.this[string columnName] {
			get {
				if (columnName == nameof(SelectedIndex)) {
					if (DataErrorInfoDelegate is not null)
						return DataErrorInfoDelegate(this);
				}
				return string.Empty;
			}
		}

		public Func<ListVM<T>, string>? DataErrorInfoDelegate;
	}

}
