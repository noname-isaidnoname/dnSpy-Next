// Type hierarchy and signature helpers adapted from dnSpy.Contracts.Logic/Decompiler
// (TypesHierarchyHelpers.cs, Copyright (c) 2011 AlphaSierraPapa for the SharpDevelop Team, MIT;
// GenericArgumentResolver.cs) for the native dnSpy analyzer.
using System.Collections;
using dnlib.DotNet;

namespace DnSpy.Core;

internal struct GenericArgumentResolver
{
	readonly IList<TypeSig> _typeGenArgs;
	readonly IList<TypeSig> _methodGenArgs;
	int _recursionCounter;

	GenericArgumentResolver(IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
	{
		_typeGenArgs = typeGenArgs ?? Array.Empty<TypeSig>();
		_methodGenArgs = methodGenArgs ?? Array.Empty<TypeSig>();
		_recursionCounter = 0;
	}

	public static TypeSig? Resolve(TypeSig? typeSig, IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
	{
		if (typeSig is null)
			return null;
		if ((typeGenArgs is null || typeGenArgs.Count == 0) && (methodGenArgs is null || methodGenArgs.Count == 0))
			return typeSig;
		var resolver = new GenericArgumentResolver(typeGenArgs, methodGenArgs);
		return resolver.ResolveGenericArgs(typeSig);
	}

	public static MethodBaseSig? Resolve(MethodBaseSig? methodSig, IList<TypeSig>? typeGenArgs, IList<TypeSig>? methodGenArgs)
	{
		if (methodSig is null)
			return null;
		if ((typeGenArgs is null || typeGenArgs.Count == 0) && (methodGenArgs is null || methodGenArgs.Count == 0))
			return methodSig;
		var resolver = new GenericArgumentResolver(typeGenArgs, methodGenArgs);
		return resolver.ResolveGenericArgs(methodSig);
	}

	bool ReplaceGenericArg(ref TypeSig typeSig)
	{
		if (typeSig is GenericMVar genericMVar) {
			var newSig = Read(_methodGenArgs, genericMVar.Number);
			if (newSig is not null) {
				typeSig = newSig;
				return true;
			}
		}
		if (typeSig is GenericVar genericVar) {
			var newSig = Read(_typeGenArgs, genericVar.Number);
			if (newSig is not null) {
				typeSig = newSig;
				return true;
			}
		}
		return false;
	}

	static TypeSig? Read(IList<TypeSig> sigs, uint index) =>
		index < (uint)sigs.Count ? sigs[(int)index] : null;

	MethodBaseSig? ResolveGenericArgs(MethodBaseSig? sig)
	{
		if (sig is null || !Increment())
			return null;
		MethodBaseSig? result;
		if (sig is MethodSig msig)
			result = ResolveMethodSig(msig);
		else if (sig is PropertySig psig)
			result = ResolvePropertySig(psig);
		else
			result = null;
		Decrement();
		return result;
	}

	TypeSig? ResolveGenericArgs(TypeSig? typeSig)
	{
		if (typeSig is null || !Increment())
			return null;
		if (ReplaceGenericArg(ref typeSig)) {
			Decrement();
			return typeSig;
		}
		TypeSig result;
		switch (typeSig.ElementType) {
			case ElementType.Ptr:
				result = new PtrSig(ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.ByRef:
				result = new ByRefSig(ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.ValueArray:
				result = new ValueArraySig(ResolveGenericArgs(typeSig.Next), ((ValueArraySig)typeSig).Size);
				break;
			case ElementType.SZArray:
				result = new SZArraySig(ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.CModReqd:
				result = new CModReqdSig(((ModifierSig)typeSig).Modifier, ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.CModOpt:
				result = new CModOptSig(((ModifierSig)typeSig).Modifier, ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.Module:
				result = new ModuleSig(((ModuleSig)typeSig).Index, ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.Pinned:
				result = new PinnedSig(ResolveGenericArgs(typeSig.Next));
				break;
			case ElementType.FnPtr:
				result = new FnPtrSig(ResolveGenericArgs(((FnPtrSig)typeSig).Signature as MethodBaseSig));
				break;
			case ElementType.Array:
				var arraySig = (ArraySig)typeSig;
				result = new ArraySig(ResolveGenericArgs(typeSig.Next), arraySig.Rank, arraySig.Sizes, arraySig.LowerBounds);
				break;
			case ElementType.GenericInst:
				var gis = (GenericInstSig)typeSig;
				var genArgs = new List<TypeSig?>(gis.GenericArguments.Count);
				for (int i = 0; i < gis.GenericArguments.Count; i++)
					genArgs.Add(ResolveGenericArgs(gis.GenericArguments[i]));
				result = new GenericInstSig(ResolveGenericArgs(gis.GenericType) as ClassOrValueTypeSig, genArgs);
				break;
			default:
				result = typeSig;
				break;
		}
		Decrement();
		return result;
	}

	MethodSig ResolveMethodSig(MethodSig sig)
	{
		var msig = ResolveMethodBaseSig(new MethodSig(sig.CallingConvention), sig);
		msig.OriginalToken = sig.OriginalToken;
		return msig;
	}

	PropertySig ResolvePropertySig(PropertySig sig) => ResolveMethodBaseSig(new PropertySig(), sig);

	T ResolveMethodBaseSig<T>(T outSig, T inSig) where T : MethodBaseSig
	{
		outSig.RetType = ResolveGenericArgs(inSig.RetType);
		outSig.GenParamCount = inSig.GenParamCount;
		if (inSig.Params is not null) {
			foreach (var p in inSig.Params)
				outSig.Params.Add(ResolveGenericArgs(p));
		}
		if (inSig.ParamsAfterSentinel is not null) {
			outSig.ParamsAfterSentinel = new List<TypeSig>();
			foreach (var p in inSig.ParamsAfterSentinel)
				outSig.ParamsAfterSentinel.Add(ResolveGenericArgs(p));
		}
		return outSig;
	}

	bool Increment()
	{
		if (_recursionCounter >= 100)
			return false;
		_recursionCounter++;
		return true;
	}

	void Decrement() => _recursionCounter--;
}

internal static class AnalysisTypeHierarchy
{
	public static TypeDef? ResolveTypeDefOfSig(TypeSig? sig)
	{
		if (sig is null)
			return null;
		var s = sig.RemovePinnedAndModifiers();
		if (s is GenericInstSig gis)
			s = gis.GenericType;
		if (s is TypeDefOrRefSig tdr)
			return tdr.TypeDefOrRef?.ResolveTypeDef();
		var tdr2 = s.ToTypeDefOrRef();
		return tdr2?.ResolveTypeDef();
	}

	public static bool IsIndexerProperty(PropertyDef? property) =>
		property?.PropertySig is { } sig && sig.Params.Count > 0;

	public static bool CheckEquals(IMemberRef? a, IMemberRef? b) =>
		new SigComparer(SigComparerOptions.CompareDeclaringTypes |
			SigComparerOptions.PrivateScopeIsComparable |
			SigComparerOptions.ReferenceCompareForMemberDefsInSameModule).Equals(a, b);

	public static bool SameDef(TypeDef? a, TypeDef? b) =>
		a is not null && b is not null &&
		(ReferenceEquals(a, b) || a.Module == b.Module && a.MDToken.Raw == b.MDToken.Raw);

	public static bool SameDef(MethodDef? a, MethodDef? b) =>
		a is not null && b is not null &&
		(ReferenceEquals(a, b) || a.Module == b.Module && a.MDToken.Raw == b.MDToken.Raw);

	public static bool SameDef(FieldDef? a, FieldDef? b) =>
		a is not null && b is not null &&
		(ReferenceEquals(a, b) || a.Module == b.Module && a.MDToken.Raw == b.MDToken.Raw);

	public static IEnumerable<TypeSig> BaseTypes(TypeDef? typeDef)
	{
		if (typeDef is null || typeDef.BaseType is null)
			yield break;
		TypeSig? baseType = typeDef.ToTypeSig();
		int guard = 0;
		do {
			var genericArgs = baseType is GenericInstSig gis ? gis.GenericArguments : null;
			baseType = GenericArgumentResolver.Resolve(typeDef.BaseType.ToTypeSig(), genericArgs, null);
			if (baseType is null)
				yield break;
			yield return baseType;
			typeDef = typeDef.BaseType.ResolveTypeDef();
			if (typeDef is null)
				break;
		} while (typeDef.BaseType is not null && guard++ < 128);
	}

	public static IEnumerable<TypeSig> GetTypeAndBaseTypes(TypeDef? type)
	{
		if (type is null)
			yield break;
		yield return type.ToTypeSig();
		foreach (var baseType in BaseTypes(type))
			yield return baseType;
	}

	public static bool IsBaseType(TypeDef? baseType, TypeDef? derivedType, bool resolveTypeArguments)
	{
		if (baseType is null || derivedType is null)
			return false;
		if (resolveTypeArguments) {
			foreach (var t in BaseTypes(derivedType)) {
				if (SameDef(ResolveTypeDefOfSig(t), baseType))
					return true;
			}
			return false;
		}
		var comparable = baseType.ResolveTypeDef() ?? baseType;
		var current = derivedType;
		int guard = 0;
		while (current.BaseType is not null && guard++ < 128) {
			var resolved = current.BaseType.ResolveTypeDef();
			if (resolved is null)
				return false;
			if (SameDef(comparable, resolved))
				return true;
			current = resolved;
		}
		return false;
	}

	public static bool IsInterface(TypeDef? type) => type is not null && type.IsInterface;

	static bool MatchMethod(MethodDef? candidate, MethodBaseSig? candidateSig, MethodDef? method, MethodBaseSig? methodSig, bool compareReturnType)
	{
		if (candidate is null || candidateSig is null || method is null || methodSig is null)
			return false;
		if (!string.Equals(candidate.Name?.String, method.Name?.String, StringComparison.Ordinal))
			return false;
		var options = compareReturnType ? 0 : SigComparerOptions.DontCompareReturnType;
		return new SigComparer(options).Equals(candidateSig, methodSig);
	}

	public static IEnumerable<MethodDef> FindBaseMethods(MethodDef? method, TypeDef? declType, bool compareReturnType = true)
	{
		if (method is null || declType is null)
			yield break;
		foreach (var baseType in BaseTypes(declType)) {
			var baseTypeDef = ResolveTypeDefOfSig(baseType);
			if (baseTypeDef is null)
				continue;
			var genericArgs = baseType is GenericInstSig gis ? gis.GenericArguments : null;
			foreach (var baseMethod in baseTypeDef.Methods) {
				var baseSig = GenericArgumentResolver.Resolve(baseMethod.MethodSig, genericArgs, null);
				if (MatchMethod(baseMethod, baseSig, method, method.MethodSig, compareReturnType)) {
					yield return baseMethod;
					if (baseMethod.IsNewSlot == baseMethod.IsVirtual)
						yield break;
				}
			}
		}
	}

	public static bool IsBaseMethod(MethodDef? parentMethod, MethodDef? childMethod)
	{
		if (parentMethod is null || childMethod is null)
			return false;
		if (!string.Equals(parentMethod.Name?.String, childMethod.Name?.String, StringComparison.Ordinal))
			return false;
		var parentParams = parentMethod.MethodSig?.GetParamCount() ?? 0;
		var childParams = childMethod.MethodSig?.GetParamCount() ?? 0;
		if ((parentParams > 0 || childParams > 0) &&
			(parentParams == 0 || childParams == 0 || parentParams != childParams))
			return false;
		return FindBaseMethods(childMethod, childMethod.DeclaringType, true)
			.Any(m => CheckEquals(m, parentMethod));
	}

	public static bool MatchInterfaceMethod(MethodDef? candidate, MethodDef? method, ITypeDefOrRef? interfaceContextType)
	{
		if (candidate is null || method is null || interfaceContextType is null)
			return false;
		var genericInstSig = interfaceContextType.TryGetGenericInstSig();
		if (genericInstSig is not null) {
			var resolved = GenericArgumentResolver.Resolve(method.MethodSig, genericInstSig.GenericArguments, null);
			return MatchMethod(candidate, candidate.MethodSig, method, resolved, true);
		}
		return MatchMethod(candidate, candidate.MethodSig, method, method.MethodSig, true);
	}

	public static IEnumerable<PropertyDef> FindBaseProperties(PropertyDef? property, TypeDef? declType)
	{
		if (property is null || declType is null)
			yield break;
		bool isIndexer = IsIndexerProperty(property);
		foreach (var baseType in BaseTypes(declType)) {
			var baseTypeDef = ResolveTypeDefOfSig(baseType);
			if (baseTypeDef is null)
				continue;
			var genericArgs = baseType is GenericInstSig gis ? gis.GenericArguments : null;
			foreach (var baseProperty in baseTypeDef.Properties) {
				var baseSig = GenericArgumentResolver.Resolve(baseProperty.PropertySig, genericArgs, null);
				if (!MatchProperty(baseProperty, baseSig, property))
					continue;
				if (isIndexer != IsIndexerProperty(baseProperty))
					continue;
				yield return baseProperty;
				var anyAccessor = baseProperty.GetMethod ?? baseProperty.SetMethod;
				if (anyAccessor is not null && anyAccessor.IsNewSlot == anyAccessor.IsVirtual)
					yield break;
			}
		}
	}

	static bool MatchProperty(PropertyDef? candidate, MethodBaseSig? candidateSig, PropertyDef? property)
	{
		if (candidate is null || candidateSig is null || property is null)
			return false;
		if (!string.Equals(candidate.Name?.String, property.Name?.String, StringComparison.Ordinal))
			return false;
		return new SigComparer().Equals(candidateSig, property.PropertySig);
	}

	public static bool IsBaseProperty(PropertyDef? parentProperty, PropertyDef? childProperty)
	{
		if (parentProperty is null || childProperty is null)
			return false;
		if (!string.Equals(parentProperty.Name?.String, childProperty.Name?.String, StringComparison.Ordinal))
			return false;
		var parentParams = parentProperty.PropertySig?.GetParamCount() ?? 0;
		var childParams = childProperty.PropertySig?.GetParamCount() ?? 0;
		if ((parentParams > 0 || childParams > 0) &&
			(parentParams == 0 || childParams == 0 || parentParams != childParams))
			return false;
		return FindBaseProperties(childProperty, childProperty.DeclaringType)
			.Any(m => CheckEquals(m, parentProperty));
	}

	public static IEnumerable<EventDef> FindBaseEvents(EventDef? eventDef, TypeDef? declType)
	{
		if (eventDef is null || declType is null)
			yield break;
		var eventType = eventDef.EventType?.ToTypeSig();
		foreach (var baseType in BaseTypes(declType)) {
			var baseTypeDef = ResolveTypeDefOfSig(baseType);
			if (baseTypeDef is null)
				continue;
			var genericArgs = baseType is GenericInstSig gis ? gis.GenericArguments : null;
			foreach (var baseEvent in baseTypeDef.Events) {
				var baseEventSig = GenericArgumentResolver.Resolve(baseEvent.EventType?.ToTypeSig(), genericArgs, null);
				if (!MatchEvent(baseEvent, baseEventSig, eventDef, eventType))
					continue;
				yield return baseEvent;
				var anyAccessor = baseEvent.AddMethod ?? baseEvent.RemoveMethod ?? baseEvent.InvokeMethod;
				if (anyAccessor is not null && anyAccessor.IsNewSlot == anyAccessor.IsVirtual)
					yield break;
			}
		}
	}

	static bool MatchEvent(EventDef? candidate, TypeSig? candidateType, EventDef? evt, TypeSig? eventType)
	{
		if (candidate is null || candidateType is null || evt is null || eventType is null)
			return false;
		if (!string.Equals(candidate.Name?.String, evt.Name?.String, StringComparison.Ordinal))
			return false;
		return new SigComparer().Equals(candidateType, eventType);
	}

	public static bool IsBaseEvent(EventDef? parentEvent, EventDef? childEvent)
	{
		if (parentEvent is null || childEvent is null)
			return false;
		if (!string.Equals(parentEvent.Name?.String, childEvent.Name?.String, StringComparison.Ordinal))
			return false;
		return FindBaseEvents(childEvent, childEvent.DeclaringType)
			.Any(m => CheckEquals(m, parentEvent));
	}

	/// <summary>Finds the implemented interface context for a target interface type.</summary>
	public static ITypeDefOrRef? FindImplementedInterface(TypeDef? type, TypeDef? interfaceType)
	{
		if (type is null || interfaceType is null)
			return null;
		var seen = new HashSet<TypeDef>();
		foreach (var t in GetTypeAndBaseTypes(type)) {
			var td = ResolveTypeDefOfSig(t);
			if (td is null)
				break;
			if (!seen.Add(td))
				continue;
			var genericArgs = t is GenericInstSig gis ? gis.GenericArguments : null;
			foreach (var ii in td.Interfaces) {
				if (ii.Interface is null)
					continue;
				var resolvedSig = GenericArgumentResolver.Resolve(ii.Interface.ToTypeSig(), genericArgs, null);
				if (resolvedSig is null)
					continue;
				var ifaceRef = resolvedSig.ToTypeDefOrRef();
				var ifaceDef = (ii.Interface is TypeSpec ts ? ResolveTypeDefOfSig(ts.TypeSig) : null)
					?? ii.Interface.ResolveTypeDef();
				if (SameDef(ifaceDef, interfaceType))
					return ifaceRef;
				// Follow interface inheritance (class implements derived interface -> base interface).
				var inherited = FindInterfaceInHierarchy(ifaceRef, interfaceType, genericArgs, 0);
				if (inherited is not null)
					return inherited;
			}
		}
		return null;
	}

	static ITypeDefOrRef? FindInterfaceInHierarchy(ITypeDefOrRef ifaceRef, TypeDef target, IList<TypeSig>? outerArgs, int depth)
	{
		if (depth > 32)
			return null;
		var sig = ifaceRef.ToTypeSig();
		var def = ResolveTypeDefOfSig(sig) ?? ifaceRef.ResolveTypeDef();
		if (def is null)
			return null;
		if (SameDef(def, target))
			return ifaceRef;
		var args = sig is GenericInstSig gis ? gis.GenericArguments : outerArgs;
		foreach (var ii in def.Interfaces) {
			if (ii.Interface is null)
				continue;
			var resolvedSig = GenericArgumentResolver.Resolve(ii.Interface.ToTypeSig(), args, null);
			if (resolvedSig is null)
				continue;
			var nestedRef = resolvedSig.ToTypeDefOrRef();
			var found = FindInterfaceInHierarchy(nestedRef, target, args, depth + 1);
			if (found is not null)
				return found;
		}
		return null;
	}

	public static bool ImplementsInterface(TypeDef type, TypeDef interfaceType) =>
		FindImplementedInterface(type, interfaceType) is not null;

	public static IEnumerable<TypeDef> GetSubtypes(IEnumerable<TypeDef> allTypes, TypeDef target)
	{
		foreach (var type in allTypes) {
			if (SameDef(type, target))
				continue;
			if (target.IsInterface) {
				if (type.IsInterface) {
					if (ImplementsInterface(type, target))
						yield return type;
				}
				else if (ImplementsInterface(type, target)) {
					yield return type;
				}
			}
			else if (type.IsClass && IsBaseType(target, type, false)) {
				yield return type;
			}
		}
	}
}

internal static class AnalysisSignatureHelpers
{
	public static string NormalizeName(string? name) => AnalysisWorkspaceIndex.NormalizeTypeName(name);

	public static bool TypeRefMatches(IType? type, TypeDef target, int depth = 0)
	{
		if (type is null || depth > 64)
			return false;
		switch (type) {
			case TypeDef td:
				return AnalysisTypeHierarchy.SameDef(td, target);
			case TypeRef tr:
				return NormalizeName(tr.FullName) == NormalizeName(target.FullName);
			case TypeSpec ts:
				return TypeSigContains(ts.TypeSig, target, depth + 1);
			case TypeSig sig:
				return TypeSigContains(sig, target, depth + 1);
			default:
				if (type is ITypeDefOrRef tdr)
					return NormalizeName(tdr.FullName) == NormalizeName(target.FullName);
				return false;
		}
	}

	public static bool TypeSigContains(TypeSig? sig, TypeDef target, int depth = 0)
	{
		if (sig is null || depth > 64)
			return false;
		sig = sig.RemovePinnedAndModifiers();
		if (sig is null)
			return false;
		switch (sig) {
			case ByRefSig byRef:
				return TypeSigContains(byRef.Next, target, depth + 1);
			case PtrSig ptr:
				return TypeSigContains(ptr.Next, target, depth + 1);
			case SZArraySig szArray:
				return TypeSigContains(szArray.Next, target, depth + 1);
			case ArraySig array:
				return TypeSigContains(array.Next, target, depth + 1);
			case ValueArraySig valueArray:
				return TypeSigContains(valueArray.Next, target, depth + 1);
			case ModifierSig modifier:
				return TypeRefMatches(modifier.Modifier, target, depth + 1) || TypeSigContains(modifier.Next, target, depth + 1);
			case FnPtrSig fnPtr:
				return fnPtr.MethodSig is MethodSig ms && MethodSigContains(ms, target, depth + 1);
			case GenericInstSig genericInst:
				if (genericInst.GenericType is not null && TypeRefMatches(genericInst.GenericType, target, depth + 1))
					return true;
				foreach (var arg in genericInst.GenericArguments) {
					if (TypeSigContains(arg, target, depth + 1))
						return true;
				}
				return false;
		}
		if (sig.IsGenericParameter || sig.IsFunctionPointer || sig is FnPtrSig)
			return false;
		if (sig is TypeDefOrRefSig tdrSig)
			return TypeRefMatches(tdrSig.TypeDefOrRef, target, depth + 1);
		if (sig is CorLibTypeSig corLib) {
			var targetName = NormalizeName(target.FullName);
			return corLib.ElementType switch
			{
				ElementType.Void => targetName == "System.Void",
				ElementType.Boolean => targetName == "System.Boolean",
				ElementType.Char => targetName == "System.Char",
				ElementType.I1 => targetName == "System.SByte",
				ElementType.U1 => targetName == "System.Byte",
				ElementType.I2 => targetName == "System.Int16",
				ElementType.U2 => targetName == "System.UInt16",
				ElementType.I4 => targetName == "System.Int32",
				ElementType.U4 => targetName == "System.UInt32",
				ElementType.I8 => targetName == "System.Int64",
				ElementType.U8 => targetName == "System.UInt64",
				ElementType.R4 => targetName == "System.Single",
				ElementType.R8 => targetName == "System.Double",
				ElementType.String => targetName == "System.String",
				ElementType.Object => targetName == "System.Object",
				ElementType.I => targetName == "System.IntPtr",
				ElementType.U => targetName == "System.UIntPtr",
				ElementType.TypedByRef => targetName == "System.TypedReference",
				_ => NormalizeName(sig.FullName) == targetName,
			};
		}
		return TypeRefMatches(sig.ToTypeDefOrRef(), target, depth + 1) ||
			NormalizeName(sig.FullName) == NormalizeName(target.FullName);
	}

	public static bool MethodBaseSigContains(MethodBaseSig? sig, TypeDef target, int depth = 0)
	{
		if (sig is null || depth > 64)
			return false;
		if (TypeSigContains(sig.RetType, target, depth + 1))
			return true;
		if (sig.Params is not null) {
			foreach (var p in sig.Params) {
				if (TypeSigContains(p, target, depth + 1))
					return true;
			}
		}
		if (sig.ParamsAfterSentinel is not null) {
			foreach (var p in sig.ParamsAfterSentinel) {
				if (TypeSigContains(p, target, depth + 1))
					return true;
			}
		}
		return false;
	}

	public static bool MethodSigContains(MethodSig? sig, TypeDef target, int depth = 0) =>
		MethodBaseSigContains(sig, target, depth);

	public static bool FieldSigContains(FieldSig? sig, TypeDef target) =>
		sig is not null && TypeSigContains(sig.Type, target);

	public static bool MethodOperandReferencesType(IMethod? method, TypeDef target, int depth = 0)
	{
		if (method is null || depth > 16)
			return false;
		if (method is MethodSpec ms) {
			if (ms.Instantiation is GenericInstMethodSig gims) {
				foreach (var arg in gims.GenericArguments) {
					if (TypeSigContains(arg, target, depth + 1))
						return true;
				}
			}
			return MethodOperandReferencesType(ms.Method, target, depth + 1);
		}
		if (!TypeRefMatches(method.DeclaringType, target, depth + 1))
			return false;
		return true;
	}

	public static bool FieldOperandReferencesType(IField? field, TypeDef target)
	{
		if (field is null || !field.IsField)
			return false;
		if (TypeRefMatches(field.DeclaringType, target))
			return true;
		return FieldSigContains(field.FieldSig, target);
	}

	public static bool AttributeTypeMatches(CustomAttribute? attribute, TypeDef target)
	{
		if (attribute?.AttributeType is null)
			return false;
		if (TypeRefMatches(attribute.AttributeType, target))
			return true;
		return NormalizeName(attribute.AttributeType.FullName) == NormalizeName(target.FullName);
	}

	public static bool CustomAttributesContainType(IHasCustomAttribute? hca, TypeDef target)
	{
		if (hca is null)
			return false;
		try {
			foreach (var ca in hca.CustomAttributes) {
				if (AttributeTypeMatches(ca, target))
					return true;
				foreach (var arg in ca.ConstructorArguments) {
					if (CAArgumentContainsType(arg, target, 0))
						return true;
				}
				foreach (var named in ca.NamedArguments) {
					if (CAArgumentContainsType(named.Argument, target, 0) || TypeSigContains(named.Type, target))
						return true;
				}
			}
		}
		catch {
			// Malformed attribute blobs are ignored.
		}
		return false;
	}

	public static bool CAArgumentContainsType(CAArgument? arg, TypeDef target, int depth)
	{
		if (arg is not CAArgument a || depth > 20)
			return false;
		if (TypeSigContains(a.Type, target))
			return true;
		return CAValueContainsType(a.Value, target, depth + 1);
	}

	public static bool CAValueContainsType(object? value, TypeDef target, int depth)
	{
		if (value is null || depth > 20)
			return false;
		switch (value) {
			case TypeSig sig:
				return TypeSigContains(sig, target);
			case ITypeDefOrRef tdr:
				return TypeRefMatches(tdr, target);
			case CAArgument arg:
				return CAArgumentContainsType(arg, target, depth + 1);
			case IEnumerable<CAArgument> args:
				foreach (var a in args) {
					if (CAArgumentContainsType(a, target, depth + 1))
						return true;
				}
				return false;
			case IEnumerable enumerable when value is not string:
				foreach (var item in enumerable) {
					if (item is CAArgument ca && CAArgumentContainsType(ca, target, depth + 1))
						return true;
					if (item is TypeSig ts && TypeSigContains(ts, target))
						return true;
				}
				return false;
		}
		return false;
	}

	public static bool MethodImplementsInterfaceSignature(MethodDef candidate, MethodDef interfaceMethod)
	{
		if (!string.Equals(candidate.Name?.String, interfaceMethod.Name?.String, StringComparison.Ordinal))
			return false;
		return new SigComparer().Equals(candidate.MethodSig, interfaceMethod.MethodSig);
	}
}
