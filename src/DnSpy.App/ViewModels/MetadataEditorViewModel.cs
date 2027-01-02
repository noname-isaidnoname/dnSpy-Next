using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

public enum MetadataDialogMode
{
	CreateType,
	CreateNestedType,
	EditType,
	DuplicateType,
	CreateMethod,
	EditMethod,
	DuplicateMethod,
	CreateField,
	EditField,
	DuplicateField,
	CreateProperty,
	EditProperty,
	DuplicateProperty,
	CreateEvent,
	EditEvent,
	DuplicateEvent,
	EditAssembly,
	EditModule,
	CreateResource,
	EditResource,
	EditNamespace,
}

public sealed class MetadataValidationException : Exception
{
	public MetadataValidationException(string message) : base(message) { }
}

public sealed class MethodChoice
{
	public int? Token { get; }
	public string Display { get; }
	public LoadedAssembly? Assembly { get; init; }
	public string? ParentType { get; init; }
	public string? ParentAssemblyName { get; init; }
	public string? MemberName { get; init; }
	public string? ReturnType { get; init; }
	public IReadOnlyList<string> ParameterTypes { get; init; } = Array.Empty<string>();
	public bool HasThis { get; init; } = true;
	public CallingConvention CallingConvention { get; init; } = CallingConvention.Default;
	public uint GenericParameterCount { get; init; }
	public bool IsExternal { get; init; }
	public bool IsLocalToken => !IsExternal && Token is > 0;
	public MethodChoice(int? token, string display) { Token = token; Display = display; }
	public override string ToString() => Display;
}

public sealed class ParameterRowViewModel : ObservableObject
{
	private string _name = "";
	private string _type = "System.Int32";
	private bool _isIn;
	private bool _isOut;
	private bool _isOptional;
	private bool _hasDefault;
	private string _defaultValue = "";
	private string _sequenceText = "";
	private bool _isRetval;
	private bool _isLcid;
	private bool _hasFieldMarshal;
	private ParamAttributes _extraAttributes;
	/// <summary>Full marshal descriptor editor shared with the field marshal tab.</summary>
	public MarshalTypeEditorViewModel Marshal { get; } = new();
	/// <summary>Original marshal native type text loaded from metadata (used to preserve complex descriptors).</summary>
	public string? OriginalMarshalText { get; set; }
	/// <summary>Original marshal descriptor options captured when the dialog loaded the parameter.</summary>
	internal MarshalTypeOptions? OriginalMarshalOptions { get; set; }

	public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }
	public string Type { get => _type; set => SetProperty(ref _type, value ?? ""); }
	public bool IsIn { get => _isIn; set => SetProperty(ref _isIn, value); }
	public bool IsOut { get => _isOut; set => SetProperty(ref _isOut, value); }
	public bool IsOptional { get => _isOptional; set => SetProperty(ref _isOptional, value); }
	public bool HasDefault { get => _hasDefault; set => SetProperty(ref _hasDefault, value); }
	public string DefaultValue { get => _defaultValue; set => SetProperty(ref _defaultValue, value ?? ""); }
	public string SequenceText { get => _sequenceText; set => SetProperty(ref _sequenceText, value ?? ""); }
	public bool IsRetval { get => _isRetval; set => SetProperty(ref _isRetval, value); }
	public bool IsLcid { get => _isLcid; set => SetProperty(ref _isLcid, value); }
	public bool HasFieldMarshal { get => _hasFieldMarshal; set => SetProperty(ref _hasFieldMarshal, value); }
	/// <summary>Compatibility shim for the old native-type-only marshal field.</summary>
	public string MarshalNativeTypeText
	{
		get => Marshal.MarshalSelectedNativeType;
		set
		{
			var text = (value ?? "").Trim();
			if (text.Length == 0)
				return;
			for (var i = 0; i < Marshal.MarshalNativeTypeItems.Count; i++)
			{
				if (string.Equals(Marshal.MarshalNativeTypeItems[i], text, StringComparison.OrdinalIgnoreCase))
				{
					Marshal.MarshalNativeTypeIndex = i;
					break;
				}
			}
		}
	}
	public IReadOnlyList<string> MarshalNativeTypeItems => Marshal.MarshalNativeTypeItems;
	public IReadOnlyList<string> MarshalVariantTypeItems => Marshal.MarshalVariantTypeItems;
	public IReadOnlyList<string> MarshalElementTypeItems => Marshal.MarshalElementTypeItems;
	public int MarshalNativeTypeIndex { get => Marshal.MarshalNativeTypeIndex; set => Marshal.MarshalNativeTypeIndex = value; }
	public string MarshalSelectedNativeType => Marshal.MarshalSelectedNativeType;
	public string MarshalRawDataHex { get => Marshal.MarshalRawDataHex; set => Marshal.MarshalRawDataHex = value; }
	public string MarshalSizeText { get => Marshal.MarshalSizeText; set => Marshal.MarshalSizeText = value; }
	public int MarshalElementTypeIndex { get => Marshal.MarshalElementTypeIndex; set => Marshal.MarshalElementTypeIndex = value; }
	public string MarshalParamNumberText { get => Marshal.MarshalParamNumberText; set => Marshal.MarshalParamNumberText = value; }
	public string MarshalNumElementsText { get => Marshal.MarshalNumElementsText; set => Marshal.MarshalNumElementsText = value; }
	public string MarshalFlagsText { get => Marshal.MarshalFlagsText; set => Marshal.MarshalFlagsText = value; }
	public int MarshalVariantTypeIndex { get => Marshal.MarshalVariantTypeIndex; set => Marshal.MarshalVariantTypeIndex = value; }
	public string MarshalUserDefinedSubTypeText { get => Marshal.MarshalUserDefinedSubTypeText; set => Marshal.MarshalUserDefinedSubTypeText = value; }
	public string MarshalGuidText { get => Marshal.MarshalGuidText; set => Marshal.MarshalGuidText = value; }
	public string MarshalNativeTypeNameText { get => Marshal.MarshalNativeTypeNameText; set => Marshal.MarshalNativeTypeNameText = value; }
	public string MarshalCustomMarshalerTypeText { get => Marshal.MarshalCustomMarshalerTypeText; set => Marshal.MarshalCustomMarshalerTypeText = value; }
	public string MarshalCookieText { get => Marshal.MarshalCookieText; set => Marshal.MarshalCookieText = value; }
	public string MarshalIidParamIndexText { get => Marshal.MarshalIidParamIndexText; set => Marshal.MarshalIidParamIndexText = value; }
	public bool MarshalIsRaw => Marshal.MarshalIsRaw;
	public bool MarshalIsFixedSysString => Marshal.MarshalIsFixedSysString;
	public bool MarshalIsSafeArray => Marshal.MarshalIsSafeArray;
	public bool MarshalIsFixedArray => Marshal.MarshalIsFixedArray;
	public bool MarshalIsArray => Marshal.MarshalIsArray;
	public bool MarshalIsCustom => Marshal.MarshalIsCustom;
	public bool MarshalIsInterface => Marshal.MarshalIsInterface;
	public bool MarshalIsSimple => Marshal.MarshalIsSimple;
	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; } = new();

	public ushort? Sequence
	{
		get => ushort.TryParse((SequenceText ?? "").Trim(), out var value) ? value : null;
		set => SequenceText = value?.ToString() ?? "";
	}

	public ParamAttributes Attributes
	{
		get
		{
			var a = _extraAttributes;
			if (IsIn) a |= ParamAttributes.In;
			if (IsOut) a |= ParamAttributes.Out;
			if (IsOptional) a |= ParamAttributes.Optional;
			if (HasDefault) a |= ParamAttributes.HasDefault;
			if (HasFieldMarshal) a |= ParamAttributes.HasFieldMarshal;
			if (IsRetval) a |= ParamAttributes.Retval;
			if (IsLcid) a |= ParamAttributes.Lcid;
			return a;
		}
		set
		{
			const ParamAttributes known = ParamAttributes.In | ParamAttributes.Out | ParamAttributes.Optional |
				ParamAttributes.HasDefault | ParamAttributes.HasFieldMarshal | ParamAttributes.Retval | ParamAttributes.Lcid;
			_extraAttributes = value & ~known;
			IsIn = (value & ParamAttributes.In) != 0;
			IsOut = (value & ParamAttributes.Out) != 0;
			IsOptional = (value & ParamAttributes.Optional) != 0;
			HasDefault = (value & ParamAttributes.HasDefault) != 0;
			HasFieldMarshal = (value & ParamAttributes.HasFieldMarshal) != 0;
			IsRetval = (value & ParamAttributes.Retval) != 0;
			IsLcid = (value & ParamAttributes.Lcid) != 0;
		}
	}
}

public sealed class GenericParamRowViewModel : ObservableObject
{
	private string _name = "T";
	private bool _covariant;
	private bool _contravariant;
	private bool _referenceTypeConstraint;
	private bool _notNullableValueTypeConstraint;
	private bool _defaultConstructorConstraint;
	private string _constraintsText = "";
	private string _kindText = "";

	public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

	public bool Covariant
	{
		get => _covariant;
		set
		{
			if (SetProperty(ref _covariant, value) && value && _contravariant)
			{
				_contravariant = false;
				OnPropertyChanged(nameof(Contravariant));
			}
		}
	}

	public bool Contravariant
	{
		get => _contravariant;
		set
		{
			if (SetProperty(ref _contravariant, value) && value && _covariant)
			{
				_covariant = false;
				OnPropertyChanged(nameof(Covariant));
			}
		}
	}

	public bool ReferenceTypeConstraint { get => _referenceTypeConstraint; set => SetProperty(ref _referenceTypeConstraint, value); }
	public bool NotNullableValueTypeConstraint { get => _notNullableValueTypeConstraint; set => SetProperty(ref _notNullableValueTypeConstraint, value); }
	public bool DefaultConstructorConstraint { get => _defaultConstructorConstraint; set => SetProperty(ref _defaultConstructorConstraint, value); }
	public string ConstraintsText { get => _constraintsText; set => SetProperty(ref _constraintsText, value ?? ""); }
	/// <summary>Optional GenericParam.Kind base type/constraint text.</summary>
	public string KindText { get => _kindText; set => SetProperty(ref _kindText, value ?? ""); }
	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; } = new();

	public GenericParamAttributes Flags
	{
		get
		{
			var flags = (GenericParamAttributes)0;
			if (Covariant) flags |= GenericParamAttributes.Covariant;
			if (Contravariant) flags |= GenericParamAttributes.Contravariant;
			if (ReferenceTypeConstraint) flags |= GenericParamAttributes.ReferenceTypeConstraint;
			if (NotNullableValueTypeConstraint) flags |= GenericParamAttributes.NotNullableValueTypeConstraint;
			if (DefaultConstructorConstraint) flags |= GenericParamAttributes.DefaultConstructorConstraint;
			return flags;
		}
		set
		{
			Covariant = (value & GenericParamAttributes.VarianceMask) == GenericParamAttributes.Covariant;
			Contravariant = (value & GenericParamAttributes.VarianceMask) == GenericParamAttributes.Contravariant;
			ReferenceTypeConstraint = (value & GenericParamAttributes.ReferenceTypeConstraint) != 0;
			NotNullableValueTypeConstraint = (value & GenericParamAttributes.NotNullableValueTypeConstraint) != 0;
			DefaultConstructorConstraint = (value & GenericParamAttributes.DefaultConstructorConstraint) != 0;
		}
	}
}

/// <summary>
/// View model for the unified metadata editor dialog (type / method / field / property / event /
/// assembly / duplicate). Public properties are accessible to tests and automation.
/// </summary>
public sealed partial class MetadataEditorViewModel : ObservableObject
{
	// Enum option lists matching dnlib flag values.
	private static readonly IReadOnlyList<string> TypeKindItemsList = new[]
	{
		"Class", "Static class", "Interface", "Struct", "Enum", "Delegate", "Unknown",
	};
	private static readonly IReadOnlyList<string> TypeLayoutItemsList = new[] { "Auto", "Sequential", "Explicit" };
	private static readonly TypeAttributes[] TypeLayoutValues =
	{
		TypeAttributes.AutoLayout, TypeAttributes.SequentialLayout, TypeAttributes.ExplicitLayout,
	};
	private static readonly IReadOnlyList<string> TypeSemanticsItemsList = new[] { "Class", "Interface" };
	private static readonly TypeAttributes[] TypeSemanticsValues = { TypeAttributes.Class, TypeAttributes.Interface };
	private static readonly IReadOnlyList<string> TypeStringFormatItemsList = new[] { "Ansi", "Unicode", "Auto", "CustomFormat" };
	private static readonly TypeAttributes[] TypeStringFormatValues =
	{
		TypeAttributes.AnsiClass, TypeAttributes.UnicodeClass, TypeAttributes.AutoClass, TypeAttributes.CustomFormatClass,
	};
	private static readonly IReadOnlyList<string> TypeCustomFormatItemsList = new[] { "0", "1", "2", "3" };

	private static readonly IReadOnlyList<string> TopLevelVisibilityItems = new[] { "NotPublic", "Public" };
	private static readonly TypeAttributes[] TopLevelVisibilityValues = { TypeAttributes.NotPublic, TypeAttributes.Public };
	private static readonly IReadOnlyList<string> NestedVisibilityItems = new[]
	{
		"NestedPublic (Public)", "NestedPrivate (Private)", "NestedFamily (Family)",
		"NestedAssembly (Assembly)", "NestedFamANDAssem (Family and Assembly)", "NestedFamORAssem (Family or Assembly)",
	};
	private static readonly TypeAttributes[] NestedVisibilityValues =
	{
		TypeAttributes.NestedPublic, TypeAttributes.NestedPrivate, TypeAttributes.NestedFamily,
		TypeAttributes.NestedAssembly, TypeAttributes.NestedFamANDAssem, TypeAttributes.NestedFamORAssem,
	};

	private static readonly IReadOnlyList<string> AccessItemsList = new[]
	{
		"PrivateScope", "Private", "FamANDAssem", "Assembly", "Family", "FamORAssem", "Public",
	};
	private static readonly IReadOnlyList<string> VtableLayoutItemsList = new[] { "ReuseSlot", "NewSlot" };
	private static readonly MethodAttributes[] VtableLayoutValues = { MethodAttributes.ReuseSlot, MethodAttributes.NewSlot };
	private static readonly IReadOnlyList<string> CodeTypeItemsList = new[] { "IL", "Native", "OPTIL", "Runtime" };
	private static readonly MethodImplAttributes[] CodeTypeValues =
	{
		MethodImplAttributes.IL, MethodImplAttributes.Native, MethodImplAttributes.OPTIL, MethodImplAttributes.Runtime,
	};
	private static readonly IReadOnlyList<string> ManagedTypeItemsList = new[] { "Unmanaged", "Managed" };
	private static readonly MethodImplAttributes[] ManagedTypeValues = { MethodImplAttributes.Unmanaged, MethodImplAttributes.Managed };

	private static readonly IReadOnlyList<string> ConstantKindItemsList = ConstantValueParser.Kinds;
	private static readonly IReadOnlyList<string> HashAlgorithmItemsList = new[] { "None", "MD5", "SHA1" };
	private static readonly AssemblyHashAlgorithm[] HashAlgorithmValues =
	{
		AssemblyHashAlgorithm.None, AssemblyHashAlgorithm.MD5, AssemblyHashAlgorithm.SHA1,
	};
	private static readonly IReadOnlyList<string> ProcessArchitectureItemsList = new[]
	{
		"None", "MSIL", "x86", "IA64", "AMD64", "ARM", "ARM64", "NoPlatform",
	};
	private static readonly AssemblyAttributes[] ProcessArchitectureValues =
	{
		AssemblyAttributes.PA_None, AssemblyAttributes.PA_MSIL, AssemblyAttributes.PA_x86, AssemblyAttributes.PA_IA64,
		AssemblyAttributes.PA_AMD64, AssemblyAttributes.PA_ARM, AssemblyAttributes.PA_ARM64, AssemblyAttributes.PA_NoPlatform,
	};
	private static readonly IReadOnlyList<string> ContentTypeItemsList = new[] { "Default", "WindowsRuntime" };
	private static readonly AssemblyAttributes[] ContentTypeValues =
	{
		AssemblyAttributes.ContentType_Default, AssemblyAttributes.ContentType_WindowsRuntime,
	};

	public LoadedAssembly Assembly { get; }
	/// <summary>Module targeted by this edit (null selects the manifest/primary module).</summary>
	public ModuleDef? TargetModule { get; set; }
	public ModuleDef ActiveModule
	{
		get
		{
			if (TargetModule is not null)
			{
				if (Assembly.GetModuleIndex(TargetModule) >= 0)
					return TargetModule;
				var byName = Assembly.FindModule(TargetModule.Name?.String);
				if (byName is not null)
					return byName;
			}
			return Assembly.Module;
		}
	}
	public MetadataDialogMode Mode { get; }
	public int? DeclaringTypeToken { get; private set; }
	public int? TargetToken { get; private set; }
	public int? OwnerTypeToken { get; private set; }

	public string Title { get; }
	public string Subtitle { get; }

	private string? _errorMessage;
	private string? _validationError;

	public string? ErrorMessage
	{
		get => _errorMessage ?? _validationError;
		private set
		{
			if (SetProperty(ref _errorMessage, value))
			{
				OnPropertyChanged(nameof(ValidationError));
				OnPropertyChanged(nameof(HasError));
				OnPropertyChanged(nameof(CanSave));
			}
		}
	}

	/// <summary>Live validation error for the current field values (null when valid).</summary>
	public string? ValidationError => ErrorMessage;
	public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
	public bool CanSave => !HasError;

	public void SetError(string? message) => ErrorMessage = message;

	private string _name = "";
	private string _namespace = "";
	private bool _isNestedType;

	private bool _suppressTypeKind;
	private int _typeKindIndex;
	private int _typeVisibilityIndex;
	private int _typeLayoutIndex;
	private int _typeSemanticsIndex;
	private int _typeStringFormatIndex;
	private int _typeCustomFormatIndex;
	private string _packingSizeText = "";
	private string _classSizeText = "";
	private string _baseTypeText = "System.Object";
	private string _interfacesText = "";
	private bool _typeAbstract;
	private bool _typeSealed;
	private bool _typeSpecialName;
	private bool _typeImport;
	private bool _typeSerializable;
	private bool _typeWindowsRuntime;
	private bool _typeBeforeFieldInit;
	private bool _typeForwarder;
	private bool _typeRTSpecialName;
	private bool _typeHasSecurity;

	private int _methodAccessIndex = 6;
	private int _vtableLayoutIndex;
	private int _codeTypeIndex;
	private int _managedTypeIndex = 1;
	private string _returnTypeText = "System.Void";
	private bool _methodStatic;
	private bool _methodFinal;
	private bool _methodVirtual;
	private bool _methodHideBySig = true;
	private bool _methodCheckAccessOnOverride;
	private bool _methodAbstract;
	private bool _methodSpecialName;
	private bool _methodPinvokeImpl;
	private bool _methodUnmanagedExport;
	private bool _methodRTSpecialName;
	private bool _methodHasSecurity;
	private bool _methodRequireSecObject;
	private bool _implForwardRef;
	private bool _implPreserveSig;
	private bool _implInternalCall;
	private bool _implSynchronized;
	private bool _implNoInlining;
	private bool _implAggressiveInlining;
	private bool _implNoOptimization;
	private bool _implAggressiveOptimization;
	private bool _implSecurityMitigations;
	private MethodAttributes _preservedMethodAttributeBits;
	private MethodImplAttributes _preservedImplAttributeBits;

	private int _fieldAccessIndex = 6;
	private string _fieldTypeText = "System.Int32";
	private bool _fieldStatic;
	private bool _fieldInitOnly;
	private bool _fieldLiteral;
	private bool _fieldNotSerialized;
	private bool _fieldSpecialName;
	private bool _fieldRTSpecialName;
	private bool _fieldHasConstant;
	private int _constantKindIndex;
	private string _constantText = "";
	private string _fieldOffsetText = "";
	private FieldAttributes _preservedFieldAttributeBits;

	private bool _propertySpecialName;
	private bool _propertyRTSpecialName;
	private bool _propertyHasDefault;
	private bool _propertyIsStatic;
	private string _propertyTypeText = "System.Int32";
	private string _propertyIndexParamsText = "";
	private int _propertyGetterIndex;
	private int _propertySetterIndex;
	private int _propertyConstantKindIndex;
	private string _propertyConstantText = "";
	private PropertyAttributes _preservedPropertyAttributeBits;
	private List<int> _propertyOtherMethodTokens = new();

	private bool _eventSpecialName;
	private bool _eventRTSpecialName;
	private string _eventTypeText = "System.EventHandler";
	private int _eventAddIndex;
	private int _eventRemoveIndex;
	private int _eventFireIndex;
	private EventAttributes _preservedEventAttributeBits;
	private List<int> _eventOtherMethodTokens = new();

	private string _cultureText = "";
	private string _versionMajorText = "0";
	private string _versionMinorText = "0";
	private string _versionBuildText = "0";
	private string _versionRevisionText = "0";
	private int _hashAlgorithmIndex = 2;
	private string _publicKeyText = "";
	private bool _assemblyPublicKeyFlag;
	private bool _assemblyPaSpecified;
	private bool _assemblyRetargetable;
	private bool _assemblyEnableJitTracking;
	private bool _assemblyDisableJitOptimizer;
	private int _processArchitectureIndex;
	private int _contentTypeIndex;

	private string _duplicateSourceName = "";
	private string _duplicateSourceNamespace = "";

	public ObservableCollection<ParameterRowViewModel> Parameters { get; } = new();
	public ObservableCollection<GenericParamRowViewModel> GenericParameters { get; } = new();
	public ObservableCollection<GenericParamRowViewModel> TypeGenericParameters { get; } = new();
	public ObservableCollection<MethodChoice> MethodChoices { get; } = new();

	public MetadataEditorViewModel(LoadedAssembly assembly, MetadataDialogMode mode)
	{
		Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		Mode = mode;
		Title = mode switch
		{
			MetadataDialogMode.CreateType => Localization.T("Create Type"),
			MetadataDialogMode.CreateNestedType => Localization.T("Create Nested Type"),
			MetadataDialogMode.EditType => Localization.T("Edit Type"),
			MetadataDialogMode.DuplicateType => Localization.T("Duplicate Type"),
			MetadataDialogMode.CreateMethod => Localization.T("Create Method"),
			MetadataDialogMode.EditMethod => Localization.T("Edit Method (Metadata)"),
			MetadataDialogMode.DuplicateMethod => Localization.T("Duplicate Method"),
			MetadataDialogMode.CreateField => Localization.T("Create Field"),
			MetadataDialogMode.EditField => Localization.T("Edit Field (Metadata)"),
			MetadataDialogMode.DuplicateField => Localization.T("Duplicate Field"),
			MetadataDialogMode.CreateProperty => Localization.T("Create Property"),
			MetadataDialogMode.EditProperty => Localization.T("Edit Property (Metadata)"),
			MetadataDialogMode.DuplicateProperty => Localization.T("Duplicate Property"),
			MetadataDialogMode.CreateEvent => Localization.T("Create Event"),
			MetadataDialogMode.EditEvent => Localization.T("Edit Event (Metadata)"),
			MetadataDialogMode.DuplicateEvent => Localization.T("Duplicate Event"),
			MetadataDialogMode.EditAssembly => Localization.T("Edit Assembly"),
			MetadataDialogMode.EditModule => Localization.T("Edit Module"),
			MetadataDialogMode.CreateResource => Localization.T("Create Resource"),
			MetadataDialogMode.EditResource => Localization.T("Edit Resource"),
			MetadataDialogMode.EditNamespace => Localization.T("Edit Namespace"),
			_ => Localization.T("Metadata Editor"),
		};
		Subtitle = assembly.DisplayName;
		InitializeParity();
	}


	// Instance option lists for runtime XAML bindings (static members are not bindable properties).
	private static IReadOnlyList<string> LocalizedItems(IReadOnlyList<string> items) => items.Select(Localization.T).ToArray();
	public IReadOnlyList<string> TypeKindItems => LocalizedItems(TypeKindItemsList);
	public IReadOnlyList<string> TypeLayoutItems => LocalizedItems(TypeLayoutItemsList);
	public IReadOnlyList<string> TypeSemanticsItems => LocalizedItems(TypeSemanticsItemsList);
	public IReadOnlyList<string> TypeStringFormatItems => TypeStringFormatItemsList;
	public IReadOnlyList<string> TypeCustomFormatItems => TypeCustomFormatItemsList;
	public IReadOnlyList<string> AccessItems => AccessItemsList;
	public IReadOnlyList<string> VtableLayoutItems => VtableLayoutItemsList;
	public IReadOnlyList<string> CodeTypeItems => CodeTypeItemsList;
	public IReadOnlyList<string> ManagedTypeItems => LocalizedItems(ManagedTypeItemsList);
	public IReadOnlyList<string> ConstantKindItems => ConstantKindItemsList;
	public IReadOnlyList<string> HashAlgorithmItems => HashAlgorithmItemsList;
	public IReadOnlyList<string> ProcessArchitectureItems => ProcessArchitectureItemsList;
	public IReadOnlyList<string> ContentTypeItems => ContentTypeItemsList;

	// ---------------------------------------------------------------------
	// Visibility / mode flags
	// ---------------------------------------------------------------------

	public bool IsTypeSection => Mode is MetadataDialogMode.CreateType or MetadataDialogMode.CreateNestedType or MetadataDialogMode.EditType;
	public bool IsMethodSection => Mode is MetadataDialogMode.CreateMethod or MetadataDialogMode.EditMethod;
	public bool IsFieldSection => Mode is MetadataDialogMode.CreateField or MetadataDialogMode.EditField;
	public bool IsPropertySection => Mode is MetadataDialogMode.CreateProperty or MetadataDialogMode.EditProperty;
	public bool IsEventSection => Mode is MetadataDialogMode.CreateEvent or MetadataDialogMode.EditEvent;
	public bool IsAssemblySection => Mode == MetadataDialogMode.EditAssembly;
	public bool IsModuleSection => Mode == MetadataDialogMode.EditModule;
	public bool IsResourceSection => Mode is MetadataDialogMode.CreateResource or MetadataDialogMode.EditResource;
	public bool IsNamespaceSection => Mode == MetadataDialogMode.EditNamespace;
	public bool IsDuplicateSection => Mode is MetadataDialogMode.DuplicateType or MetadataDialogMode.DuplicateMethod or
		MetadataDialogMode.DuplicateField or MetadataDialogMode.DuplicateProperty or MetadataDialogMode.DuplicateEvent;
	public bool IsDuplicateType => Mode == MetadataDialogMode.DuplicateType;
	public bool IsGenericParamsTabVisible => IsTypeSection || IsMethodSection;
	public bool IsParametersTabVisible => IsMethodSection;
	public bool IsNamespaceVisible => (IsTypeSection && !_isNestedType) || IsDuplicateType;

	// ---------------------------------------------------------------------
	// Common fields
	// ---------------------------------------------------------------------

	public string Name
	{
		get => _name;
		set
		{
			if (SetProperty(ref _name, value ?? ""))
			{
				OnPropertyChanged(nameof(AssemblyFullNamePreview));
				ErrorMessage = null;
			}
		}
	}

	public string Namespace
	{
		get => _namespace;
		set
		{
			if (SetProperty(ref _namespace, value ?? ""))
			{
				OnPropertyChanged(nameof(AssemblyFullNamePreview));
				ErrorMessage = null;
			}
		}
	}

	// ---------------------------------------------------------------------
	// Type properties
	// ---------------------------------------------------------------------

	public IReadOnlyList<string> TypeVisibilityItems => LocalizedItems(_isNestedType ? NestedVisibilityItems : TopLevelVisibilityItems);

	public int TypeKindIndex
	{
		get => _typeKindIndex;
		set
		{
			if (_typeKindIndex == value)
				return;
			_typeKindIndex = value;
			OnPropertyChanged();
			if (!_suppressTypeKind)
				ApplyTypeKind(value);
		}
	}

	public int TypeVisibilityIndex
	{
		get => _typeVisibilityIndex;
		set { if (SetProperty(ref _typeVisibilityIndex, Math.Clamp(value, 0, Math.Max(0, TypeVisibilityItems.Count - 1)))) ErrorMessage = null; }
	}
	public int TypeLayoutIndex { get => _typeLayoutIndex; set => SetProperty(ref _typeLayoutIndex, Math.Clamp(value, 0, TypeLayoutItems.Count - 1)); }
	public int TypeSemanticsIndex { get => _typeSemanticsIndex; set => SetProperty(ref _typeSemanticsIndex, Math.Clamp(value, 0, TypeSemanticsItems.Count - 1)); }
	public int TypeStringFormatIndex { get => _typeStringFormatIndex; set => SetProperty(ref _typeStringFormatIndex, Math.Clamp(value, 0, TypeStringFormatItems.Count - 1)); }
	public int TypeCustomFormatIndex { get => _typeCustomFormatIndex; set => SetProperty(ref _typeCustomFormatIndex, Math.Clamp(value, 0, TypeCustomFormatItems.Count - 1)); }
	public string PackingSizeText { get => _packingSizeText; set { if (SetProperty(ref _packingSizeText, value ?? "")) ErrorMessage = null; } }
	public string ClassSizeText { get => _classSizeText; set { if (SetProperty(ref _classSizeText, value ?? "")) ErrorMessage = null; } }
	public string BaseTypeText { get => _baseTypeText; set { if (SetProperty(ref _baseTypeText, value ?? "")) ErrorMessage = null; } }
	public string InterfacesText { get => _interfacesText; set => SetProperty(ref _interfacesText, value ?? ""); }
	public bool TypeAbstract { get => _typeAbstract; set => SetProperty(ref _typeAbstract, value); }
	public bool TypeSealed { get => _typeSealed; set => SetProperty(ref _typeSealed, value); }
	public bool TypeSpecialName { get => _typeSpecialName; set => SetProperty(ref _typeSpecialName, value); }
	public bool TypeImport { get => _typeImport; set => SetProperty(ref _typeImport, value); }
	public bool TypeSerializable { get => _typeSerializable; set => SetProperty(ref _typeSerializable, value); }
	public bool TypeWindowsRuntime { get => _typeWindowsRuntime; set => SetProperty(ref _typeWindowsRuntime, value); }
	public bool TypeBeforeFieldInit { get => _typeBeforeFieldInit; set => SetProperty(ref _typeBeforeFieldInit, value); }
	public bool TypeForwarder { get => _typeForwarder; set => SetProperty(ref _typeForwarder, value); }
	public bool TypeRTSpecialName { get => _typeRTSpecialName; set => SetProperty(ref _typeRTSpecialName, value); }
	public bool TypeHasSecurity { get => _typeHasSecurity; set => SetProperty(ref _typeHasSecurity, value); }

	private void ApplyTypeKind(int kind)
	{
		switch (kind)
		{
		case 0: // Class
			if (string.IsNullOrWhiteSpace(BaseTypeText) ||
				BaseTypeText.Contains("ValueType", StringComparison.Ordinal) ||
				BaseTypeText.Contains("Enum", StringComparison.Ordinal) ||
				BaseTypeText.Contains("MulticastDelegate", StringComparison.Ordinal))
				BaseTypeText = "System.Object";
			TypeSemanticsIndex = 0;
			break;
		case 1: // Static class
			BaseTypeText = "System.Object";
			TypeLayoutIndex = 0;
			TypeSemanticsIndex = 0;
			TypeAbstract = true;
			TypeSealed = true;
			break;
		case 2: // Interface
			BaseTypeText = "";
			TypeLayoutIndex = 0;
			TypeSemanticsIndex = 1;
			TypeAbstract = true;
			TypeSealed = false;
			break;
		case 3: // Struct
			BaseTypeText = "System.ValueType";
			TypeSemanticsIndex = 0;
			TypeAbstract = false;
			TypeSealed = true;
			break;
		case 4: // Enum
			BaseTypeText = "System.Enum";
			TypeLayoutIndex = 0;
			TypeSemanticsIndex = 0;
			TypeAbstract = false;
			TypeSealed = true;
			break;
		case 5: // Delegate
			BaseTypeText = "System.MulticastDelegate";
			TypeLayoutIndex = 0;
			TypeSemanticsIndex = 0;
			TypeAbstract = false;
			TypeSealed = true;
			break;
		}
	}

	// ---------------------------------------------------------------------
	// Method properties
	// ---------------------------------------------------------------------

	public int MethodAccessIndex { get => _methodAccessIndex; set => SetProperty(ref _methodAccessIndex, Math.Clamp(value, 0, AccessItems.Count - 1)); }
	public int VtableLayoutIndex { get => _vtableLayoutIndex; set => SetProperty(ref _vtableLayoutIndex, Math.Clamp(value, 0, VtableLayoutItems.Count - 1)); }
	public int CodeTypeIndex { get => _codeTypeIndex; set => SetProperty(ref _codeTypeIndex, Math.Clamp(value, 0, CodeTypeItems.Count - 1)); }
	public int ManagedTypeIndex { get => _managedTypeIndex; set => SetProperty(ref _managedTypeIndex, Math.Clamp(value, 0, ManagedTypeItems.Count - 1)); }
	public string ReturnTypeText { get => _returnTypeText; set { if (SetProperty(ref _returnTypeText, value ?? "")) ErrorMessage = null; } }
	public bool MethodStatic { get => _methodStatic; set => SetProperty(ref _methodStatic, value); }
	public bool MethodFinal { get => _methodFinal; set => SetProperty(ref _methodFinal, value); }
	public bool MethodVirtual { get => _methodVirtual; set => SetProperty(ref _methodVirtual, value); }
	public bool MethodHideBySig { get => _methodHideBySig; set => SetProperty(ref _methodHideBySig, value); }
	public bool MethodCheckAccessOnOverride { get => _methodCheckAccessOnOverride; set => SetProperty(ref _methodCheckAccessOnOverride, value); }
	public bool MethodAbstract { get => _methodAbstract; set => SetProperty(ref _methodAbstract, value); }
	public bool MethodSpecialName { get => _methodSpecialName; set => SetProperty(ref _methodSpecialName, value); }
	public bool MethodPinvokeImpl { get => _methodPinvokeImpl; set => SetProperty(ref _methodPinvokeImpl, value); }
	public bool MethodUnmanagedExport { get => _methodUnmanagedExport; set => SetProperty(ref _methodUnmanagedExport, value); }
	public bool MethodRTSpecialName { get => _methodRTSpecialName; set => SetProperty(ref _methodRTSpecialName, value); }
	public bool MethodHasSecurity { get => _methodHasSecurity; set => SetProperty(ref _methodHasSecurity, value); }
	public bool MethodRequireSecObject { get => _methodRequireSecObject; set => SetProperty(ref _methodRequireSecObject, value); }
	public bool ImplForwardRef { get => _implForwardRef; set => SetProperty(ref _implForwardRef, value); }
	public bool ImplPreserveSig { get => _implPreserveSig; set => SetProperty(ref _implPreserveSig, value); }
	public bool ImplInternalCall { get => _implInternalCall; set => SetProperty(ref _implInternalCall, value); }
	public bool ImplSynchronized { get => _implSynchronized; set => SetProperty(ref _implSynchronized, value); }
	public bool ImplNoInlining { get => _implNoInlining; set => SetProperty(ref _implNoInlining, value); }
	public bool ImplAggressiveInlining { get => _implAggressiveInlining; set => SetProperty(ref _implAggressiveInlining, value); }
	public bool ImplNoOptimization { get => _implNoOptimization; set => SetProperty(ref _implNoOptimization, value); }
	public bool ImplAggressiveOptimization { get => _implAggressiveOptimization; set => SetProperty(ref _implAggressiveOptimization, value); }
	public bool ImplSecurityMitigations { get => _implSecurityMitigations; set => SetProperty(ref _implSecurityMitigations, value); }

	// ---------------------------------------------------------------------
	// Field properties
	// ---------------------------------------------------------------------

	public int FieldAccessIndex { get => _fieldAccessIndex; set => SetProperty(ref _fieldAccessIndex, Math.Clamp(value, 0, AccessItems.Count - 1)); }
	public string FieldTypeText { get => _fieldTypeText; set { if (SetProperty(ref _fieldTypeText, value ?? "")) ErrorMessage = null; } }
	public bool FieldStatic { get => _fieldStatic; set => SetProperty(ref _fieldStatic, value); }
	public bool FieldInitOnly { get => _fieldInitOnly; set => SetProperty(ref _fieldInitOnly, value); }
	public bool FieldLiteral { get => _fieldLiteral; set => SetProperty(ref _fieldLiteral, value); }
	public bool FieldNotSerialized { get => _fieldNotSerialized; set => SetProperty(ref _fieldNotSerialized, value); }
	public bool FieldSpecialName { get => _fieldSpecialName; set => SetProperty(ref _fieldSpecialName, value); }
	public bool FieldRTSpecialName { get => _fieldRTSpecialName; set => SetProperty(ref _fieldRTSpecialName, value); }
	public bool FieldHasConstant { get => _fieldHasConstant; set => SetProperty(ref _fieldHasConstant, value); }
	public int ConstantKindIndex { get => _constantKindIndex; set => SetProperty(ref _constantKindIndex, Math.Clamp(value, 0, ConstantKindItems.Count - 1)); }
	public string ConstantText { get => _constantText; set => SetProperty(ref _constantText, value ?? ""); }
	public string FieldOffsetText { get => _fieldOffsetText; set { if (SetProperty(ref _fieldOffsetText, value ?? "")) ErrorMessage = null; } }

	// ---------------------------------------------------------------------
	// Property properties
	// ---------------------------------------------------------------------

	public bool PropertySpecialName { get => _propertySpecialName; set => SetProperty(ref _propertySpecialName, value); }
	public bool PropertyRTSpecialName { get => _propertyRTSpecialName; set => SetProperty(ref _propertyRTSpecialName, value); }
	public bool PropertyHasDefault { get => _propertyHasDefault; set => SetProperty(ref _propertyHasDefault, value); }
	public bool PropertyIsStatic { get => _propertyIsStatic; set => SetProperty(ref _propertyIsStatic, value); }
	public string PropertyTypeText { get => _propertyTypeText; set { if (SetProperty(ref _propertyTypeText, value ?? "")) ErrorMessage = null; } }
	public string PropertyIndexParamsText { get => _propertyIndexParamsText; set => SetProperty(ref _propertyIndexParamsText, value ?? ""); }
	public int PropertyGetterIndex { get => _propertyGetterIndex; set => SetProperty(ref _propertyGetterIndex, Math.Clamp(value, 0, Math.Max(0, MethodChoices.Count - 1))); }
	public int PropertySetterIndex { get => _propertySetterIndex; set => SetProperty(ref _propertySetterIndex, Math.Clamp(value, 0, Math.Max(0, MethodChoices.Count - 1))); }
	public int PropertyConstantKindIndex { get => _propertyConstantKindIndex; set => SetProperty(ref _propertyConstantKindIndex, Math.Clamp(value, 0, ConstantKindItems.Count - 1)); }
	public string PropertyConstantText { get => _propertyConstantText; set => SetProperty(ref _propertyConstantText, value ?? ""); }

	public int? GetterMethodToken
	{
		get => PropertyGetterIndex > 0 && PropertyGetterIndex < MethodChoices.Count ? MethodChoices[PropertyGetterIndex].Token : null;
		set => PropertyGetterIndex = IndexOfMethodChoice(value);
	}

	public int? SetterMethodToken
	{
		get => PropertySetterIndex > 0 && PropertySetterIndex < MethodChoices.Count ? MethodChoices[PropertySetterIndex].Token : null;
		set => PropertySetterIndex = IndexOfMethodChoice(value);
	}

	private int IndexOfMethodChoice(int? token)
	{
		if (token is null)
			return 0;
		for (var i = 0; i < MethodChoices.Count; i++)
			if (MethodChoices[i].Token == token)
				return i;
		return 0;
	}

	// ---------------------------------------------------------------------
	// Event properties
	// ---------------------------------------------------------------------

	public bool EventSpecialName { get => _eventSpecialName; set => SetProperty(ref _eventSpecialName, value); }
	public bool EventRTSpecialName { get => _eventRTSpecialName; set => SetProperty(ref _eventRTSpecialName, value); }
	public string EventTypeText { get => _eventTypeText; set { if (SetProperty(ref _eventTypeText, value ?? "")) ErrorMessage = null; } }
	public int EventAddIndex { get => _eventAddIndex; set => SetProperty(ref _eventAddIndex, Math.Clamp(value, 0, Math.Max(0, MethodChoices.Count - 1))); }
	public int EventRemoveIndex { get => _eventRemoveIndex; set => SetProperty(ref _eventRemoveIndex, Math.Clamp(value, 0, Math.Max(0, MethodChoices.Count - 1))); }
	public int EventFireIndex { get => _eventFireIndex; set => SetProperty(ref _eventFireIndex, Math.Clamp(value, 0, Math.Max(0, MethodChoices.Count - 1))); }

	public int? AddMethodToken { get => ChoiceToken(EventAddIndex); set => EventAddIndex = IndexOfMethodChoice(value); }
	public int? RemoveMethodToken { get => ChoiceToken(EventRemoveIndex); set => EventRemoveIndex = IndexOfMethodChoice(value); }
	public int? FireMethodToken { get => ChoiceToken(EventFireIndex); set => EventFireIndex = IndexOfMethodChoice(value); }

	private int? ChoiceToken(int index) => index > 0 && index < MethodChoices.Count ? MethodChoices[index].Token : null;

	// ---------------------------------------------------------------------
	// Assembly properties
	// ---------------------------------------------------------------------

	public string CultureText { get => _cultureText; set { if (SetProperty(ref _cultureText, value ?? "")) OnPropertyChanged(nameof(AssemblyFullNamePreview)); } }
	public string VersionMajorText { get => _versionMajorText; set { if (SetProperty(ref _versionMajorText, value ?? "")) { OnPropertyChanged(nameof(AssemblyFullNamePreview)); ErrorMessage = null; } } }
	public string VersionMinorText { get => _versionMinorText; set { if (SetProperty(ref _versionMinorText, value ?? "")) { OnPropertyChanged(nameof(AssemblyFullNamePreview)); ErrorMessage = null; } } }
	public string VersionBuildText { get => _versionBuildText; set { if (SetProperty(ref _versionBuildText, value ?? "")) { OnPropertyChanged(nameof(AssemblyFullNamePreview)); ErrorMessage = null; } } }
	public string VersionRevisionText { get => _versionRevisionText; set { if (SetProperty(ref _versionRevisionText, value ?? "")) { OnPropertyChanged(nameof(AssemblyFullNamePreview)); ErrorMessage = null; } } }
	public int HashAlgorithmIndex { get => _hashAlgorithmIndex; set { if (SetProperty(ref _hashAlgorithmIndex, Math.Clamp(value, 0, HashAlgorithmItems.Count - 1))) OnPropertyChanged(nameof(AssemblyFullNamePreview)); } }
	public string PublicKeyText
	{
		get => _publicKeyText;
		set
		{
			if (SetProperty(ref _publicKeyText, value ?? ""))
			{
				if (!_suppressValidation)
					AssemblyPublicKeyFlag = !string.IsNullOrWhiteSpace(_publicKeyText);
				OnPropertyChanged(nameof(AssemblyFullNamePreview));
				ErrorMessage = null;
			}
		}
	}
	public bool AssemblyPublicKeyFlag { get => _assemblyPublicKeyFlag; set => SetProperty(ref _assemblyPublicKeyFlag, value); }
	public bool AssemblyPaSpecified { get => _assemblyPaSpecified; set => SetProperty(ref _assemblyPaSpecified, value); }
	public bool AssemblyRetargetable { get => _assemblyRetargetable; set => SetProperty(ref _assemblyRetargetable, value); }
	public bool AssemblyEnableJitTracking { get => _assemblyEnableJitTracking; set => SetProperty(ref _assemblyEnableJitTracking, value); }
	public bool AssemblyDisableJitOptimizer { get => _assemblyDisableJitOptimizer; set => SetProperty(ref _assemblyDisableJitOptimizer, value); }
	public int ProcessArchitectureIndex { get => _processArchitectureIndex; set => SetProperty(ref _processArchitectureIndex, Math.Clamp(value, 0, ProcessArchitectureItems.Count - 1)); }
	public int ContentTypeIndex { get => _contentTypeIndex; set => SetProperty(ref _contentTypeIndex, Math.Clamp(value, 0, ContentTypeItems.Count - 1)); }

	public string AssemblyFullNamePreview
	{
		get
		{
			var culture = string.IsNullOrWhiteSpace(CultureText) ? "neutral" : CultureText.Trim();
			var version = $"{VersionMajorText}.{VersionMinorText}.{VersionBuildText}.{VersionRevisionText}";
			return $"{Name}, Version={version}, Culture={culture}";
		}
	}

	// ---------------------------------------------------------------------
	// Factories
	// ---------------------------------------------------------------------

	public static MetadataEditorViewModel ForCreateType(LoadedAssembly assembly, string? ns = null, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateType);
		vm.TargetModule = module;
		vm._duplicateSourceNamespace = ns ?? "";
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateNestedType(LoadedAssembly assembly, int declaringTypeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateNestedType) { DeclaringTypeToken = declaringTypeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditType(LoadedAssembly assembly, int typeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditType) { TargetToken = typeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForDuplicateType(LoadedAssembly assembly, int typeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.DuplicateType) { TargetToken = typeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateMethod(LoadedAssembly assembly, int declaringTypeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateMethod) { DeclaringTypeToken = declaringTypeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditMethod(LoadedAssembly assembly, int methodToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditMethod) { TargetToken = methodToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForDuplicateMethod(LoadedAssembly assembly, int methodToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.DuplicateMethod) { TargetToken = methodToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateField(LoadedAssembly assembly, int declaringTypeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateField) { DeclaringTypeToken = declaringTypeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditField(LoadedAssembly assembly, int fieldToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditField) { TargetToken = fieldToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForDuplicateField(LoadedAssembly assembly, int fieldToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.DuplicateField) { TargetToken = fieldToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateProperty(LoadedAssembly assembly, int declaringTypeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateProperty) { DeclaringTypeToken = declaringTypeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditProperty(LoadedAssembly assembly, int propertyToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditProperty) { TargetToken = propertyToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForDuplicateProperty(LoadedAssembly assembly, int propertyToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.DuplicateProperty) { TargetToken = propertyToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForCreateEvent(LoadedAssembly assembly, int declaringTypeToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.CreateEvent) { DeclaringTypeToken = declaringTypeToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditEvent(LoadedAssembly assembly, int eventToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditEvent) { TargetToken = eventToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForDuplicateEvent(LoadedAssembly assembly, int eventToken, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.DuplicateEvent) { TargetToken = eventToken };
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	public static MetadataEditorViewModel ForEditAssembly(LoadedAssembly assembly, ModuleDef? module = null)
	{
		var vm = new MetadataEditorViewModel(assembly, MetadataDialogMode.EditAssembly);
		vm.TargetModule = module;
		vm.Restore();
		return vm;
	}

	// ---------------------------------------------------------------------
	// Restore / initial population
	// ---------------------------------------------------------------------

	public void Restore()
	{
		_suppressTypeKind = true;
		_suppressValidation = true;
		try
		{
			ErrorMessage = null;
			_validationError = null;
			Parameters.Clear();
			GenericParameters.Clear();
			TypeGenericParameters.Clear();
			MethodChoices.Clear();
			ClearParityCollections();
			switch (Mode)
			{
			case MetadataDialogMode.CreateType:
				PopulateCreateType(ns: _duplicateSourceNamespace, nested: false);
				break;
			case MetadataDialogMode.CreateNestedType:
				PopulateCreateType(ns: "", nested: true);
				break;
			case MetadataDialogMode.EditType:
				PopulateEditType();
				break;
			case MetadataDialogMode.DuplicateType:
				PopulateDuplicateType();
				break;
			case MetadataDialogMode.CreateMethod:
				PopulateCreateMethod();
				break;
			case MetadataDialogMode.EditMethod:
				PopulateEditMethod();
				break;
			case MetadataDialogMode.DuplicateMethod:
				PopulateDuplicateMember(MemberKind.Method);
				break;
			case MetadataDialogMode.CreateField:
				PopulateCreateField();
				break;
			case MetadataDialogMode.EditField:
				PopulateEditField();
				break;
			case MetadataDialogMode.DuplicateField:
				PopulateDuplicateMember(MemberKind.Field);
				break;
			case MetadataDialogMode.CreateProperty:
				PopulateCreateProperty();
				break;
			case MetadataDialogMode.EditProperty:
				PopulateEditProperty();
				break;
			case MetadataDialogMode.DuplicateProperty:
				PopulateDuplicateMember(MemberKind.Property);
				break;
			case MetadataDialogMode.CreateEvent:
				PopulateCreateEvent();
				break;
			case MetadataDialogMode.EditEvent:
				PopulateEditEvent();
				break;
			case MetadataDialogMode.DuplicateEvent:
				PopulateDuplicateMember(MemberKind.Event);
				break;
			case MetadataDialogMode.EditAssembly:
				PopulateEditAssembly();
				break;
			case MetadataDialogMode.EditModule:
				PopulateEditModule();
				break;
			case MetadataDialogMode.CreateResource:
				PopulateCreateResource();
				break;
			case MetadataDialogMode.EditResource:
				PopulateEditResource();
				break;
			case MetadataDialogMode.EditNamespace:
				PopulateEditNamespace();
				break;
			}
			PopulateParityForCurrentMode();
		}
		finally
		{
			_suppressTypeKind = false;
			_suppressValidation = false;
		}
		Revalidate();
	}

	private void PopulateCreateType(string ns, bool nested)
	{
		_isNestedType = nested;
		OnPropertyChanged(nameof(TypeVisibilityItems));
		OnPropertyChanged(nameof(IsNamespaceVisible));
		Namespace = nested ? "" : ns;
		Name = "MyType";
		TypeKindIndex = 0;
		TypeVisibilityIndex = nested ? 0 : 1; // NestedPublic / Public
		TypeLayoutIndex = 0;
		TypeSemanticsIndex = 0;
		TypeStringFormatIndex = 0;
		TypeCustomFormatIndex = 0;
		TypeAbstract = false;
		TypeSealed = false;
		TypeSpecialName = false;
		TypeImport = false;
		TypeSerializable = false;
		TypeWindowsRuntime = false;
		TypeBeforeFieldInit = false;
		TypeForwarder = false;
		TypeRTSpecialName = false;
		TypeHasSecurity = false;
		PackingSizeText = "";
		ClassSizeText = "";
		BaseTypeText = "System.Object";
		InterfacesText = "";
	}

	private void PopulateEditType()
	{
		var type = FindTypeByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type token 0x{0:X8} was not found."), TargetToken));
		_isNestedType = type.DeclaringType is not null;
		OnPropertyChanged(nameof(TypeVisibilityItems));
		OnPropertyChanged(nameof(IsNamespaceVisible));
		Namespace = type.Namespace?.String ?? "";
		Name = type.Name?.String ?? "";
		SetTypeAttributes(type.Attributes);
		PackingSizeText = type.ClassLayout is null ? "" : type.PackingSize.ToString(CultureInfo.InvariantCulture);
		ClassSizeText = type.ClassLayout is null ? "" : type.ClassSize.ToString(CultureInfo.InvariantCulture);
		BaseTypeText = type.BaseType is null ? "" : TypeNameFormatter.FormatTypeDefOrRef(type.BaseType);
		InterfacesText = string.Join("\n", type.Interfaces.Select(i => TypeNameFormatter.FormatTypeDefOrRef(i.Interface)));
		foreach (var gp in type.GenericParameters)
			TypeGenericParameters.Add(GenericParamRowFrom(gp));
		TypeKindIndex = ComputeTypeKindIndex(type);
	}

	private void PopulateDuplicateType()
	{
		var type = FindTypeByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type token 0x{0:X8} was not found."), TargetToken));
		_isNestedType = type.DeclaringType is not null;
		OnPropertyChanged(nameof(TypeVisibilityItems));
		OnPropertyChanged(nameof(IsNamespaceVisible));
		_duplicateSourceName = type.Name?.String ?? "";
		_duplicateSourceNamespace = type.Namespace?.String ?? "";
		Name = _duplicateSourceName;
		Namespace = _duplicateSourceNamespace;
	}

	private void PopulateCreateMethod()
	{
		var owner = FindTypeByToken(DeclaringTypeToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Declaring type token 0x{0:X8} was not found."), DeclaringTypeToken));
		OwnerTypeToken = DeclaringTypeToken;
		Name = "MyMethod";
		SetMethodAttributes(MethodAttributes.Public | MethodAttributes.HideBySig);
		if (owner.IsInterface)
		{
			MethodVirtual = true;
			MethodAbstract = true;
			VtableLayoutIndex = 1;
		}
		MethodStatic = owner.IsAbstract && owner.IsSealed;
		SetMethodImplAttributes(MethodImplAttributes.IL | MethodImplAttributes.Managed);
		ReturnTypeText = "void";
	}

	private void PopulateEditMethod()
	{
		var (type, method) = FindMethodByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Method token 0x{0:X8} was not found."), TargetToken));
		DeclaringTypeToken = (int)type.MDToken.Raw;
		OwnerTypeToken = (int)type.MDToken.Raw;
		Name = method.Name?.String ?? "";
		SetMethodAttributes(method.Attributes);
		SetMethodImplAttributes(method.ImplAttributes);
		ReturnTypeText = TypeNameFormatter.FormatEditable(method.MethodSig?.RetType);
		MethodGenericFlag = method.MethodSig is not null &&
			((method.MethodSig.CallingConvention & CallingConvention.Generic) != 0 || method.MethodSig.GenParamCount > 0);
		MethodGenericParameterCountText = method.MethodSig is not null && method.MethodSig.GenParamCount != (uint)method.GenericParameters.Count
			? method.MethodSig.GenParamCount.ToString(CultureInfo.InvariantCulture)
			: "";
		var sigParams = method.MethodSig?.Params ?? new List<TypeSig>();
		var paramDefsBySeq = new Dictionary<ushort, ParamDef>();
		foreach (var p in method.ParamDefs)
			if (p.Sequence > 0 && !paramDefsBySeq.ContainsKey(p.Sequence))
				paramDefsBySeq[p.Sequence] = p;
		for (var i = 0; i < sigParams.Count; i++)
		{
			var seq = (ushort)(i + 1);
			paramDefsBySeq.TryGetValue(seq, out var p);
			var row = new ParameterRowViewModel
			{
				Name = p?.Name?.String ?? $"arg{i}",
				Type = TypeNameFormatter.FormatEditable(sigParams[i]),
				Attributes = p?.Attributes ?? (ParamAttributes)0,
				HasDefault = p?.HasDefault == true,
				Sequence = seq,
				OriginalMarshalText = p is null
					? null
					: (p.HasFieldMarshal && p.MarshalType is not null ? p.MarshalType.NativeType.ToString() : ""),
			};
			row.Marshal.SetFromDnlib(p?.HasFieldMarshal == true ? p.MarshalType : null);
			row.OriginalMarshalOptions = p?.HasFieldMarshal == true && p.MarshalType is not null ? row.Marshal.BuildOptions() : null;
			if (p?.HasDefault == true && p.Constant is not null)
				row.DefaultValue = ConstantValueParser.FormatConstant(p.Constant.Value);
			if (p is not null)
				LoadCustomAttributeRows(p.CustomAttributes, row.CustomAttributes);
			Parameters.Add(row);
		}
		foreach (var gp in method.GenericParameters)
			GenericParameters.Add(GenericParamRowFrom(gp));
	}

	private void PopulateDuplicateMember(MemberKind kind)
	{
		string? memberName = kind switch
		{
			MemberKind.Method => FindMethodByToken(TargetToken)?.Method.Name?.String,
			MemberKind.Field => FindFieldByToken(TargetToken)?.Field.Name?.String,
			MemberKind.Property => FindPropertyByToken(TargetToken)?.Property.Name?.String,
			MemberKind.Event => FindEventByToken(TargetToken)?.Event.Name?.String,
			_ => null,
		};
		if (memberName is null)
			throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} token 0x{1:X8} was not found."), kind, TargetToken));
		_duplicateSourceName = memberName;
		Name = _duplicateSourceName;
	}

	private void PopulateCreateField()
	{
		var owner = FindTypeByToken(DeclaringTypeToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Declaring type token 0x{0:X8} was not found."), DeclaringTypeToken));
		OwnerTypeToken = DeclaringTypeToken;
		Name = "MyField";
		FieldAccessIndex = 6; // Public
		FieldStatic = false;
		FieldInitOnly = false;
		FieldLiteral = false;
		FieldNotSerialized = false;
		FieldSpecialName = false;
		FieldRTSpecialName = false;
		FieldHasConstant = false;
		ConstantKindIndex = 0;
		ConstantText = "";
		FieldOffsetText = "";
		if (owner.IsEnum)
		{
			var underlying = owner.GetEnumUnderlyingType();
			if (underlying is not null)
			{
				FieldTypeText = TypeNameFormatter.FormatTypeDefOrRef(owner);
				FieldLiteral = true;
				FieldStatic = true;
				FieldHasConstant = true;
				ConstantText = "0";
				ConstantKindIndex = KindIndexForElementType(underlying.RemovePinnedAndModifiers().GetElementType());
				if (ConstantKindIndex == 0)
					ConstantKindIndex = 8; // Int32
			}
			else
			{
				Name = "value__";
				FieldTypeText = "int";
				FieldSpecialName = true;
				FieldRTSpecialName = true;
			}
		}
		else
		{
			FieldTypeText = "int";
			FieldStatic = owner.IsAbstract && owner.IsSealed;
		}
	}

	private void PopulateEditField()
	{
		var (type, field) = FindFieldByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Field token 0x{0:X8} was not found."), TargetToken));
		DeclaringTypeToken = (int)type.MDToken.Raw;
		OwnerTypeToken = (int)type.MDToken.Raw;
		Name = field.Name?.String ?? "";
		SetFieldAttributes(field.Attributes);
		FieldTypeText = TypeNameFormatter.FormatEditable(field.FieldType);
		FieldHasConstant = field.Constant is not null;
		if (field.Constant is not null)
		{
			ConstantText = ConstantValueParser.FormatConstant(field.Constant.Value);
			ConstantKindIndex = KindIndexForElementType(field.Constant.Type);
		}
		else
		{
			ConstantText = "";
			ConstantKindIndex = 0;
		}
		FieldOffsetText = field.FieldOffset is { } fo ? fo.ToString(CultureInfo.InvariantCulture) : "";
	}

	private void PopulateCreateProperty()
	{
		var owner = FindTypeByToken(DeclaringTypeToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Declaring type token 0x{0:X8} was not found."), DeclaringTypeToken));
		OwnerTypeToken = DeclaringTypeToken;
		Name = "MyProperty";
		PropertySpecialName = false;
		PropertyRTSpecialName = false;
		PropertyHasDefault = false;
		PropertyIsStatic = owner.IsAbstract && owner.IsSealed;
		PropertyTypeText = "int";
		PropertyIndexParamsText = "";
		PropertyConstantKindIndex = 0;
		PropertyConstantText = "";
		_propertyOtherMethodTokens = new List<int>();
		BuildMethodChoices(owner);
		PropertyGetterIndex = 0;
		PropertySetterIndex = 0;
	}

	private void PopulateEditProperty()
	{
		var (type, prop) = FindPropertyByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Property token 0x{0:X8} was not found."), TargetToken));
		DeclaringTypeToken = (int)type.MDToken.Raw;
		OwnerTypeToken = (int)type.MDToken.Raw;
		Name = prop.Name?.String ?? "";
		SetPropertyAttributes(prop.Attributes);
		PropertyIsStatic = prop.PropertySig is { HasThis: false };
		PropertyTypeText = TypeNameFormatter.FormatEditable(prop.PropertySig?.RetType);
		PropertyIndexParamsText = prop.PropertySig is null
			? ""
			: string.Join(", ", prop.PropertySig.Params.Select(p => TypeNameFormatter.FormatEditable(p)));
		PropertyHasDefault = prop.Constant is not null || (prop.Attributes & PropertyAttributes.HasDefault) != 0;
		if (prop.Constant is not null)
		{
			PropertyConstantText = ConstantValueParser.FormatConstant(prop.Constant.Value);
			PropertyConstantKindIndex = KindIndexForElementType(prop.Constant.Type);
		}
		else
		{
			PropertyConstantText = "";
			PropertyConstantKindIndex = 0;
		}
		_propertyOtherMethodTokens = prop.OtherMethods.Select(m => (int)m.MDToken.Raw).ToList();
		BuildMethodChoices(type);
		PropertyGetterIndex = IndexOfMethodChoice(prop.GetMethod is null ? null : (int)prop.GetMethod.MDToken.Raw);
		PropertySetterIndex = IndexOfMethodChoice(prop.SetMethod is null ? null : (int)prop.SetMethod.MDToken.Raw);
	}

	private void PopulateCreateEvent()
	{
		var owner = FindTypeByToken(DeclaringTypeToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Declaring type token 0x{0:X8} was not found."), DeclaringTypeToken));
		OwnerTypeToken = DeclaringTypeToken;
		Name = "MyEvent";
		EventSpecialName = false;
		EventRTSpecialName = false;
		EventTypeText = "System.EventHandler";
		_eventOtherMethodTokens = new List<int>();
		BuildMethodChoices(owner);
		EventAddIndex = 0;
		EventRemoveIndex = 0;
		EventFireIndex = 0;
	}

	private void PopulateEditEvent()
	{
		var (type, evt) = FindEventByToken(TargetToken) ?? throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Event token 0x{0:X8} was not found."), TargetToken));
		DeclaringTypeToken = (int)type.MDToken.Raw;
		OwnerTypeToken = (int)type.MDToken.Raw;
		Name = evt.Name?.String ?? "";
		SetEventAttributes(evt.Attributes);
		EventTypeText = evt.EventType is null ? "" : TypeNameFormatter.FormatTypeDefOrRef(evt.EventType);
		_eventOtherMethodTokens = evt.OtherMethods.Select(m => (int)m.MDToken.Raw).ToList();
		BuildMethodChoices(type);
		EventAddIndex = IndexOfMethodChoice(evt.AddMethod is null ? null : (int)evt.AddMethod.MDToken.Raw);
		EventRemoveIndex = IndexOfMethodChoice(evt.RemoveMethod is null ? null : (int)evt.RemoveMethod.MDToken.Raw);
		EventFireIndex = IndexOfMethodChoice(evt.InvokeMethod is null ? null : (int)evt.InvokeMethod.MDToken.Raw);
	}

	private void PopulateEditAssembly()
	{
		var asm = ActiveModule.Assembly ?? throw new InvalidOperationException(Localization.T("The module has no assembly manifest."));
		Name = asm.Name?.String ?? "";
		CultureText = asm.Culture?.String ?? "";
		var version = asm.Version ?? new Version(0, 0, 0, 0);
		VersionMajorText = version.Major.ToString(CultureInfo.InvariantCulture);
		VersionMinorText = version.Minor.ToString(CultureInfo.InvariantCulture);
		VersionBuildText = Math.Max(0, version.Build).ToString(CultureInfo.InvariantCulture);
		VersionRevisionText = Math.Max(0, version.Revision).ToString(CultureInfo.InvariantCulture);
		HashAlgorithmIndex = Math.Max(0, Array.IndexOf(HashAlgorithmValues, asm.HashAlgorithm));
		ProcessArchitectureIndex = Math.Max(0, Array.IndexOf(ProcessArchitectureValues, asm.Attributes & AssemblyAttributes.PA_Mask));
		ContentTypeIndex = Math.Max(0, Array.IndexOf(ContentTypeValues, asm.Attributes & AssemblyAttributes.ContentType_Mask));
		AssemblyPublicKeyFlag = (asm.Attributes & AssemblyAttributes.PublicKey) != 0;
		AssemblyPaSpecified = (asm.Attributes & AssemblyAttributes.PA_Specified) != 0;
		AssemblyRetargetable = (asm.Attributes & AssemblyAttributes.Retargetable) != 0;
		AssemblyEnableJitTracking = (asm.Attributes & AssemblyAttributes.EnableJITcompileTracking) != 0;
		AssemblyDisableJitOptimizer = (asm.Attributes & AssemblyAttributes.DisableJITcompileOptimizer) != 0;
		PublicKeyText = Convert.ToHexString(asm.PublicKey?.Data ?? Array.Empty<byte>()).ToLowerInvariant();
		OnPropertyChanged(nameof(AssemblyFullNamePreview));
	}

	// ---------------------------------------------------------------------
	// Attribute setters / getters
	// ---------------------------------------------------------------------

	private void SetTypeAttributes(TypeAttributes attrs)
	{
		_preservedTypeAttributeBits = attrs & ~(TypeAttributes.VisibilityMask | TypeAttributes.LayoutMask |
			TypeAttributes.ClassSemanticsMask | TypeAttributes.StringFormatMask | TypeAttributes.CustomFormatMask);
		var vis = attrs & TypeAttributes.VisibilityMask;
		var visValues = _isNestedType ? NestedVisibilityValues : TopLevelVisibilityValues;
		var visIndex = Array.IndexOf(visValues, vis);
		TypeVisibilityIndex = visIndex >= 0 ? visIndex : 0;
		var layoutIndex = Array.IndexOf(TypeLayoutValues, attrs & TypeAttributes.LayoutMask);
		TypeLayoutIndex = layoutIndex >= 0 ? layoutIndex : 0;
		var semanticsIndex = Array.IndexOf(TypeSemanticsValues, attrs & TypeAttributes.ClassSemanticsMask);
		TypeSemanticsIndex = semanticsIndex >= 0 ? semanticsIndex : 0;
		var stringIndex = Array.IndexOf(TypeStringFormatValues, attrs & TypeAttributes.StringFormatMask);
		TypeStringFormatIndex = stringIndex >= 0 ? stringIndex : 0;
		TypeCustomFormatIndex = ((int)attrs >> 22) & 3;
		TypeAbstract = (attrs & TypeAttributes.Abstract) != 0;
		TypeSealed = (attrs & TypeAttributes.Sealed) != 0;
		TypeSpecialName = (attrs & TypeAttributes.SpecialName) != 0;
		TypeImport = (attrs & TypeAttributes.Import) != 0;
		TypeSerializable = (attrs & TypeAttributes.Serializable) != 0;
		TypeWindowsRuntime = (attrs & TypeAttributes.WindowsRuntime) != 0;
		TypeBeforeFieldInit = (attrs & TypeAttributes.BeforeFieldInit) != 0;
		TypeForwarder = (attrs & TypeAttributes.Forwarder) != 0;
		TypeRTSpecialName = (attrs & TypeAttributes.RTSpecialName) != 0;
		TypeHasSecurity = (attrs & TypeAttributes.HasSecurity) != 0;
	}

	private TypeAttributes _preservedTypeAttributeBits;

	public TypeAttributes BuildTypeAttributes()
	{
		var visValues = _isNestedType ? NestedVisibilityValues : TopLevelVisibilityValues;
		var attrs = _preservedTypeAttributeBits;
		attrs |= visValues[Math.Clamp(TypeVisibilityIndex, 0, visValues.Length - 1)];
		attrs |= TypeLayoutValues[Math.Clamp(TypeLayoutIndex, 0, TypeLayoutValues.Length - 1)];
		attrs |= TypeSemanticsValues[Math.Clamp(TypeSemanticsIndex, 0, TypeSemanticsValues.Length - 1)];
		attrs |= TypeStringFormatValues[Math.Clamp(TypeStringFormatIndex, 0, TypeStringFormatValues.Length - 1)];
		attrs = (attrs & ~TypeAttributes.CustomFormatMask) | (TypeAttributes)((TypeCustomFormatIndex & 3) << 22);
		if (TypeAbstract) attrs |= TypeAttributes.Abstract;
		if (TypeSealed) attrs |= TypeAttributes.Sealed;
		if (TypeSpecialName) attrs |= TypeAttributes.SpecialName;
		if (TypeImport) attrs |= TypeAttributes.Import;
		if (TypeSerializable) attrs |= TypeAttributes.Serializable;
		if (TypeWindowsRuntime) attrs |= TypeAttributes.WindowsRuntime;
		if (TypeBeforeFieldInit) attrs |= TypeAttributes.BeforeFieldInit;
		if (TypeForwarder) attrs |= TypeAttributes.Forwarder;
		if (TypeRTSpecialName) attrs |= TypeAttributes.RTSpecialName;
		if (TypeHasSecurity) attrs |= TypeAttributes.HasSecurity;
		return attrs;
	}

	private int ComputeTypeKindIndex(TypeDef type)
	{
		var baseName = type.BaseType?.FullName ?? "";
		var layout = type.Attributes & TypeAttributes.LayoutMask;
		var semantics = type.Attributes & TypeAttributes.ClassSemanticsMask;
		var isAbstract = type.IsAbstract;
		var isSealed = type.IsSealed;
		if (baseName == "System.Object" && layout == TypeAttributes.AutoLayout && semantics == TypeAttributes.Class && isAbstract && isSealed)
			return 1;
		if (type.BaseType is null && layout == TypeAttributes.AutoLayout && semantics == TypeAttributes.Interface && isAbstract && !isSealed)
			return 2;
		if (baseName == "System.ValueType" && semantics == TypeAttributes.Class && !isAbstract && isSealed)
			return 3;
		if (baseName == "System.Enum" && layout == TypeAttributes.AutoLayout && semantics == TypeAttributes.Class && !isAbstract && isSealed)
			return 4;
		if (baseName == "System.MulticastDelegate" && layout == TypeAttributes.AutoLayout && semantics == TypeAttributes.Class && !isAbstract && isSealed)
			return 5;
		if (type.BaseType is not null && baseName != "System.ValueType" && baseName != "System.Enum" && semantics == TypeAttributes.Class)
			return 0;
		return 6;
	}

	private void SetMethodAttributes(MethodAttributes attrs)
	{
		_preservedMethodAttributeBits = attrs & ~(MethodAttributes.MemberAccessMask | MethodAttributes.VtableLayoutMask |
			MethodAttributes.Static | MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.HideBySig |
			MethodAttributes.CheckAccessOnOverride | MethodAttributes.Abstract | MethodAttributes.SpecialName |
			MethodAttributes.PinvokeImpl | MethodAttributes.UnmanagedExport | MethodAttributes.RTSpecialName |
			MethodAttributes.HasSecurity | MethodAttributes.RequireSecObject);
		MethodAccessIndex = (int)(attrs & MethodAttributes.MemberAccessMask);
		VtableLayoutIndex = ((int)(attrs & MethodAttributes.VtableLayoutMask) >> 8) & 1;
		MethodStatic = (attrs & MethodAttributes.Static) != 0;
		MethodFinal = (attrs & MethodAttributes.Final) != 0;
		MethodVirtual = (attrs & MethodAttributes.Virtual) != 0;
		MethodHideBySig = (attrs & MethodAttributes.HideBySig) != 0;
		MethodCheckAccessOnOverride = (attrs & MethodAttributes.CheckAccessOnOverride) != 0;
		MethodAbstract = (attrs & MethodAttributes.Abstract) != 0;
		MethodSpecialName = (attrs & MethodAttributes.SpecialName) != 0;
		MethodPinvokeImpl = (attrs & MethodAttributes.PinvokeImpl) != 0;
		MethodUnmanagedExport = (attrs & MethodAttributes.UnmanagedExport) != 0;
		MethodRTSpecialName = (attrs & MethodAttributes.RTSpecialName) != 0;
		MethodHasSecurity = (attrs & MethodAttributes.HasSecurity) != 0;
		MethodRequireSecObject = (attrs & MethodAttributes.RequireSecObject) != 0;
	}

	public MethodAttributes BuildMethodAttributes()
	{
		var attrs = _preservedMethodAttributeBits;
		attrs |= (MethodAttributes)Math.Clamp(MethodAccessIndex, 0, 6);
		attrs |= VtableLayoutValues[Math.Clamp(VtableLayoutIndex, 0, VtableLayoutValues.Length - 1)];
		if (MethodStatic) attrs |= MethodAttributes.Static;
		if (MethodFinal) attrs |= MethodAttributes.Final;
		if (MethodVirtual) attrs |= MethodAttributes.Virtual;
		if (MethodHideBySig) attrs |= MethodAttributes.HideBySig;
		if (MethodCheckAccessOnOverride) attrs |= MethodAttributes.CheckAccessOnOverride;
		if (MethodAbstract) attrs |= MethodAttributes.Abstract;
		if (MethodSpecialName) attrs |= MethodAttributes.SpecialName;
		if (MethodPinvokeImpl) attrs |= MethodAttributes.PinvokeImpl;
		if (MethodUnmanagedExport) attrs |= MethodAttributes.UnmanagedExport;
		if (MethodRTSpecialName) attrs |= MethodAttributes.RTSpecialName;
		if (MethodHasSecurity) attrs |= MethodAttributes.HasSecurity;
		if (MethodRequireSecObject) attrs |= MethodAttributes.RequireSecObject;
		return attrs;
	}

	private static readonly MethodImplAttributes[] ExposedImplFlags =
	{
		MethodImplAttributes.ForwardRef, MethodImplAttributes.PreserveSig, MethodImplAttributes.InternalCall,
		MethodImplAttributes.Synchronized, MethodImplAttributes.NoInlining, MethodImplAttributes.AggressiveInlining,
		MethodImplAttributes.NoOptimization, MethodImplAttributes.AggressiveOptimization, MethodImplAttributes.SecurityMitigations,
	};

	private void SetMethodImplAttributes(MethodImplAttributes impl)
	{
		var exposed = (MethodImplAttributes)0;
		foreach (var f in ExposedImplFlags)
			exposed |= f;
		_preservedImplAttributeBits = impl & ~(MethodImplAttributes.CodeTypeMask | MethodImplAttributes.ManagedMask | exposed);
		CodeTypeIndex = (int)(impl & MethodImplAttributes.CodeTypeMask);
		// dnlib's Managed value is 0 and Unmanaged sets bit 4; the combo lists Unmanaged first.
		ManagedTypeIndex = (impl & MethodImplAttributes.ManagedMask) == MethodImplAttributes.Unmanaged ? 0 : 1;
		ImplForwardRef = (impl & MethodImplAttributes.ForwardRef) != 0;
		ImplPreserveSig = (impl & MethodImplAttributes.PreserveSig) != 0;
		ImplInternalCall = (impl & MethodImplAttributes.InternalCall) != 0;
		ImplSynchronized = (impl & MethodImplAttributes.Synchronized) != 0;
		ImplNoInlining = (impl & MethodImplAttributes.NoInlining) != 0;
		ImplAggressiveInlining = (impl & MethodImplAttributes.AggressiveInlining) != 0;
		ImplNoOptimization = (impl & MethodImplAttributes.NoOptimization) != 0;
		ImplAggressiveOptimization = (impl & MethodImplAttributes.AggressiveOptimization) != 0;
		ImplSecurityMitigations = (impl & MethodImplAttributes.SecurityMitigations) != 0;
	}

	public MethodImplAttributes BuildMethodImplAttributes()
	{
		var impl = _preservedImplAttributeBits;
		impl |= CodeTypeValues[Math.Clamp(CodeTypeIndex, 0, CodeTypeValues.Length - 1)];
		impl |= ManagedTypeValues[Math.Clamp(ManagedTypeIndex, 0, ManagedTypeValues.Length - 1)];
		if (ImplForwardRef) impl |= MethodImplAttributes.ForwardRef;
		if (ImplPreserveSig) impl |= MethodImplAttributes.PreserveSig;
		if (ImplInternalCall) impl |= MethodImplAttributes.InternalCall;
		if (ImplSynchronized) impl |= MethodImplAttributes.Synchronized;
		if (ImplNoInlining) impl |= MethodImplAttributes.NoInlining;
		if (ImplAggressiveInlining) impl |= MethodImplAttributes.AggressiveInlining;
		if (ImplNoOptimization) impl |= MethodImplAttributes.NoOptimization;
		if (ImplAggressiveOptimization) impl |= MethodImplAttributes.AggressiveOptimization;
		if (ImplSecurityMitigations) impl |= MethodImplAttributes.SecurityMitigations;
		return impl;
	}

	private void SetFieldAttributes(FieldAttributes attrs)
	{
		_preservedFieldAttributeBits = attrs & ~(FieldAttributes.FieldAccessMask | FieldAttributes.Static |
			FieldAttributes.InitOnly | FieldAttributes.Literal | FieldAttributes.NotSerialized |
			FieldAttributes.SpecialName | FieldAttributes.RTSpecialName | FieldAttributes.HasDefault |
			FieldAttributes.PinvokeImpl | FieldAttributes.HasFieldMarshal | FieldAttributes.HasFieldRVA);
		FieldAccessIndex = (int)(attrs & FieldAttributes.FieldAccessMask);
		FieldStatic = (attrs & FieldAttributes.Static) != 0;
		FieldInitOnly = (attrs & FieldAttributes.InitOnly) != 0;
		FieldLiteral = (attrs & FieldAttributes.Literal) != 0;
		FieldNotSerialized = (attrs & FieldAttributes.NotSerialized) != 0;
		FieldSpecialName = (attrs & FieldAttributes.SpecialName) != 0;
		FieldRTSpecialName = (attrs & FieldAttributes.RTSpecialName) != 0;
		FieldPinvokeImpl = (attrs & FieldAttributes.PinvokeImpl) != 0;
		FieldHasFieldMarshal = (attrs & FieldAttributes.HasFieldMarshal) != 0;
		FieldHasFieldRVA = (attrs & FieldAttributes.HasFieldRVA) != 0;
	}

	public FieldAttributes BuildFieldAttributes()
	{
		var attrs = _preservedFieldAttributeBits;
		attrs |= (FieldAttributes)Math.Clamp(FieldAccessIndex, 0, 6);
		if (FieldStatic) attrs |= FieldAttributes.Static;
		if (FieldInitOnly) attrs |= FieldAttributes.InitOnly;
		if (FieldLiteral) attrs |= FieldAttributes.Literal;
		if (FieldNotSerialized) attrs |= FieldAttributes.NotSerialized;
		if (FieldSpecialName) attrs |= FieldAttributes.SpecialName;
		if (FieldRTSpecialName) attrs |= FieldAttributes.RTSpecialName;
		if (FieldHasConstant) attrs |= FieldAttributes.HasDefault;
		if (FieldPinvokeImpl) attrs |= FieldAttributes.PinvokeImpl;
		if (FieldHasFieldMarshal) attrs |= FieldAttributes.HasFieldMarshal;
		if (FieldHasFieldRVA) attrs |= FieldAttributes.HasFieldRVA;
		return attrs;
	}

	private void SetPropertyAttributes(PropertyAttributes attrs)
	{
		_preservedPropertyAttributeBits = attrs & ~(PropertyAttributes.SpecialName | PropertyAttributes.RTSpecialName | PropertyAttributes.HasDefault);
		PropertySpecialName = (attrs & PropertyAttributes.SpecialName) != 0;
		PropertyRTSpecialName = (attrs & PropertyAttributes.RTSpecialName) != 0;
	}

	public PropertyAttributes BuildPropertyAttributes()
	{
		var attrs = _preservedPropertyAttributeBits;
		if (PropertySpecialName) attrs |= PropertyAttributes.SpecialName;
		if (PropertyRTSpecialName) attrs |= PropertyAttributes.RTSpecialName;
		if (PropertyHasDefault) attrs |= PropertyAttributes.HasDefault;
		return attrs;
	}

	private void SetEventAttributes(EventAttributes attrs)
	{
		_preservedEventAttributeBits = attrs & ~(EventAttributes.SpecialName | EventAttributes.RTSpecialName);
		EventSpecialName = (attrs & EventAttributes.SpecialName) != 0;
		EventRTSpecialName = (attrs & EventAttributes.RTSpecialName) != 0;
	}

	public EventAttributes BuildEventAttributes()
	{
		var attrs = _preservedEventAttributeBits;
		if (EventSpecialName) attrs |= EventAttributes.SpecialName;
		if (EventRTSpecialName) attrs |= EventAttributes.RTSpecialName;
		return attrs;
	}

	// ---------------------------------------------------------------------
	// Row helpers
	// ---------------------------------------------------------------------

	public void AddParameter()
	{
		Parameters.Add(new ParameterRowViewModel { Name = "arg" + Parameters.Count, Type = "int" });
		RenumberParameterSequences();
	}

	public void RemoveParameter(ParameterRowViewModel row)
	{
		if (Parameters.Remove(row))
			RenumberParameterSequences();
	}

	public void MoveParameterUp(ParameterRowViewModel row)
	{
		MoveItem(Parameters, row, -1);
		RenumberParameterSequences();
	}

	public void MoveParameterDown(ParameterRowViewModel row)
	{
		MoveItem(Parameters, row, 1);
		RenumberParameterSequences();
	}

	private void RenumberParameterSequences()
	{
		for (var i = 0; i < Parameters.Count; i++)
			Parameters[i].Sequence = (ushort)(i + 1);
	}

	private static void MoveItem<T>(ObservableCollection<T> list, T item, int delta)
	{
		var index = list.IndexOf(item);
		if (index < 0)
			return;
		var target = index + delta;
		if (target < 0 || target >= list.Count)
			return;
		list.Move(index, target);
	}

	public void AddGenericParam()
	{
		var list = IsTypeSection ? TypeGenericParameters : GenericParameters;
		var index = list.Count;
		var name = index == 0 ? "T" : index == 1 ? "TResult" : "T" + (index + 1);
		list.Add(new GenericParamRowViewModel { Name = name });
	}

	public void RemoveGenericParam(GenericParamRowViewModel row)
	{
		if (IsTypeSection)
			TypeGenericParameters.Remove(row);
		else
			GenericParameters.Remove(row);
	}

	public void MoveGenericParamUp(GenericParamRowViewModel row)
	{
		if (IsTypeSection)
			MoveItem(TypeGenericParameters, row, -1);
		else
			MoveItem(GenericParameters, row, -1);
	}

	public void MoveGenericParamDown(GenericParamRowViewModel row)
	{
		if (IsTypeSection)
			MoveItem(TypeGenericParameters, row, 1);
		else
			MoveItem(GenericParameters, row, 1);
	}

	private GenericParamRowViewModel GenericParamRowFrom(GenericParam gp)
	{
		var row = new GenericParamRowViewModel
		{
			Name = gp.Name?.String ?? "",
			Flags = gp.Flags,
			ConstraintsText = string.Join(", ", gp.GenericParamConstraints
				.Where(c => c.Constraint is not null)
				.Select(c => TypeNameFormatter.FormatTypeDefOrRef(c.Constraint))),
			KindText = gp.Kind is null ? "" : TypeNameFormatter.FormatTypeDefOrRef(gp.Kind),
		};
		LoadCustomAttributeRows(gp.CustomAttributes, row.CustomAttributes);
		return row;
	}

	private void BuildMethodChoices(TypeDef ownerType)
	{
		MethodChoices.Clear();
		MethodChoices.Add(new MethodChoice(null, Localization.T("<None>")));
		foreach (var m in ownerType.Methods.OrderBy(m => m.Name?.String, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.MDToken.Raw))
		{
			var token = (int)m.MDToken.Raw;
			MethodChoices.Add(new MethodChoice(token, $"{m.Name} ({DisplayFormatter.FormatMethodSignature(m)}) [0x{token:X8}]"));
		}
		OnPropertyChanged(nameof(GetterMethodToken));
		OnPropertyChanged(nameof(SetterMethodToken));
		OnPropertyChanged(nameof(AddMethodToken));
		OnPropertyChanged(nameof(RemoveMethodToken));
		OnPropertyChanged(nameof(FireMethodToken));
	}

	private static int KindIndexForElementType(ElementType elementType) => elementType switch
	{
		ElementType.Class => 1, // Null
		ElementType.Boolean => 2,
		ElementType.Char => 3,
		ElementType.I1 => 4,
		ElementType.U1 => 5,
		ElementType.I2 => 6,
		ElementType.U2 => 7,
		ElementType.I4 => 8,
		ElementType.U4 => 9,
		ElementType.I8 => 10,
		ElementType.U8 => 11,
		ElementType.R4 => 12,
		ElementType.R8 => 13,
		ElementType.String => 14,
		_ => 0,
	};

	// ---------------------------------------------------------------------
	// Applying
	// ---------------------------------------------------------------------

	/// <summary>Builds options from the current dialog fields and applies them via <see cref="MetadataEditor"/>.</summary>
	public MetadataEditResult Apply(MetadataEditor editor)
	{
		ErrorMessage = null;
		Revalidate();
		if (!string.IsNullOrEmpty(_validationError))
			return Fail(_validationError);
		if (string.IsNullOrWhiteSpace(Name) && !IsAssemblySection && !IsModuleSection && !IsResourceSection && !IsNamespaceSection)
			return Fail(Localization.T("Name cannot be empty."));
		try
		{
			return Mode switch
			{
				MetadataDialogMode.CreateType => editor.CreateType(Assembly, BuildTypeOptions(), null, ActiveModule),
				MetadataDialogMode.CreateNestedType => editor.CreateType(Assembly, BuildTypeOptions(), DeclaringTypeToken, ActiveModule),
				MetadataDialogMode.EditType => editor.EditType(Assembly, TargetToken ?? 0, BuildTypeOptions(), ActiveModule),
				MetadataDialogMode.DuplicateType => editor.DuplicateType(Assembly, TargetToken ?? 0, new DuplicateOptions { Name = Name.Trim(), Namespace = Namespace }, ActiveModule),
				MetadataDialogMode.CreateMethod => editor.CreateMethod(Assembly, DeclaringTypeToken ?? 0, BuildMethodOptions(), ActiveModule),
				MetadataDialogMode.EditMethod => editor.EditMethod(Assembly, TargetToken ?? 0, BuildMethodOptions(), ActiveModule),
				MetadataDialogMode.DuplicateMethod => editor.DuplicateMethod(Assembly, TargetToken ?? 0, new DuplicateOptions { Name = Name.Trim() }, ActiveModule),
				MetadataDialogMode.CreateField => editor.CreateField(Assembly, DeclaringTypeToken ?? 0, BuildFieldOptions(), ActiveModule),
				MetadataDialogMode.EditField => editor.EditField(Assembly, TargetToken ?? 0, BuildFieldOptions(), ActiveModule),
				MetadataDialogMode.DuplicateField => editor.DuplicateField(Assembly, TargetToken ?? 0, new DuplicateOptions { Name = Name.Trim() }, ActiveModule),
				MetadataDialogMode.CreateProperty => editor.CreateProperty(Assembly, DeclaringTypeToken ?? 0, BuildPropertyOptions(), ActiveModule),
				MetadataDialogMode.EditProperty => editor.EditProperty(Assembly, TargetToken ?? 0, BuildPropertyOptions(), ActiveModule),
				MetadataDialogMode.DuplicateProperty => editor.DuplicateProperty(Assembly, TargetToken ?? 0, new DuplicateOptions { Name = Name.Trim() }, ActiveModule),
				MetadataDialogMode.CreateEvent => editor.CreateEvent(Assembly, DeclaringTypeToken ?? 0, BuildEventOptions(), ActiveModule),
				MetadataDialogMode.EditEvent => editor.EditEvent(Assembly, TargetToken ?? 0, BuildEventOptions(), ActiveModule),
				MetadataDialogMode.DuplicateEvent => editor.DuplicateEvent(Assembly, TargetToken ?? 0, new DuplicateOptions { Name = Name.Trim() }, ActiveModule),
				MetadataDialogMode.EditAssembly => editor.EditAssembly(Assembly, BuildAssemblyOptions()),
				MetadataDialogMode.EditModule => editor.EditModule(Assembly, BuildModuleOptions(), ActiveModule),
				MetadataDialogMode.CreateResource => editor.CreateResource(Assembly, BuildResourceOptions(), ActiveModule),
				MetadataDialogMode.EditResource => editor.EditResource(Assembly, ResourceOriginalName ?? "", BuildResourceOptions(), ActiveModule),
				MetadataDialogMode.EditNamespace => editor.RenameNamespace(Assembly, NamespaceOriginalName ?? "", Name.Trim(), ActiveModule),
				_ => MetadataEditResult.Fail(Localization.T("Unknown metadata edit mode.")),
			};
		}
		catch (MetadataValidationException ex)
		{
			return Fail(ex.Message);
		}
		catch (Exception ex)
		{
			return Fail(ex.Message);
		}
	}

	private MetadataEditResult Fail(string error)
	{
		ErrorMessage = error;
		return MetadataEditResult.Fail(error);
	}

	public TypeDefOptions BuildTypeOptions()
	{
		var options = new TypeDefOptions
		{
			Namespace = _isNestedType ? "" : Namespace.Trim(),
			Name = Name.Trim(),
			Attributes = BuildTypeAttributes(),
			BaseType = string.IsNullOrWhiteSpace(BaseTypeText) ? null : BaseTypeText.Trim(),
			PackingSize = ParseOptionalUShort(PackingSizeText, Localization.T("Packing size")),
			ClassSize = ParseOptionalUInt(ClassSizeText, Localization.T("Class size")),
			GenericParameters = BuildGenericParamOptions(TypeGenericParameters),
			InterfaceImpls = BuildInterfaceOptions(),
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
			DeclSecurities = BuildDeclSecurityOptions(DeclSecurities),
		};
		return options;
	}

	public MethodDefOptions BuildMethodOptions()
	{
		var attributes = BuildMethodAttributes();
		var options = new MethodDefOptions
		{
			Name = Name.Trim(),
			Attributes = attributes,
			ImplAttributes = BuildMethodImplAttributes(),
			ReturnType = ReturnTypeText.Trim(),
			GenericParameters = BuildGenericParamOptions(GenericParameters),
			HasThis = MethodHasThis,
			ExplicitThis = MethodExplicitThis,
			CallingConvention = CallingConventionValues[Math.Clamp(CallingConventionIndex, 0, CallingConventionValues.Length - 1)],
			GenericFlag = MethodGenericFlag || !string.IsNullOrWhiteSpace(MethodGenericParameterCountText),
			GenericParameterCount = string.IsNullOrWhiteSpace(MethodGenericParameterCountText) ? null : ParseOptionalUInt(MethodGenericParameterCountText, Localization.T("Method generic parameter count")),
			SentinelParameterIndex = string.IsNullOrWhiteSpace(SentinelParameterIndexText) ? null : ParseOptionalInt(SentinelParameterIndexText, Localization.T("Sentinel parameter index")),
			ImplMap = MethodPinvokeImpl ? BuildImplMapOptions() : null,
			ImplMapSpecified = true,
			Overrides = BuildMethodOverrideOptions(),
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
			DeclSecurities = BuildDeclSecurityOptions(DeclSecurities),
		};
		var ownerType = FindTypeByToken(OwnerTypeToken);
		foreach (var row in Parameters)
		{
			var p = new ParameterOptions
			{
				Name = row.Name.Trim(),
				Type = row.Type.Trim(),
				Attributes = row.Attributes,
				AttributesSpecified = true,
				Sequence = row.Sequence,
				HasDefault = row.HasDefault,
				CustomAttributes = row.CustomAttributes.Select(c => c.BuildOptions()).ToList(),
			};
			if (!row.HasFieldMarshal)
			{
				p.MarshalType = null;
				p.MarshalTypeSpecified = true;
			}
			else
			{
				var marshalOptions = row.Marshal.BuildOptions();
				if (row.OriginalMarshalOptions is not null && MarshalTypeEditorViewModel.OptionsEqual(row.OriginalMarshalOptions, marshalOptions))
				{
					// Preserve the original (possibly complex) marshal descriptor when unchanged.
					p.MarshalTypeSpecified = false;
				}
				else
				{
					p.MarshalType = marshalOptions;
					p.MarshalTypeSpecified = true;
				}
			}
			if (row.HasDefault)
			{
				var targetSig = TryParseType(row.Type, ownerType, allowVoid: false);
				if (!ConstantValueParser.TryParse(row.DefaultValue, "Auto", targetSig, out var value, out var et, out var error))
					throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Parameter '{0}' default value: {1}"), p.Name, error));
				p.DefaultValue = value;
				p.DefaultValueType = et;
			}
			options.Parameters.Add(p);
		}
		return options;
	}

	public FieldDefOptions BuildFieldOptions()
	{
		var ownerType = FindTypeByToken(OwnerTypeToken);
		var options = new FieldDefOptions
		{
			Name = Name.Trim(),
			Attributes = BuildFieldAttributes(),
			FieldType = FieldTypeText.Trim(),
			FieldOffset = ParseOptionalUInt(FieldOffsetText, Localization.T("Field offset")),
			MarshalType = BuildMarshalTypeOptions(),
			MarshalTypeSpecified = true,
			ImplMap = FieldPinvokeImpl ? BuildImplMapOptions() : null,
			ImplMapSpecified = true,
			FieldRvaSpecified = true,
			InitialValue = FieldHasFieldRVA ? (MetadataOptionParsing.TryParseHex(FieldInitialValueHex, out var iv, out _) ? iv : Array.Empty<byte>()) : null,
			RVA = FieldHasFieldRVA ? ParseOptionalUInt(FieldRvaText, Localization.T("Field RVA")) : null,
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
		};
		if (FieldHasConstant)
		{
			var targetSig = TryParseType(FieldTypeText, ownerType, allowVoid: false);
			var kind = ConstantKindItems[Math.Clamp(ConstantKindIndex, 0, ConstantKindItems.Count - 1)];
			if (!ConstantValueParser.TryParse(ConstantText, kind, targetSig, out var value, out var et, out var error))
				throw new MetadataValidationException(error ?? Localization.T("Invalid constant value."));
			options.HasConstant = true;
			options.ConstantValue = value;
			options.ConstantType = et;
		}
		return options;
	}

	public PropertyDefOptions BuildPropertyOptions()
	{
		var ownerType = FindTypeByToken(OwnerTypeToken);
		var options = new PropertyDefOptions
		{
			Name = Name.Trim(),
			Attributes = BuildPropertyAttributes(),
			ReturnType = PropertyTypeText.Trim(),
			HasThis = !PropertyIsStatic,
			HasDefault = PropertyHasDefault,
			GetterMethodToken = GetterMethodToken,
			SetterMethodToken = SetterMethodToken,
			GetterMethodTokens = BuildAdditionalMethodTokens(PropertyAdditionalGetters),
			SetterMethodTokens = BuildAdditionalMethodTokens(PropertyAdditionalSetters),
			OtherMethodTokens = BuildAdditionalMethodTokens(PropertyOtherMethods),
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
		};
		foreach (var part in SplitTopLevelComma(PropertyIndexParamsText))
			options.IndexParameterTypes.Add(part);
		if (PropertyHasDefault)
		{
			var retSig = TryParseType(PropertyTypeText, ownerType, allowVoid: false);
			var kind = ConstantKindItems[Math.Clamp(PropertyConstantKindIndex, 0, ConstantKindItems.Count - 1)];
			if (!ConstantValueParser.TryParse(PropertyConstantText, kind, retSig, out var value, out var et, out var error))
				throw new MetadataValidationException(error ?? Localization.T("Invalid property default value."));
			options.DefaultValue = value;
			options.DefaultValueType = et;
		}
		return options;
	}

	public EventDefOptions BuildEventOptions() => new()
	{
		Name = Name.Trim(),
		Attributes = BuildEventAttributes(),
		EventType = EventTypeText.Trim(),
		AddMethodToken = AddMethodToken,
		RemoveMethodToken = RemoveMethodToken,
		InvokeMethodToken = FireMethodToken,
		OtherMethodTokens = BuildAdditionalMethodTokens(EventOtherMethods),
		CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
	};

	public AssemblyMetadataOptions BuildAssemblyOptions()
	{
		if (string.IsNullOrWhiteSpace(Name))
			throw new MetadataValidationException(Localization.T("Assembly name cannot be empty."));
		var asm = ActiveModule.Assembly ?? throw new MetadataValidationException(Localization.T("The module has no assembly manifest."));
		var old = asm.Attributes;
		var attrs = old & ~(AssemblyAttributes.PA_Mask | AssemblyAttributes.ContentType_Mask |
			AssemblyAttributes.PublicKey | AssemblyAttributes.PA_Specified | AssemblyAttributes.Retargetable |
			AssemblyAttributes.EnableJITcompileTracking | AssemblyAttributes.DisableJITcompileOptimizer);
		attrs |= ProcessArchitectureValues[Math.Clamp(ProcessArchitectureIndex, 0, ProcessArchitectureValues.Length - 1)];
		attrs |= ContentTypeValues[Math.Clamp(ContentTypeIndex, 0, ContentTypeValues.Length - 1)];
		if (AssemblyPublicKeyFlag) attrs |= AssemblyAttributes.PublicKey;
		if (AssemblyPaSpecified) attrs |= AssemblyAttributes.PA_Specified;
		if (AssemblyRetargetable) attrs |= AssemblyAttributes.Retargetable;
		if (AssemblyEnableJitTracking) attrs |= AssemblyAttributes.EnableJITcompileTracking;
		if (AssemblyDisableJitOptimizer) attrs |= AssemblyAttributes.DisableJITcompileOptimizer;
		var major = ParseVersionPart(VersionMajorText, Localization.T("Version major"));
		var minor = ParseVersionPart(VersionMinorText, Localization.T("Version minor"));
		var build = ParseVersionPart(VersionBuildText, Localization.T("Version build"));
		var revision = ParseVersionPart(VersionRevisionText, Localization.T("Version revision"));
		byte[] publicKey;
		try
		{
			var hex = (PublicKeyText ?? "").Replace(" ", "").Replace("-", "");
			if (hex.Length % 2 != 0)
				throw new MetadataValidationException(Localization.T("Public key hex must have an even number of digits."));
			publicKey = hex.Length == 0 ? Array.Empty<byte>() : Convert.FromHexString(hex);
		}
		catch (FormatException)
		{
			throw new MetadataValidationException(Localization.T("Public key must be a valid hexadecimal string."));
		}
		return new AssemblyMetadataOptions
		{
			Name = Name.Trim(),
			Version = new Version(major, minor, build, revision),
			Culture = CultureText.Trim(),
			HashAlgorithm = HashAlgorithmValues[Math.Clamp(HashAlgorithmIndex, 0, HashAlgorithmValues.Length - 1)],
			Attributes = attrs,
			PublicKey = publicKey,
			CustomAttributes = BuildCustomAttributeOptions(CustomAttributes),
			DeclSecurities = BuildDeclSecurityOptions(DeclSecurities),
		};
	}

	private List<GenericParamOptions> BuildGenericParamOptions(IEnumerable<GenericParamRowViewModel> rows)
	{
		var list = new List<GenericParamOptions>();
		foreach (var row in rows)
		{
			var option = new GenericParamOptions
			{
				Name = row.Name.Trim(),
				Flags = row.Flags,
				Kind = (row.KindText ?? "").Trim(),
				CustomAttributes = row.CustomAttributes.Select(c => c.BuildOptions()).ToList(),
			};
			foreach (var c in SplitTopLevelComma(row.ConstraintsText))
				option.Constraints.Add(c);
			list.Add(option);
		}
		return list;
	}

	private static IEnumerable<string> SplitLines(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			yield break;
		foreach (var line in text.Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
		{
			var t = line.Trim();
			if (t.Length > 0)
				yield return t;
		}
	}

	private static IEnumerable<string> SplitTopLevelComma(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			yield break;
		var depth = 0;
		var start = 0;
		for (var i = 0; i <= text.Length; i++)
		{
			var ch = i < text.Length ? text[i] : ',';
			if (ch is '<' or '[' or '(') depth++;
			else if (ch is '>' or ']' or ')') depth = Math.Max(0, depth - 1);
			else if (ch is ',' or ';' or '\n' && depth == 0)
			{
				var part = text[start..i].Trim();
				if (part.Length > 0)
					yield return part;
				start = i + 1;
			}
		}
	}

	private TypeSig? TryParseType(string? text, TypeDef? ownerType, bool allowVoid)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		return DnSpy.Core.TypeNameParser.TryParseTypeSig(text.Trim(), ActiveModule, ownerType, null, allowVoid, out var sig, out _) ? sig : null;
	}

	private ushort? ParseOptionalUShort(string? text, string label)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		if (!ushort.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 16-bit integer."), label));
		return value;
	}

	private uint? ParseOptionalUInt(string? text, string label)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		if (!uint.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an unsigned 32-bit integer."), label));
		return value;
	}

	private int ParseVersionPart(string? text, string label)
	{
		if (string.IsNullOrWhiteSpace(text))
			return 0;
		if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0 || value > ushort.MaxValue)
			throw new MetadataValidationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} must be an integer between 0 and 65535."), label));
		return value;
	}

	// ---------------------------------------------------------------------
	// Model lookup helpers
	// ---------------------------------------------------------------------

	private enum MemberKind { Method, Field, Property, Event }

	private TypeDef? FindTypeByToken(int? token)
	{
		if (token is null)
			return null;
		var raw = (uint)token.Value;
		return ActiveModule.GetTypes().FirstOrDefault(t => t.MDToken.Raw == raw);
	}

	private (TypeDef Type, MethodDef Method)? FindMethodByToken(int? token)
	{
		if (token is null)
			return null;
		var raw = (uint)token.Value;
		foreach (var type in ActiveModule.GetTypes())
			foreach (var method in type.Methods)
				if (method.MDToken.Raw == raw)
					return (type, method);
		return null;
	}

	private (TypeDef Type, FieldDef Field)? FindFieldByToken(int? token)
	{
		if (token is null)
			return null;
		var raw = (uint)token.Value;
		foreach (var type in ActiveModule.GetTypes())
			foreach (var field in type.Fields)
				if (field.MDToken.Raw == raw)
					return (type, field);
		return null;
	}

	private (TypeDef Type, PropertyDef Property)? FindPropertyByToken(int? token)
	{
		if (token is null)
			return null;
		var raw = (uint)token.Value;
		foreach (var type in ActiveModule.GetTypes())
			foreach (var prop in type.Properties)
				if (prop.MDToken.Raw == raw)
					return (type, prop);
		return null;
	}

	private (TypeDef Type, EventDef Event)? FindEventByToken(int? token)
	{
		if (token is null)
			return null;
		var raw = (uint)token.Value;
		foreach (var type in ActiveModule.GetTypes())
			foreach (var evt in type.Events)
				if (evt.MDToken.Raw == raw)
					return (type, evt);
		return null;
	}
}
