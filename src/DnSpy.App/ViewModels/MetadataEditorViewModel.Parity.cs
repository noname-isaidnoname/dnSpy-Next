// Adapted from dnSpy AsmEditor (Copyright (C) 2014-2019 de4dot@gmail.com, GPLv3); rewritten for Avalonia/.NET 11.
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;

namespace DnSpy.App.ViewModels;

public sealed partial class MetadataEditorViewModel
{
	public static readonly IReadOnlyList<string> SecurityActionItemsStatic = Enum.GetNames<SecurityAction>();
	public static readonly SecurityAction[] SecurityActionValues = Enum.GetValues<SecurityAction>();

	private static readonly IReadOnlyList<string> CallingConventionItemsList = new[]
	{
		"Default", "C", "StdCall", "ThisCall", "FastCall", "VarArg", "Unmanaged", "NativeVarArg",
	};
	private static readonly CallingConvention[] CallingConventionValues =
	{
		CallingConvention.Default, CallingConvention.C, CallingConvention.StdCall, CallingConvention.ThisCall,
		CallingConvention.FastCall, CallingConvention.VarArg, CallingConvention.Unmanaged, CallingConvention.NativeVarArg,
	};

	private static readonly IReadOnlyList<string> ImplMapCharSetItemsList = new[] { "NotSpec", "Ansi", "Unicode", "Auto" };
	private static readonly PInvokeAttributes[] ImplMapCharSetValues =
	{
		PInvokeAttributes.CharSetNotSpec, PInvokeAttributes.CharSetAnsi, PInvokeAttributes.CharSetUnicode, PInvokeAttributes.CharSetAuto,
	};
	private static readonly IReadOnlyList<string> ImplMapBestFitItemsList = new[] { "UseAssem", "Enabled", "Disabled" };
	private static readonly PInvokeAttributes[] ImplMapBestFitValues =
	{
		PInvokeAttributes.BestFitUseAssem, PInvokeAttributes.BestFitEnabled, PInvokeAttributes.BestFitDisabled,
	};
	private static readonly IReadOnlyList<string> ImplMapThrowItemsList = new[] { "UseAssem", "Enabled", "Disabled" };
	private static readonly PInvokeAttributes[] ImplMapThrowValues =
	{
		PInvokeAttributes.ThrowOnUnmappableCharUseAssem, PInvokeAttributes.ThrowOnUnmappableCharEnabled, PInvokeAttributes.ThrowOnUnmappableCharDisabled,
	};
	private static readonly IReadOnlyList<string> ImplMapCallConvItemsList = new[] { "Winapi", "Cdecl", "Stdcall", "Thiscall", "Fastcall" };
	private static readonly PInvokeAttributes[] ImplMapCallConvValues =
	{
		PInvokeAttributes.CallConvWinapi, PInvokeAttributes.CallConvCdecl, PInvokeAttributes.CallConvStdcall,
		PInvokeAttributes.CallConvThiscall, PInvokeAttributes.CallConvFastcall,
	};

	internal static readonly IReadOnlyList<string> MarshalNativeTypeItemsList = Enum.GetNames<NativeType>()
		.Where(n => n is not (nameof(NativeType.End) or nameof(NativeType.Max) or nameof(NativeType.NotInitialized)))
		.ToArray();
	internal static readonly IReadOnlyList<string> MarshalVariantTypeItemsList = Enum.GetNames<VariantType>();
	internal static readonly IReadOnlyList<string> MarshalElementTypeItemsList = new[] { nameof(NativeType.NotInitialized) }
		.Concat(Enum.GetNames<NativeType>().Where(n => n is not (nameof(NativeType.End) or nameof(NativeType.Max) or nameof(NativeType.NotInitialized) or nameof(NativeType.RawBlob))))
		.ToArray();

	private static readonly IReadOnlyList<string> ModuleKindItemsList = Enum.GetNames<ModuleKind>();
	private static readonly ModuleKind[] ModuleKindValues = Enum.GetValues<ModuleKind>();
	private static readonly IReadOnlyList<string> ModuleMachineItemsList = Enum.GetNames<Machine>();
	private static readonly Machine[] ModuleMachineValues = Enum.GetValues<Machine>();
	private static readonly IReadOnlyList<string> ModuleClrVersionItemsList = new[] { "1.0", "1.1", "2.0 - 3.5", "4.0 - 4.8", "Unknown" };
	private static readonly (uint Cor20, ushort Tables, string Runtime)[] ModuleClrVersionValues =
	{
		(0x00020000, 0x0100, "v1.0.3705"),
		(0x00020000, 0x0100, "v1.1.4322"),
		(0x00020005, 0x0200, "v2.0.50727"),
		(0x00020005, 0x0200, "v4.0.30319"),
	};

	private static readonly IReadOnlyList<string> ResourceKindItemsList = new[] { "Embedded", "AssemblyLinked", "Linked" };
	private static readonly IReadOnlyList<string> ResourceVisibilityItemsList = new[] { "Public", "Private" };

	private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
	{
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
		"continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
		"false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
		"internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
		"params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
		"uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
	};

	private bool _suppressValidation;
	private bool _validating;
	private bool _loadingParity;
	private bool _syncingHasSecurity;
	private bool _updatingModuleClrVersion;
	private MetadataResourceKind? _pendingResourceKind;

	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; } = new();
	/// <summary>Set by the dialog view to open the constructor picker for a custom attribute row.</summary>
	public Func<CustomAttributeRowViewModel, Task>? PickConstructorHandler { get; set; }
	public ObservableCollection<DeclSecurityRowViewModel> DeclSecurities { get; } = new();
	public ObservableCollection<InterfaceRowViewModel> Interfaces { get; } = new();
	public ObservableCollection<MethodSelectionRowViewModel> PropertyAdditionalGetters { get; } = new();
	public ObservableCollection<MethodSelectionRowViewModel> PropertyAdditionalSetters { get; } = new();
	public ObservableCollection<MethodSelectionRowViewModel> PropertyOtherMethods { get; } = new();
	public ObservableCollection<MethodSelectionRowViewModel> EventOtherMethods { get; } = new();
	public ObservableCollection<MethodOverrideRowViewModel> MethodOverrides { get; } = new();
	public ObservableCollection<MethodChoice> DeclarationChoices { get; } = new();
	public ObservableCollection<MethodChoice> BodyChoices { get; } = new();
	public ObservableCollection<MethodChoice> ModuleMethodChoices { get; } = new();

	public RelayCommand GenerateNewMvidCommand { get; private set; } = null!;
	public RelayCommand GenerateNewEncIdCommand { get; private set; } = null!;
	public RelayCommand GenerateNewEncBaseIdCommand { get; private set; } = null!;

	public bool IsFullLayout => !IsDuplicateSection && !IsNamespaceSection;
	public bool IsBaseTypeTabVisible => IsTypeSection;
	public bool IsInterfacesTabVisible => IsTypeSection;
	public bool IsCustomAttributesTabVisible => IsFullLayout;
	public bool IsSecurityDeclarationsTabVisible => IsTypeSection || IsMethodSection || IsAssemblySection;
	public bool IsSignatureTabVisible => IsMethodSection || IsPropertySection;
	public bool IsImplMapTabVisible => IsMethodSection || IsFieldSection;
	public bool IsOverridesTabVisible => IsMethodSection;
	public bool IsFieldTypeTabVisible => IsFieldSection;
	public bool IsMarshalTabVisible => IsFieldSection;
	public bool IsGettersTabVisible => IsPropertySection;
	public bool IsSettersTabVisible => IsPropertySection;
	public bool IsOtherMethodsTabVisible => IsPropertySection || IsEventSection;
	public bool IsEventTypeTabVisible => IsEventSection;
	public bool IsEventMethodsTabVisible => IsEventSection;

	// ---------------------------------------------------------------------
	// Option lists
	// ---------------------------------------------------------------------

	public IReadOnlyList<string> CallingConventionItems => CallingConventionItemsList;
	public IReadOnlyList<string> ImplMapCharSetItems => ImplMapCharSetItemsList;
	public IReadOnlyList<string> ImplMapBestFitItems => ImplMapBestFitItemsList;
	public IReadOnlyList<string> ImplMapThrowItems => ImplMapThrowItemsList;
	public IReadOnlyList<string> ImplMapCallConvItems => ImplMapCallConvItemsList;
	public IReadOnlyList<string> MarshalNativeTypeItems => MarshalNativeTypeItemsList;
	public IReadOnlyList<string> MarshalVariantTypeItems => MarshalVariantTypeItemsList;
	public IReadOnlyList<string> MarshalElementTypeItems => MarshalElementTypeItemsList;
	public IReadOnlyList<string> SecurityActionItems => SecurityActionItemsStatic;
	public IReadOnlyList<string> ModuleKindItems => ModuleKindItemsList;
	public IReadOnlyList<string> ModuleMachineItems => ModuleMachineItemsList;
	public IReadOnlyList<string> ModuleClrVersionItems => ModuleClrVersionItemsList;
	public IReadOnlyList<string> ResourceKindItems => ResourceKindItemsList;
	public IReadOnlyList<string> ResourceVisibilityItems => LocalizedItems(ResourceVisibilityItemsList);

	// ---------------------------------------------------------------------
	// Method extras
	// ---------------------------------------------------------------------

	private int _callingConventionIndex;
	private bool _methodExplicitThis;
	private bool _methodGenericFlag;
	private string _methodGenericParameterCountText = "";
	private string _sentinelParameterIndexText = "";
	private string _implMapModuleName = "";
	private string _implMapName = "";
	private bool _implMapNoMangle;
	private bool _implMapSupportsLastError;
	private int _implMapCharSetIndex;
	private int _implMapBestFitIndex;
	private int _implMapThrowIndex;
	private int _implMapCallConvIndex;

	public bool MethodHasThis
	{
		get => !MethodStatic;
		set
		{
			if (MethodStatic == value)
			{
				MethodStatic = !value;
				OnPropertyChanged();
				if (!value)
					MethodExplicitThis = false;
			}
		}
	}

	public bool MethodExplicitThis { get => _methodExplicitThis; set => SetMethodExtra(ref _methodExplicitThis, value); }
	public bool MethodGenericFlag { get => _methodGenericFlag; set => SetMethodExtra(ref _methodGenericFlag, value); }
	public string MethodGenericParameterCountText { get => _methodGenericParameterCountText; set => SetMethodExtra(ref _methodGenericParameterCountText, value ?? ""); }
	public int CallingConventionIndex { get => _callingConventionIndex; set => SetMethodExtra(ref _callingConventionIndex, Math.Clamp(value, 0, CallingConventionItemsList.Count - 1)); }
	public string SentinelParameterIndexText { get => _sentinelParameterIndexText; set => SetMethodExtra(ref _sentinelParameterIndexText, value ?? ""); }

	public string ImplMapModuleName { get => _implMapModuleName; set => SetMethodExtra(ref _implMapModuleName, value ?? ""); }
	public string ImplMapName { get => _implMapName; set => SetMethodExtra(ref _implMapName, value ?? ""); }
	public bool ImplMapNoMangle { get => _implMapNoMangle; set => SetMethodExtra(ref _implMapNoMangle, value); }
	public bool ImplMapSupportsLastError { get => _implMapSupportsLastError; set => SetMethodExtra(ref _implMapSupportsLastError, value); }
	public int ImplMapCharSetIndex { get => _implMapCharSetIndex; set => SetMethodExtra(ref _implMapCharSetIndex, Math.Clamp(value, 0, ImplMapCharSetItemsList.Count - 1)); }
	public int ImplMapBestFitIndex { get => _implMapBestFitIndex; set => SetMethodExtra(ref _implMapBestFitIndex, Math.Clamp(value, 0, ImplMapBestFitItemsList.Count - 1)); }
	public int ImplMapThrowIndex { get => _implMapThrowIndex; set => SetMethodExtra(ref _implMapThrowIndex, Math.Clamp(value, 0, ImplMapThrowItemsList.Count - 1)); }
	public int ImplMapCallConvIndex { get => _implMapCallConvIndex; set => SetMethodExtra(ref _implMapCallConvIndex, Math.Clamp(value, 0, ImplMapCallConvItemsList.Count - 1)); }

	private void SetMethodExtra<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		if (EqualityComparer<T>.Default.Equals(field, value))
			return;
		field = value;
		OnPropertyChanged(propertyName);
	}

	// ---------------------------------------------------------------------
	// Field extras
	// ---------------------------------------------------------------------

	private bool _fieldPinvokeImpl;
	private bool _fieldHasFieldMarshal;
	private bool _fieldHasFieldRVA;
	private string _fieldInitialValueHex = "";
	private string _fieldRvaText = "";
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

	public bool FieldPinvokeImpl { get => _fieldPinvokeImpl; set { if (SetProperty(ref _fieldPinvokeImpl, value)) OnPropertyChanged(nameof(FieldImplMapEnabled)); } }
	public bool FieldHasFieldMarshal { get => _fieldHasFieldMarshal; set => SetProperty(ref _fieldHasFieldMarshal, value); }
	public bool FieldHasFieldRVA { get => _fieldHasFieldRVA; set => SetProperty(ref _fieldHasFieldRVA, value); }
	public bool FieldImplMapEnabled => FieldPinvokeImpl;
	public string FieldInitialValueHex { get => _fieldInitialValueHex; set => SetProperty(ref _fieldInitialValueHex, value ?? ""); }
	public string FieldRvaText { get => _fieldRvaText; set => SetProperty(ref _fieldRvaText, value ?? ""); }

	public int MarshalNativeTypeIndex
	{
		get => _marshalNativeTypeIndex;
		set
		{
			if (SetProperty(ref _marshalNativeTypeIndex, Math.Clamp(value, 0, MarshalNativeTypeItemsList.Count - 1)))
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
	public string MarshalSelectedNativeType => MarshalNativeTypeItemsList.Count == 0 ? "" : MarshalNativeTypeItemsList[Math.Clamp(MarshalNativeTypeIndex, 0, MarshalNativeTypeItemsList.Count - 1)];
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
	public int MarshalElementTypeIndex { get => _marshalElementTypeIndex; set => SetProperty(ref _marshalElementTypeIndex, Math.Clamp(value, 0, MarshalElementTypeItemsList.Count - 1)); }
	public string MarshalParamNumberText { get => _marshalParamNumberText; set => SetProperty(ref _marshalParamNumberText, value ?? ""); }
	public string MarshalNumElementsText { get => _marshalNumElementsText; set => SetProperty(ref _marshalNumElementsText, value ?? ""); }
	public string MarshalFlagsText { get => _marshalFlagsText; set => SetProperty(ref _marshalFlagsText, value ?? ""); }
	public int MarshalVariantTypeIndex { get => _marshalVariantTypeIndex; set => SetProperty(ref _marshalVariantTypeIndex, Math.Clamp(value, 0, MarshalVariantTypeItemsList.Count - 1)); }
	public string MarshalUserDefinedSubTypeText { get => _marshalUserDefinedSubTypeText; set => SetProperty(ref _marshalUserDefinedSubTypeText, value ?? ""); }
	public string MarshalGuidText { get => _marshalGuidText; set => SetProperty(ref _marshalGuidText, value ?? ""); }
	public string MarshalNativeTypeNameText { get => _marshalNativeTypeNameText; set => SetProperty(ref _marshalNativeTypeNameText, value ?? ""); }
	public string MarshalCustomMarshalerTypeText { get => _marshalCustomMarshalerTypeText; set => SetProperty(ref _marshalCustomMarshalerTypeText, value ?? ""); }
	public string MarshalCookieText { get => _marshalCookieText; set => SetProperty(ref _marshalCookieText, value ?? ""); }
	public string MarshalIidParamIndexText { get => _marshalIidParamIndexText; set => SetProperty(ref _marshalIidParamIndexText, value ?? ""); }

	// ---------------------------------------------------------------------
	// Module properties
	// ---------------------------------------------------------------------

	private string _moduleName = "";
	private int _moduleKindIndex = 2;
	private int _moduleClrVersionIndex = 4;
	private string _moduleMvidText = "";
	private string _moduleEncIdText = "";
	private string _moduleEncBaseIdText = "";
	private string _moduleRuntimeVersionText = "";
	private string _moduleTablesHeaderVersionText = "";
	private string _moduleCor20RuntimeVersionText = "";
	private int _moduleEntryPointKindIndex;
	private int _moduleManagedEntryPointIndex;
	private string _moduleNativeEntryPointRvaText = "";
	private int _moduleMachineIndex;
	private Characteristics _moduleCharacteristics;
	private DllCharacteristics _moduleDllCharacteristics;
	private ComImageFlags _moduleCor20HeaderFlags;

	public string ModuleName { get => _moduleName; set => SetProperty(ref _moduleName, value ?? ""); }
	public int ModuleKindIndex { get => _moduleKindIndex; set => SetProperty(ref _moduleKindIndex, Math.Clamp(value, 0, ModuleKindItemsList.Count - 1)); }
	public int ModuleClrVersionIndex
	{
		get => _moduleClrVersionIndex;
		set
		{
			if (!SetProperty(ref _moduleClrVersionIndex, Math.Clamp(value, 0, ModuleClrVersionItemsList.Count - 1)))
				return;
			if (!_updatingModuleClrVersion && _moduleClrVersionIndex >= 0 && _moduleClrVersionIndex < ModuleClrVersionValues.Length)
			{
				var v = ModuleClrVersionValues[_moduleClrVersionIndex];
				_updatingModuleClrVersion = true;
				try
				{
					ModuleRuntimeVersionText = v.Runtime;
					ModuleCor20RuntimeVersionText = v.Cor20.ToString(CultureInfo.InvariantCulture);
					ModuleTablesHeaderVersionText = v.Tables.ToString(CultureInfo.InvariantCulture);
				}
				finally
				{
					_updatingModuleClrVersion = false;
				}
			}
		}
	}
	public string ModuleMvidText { get => _moduleMvidText; set => SetProperty(ref _moduleMvidText, value ?? ""); }
	public string ModuleEncIdText { get => _moduleEncIdText; set => SetProperty(ref _moduleEncIdText, value ?? ""); }
	public string ModuleEncBaseIdText { get => _moduleEncBaseIdText; set => SetProperty(ref _moduleEncBaseIdText, value ?? ""); }
	public string ModuleRuntimeVersionText { get => _moduleRuntimeVersionText; set => SetProperty(ref _moduleRuntimeVersionText, value ?? ""); }
	public string ModuleTablesHeaderVersionText { get => _moduleTablesHeaderVersionText; set => SetProperty(ref _moduleTablesHeaderVersionText, value ?? ""); }
	public string ModuleCor20RuntimeVersionText { get => _moduleCor20RuntimeVersionText; set => SetProperty(ref _moduleCor20RuntimeVersionText, value ?? ""); }
	public string ModuleNativeEntryPointRvaText { get => _moduleNativeEntryPointRvaText; set => SetProperty(ref _moduleNativeEntryPointRvaText, value ?? ""); }
	public int ModuleEntryPointKindIndex
	{
		get => _moduleEntryPointKindIndex;
		set
		{
			if (SetProperty(ref _moduleEntryPointKindIndex, Math.Clamp(value, 0, 2)))
			{
				OnPropertyChanged(nameof(ModuleEntryPointIsNone));
				OnPropertyChanged(nameof(ModuleEntryPointIsManaged));
				OnPropertyChanged(nameof(ModuleEntryPointIsNative));
			}
		}
	}
	public bool ModuleEntryPointIsNone { get => ModuleEntryPointKindIndex == 0; set { if (value) ModuleEntryPointKindIndex = 0; } }
	public bool ModuleEntryPointIsManaged { get => ModuleEntryPointKindIndex == 1; set { if (value) ModuleEntryPointKindIndex = 1; } }
	public bool ModuleEntryPointIsNative { get => ModuleEntryPointKindIndex == 2; set { if (value) ModuleEntryPointKindIndex = 2; } }
	public int ModuleManagedEntryPointIndex { get => _moduleManagedEntryPointIndex; set => SetProperty(ref _moduleManagedEntryPointIndex, Math.Clamp(value, 0, Math.Max(0, ModuleMethodChoices.Count - 1))); }
	public int ModuleMachineIndex { get => _moduleMachineIndex; set => SetProperty(ref _moduleMachineIndex, Math.Clamp(value, 0, ModuleMachineItemsList.Count - 1)); }

	public Characteristics ModuleCharacteristics
	{
		get => _moduleCharacteristics;
		set
		{
			if (_moduleCharacteristics == value)
				return;
			_moduleCharacteristics = value;
			OnPropertyChanged();
			NotifyModuleCharacteristicFlags();
		}
	}
	public DllCharacteristics ModuleDllCharacteristics
	{
		get => _moduleDllCharacteristics;
		set
		{
			if (_moduleDllCharacteristics == value)
				return;
			_moduleDllCharacteristics = value;
			OnPropertyChanged();
			NotifyModuleDllCharacteristicFlags();
		}
	}
	public ComImageFlags ModuleCor20HeaderFlags
	{
		get => _moduleCor20HeaderFlags;
		set
		{
			if (_moduleCor20HeaderFlags == value)
				return;
			_moduleCor20HeaderFlags = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(ModuleILOnly));
			OnPropertyChanged(nameof(ModuleILLibrary));
			OnPropertyChanged(nameof(ModuleBit32Required));
			OnPropertyChanged(nameof(ModuleBit32Preferred));
			OnPropertyChanged(nameof(ModuleTrackDebugData));
			OnPropertyChanged(nameof(ModuleStrongNameSigned));
		}
	}

	private void NotifyModuleCharacteristicFlags()
	{
		OnPropertyChanged(nameof(ModuleRelocsStripped));
		OnPropertyChanged(nameof(ModuleExecutableImage));
		OnPropertyChanged(nameof(ModuleLineNumsStripped));
		OnPropertyChanged(nameof(ModuleLocalSymsStripped));
		OnPropertyChanged(nameof(ModuleAggressiveWsTrim));
		OnPropertyChanged(nameof(ModuleLargeAddressAware));
		OnPropertyChanged(nameof(ModuleCharacteristicsReserved1));
		OnPropertyChanged(nameof(ModuleBytesReversedLo));
		OnPropertyChanged(nameof(ModuleBit32Machine));
		OnPropertyChanged(nameof(ModuleDebugStripped));
		OnPropertyChanged(nameof(ModuleRemovableRunFromSwap));
		OnPropertyChanged(nameof(ModuleNetRunFromSwap));
		OnPropertyChanged(nameof(ModuleSystem));
		OnPropertyChanged(nameof(ModuleDll));
		OnPropertyChanged(nameof(ModuleUpSystemOnly));
		OnPropertyChanged(nameof(ModuleBytesReversedHi));
	}

	private void NotifyModuleDllCharacteristicFlags()
	{
		OnPropertyChanged(nameof(ModuleDllCharacteristicsReserved1));
		OnPropertyChanged(nameof(ModuleDllCharacteristicsReserved2));
		OnPropertyChanged(nameof(ModuleDllCharacteristicsReserved3));
		OnPropertyChanged(nameof(ModuleDllCharacteristicsReserved4));
		OnPropertyChanged(nameof(ModuleDllCharacteristicsReserved5));
		OnPropertyChanged(nameof(ModuleHighEntropyVA));
		OnPropertyChanged(nameof(ModuleDynamicBase));
		OnPropertyChanged(nameof(ModuleForceIntegrity));
		OnPropertyChanged(nameof(ModuleNxCompat));
		OnPropertyChanged(nameof(ModuleNoIsolation));
		OnPropertyChanged(nameof(ModuleNoSeh));
		OnPropertyChanged(nameof(ModuleNoBind));
		OnPropertyChanged(nameof(ModuleAppContainer));
		OnPropertyChanged(nameof(ModuleWdmDriver));
		OnPropertyChanged(nameof(ModuleGuardCf));
		OnPropertyChanged(nameof(ModuleTerminalServerAware));
	}

	private bool GetModuleChar(Characteristics flag) => (_moduleCharacteristics & flag) != 0;
	private bool GetModuleDllChar(DllCharacteristics flag) => (_moduleDllCharacteristics & flag) != 0;
	private void SetModuleDllChar(DllCharacteristics flag, bool value)
	{
		_moduleDllCharacteristics = value ? _moduleDllCharacteristics | flag : _moduleDllCharacteristics & ~flag;
		OnPropertyChanged();
	}
	private bool GetModuleCorFlag(ComImageFlags flag) => (_moduleCor20HeaderFlags & flag) != 0;
	private void SetModuleCorFlag(ComImageFlags flag, bool value)
	{
		_moduleCor20HeaderFlags = value ? _moduleCor20HeaderFlags | flag : _moduleCor20HeaderFlags & ~flag;
		OnPropertyChanged();
	}

	public bool ModuleRelocsStripped { get => GetModuleChar(Characteristics.RelocsStripped); set => SetModuleCharProperty(Characteristics.RelocsStripped, value); }
	public bool ModuleExecutableImage { get => GetModuleChar(Characteristics.ExecutableImage); set => SetModuleCharProperty(Characteristics.ExecutableImage, value); }
	public bool ModuleLineNumsStripped { get => GetModuleChar(Characteristics.LineNumsStripped); set => SetModuleCharProperty(Characteristics.LineNumsStripped, value); }
	public bool ModuleLocalSymsStripped { get => GetModuleChar(Characteristics.LocalSymsStripped); set => SetModuleCharProperty(Characteristics.LocalSymsStripped, value); }
	public bool ModuleAggressiveWsTrim { get => GetModuleChar(Characteristics.AggressiveWsTrim); set => SetModuleCharProperty(Characteristics.AggressiveWsTrim, value); }
	public bool ModuleLargeAddressAware { get => GetModuleChar(Characteristics.LargeAddressAware); set => SetModuleCharProperty(Characteristics.LargeAddressAware, value); }
	public bool ModuleCharacteristicsReserved1 { get => GetModuleChar(Characteristics.Reserved1); set => SetModuleCharProperty(Characteristics.Reserved1, value); }
	public bool ModuleBytesReversedLo { get => GetModuleChar(Characteristics.BytesReversedLo); set => SetModuleCharProperty(Characteristics.BytesReversedLo, value); }
	public bool ModuleBit32Machine { get => GetModuleChar(Characteristics.Bit32Machine); set => SetModuleCharProperty(Characteristics.Bit32Machine, value); }
	public bool ModuleDebugStripped { get => GetModuleChar(Characteristics.DebugStripped); set => SetModuleCharProperty(Characteristics.DebugStripped, value); }
	public bool ModuleRemovableRunFromSwap { get => GetModuleChar(Characteristics.RemovableRunFromSwap); set => SetModuleCharProperty(Characteristics.RemovableRunFromSwap, value); }
	public bool ModuleNetRunFromSwap { get => GetModuleChar(Characteristics.NetRunFromSwap); set => SetModuleCharProperty(Characteristics.NetRunFromSwap, value); }
	public bool ModuleSystem { get => GetModuleChar(Characteristics.System); set => SetModuleCharProperty(Characteristics.System, value); }
	public bool ModuleDll { get => GetModuleChar(Characteristics.Dll); set => SetModuleCharProperty(Characteristics.Dll, value); }
	public bool ModuleUpSystemOnly { get => GetModuleChar(Characteristics.UpSystemOnly); set => SetModuleCharProperty(Characteristics.UpSystemOnly, value); }
	public bool ModuleBytesReversedHi { get => GetModuleChar(Characteristics.BytesReversedHi); set => SetModuleCharProperty(Characteristics.BytesReversedHi, value); }

	private void SetModuleCharProperty(Characteristics flag, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		var updated = value ? _moduleCharacteristics | flag : _moduleCharacteristics & ~flag;
		if (updated == _moduleCharacteristics)
			return;
		_moduleCharacteristics = updated;
		OnPropertyChanged(propertyName);
		OnPropertyChanged(nameof(ModuleCharacteristics));
	}

	public bool ModuleDllCharacteristicsReserved1 { get => GetModuleDllChar(DllCharacteristics.Reserved1); set => SetModuleDllCharProperty(DllCharacteristics.Reserved1, value); }
	public bool ModuleDllCharacteristicsReserved2 { get => GetModuleDllChar(DllCharacteristics.Reserved2); set => SetModuleDllCharProperty(DllCharacteristics.Reserved2, value); }
	public bool ModuleDllCharacteristicsReserved3 { get => GetModuleDllChar(DllCharacteristics.Reserved3); set => SetModuleDllCharProperty(DllCharacteristics.Reserved3, value); }
	public bool ModuleDllCharacteristicsReserved4 { get => GetModuleDllChar(DllCharacteristics.Reserved4); set => SetModuleDllCharProperty(DllCharacteristics.Reserved4, value); }
	public bool ModuleDllCharacteristicsReserved5 { get => GetModuleDllChar(DllCharacteristics.Reserved5); set => SetModuleDllCharProperty(DllCharacteristics.Reserved5, value); }
	public bool ModuleHighEntropyVA { get => GetModuleDllChar(DllCharacteristics.HighEntropyVA); set => SetModuleDllCharProperty(DllCharacteristics.HighEntropyVA, value); }
	public bool ModuleDynamicBase { get => GetModuleDllChar(DllCharacteristics.DynamicBase); set => SetModuleDllCharProperty(DllCharacteristics.DynamicBase, value); }
	public bool ModuleForceIntegrity { get => GetModuleDllChar(DllCharacteristics.ForceIntegrity); set => SetModuleDllCharProperty(DllCharacteristics.ForceIntegrity, value); }
	public bool ModuleNxCompat { get => GetModuleDllChar(DllCharacteristics.NxCompat); set => SetModuleDllCharProperty(DllCharacteristics.NxCompat, value); }
	public bool ModuleNoIsolation { get => GetModuleDllChar(DllCharacteristics.NoIsolation); set => SetModuleDllCharProperty(DllCharacteristics.NoIsolation, value); }
	public bool ModuleNoSeh { get => GetModuleDllChar(DllCharacteristics.NoSeh); set => SetModuleDllCharProperty(DllCharacteristics.NoSeh, value); }
	public bool ModuleNoBind { get => GetModuleDllChar(DllCharacteristics.NoBind); set => SetModuleDllCharProperty(DllCharacteristics.NoBind, value); }
	public bool ModuleAppContainer { get => GetModuleDllChar(DllCharacteristics.AppContainer); set => SetModuleDllCharProperty(DllCharacteristics.AppContainer, value); }
	public bool ModuleWdmDriver { get => GetModuleDllChar(DllCharacteristics.WdmDriver); set => SetModuleDllCharProperty(DllCharacteristics.WdmDriver, value); }
	public bool ModuleGuardCf { get => GetModuleDllChar(DllCharacteristics.GuardCf); set => SetModuleDllCharProperty(DllCharacteristics.GuardCf, value); }
	public bool ModuleTerminalServerAware { get => GetModuleDllChar(DllCharacteristics.TerminalServerAware); set => SetModuleDllCharProperty(DllCharacteristics.TerminalServerAware, value); }

	private void SetModuleDllCharProperty(DllCharacteristics flag, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		var updated = value ? _moduleDllCharacteristics | flag : _moduleDllCharacteristics & ~flag;
		if (updated == _moduleDllCharacteristics)
			return;
		_moduleDllCharacteristics = updated;
		OnPropertyChanged(propertyName);
		OnPropertyChanged(nameof(ModuleDllCharacteristics));
	}

	public bool ModuleILOnly { get => GetModuleCorFlag(ComImageFlags.ILOnly); set => SetModuleCorFlagProperty(ComImageFlags.ILOnly, value); }
	public bool ModuleILLibrary { get => GetModuleCorFlag(ComImageFlags.ILLibrary); set => SetModuleCorFlagProperty(ComImageFlags.ILLibrary, value); }
	public bool ModuleBit32Required { get => GetModuleCorFlag(ComImageFlags.Bit32Required); set => SetModuleCorFlagProperty(ComImageFlags.Bit32Required, value); }
	public bool ModuleBit32Preferred { get => GetModuleCorFlag(ComImageFlags.Bit32Preferred); set => SetModuleCorFlagProperty(ComImageFlags.Bit32Preferred, value); }
	public bool ModuleTrackDebugData { get => GetModuleCorFlag(ComImageFlags.TrackDebugData); set => SetModuleCorFlagProperty(ComImageFlags.TrackDebugData, value); }
	public bool ModuleStrongNameSigned { get => GetModuleCorFlag(ComImageFlags.StrongNameSigned); set => SetModuleCorFlagProperty(ComImageFlags.StrongNameSigned, value); }

	private void SetModuleCorFlagProperty(ComImageFlags flag, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		var updated = value ? _moduleCor20HeaderFlags | flag : _moduleCor20HeaderFlags & ~flag;
		if (updated == _moduleCor20HeaderFlags)
			return;
		_moduleCor20HeaderFlags = updated;
		OnPropertyChanged(propertyName);
		OnPropertyChanged(nameof(ModuleCor20HeaderFlags));
	}

	// ---------------------------------------------------------------------
	// Resource properties
	// ---------------------------------------------------------------------

	private int _resourceKindIndex;
	private string _resourceName = "";
	private int _resourceVisibilityIndex;
	private string _resourceDataHex = "";
	private string _resourceAssemblyName = "";
	private string _resourceAssemblyVersionText = "0.0.0.0";
	private string _resourceAssemblyCulture = "";
	private string _resourceAssemblyTokenHex = "";
	private string _resourceFileName = "";
	private string _resourceFileHashHex = "";
	private bool _resourceFileContainsNoMetadata = true;

	public string? ResourceOriginalName { get; private set; }
	public string? NamespaceOriginalName { get; private set; }

	public int ResourceKindIndex
	{
		get => _resourceKindIndex;
		set
		{
			if (SetProperty(ref _resourceKindIndex, Math.Clamp(value, 0, ResourceKindItemsList.Count - 1)))
			{
				OnPropertyChanged(nameof(IsResourceEmbedded));
				OnPropertyChanged(nameof(IsResourceAssemblyLinked));
				OnPropertyChanged(nameof(IsResourceLinked));
			}
		}
	}
	public bool IsResourceEmbedded => ResourceKindIndex == 0;
	public bool IsResourceAssemblyLinked => ResourceKindIndex == 1;
	public bool IsResourceLinked => ResourceKindIndex == 2;
	public string ResourceName { get => _resourceName; set => SetProperty(ref _resourceName, value ?? ""); }
	public int ResourceVisibilityIndex { get => _resourceVisibilityIndex; set => SetProperty(ref _resourceVisibilityIndex, Math.Clamp(value, 0, 1)); }
	public string ResourceDataHex { get => _resourceDataHex; set => SetProperty(ref _resourceDataHex, value ?? ""); }
	public string ResourceAssemblyName { get => _resourceAssemblyName; set => SetProperty(ref _resourceAssemblyName, value ?? ""); }

	/// <summary>Populates the assembly-linked resource fields from a loaded workspace assembly.</summary>
	public void SelectResourceAssembly(LoadedAssembly assembly, bool includeToken = true)
	{
		if (assembly?.Assembly is not { } asm)
			return;
		ResourceAssemblyName = asm.Name?.String ?? "";
		ResourceAssemblyVersionText = asm.Version?.ToString() ?? "0.0.0.0";
		ResourceAssemblyCulture = asm.Culture?.String ?? "";
		var token = asm.PublicKeyToken?.Data;
		ResourceAssemblyTokenHex = includeToken && token is { Length: > 0 }
			? MetadataOptionParsing.FormatHex(token)
			: "";
	}
	public string ResourceAssemblyVersionText { get => _resourceAssemblyVersionText; set => SetProperty(ref _resourceAssemblyVersionText, value ?? ""); }
	public string ResourceAssemblyCulture { get => _resourceAssemblyCulture; set => SetProperty(ref _resourceAssemblyCulture, value ?? ""); }
	public string ResourceAssemblyTokenHex { get => _resourceAssemblyTokenHex; set => SetProperty(ref _resourceAssemblyTokenHex, value ?? ""); }
	public string ResourceFileName { get => _resourceFileName; set => SetProperty(ref _resourceFileName, value ?? ""); }
	public string ResourceFileHashHex { get => _resourceFileHashHex; set => SetProperty(ref _resourceFileHashHex, value ?? ""); }
	public bool ResourceFileContainsNoMetadata { get => _resourceFileContainsNoMetadata; set => SetProperty(ref _resourceFileContainsNoMetadata, value); }

	// ---------------------------------------------------------------------
	// Factories
	// ---------------------------------------------------------------------

	public static MetadataEditorViewModel ForEditModule(LoadedAssembly assembly, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditModule);
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateResource(LoadedAssembly assembly, MetadataResourceKind kind = MetadataResourceKind.Embedded, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateResource) { _pendingResourceKind = kind };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateAssemblyLinkedResource(LoadedAssembly assembly, ModuleDef? module = null) =>
		ForCreateResource(assembly, MetadataResourceKind.AssemblyLinked, module);

	public static MetadataEditorViewModel ForCreateFileLinkedResource(LoadedAssembly assembly, ModuleDef? module = null) =>
		ForCreateResource(assembly, MetadataResourceKind.Linked, module);

	public static MetadataEditorViewModel ForEditResource(LoadedAssembly assembly, string resourceName, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditResource) { ResourceOriginalName = resourceName };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditNamespace(LoadedAssembly assembly, string ns, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditNamespace) { NamespaceOriginalName = ns };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	// ---------------------------------------------------------------------
	// Initialization / tracking / validation plumbing
	// ---------------------------------------------------------------------

	private void InitializeParity()
	{
		GenerateNewMvidCommand = new RelayCommand(() => ModuleMvidText = Guid.NewGuid().ToString());
		GenerateNewEncIdCommand = new RelayCommand(() => ModuleEncIdText = Guid.NewGuid().ToString());
		GenerateNewEncBaseIdCommand = new RelayCommand(() => ModuleEncBaseIdText = Guid.NewGuid().ToString());
		PropertyChanged += OnSelfPropertyChanged;
		TrackCollection(Parameters);
		TrackCollection(GenericParameters);
		TrackCollection(TypeGenericParameters);
		TrackCollection(CustomAttributes);
		TrackCollection(DeclSecurities);
		TrackCollection(Interfaces);
		TrackCollection(PropertyAdditionalGetters);
		TrackCollection(PropertyAdditionalSetters);
		TrackCollection(PropertyOtherMethods);
		TrackCollection(EventOtherMethods);
		TrackCollection(MethodOverrides);
	}

	private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MethodStatic))
		{
			OnPropertyChanged(nameof(MethodHasThis));
			if (MethodStatic && _methodExplicitThis)
			{
				_methodExplicitThis = false;
				OnPropertyChanged(nameof(MethodExplicitThis));
			}
		}
		if (e.PropertyName is nameof(ErrorMessage) or nameof(ValidationError) or nameof(HasError) or nameof(CanSave) or
			nameof(AssemblyFullNamePreview) or nameof(MethodHasThis))
			return;
		if (!_suppressValidation && !_validating)
			Revalidate();
	}

	private void TrackCollection<T>(ObservableCollection<T> collection) where T : INotifyPropertyChanged
	{
		collection.CollectionChanged += (_, e) =>
		{
			if (e.OldItems is not null)
			{
				foreach (INotifyPropertyChanged item in e.OldItems)
					item.PropertyChanged -= OnTrackedItemChanged;
			}
			if (e.NewItems is not null)
			{
				foreach (INotifyPropertyChanged item in e.NewItems)
					item.PropertyChanged += OnTrackedItemChanged;
			}
			OnParityCollectionsChanged();
			Revalidate();
		};
	}

	private void OnTrackedItemChanged(object? sender, PropertyChangedEventArgs e)
	{
		OnParityCollectionsChanged();
		Revalidate();
	}

	private void OnParityCollectionsChanged()
	{
		if (_loadingParity)
			return;
		SyncHasSecurityFromRows();
	}

	private void SyncHasSecurityFromRows()
	{
		if (_syncingHasSecurity)
			return;
		_syncingHasSecurity = true;
		try
		{
			var hasSecurity = DeclSecurities.Any(d => d.UseXml || d.SecurityAttributes.Count > 0) ||
				CustomAttributes.Any(c => string.Equals((c.ConstructorType ?? "").Trim(), "System.Security.SuppressUnmanagedCodeSecurityAttribute", StringComparison.Ordinal));
			if (IsTypeSection && TypeHasSecurity != hasSecurity)
				TypeHasSecurity = hasSecurity;
			if (IsMethodSection && MethodHasSecurity != hasSecurity)
				MethodHasSecurity = hasSecurity;
		}
		finally
		{
			_syncingHasSecurity = false;
		}
	}

	private void ClearParityCollections()
	{
		_loadingParity = true;
		try
		{
			CustomAttributes.Clear();
			DeclSecurities.Clear();
			Interfaces.Clear();
			PropertyAdditionalGetters.Clear();
			PropertyAdditionalSetters.Clear();
			PropertyOtherMethods.Clear();
			EventOtherMethods.Clear();
			MethodOverrides.Clear();
			DeclarationChoices.Clear();
			BodyChoices.Clear();
			ModuleMethodChoices.Clear();
		}
		finally
		{
			_loadingParity = false;
		}
	}

	/// <summary>Runs live validation immediately (used after row-internal collection edits).</summary>
	public void RevalidateNow()
	{
		_validationError = null;
		Revalidate();
	}

	private void Revalidate()
	{
		if (_suppressValidation || _validating)
			return;
		_validating = true;
		try
		{
			string? error;
			try
			{
				error = ComputeValidationError();
			}
			catch (Exception ex)
			{
				error = ex.Message;
			}
			var hadOperationError = _errorMessage is not null;
			if (hadOperationError || !string.Equals(_validationError, error, StringComparison.Ordinal))
			{
				_errorMessage = null;
				_validationError = error;
				OnPropertyChanged(nameof(ValidationError));
				OnPropertyChanged(nameof(ErrorMessage));
				OnPropertyChanged(nameof(HasError));
				OnPropertyChanged(nameof(CanSave));
			}
		}
		finally
		{
			_validating = false;
		}
	}

	// ---------------------------------------------------------------------
	// Row mutation helpers (called by dialog code-behind)
	// ---------------------------------------------------------------------

	public void AddCustomAttribute()
	{
		var row = new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" };
		WireCustomAttributeRow(row);
		CustomAttributes.Add(row);
	}

	private void WireCustomAttributeRow(CustomAttributeRowViewModel row)
	{
		row.PickConstructorCommand = new AsyncRelayCommand(async () =>
		{
			if (PickConstructorHandler is not null)
				await PickConstructorHandler(row);
		});
	}

	public void RemoveCustomAttribute(CustomAttributeRowViewModel row) => CustomAttributes.Remove(row);

	/// <summary>
	/// Picks a constructor signature for a custom attribute row and auto-populates typed
	/// argument rows from the signature (preserving existing values positionally).
	/// </summary>
	public void ApplyCustomAttributeConstructor(CustomAttributeRowViewModel row, string typeFullName, IReadOnlyList<string> parameterTypes)
	{
		if (row is null)
			return;
		row.ConstructorType = typeFullName ?? "";
		row.ConstructorParameterTypes.Clear();
		if (parameterTypes is not null)
			row.ConstructorParameterTypes.AddRange(parameterTypes);
		var existing = row.ConstructorArguments.Select(a => (a.Type, a.Value)).ToList();
		row.ConstructorArguments.Clear();
		var count = parameterTypes?.Count ?? 0;
		for (var i = 0; i < count; i++)
		{
			var ptype = parameterTypes![i];
			var arg = new CustomAttributeArgumentRowViewModel { Type = ptype };
			arg.Value = i < existing.Count ? existing[i].Value : DefaultCustomAttributeValue(ptype);
			row.ConstructorArguments.Add(arg);
		}
		row.RefreshDisplayText();
		Revalidate();
	}

	private static string DefaultCustomAttributeValue(string type)
	{
		var t = (type ?? "").Trim();
		if (t is "bool" or "System.Boolean") return "false";
		if (t is "char" or "System.Char") return "0";
		if (t is "string" or "System.String") return "";
		if (t is "sbyte" or "System.SByte" or "byte" or "System.Byte" or "short" or "System.Int16" or "ushort" or "System.UInt16" or
			"int" or "System.Int32" or "uint" or "System.UInt32" or "long" or "System.Int64" or "ulong" or "System.UInt64" or
			"float" or "System.Single" or "double" or "System.Double")
			return "0";
		if (t.EndsWith("[]", StringComparison.Ordinal)) return "[]";
		if (t.Contains("System.Type", StringComparison.Ordinal)) return "System.Object";
		return "0";
	}
	public void AddCustomAttributeArgument(CustomAttributeRowViewModel row) { row.AddArgument(); row.RefreshDisplayText(); }
	public void RemoveCustomAttributeArgument(CustomAttributeRowViewModel row, CustomAttributeArgumentRowViewModel arg) { row.RemoveArgument(arg); row.RefreshDisplayText(); }
	public void AddCustomAttributeNamedArgument(CustomAttributeRowViewModel row) { row.AddNamedArgument(); row.RefreshDisplayText(); }
	public void RemoveCustomAttributeNamedArgument(CustomAttributeRowViewModel row, CustomAttributeNamedArgumentRowViewModel arg) { row.RemoveNamedArgument(arg); row.RefreshDisplayText(); }

	public void AddDeclSecurity()
	{
		var row = new DeclSecurityRowViewModel { ActionIndex = Array.IndexOf(SecurityActionValues, SecurityAction.Demand) };
		if (row.ActionIndex < 0)
			row.ActionIndex = 0;
		var attr = new SecurityAttributeRowViewModel { Type = "System.Security.Permissions.SecurityPermissionAttribute" };
		attr.NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel { IsField = false, Name = "Unrestricted", Type = "System.Boolean", Value = "true" });
		attr.UpdateDisplayText();
		row.SecurityAttributes.Add(attr);
		row.UpdateDisplayText();
		DeclSecurities.Add(row);
	}

	public void RemoveDeclSecurity(DeclSecurityRowViewModel row) => DeclSecurities.Remove(row);
	public void AddSecurityAttribute(DeclSecurityRowViewModel row) { row.AddSecurityAttribute(); }
	public void RemoveSecurityAttribute(DeclSecurityRowViewModel row, SecurityAttributeRowViewModel attr) { row.RemoveSecurityAttribute(attr); row.UpdateDisplayText(); }
	public void AddSecurityNamedArgument(SecurityAttributeRowViewModel attr) { attr.AddNamedArgument(); attr.UpdateDisplayText(); }
	public void RemoveSecurityNamedArgument(SecurityAttributeRowViewModel attr, CustomAttributeNamedArgumentRowViewModel arg) { attr.RemoveNamedArgument(arg); attr.UpdateDisplayText(); }

	public void AddInterface() => Interfaces.Add(new InterfaceRowViewModel { TypeName = "System.IDisposable" });
	public void RemoveInterface(InterfaceRowViewModel row) => Interfaces.Remove(row);
	public void AddInterfaceCustomAttribute(InterfaceRowViewModel row)
	{
		row.AddCustomAttribute();
		if (row.CustomAttributes.Count > 0)
			WireCustomAttributeRow(row.CustomAttributes[^1]);
	}
	public void RemoveInterfaceCustomAttribute(InterfaceRowViewModel row, CustomAttributeRowViewModel ca) => row.CustomAttributes.Remove(ca);

	public void AddPropertyAdditionalGetter() => PropertyAdditionalGetters.Add(NewMethodSelectionRow());
	public void RemovePropertyAdditionalGetter(MethodSelectionRowViewModel row) => PropertyAdditionalGetters.Remove(row);
	public void AddPropertyAdditionalSetter() => PropertyAdditionalSetters.Add(NewMethodSelectionRow());
	public void RemovePropertyAdditionalSetter(MethodSelectionRowViewModel row) => PropertyAdditionalSetters.Remove(row);
	public void AddPropertyOtherMethod() => PropertyOtherMethods.Add(NewMethodSelectionRow());
	public void RemovePropertyOtherMethod(MethodSelectionRowViewModel row) => PropertyOtherMethods.Remove(row);
	public void AddEventOtherMethod() => EventOtherMethods.Add(NewMethodSelectionRow());
	public void RemoveEventOtherMethod(MethodSelectionRowViewModel row) => EventOtherMethods.Remove(row);
	private MethodSelectionRowViewModel NewMethodSelectionRow() => new(MethodChoices) { SelectedMethod = MethodChoices.Count > 1 ? MethodChoices[1] : MethodChoices.FirstOrDefault() };

	public void AddMethodOverride()
	{
		var row = new MethodOverrideRowViewModel(DeclarationChoices, BodyChoices);
		row.Declaration = DeclarationChoices.Count > 1 ? DeclarationChoices[1] : DeclarationChoices.FirstOrDefault();
		row.Body = BodyChoices.FirstOrDefault();
		MethodOverrides.Add(row);
	}

	public void RemoveMethodOverride(MethodOverrideRowViewModel row) => MethodOverrides.Remove(row);

	// ---------------------------------------------------------------------
	// Reinitialize / populate parity data
	// ---------------------------------------------------------------------

	private void PopulateEditModule()
	{
		var module = ActiveModule;
		ModuleName = module.Name?.String ?? "";
		ModuleKindIndex = Math.Max(0, Array.IndexOf(ModuleKindValues, module.Kind));
		ModuleMachineIndex = Math.Max(0, Array.IndexOf(ModuleMachineValues, module.Machine));
		ModuleCharacteristics = module.Characteristics;
		ModuleDllCharacteristics = module.DllCharacteristics;
		_moduleCor20HeaderFlags = module.Cor20HeaderFlags;
		ModuleMvidText = module.Mvid?.ToString() ?? "";
		ModuleEncIdText = module.EncId?.ToString() ?? "";
		ModuleEncBaseIdText = module.EncBaseId?.ToString() ?? "";
		ModuleRuntimeVersionText = module.RuntimeVersion ?? "";
		ModuleTablesHeaderVersionText = module.TablesHeaderVersion?.ToString(CultureInfo.InvariantCulture) ?? "";
		ModuleCor20RuntimeVersionText = module.Cor20HeaderRuntimeVersion?.ToString(CultureInfo.InvariantCulture) ?? "";
		ModuleNativeEntryPointRvaText = ((uint)module.NativeEntryPoint).ToString(CultureInfo.InvariantCulture);
		ModuleEntryPointKindIndex = module.NativeEntryPoint != 0 ? 2 : (module.ManagedEntryPoint is not null ? 1 : 0);
		BuildModuleMethodChoices(module);
		if (module.ManagedEntryPoint is MethodDef md)
		{
			for (var i = 0; i < ModuleMethodChoices.Count; i++)
			{
				if (ModuleMethodChoices[i].Token == (int)md.MDToken.Raw)
				{
					ModuleManagedEntryPointIndex = i;
					break;
				}
			}
		}
		var clrIdx = 4;
		for (var i = 0; i < ModuleClrVersionValues.Length; i++)
		{
			if (ModuleClrVersionValues[i].Cor20 == (module.Cor20HeaderRuntimeVersion ?? 0) &&
				ModuleClrVersionValues[i].Tables == (module.TablesHeaderVersion ?? 0) &&
				string.Equals(ModuleClrVersionValues[i].Runtime, module.RuntimeVersion, StringComparison.Ordinal))
			{
				clrIdx = i;
				break;
			}
		}
		_updatingModuleClrVersion = true;
		try
		{
			ModuleClrVersionIndex = clrIdx;
		}
		finally
		{
			_updatingModuleClrVersion = false;
		}
		OnPropertyChanged(nameof(ModuleCharacteristics));
		OnPropertyChanged(nameof(ModuleDllCharacteristics));
		OnPropertyChanged(nameof(ModuleCor20HeaderFlags));
	}

	private void BuildModuleMethodChoices(ModuleDef module)
	{
		ModuleMethodChoices.Clear();
		foreach (var type in module.GetTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
		{
			foreach (var method in type.Methods.OrderBy(m => m.MDToken.Raw))
			{
				var token = (int)method.MDToken.Raw;
				ModuleMethodChoices.Add(new MethodChoice(token, $"{method.Name} ({DisplayFormatter.FormatMethodSignature(method)}) [{type.FullName}] [0x{token:X8}]"));
			}
		}
		OnPropertyChanged(nameof(ModuleManagedEntryPointIndex));
	}

	private void PopulateCreateResource()
	{
		var module = ActiveModule;
		var kind = _pendingResourceKind ?? MetadataResourceKind.Embedded;
		ResourceKindIndex = kind switch
		{
			MetadataResourceKind.AssemblyLinked => 1,
			MetadataResourceKind.Linked => 2,
			_ => 0,
		};
		ResourceVisibilityIndex = 0;
		ResourceDataHex = "";
		ResourceFileContainsNoMetadata = true;
		ResourceFileHashHex = "";
		ResourceAssemblyVersionText = "0.0.0.0";
		ResourceAssemblyCulture = "";
		ResourceAssemblyName = module.CorLibTypes.AssemblyRef?.Name?.String ?? "";
		ResourceAssemblyTokenHex = MetadataOptionParsing.FormatHex(module.CorLibTypes.AssemblyRef?.PublicKeyOrToken?.Token?.Data);
		if (kind == MetadataResourceKind.AssemblyLinked)
		{
			ResourceName = "asmlinked";
			var corlib = module.CorLibTypes.AssemblyRef;
			ResourceAssemblyName = corlib?.Name?.String ?? "mscorlib";
			ResourceAssemblyVersionText = (corlib?.Version ?? new Version(0, 0, 0, 0)).ToString();
			ResourceAssemblyCulture = corlib?.Culture?.String ?? "";
			ResourceAssemblyTokenHex = MetadataOptionParsing.FormatHex(corlib?.PublicKeyOrToken?.Token?.Data);
		}
		else if (kind == MetadataResourceKind.Linked)
		{
			ResourceName = "filelinked";
			ResourceFileName = "somefile";
		}
		else
		{
			ResourceName = "my.resources";
			ResourceFileName = "";
		}
	}

	private void PopulateEditResource()
	{
		var resource = ActiveModule.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, ResourceOriginalName, StringComparison.Ordinal))
			?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Resource '{0}' was not found."), ResourceOriginalName));
		ResourceOriginalName = resource.Name?.String ?? "";
		ResourceName = ResourceOriginalName;
		ResourceKindIndex = resource.ResourceType switch
		{
			ResourceType.AssemblyLinked => 1,
			ResourceType.Linked => 2,
			_ => 0,
		};
		ResourceVisibilityIndex = (resource.Attributes & ManifestResourceAttributes.VisibilityMask) == ManifestResourceAttributes.Private ? 1 : 0;
		switch (resource)
		{
		case EmbeddedResource er:
			ResourceDataHex = MetadataOptionParsing.FormatHex(er.CreateReader().ToArray());
			break;
		case AssemblyLinkedResource ar:
			ResourceAssemblyName = ar.Assembly?.Name?.String ?? "";
			ResourceAssemblyVersionText = (ar.Assembly?.Version ?? new Version(0, 0, 0, 0)).ToString();
			ResourceAssemblyCulture = ar.Assembly?.Culture?.String ?? "";
			ResourceAssemblyTokenHex = MetadataOptionParsing.FormatHex(ar.Assembly?.PublicKeyOrToken?.Token?.Data);
			break;
		case LinkedResource lr:
			ResourceFileName = lr.File?.Name?.String ?? "";
			ResourceFileHashHex = MetadataOptionParsing.FormatHex(lr.File?.HashValue);
			ResourceFileContainsNoMetadata = lr.File is null || lr.File.ContainsNoMetadata;
			break;
		}
	}

	private void PopulateEditNamespace()
	{
		Name = NamespaceOriginalName ?? "";
	}

	private void PopulateParityForCurrentMode()
	{
		_loadingParity = true;
		try
		{
			BuildMethodChoicesForParity();
			switch (Mode)
			{
			case MetadataDialogMode.CreateType:
			case MetadataDialogMode.CreateNestedType:
				break;
			case MetadataDialogMode.EditType:
			{
				var type = FindTypeByToken(TargetToken);
				if (type is not null)
				{
					LoadInterfaces(type);
					LoadCustomAttributeRows(type.CustomAttributes, CustomAttributes);
					LoadDeclSecurityRows(type.DeclSecurities);
				}
				break;
			}
			case MetadataDialogMode.CreateMethod:
			{
				_callingConventionIndex = 0;
				_methodExplicitThis = false;
				_methodGenericFlag = false;
				_methodGenericParameterCountText = "";
				_sentinelParameterIndexText = "";
				ResetImplMapFields();
				OnPropertyChanged(nameof(MethodGenericFlag));
				OnPropertyChanged(nameof(MethodGenericParameterCountText));
				break;
			}
			case MetadataDialogMode.EditMethod:
			{
				var found = FindMethodByToken(TargetToken);
				if (found is { } fm)
				{
					var method = fm.Method;
					var sig = method.MethodSig;
					var baseConv = (sig?.CallingConvention ?? CallingConvention.Default) & CallingConvention.Mask;
					var ccIdx = Array.IndexOf(CallingConventionValues, baseConv);
					_callingConventionIndex = ccIdx >= 0 ? ccIdx : 0;
					_methodExplicitThis = sig?.ExplicitThis == true;
					_methodGenericFlag = sig is not null && ((sig.CallingConvention & CallingConvention.Generic) != 0 || sig.GenParamCount > 0);
					_methodGenericParameterCountText = sig is not null && sig.GenParamCount != (uint)method.GenericParameters.Count
						? sig.GenParamCount.ToString(CultureInfo.InvariantCulture)
						: "";
					_sentinelParameterIndexText = sig?.ParamsAfterSentinel is { } after && after.Count > 0
						? (sig.Params.Count).ToString(CultureInfo.InvariantCulture)
						: "";
					LoadImplMap(method.ImplMap);
					LoadMethodOverrides(method);
					LoadCustomAttributeRows(method.CustomAttributes, CustomAttributes);
					LoadDeclSecurityRows(method.DeclSecurities);
					OnPropertyChanged(nameof(CallingConventionIndex));
					OnPropertyChanged(nameof(MethodExplicitThis));
					OnPropertyChanged(nameof(MethodGenericFlag));
					OnPropertyChanged(nameof(MethodGenericParameterCountText));
					OnPropertyChanged(nameof(SentinelParameterIndexText));
					OnPropertyChanged(nameof(MethodHasThis));
				}
				break;
			}
			case MetadataDialogMode.CreateField:
			{
				_fieldPinvokeImpl = false;
				_fieldHasFieldMarshal = false;
				_fieldHasFieldRVA = false;
				_fieldInitialValueHex = "";
				_fieldRvaText = "";
				ResetImplMapFields();
				SetMarshalFromOptions(null);
				OnPropertyChanged(nameof(FieldPinvokeImpl));
				OnPropertyChanged(nameof(FieldHasFieldMarshal));
				OnPropertyChanged(nameof(FieldHasFieldRVA));
				OnPropertyChanged(nameof(FieldInitialValueHex));
				OnPropertyChanged(nameof(FieldRvaText));
				break;
			}
			case MetadataDialogMode.EditField:
			{
				var found = FindFieldByToken(TargetToken);
				if (found is { } ff)
				{
					var field = ff.Field;
					_fieldPinvokeImpl = field.IsPinvokeImpl;
					_fieldHasFieldMarshal = field.HasFieldMarshal;
					_fieldHasFieldRVA = field.HasFieldRVA;
					_fieldInitialValueHex = MetadataOptionParsing.FormatHex(field.InitialValue);
					_fieldRvaText = field.HasFieldRVA ? ((uint)field.RVA).ToString(CultureInfo.InvariantCulture) : "";
					LoadImplMap(field.ImplMap);
					SetMarshalFromDnlib(field.MarshalType);
					LoadCustomAttributeRows(field.CustomAttributes, CustomAttributes);
					OnPropertyChanged(nameof(FieldPinvokeImpl));
					OnPropertyChanged(nameof(FieldHasFieldMarshal));
					OnPropertyChanged(nameof(FieldHasFieldRVA));
					OnPropertyChanged(nameof(FieldInitialValueHex));
					OnPropertyChanged(nameof(FieldRvaText));
				}
				break;
			}
			case MetadataDialogMode.CreateProperty:
				break;
			case MetadataDialogMode.EditProperty:
			{
				var found = FindPropertyByToken(TargetToken);
				if (found is { } fp)
				{
					var prop = fp.Property;
					var primaryGetter = prop.GetMethod is null ? (int?)null : (int)prop.GetMethod.MDToken.Raw;
					var primarySetter = prop.SetMethod is null ? (int?)null : (int)prop.SetMethod.MDToken.Raw;
					foreach (var m in prop.GetMethods)
					{
						var t = (int)m.MDToken.Raw;
						if (t == primaryGetter)
							continue;
						PropertyAdditionalGetters.Add(new MethodSelectionRowViewModel(MethodChoices) { SelectedMethod = FindChoice(t) ?? MethodChoices.FirstOrDefault() });
					}
					foreach (var m in prop.SetMethods)
					{
						var t = (int)m.MDToken.Raw;
						if (t == primarySetter)
							continue;
						PropertyAdditionalSetters.Add(new MethodSelectionRowViewModel(MethodChoices) { SelectedMethod = FindChoice(t) ?? MethodChoices.FirstOrDefault() });
					}
					foreach (var m in prop.OtherMethods)
						PropertyOtherMethods.Add(new MethodSelectionRowViewModel(MethodChoices) { SelectedMethod = FindChoice((int)m.MDToken.Raw) ?? MethodChoices.FirstOrDefault() });
					LoadCustomAttributeRows(prop.CustomAttributes, CustomAttributes);
				}
				break;
			}
			case MetadataDialogMode.CreateEvent:
				break;
			case MetadataDialogMode.EditEvent:
			{
				var found = FindEventByToken(TargetToken);
				if (found is { } fe)
				{
					var evt = fe.Event;
					foreach (var m in evt.OtherMethods)
						EventOtherMethods.Add(new MethodSelectionRowViewModel(MethodChoices) { SelectedMethod = FindChoice((int)m.MDToken.Raw) ?? MethodChoices.FirstOrDefault() });
					LoadCustomAttributeRows(evt.CustomAttributes, CustomAttributes);
				}
				break;
			}
			case MetadataDialogMode.EditAssembly:
			{
				var asm = ActiveModule.Assembly;
				if (asm is not null)
				{
					LoadCustomAttributeRows(asm.CustomAttributes, CustomAttributes);
					LoadDeclSecurityRows(asm.DeclSecurities);
				}
				break;
			}
			case MetadataDialogMode.EditModule:
				LoadCustomAttributeRows(ActiveModule.CustomAttributes, CustomAttributes);
				break;
			case MetadataDialogMode.CreateResource:
			case MetadataDialogMode.EditResource:
			{
				var resource = ResourceOriginalName is null
					? null
					: ActiveModule.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, ResourceOriginalName, StringComparison.Ordinal));
				if (resource is not null)
					LoadCustomAttributeRows(resource.CustomAttributes, CustomAttributes);
				break;
			}
			}
		}
		finally
		{
			_loadingParity = false;
		}
		SyncHasSecurityFromRows();
		OnPropertyChanged(nameof(HasSecurityRows));
	}

	public bool HasSecurityRows => DeclSecurities.Count > 0 || CustomAttributes.Any(c => (c.ConstructorType ?? "").Contains("SuppressUnmanagedCodeSecurity", StringComparison.Ordinal));

	private AssemblyWorkspace? _workspace;
	/// <summary>Loaded workspace used by pickers; assigning it refreshes method override choices.</summary>
	public AssemblyWorkspace? Workspace
	{
		get => _workspace;
		set
		{
			if (ReferenceEquals(_workspace, value))
				return;
			_workspace = value;
			OnPropertyChanged();
			if (!IsMethodSection)
				return;
			var savedOverrides = MethodOverrides
				.Select(r => (Row: r, Declaration: r.Declaration, Body: r.Body))
				.ToList();
			BuildMethodChoicesForParity();
			foreach (var saved in savedOverrides)
			{
				if (saved.Declaration is { } decl)
					saved.Row.Declaration = DeclarationChoices.FirstOrDefault(c => c.IsExternal == decl.IsExternal && c.Token == decl.Token &&
						string.Equals(c.Display, decl.Display, StringComparison.Ordinal)) ?? decl;
				if (saved.Body is { } body)
					saved.Row.Body = BodyChoices.FirstOrDefault(c => c.Token == body.Token) ?? saved.Row.Body;
			}
		}
	}

	private void BuildMethodChoicesForParity()
	{
		DeclarationChoices.Clear();
		BodyChoices.Clear();
		DeclarationChoices.Add(new MethodChoice(null, Localization.T("<None>")));
		BodyChoices.Add(new MethodChoice(null, Localization.T("(this method)")));
		var module = ActiveModule;
		var all = new List<MethodChoice>();
		foreach (var m in module.GetTypes().SelectMany(t => t.Methods).OrderBy(m => m.MDToken.Raw))
		{
			var token = (int)m.MDToken.Raw;
			var display = $"{m.Name} ({DisplayFormatter.FormatMethodSignature(m)}) [{m.DeclaringType?.FullName}] [0x{token:X8}]";
			var choice = new MethodChoice(token, display);
			all.Add(choice);
			DeclarationChoices.Add(choice);
			BodyChoices.Add(choice);
		}
		// Method override targets can live in any loaded workspace assembly; the selected
		// external method is imported as a MemberRef (MethodDeclaration can reference it).
		if (Workspace is not null)
		{
			foreach (var asm in Workspace.Assemblies.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
			{
				try
				{
					if (asm.Modules.Any(m => ReferenceEquals(m, module)))
						continue;
					var asmName = asm.Assembly?.Name?.String ?? asm.Module.Name?.String ?? asm.Name;
					foreach (var m in asm.Modules.SelectMany(mod => mod.GetTypes()).SelectMany(t => t.Methods).OrderBy(m => m.MDToken.Raw))
					{
						var token = (int)m.MDToken.Raw;
						var sig = m.MethodSig;
						if (sig is null)
							continue;
						var display = $"[{asmName}] {m.Name} ({DisplayFormatter.FormatMethodSignature(m)}) [{m.DeclaringType?.FullName}] [0x{token:X8}]";
						var choice = new MethodChoice(token, display)
						{
							Assembly = asm,
							IsExternal = true,
							ParentType = m.DeclaringType is null ? "System.Object" : TypeNameFormatter.FormatTypeDefOrRef(m.DeclaringType),
							ParentAssemblyName = asmName,
							MemberName = m.Name?.String ?? "",
							ReturnType = TypeNameFormatter.FormatEditable(sig.RetType),
							ParameterTypes = sig.Params.Select(TypeNameFormatter.FormatEditable).ToArray(),
							HasThis = (sig.CallingConvention & CallingConvention.HasThis) != 0,
							CallingConvention = sig.CallingConvention & CallingConvention.Mask,
							GenericParameterCount = sig.GenParamCount,
						};
						DeclarationChoices.Add(choice);
					}
				}
				catch
				{
					// Ignore unreadable workspace assemblies in the picker.
				}
			}
		}
	}

	private MethodChoice? FindChoice(int? token) => MethodChoices.FirstOrDefault(c => c.Token == token);

	private void LoadImplMap(ImplMap? im)
	{
		ResetImplMapFields();
		if (im is null)
			return;
		_implMapModuleName = im.Module?.Name?.String ?? "";
		_implMapName = im.Name?.String ?? "";
		_implMapNoMangle = im.Attributes.HasFlag(PInvokeAttributes.NoMangle);
		_implMapSupportsLastError = im.Attributes.HasFlag(PInvokeAttributes.SupportsLastError);
		_implMapCharSetIndex = Math.Max(0, Array.IndexOf(ImplMapCharSetValues, im.Attributes & PInvokeAttributes.CharSetMask));
		_implMapBestFitIndex = Math.Max(0, Array.IndexOf(ImplMapBestFitValues, im.Attributes & PInvokeAttributes.BestFitMask));
		_implMapThrowIndex = Math.Max(0, Array.IndexOf(ImplMapThrowValues, im.Attributes & PInvokeAttributes.ThrowOnUnmappableCharMask));
		_implMapCallConvIndex = Math.Max(0, Array.IndexOf(ImplMapCallConvValues, im.Attributes & PInvokeAttributes.CallConvMask));
		OnPropertyChanged(nameof(ImplMapModuleName));
		OnPropertyChanged(nameof(ImplMapName));
		OnPropertyChanged(nameof(ImplMapNoMangle));
		OnPropertyChanged(nameof(ImplMapSupportsLastError));
		OnPropertyChanged(nameof(ImplMapCharSetIndex));
		OnPropertyChanged(nameof(ImplMapBestFitIndex));
		OnPropertyChanged(nameof(ImplMapThrowIndex));
		OnPropertyChanged(nameof(ImplMapCallConvIndex));
	}

	private void ResetImplMapFields()
	{
		_implMapModuleName = "";
		_implMapName = "";
		_implMapNoMangle = false;
		_implMapSupportsLastError = false;
		_implMapCharSetIndex = 0;
		_implMapBestFitIndex = 0;
		_implMapThrowIndex = 0;
		_implMapCallConvIndex = 0;
	}

	private PInvokeAttributes BuildImplMapAttributes()
	{
		var attrs = ImplMapCharSetValues[Math.Clamp(ImplMapCharSetIndex, 0, ImplMapCharSetValues.Length - 1)] |
			ImplMapBestFitValues[Math.Clamp(ImplMapBestFitIndex, 0, ImplMapBestFitValues.Length - 1)] |
			ImplMapThrowValues[Math.Clamp(ImplMapThrowIndex, 0, ImplMapThrowValues.Length - 1)] |
			ImplMapCallConvValues[Math.Clamp(ImplMapCallConvIndex, 0, ImplMapCallConvValues.Length - 1)];
		if (ImplMapNoMangle)
			attrs |= PInvokeAttributes.NoMangle;
		if (ImplMapSupportsLastError)
			attrs |= PInvokeAttributes.SupportsLastError;
		return attrs;
	}

	private ImplMapOptions? BuildImplMapOptions() => new()
	{
		ModuleName = (ImplMapModuleName ?? "").Trim(),
		Name = (ImplMapName ?? "").Trim(),
		Attributes = BuildImplMapAttributes(),
	};

	private void LoadMethodOverrides(MethodDef method)
	{
		MethodOverrides.Clear();
		var sourceMethod = TargetToken;
		for (var i = 0; i < method.Overrides.Count; i++)
		{
			var ovr = method.Overrides[i];
			var declToken = ovr.MethodDeclaration is MethodDef dm ? (int?)dm.MDToken.Raw : null;
			var bodyToken = ovr.MethodBody is MethodDef bm && bm.MDToken.Raw != (uint)(sourceMethod ?? 0) ? (int?)bm.MDToken.Raw : null;
			var declChoice = declToken is not null ? DeclarationChoices.FirstOrDefault(c => c.Token == declToken) : null;
			var bodyChoice = bodyToken is not null ? BodyChoices.FirstOrDefault(c => c.Token == bodyToken) : BodyChoices.FirstOrDefault();
			var row = new MethodOverrideRowViewModel(DeclarationChoices, BodyChoices);
			var declText = ovr.MethodDeclaration?.FullName ?? "";
			var bodyText = ovr.MethodBody?.FullName ?? Localization.T("(this method)");
			row.LoadUnchangedValues(() =>
			{
				if (declChoice is null)
				{
					declChoice = new MethodChoice(null, declText);
					row.DeclarationChoices.Insert(0, declChoice);
				}
				row.Declaration = declChoice;
				row.Body = bodyChoice;
				row.DisplayText = $"{declText} <- {bodyText}";
			});
			row.ExistingIndex = i;
			MethodOverrides.Add(row);
		}
	}

	private void LoadInterfaces(TypeDef type)
	{
		for (var i = 0; i < type.Interfaces.Count; i++)
		{
			var iface = type.Interfaces[i];
			var row = new InterfaceRowViewModel();
			var name = iface.Interface is null ? "" : TypeNameFormatter.FormatTypeDefOrRef(iface.Interface);
			row.LoadUnchangedValues(() =>
			{
				row.TypeName = name;
				row.DisplayText = name;
				LoadCustomAttributeRows(iface.CustomAttributes, row.CustomAttributes);
			});
			row.ExistingIndex = i;
			Interfaces.Add(row);
		}
	}

	private void LoadDeclSecurityRows(IList<DeclSecurity> list)
	{
		for (var i = 0; i < list.Count; i++)
		{
			var ds = list[i];
			var row = new DeclSecurityRowViewModel();
			var actionIdx = Array.IndexOf(SecurityActionValues, ds.Action);
			var xml = ds.GetNet1xXmlString();
			row.LoadUnchangedValues(() =>
			{
				row.ActionIndex = actionIdx >= 0 ? actionIdx : 0;
				row.UseXml = xml is not null;
				row.Xml = xml ?? "";
				if (xml is null)
				{
					for (var j = 0; j < ds.SecurityAttributes.Count; j++)
					{
						var sa = ds.SecurityAttributes[j];
						var saRow = new SecurityAttributeRowViewModel();
						var saType = sa.TypeFullName ?? sa.AttributeType?.FullName ?? "";
						saRow.LoadUnchangedValues(() =>
						{
							saRow.Type = saType;
							foreach (var na in sa.NamedArguments)
							{
								saRow.NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel
								{
									IsField = na.IsField,
									Name = na.Name?.String ?? "",
									Type = TypeNameFormatter.FormatEditable(na.Type),
									Value = MetadataOptionParsing.FormatAttributeValue(na.Argument.Type, na.Argument.Value),
								});
							}
							saRow.UpdateDisplayText();
						});
						saRow.ExistingIndex = j;
						row.SecurityAttributes.Add(saRow);
					}
				}
				if (ds.CustomAttributes.Count > 0)
				{
					var temp = new ObservableCollection<CustomAttributeRowViewModel>();
					LoadCustomAttributeRows(ds.CustomAttributes, temp);
					row.PreservedCustomAttributes.AddRange(temp.Select(r => r.BuildOptions()));
					row.HasPreservedCustomAttributes = true;
				}
				row.UpdateDisplayText();
			});
			row.ExistingIndex = i;
			DeclSecurities.Add(row);
		}
	}

	private void LoadCustomAttributeRows(IList<CustomAttribute> list, ObservableCollection<CustomAttributeRowViewModel> target)
	{
		for (var i = 0; i < list.Count; i++)
		{
			var ca = list[i];
			var row = new CustomAttributeRowViewModel();
			WireCustomAttributeRow(row);
			row.LoadUnchangedValues(() =>
			{
				var ctorType = GetAttributeConstructorTypeName(ca);
				row.ConstructorType = ctorType;
				if (ca.Constructor?.MethodSig?.Params is { } ps)
				{
					foreach (var p in ps)
						row.ConstructorParameterTypes.Add(TypeNameFormatter.FormatEditable(p));
				}
				if (ca.RawData is not null || ca.IsRawBlob)
				{
					row.IsRawData = true;
					row.RawDataHex = MetadataOptionParsing.FormatHex(ca.RawData);
				}
				else
				{
					row.IsRawData = false;
					try
					{
						foreach (var arg in ca.ConstructorArguments)
						{
							row.ConstructorArguments.Add(new CustomAttributeArgumentRowViewModel
							{
								Type = TypeNameFormatter.FormatEditable(arg.Type),
								Value = MetadataOptionParsing.FormatAttributeValue(arg.Type, arg.Value),
							});
						}
						foreach (var na in ca.NamedArguments)
						{
							row.NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel
							{
								IsField = na.IsField,
								Name = na.Name?.String ?? "",
								Type = TypeNameFormatter.FormatEditable(na.Type),
								Value = MetadataOptionParsing.FormatAttributeValue(na.Argument.Type, na.Argument.Value),
							});
						}
					}
					catch
					{
						// Unknown argument encoding: keep raw-safe display; unchanged rows preserve original data.
					}
				}
				row.UpdateDisplayText();
			});
			row.ExistingIndex = i;
			target.Add(row);
		}
	}

	private static string GetAttributeConstructorTypeName(CustomAttribute ca)
	{
		if (ca.Constructor is MemberRef mr && mr.Class is ITypeDefOrRef tdr)
			return TypeNameFormatter.FormatTypeDefOrRef(tdr);
		if (ca.Constructor is MethodDef md && md.DeclaringType is not null)
			return TypeNameFormatter.FormatTypeDefOrRef(md.DeclaringType);
		return ca.TypeFullName ?? ca.AttributeType?.FullName ?? "";
	}

	// ---------------------------------------------------------------------
	// Marshal helpers
	// ---------------------------------------------------------------------

	private void SetMarshalFromDnlib(MarshalType? marshal)
	{
		if (marshal is null)
		{
			SetMarshalFromOptions(null);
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
		SetMarshalFromOptions(opts);
	}

	private void SetMarshalFromOptions(MarshalTypeOptions? opts)
	{
		var nativeIdx = opts?.NativeType is { } nt ? IndexOf(MarshalNativeTypeItemsList, nt) : IndexOf(MarshalNativeTypeItemsList, nameof(NativeType.I4));
		_marshalNativeTypeIndex = nativeIdx >= 0 ? nativeIdx : 0;
		_marshalRawDataHex = MetadataOptionParsing.FormatHex(opts?.RawData);
		_marshalSizeText = opts?.Size?.ToString(CultureInfo.InvariantCulture) ?? "";
		var elemIdx = opts?.ElementType is { } et ? IndexOf(MarshalElementTypeItemsList, et) : IndexOf(MarshalElementTypeItemsList, nameof(NativeType.NotInitialized));
		_marshalElementTypeIndex = elemIdx >= 0 ? elemIdx : 0;
		_marshalParamNumberText = opts?.ParamNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
		_marshalNumElementsText = opts?.NumElements?.ToString(CultureInfo.InvariantCulture) ?? "";
		_marshalFlagsText = opts?.Flags?.ToString(CultureInfo.InvariantCulture) ?? "";
		var vtIdx = opts?.VariantType is { } vt ? IndexOf(MarshalVariantTypeItemsList, vt) : IndexOf(MarshalVariantTypeItemsList, nameof(VariantType.NotInitialized));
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

	private static int IndexOf(IReadOnlyList<string> list, string value)
	{
		for (var i = 0; i < list.Count; i++)
			if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
				return i;
		return -1;
	}

	private MarshalTypeOptions? BuildMarshalTypeOptions()
	{
		if (!FieldHasFieldMarshal)
			return null;
		const string notInitialized = nameof(NativeType.NotInitialized);
		return new MarshalTypeOptions
		{
			NativeType = MarshalSelectedNativeType,
			RawData = MetadataOptionParsing.TryParseHex(MarshalRawDataHex, out var raw, out _) ? raw : null,
			Size = ParseOptionalUInt(MarshalSizeText, Localization.T("Marshal size")),
			ElementType = MarshalElementTypeIndex >= 0 && MarshalElementTypeIndex < MarshalElementTypeItemsList.Count
				? MarshalElementTypeItemsList[MarshalElementTypeIndex]
				: notInitialized,
			ParamNumber = ParseOptionalUInt(MarshalParamNumberText, Localization.T("Marshal parameter number")),
			NumElements = ParseOptionalUInt(MarshalNumElementsText, Localization.T("Marshal element count")),
			Flags = ParseOptionalUInt(MarshalFlagsText, Localization.T("Marshal flags")),
			VariantType = MarshalVariantTypeIndex >= 0 && MarshalVariantTypeIndex < MarshalVariantTypeItemsList.Count
				? MarshalVariantTypeItemsList[MarshalVariantTypeIndex]
				: nameof(VariantType.NotInitialized),
			UserDefinedSubType = string.IsNullOrWhiteSpace(MarshalUserDefinedSubTypeText) ? null : MarshalUserDefinedSubTypeText.Trim(),
			Guid = string.IsNullOrWhiteSpace(MarshalGuidText) ? null : MarshalGuidText.Trim(),
			NativeTypeName = string.IsNullOrWhiteSpace(MarshalNativeTypeNameText) ? null : MarshalNativeTypeNameText.Trim(),
			CustomMarshalerType = string.IsNullOrWhiteSpace(MarshalCustomMarshalerTypeText) ? null : MarshalCustomMarshalerTypeText.Trim(),
			Cookie = string.IsNullOrWhiteSpace(MarshalCookieText) ? null : MarshalCookieText.Trim(),
			IidParamIndex = ParseOptionalUInt(MarshalIidParamIndexText, Localization.T("Marshal IID parameter index")),
		};
	}

	// ---------------------------------------------------------------------
	// Build option helpers
	// ---------------------------------------------------------------------

	private List<InterfaceImplOptions> BuildInterfaceOptions()
	{
		var list = new List<InterfaceImplOptions>();
		if (Interfaces.Count > 0)
		{
			foreach (var row in Interfaces)
				list.Add(row.BuildOptions());
		}
		else if (!string.IsNullOrWhiteSpace(InterfacesText))
		{
			foreach (var line in SplitLines(InterfacesText))
				list.Add(new InterfaceImplOptions { TypeName = line, CustomAttributes = new List<CustomAttributeOptions>() });
		}
		return list;
	}

	private List<CustomAttributeOptions> BuildCustomAttributeOptions(ObservableCollection<CustomAttributeRowViewModel> rows)
	{
		var list = new List<CustomAttributeOptions>();
		foreach (var row in rows)
			list.Add(row.BuildOptions());
		return list;
	}

	private List<DeclSecurityOptions> BuildDeclSecurityOptions(ObservableCollection<DeclSecurityRowViewModel> rows)
	{
		var list = new List<DeclSecurityOptions>();
		foreach (var row in rows)
			list.Add(row.BuildOptions());
		return list;
	}

	private List<MethodOverrideOptions> BuildMethodOverrideOptions()
	{
		var list = new List<MethodOverrideOptions>();
		foreach (var row in MethodOverrides)
			list.Add(row.BuildOptions());
		return list;
	}

	private List<int> BuildAdditionalMethodTokens(ObservableCollection<MethodSelectionRowViewModel> rows)
	{
		var list = new List<int>();
		foreach (var row in rows)
		{
			if (row.Token is { } token && !list.Contains(token))
				list.Add(token);
		}
		return list;
	}

	// ---------------------------------------------------------------------
	// Module / Resource option builders
	// ---------------------------------------------------------------------

	public ModuleMetadataOptions BuildModuleOptions()
	{
		if (string.IsNullOrWhiteSpace(ModuleName))
			throw new MetadataValidationException(Localization.T("Module name cannot be empty."));
		if (ModuleKindValues.Length == 0 || ModuleMachineValues.Length == 0)
			throw new MetadataValidationException(Localization.T("Missing module kind/machine lists."));
		var module = ActiveModule;
		var mvid = ParseNullableGuid(ModuleMvidText, "Mvid");
		var encId = ParseNullableGuid(ModuleEncIdText, "EncId");
		var encBaseId = ParseNullableGuid(ModuleEncBaseIdText, "EncBaseId");
		var cor20 = ParseOptionalHexOrUInt(ModuleCor20RuntimeVersionText, Localization.T("Cor20 runtime version"), uint.MaxValue);
		var tables = ParseOptionalHexOrUShort(ModuleTablesHeaderVersionText, Localization.T("Tables header version"));
		var nativeRva = ParseOptionalUInt(ModuleNativeEntryPointRvaText, Localization.T("Native entry point RVA"));
		int? managedToken = null;
		if (ModuleEntryPointKindIndex == 1)
		{
			if (ModuleMethodChoices.Count == 0 || ModuleManagedEntryPointIndex < 0 || ModuleManagedEntryPointIndex >= ModuleMethodChoices.Count)
				throw new MetadataValidationException(Localization.T("Select a managed entry point method."));
			managedToken = ModuleMethodChoices[ModuleManagedEntryPointIndex].Token;
			if (managedToken is null)
				throw new MetadataValidationException(Localization.T("Select a managed entry point method."));
		}
		if (ModuleEntryPointKindIndex == 2 && (nativeRva is null || nativeRva == 0))
			throw new MetadataValidationException(Localization.T("Native entry point RVA must be non-zero."));
		return new ModuleMetadataOptions
		{
			Name = ModuleName.Trim(),
			Kind = ModuleKindValues[Math.Clamp(ModuleKindIndex, 0, ModuleKindValues.Length - 1)],
			Mvid = mvid,
			EncId = encId,
			EncBaseId = encBaseId,
			RuntimeVersion = ModuleRuntimeVersionText?.Trim() ?? "",
			TablesHeaderVersion = tables,
			Cor20HeaderRuntimeVersion = cor20,
			Cor20HeaderFlags = ModuleCor20HeaderFlags,
			Machine = ModuleMachineValues[Math.Clamp(ModuleMachineIndex, 0, ModuleMachineValues.Length - 1)],
			Characteristics = ModuleCharacteristics,
			DllCharacteristics = ModuleDllCharacteristics,
			EntryPointKind = ModuleEntryPointKindIndex switch
			{
				1 => MetadataEntryPointKind.Managed,
				2 => MetadataEntryPointKind.Native,
				_ => MetadataEntryPointKind.None,
			},
			ManagedEntryPointToken = managedToken,
			NativeEntryPointRva = nativeRva,
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
		};
	}

	public ResourceOptions BuildResourceOptions()
	{
		var name = (ResourceName ?? "").Trim();
		if (name.Length == 0)
			throw new MetadataValidationException(Localization.T("Resource name cannot be empty."));
		if (!MetadataOptionParsing.TryParseHex(ResourceDataHex, out var data, out var dataErr))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Resource data: {0}"), dataErr));
		var kind = ResourceKindIndex switch
		{
			1 => MetadataResourceKind.AssemblyLinked,
			2 => MetadataResourceKind.Linked,
			_ => MetadataResourceKind.Embedded,
		};
		byte[] hash = Array.Empty<byte>();
		if (kind == MetadataResourceKind.Linked && !MetadataOptionParsing.TryParseHex(ResourceFileHashHex, out hash, out var hashErr))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("File hash: {0}"), hashErr));
		if (kind == MetadataResourceKind.Linked && string.IsNullOrWhiteSpace(ResourceFileName))
			throw new MetadataValidationException(Localization.T("Linked resource file name cannot be empty."));
		var version = ParseVersion4(ResourceAssemblyVersionText, Localization.T("Assembly version"), allowEmptyAsZero: true);
		byte[]? token = null;
		if (kind == MetadataResourceKind.AssemblyLinked)
		{
			if (string.IsNullOrWhiteSpace(ResourceAssemblyName))
				throw new MetadataValidationException(Localization.T("Assembly linked resource requires an assembly name."));
			if (!MetadataOptionParsing.TryParseHex(ResourceAssemblyTokenHex, out var tokenBytes, out var tokenErr))
				throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Assembly public key token: {0}"), tokenErr));
			token = tokenBytes;
		}
		return new ResourceOptions
		{
			Kind = kind,
			Name = name,
			Attributes = ResourceVisibilityIndex == 1 ? ManifestResourceAttributes.Private : ManifestResourceAttributes.Public,
			Data = data,
			AssemblyName = (ResourceAssemblyName ?? "").Trim(),
			AssemblyVersion = version,
			AssemblyCulture = (ResourceAssemblyCulture ?? "").Trim(),
			AssemblyPublicKeyToken = token is null ? null : MetadataOptionParsing.FormatHex(token),
			FileName = (ResourceFileName ?? "").Trim(),
			FileHash = hash,
			FileContainsNoMetadata = ResourceFileContainsNoMetadata,
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
		};
	}

	private Guid? ParseNullableGuid(string? text, string label)
	{
		var t = (text ?? "").Trim();
		if (t.Length == 0)
			return null;
		if (!Guid.TryParse(t, out var g))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be a valid GUID."), label));
		return g;
	}

	private uint? ParseOptionalHexOrUInt(string? text, string label, uint max)
	{
		var t = (text ?? "").Trim();
		if (t.Length == 0)
			return null;
		uint value;
		var ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
			? uint.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
			: uint.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
		if (!ok || value > max)
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 32-bit integer."), label));
		return value;
	}

	private ushort? ParseOptionalHexOrUShort(string? text, string label)
	{
		var t = (text ?? "").Trim();
		if (t.Length == 0)
			return null;
		ushort value;
		var ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
			? ushort.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
			: ushort.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
		if (!ok)
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 16-bit integer."), label));
		return value;
	}

	private Version ParseVersion4(string? text, string label, bool allowEmptyAsZero)
	{
		var t = (text ?? "").Trim();
		if (t.Length == 0 && allowEmptyAsZero)
			return new Version(0, 0, 0, 0);
		var parts = t.Split('.');
		if (parts.Length < 2 || parts.Length > 4)
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must have 2 to 4 numeric parts."), label));
		var nums = new int[parts.Length];
		for (var i = 0; i < parts.Length; i++)
		{
			if (!int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out nums[i]) ||
				nums[i] < 0 || nums[i] > ushort.MaxValue)
				throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} part '{1}' must be an integer between 0 and 65535."), label, parts[i]));
		}
		return nums.Length switch
		{
			2 => new Version(nums[0], nums[1]),
			3 => new Version(nums[0], nums[1], nums[2]),
			_ => new Version(nums[0], nums[1], nums[2], nums[3]),
		};
	}

	// ---------------------------------------------------------------------
	// Validation
	// ---------------------------------------------------------------------

	private string? ComputeValidationError()
	{
		if (IsDuplicateSection)
			return ValidateDuplicateMode();
		if (IsNamespaceSection)
			return ValidateNamespaceText(Name);
		if (IsTypeSection)
			return ValidateTypeSection();
		if (IsMethodSection)
			return ValidateMethodSection();
		if (IsFieldSection)
			return ValidateFieldSection();
		if (IsPropertySection)
			return ValidatePropertySection();
		if (IsEventSection)
			return ValidateEventSection();
		if (IsAssemblySection)
			return ValidateAssemblySection();
		if (IsModuleSection)
			return ValidateModuleSection();
		if (IsResourceSection)
			return ValidateResourceSection();
		return null;
	}

	private string? ValidateNamespaceText(string? ns)
	{
		ns = (ns ?? "").Trim();
		if (ns.Length == 0)
			return null;
		if (ns.StartsWith('.') || ns.EndsWith('.'))
			return Localization.T("Namespace cannot start or end with '.'.");
		foreach (var ch in ns)
		{
			if (char.IsControl(ch))
				return Localization.T("Namespace cannot contain control characters.");
			if (char.IsWhiteSpace(ch))
				return Localization.T("Namespace cannot contain whitespace.");
		}
		foreach (var seg in ns.Split('.'))
		{
			if (seg.Length == 0)
				return Localization.T("Namespace cannot contain empty segments.");
			if (!IsIdentifierStart(seg[0]))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Namespace segment '{0}' must start with a letter or underscore."), seg);
			for (var i = 1; i < seg.Length; i++)
				if (!IsIdentifierPart(seg[i]))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Namespace segment '{0}' contains an invalid character '{1}'."), seg, seg[i]);
			if (CSharpKeywords.Contains(seg))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Namespace segment '{0}' is a C# keyword."), seg);
		}
		return null;
	}

	private static bool IsIdentifierStart(char ch) => char.IsLetter(ch) || ch == '_';
	private static bool IsIdentifierPart(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

	private string? ValidateCSharpIdentifier(string? raw, string what)
	{
		var name = (raw ?? "").Trim();
		if (name.Length == 0)
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot be empty."), what);
		if (!IsIdentifierStart(name[0]))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name '{1}' is not a valid C# identifier."), what, name);
		for (var i = 1; i < name.Length; i++)
			if (!IsIdentifierPart(name[i]))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name '{1}' is not a valid C# identifier."), what, name);
		if (CSharpKeywords.Contains(name))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name '{1}' is a C# keyword."), what, name);
		return null;
	}

	private string? ValidateMemberNameText(string? raw, string what, bool allowDotPrefix = false)
	{
		var name = (raw ?? "").Trim();
		if (name.Length == 0)
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot be empty."), what);
		foreach (var ch in name)
		{
			if (char.IsControl(ch))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot contain control characters."), what);
			if (char.IsWhiteSpace(ch))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot contain whitespace."), what);
			if (ch is '/' or ':' or '<' or '>' or '(' or ')')
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name '{1}' contains invalid character '{2}'."), what, name, ch);
		}
		if (char.IsDigit(name[0]))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot start with a digit."), what);
		if (!allowDotPrefix && name[0] == '.')
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name cannot start with '.'."), what);
		if (!allowDotPrefix && CSharpKeywords.Contains(name))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} name '{1}' is a C# keyword."), what, name);
		return null;
	}

	private string? ValidateDuplicateMode()
	{
		var what = Mode switch
		{
			MetadataDialogMode.DuplicateType => Localization.T("Type"),
			MetadataDialogMode.DuplicateMethod => Localization.T("Method"),
			MetadataDialogMode.DuplicateField => Localization.T("Field"),
			MetadataDialogMode.DuplicateProperty => Localization.T("Property"),
			MetadataDialogMode.DuplicateEvent => Localization.T("Event"),
			_ => Localization.T("Member"),
		};
		var idError = ValidateCSharpIdentifier(Name, what);
		if (idError is not null)
			return idError;
		var name = Name.Trim();
		switch (Mode)
		{
		case MetadataDialogMode.DuplicateType:
		{
			var source = FindTypeByToken(TargetToken);
			if (source is null)
				return Localization.T("Source type was not found.");
			if (source.DeclaringType is not null)
			{
				if (source.DeclaringType.NestedTypes.Any(t => string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Nested type '{0}' already exists in '{1}'."), name, source.DeclaringType.FullName);
			}
			else
			{
				var ns = Namespace ?? source.Namespace?.String ?? "";
				var existing = ActiveModule.Types.FirstOrDefault(t => t.DeclaringType is null &&
					string.Equals(t.Namespace?.String ?? "", ns, StringComparison.Ordinal) &&
					string.Equals(t.Name?.String, name, StringComparison.Ordinal));
				if (existing is not null)
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type '{0}' already exists in this module."), (string.IsNullOrEmpty(ns) ? name : ns + "." + name));
			}
			break;
		}
		case MetadataDialogMode.DuplicateMethod:
		{
			var found = FindMethodByToken(TargetToken);
			if (found is null)
				return Localization.T("Source method was not found.");
			if (found.Value.Type.Methods.Any(m => string.Equals(m.Name?.String, name, StringComparison.Ordinal)))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("A method named '{0}' already exists in '{1}'."), name, found.Value.Type.FullName);
			break;
		}
		case MetadataDialogMode.DuplicateField:
		{
			var found = FindFieldByToken(TargetToken);
			if (found is null)
				return Localization.T("Source field was not found.");
			if (found.Value.Type.Fields.Any(f => string.Equals(f.Name?.String, name, StringComparison.Ordinal)))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("A field named '{0}' already exists in '{1}'."), name, found.Value.Type.FullName);
			break;
		}
		case MetadataDialogMode.DuplicateProperty:
		{
			var found = FindPropertyByToken(TargetToken);
			if (found is null)
				return Localization.T("Source property was not found.");
			if (found.Value.Type.Properties.Any(p => string.Equals(p.Name?.String, name, StringComparison.Ordinal)))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("A property named '{0}' already exists in '{1}'."), name, found.Value.Type.FullName);
			break;
		}
		case MetadataDialogMode.DuplicateEvent:
		{
			var found = FindEventByToken(TargetToken);
			if (found is null)
				return Localization.T("Source event was not found.");
			if (found.Value.Type.Events.Any(e => string.Equals(e.Name?.String, name, StringComparison.Ordinal)))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("An event named '{0}' already exists in '{1}'."), name, found.Value.Type.FullName);
			break;
		}
		}
		return null;
	}

	internal (TypeDef? OwnerType, MethodDef? OwnerMethod) GetSignatureOwnerContext()
	{
		var info = CreateValidationContext();
		return (info.OwnerType, info.OwnerMethod);
	}

	private (TypeNameParserContext Ctx, MethodDef? OwnerMethod, TypeDef? OwnerType) CreateValidationContext()
	{
		TypeDef? ownerType = OwnerTypeToken is { } ot ? FindTypeByToken(ot) : DeclaringTypeToken is { } dt ? FindTypeByToken(dt) : null;
		if (IsTypeSection)
		{
			if (Mode == MetadataDialogMode.EditType)
				ownerType = FindTypeByToken(TargetToken);
			else
			{
				var tempType = new TypeDefUser(Namespace ?? "", string.IsNullOrWhiteSpace(Name) ? "TempType" : Name.Trim());
				for (var i = 0; i < TypeGenericParameters.Count; i++)
				{
					var gp = TypeGenericParameters[i];
					tempType.GenericParameters.Add(new GenericParamUser((ushort)i, gp.Flags, string.IsNullOrWhiteSpace(gp.Name) ? "T" + i : gp.Name.Trim()));
				}
				ownerType = tempType;
			}
		}
		MethodDef? ownerMethod = null;
		if (IsMethodSection)
		{
			var temp = new MethodDefUser("TempMethod", MethodSig.CreateInstance(ActiveModule.CorLibTypes.Void));
			for (var i = 0; i < GenericParameters.Count; i++)
			{
				var gp = GenericParameters[i];
				temp.GenericParameters.Add(new GenericParamUser((ushort)i, gp.Flags, string.IsNullOrWhiteSpace(gp.Name) ? "T" + i : gp.Name.Trim()));
			}
			ownerMethod = temp;
		}
		return (new TypeNameParserContext(ActiveModule, ownerType, ownerMethod), ownerMethod, ownerType);
	}

	private string? ValidateTypeSection()
	{
		var name = (Name ?? "").Trim();
		if (name.Length == 0)
			return Localization.T("Type name cannot be empty.");
		foreach (var ch in name)
		{
			if (char.IsWhiteSpace(ch))
				return Localization.T("Type name cannot contain whitespace.");
			if (char.IsControl(ch))
				return Localization.T("Type name cannot contain control characters.");
			if (ch is '.' or '/' or '+' or ':' or '<' or '>' or '(' or ')')
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type name '{0}' contains invalid character '{1}'."), name, ch);
		}
		var tick = name.IndexOf('`');
		if (tick >= 0)
		{
			if (tick == 0)
				return Localization.T("Type name before the generic arity suffix cannot be empty.");
			var suffix = name[(tick + 1)..];
			if (suffix.Length == 0 || !suffix.All(char.IsDigit))
				return Localization.T("Type generic arity suffix must be digits.");
			name = name[..tick];
		}
		if (char.IsDigit(name[0]))
			return Localization.T("Type name cannot start with a digit.");
		if (CSharpKeywords.Contains(name))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type name '{0}' is a C# keyword."), name);
		if (!_isNestedType)
		{
			var nsErr = ValidateNamespaceText(Namespace);
			if (nsErr is not null)
				return nsErr;
		}
		if (PackingSizeText.Length > 0)
		{
			if (!ushort.TryParse(PackingSizeText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
				return Localization.T("Packing size must be an unsigned 16-bit integer.");
		}
		if (ClassSizeText.Length > 0)
		{
			if (!uint.TryParse(ClassSizeText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
				return Localization.T("Class size must be an unsigned 32-bit integer.");
		}
		var ctxInfo = CreateValidationContext();
		var ctx = ctxInfo.Ctx;
		if (!string.IsNullOrWhiteSpace(BaseTypeText))
		{
			try { ctx.ParseTypeDefOrRef(BaseTypeText.Trim()); }
			catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Base type: {0}"), ex.Message); }
		}
		foreach (var row in Interfaces)
		{
			if (string.IsNullOrWhiteSpace(row.TypeName))
				return Localization.T("Interface type name cannot be empty.");
			try { ctx.ParseTypeDefOrRef(row.TypeName.Trim()); }
			catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Interface '{0}': {1}"), row.TypeName, ex.Message); }
		}
		if (Interfaces.Count == 0 && !string.IsNullOrWhiteSpace(InterfacesText))
		{
			foreach (var line in SplitLines(InterfacesText))
			{
				try { ctx.ParseTypeDefOrRef(line); }
				catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Interface '{0}': {1}"), line, ex.Message); }
			}
		}
		var gpErr = ValidateGenericParams(TypeGenericParameters, ctx, ctxInfo.OwnerType, null);
		if (gpErr is not null)
			return gpErr;
		// duplicate/rename conflict
		if (Mode == MetadataDialogMode.EditType && FindTypeByToken(TargetToken) is { } existingType)
		{
			var fullName = _isNestedType ? name : (string.IsNullOrEmpty((Namespace ?? "").Trim()) ? name : (Namespace ?? "").Trim() + "." + name);
			if (!string.Equals(existingType.Namespace?.String ?? "", _isNestedType ? existingType.Namespace?.String ?? "" : (Namespace ?? "").Trim(), StringComparison.Ordinal) ||
				!string.Equals(existingType.Name?.String ?? "", name, StringComparison.Ordinal))
			{
				if (_isNestedType && existingType.DeclaringType is not null &&
					existingType.DeclaringType.NestedTypes.Any(t => !ReferenceEquals(t, existingType) && string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Nested type '{0}' already exists in '{1}'."), name, existingType.DeclaringType.FullName);
				if (!_isNestedType && ActiveModule.Types.Any(t => t.DeclaringType is null && !ReferenceEquals(t, existingType) &&
					string.Equals(t.Namespace?.String ?? "", (Namespace ?? "").Trim(), StringComparison.Ordinal) &&
					string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type '{0}' already exists in this module."), fullName);
			}
		}
		else
		{
			var ns = _isNestedType ? "" : (Namespace ?? "").Trim();
			var fullName = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
			if (_isNestedType)
			{
				var parent = FindTypeByToken(DeclaringTypeToken);
				if (parent is not null && parent.NestedTypes.Any(t => string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Nested type '{0}' already exists in '{1}'."), name, parent.FullName);
			}
			else if (ActiveModule.Types.Any(t => t.DeclaringType is null &&
				string.Equals(t.Namespace?.String ?? "", ns, StringComparison.Ordinal) &&
				string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type '{0}' already exists in this module."), fullName);
		}
		return ValidateCustomAndSecurityRows(ctxInfo.OwnerType, ctxInfo.OwnerMethod);
	}

	private string? ValidateGenericParams(IEnumerable<GenericParamRowViewModel> rows, TypeNameParserContext ctx, TypeDef? tempType, MethodDef? tempMethod)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var row in rows)
		{
			var name = (row.Name ?? "").Trim();
			var idErr = ValidateCSharpIdentifier(name, Localization.T("Generic parameter"));
			if (idErr is not null)
				return idErr;
			if (!seen.Add(name))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Duplicate generic parameter name '{0}'."), name);
			if (!string.IsNullOrWhiteSpace(row.KindText))
			{
				try { ctx.ParseTypeDefOrRef(row.KindText.Trim()); }
				catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Kind on '{0}': {1}"), name, ex.Message); }
			}
			foreach (var c in SplitTopLevelComma(row.ConstraintsText))
			{
				try { ctx.ParseTypeDefOrRef(c); }
				catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Constraint '{0}' on '{1}': {2}"), c, name, ex.Message); }
			}
			foreach (var ca in row.CustomAttributes)
			{
				if (ca.IsUnchanged)
					continue;
				var err = ValidateCustomAttributeRow(ca, tempType, tempMethod);
				if (err is not null)
					return err;
			}
		}
		return null;
	}

	private string? ValidateCustomAndSecurityRows(TypeDef? ownerType, MethodDef? ownerMethod)
	{
		foreach (var row in CustomAttributes)
		{
			if (!row.IsUnchanged)
			{
				var err = ValidateCustomAttributeRow(row, ownerType, ownerMethod);
				if (err is not null)
					return err;
			}
		}
		foreach (var sec in DeclSecurities)
		{
			if (!sec.IsUnchanged)
			{
				var err = ValidateDeclSecurityRow(sec, ownerType, ownerMethod);
				if (err is not null)
					return err;
			}
		}
		return null;
	}

	private string? ValidateCustomAttributeRow(CustomAttributeRowViewModel row, TypeDef? ownerType, MethodDef? ownerMethod)
	{
		if (string.IsNullOrWhiteSpace(row.ConstructorType))
			return Localization.T("Custom attribute constructor type cannot be empty.");
		if (row.IsRawData)
		{
			if (!MetadataOptionParsing.TryParseHex(row.RawDataHex, out _, out var hexErr))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Custom attribute raw data: {0}"), hexErr);
			if (string.IsNullOrWhiteSpace(row.RawDataHex))
				return Localization.T("Custom attribute raw data cannot be empty.");
		}
		var opts = row.BuildOptions();
		opts.IsUnchanged = false;
		opts.ExistingIndex = null;
		return MetadataEditor.ValidateCustomAttributeOptions(ActiveModule, ownerType, ownerMethod, opts);
	}

	private string? ValidateDeclSecurityRow(DeclSecurityRowViewModel row, TypeDef? ownerType, MethodDef? ownerMethod)
	{
		var opts = row.BuildOptions();
		opts.IsUnchanged = false;
		opts.ExistingIndex = null;
		return MetadataEditor.ValidateDeclSecurityOptions(ActiveModule, ownerType, ownerMethod, opts);
	}

	private string? ValidateMethodSection()
	{
		var nameErr = ValidateMemberNameText(Name, Localization.T("Method"), allowDotPrefix: true);
		if (nameErr is not null)
			return nameErr;
		if (MethodExplicitThis && MethodStatic)
			return Localization.T("ExplicitThis requires an instance method (uncheck Static).");
		if (MethodPinvokeImpl)
		{
			if (string.IsNullOrWhiteSpace(ImplMapName))
				return Localization.T("ImplMap function name is required when PInvokeImpl is set.");
			if (string.IsNullOrWhiteSpace(ImplMapModuleName))
				return Localization.T("ImplMap module name is required when PInvokeImpl is set.");
		}
		var ctxInfo = CreateValidationContext();
		var ctx = ctxInfo.Ctx;
		if (string.IsNullOrWhiteSpace(ReturnTypeText))
			return Localization.T("Return type is required.");
		try { ctx.ParseTypeSig(ReturnTypeText.Trim(), allowVoid: true); }
		catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Return type: {0}"), ex.Message); }
		foreach (var row in Parameters)
		{
			if (string.IsNullOrWhiteSpace(row.Type))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' type is required."), row.Name);
			TypeSig? sig;
			try { sig = ctx.ParseTypeSig(row.Type.Trim(), allowVoid: false); }
			catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' type: {1}"), row.Name, ex.Message); }
			if (!string.IsNullOrWhiteSpace(row.SequenceText) &&
				!ushort.TryParse(row.SequenceText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' sequence must be an unsigned 16-bit integer."), row.Name);
			if (row.HasFieldMarshal)
			{
				try
				{
					var marshalOptions = row.Marshal.BuildOptions();
					var mErr = MetadataEditor.ValidateMarshalTypeOptions(ActiveModule, ctxInfo.OwnerType, ctxInfo.OwnerMethod, marshalOptions);
					if (mErr is not null)
						return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' marshal type: {1}"), row.Name, mErr);
				}
				catch (MetadataValidationException ex)
				{
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' marshal type: {1}"), row.Name, ex.Message);
				}
			}
			foreach (var ca in row.CustomAttributes)
			{
				if (ca.IsUnchanged)
					continue;
				var caErr = ValidateCustomAttributeRow(ca, ctxInfo.OwnerType, ctxInfo.OwnerMethod);
				if (caErr is not null)
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}': {1}"), row.Name, caErr);
			}
			if (row.HasDefault)
			{
				if (!ConstantValueParser.TryParse(row.DefaultValue, "Auto", sig, out _, out _, out var err))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' default value: {1}"), row.Name, err);
			}
		}
		var gpErr = ValidateGenericParams(GenericParameters, ctx, ctxInfo.OwnerType, ctxInfo.OwnerMethod);
		if (gpErr is not null)
			return gpErr;
		if (!string.IsNullOrWhiteSpace(MethodGenericParameterCountText))
		{
			if (!uint.TryParse(MethodGenericParameterCountText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var genCount) || genCount > 0xFFFF)
				return Localization.T("Method generic parameter count must be an unsigned integer.");
		}
		if (!string.IsNullOrWhiteSpace(SentinelParameterIndexText))
		{
			if (!int.TryParse(SentinelParameterIndexText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sentinel))
				return Localization.T("Sentinel parameter index must be an integer.");
			if (sentinel < 0 || sentinel >= Parameters.Count)
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Sentinel parameter index {0} is outside the parameter list."), sentinel);
		}
		foreach (var row in MethodOverrides)
		{
			if (row.IsUnchanged)
				continue;
			var decl = row.Declaration;
			if (decl is null)
				return Localization.T("Method override declaration method is required.");
			if (decl.IsExternal)
			{
				if (string.IsNullOrWhiteSpace(decl.ParentType) || string.IsNullOrWhiteSpace(decl.MemberName) ||
					string.IsNullOrWhiteSpace(decl.ReturnType))
					return Localization.T("Method override external declaration is incomplete.");
				try
				{
					var parentText = decl.ParentType!.Trim();
					if (!string.IsNullOrWhiteSpace(decl.ParentAssemblyName) && !parentText.Contains(',', StringComparison.Ordinal))
						parentText += ", " + decl.ParentAssemblyName;
					ctx.ParseTypeDefOrRef(parentText);
					ctx.ParseTypeSig(decl.ReturnType!, allowVoid: true);
					foreach (var pt in decl.ParameterTypes)
						ctx.ParseTypeSig(pt, allowVoid: false);
				}
				catch (TypeNameParseException ex)
				{
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Method override declaration: {0}"), ex.Message);
				}
			}
			else if (decl.Token is null)
				return Localization.T("Method override declaration method is required.");
		}
		return ValidateCustomAndSecurityRows(ctxInfo.OwnerType, ctxInfo.OwnerMethod);
	}

	private string? ValidateFieldSection()
	{
		var nameErr = ValidateMemberNameText(Name, Localization.T("Field"));
		if (nameErr is not null)
			return nameErr;
		var ctxInfo = CreateValidationContext();
		var ctx = ctxInfo.Ctx;
		if (string.IsNullOrWhiteSpace(FieldTypeText))
			return Localization.T("Field type is required.");
		TypeSig? fieldSig;
		try { fieldSig = ctx.ParseTypeSig(FieldTypeText.Trim(), allowVoid: false); }
		catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Field type: {0}"), ex.Message); }
		if (FieldOffsetText.Length > 0 && !uint.TryParse(FieldOffsetText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
			return Localization.T("Field offset must be an unsigned 32-bit integer.");
		if (FieldHasConstant)
		{
			var kind = ConstantKindItems[Math.Clamp(ConstantKindIndex, 0, ConstantKindItems.Count - 1)];
			if (!ConstantValueParser.TryParse(ConstantText, kind, fieldSig, out _, out _, out var err))
				return err ?? Localization.T("Invalid constant value.");
		}
		if (FieldPinvokeImpl)
		{
			if (string.IsNullOrWhiteSpace(ImplMapName))
				return Localization.T("ImplMap function name is required when PinvokeImpl is set.");
			if (string.IsNullOrWhiteSpace(ImplMapModuleName))
				return Localization.T("ImplMap module name is required when PinvokeImpl is set.");
		}
		if (FieldHasFieldMarshal)
		{
			if (!MetadataOptionParsing.TryParseHex(MarshalRawDataHex, out _, out var rawErr))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Marshal raw data: {0}"), rawErr);
			foreach (var (text, label) in new[]
			{
				(MarshalSizeText, Localization.T("Marshal size")), (MarshalParamNumberText, Localization.T("Marshal parameter number")),
				(MarshalNumElementsText, Localization.T("Marshal element count")), (MarshalFlagsText, Localization.T("Marshal flags")),
				(MarshalIidParamIndexText, Localization.T("Marshal IID parameter index")),
			})
			{
				if (text.Length > 0 && !uint.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 32-bit integer."), label);
			}
			var marshalErr = MetadataEditor.ValidateMarshalTypeOptions(ActiveModule, ctxInfo.OwnerType, null, BuildMarshalTypeOptions());
			if (marshalErr is not null)
				return marshalErr;
		}
		if (FieldHasFieldRVA)
		{
			if (!MetadataOptionParsing.TryParseHex(FieldInitialValueHex, out _, out var hexErr))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Initial value: {0}"), hexErr);
			if (FieldRvaText.Length > 0 && !uint.TryParse(FieldRvaText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
				return Localization.T("Field RVA must be an unsigned 32-bit integer.");
		}
		return ValidateCustomAndSecurityRows(ctxInfo.OwnerType, null);
	}

	private string? ValidatePropertySection()
	{
		var nameErr = ValidateMemberNameText(Name, Localization.T("Property"));
		if (nameErr is not null)
			return nameErr;
		var ctxInfo = CreateValidationContext();
		var ctx = ctxInfo.Ctx;
		if (string.IsNullOrWhiteSpace(PropertyTypeText))
			return Localization.T("Property type is required.");
		TypeSig? retSig;
		try { retSig = ctx.ParseTypeSig(PropertyTypeText.Trim(), allowVoid: false); }
		catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Property type: {0}"), ex.Message); }
		foreach (var part in SplitTopLevelComma(PropertyIndexParamsText))
		{
			try { ctx.ParseTypeSig(part, allowVoid: false); }
			catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Index parameter type '{0}': {1}"), part, ex.Message); }
		}
		if (PropertyHasDefault)
		{
			var kind = ConstantKindItems[Math.Clamp(PropertyConstantKindIndex, 0, ConstantKindItems.Count - 1)];
			if (!ConstantValueParser.TryParse(PropertyConstantText, kind, retSig, out _, out _, out var err))
				return err ?? Localization.T("Invalid property default value.");
		}
		return ValidateCustomAndSecurityRows(ctxInfo.OwnerType, null);
	}

	private string? ValidateEventSection()
	{
		var nameErr = ValidateMemberNameText(Name, Localization.T("Event"));
		if (nameErr is not null)
			return nameErr;
		var ctxInfo = CreateValidationContext();
		if (string.IsNullOrWhiteSpace(EventTypeText))
			return Localization.T("Event type is required.");
		try { ctxInfo.Ctx.ParseTypeDefOrRef(EventTypeText.Trim()); }
		catch (TypeNameParseException ex) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Event type: {0}"), ex.Message); }
		return ValidateCustomAndSecurityRows(ctxInfo.OwnerType, null);
	}

	private string? ValidateAssemblySection()
	{
		var name = (Name ?? "").Trim();
		if (name.Length == 0)
			return Localization.T("Assembly name cannot be empty.");
		if (name.IndexOfAny(new[] { '/', '\\', ',', '=', ' ' }) >= 0)
			return Localization.T("Assembly name contains invalid characters.");
		foreach (var (text, label) in new[]
		{
			(VersionMajorText, Localization.T("Version major")), (VersionMinorText, Localization.T("Version minor")),
			(VersionBuildText, Localization.T("Version build")), (VersionRevisionText, Localization.T("Version revision")),
		})
		{
			if (text.Trim().Length == 0)
				continue;
			if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < 0 || v > ushort.MaxValue)
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an integer between 0 and 65535."), label);
		}
		if (!MetadataOptionParsing.TryParseHex(PublicKeyText, out _, out var hexErr))
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Public key: {0}"), hexErr);
		return ValidateCustomAndSecurityRows(null, null);
	}

	private string? ValidateModuleSection()
	{
		var name = (ModuleName ?? "").Trim();
		if (name.Length == 0)
			return Localization.T("Module name cannot be empty.");
		if (name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
			return Localization.T("Module name contains invalid characters.");
		foreach (var (text, label) in new[] { (ModuleMvidText, "Mvid"), (ModuleEncIdText, "EncId"), (ModuleEncBaseIdText, "EncBaseId") })
		{
			if (text.Trim().Length == 0)
				continue;
			if (!Guid.TryParse(text.Trim(), out _))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be a valid GUID."), label);
		}
		foreach (var (text, label) in new[] { (ModuleCor20RuntimeVersionText, Localization.T("Cor20 runtime version")), (ModuleNativeEntryPointRvaText, Localization.T("Native entry point RVA")) })
		{
			if (text.Trim().Length == 0)
				continue;
			try { ParseOptionalHexOrUInt(text, label, uint.MaxValue); }
			catch (MetadataValidationException ex) { return ex.Message; }
		}
		if (ModuleTablesHeaderVersionText.Trim().Length > 0)
		{
			try { ParseOptionalHexOrUShort(ModuleTablesHeaderVersionText, Localization.T("Tables header version")); }
			catch (MetadataValidationException ex) { return ex.Message; }
		}
		if (ModuleEntryPointKindIndex == 1)
		{
			if (ModuleMethodChoices.Count == 0)
				return Localization.T("No managed methods are available for the entry point.");
			if (ModuleManagedEntryPointIndex < 0 || ModuleManagedEntryPointIndex >= ModuleMethodChoices.Count ||
				ModuleMethodChoices[ModuleManagedEntryPointIndex].Token is null)
				return Localization.T("Select a managed entry point method.");
		}
		else if (ModuleEntryPointKindIndex == 2)
		{
			if (ModuleNativeEntryPointRvaText.Trim().Length == 0)
				return Localization.T("Native entry point RVA is required.");
			try
			{
				var rva = ParseOptionalHexOrUInt(ModuleNativeEntryPointRvaText, Localization.T("Native entry point RVA"), uint.MaxValue);
				if (rva is null or 0)
					return Localization.T("Native entry point RVA must be non-zero.");
			}
			catch (MetadataValidationException ex) { return ex.Message; }
		}
		return ValidateCustomAndSecurityRows(null, null);
	}

	private string? ValidateResourceSection()
	{
		var name = (ResourceName ?? "").Trim();
		if (name.Length == 0)
			return Localization.T("Resource name cannot be empty.");
		var otherExists = ActiveModule.Resources.Any(r =>
			!string.Equals(r.Name?.String, ResourceOriginalName, StringComparison.Ordinal) &&
			string.Equals(r.Name?.String, name, StringComparison.Ordinal));
		if (otherExists)
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("A resource named '{0}' already exists in this module."), name);
		if (IsResourceEmbedded)
		{
			if (!MetadataOptionParsing.TryParseHex(ResourceDataHex, out _, out var err))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Resource data: {0}"), err);
		}
		else if (IsResourceAssemblyLinked)
		{
			if (string.IsNullOrWhiteSpace(ResourceAssemblyName))
				return Localization.T("Assembly linked resource requires an assembly name.");
			if (!MetadataOptionParsing.TryParseHex(ResourceAssemblyTokenHex, out _, out var err))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Assembly public key token: {0}"), err);
			try { ParseVersion4(ResourceAssemblyVersionText, Localization.T("Assembly version"), allowEmptyAsZero: true); }
			catch (MetadataValidationException ex) { return ex.Message; }
		}
		else
		{
			if (string.IsNullOrWhiteSpace(ResourceFileName))
				return Localization.T("Linked resource file name cannot be empty.");
			if (!MetadataOptionParsing.TryParseHex(ResourceFileHashHex, out _, out var err))
				return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("File hash: {0}"), err);
		}
		return ValidateCustomAndSecurityRows(null, null);
	}

	private int ParseOptionalInt(string? text, string label)
	{
		if (string.IsNullOrWhiteSpace(text))
			return 0;
		if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an integer."), label));
		return v;
	}
}
