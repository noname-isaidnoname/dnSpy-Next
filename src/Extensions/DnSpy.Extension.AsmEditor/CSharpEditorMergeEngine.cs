using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Merges a Roslyn-compiled module into a loaded dnlib module in place. Existing types and members
/// are matched and updated in place (preserving their metadata tokens); new members, nested types
/// and top-level types (for Add Class) are created from the compiled metadata. References from the
/// compiled module to the target assembly are redirected to target definitions rather than creating
/// self-referencing assembly references.
/// </summary>
internal sealed partial class CSharpEditorMergeEngine
{
	private const string AsyncStateMachineAttributeName = "System.Runtime.CompilerServices.AsyncStateMachineAttribute";
	private const string IteratorStateMachineAttributeName = "System.Runtime.CompilerServices.IteratorStateMachineAttribute";
	private const string AsyncIteratorStateMachineAttributeName = "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute";

	private static readonly string[] AlwaysReplaceAttributeTypes =
	[
		AsyncStateMachineAttributeName,
		IteratorStateMachineAttributeName,
		AsyncIteratorStateMachineAttributeName,
		"System.Runtime.CompilerServices.NullableAttribute",
		"System.Runtime.CompilerServices.NullableContextAttribute",
		"System.Runtime.CompilerServices.NullablePublicOnlyAttribute",
	];

	private readonly ModuleDef _targetModule;
	private readonly ModuleDef _sourceModule;
	private readonly string _targetAssemblyName;
	private readonly string _sourceAssemblyName;
	private readonly Importer _importer;
	private readonly MergeMapper _mapper;

	private readonly Dictionary<TypeDef, TypeDef> _sourceTypeToTarget = new();
	private readonly Dictionary<MethodDef, MethodDef> _sourceMethodToTarget = new();
	private readonly Dictionary<FieldDef, FieldDef> _sourceFieldToTarget = new();
	private readonly Dictionary<PropertyDef, PropertyDef> _sourcePropertyToTarget = new();
	private readonly Dictionary<EventDef, EventDef> _sourceEventToTarget = new();
	private readonly Dictionary<string, TypeDef> _targetTypesByName = new(StringComparer.Ordinal);
	private readonly Dictionary<string, TypeDef> _sourceTypesByName = new(StringComparer.Ordinal);
	private readonly List<TypePair> _typePairs = new();
	private readonly HashSet<TypeDef> _visitedSourceTypes = new();
	private readonly List<TypeDef> _pendingDeletedNestedTypes = new();
	private readonly HashSet<MethodDef> _deletedMethods = new();
	private readonly HashSet<FieldDef> _deletedFields = new();
	private readonly HashSet<PropertyDef> _deletedProperties = new();
	private readonly HashSet<EventDef> _deletedEvents = new();
	private readonly HashSet<TypeDef> _deletedTypes = new();
	private bool _rowsRemoved;

	private sealed record TypePair(TypeDef Source, TypeDef Target, bool ReplaceMembers, bool AllowMemberDeletion);

	public CSharpEditorMergeEngine(ModuleDef targetModule, ModuleDef sourceModule)
	{
		_targetModule = targetModule ?? throw new ArgumentNullException(nameof(targetModule));
		_sourceModule = sourceModule ?? throw new ArgumentNullException(nameof(sourceModule));
		_targetAssemblyName = targetModule.Assembly?.Name?.String ?? targetModule.Name?.String ?? "";
		_sourceAssemblyName = sourceModule.Assembly?.Name?.String ?? sourceModule.Name?.String ?? "";
		_mapper = new MergeMapper(this);

		foreach (var type in targetModule.GetTypes())
		{
			var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
			if (!string.IsNullOrEmpty(fullName) && !_targetTypesByName.ContainsKey(fullName))
				_targetTypesByName.Add(fullName, type);
		}
		foreach (var type in sourceModule.GetTypes())
		{
			var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
			if (!string.IsNullOrEmpty(fullName) && !_sourceTypesByName.ContainsKey(fullName))
				_sourceTypesByName.Add(fullName, type);
		}

		var options = ImporterOptions.TryToUseTypeDefs | ImporterOptions.TryToUseMethodDefs |
			ImporterOptions.TryToUseFieldDefs | ImporterOptions.TryToUseExistingAssemblyRefs;
		_importer = new Importer(_targetModule, options, default, _mapper);
	}

	/// <summary>Replaces/updates an existing target type with the compiled type of the same name.</summary>
	public void MergeTypeEdit(string targetTypeFullName)
	{
		if (!_targetTypesByName.TryGetValue(targetTypeFullName, out var targetRoot))
			throw new InvalidOperationException($"Target type '{targetTypeFullName}' was not found in module '{_targetModule.Name}'.");

		// Decompiling a nested type with the decompiler API produces its containing top-level type.
		// When the compiled module declares that same containing type, merge the envelope so nested
		// edits work while preserving both the outer and nested type/member tokens.
		if (targetRoot.DeclaringType is not null)
		{
			var targetTop = targetRoot;
			while (targetTop.DeclaringType is not null)
				targetTop = targetTop.DeclaringType;
			var targetTopFullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(targetTop);
			if (_sourceTypesByName.TryGetValue(targetTopFullName, out var sourceTop) && sourceTop.DeclaringType is null)
			{
				targetRoot = targetTop;
				targetTypeFullName = targetTopFullName;
			}
		}

		TypeDef? sourceRoot = null;
		if (_sourceTypesByName.TryGetValue(targetTypeFullName, out var exactSource))
			sourceRoot = exactSource;
		if (sourceRoot is null || sourceRoot.DeclaringType is not null)
		{
			// Editing a nested type can decompile as a standalone top-level type in the source text.
			var simpleName = targetRoot.Name?.String ?? "";
			var candidates = new List<TypeDef>();
			foreach (var top in _sourceModule.Types)
			{
				if (CSharpEditorMetadataHelpers.IsGlobalModuleType(top))
					continue;
				if (string.Equals(top.Name?.String, simpleName, StringComparison.Ordinal) && top.DeclaringType is null)
					candidates.Add(top);
			}
			if (candidates.Count == 1)
				sourceRoot = candidates[0];
		}
		if (sourceRoot is null)
			throw new InvalidOperationException($"Compiled output does not contain type '{targetTypeFullName}'.");

		RegisterTypePair(sourceRoot, targetRoot, replaceMembers: false, isRoot: true, allowMemberDeletion: true);

		foreach (var sourceTop in _sourceModule.Types)
		{
			if (CSharpEditorMetadataHelpers.IsGlobalModuleType(sourceTop))
				continue;
			if (ReferenceEquals(sourceTop, sourceRoot))
				continue;
			var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(sourceTop);
			if (CSharpEditorMetadataHelpers.IsCompilerInjectedTopLevelType(sourceTop))
			{
				if (_targetTypesByName.TryGetValue(fullName, out var existing))
				{
					RegisterTypePair(sourceTop, existing, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
				}
				else
				{
					var created = CreateTopLevelType(sourceTop);
					RegisterTypePair(sourceTop, created, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
				}
			}
			else
			{
				if (_targetTypesByName.TryGetValue(fullName, out _))
					throw new InvalidOperationException($"Type '{fullName}' already exists in assembly '{_targetAssemblyName}'.");
				var created = CreateTopLevelType(sourceTop);
				RegisterTypePair(sourceTop, created, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
			}
		}

		PrepareHierarchyAndMemberShells();
		FillAllTypes();
		RemoveUnreferencedStaleGeneratedNestedTypes();
		SanitizeDeletedReferences();
		CompactMetadataRowsIfNeeded();
		AssignNewRowIds();
	}

	/// <summary>Adds every user top-level type declared in the compiled module to the target module.</summary>
	public void MergeAddTypes()
	{
		foreach (var sourceTop in _sourceModule.Types)
		{
			if (CSharpEditorMetadataHelpers.IsGlobalModuleType(sourceTop))
				continue;
			var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(sourceTop);
			if (CSharpEditorMetadataHelpers.IsCompilerInjectedTopLevelType(sourceTop))
			{
				if (_targetTypesByName.TryGetValue(fullName, out var existing))
				{
					RegisterTypePair(sourceTop, existing, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
				}
				else
				{
					var created = CreateTopLevelType(sourceTop);
					RegisterTypePair(sourceTop, created, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
				}
			}
			else
			{
				if (_targetTypesByName.TryGetValue(fullName, out _))
					throw new InvalidOperationException($"Type '{fullName}' already exists in assembly '{_targetAssemblyName}'.");
				var created = CreateTopLevelType(sourceTop);
				RegisterTypePair(sourceTop, created, replaceMembers: false, isRoot: false, allowMemberDeletion: false);
			}
		}

		if (_typePairs.Count == 0)
			throw new InvalidOperationException("Compiled output does not declare any types.");

		PrepareHierarchyAndMemberShells();
		FillAllTypes();
		RemoveUnreferencedStaleGeneratedNestedTypes();
		SanitizeDeletedReferences();
		CompactMetadataRowsIfNeeded();
		AssignNewRowIds();
	}

	private static bool IsInsideAny(TypeDef type, HashSet<TypeDef> set)
	{
		for (var current = type; current is not null; current = current.DeclaringType)
		{
			if (set.Contains(current))
				return true;
		}
		return false;
	}

	private void CollectStaleGeneratedNestedTypes(TypeDef targetType, HashSet<TypeDef> mappedTargets, HashSet<TypeDef> candidates)
	{
		foreach (var nested in targetType.NestedTypes)
		{
			if (!mappedTargets.Contains(nested) && CSharpEditorMetadataHelpers.IsCompilerGeneratedName(nested.Name?.String))
			{
				CollectCandidateRecursive(nested, candidates);
			}
			else
			{
				CollectStaleGeneratedNestedTypes(nested, mappedTargets, candidates);
			}
		}
	}

	private static void CollectCandidateRecursive(TypeDef type, HashSet<TypeDef> candidates)
	{
		if (!candidates.Add(type))
			return;
		foreach (var nested in type.NestedTypes)
			CollectCandidateRecursive(nested, candidates);
	}

	private bool TypeReferencesAny(TypeDef type, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		var found = false;
		if (TypeDefOrRefReferencesAny(type.BaseType, candidates, keeping))
			return true;
		foreach (var iface in type.Interfaces)
		{
			found |= TypeDefOrRefReferencesAny(iface.Interface, candidates, keeping);
			found |= CustomAttributesReferenceAny(iface.CustomAttributes, candidates, keeping);
		}
		found |= GenericParamsReferenceAny(type.GenericParameters, candidates, keeping);
		found |= CustomAttributesReferenceAny(type.CustomAttributes, candidates, keeping);
		if (found)
			return true;

		foreach (var field in type.Fields)
		{
			if (TypeSigReferencesAny(field.FieldType, candidates, keeping))
				return true;
			if (CustomAttributesReferenceAny(field.CustomAttributes, candidates, keeping))
				return true;
		}
		foreach (var property in type.Properties)
		{
			if (SigReferencesAny(property.PropertySig, candidates, keeping))
				return true;
			if (CustomAttributesReferenceAny(property.CustomAttributes, candidates, keeping))
				return true;
		}
		foreach (var evt in type.Events)
		{
			if (TypeDefOrRefReferencesAny(evt.EventType, candidates, keeping))
				return true;
			if (CustomAttributesReferenceAny(evt.CustomAttributes, candidates, keeping))
				return true;
		}
		foreach (var method in type.Methods)
		{
			if (SigReferencesAny(method.MethodSig, candidates, keeping))
				return true;
			if (GenericParamsReferenceAny(method.GenericParameters, candidates, keeping))
				return true;
			if (CustomAttributesReferenceAny(method.CustomAttributes, candidates, keeping))
				return true;
			foreach (var param in method.ParamDefs)
			{
				if (CustomAttributesReferenceAny(param.CustomAttributes, candidates, keeping))
					return true;
				if (param.Constant is not null && param.Constant.Value is TypeSig constantType && TypeSigReferencesAny(constantType, candidates, keeping))
					return true;
			}
			foreach (var methodOverride in method.Overrides)
			{
				if (MethodReferencesAny(methodOverride.MethodBody, candidates, keeping) ||
					MethodReferencesAny(methodOverride.MethodDeclaration, candidates, keeping))
					return true;
			}
			if (method.Body is { } body && BodyReferencesAny(body, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool GenericParamsReferenceAny(IList<GenericParam> genericParams, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		foreach (var gp in genericParams)
		{
			if (TypeDefOrRefReferencesAny(gp.Kind, candidates, keeping))
				return true;
			foreach (var constraint in gp.GenericParamConstraints)
			{
				if (TypeDefOrRefReferencesAny(constraint.Constraint, candidates, keeping))
					return true;
			}
			if (CustomAttributesReferenceAny(gp.CustomAttributes, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool CustomAttributesReferenceAny(CustomAttributeCollection attributes, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		foreach (var ca in attributes)
		{
			if (ca.Constructor is MethodDef md && TypeDefReferencesAny(md.DeclaringType, candidates, keeping))
				return true;
			if (ca.Constructor is MemberRef mr && (TypeDefOrRefReferencesAny(mr.DeclaringType, candidates, keeping) || SigReferencesAny(mr.MethodSig, candidates, keeping) || FieldSigReferencesAny(mr.FieldSig, candidates, keeping)))
				return true;
			foreach (var arg in EnumerateCAArguments(ca))
			{
				if (CAArgumentReferencesAny(arg, candidates, keeping))
					return true;
			}
		}
		return false;
	}

	private static IEnumerable<CAArgument> EnumerateCAArguments(CustomAttribute ca)
	{
		IList<CAArgument> args;
		IList<CANamedArgument> named;
		try
		{
			args = ca.ConstructorArguments;
			named = ca.NamedArguments;
		}
		catch
		{
			yield break;
		}
		foreach (var a in args)
			yield return a;
		foreach (var n in named)
			yield return n.Argument;
	}

	private bool CAArgumentReferencesAny(CAArgument arg, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		if (TypeSigReferencesAny(arg.Type, candidates, keeping))
			return true;
		return CAValueReferencesAny(arg.Value, candidates, keeping);
	}

	private bool CAValueReferencesAny(object? value, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		switch (value)
		{
			case null:
				return false;
			case TypeSig ts:
				return TypeSigReferencesAny(ts, candidates, keeping);
			case ITypeDefOrRef tdr:
				return TypeDefOrRefReferencesAny(tdr, candidates, keeping);
			case CAArgument nested:
				return CAArgumentReferencesAny(nested, candidates, keeping);
			case IEnumerable<CAArgument> list:
				foreach (var item in list)
				{
					if (CAArgumentReferencesAny(item, candidates, keeping))
						return true;
				}
				return false;
			default:
				return false;
		}
	}

	private bool MethodReferencesAny(IMethodDefOrRef? method, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		return method switch
		{
			MethodDef md => TypeDefReferencesAny(md.DeclaringType, candidates, keeping),
			MemberRef mr => TypeDefOrRefReferencesAny(mr.DeclaringType, candidates, keeping) ||
				SigReferencesAny(mr.MethodSig, candidates, keeping) ||
				FieldSigReferencesAny(mr.FieldSig, candidates, keeping),
			_ => false,
		};
	}

	private bool BodyReferencesAny(CilBody body, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		foreach (var local in body.Variables)
		{
			if (TypeSigReferencesAny(local.Type, candidates, keeping))
				return true;
		}
		foreach (var instruction in body.Instructions)
		{
			var operand = instruction.Operand;
			switch (operand)
			{
				case ITypeDefOrRef tdr:
					if (TypeDefOrRefReferencesAny(tdr, candidates, keeping))
						return true;
					break;
				case MethodDef md:
					if (TypeDefReferencesAny(md.DeclaringType, candidates, keeping))
						return true;
					break;
				case FieldDef fd:
					if (TypeDefReferencesAny(fd.DeclaringType, candidates, keeping))
						return true;
					break;
				case MemberRef mr:
					if (TypeDefOrRefReferencesAny(mr.DeclaringType, candidates, keeping) ||
						SigReferencesAny(mr.MethodSig, candidates, keeping) ||
						FieldSigReferencesAny(mr.FieldSig, candidates, keeping))
						return true;
					break;
				case MethodSpec ms:
					if (MethodReferencesAny(ms.Method, candidates, keeping))
						return true;
					if (GenericInstSigReferencesAny(ms.GenericInstMethodSig, candidates, keeping))
						return true;
					break;
				case MethodSig msig:
					if (MethodBaseSigReferencesAny(msig, candidates, keeping))
						return true;
					break;
				case TypeSig tsig:
					if (TypeSigReferencesAny(tsig, candidates, keeping))
						return true;
					break;
			}
		}
		foreach (var handler in body.ExceptionHandlers)
		{
			if (TypeDefOrRefReferencesAny(handler.CatchType, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool GenericInstSigReferencesAny(GenericInstMethodSig sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		foreach (var arg in sig.GenericArguments)
		{
			if (TypeSigReferencesAny(arg, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool SigReferencesAny(CallingConventionSig? sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		return sig switch
		{
			MethodBaseSig mbs => MethodBaseSigReferencesAny(mbs, candidates, keeping),
			FieldSig fs => TypeSigReferencesAny(fs.Type, candidates, keeping),
			LocalSig ls => LocalSigReferencesAny(ls, candidates, keeping),
			GenericInstMethodSig gims => GenericInstSigReferencesAny(gims, candidates, keeping),
			_ => false,
		};
	}

	private bool FieldSigReferencesAny(FieldSig? sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping) =>
		sig is not null && TypeSigReferencesAny(sig.Type, candidates, keeping);

	private bool LocalSigReferencesAny(LocalSig sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		foreach (var local in sig.Locals)
		{
			if (TypeSigReferencesAny(local, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool MethodBaseSigReferencesAny(MethodBaseSig sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		if (TypeSigReferencesAny(sig.RetType, candidates, keeping))
			return true;
		foreach (var p in sig.Params)
		{
			if (TypeSigReferencesAny(p, candidates, keeping))
				return true;
		}
		return false;
	}

	private bool TypeDefReferencesAny(TypeDef? type, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		if (type is null)
			return false;
		if (candidates.Contains(type))
		{
			keeping.Add(type);
			return true;
		}
		return false;
	}

	private bool TypeDefOrRefReferencesAny(ITypeDefOrRef? type, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		if (type is null)
			return false;
		if (type is TypeDef td)
			return TypeDefReferencesAny(td, candidates, keeping);
		if (type is TypeSpec ts)
			return TypeSigReferencesAny(ts.TypeSig, candidates, keeping);
		return false;
	}

	private bool TypeSigReferencesAny(TypeSig? sig, HashSet<TypeDef> candidates, HashSet<TypeDef> keeping)
	{
		if (sig is null)
			return false;
		sig = sig.RemovePinnedAndModifiers();
		switch (sig)
		{
			case TypeDefOrRefSig tdr:
				return TypeDefOrRefReferencesAny(tdr.TypeDefOrRef, candidates, keeping);
			case GenericInstSig gi:
				if (TypeDefOrRefReferencesAny(gi.GenericType?.TypeDefOrRef, candidates, keeping))
					return true;
				foreach (var arg in gi.GenericArguments)
				{
					if (TypeSigReferencesAny(arg, candidates, keeping))
						return true;
				}
				return false;
			case ArraySigBase arr:
				return TypeSigReferencesAny(arr.Next, candidates, keeping);
			case PtrSig ptr:
				return TypeSigReferencesAny(ptr.Next, candidates, keeping);
			case ByRefSig byRef:
				return TypeSigReferencesAny(byRef.Next, candidates, keeping);
			case FnPtrSig fnPtr:
				return fnPtr.MethodSig is not null && MethodBaseSigReferencesAny(fnPtr.MethodSig, candidates, keeping);
			default:
				return false;
		}
	}

	private void AssignNewRowIds()
	{
		foreach (var pair in _typePairs)
		{
			var type = pair.Target;
			if (type.Rid == 0)
				_targetModule.UpdateRowId(type);
			foreach (var field in type.Fields)
			{
				if (field.Rid == 0)
					_targetModule.UpdateRowId(field);
			}
			foreach (var method in type.Methods)
			{
				if (method.Rid == 0)
					_targetModule.UpdateRowId(method);
				foreach (var param in method.ParamDefs)
				{
					if (param.Rid == 0)
						_targetModule.UpdateRowId(param);
				}
				foreach (var gp in method.GenericParameters)
				{
					if (gp.Rid == 0)
						_targetModule.UpdateRowId(gp);
				}
			}
			foreach (var property in type.Properties)
			{
				if (property.Rid == 0)
					_targetModule.UpdateRowId(property);
			}
			foreach (var evt in type.Events)
			{
				if (evt.Rid == 0)
					_targetModule.UpdateRowId(evt);
			}
			foreach (var gp in type.GenericParameters)
			{
				if (gp.Rid == 0)
					_targetModule.UpdateRowId(gp);
			}
		}
	}

	private TypeDef CreateTopLevelType(TypeDef sourceTop)
	{
		var type = new TypeDefUser(sourceTop.Namespace ?? "", sourceTop.Name ?? "");
		_targetModule.Types.Add(type);
		var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
		_targetTypesByName[fullName] = type;
		return type;
	}

	private TypeDef CreateNestedType(TypeDef sourceNested, TypeDef targetParent)
	{
		var ns = targetParent.NestedTypes.Count > 0
			? targetParent.NestedTypes[0].Namespace?.String ?? ""
			: sourceNested.Namespace?.String ?? "";
		var type = new TypeDefUser(ns, sourceNested.Name ?? "");
		targetParent.NestedTypes.Add(type);
		var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
		_targetTypesByName[fullName] = type;
		return type;
	}

	private void PrepareHierarchyAndMemberShells()
	{
		// All TypeDef shells now exist; import member signatures and create member shells for every
		// mapped type before any custom attributes or bodies reference those members.
		for (var i = 0; i < _typePairs.Count; i++)
			CreateMemberShells(_typePairs[i]);
	}

	private void FillAllTypes()
	{
		for (var i = 0; i < _typePairs.Count; i++)
			FillType(_typePairs[i]);
	}

	private void FillType(TypePair pair)
	{
		var source = pair.Source;
		var target = pair.Target;

		// Type header, base type, generic parameters, interfaces.
		target.Attributes = source.Attributes;
		target.BaseType = source.BaseType is null ? null : ImportType(source.BaseType);
		if (source.HasClassLayout)
		{
			target.PackingSize = source.PackingSize;
			target.ClassSize = source.ClassSize;
		}
		FillGenericParameters(source.GenericParameters, target.GenericParameters, target);
		FillInterfaces(source, target, pair.AllowMemberDeletion);

		// Fields.
		foreach (var sourceField in source.Fields)
		{
			if (!_sourceFieldToTarget.TryGetValue(sourceField, out var targetField))
				continue;
			if (sourceField.DeclaringType is not null && sourceField.DeclaringType != source)
				continue;
			targetField.Attributes = sourceField.Attributes;
			targetField.FieldSig = _importer.Import(sourceField.FieldSig);
			targetField.FieldOffset = sourceField.FieldOffset;
			if (sourceField.Constant is not null)
				targetField.Constant = new ConstantUser(sourceField.Constant.Value, sourceField.Constant.Type);
			else
				targetField.Constant = null;
			if (sourceField.InitialValue is { Length: > 0 })
			{
				targetField.InitialValue = (byte[])sourceField.InitialValue.Clone();
				targetField.HasFieldRVA = true;
			}
			else
			{
				targetField.InitialValue = null;
				targetField.HasFieldRVA = false;
			}
			targetField.MarshalType = CloneMarshalType(sourceField.MarshalType);
			targetField.HasFieldMarshal = sourceField.HasMarshalType;
			targetField.ImplMap = CloneImplMap(sourceField.ImplMap);
			MergeCustomAttributes(targetField.CustomAttributes, sourceField.CustomAttributes);
		}

		// Methods.
		foreach (var sourceMethod in source.Methods)
		{
			if (!_sourceMethodToTarget.TryGetValue(sourceMethod, out var targetMethod))
				continue;
			if (sourceMethod.DeclaringType is not null && sourceMethod.DeclaringType != source)
				continue;
			FillMethod(sourceMethod, targetMethod);
		}

		// Properties and events (accessors now all have target definitions).
		foreach (var sourceProperty in source.Properties)
		{
			if (!_sourcePropertyToTarget.TryGetValue(sourceProperty, out var targetProperty))
				continue;
			targetProperty.Attributes = sourceProperty.Attributes;
			targetProperty.PropertySig = _importer.Import(sourceProperty.PropertySig);
			targetProperty.Constant = sourceProperty.Constant is null
				? null
				: new ConstantUser(sourceProperty.Constant.Value, sourceProperty.Constant.Type);
			targetProperty.GetMethod = MapOptionalMethod(sourceProperty.GetMethod);
			targetProperty.SetMethod = MapOptionalMethod(sourceProperty.SetMethod);
			targetProperty.OtherMethods.Clear();
			foreach (var other in sourceProperty.OtherMethods)
			{
				if (MapOptionalMethod(other) is { } mapped)
					targetProperty.OtherMethods.Add(mapped);
			}
			MergeCustomAttributes(targetProperty.CustomAttributes, sourceProperty.CustomAttributes);
		}
		foreach (var sourceEvent in source.Events)
		{
			if (!_sourceEventToTarget.TryGetValue(sourceEvent, out var targetEvent))
				continue;
			targetEvent.Attributes = sourceEvent.Attributes;
			targetEvent.EventType = sourceEvent.EventType is null ? null : ImportType(sourceEvent.EventType);
			targetEvent.AddMethod = MapOptionalMethod(sourceEvent.AddMethod);
			targetEvent.RemoveMethod = MapOptionalMethod(sourceEvent.RemoveMethod);
			targetEvent.InvokeMethod = MapOptionalMethod(sourceEvent.InvokeMethod);
			targetEvent.OtherMethods.Clear();
			foreach (var other in sourceEvent.OtherMethods)
			{
				if (MapOptionalMethod(other) is { } mapped)
					targetEvent.OtherMethods.Add(mapped);
			}
			MergeCustomAttributes(targetEvent.CustomAttributes, sourceEvent.CustomAttributes);
		}

		MergeCustomAttributes(target.CustomAttributes, source.CustomAttributes);
		MergeDeclSecurities(target.DeclSecurities, source.DeclSecurities);
		UpdateHasSecurityFlag(target);
	}

	private void FillGenericParameters(IList<GenericParam> sourceParams, IList<GenericParam> targetParams, ITypeOrMethodDef targetOwner)
	{
		if (targetParams.Count > sourceParams.Count)
		{
			for (var i = targetParams.Count - 1; i >= sourceParams.Count; i--)
				targetParams.RemoveAt(i);
			_rowsRemoved = true;
		}
		while (targetParams.Count < sourceParams.Count)
		{
			var sp = sourceParams[targetParams.Count];
			targetParams.Add(new GenericParamUser((ushort)targetParams.Count, sp.Flags, sp.Name));
		}
		for (var i = 0; i < sourceParams.Count; i++)
		{
			var sp = sourceParams[i];
			var tp = targetParams[i];
			tp.Number = (ushort)i;
			tp.Flags = sp.Flags;
			tp.Name = sp.Name;
			tp.Kind = sp.Kind is null ? null : ImportType(sp.Kind);
			tp.GenericParamConstraints.Clear();
			foreach (var constraint in sp.GenericParamConstraints)
			{
				if (constraint.Constraint is null)
					continue;
				tp.GenericParamConstraints.Add(new GenericParamConstraintUser(ImportType(constraint.Constraint)));
			}
			MergeCustomAttributes(tp.CustomAttributes, sp.CustomAttributes);
		}
	}

	private void FillInterfaces(TypeDef source, TypeDef target, bool allowDeletion)
	{
		var matchedTargetInterfaces = new HashSet<InterfaceImpl>();
		foreach (var sourceIface in source.Interfaces)
		{
			if (sourceIface.Interface is null)
				continue;
			var imported = ImportType(sourceIface.Interface);
			var importedName = CSharpEditorMetadataHelpers.GetTypeDefOrRefFullName(imported);
			InterfaceImpl? existing = null;
			foreach (var candidate in target.Interfaces)
			{
				if (candidate.Interface is null || matchedTargetInterfaces.Contains(candidate))
					continue;
				if (CSharpEditorMetadataHelpers.GetTypeDefOrRefFullName(candidate.Interface) == importedName)
				{
					existing = candidate;
					break;
				}
			}
			if (existing is null)
			{
				var impl = new InterfaceImplUser(imported);
				target.Interfaces.Add(impl);
				matchedTargetInterfaces.Add(impl);
				MergeCustomAttributes(impl.CustomAttributes, sourceIface.CustomAttributes);
			}
			else
			{
				matchedTargetInterfaces.Add(existing);
				MergeCustomAttributes(existing.CustomAttributes, sourceIface.CustomAttributes);
			}
		}
		// Interface removals are applied only when the target type itself is the edited root/nested
		// type (never for merged compiler-injected helper types).
		if (allowDeletion)
		{
			for (var i = target.Interfaces.Count - 1; i >= 0; i--)
			{
				if (!matchedTargetInterfaces.Contains(target.Interfaces[i]))
					target.Interfaces.RemoveAt(i);
			}
		}
	}

	private void FillMethod(MethodDef sourceMethod, MethodDef targetMethod)
	{
		targetMethod.Attributes = sourceMethod.Attributes;
		targetMethod.ImplAttributes = sourceMethod.ImplAttributes;
		targetMethod.MethodSig = _importer.Import(sourceMethod.MethodSig);
		FillGenericParameters(sourceMethod.GenericParameters, targetMethod.GenericParameters, targetMethod);

		// Parameters: preserve existing ParamDef rows/tokens by matching sequence number.
		var sourceParamsBySeq = new Dictionary<ushort, ParamDef>();
		foreach (var sp in sourceMethod.ParamDefs)
			sourceParamsBySeq[sp.Sequence] = sp;
		for (var i = targetMethod.ParamDefs.Count - 1; i >= 0; i--)
		{
			if (!sourceParamsBySeq.ContainsKey(targetMethod.ParamDefs[i].Sequence))
			{
				targetMethod.ParamDefs.RemoveAt(i);
				_rowsRemoved = true;
			}
		}
		var targetParamsBySeq = new Dictionary<ushort, ParamDef>();
		foreach (var tp in targetMethod.ParamDefs)
			targetParamsBySeq[tp.Sequence] = tp;
		foreach (var sp in sourceMethod.ParamDefs)
		{
			if (!targetParamsBySeq.TryGetValue(sp.Sequence, out var tp))
			{
				tp = new ParamDefUser(sp.Name, sp.Sequence, sp.Attributes);
				targetMethod.ParamDefs.Add(tp);
				targetParamsBySeq[sp.Sequence] = tp;
			}
			tp.Name = sp.Name;
			tp.Attributes = sp.Attributes;
			tp.MarshalType = CloneMarshalType(sp.MarshalType);
			tp.HasFieldMarshal = sp.HasMarshalType;
			if (sp.Constant is not null)
				tp.Constant = new ConstantUser(sp.Constant.Value, sp.Constant.Type);
			else
				tp.Constant = null;
			MergeCustomAttributes(tp.CustomAttributes, sp.CustomAttributes);
		}

		targetMethod.ImplMap = CloneImplMap(sourceMethod.ImplMap);

		// Explicit interface implementation / method overrides.
		targetMethod.Overrides.Clear();
		foreach (var sourceOverride in sourceMethod.Overrides)
		{
			var body = ImportMethodDefOrRef(sourceOverride.MethodBody);
			var declaration = ImportMethodDefOrRef(sourceOverride.MethodDeclaration);
			if (body is not null && declaration is not null)
				targetMethod.Overrides.Add(new MethodOverride(body, declaration));
		}

		MergeCustomAttributes(targetMethod.CustomAttributes, sourceMethod.CustomAttributes);
		MergeDeclSecurities(targetMethod.DeclSecurities, sourceMethod.DeclSecurities);
		UpdateHasSecurityFlag(targetMethod);

		// Method body: clone IL with operands remapped through the importer/mapper.
		if (sourceMethod.Body is { } sourceBody)
		{
			targetMethod.Body = CloneBody(sourceBody, sourceMethod, targetMethod);
		}
		else
		{
			targetMethod.Body = null;
		}
	}

	private IMethodDefOrRef? ImportMethodDefOrRef(IMethodDefOrRef? method)
	{
		if (method is null)
			return null;
		var imported = ImportMethod(method);
		return imported as IMethodDefOrRef;
	}

	private MethodDef? MapOptionalMethod(MethodDef? method)
	{
		if (method is null)
			return null;
		if (_sourceMethodToTarget.TryGetValue(method, out var mapped))
			return mapped;
		if (method.Module == _targetModule)
			return method;
		throw new InvalidOperationException($"No target mapping for method '{method.FullName}'.");
	}

	private CilBody CloneBody(CilBody sourceBody, MethodDef sourceMethod, MethodDef targetMethod)
	{
		var newBody = new CilBody
		{
			InitLocals = sourceBody.InitLocals,
			MaxStack = sourceBody.MaxStack,
		};

		var localMap = new Dictionary<Local, Local>();
		foreach (var sourceLocal in sourceBody.Variables)
		{
			var newLocal = new Local(_importer.Import(sourceLocal.Type));
			localMap[sourceLocal] = newLocal;
			newBody.Variables.Add(newLocal);
		}

		var instructionMap = new Dictionary<Instruction, Instruction>();
		foreach (var sourceInstruction in sourceBody.Instructions)
		{
			var newInstruction = new Instruction(sourceInstruction.OpCode);
			instructionMap[sourceInstruction] = newInstruction;
			newBody.Instructions.Add(newInstruction);
		}

		var targetParameters = targetMethod.Parameters;
		var sourceInstructionList = sourceBody.Instructions;
		for (var i = 0; i < sourceInstructionList.Count; i++)
		{
			var sourceInstruction = sourceInstructionList[i];
			var newInstruction = newBody.Instructions[i];
			newInstruction.Operand = ImportOperand(
				sourceInstruction.Operand,
				instructionMap,
				localMap,
				targetParameters);
		}

		foreach (var sourceHandler in sourceBody.ExceptionHandlers)
		{
			var newHandler = new ExceptionHandler(sourceHandler.HandlerType)
			{
				TryStart = MapInstruction(sourceHandler.TryStart, instructionMap),
				TryEnd = MapInstruction(sourceHandler.TryEnd, instructionMap),
				HandlerStart = MapInstruction(sourceHandler.HandlerStart, instructionMap),
				HandlerEnd = MapInstruction(sourceHandler.HandlerEnd, instructionMap),
				FilterStart = MapInstruction(sourceHandler.FilterStart, instructionMap),
				CatchType = sourceHandler.CatchType is null ? null : ImportType(sourceHandler.CatchType),
			};
			newBody.ExceptionHandlers.Add(newHandler);
		}

		return newBody;
	}

	private static Instruction? MapInstruction(Instruction? instruction, Dictionary<Instruction, Instruction> map)
	{
		if (instruction is null)
			return null;
		if (!map.TryGetValue(instruction, out var mapped))
			throw new InvalidOperationException("Exception handler references an instruction outside the method body.");
		return mapped;
	}

	private object? ImportOperand(
		object? operand,
		Dictionary<Instruction, Instruction> instructionMap,
		Dictionary<Local, Local> localMap,
		ParameterList targetParameters)
	{
		if (operand is null)
			return null;
		switch (operand)
		{
			case Instruction target:
				if (!instructionMap.TryGetValue(target, out var mappedTarget))
					throw new InvalidOperationException("Branch target is not part of the method body.");
				return mappedTarget;
			case Instruction[] targets:
			{
				var result = new Instruction[targets.Length];
				for (var i = 0; i < targets.Length; i++)
					result[i] = MapInstruction(targets[i], instructionMap)!;
				return result;
			}
			case Local local:
				if (!localMap.TryGetValue(local, out var mappedLocal))
					throw new InvalidOperationException("Local operand is not part of the method body.");
				return mappedLocal;
			case Parameter parameter:
				if (parameter.Index < 0 || parameter.Index >= targetParameters.Count)
					throw new InvalidOperationException($"Parameter index {parameter.Index} is out of range.");
				return targetParameters[parameter.Index];
			case string or int or long or float or double or sbyte or byte or uint or short or ushort:
				return operand;
			case MemberRef memberRef:
				return ImportMemberRefOperand(memberRef);
			case MethodSpec methodSpec:
				return ImportMethodSpec(methodSpec);
			case MethodDef methodDef:
				return ImportMethod(methodDef);
			case FieldDef fieldDef:
				return ImportField(fieldDef);
			case ITypeDefOrRef typeDefOrRef:
				return ImportType(typeDefOrRef);
			case MethodSig methodSig:
				return _importer.Import(methodSig);
			case TypeSig typeSig:
				return _importer.Import(typeSig);
			case IMethod method:
				return ImportMethod(method);
			case IField field:
				return ImportField(field);
			default:
				throw new InvalidOperationException($"Unsupported IL operand type '{operand.GetType().Name}'.");
		}
	}

	private object ImportMemberRefOperand(MemberRef memberRef)
	{
		if (TryResolveMemberRefToTargetDef(memberRef, out var method, out var field))
		{
			if (memberRef.IsFieldRef)
				return field!;
			return method!;
		}
		if (memberRef.IsFieldRef)
			return _importer.Import(memberRef);
		return _importer.Import(memberRef);
	}

	private IMethod ImportMethod(IMethod method)
	{
		switch (method)
		{
			case MethodDef methodDef:
				return _importer.Import(methodDef);
			case MemberRef memberRef:
				if (TryResolveMemberRefToTargetDef(memberRef, out var targetMethod, out _))
					return targetMethod!;
				return _importer.Import(memberRef);
			case MethodSpec methodSpec:
				return ImportMethodSpec(methodSpec);
			default:
				return _importer.Import(method);
		}
	}

	private IMethod ImportMethodSpec(MethodSpec methodSpec)
	{
		IMethod importedMethod = methodSpec.Method switch
		{
			MethodDef md => _importer.Import(md),
			MemberRef mr when TryResolveMemberRefToTargetDef(mr, out var targetMethod, out _) => targetMethod!,
			_ => methodSpec.Method is null ? throw new InvalidOperationException("MethodSpec has no method.") : _importer.Import(methodSpec.Method),
		};
		if (importedMethod is IMethodDefOrRef methodDefOrRef)
		{
			var genericSig = _importer.Import(methodSpec.GenericInstMethodSig);
			return new MethodSpecUser(methodDefOrRef, genericSig);
		}
		return _importer.Import(methodSpec);
	}

	private IField ImportField(IField field)
	{
		switch (field)
		{
			case FieldDef fieldDef:
				return _importer.Import(fieldDef);
			case MemberRef memberRef:
				if (TryResolveMemberRefToTargetDef(memberRef, out _, out var targetField))
					return targetField!;
				return _importer.Import(memberRef);
			default:
				return _importer.Import(field);
		}
	}

	private ITypeDefOrRef ImportType(ITypeDefOrRef type)
	{
		var mapped = MapType(type);
		if (mapped is not null)
			return mapped;
		if (type is TypeSpec typeSpec)
			return _importer.Import(typeSpec);
		if (type is TypeRef typeRef)
			return _importer.Import(typeRef);
		if (type is TypeDef typeDef && typeDef.Module == _targetModule)
			return typeDef;
		if (type is TypeDef sourceDef)
			throw new InvalidOperationException($"No target mapping for type '{CSharpEditorMetadataHelpers.GetTypeDefFullName(sourceDef)}'.");
		return _importer.Import(type);
	}

	private ITypeDefOrRef? MapType(ITypeDefOrRef? source)
	{
		if (source is null)
			return null;
		switch (source)
		{
			case TypeDef td:
				if (td.Module == _targetModule)
					return td;
				if (_sourceTypeToTarget.TryGetValue(td, out var mapped))
					return mapped;
				return null;
			case TypeRef tr:
				if (IsAssemblyScope(tr, _targetAssemblyName))
				{
					var fullName = CSharpEditorMetadataHelpers.GetTypeRefFullName(tr);
					if (_targetTypesByName.TryGetValue(fullName, out var targetType))
						return targetType;
				}
				if (IsAssemblyScope(tr, _sourceAssemblyName))
				{
					var fullName = CSharpEditorMetadataHelpers.GetTypeRefFullName(tr);
					if (_sourceTypesByName.TryGetValue(fullName, out var sourceType) &&
						_sourceTypeToTarget.TryGetValue(sourceType, out var mappedType))
						return mappedType;
				}
				return null;
			case TypeSpec:
				return null;
			default:
				return null;
		}
	}

	private static bool IsAssemblyScope(TypeRef typeRef, string assemblyName)
	{
		if (string.IsNullOrEmpty(assemblyName))
			return false;
		var current = typeRef;
		for (var depth = 0; current is not null && depth < 64; depth++)
		{
			var scope = current.ResolutionScope;
			switch (scope)
			{
				case AssemblyRef assemblyRef:
					return string.Equals(assemblyRef.Name?.String, assemblyName, StringComparison.OrdinalIgnoreCase);
				case TypeRef parentRef:
					current = parentRef;
					continue;
				default:
					return false;
			}
		}
		return false;
	}

	private TypeDef? ResolveMemberRefDeclaringTargetType(ITypeDefOrRef? declaringType)
	{
		if (declaringType is null)
			return null;
		var direct = MapType(declaringType);
		if (direct is TypeDef td)
			return td;
		if (declaringType is TypeSpec typeSpec)
		{
			var sig = typeSpec.TypeSig;
			if (sig is GenericInstSig gi)
				return ResolveMemberRefDeclaringTargetType(gi.GenericType.TypeDefOrRef);
			if (sig is TypeDefOrRefSig tdr)
				return ResolveMemberRefDeclaringTargetType(tdr.TypeDefOrRef);
		}
		return null;
	}

	private bool TryResolveMemberRefToTargetDef(MemberRef memberRef, out MethodDef? method, out FieldDef? field)
	{
		method = null;
		field = null;
		var declaring = ResolveMemberRefDeclaringTargetType(memberRef.DeclaringType);
		if (declaring is null)
			return false;
		var name = memberRef.Name?.String ?? "";
		if (memberRef.IsMethodRef && memberRef.MethodSig is { } methodSig)
		{
			var genCount = methodSig.GenParamCount;
			var baseKey = CSharpEditorMetadataHelpers.GetMethodSigLookupKey(name, genCount, methodSig);
			var fullKey = CSharpEditorMetadataHelpers.GetMethodSigLookupKey(name, genCount, methodSig, includeReturn: true);
			MethodDef? fallback = null;
			foreach (var candidate in declaring.Methods)
			{
				if (!string.Equals(candidate.Name?.String, name, StringComparison.Ordinal))
					continue;
				if (candidate.GenericParameters.Count != genCount)
					continue;
				if (!string.Equals(CSharpEditorMetadataHelpers.GetMethodKey(candidate), baseKey, StringComparison.Ordinal))
					continue;
				if (string.Equals(CSharpEditorMetadataHelpers.GetMethodKey(candidate, includeReturn: true), fullKey, StringComparison.Ordinal))
				{
					method = candidate;
					return true;
				}
				fallback ??= candidate;
			}
			if (fallback is not null)
			{
				method = fallback;
				return true;
			}
			return false;
		}
		if (memberRef.IsFieldRef)
		{
			foreach (var candidate in declaring.Fields)
			{
				if (string.Equals(candidate.Name?.String, name, StringComparison.Ordinal))
				{
					field = candidate;
					return true;
				}
			}
		}
		return false;
	}

	private void MergeDeclSecurities(IList<DeclSecurity> targetList, IList<DeclSecurity> sourceList)
	{
		// Baseline ModuleImporter replaces a merged type's/method's declarative security with the
		// declarations from the compiled module, so declarations removed in source disappear too.
		targetList.Clear();
		foreach (var source in sourceList)
		{
			var imported = ImportDeclSecurity(source);
			if (imported is not null)
				targetList.Add(imported);
		}
	}

	private DeclSecurity? ImportDeclSecurity(DeclSecurity source)
	{
		if (source is null)
			return null;
		var attributes = new List<SecurityAttribute>();
		foreach (var securityAttribute in source.SecurityAttributes)
		{
			if (securityAttribute.AttributeType is null)
				continue;
			var attributeType = _importer.Import(securityAttribute.AttributeType);
			if (attributeType is null)
				continue;
			var importedAttribute = new SecurityAttribute(attributeType);
			foreach (var namedArg in securityAttribute.NamedArguments)
			{
				if (namedArg.Type is null)
					continue;
				var argType = _importer.Import(namedArg.Type);
				if (argType is null)
					continue;
				var value = namedArg.Value is CAArgument caArg ? caArg.Value : namedArg.Value;
				importedAttribute.NamedArguments.Add(new CANamedArgument(
					namedArg.IsField,
					argType,
					namedArg.Name,
					new CAArgument(argType, TransformCAValue(value))));
			}
			attributes.Add(importedAttribute);
		}
		var declSecurity = _targetModule.UpdateRowId(new DeclSecurityUser(source.Action, attributes));
		MergeCustomAttributes(declSecurity.CustomAttributes, source.CustomAttributes);
		return declSecurity;
	}

	private static void UpdateHasSecurityFlag(TypeDef target)
	{
		target.Attributes = (target.Attributes & ~TypeAttributes.HasSecurity) |
			(HasSecurityDeclarations(target.DeclSecurities, target.CustomAttributes) ? TypeAttributes.HasSecurity : 0);
	}

	private static void UpdateHasSecurityFlag(MethodDef target)
	{
		target.Attributes = (target.Attributes & ~MethodAttributes.HasSecurity) |
			(HasSecurityDeclarations(target.DeclSecurities, target.CustomAttributes) ? MethodAttributes.HasSecurity : 0);
	}

	private static bool HasSecurityDeclarations(IList<DeclSecurity> declSecurities, IList<CustomAttribute> customAttributes)
	{
		if (declSecurities.Count > 0)
			return true;
		foreach (var attribute in customAttributes)
		{
			if (string.Equals(attribute.TypeFullName, "System.Security.SuppressUnmanagedCodeSecurityAttribute", StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	private void MergeCustomAttributes(IList<CustomAttribute> targetAttributes, CustomAttributeCollection sourceAttributes, bool includeStaleRemoval = true)
	{
		var sourceList = new List<CustomAttribute>();
		foreach (var ca in sourceAttributes)
			sourceList.Add(ca);
		var sourceTypeNames = new HashSet<string>(StringComparer.Ordinal);
		var sourceImported = new List<CustomAttribute>();
		foreach (var sourceCa in sourceList)
		{
			var attributeTypeName = CSharpEditorMetadataHelpers.GetCustomAttributeTypeFullName(sourceCa);
			sourceTypeNames.Add(attributeTypeName);
			var imported = ImportCustomAttribute(sourceCa);
			if (imported is not null)
				sourceImported.Add(imported);
		}

		for (var i = targetAttributes.Count - 1; i >= 0; i--)
		{
			var existingName = CSharpEditorMetadataHelpers.GetCustomAttributeTypeFullName(targetAttributes[i]);
			// Baseline ModuleImporter replaces a merged member's custom attributes with the
			// attributes from the compiled member, so attributes removed in source disappear too.
			if (includeStaleRemoval || sourceTypeNames.Contains(existingName) || IsAlwaysReplacedAttributeType(existingName))
			{
				targetAttributes.RemoveAt(i);
			}
		}
		foreach (var imported in sourceImported)
			targetAttributes.Add(imported);
	}

	private static bool IsAlwaysReplacedAttributeType(string attributeTypeFullName)
	{
		foreach (var name in AlwaysReplaceAttributeTypes)
		{
			if (string.Equals(name, attributeTypeFullName, StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	private CustomAttribute? ImportCustomAttribute(CustomAttribute sourceCa)
	{
		var ctor = ImportAttributeConstructor(sourceCa.Constructor);
		if (ctor is null)
			return null;

		var args = new List<CAArgument>();
		foreach (var arg in sourceCa.ConstructorArguments)
			args.Add(TransformCAArgument(arg));

		var named = new List<CANamedArgument>();
		foreach (var arg in sourceCa.NamedArguments)
		{
			var importedArgType = arg.Type is null ? null : _importer.Import(arg.Type);
			var importedArgument = TransformCAArgument(arg.Argument);
			named.Add(new CANamedArgument(arg.IsField, importedArgType, arg.Name, importedArgument));
		}

		return new CustomAttribute(ctor, args, named);
	}

	private ICustomAttributeType? ImportAttributeConstructor(ICustomAttributeType? sourceCtor)
	{
		switch (sourceCtor)
		{
			case MethodDef methodDef:
			{
				var imported = _importer.Import(methodDef);
				return imported as ICustomAttributeType;
			}
			case MemberRef memberRef:
			{
				if (TryResolveMemberRefToTargetDef(memberRef, out var targetMethod, out _))
					return targetMethod;
				var imported = _importer.Import(memberRef);
				return imported as ICustomAttributeType;
			}
			default:
				return null;
		}
	}

	private CAArgument TransformCAArgument(CAArgument arg)
	{
		var importedType = arg.Type is null ? null : _importer.Import(arg.Type);
		var importedValue = TransformCAValue(arg.Value);
		return new CAArgument(importedType!, importedValue);
	}

	private object? TransformCAValue(object? value)
	{
		switch (value)
		{
			case null:
				return null;
			case TypeSig typeSig:
				return _importer.Import(typeSig);
			case ITypeDefOrRef typeDefOrRef:
				return ImportType(typeDefOrRef);
			case CAArgument nested:
				return TransformCAArgument(nested);
			case IList<CAArgument> list:
			{
				var result = new List<CAArgument>(list.Count);
				foreach (var item in list)
					result.Add(TransformCAArgument(item));
				return result;
			}
			case byte[] bytes:
				return (byte[])bytes.Clone();
			case string or bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double:
				return value;
			default:
				return value;
		}
	}

	private MarshalType? CloneMarshalType(MarshalType? source)
	{
		if (source is null)
			return null;
		switch (source)
		{
			case ArrayMarshalType array:
				return new ArrayMarshalType(array.ElementType, array.ParamNumber, array.Size, array.Flags);
			case FixedArrayMarshalType fixedArray:
				return new FixedArrayMarshalType(fixedArray.Size, fixedArray.ElementType);
			case FixedSysStringMarshalType fixedString:
				return new FixedSysStringMarshalType(fixedString.Size);
			case InterfaceMarshalType iface:
				return new InterfaceMarshalType(iface.NativeType, iface.IidParamIndex);
			case CustomMarshalType custom:
				return new CustomMarshalType(
					custom.Guid,
					custom.NativeTypeName,
					custom.CustomMarshaler is null ? null : ImportType(custom.CustomMarshaler),
					custom.Cookie);
			case SafeArrayMarshalType safeArray:
				return new SafeArrayMarshalType
				{
					VariantType = safeArray.VariantType,
					UserDefinedSubType = safeArray.UserDefinedSubType is null ? null : ImportType(safeArray.UserDefinedSubType),
				};
			default:
				return new MarshalType(source.NativeType);
		}
	}

	private ImplMap? CloneImplMap(ImplMap? source)
	{
		if (source is null)
			return null;
		var moduleName = source.Module?.Name;
		if (moduleName is null)
			return null;
		ModuleRef? moduleRef = null;
		foreach (var existing in _targetModule.GetModuleRefs())
		{
			if (string.Equals(existing.Name?.String, moduleName.String, StringComparison.Ordinal))
			{
				moduleRef = existing;
				break;
			}
		}
		moduleRef ??= new ModuleRefUser(_targetModule, moduleName);
		return new ImplMapUser(moduleRef, source.Name, source.Attributes);
	}

	private sealed class MergeMapper : ImportMapper
	{
		private readonly CSharpEditorMergeEngine _engine;

		public MergeMapper(CSharpEditorMergeEngine engine) => _engine = engine;

		public override ITypeDefOrRef Map(ITypeDefOrRef source) =>
			_engine.MapType(source)!;

		public override IMethod Map(MethodDef source)
		{
			if (source.Module == _engine._targetModule)
				return source;
			if (_engine._sourceMethodToTarget.TryGetValue(source, out var mapped))
				return mapped;
			if (source.DeclaringType is { } declaring)
			{
				var targetDeclaring = _engine.MapType(declaring);
				if (targetDeclaring is TypeDef td)
				{
					var key = CSharpEditorMetadataHelpers.GetMethodKey(source);
					var fullKey = CSharpEditorMetadataHelpers.GetMethodKey(source, includeReturn: true);
					foreach (var candidate in td.Methods)
					{
						if (CSharpEditorMetadataHelpers.GetMethodKey(candidate) == key &&
							CSharpEditorMetadataHelpers.GetMethodKey(candidate, includeReturn: true) == fullKey)
						{
							_engine._sourceMethodToTarget[source] = candidate;
							return candidate;
						}
					}
				}
			}
			return null!;
		}

		public override IField Map(FieldDef source)
		{
			if (source.Module == _engine._targetModule)
				return source;
			if (_engine._sourceFieldToTarget.TryGetValue(source, out var mapped))
				return mapped;
			if (source.DeclaringType is { } declaring)
			{
				var targetDeclaring = _engine.MapType(declaring);
				if (targetDeclaring is TypeDef td)
				{
					foreach (var candidate in td.Fields)
					{
						if (string.Equals(candidate.Name?.String, source.Name?.String, StringComparison.Ordinal))
						{
							_engine._sourceFieldToTarget[source] = candidate;
							return candidate;
						}
					}
				}
			}
			return null!;
		}

		public override MemberRef Map(MemberRef source) => null!;
	}
}
