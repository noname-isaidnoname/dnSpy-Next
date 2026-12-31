using System.Collections.ObjectModel;
using System.Globalization;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>A single editable type name row used by signature editors.</summary>
public sealed class SignatureTypeRowViewModel : ObservableObject
{
	private string _type = "System.Object";
	public string Type
	{
		get => _type;
		set => SetProperty(ref _type, value ?? "");
	}
}

/// <summary>
/// Structured type signature creator/editor (ported from dnSpy.AsmEditor TypeSigCreatorVM).
/// Supports every TypeSig shape: named types, generic vars/mvars, generic instances, function
/// pointers, pointers, byrefs, SZ/multi-dimensional arrays (with sizes and lower bounds),
/// modreq/modopt modifiers and pinned types. The text view uses the same grammar as
/// <see cref="TypeNameParser"/> and stays round-trippable via <see cref="TypeNameFormatter"/>.
/// </summary>
public sealed class TypeSigCreatorViewModel : ObservableObject
{
	private readonly LoadedAssembly _assembly;
	private readonly ModuleDef _module;
	private readonly TypeNameParserContext _context;
	private TypeSig? _typeSig;
	private string _typeText = "";
	private string _leafTypeText = "System.Object";
	private string _genericVariableNumberText = "0";
	private string _arrayRankText = "2";
	private string _arraySizesText = "";
	private string _arrayLowerBoundsText = "";
	private string _error = "";
	private bool _updatingText;

	public TypeSigCreatorViewModel(LoadedAssembly assembly, TypeDef? ownerType = null, MethodDef? ownerMethod = null,
		bool canAddGenericTypeVar = true, bool canAddGenericMethodVar = true, bool allowNull = false, ModuleDef? module = null,
		string title = "Create Type")
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_module = module ?? assembly.Module;
		OwnerType = ownerType;
		OwnerMethod = ownerMethod;
		CanAddGenericTypeVar = canAddGenericTypeVar && ownerType is { GenericParameters.Count: > 0 };
		CanAddGenericMethodVar = canAddGenericMethodVar && ownerMethod is { GenericParameters.Count: > 0 };
		CanAddGenericTypeVarAlways = canAddGenericTypeVar;
		CanAddGenericMethodVarAlways = canAddGenericMethodVar;
		AllowNull = allowNull;
		Title = Localization.T(title);
		_context = new TypeNameParserContext(_module, ownerType, ownerMethod);
		FnPtrSignature = new MethodSigCreatorViewModel(assembly, ownerType, ownerMethod, module: _module);
		ClearCommand = new RelayCommand(Clear, () => TypeSig is not null);
		RemoveLastCommand = new RelayCommand(RemoveLast, () => TypeSig is not null);
		AddPtrCommand = new RelayCommand(() => AddPtr(), () => CanAddNonLeafTypeSig);
		AddByRefCommand = new RelayCommand(() => AddByRef(), () => CanAddNonLeafTypeSig);
		AddSZArrayCommand = new RelayCommand(() => AddSZArray(), () => CanAddNonLeafTypeSig);
		AddArrayCommand = new RelayCommand(() => AddArray(), () => CanAddNonLeafTypeSig);
		AddPinnedCommand = new RelayCommand(() => AddPinned(), () => CanAddNonLeafTypeSig);
		AddGenericVarCommand = new RelayCommand(() => AddGenericVar(), () => CanAddLeafTypeSig && CanAddGenericTypeVar);
		AddGenericMVarCommand = new RelayCommand(() => AddGenericMVar(), () => CanAddLeafTypeSig && CanAddGenericMethodVar);
	}

	public LoadedAssembly Assembly => _assembly;
	public ModuleDef Module => _module;
	public TypeDef? OwnerType { get; }
	public MethodDef? OwnerMethod { get; }
	public string Title { get; }
	public bool AllowNull { get; }
	public bool CanAddGenericTypeVar { get; }
	public bool CanAddGenericMethodVar { get; }
	public bool CanAddGenericTypeVarAlways { get; }
	public bool CanAddGenericMethodVarAlways { get; }
	public MethodSigCreatorViewModel FnPtrSignature { get; }

	public RelayCommand ClearCommand { get; }
	public RelayCommand RemoveLastCommand { get; }
	public RelayCommand AddPtrCommand { get; }
	public RelayCommand AddByRefCommand { get; }
	public RelayCommand AddSZArrayCommand { get; }
	public RelayCommand AddArrayCommand { get; }
	public RelayCommand AddPinnedCommand { get; }
	public RelayCommand AddGenericVarCommand { get; }
	public RelayCommand AddGenericMVarCommand { get; }

	public TypeSig? TypeSig
	{
		get => _typeSig;
		set
		{
			if (ReferenceEquals(_typeSig, value))
				return;
			_typeSig = value;
			_error = "";
			UpdateTextFromSig();
			NotifyStateChanged();
		}
	}

	public string TypeText
	{
		get => _typeText;
		set
		{
			var text = value ?? "";
			if (_typeText == text)
				return;
			_typeText = text;
			OnPropertyChanged();
			if (_updatingText)
				return;
			TryParseText();
			NotifyStateChanged();
		}
	}

	public bool IsValid => TypeSig is not null || AllowNull;
	public bool HasError => !string.IsNullOrEmpty(ErrorMessage) || (!AllowNull && TypeSig is null);
	public string ErrorMessage { get => _error; private set { if (SetProperty(ref _error, value ?? "")) OnPropertyChanged(nameof(HasError)); } }
	public bool CanAddLeafTypeSig => TypeSig is null;
	public bool CanAddNonLeafTypeSig => TypeSig is not null && TypeSig is not PinnedSig;
	public string TypeSigDnlibFullName => TypeSig is null ? "null" : TypeSig.FullName;
	public string TypeSigLanguageFullName => TypeSig is null ? "null" : TypeNameFormatter.FormatEditable(TypeSig);

	public string LeafTypeText { get => _leafTypeText; set => SetProperty(ref _leafTypeText, value ?? ""); }
	public string GenericVariableNumberText { get => _genericVariableNumberText; set { if (SetProperty(ref _genericVariableNumberText, value ?? "")) NotifyStateChanged(); } }
	public string ArrayRankText { get => _arrayRankText; set => SetProperty(ref _arrayRankText, value ?? "2"); }
	public string ArraySizesText { get => _arraySizesText; set => SetProperty(ref _arraySizesText, value ?? ""); }
	public string ArrayLowerBoundsText { get => _arrayLowerBoundsText; set => SetProperty(ref _arrayLowerBoundsText, value ?? ""); }

	/// <summary>Callback used by the dialog view to pick a type name; tests can call the Add methods directly.</summary>
	public Func<string?, bool, Task<string?>>? PickTypeHandler { get; set; }
	public Func<MethodSigCreatorViewModel, Task<bool>>? PickFnPtrHandler { get; set; }
	public Func<IReadOnlyList<string>, string?, Task<IReadOnlyList<string>?>>? PickGenericArgumentsHandler { get; set; }

	private void NotifyStateChanged()
	{
		OnPropertyChanged(nameof(TypeSig));
		OnPropertyChanged(nameof(IsValid));
		OnPropertyChanged(nameof(HasError));
		OnPropertyChanged(nameof(CanAddLeafTypeSig));
		OnPropertyChanged(nameof(CanAddNonLeafTypeSig));
		OnPropertyChanged(nameof(TypeSigDnlibFullName));
		OnPropertyChanged(nameof(TypeSigLanguageFullName));
		ClearCommand?.RaiseCanExecuteChanged();
		RemoveLastCommand?.RaiseCanExecuteChanged();
		AddPtrCommand?.RaiseCanExecuteChanged();
		AddByRefCommand?.RaiseCanExecuteChanged();
		AddSZArrayCommand?.RaiseCanExecuteChanged();
		AddArrayCommand?.RaiseCanExecuteChanged();
		AddPinnedCommand?.RaiseCanExecuteChanged();
		AddGenericVarCommand?.RaiseCanExecuteChanged();
		AddGenericMVarCommand?.RaiseCanExecuteChanged();
	}

	private void UpdateTextFromSig()
	{
		_updatingText = true;
		try
		{
			_typeText = TypeSig is null ? "" : TypeNameFormatter.FormatEditable(TypeSig);
			OnPropertyChanged(nameof(TypeText));
		}
		finally
		{
			_updatingText = false;
		}
	}

	private void TryParseText()
	{
		if (string.IsNullOrWhiteSpace(_typeText))
		{
			if (AllowNull)
			{
				_typeSig = null;
				ErrorMessage = "";
			}
			else
			{
				ErrorMessage = Localization.T("A type signature is required.");
			}
			return;
		}
		try
		{
			var parsed = _context.ParseTypeSig(_typeText, allowVoid: false);
			_typeSig = parsed;
			ErrorMessage = "";
		}
		catch (TypeNameParseException ex)
		{
			ErrorMessage = ex.Message;
		}
	}

	/// <summary>Parses <see cref="TypeText"/> and updates <see cref="TypeSig"/>; returns false on error.</summary>
	public bool TryCommitText()
	{
		TryParseText();
		NotifyStateChanged();
		return string.IsNullOrEmpty(ErrorMessage) && (TypeSig is not null || AllowNull);
	}

	public void Clear()
	{
		TypeSig = null;
	}

	public void RemoveLast()
	{
		if (TypeSig is not null)
			TypeSig = TypeSig.Next;
	}

	public void SetTypeSigText(string text)
	{
		TypeText = text ?? "";
		TryCommitText();
	}

	private bool TryParseLeaf(string? text, out TypeSig sig)
	{
		sig = null!;
		var value = string.IsNullOrWhiteSpace(text) ? LeafTypeText : text;
		if (string.IsNullOrWhiteSpace(value))
		{
			ErrorMessage = Localization.T("A type name is required.");
			return false;
		}
		try
		{
			sig = _context.ParseTypeSig(value, allowVoid: false);
			ErrorMessage = "";
			return true;
		}
		catch (TypeNameParseException ex)
		{
			ErrorMessage = ex.Message;
			return false;
		}
	}

	public bool AddTypeDefOrRef(string? typeName = null)
	{
		if (!CanAddLeafTypeSig)
			return false;
		if (!TryParseLeaf(typeName, out var sig))
			return false;
		TypeSig = sig;
		return true;
	}

	public async Task<bool> AddTypeDefOrRefFromPickerAsync()
	{
		if (PickTypeHandler is null)
			return false;
		var picked = await PickTypeHandler(LeafTypeText, false);
		if (string.IsNullOrWhiteSpace(picked))
			return false;
		LeafTypeText = picked!;
		return AddTypeDefOrRef(picked);
	}

	public bool AddGenericVar()
	{
		if (!CanAddGenericTypeVar || OwnerType is null)
		{
			ErrorMessage = Localization.T("The owner type has no generic parameters.");
			return false;
		}
		if (!uint.TryParse((GenericVariableNumberText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ||
			number >= OwnerType.GenericParameters.Count)
		{
			ErrorMessage = Localization.T("Generic type parameter number is outside the owner type's parameters.");
			return false;
		}
		TypeSig = new GenericVar(number, OwnerType);
		return true;
	}

	public bool AddGenericMVar()
	{
		if (!CanAddGenericMethodVar || OwnerMethod is null)
		{
			ErrorMessage = Localization.T("The owner method has no generic parameters.");
			return false;
		}
		if (!uint.TryParse((GenericVariableNumberText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ||
			number >= OwnerMethod.GenericParameters.Count)
		{
			ErrorMessage = Localization.T("Generic method parameter number is outside the owner method's parameters.");
			return false;
		}
		TypeSig = new GenericMVar(number, OwnerMethod);
		return true;
	}

	public bool AddGenericInst(string? genericTypeName, IEnumerable<string> genericArgumentTypes)
	{
		if (!CanAddLeafTypeSig)
			return false;
		var value = string.IsNullOrWhiteSpace(genericTypeName) ? LeafTypeText : genericTypeName!;
		ITypeDefOrRef tdr;
		try
		{
			tdr = _context.ParseTypeDefOrRef(value);
		}
		catch (TypeNameParseException ex)
		{
			ErrorMessage = ex.Message;
			return false;
		}
		var td = tdr.ResolveTypeDef();
		if (td is null)
		{
			ErrorMessage = string.Format(Localization.T("Could not resolve generic type '{0}'."), value);
			return false;
		}
		if (td.GenericParameters.Count == 0)
		{
			ErrorMessage = string.Format(Localization.T("Type '{0}' is not generic."), td.FullName);
			return false;
		}
		var rawArgs = genericArgumentTypes.ToList();
		if (rawArgs.Count != td.GenericParameters.Count)
		{
			ErrorMessage = string.Format(Localization.T("Type '{0}' requires {1} generic argument(s)."), td.FullName, td.GenericParameters.Count);
			return false;
		}
		var args = new List<TypeSig>();
		foreach (var raw in rawArgs)
		{
			if (!TryParseLeaf(raw, out var argSig))
				return false;
			args.Add(argSig);
		}
		ClassOrValueTypeSig genericType;
		var corLib = _module.CorLibTypes.GetCorLibTypeSig(tdr);
		if (corLib is not null)
		{
			ErrorMessage = Localization.T("Generic type cannot be a primitive corlib type.");
			return false;
		}
		genericType = td.IsValueType ? new ValueTypeSig(tdr) : new ClassSig(tdr);
		TypeSig = new GenericInstSig(genericType, args);
		return true;
	}

	public bool AddFnPtr(MethodSig sig)
	{
		if (sig is null)
		{
			ErrorMessage = Localization.T("Method signature is required.");
			return false;
		}
		TypeSig = new FnPtrSig(sig);
		return true;
	}

	public bool AddPtr()
	{
		if (!CanAddNonLeafTypeSig)
			return false;
		TypeSig = new PtrSig(TypeSig!);
		return true;
	}

	public bool AddByRef()
	{
		if (!CanAddNonLeafTypeSig)
			return false;
		TypeSig = new ByRefSig(TypeSig!);
		return true;
	}

	public bool AddSZArray()
	{
		if (!CanAddNonLeafTypeSig)
			return false;
		TypeSig = new SZArraySig(TypeSig!);
		return true;
	}

	public bool AddPinned()
	{
		if (!CanAddNonLeafTypeSig)
			return false;
		TypeSig = new PinnedSig(TypeSig!);
		return true;
	}

	public bool AddArray()
	{
		if (!CanAddNonLeafTypeSig)
			return false;
		if (!uint.TryParse((ArrayRankText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rank) || rank == 0 || rank > 64)
		{
			ErrorMessage = Localization.T("Array rank must be between 1 and 64.");
			return false;
		}
		if (!TryParseUIntList(ArraySizesText, out var sizes, out var sizeError))
		{
			ErrorMessage = sizeError!;
			return false;
		}
		if (!TryParseIntList(ArrayLowerBoundsText, out var lower, out var lowerError))
		{
			ErrorMessage = lowerError!;
			return false;
		}
		if (sizes.Count > rank || lower.Count > rank)
		{
			ErrorMessage = Localization.T("Array sizes/lower bounds cannot have more entries than the array rank.");
			return false;
		}
		var sig = new ArraySig(TypeSig!, rank);
		foreach (var s in sizes)
			sig.Sizes.Add(s);
		foreach (var lb in lower)
			sig.LowerBounds.Add(lb);
		TypeSig = sig;
		return true;
	}

	private static bool TryParseUIntList(string? text, out List<uint> list, out string? error)
	{
		list = new List<uint>();
		error = null;
		var trimmed = (text ?? "").Trim();
		if (trimmed.Length == 0)
			return true;
		foreach (var part in trimmed.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
		{
			if (!uint.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
			{
				error = string.Format(Localization.T("Invalid array size '{0}'."), part.Trim());
				return false;
			}
			list.Add(value);
		}
		return true;
	}

	private static bool TryParseIntList(string? text, out List<int> list, out string? error)
	{
		list = new List<int>();
		error = null;
		var trimmed = (text ?? "").Trim();
		if (trimmed.Length == 0)
			return true;
		foreach (var part in trimmed.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
		{
			if (!int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
			{
				error = string.Format(Localization.T("Invalid array lower bound '{0}'."), part.Trim());
				return false;
			}
			list.Add(value);
		}
		return true;
	}

	public bool AddModReq(string? modifierType)
	{
		if (TypeSig is null)
			return false;
		if (!TryParseLeaf(modifierType, out var modSig))
			return false;
		TypeSig = new CModReqdSig(ToTypeDefOrRef(modSig), TypeSig);
		return true;
	}

	public bool AddModOpt(string? modifierType)
	{
		if (TypeSig is null)
			return false;
		if (!TryParseLeaf(modifierType, out var modSig))
			return false;
		TypeSig = new CModOptSig(ToTypeDefOrRef(modSig), TypeSig);
		return true;
	}

	private ITypeDefOrRef ToTypeDefOrRef(TypeSig sig)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is TypeDefOrRefSig tdr)
			return tdr.TypeDefOrRef;
		return new TypeSpecUser(sig);
	}
}

/// <summary>Structured method/property signature creator (ported from dnSpy.AsmEditor MethodSigCreatorVM).</summary>
public sealed class MethodSigCreatorViewModel : ObservableObject
{
	private static readonly IReadOnlyList<string> CallingConventionNames = new[]
	{
		"Default", "C", "StdCall", "ThisCall", "FastCall", "VarArg", "Unmanaged", "NativeVarArg",
	};
	private static readonly CallingConvention[] CallingConventionValues =
	{
		CallingConvention.Default, CallingConvention.C, CallingConvention.StdCall, CallingConvention.ThisCall,
		CallingConvention.FastCall, CallingConvention.VarArg, CallingConvention.Unmanaged, CallingConvention.NativeVarArg,
	};

	private readonly LoadedAssembly _assembly;
	private readonly ModuleDef _module;
	private readonly TypeNameParserContext _context;
	private readonly bool _isProperty;
	private int _callingConventionIndex;
	private bool _isGeneric;
	private string _genericParameterCountText = "0";
	private bool _hasThis;
	private bool _explicitThis;
	private string _returnTypeText = "System.Void";
	private string _error = "";

	public MethodSigCreatorViewModel(LoadedAssembly assembly, TypeDef? ownerType = null, MethodDef? ownerMethod = null,
		bool isProperty = false, ModuleDef? module = null)
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_module = module ?? assembly.Module;
		_isProperty = isProperty;
		OwnerType = ownerType;
		OwnerMethod = ownerMethod;
		_context = new TypeNameParserContext(_module, ownerType, ownerMethod);
	}

	public TypeDef? OwnerType { get; }
	public MethodDef? OwnerMethod { get; }
	public bool IsPropertySig => _isProperty;
	public bool IsMethodSig => !_isProperty;
	public IReadOnlyList<string> CallingConventionItems => CallingConventionNames;
	public ObservableCollection<SignatureTypeRowViewModel> Parameters { get; } = new();
	public ObservableCollection<SignatureTypeRowViewModel> SentinelParameters { get; } = new();
	public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

	public int CallingConventionIndex
	{
		get => _callingConventionIndex;
		set => SetProperty(ref _callingConventionIndex, Math.Clamp(value, 0, CallingConventionValues.Length - 1));
	}
	public CallingConvention CallingConvention => CallingConventionValues[CallingConventionIndex];
	public bool IsGeneric { get => _isGeneric; set => SetProperty(ref _isGeneric, value); }
	public string GenericParameterCountText { get => _genericParameterCountText; set => SetProperty(ref _genericParameterCountText, value ?? "0"); }
	public bool HasThis { get => _hasThis; set => SetProperty(ref _hasThis, value); }
	public bool ExplicitThis { get => _explicitThis; set => SetProperty(ref _explicitThis, value); }
	public string ReturnTypeText { get => _returnTypeText; set { if (SetProperty(ref _returnTypeText, value ?? "")) ErrorMessage = ""; } }
	public string ErrorMessage { get => _error; private set { if (SetProperty(ref _error, value ?? "")) OnPropertyChanged(nameof(HasError)); } }

	public string SignatureFullName
	{
		get
		{
			try
			{
				if (TryBuildMethodSig(out var sig, out _))
					return sig is null ? "null" : (IsPropertySig ? "property " : "") + BuildDisplay(sig);
			}
			catch
			{
			}
			return "???";
		}
	}

	public void AddParameter() => Parameters.Add(new SignatureTypeRowViewModel { Type = "System.Int32" });
	public void RemoveParameter(SignatureTypeRowViewModel row) => Parameters.Remove(row);
	public void AddSentinelParameter() => SentinelParameters.Add(new SignatureTypeRowViewModel { Type = "System.Int32" });
	public void RemoveSentinelParameter(SignatureTypeRowViewModel row) => SentinelParameters.Remove(row);

	private static string BuildDisplay(MethodSig sig)
	{
		var all = new List<string>();
		if (sig.ParamsAfterSentinel is { Count: > 0 })
		{
			all.AddRange(sig.Params.Select(p => TypeNameFormatter.FormatEditable(p)));
			all.Add("...");
			all.AddRange(sig.ParamsAfterSentinel.Select(p => TypeNameFormatter.FormatEditable(p)));
		}
		else
		{
			all.AddRange(sig.Params.Select(p => TypeNameFormatter.FormatEditable(p)));
		}
		return $"{TypeNameFormatter.FormatEditable(sig.RetType)} ({string.Join(", ", all)})";
	}

	private void NotifyChanged() => OnPropertyChanged(nameof(SignatureFullName));

	public bool TryBuildMethodSig(out MethodSig sig, out string error)
	{
		sig = null!;
		error = "";
		TypeSig ret;
		try
		{
			ret = _context.ParseTypeSig(ReturnTypeText, allowVoid: true);
		}
		catch (TypeNameParseException ex)
		{
			error = string.Format(Localization.T("Return type: {0}"), ex.Message);
			ErrorMessage = error;
			return false;
		}
		if (!uint.TryParse((GenericParameterCountText ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var genCount) || genCount > 0xFFFF)
		{
			error = Localization.T("Generic parameter count must be an unsigned integer.");
			ErrorMessage = error;
			return false;
		}
		var conv = IsPropertySig ? CallingConvention.Property : CallingConvention;
		if (IsPropertySig)
			conv = CallingConvention.Property;
		else
			conv = CallingConvention & CallingConvention.Mask;
		if (IsGeneric || genCount > 0)
			conv |= CallingConvention.Generic;
		if (HasThis)
			conv |= CallingConvention.HasThis;
		if (ExplicitThis)
		{
			if (!HasThis)
			{
				error = Localization.T("ExplicitThis requires HasThis.");
				ErrorMessage = error;
				return false;
			}
			conv |= CallingConvention.ExplicitThis;
		}
		MethodBaseSig msig = IsPropertySig ? new PropertySig(HasThis) : new MethodSig(conv);
		if (msig is PropertySig)
			msig.CallingConvention = (HasThis ? CallingConvention.HasThis : 0) | CallingConvention.Property;
		else
			msig.CallingConvention = conv;
		msig.RetType = ret;
		msig.GenParamCount = genCount;
		foreach (var row in Parameters)
		{
			try
			{
				msig.Params.Add(_context.ParseTypeSig(row.Type, allowVoid: false));
			}
			catch (TypeNameParseException ex)
			{
				error = string.Format(Localization.T("Parameter type: {0}"), ex.Message);
				ErrorMessage = error;
				return false;
			}
		}
		if (SentinelParameters.Count > 0)
		{
			msig.ParamsAfterSentinel = new List<TypeSig>();
			foreach (var row in SentinelParameters)
			{
				try
				{
					msig.ParamsAfterSentinel.Add(_context.ParseTypeSig(row.Type, allowVoid: false));
				}
				catch (TypeNameParseException ex)
				{
					error = string.Format(Localization.T("Sentinel parameter type: {0}"), ex.Message);
					ErrorMessage = error;
					return false;
				}
			}
		}
		if (msig is MethodSig methodSig)
		{
			sig = methodSig;
		}
		else
		{
			var copy = new MethodSig(msig.CallingConvention)
			{
				RetType = msig.RetType,
				GenParamCount = msig.GenParamCount,
			};
			foreach (var p in msig.Params)
				copy.Params.Add(p);
			if (msig.ParamsAfterSentinel is not null)
				copy.ParamsAfterSentinel = new List<TypeSig>(msig.ParamsAfterSentinel);
			sig = copy;
		}
		ErrorMessage = "";
		NotifyChanged();
		return true;
	}

	public void LoadFrom(MethodBaseSig? sig)
	{
		try
		{
			Parameters.Clear();
			SentinelParameters.Clear();
			if (sig is null)
			{
				CallingConventionIndex = 0;
				IsGeneric = false;
				GenericParameterCountText = "0";
				HasThis = false;
				ExplicitThis = false;
				ReturnTypeText = "System.Void";
				return;
			}
			var conv = sig.CallingConvention;
			var baseConv = conv & CallingConvention.Mask;
			if (IsPropertySig)
				baseConv = CallingConvention.Default;
			var idx = Array.IndexOf(CallingConventionValues, baseConv);
			CallingConventionIndex = idx < 0 ? 0 : idx;
			IsGeneric = (conv & CallingConvention.Generic) != 0 || sig.GenParamCount > 0;
			GenericParameterCountText = sig.GenParamCount.ToString(CultureInfo.InvariantCulture);
			HasThis = sig.HasThis;
			ExplicitThis = (conv & CallingConvention.ExplicitThis) != 0;
			ReturnTypeText = TypeNameFormatter.FormatEditable(sig.RetType);
			foreach (var p in sig.Params)
				Parameters.Add(new SignatureTypeRowViewModel { Type = TypeNameFormatter.FormatEditable(p) });
			if (sig.ParamsAfterSentinel is not null)
				foreach (var p in sig.ParamsAfterSentinel)
					SentinelParameters.Add(new SignatureTypeRowViewModel { Type = TypeNameFormatter.FormatEditable(p) });
		}
		finally
		{
		}
		NotifyChanged();
	}
}

/// <summary>MemberRef creation/editing model (fmr. DnlibDialogs MemberRefVM).</summary>
public sealed class MemberRefEditorViewModel : ObservableObject
{
	private readonly LoadedAssembly _assembly;
	private readonly TypeNameParserContext _context;
	private readonly uint? _existingToken;
	private string _parentTypeText = "System.Object";
	private string _name = "Member";
	private bool _isField;
	private string _fieldTypeText = "System.Int32";
	private string _returnTypeText = "System.Void";
	private int _callingConventionIndex;
	private bool _hasThis = true;
	private bool _explicitThis;
	private bool _isGeneric;
	private string _genericParameterCountText = "0";
	private string _sentinelParameterIndexText = "";
	private string _error = "";

	public MemberRefEditorViewModel(LoadedAssembly assembly, MemberRefEditOptions? options = null, ModuleDef? module = null)
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_context = new TypeNameParserContext(module ?? assembly.Module);
		options ??= new MemberRefEditOptions();
		_existingToken = options.ExistingToken;
		ParentTypeText = options.ParentType;
		Name = options.Name;
		IsField = options.IsField;
		FieldTypeText = options.FieldType;
		ReturnTypeText = options.ReturnType;
		var conv = options.CallingConvention ?? CallingConvention.Default;
		CallingConventionIndex = CallingConventionValues.ToList().IndexOf(conv & CallingConvention.Mask);
		if (CallingConventionIndex < 0)
			CallingConventionIndex = 0;
		HasThis = options.HasThis;
		ExplicitThis = options.ExplicitThis;
		IsGeneric = options.GenericFlag ?? (options.GenericParameterCount > 0);
		GenericParameterCountText = options.GenericParameterCount.ToString(CultureInfo.InvariantCulture);
		SentinelParameterIndexText = options.SentinelParameterIndex?.ToString(CultureInfo.InvariantCulture) ?? "";
		foreach (var p in options.ParameterTypes)
			Parameters.Add(new SignatureTypeRowViewModel { Type = p });
		foreach (var p in options.ParameterTypesAfterSentinel)
			ParameterTypesAfterSentinel.Add(new SignatureTypeRowViewModel { Type = p });
		CustomAttributes = new ObservableCollection<CustomAttributeRowViewModel>();
	}

	public static IReadOnlyList<string> CallingConventionNames { get; } = new[]
	{
		"Default", "C", "StdCall", "ThisCall", "FastCall", "VarArg", "Unmanaged", "NativeVarArg",
	};
	public static CallingConvention[] CallingConventionValues { get; } = new[]
	{
		CallingConvention.Default, CallingConvention.C, CallingConvention.StdCall, CallingConvention.ThisCall,
		CallingConvention.FastCall, CallingConvention.VarArg, CallingConvention.Unmanaged, CallingConvention.NativeVarArg,
	};
	public uint? ExistingToken => _existingToken;
	public string ParentTypeText { get => _parentTypeText; set => SetProperty(ref _parentTypeText, value ?? ""); }
	public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }
	public bool IsField { get => _isField; set { if (SetProperty(ref _isField, value)) OnPropertyChanged(nameof(IsMethod)); } }
	public bool IsMethod => !IsField;
	public string FieldTypeText { get => _fieldTypeText; set => SetProperty(ref _fieldTypeText, value ?? ""); }
	public string ReturnTypeText { get => _returnTypeText; set => SetProperty(ref _returnTypeText, value ?? ""); }
	public int CallingConventionIndex { get => _callingConventionIndex; set => SetProperty(ref _callingConventionIndex, Math.Clamp(value, 0, CallingConventionValues.Length - 1)); }
	public bool HasThis { get => _hasThis; set => SetProperty(ref _hasThis, value); }
	public bool ExplicitThis { get => _explicitThis; set => SetProperty(ref _explicitThis, value); }
	public bool IsGeneric { get => _isGeneric; set => SetProperty(ref _isGeneric, value); }
	public string GenericParameterCountText { get => _genericParameterCountText; set => SetProperty(ref _genericParameterCountText, value ?? "0"); }
	public string SentinelParameterIndexText { get => _sentinelParameterIndexText; set => SetProperty(ref _sentinelParameterIndexText, value ?? ""); }
	public string ErrorMessage { get => _error; private set { if (SetProperty(ref _error, value ?? "")) OnPropertyChanged(nameof(HasError)); } }
	public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
	public ObservableCollection<SignatureTypeRowViewModel> Parameters { get; } = new();
	public ObservableCollection<SignatureTypeRowViewModel> ParameterTypesAfterSentinel { get; } = new();
	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; }

	public void AddParameter() => Parameters.Add(new SignatureTypeRowViewModel { Type = "System.Int32" });
	public void RemoveParameter(SignatureTypeRowViewModel row) => Parameters.Remove(row);
	public void AddSentinelParameter() => ParameterTypesAfterSentinel.Add(new SignatureTypeRowViewModel { Type = "System.Int32" });
	public void RemoveSentinelParameter(SignatureTypeRowViewModel row) => ParameterTypesAfterSentinel.Remove(row);
	public void AddCustomAttribute() => CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });
	public void RemoveCustomAttribute(CustomAttributeRowViewModel row) => CustomAttributes.Remove(row);

	public bool TryBuildOptions(out MemberRefEditOptions options, out string error)
	{
		options = new MemberRefEditOptions();
		error = "";
		try
		{
			_context.ParseTypeDefOrRef(ParentTypeText);
		}
		catch (TypeNameParseException ex)
		{
			error = string.Format(Localization.T("Parent type: {0}"), ex.Message);
			ErrorMessage = error;
			return false;
		}
		var name = (Name ?? "").Trim();
		if (name.Length == 0)
		{
			error = Localization.T("MemberRef name cannot be empty.");
			ErrorMessage = error;
			return false;
		}
		try
		{
			if (IsField)
				_context.ParseTypeSig(FieldTypeText, allowVoid: false);
			else
			{
				_context.ParseTypeSig(ReturnTypeText, allowVoid: true);
				foreach (var p in Parameters)
					_context.ParseTypeSig(p.Type, allowVoid: false);
				foreach (var p in ParameterTypesAfterSentinel)
					_context.ParseTypeSig(p.Type, allowVoid: false);
			}
		}
		catch (TypeNameParseException ex)
		{
			error = ex.Message;
			ErrorMessage = error;
			return false;
		}
		if (!uint.TryParse((GenericParameterCountText ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var genCount) || genCount > 0xFFFF)
		{
			error = Localization.T("Generic parameter count must be an unsigned integer.");
			ErrorMessage = error;
			return false;
		}
		int? sentinel = null;
		if (!string.IsNullOrWhiteSpace(SentinelParameterIndexText))
		{
			if (!int.TryParse(SentinelParameterIndexText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0 || s > Parameters.Count)
			{
				error = Localization.T("Sentinel parameter index is outside the parameter list.");
				ErrorMessage = error;
				return false;
			}
			sentinel = s;
		}
		if (ExplicitThis && !HasThis)
		{
			error = Localization.T("ExplicitThis requires HasThis.");
			ErrorMessage = error;
			return false;
		}
		options = new MemberRefEditOptions
		{
			ExistingToken = _existingToken,
			ParentType = ParentTypeText,
			Name = name,
			IsField = IsField,
			FieldType = FieldTypeText,
			ReturnType = ReturnTypeText,
			ParameterTypes = Parameters.Select(p => p.Type).ToList(),
			ParameterTypesAfterSentinel = ParameterTypesAfterSentinel.Select(p => p.Type).ToList(),
			CallingConvention = CallingConventionValues[CallingConventionIndex],
			HasThis = HasThis,
			ExplicitThis = ExplicitThis,
			GenericFlag = IsGeneric || genCount > 0,
			GenericParameterCount = genCount,
			SentinelParameterIndex = sentinel,
			CustomAttributes = CustomAttributes.Count > 0
				? CustomAttributes.Select(r => r.BuildOptions()).ToList()
				: (_existingToken is null ? new List<CustomAttributeOptions>() : null),
		};
		ErrorMessage = "";
		return true;
	}
}

/// <summary>MethodSpec creation/editing model (fmr. DnlibDialogs MethodSpecVM).</summary>
public sealed class MethodSpecEditorViewModel : ObservableObject
{
	private readonly LoadedAssembly _assembly;
	private readonly uint? _existingToken;
	private readonly TypeNameParserContext _context;
	private string _methodTokenText = "";
	private string _error = "";

	public MethodSpecEditorViewModel(LoadedAssembly assembly, MethodSpecEditOptions? options = null, ModuleDef? module = null)
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_context = new TypeNameParserContext(module ?? assembly.Module);
		options ??= new MethodSpecEditOptions();
		_existingToken = options.ExistingToken;
		_methodTokenText = options.MethodToken == 0 ? "" : $"0x{options.MethodToken:X8}";
		foreach (var arg in options.GenericArguments)
			GenericArguments.Add(new SignatureTypeRowViewModel { Type = arg });
		CustomAttributes = new ObservableCollection<CustomAttributeRowViewModel>();
	}

	public uint? ExistingToken => _existingToken;
	public string MethodTokenText { get => _methodTokenText; set => SetProperty(ref _methodTokenText, value ?? ""); }
	public ObservableCollection<SignatureTypeRowViewModel> GenericArguments { get; } = new();
	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; }
	public string ErrorMessage { get => _error; private set { if (SetProperty(ref _error, value ?? "")) OnPropertyChanged(nameof(HasError)); } }
	public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

	public void AddGenericArgument() => GenericArguments.Add(new SignatureTypeRowViewModel { Type = "System.Object" });
	public void RemoveGenericArgument(SignatureTypeRowViewModel row) => GenericArguments.Remove(row);
	public void AddCustomAttribute() => CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });
	public void RemoveCustomAttribute(CustomAttributeRowViewModel row) => CustomAttributes.Remove(row);

	public bool TryBuildOptions(out MethodSpecEditOptions options, out string error)
	{
		options = new MethodSpecEditOptions();
		error = "";
		var text = (MethodTokenText ?? "").Trim();
		uint token;
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			if (!uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out token))
			{
				error = Localization.T("Method token must be hexadecimal (0x06000001) or decimal.");
				ErrorMessage = error;
				return false;
			}
		}
		else if (!uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out token))
		{
			error = Localization.T("Method token is required.");
			ErrorMessage = error;
			return false;
		}
		var resolved = _assembly.Module.ResolveToken((int)token);
		var methodSig = resolved switch
		{
			MethodDef md => md.MethodSig,
			MemberRef mr => mr.MethodSig,
			MethodSpec ms => ms.Method.MethodSig,
			_ => null,
		};
		if (resolved is null || methodSig is null)
		{
			error = string.Format(Localization.T("Token 0x{0} is not a method or MemberRef."), token.ToString("X8", CultureInfo.InvariantCulture));
			ErrorMessage = error;
			return false;
		}
		foreach (var arg in GenericArguments)
		{
			try
			{
				_context.ParseTypeSig(arg.Type, allowVoid: false);
			}
			catch (TypeNameParseException ex)
			{
				error = string.Format(Localization.T("Generic argument: {0}"), ex.Message);
				ErrorMessage = error;
				return false;
			}
		}
		if (methodSig.GenParamCount > 0 && GenericArguments.Count != methodSig.GenParamCount)
		{
			error = string.Format(Localization.T("Method expects {0} generic argument(s)."), methodSig.GenParamCount);
			ErrorMessage = error;
			return false;
		}
		if (GenericArguments.Count == 0)
		{
			error = Localization.T("At least one generic argument is required.");
			ErrorMessage = error;
			return false;
		}
		options = new MethodSpecEditOptions
		{
			ExistingToken = _existingToken,
			MethodToken = token,
			GenericArguments = GenericArguments.Select(a => a.Type).ToList(),
			CustomAttributes = CustomAttributes.Count > 0
				? CustomAttributes.Select(r => r.BuildOptions()).ToList()
				: (_existingToken is null ? new List<CustomAttributeOptions>() : null),
		};
		ErrorMessage = "";
		return true;
	}
}

/// <summary>TypeSpec creation/editing model reusing the full type signature editor.</summary>
public sealed class TypeSpecEditorViewModel : ObservableObject
{
	private readonly LoadedAssembly _assembly;
	private readonly uint? _existingToken;
	private string _signatureText = "";

	public TypeSpecEditorViewModel(LoadedAssembly assembly, TypeSpecEditOptions? options = null, ModuleDef? module = null, TypeDef? ownerType = null, MethodDef? ownerMethod = null)
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		options ??= new TypeSpecEditOptions();
		_existingToken = options.ExistingToken;
		TypeSigEditor = new TypeSigCreatorViewModel(assembly, ownerType, ownerMethod, module: module, title: Localization.T("Create TypeSpec"))
		{
			TypeText = options.Signature,
		};
		_signatureText = TypeSigEditor.TypeText;
	}

	public uint? ExistingToken => _existingToken;
	public TypeSigCreatorViewModel TypeSigEditor { get; }
	public string SignatureText
	{
		get => _signatureText;
		set
		{
			_signatureText = value ?? "";
			TypeSigEditor.TypeText = _signatureText;
			OnPropertyChanged();
		}
	}
	public bool HasError => TypeSigEditor.HasError;
	public string ErrorMessage => TypeSigEditor.ErrorMessage;

	public bool TryBuildOptions(out TypeSpecEditOptions options, out string error)
	{
		if (!TypeSigEditor.TryCommitText())
		{
			error = TypeSigEditor.ErrorMessage;
			options = new TypeSpecEditOptions();
			return false;
		}
		error = "";
		options = new TypeSpecEditOptions
		{
			ExistingToken = _existingToken,
			Signature = TypeNameFormatter.FormatEditable(TypeSigEditor.TypeSig),
		};
		return true;
	}
}
