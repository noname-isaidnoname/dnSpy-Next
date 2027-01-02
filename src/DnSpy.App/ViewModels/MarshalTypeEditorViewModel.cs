using System.Globalization;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>
/// Shared marshal descriptor editor state used by the field marshal tab and per-parameter
/// marshal editors. Exposes the same option/property names as the main metadata editor.
/// </summary>
public sealed class MarshalTypeEditorViewModel : ObservableObject
{
	private int _marshalNativeTypeIndex;
	private string _marshalRawDataHex = "";
	private string _marshalSizeText = "";
	private int _marshalElementTypeIndex;
	private string _marshalParamNumberText = "";
	private string _marshalNumElementsText = "";
	private string _marshalFlagsText = "";
	private int _marshalVariantTypeIndex;
	private string _marshalUserDefinedSubTypeText = "";
	private string _marshalGuidText = "";
	private string _marshalNativeTypeNameText = "";
	private string _marshalCustomMarshalerTypeText = "";
	private string _marshalCookieText = "";
	private string _marshalIidParamIndexText = "";

	public IReadOnlyList<string> MarshalNativeTypeItems => MetadataEditorViewModel.MarshalNativeTypeItemsList;
	public IReadOnlyList<string> MarshalVariantTypeItems => MetadataEditorViewModel.MarshalVariantTypeItemsList;
	public IReadOnlyList<string> MarshalElementTypeItems => MetadataEditorViewModel.MarshalElementTypeItemsList;

	public int MarshalNativeTypeIndex
	{
		get => _marshalNativeTypeIndex;
		set
		{
			if (SetProperty(ref _marshalNativeTypeIndex, Math.Clamp(value, 0, MarshalNativeTypeItems.Count - 1)))
			{
				OnPropertyChanged(nameof(MarshalSelectedNativeType));
				OnPropertyChanged(nameof(MarshalIsRaw));
				OnPropertyChanged(nameof(MarshalIsFixedSysString));
				OnPropertyChanged(nameof(MarshalIsSafeArray));
				OnPropertyChanged(nameof(MarshalIsFixedArray));
				OnPropertyChanged(nameof(MarshalIsArray));
				OnPropertyChanged(nameof(MarshalIsCustom));
				OnPropertyChanged(nameof(MarshalIsInterface));
				OnPropertyChanged(nameof(MarshalIsSimple));
			}
		}
	}
	public string MarshalSelectedNativeType => MarshalNativeTypeItems.Count == 0 ? "" : MarshalNativeTypeItems[Math.Clamp(MarshalNativeTypeIndex, 0, MarshalNativeTypeItems.Count - 1)];
	public bool MarshalIsRaw => MarshalSelectedNativeType == nameof(NativeType.RawBlob);
	public bool MarshalIsFixedSysString => MarshalSelectedNativeType == nameof(NativeType.FixedSysString);
	public bool MarshalIsSafeArray => MarshalSelectedNativeType == nameof(NativeType.SafeArray);
	public bool MarshalIsFixedArray => MarshalSelectedNativeType == nameof(NativeType.FixedArray);
	public bool MarshalIsArray => MarshalSelectedNativeType == nameof(NativeType.Array);
	public bool MarshalIsCustom => MarshalSelectedNativeType == nameof(NativeType.CustomMarshaler);
	public bool MarshalIsInterface => MarshalSelectedNativeType is nameof(NativeType.IUnknown) or nameof(NativeType.IDispatch) or nameof(NativeType.IntF);
	public bool MarshalIsSimple => !MarshalIsRaw && !MarshalIsFixedSysString && !MarshalIsSafeArray && !MarshalIsFixedArray && !MarshalIsArray && !MarshalIsCustom && !MarshalIsInterface;
	public string MarshalRawDataHex { get => _marshalRawDataHex; set => SetProperty(ref _marshalRawDataHex, value ?? ""); }
	public string MarshalSizeText { get => _marshalSizeText; set => SetProperty(ref _marshalSizeText, value ?? ""); }
	public int MarshalElementTypeIndex { get => _marshalElementTypeIndex; set => SetProperty(ref _marshalElementTypeIndex, Math.Clamp(value, 0, MarshalElementTypeItems.Count - 1)); }
	public string MarshalParamNumberText { get => _marshalParamNumberText; set => SetProperty(ref _marshalParamNumberText, value ?? ""); }
	public string MarshalNumElementsText { get => _marshalNumElementsText; set => SetProperty(ref _marshalNumElementsText, value ?? ""); }
	public string MarshalFlagsText { get => _marshalFlagsText; set => SetProperty(ref _marshalFlagsText, value ?? ""); }
	public int MarshalVariantTypeIndex { get => _marshalVariantTypeIndex; set => SetProperty(ref _marshalVariantTypeIndex, Math.Clamp(value, 0, MarshalVariantTypeItems.Count - 1)); }
	public string MarshalUserDefinedSubTypeText { get => _marshalUserDefinedSubTypeText; set => SetProperty(ref _marshalUserDefinedSubTypeText, value ?? ""); }
	public string MarshalGuidText { get => _marshalGuidText; set => SetProperty(ref _marshalGuidText, value ?? ""); }
	public string MarshalNativeTypeNameText { get => _marshalNativeTypeNameText; set => SetProperty(ref _marshalNativeTypeNameText, value ?? ""); }
	public string MarshalCustomMarshalerTypeText { get => _marshalCustomMarshalerTypeText; set => SetProperty(ref _marshalCustomMarshalerTypeText, value ?? ""); }
	public string MarshalCookieText { get => _marshalCookieText; set => SetProperty(ref _marshalCookieText, value ?? ""); }
	public string MarshalIidParamIndexText { get => _marshalIidParamIndexText; set => SetProperty(ref _marshalIidParamIndexText, value ?? ""); }

	/// <summary>Populates the editor from a dnlib marshal descriptor.</summary>
	public void SetFromDnlib(MarshalType? marshal)
	{
		if (marshal is null)
		{
			SetFromOptions(null);
			return;
		}
		var opts = new MarshalTypeOptions
		{
			NativeType = marshal.NativeType.ToString(),
			RawData = (marshal as RawMarshalType)?.Data,
			Size = marshal switch
			{
				FixedSysStringMarshalType fs when fs.IsSizeValid => (uint)fs.Size,
				FixedArrayMarshalType fa when fa.IsSizeValid => (uint)fa.Size,
				ArrayMarshalType ar when ar.IsSizeValid => (uint)ar.Size,
				_ => null,
			},
			ElementType = marshal switch
			{
				FixedArrayMarshalType fa when fa.IsElementTypeValid => fa.ElementType.ToString(),
				ArrayMarshalType ar when ar.IsElementTypeValid => ar.ElementType.ToString(),
				_ => null,
			},
			ParamNumber = marshal is ArrayMarshalType ar2 && ar2.IsParamNumberValid ? (uint)ar2.ParamNumber : null,
			NumElements = null,
			Flags = marshal is ArrayMarshalType ar3 && ar3.IsFlagsValid ? (uint)ar3.Flags : null,
			VariantType = marshal is SafeArrayMarshalType sa && sa.IsVariantTypeValid ? sa.VariantType.ToString() : null,
			UserDefinedSubType = marshal is SafeArrayMarshalType sa2 && sa2.IsUserDefinedSubTypeValid && sa2.UserDefinedSubType is not null
				? TypeNameFormatter.FormatTypeDefOrRef(sa2.UserDefinedSubType)
				: null,
			Guid = (marshal as CustomMarshalType)?.Guid,
			NativeTypeName = (marshal as CustomMarshalType)?.NativeTypeName,
			CustomMarshalerType = marshal is CustomMarshalType cm && cm.CustomMarshaler is not null
				? TypeNameFormatter.FormatTypeDefOrRef(cm.CustomMarshaler)
				: null,
			Cookie = (marshal as CustomMarshalType)?.Cookie,
			IidParamIndex = marshal is InterfaceMarshalType im && im.IsIidParamIndexValid ? (uint)im.IidParamIndex : null,
		};
		SetFromOptions(opts);
	}

	public void SetFromOptions(MarshalTypeOptions? opts)
	{
		var nativeIdx = opts?.NativeType is { } nt ? IndexOf(MarshalNativeTypeItems, nt) : IndexOf(MarshalNativeTypeItems, nameof(NativeType.I4));
		_marshalNativeTypeIndex = nativeIdx >= 0 ? nativeIdx : 0;
		_marshalRawDataHex = MetadataOptionParsing.FormatHex(opts?.RawData);
		_marshalSizeText = opts?.Size?.ToString(CultureInfo.InvariantCulture) ?? "";
		var elemIdx = opts?.ElementType is { } et ? IndexOf(MarshalElementTypeItems, et) : IndexOf(MarshalElementTypeItems, nameof(NativeType.NotInitialized));
		_marshalElementTypeIndex = elemIdx >= 0 ? elemIdx : 0;
		_marshalParamNumberText = opts?.ParamNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
		_marshalNumElementsText = opts?.NumElements?.ToString(CultureInfo.InvariantCulture) ?? "";
		_marshalFlagsText = opts?.Flags?.ToString(CultureInfo.InvariantCulture) ?? "";
		var vtIdx = opts?.VariantType is { } vt ? IndexOf(MarshalVariantTypeItems, vt) : IndexOf(MarshalVariantTypeItems, nameof(VariantType.NotInitialized));
		_marshalVariantTypeIndex = vtIdx >= 0 ? vtIdx : 0;
		_marshalUserDefinedSubTypeText = opts?.UserDefinedSubType ?? "";
		_marshalGuidText = opts?.Guid ?? "";
		_marshalNativeTypeNameText = opts?.NativeTypeName ?? "";
		_marshalCustomMarshalerTypeText = opts?.CustomMarshalerType ?? "";
		_marshalCookieText = opts?.Cookie ?? "";
		_marshalIidParamIndexText = opts?.IidParamIndex?.ToString(CultureInfo.InvariantCulture) ?? "";
		OnPropertyChanged(nameof(MarshalNativeTypeIndex));
		OnPropertyChanged(nameof(MarshalSelectedNativeType));
		OnPropertyChanged(nameof(MarshalIsRaw));
		OnPropertyChanged(nameof(MarshalIsFixedSysString));
		OnPropertyChanged(nameof(MarshalIsSafeArray));
		OnPropertyChanged(nameof(MarshalIsFixedArray));
		OnPropertyChanged(nameof(MarshalIsArray));
		OnPropertyChanged(nameof(MarshalIsCustom));
		OnPropertyChanged(nameof(MarshalIsInterface));
		OnPropertyChanged(nameof(MarshalIsSimple));
		OnPropertyChanged(nameof(MarshalRawDataHex));
		OnPropertyChanged(nameof(MarshalSizeText));
		OnPropertyChanged(nameof(MarshalElementTypeIndex));
		OnPropertyChanged(nameof(MarshalParamNumberText));
		OnPropertyChanged(nameof(MarshalNumElementsText));
		OnPropertyChanged(nameof(MarshalFlagsText));
		OnPropertyChanged(nameof(MarshalVariantTypeIndex));
		OnPropertyChanged(nameof(MarshalUserDefinedSubTypeText));
		OnPropertyChanged(nameof(MarshalGuidText));
		OnPropertyChanged(nameof(MarshalNativeTypeNameText));
		OnPropertyChanged(nameof(MarshalCustomMarshalerTypeText));
		OnPropertyChanged(nameof(MarshalCookieText));
		OnPropertyChanged(nameof(MarshalIidParamIndexText));
	}

	public MarshalTypeOptions BuildOptions()
	{
		const string notInitialized = nameof(NativeType.NotInitialized);
		return new MarshalTypeOptions
		{
			NativeType = MarshalSelectedNativeType,
			RawData = MetadataOptionParsing.TryParseHex(MarshalRawDataHex, out var raw, out _) ? raw : null,
			Size = ParseOptionalUInt(MarshalSizeText, Localization.T("Marshal size")),
			ElementType = MarshalElementTypeIndex >= 0 && MarshalElementTypeIndex < MarshalElementTypeItems.Count
				? MarshalElementTypeItems[MarshalElementTypeIndex]
				: notInitialized,
			ParamNumber = ParseOptionalUInt(MarshalParamNumberText, Localization.T("Marshal parameter number")),
			NumElements = ParseOptionalUInt(MarshalNumElementsText, Localization.T("Marshal element count")),
			Flags = ParseOptionalUInt(MarshalFlagsText, Localization.T("Marshal flags")),
			VariantType = MarshalVariantTypeIndex >= 0 && MarshalVariantTypeIndex < MarshalVariantTypeItems.Count
				? MarshalVariantTypeItems[MarshalVariantTypeIndex]
				: nameof(VariantType.NotInitialized),
			UserDefinedSubType = string.IsNullOrWhiteSpace(MarshalUserDefinedSubTypeText) ? null : MarshalUserDefinedSubTypeText.Trim(),
			Guid = string.IsNullOrWhiteSpace(MarshalGuidText) ? null : MarshalGuidText.Trim(),
			NativeTypeName = string.IsNullOrWhiteSpace(MarshalNativeTypeNameText) ? null : MarshalNativeTypeNameText.Trim(),
			CustomMarshalerType = string.IsNullOrWhiteSpace(MarshalCustomMarshalerTypeText) ? null : MarshalCustomMarshalerTypeText.Trim(),
			Cookie = string.IsNullOrWhiteSpace(MarshalCookieText) ? null : MarshalCookieText.Trim(),
			IidParamIndex = ParseOptionalUInt(MarshalIidParamIndexText, Localization.T("Marshal IID parameter index")),
		};
	}

	public static bool OptionsEqual(MarshalTypeOptions? a, MarshalTypeOptions? b)
	{
		if (ReferenceEquals(a, b))
			return true;
		if (a is null || b is null)
			return false;
		static bool BytesEqual(byte[]? x, byte[]? y) =>
			x is null ? y is null : y is not null && x.AsSpan().SequenceEqual(y);
		return string.Equals(a.NativeType, b.NativeType, StringComparison.OrdinalIgnoreCase) &&
			BytesEqual(a.RawData, b.RawData) && a.Size == b.Size &&
			string.Equals(a.ElementType, b.ElementType, StringComparison.OrdinalIgnoreCase) &&
			a.ParamNumber == b.ParamNumber && a.NumElements == b.NumElements && a.Flags == b.Flags &&
			string.Equals(a.VariantType, b.VariantType, StringComparison.OrdinalIgnoreCase) &&
			string.Equals(a.UserDefinedSubType, b.UserDefinedSubType, StringComparison.Ordinal) &&
			string.Equals(a.Guid, b.Guid, StringComparison.Ordinal) &&
			string.Equals(a.NativeTypeName, b.NativeTypeName, StringComparison.Ordinal) &&
			string.Equals(a.CustomMarshalerType, b.CustomMarshalerType, StringComparison.Ordinal) &&
			string.Equals(a.Cookie, b.Cookie, StringComparison.Ordinal) && a.IidParamIndex == b.IidParamIndex;
	}

	private static int IndexOf(IReadOnlyList<string> list, string value)
	{
		for (var i = 0; i < list.Count; i++)
			if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
				return i;
		return -1;
	}

	private static uint? ParseOptionalUInt(string? text, string label)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		if (!uint.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 32-bit integer."), label));
		return value;
	}
}
