using System.Text;
using dnlib.DotNet;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Shared metadata helpers for the C# editor: canonical type names, signature keys and
/// classification of Roslyn-injected helper types.
/// </summary>
internal static class CSharpEditorMetadataHelpers
{
	internal static readonly HashSet<string> KnownInjectedAttributeNames = new(StringComparer.Ordinal)
	{
		"Microsoft.CodeAnalysis.EmbeddedAttribute",
		"System.Runtime.CompilerServices.NullableAttribute",
		"System.Runtime.CompilerServices.NullableContextAttribute",
		"System.Runtime.CompilerServices.NullablePublicOnlyAttribute",
		"System.Runtime.CompilerServices.RefSafetyRulesAttribute",
		"System.Runtime.CompilerServices.IsReadOnlyAttribute",
		"System.Runtime.CompilerServices.IsByRefLikeAttribute",
		"System.Runtime.CompilerServices.IsUnmanagedAttribute",
		"System.Runtime.CompilerServices.RequiresLocationAttribute",
		"System.Runtime.CompilerServices.ScopedRefAttribute",
		"System.Runtime.CompilerServices.CompilerFeatureRequiredAttribute",
		"System.Runtime.CompilerServices.ParamCollectionAttribute",
		"System.Runtime.CompilerServices.RequiredMemberAttribute",
		"System.Diagnostics.CodeAnalysis.ExperimentalAttribute",
	};

	internal static bool IsGlobalModuleType(TypeDef type) =>
		type.IsGlobalModuleType || string.Equals(type.Name?.String, "<Module>", StringComparison.Ordinal);

	internal static bool IsCompilerGeneratedName(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return false;
		return name[0] == '<' || name.Contains("<>", StringComparison.Ordinal);
	}

	internal static bool HasCustomAttribute(IHasCustomAttribute? provider, string attributeTypeFullName)
	{
		if (provider is null || !provider.HasCustomAttributes)
			return false;
		foreach (var ca in provider.CustomAttributes)
		{
			if (string.Equals(GetCustomAttributeTypeFullName(ca), attributeTypeFullName, StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	internal static bool IsCompilerInjectedTopLevelType(TypeDef type)
	{
		if (IsGlobalModuleType(type))
			return true;
		var fullName = GetTypeDefFullName(type);
		if (KnownInjectedAttributeNames.Contains(fullName))
			return true;
		var name = type.Name?.String ?? "";
		if (name.StartsWith("<", StringComparison.Ordinal))
			return true;
		var ns = type.Namespace?.String ?? "";
		if ((ns == "Microsoft.CodeAnalysis" || ns == "System.Runtime.CompilerServices" || ns == "System.Diagnostics.CodeAnalysis") &&
			name.EndsWith("Attribute", StringComparison.Ordinal) &&
			(HasCustomAttribute(type, "Microsoft.CodeAnalysis.EmbeddedAttribute") ||
			 HasCustomAttribute(type, "System.Runtime.CompilerServices.CompilerGeneratedAttribute")))
			return true;
		return false;
	}

	internal static string GetTypeDefFullName(TypeDef type)
	{
		if (type.DeclaringType is { } declaring)
			return GetTypeDefFullName(declaring) + "/" + (type.Name?.String ?? "");
		var ns = type.Namespace?.String;
		var name = type.Name?.String ?? "";
		return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
	}

	internal static string GetTypeRefFullName(TypeRef typeRef)
	{
		if (typeRef.DeclaringType is { } declaring)
			return GetTypeDefOrRefFullName(declaring) + "/" + (typeRef.Name?.String ?? "");
		var ns = typeRef.Namespace?.String;
		var name = typeRef.Name?.String ?? "";
		return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
	}

	internal static string GetTypeDefOrRefFullName(ITypeDefOrRef type)
	{
		return type switch
		{
			TypeDef td => GetTypeDefFullName(td),
			TypeRef tr => GetTypeRefFullName(tr),
			TypeSpec ts => GetTypeSpecName(ts),
			_ => type.FullName ?? "",
		};
	}

	private static string GetTypeSpecName(TypeSpec ts)
	{
		var sig = ts.TypeSig;
		if (sig is GenericInstSig gi)
			return GetTypeDefOrRefFullName(gi.GenericType.TypeDefOrRef);
		if (sig is TypeDefOrRefSig tdr)
			return GetTypeDefOrRefFullName(tdr.TypeDefOrRef);
		return sig?.FullName ?? ts.FullName ?? "";
	}

	internal static string GetCustomAttributeTypeFullName(CustomAttribute ca)
	{
		if (ca.Constructor is MemberRef mr && mr.DeclaringType is not null)
			return GetTypeDefOrRefFullName(mr.DeclaringType);
		if (ca.Constructor is MethodDef md && md.DeclaringType is not null)
			return GetTypeDefFullName(md.DeclaringType);
		if (ca.AttributeType is not null)
			return GetTypeDefOrRefFullName(ca.AttributeType);
		return "";
	}

	internal static string GetElementTypeKey(ElementType elementType) => elementType switch
	{
		ElementType.Void => "System.Void",
		ElementType.Boolean => "System.Boolean",
		ElementType.Char => "System.Char",
		ElementType.I1 => "System.SByte",
		ElementType.U1 => "System.Byte",
		ElementType.I2 => "System.Int16",
		ElementType.U2 => "System.UInt16",
		ElementType.I4 => "System.Int32",
		ElementType.U4 => "System.UInt32",
		ElementType.I8 => "System.Int64",
		ElementType.U8 => "System.UInt64",
		ElementType.R4 => "System.Single",
		ElementType.R8 => "System.Double",
		ElementType.String => "System.String",
		ElementType.Object => "System.Object",
		ElementType.I => "System.IntPtr",
		ElementType.U => "System.UIntPtr",
		ElementType.TypedByRef => "System.TypedReference",
		_ => elementType.ToString(),
	};

	internal static string GetTypeSigKey(TypeSig? sig)
	{
		if (sig is null)
			return "";
		sig = sig.RemovePinnedAndModifiers();
		try
		{
			return sig switch
			{
				CorLibTypeSig corLib => GetElementTypeKey(corLib.ElementType),
				ClassSig cs => GetTypeDefOrRefFullName(cs.TypeDefOrRef),
				ValueTypeSig vs => GetTypeDefOrRefFullName(vs.TypeDefOrRef),
				GenericInstSig gi => GetTypeDefOrRefFullName(gi.GenericType.TypeDefOrRef) + "<" +
					string.Join(",", gi.GenericArguments.Select(GetTypeSigKey)) + ">",
				SZArraySig sz => GetTypeSigKey(sz.Next) + "[]",
				ArraySig arr => GetTypeSigKey(arr.Next) + "[" + new string(',', Math.Max(0, (int)arr.Rank - 1)) + "]",
				PtrSig ptr => GetTypeSigKey(ptr.Next) + "*",
				ByRefSig byRef => GetTypeSigKey(byRef.Next) + "&",
				GenericVar gv => "!" + gv.Number,
				GenericMVar gm => "!!" + gm.Number,
				FnPtrSig fnPtr => "fnptr(" + GetMethodSigKey(fnPtr.MethodSig) + ")",
				_ => sig.ElementType + ":" + sig.FullName,
			};
		}
		catch
		{
			return sig.FullName ?? sig.ElementType.ToString();
		}
	}

	internal static string GetMethodSigKey(MethodBaseSig? sig, bool includeReturn = false)
	{
		if (sig is null)
			return "";
		var sb = new StringBuilder();
		sb.Append(sig.HasThis ? "instance(" : "static(");
		foreach (var p in sig.Params)
			sb.Append(GetTypeSigKey(p)).Append(',');
		sb.Append(')');
		if (includeReturn)
			sb.Append("->").Append(GetTypeSigKey(sig.RetType));
		return sb.ToString();
	}

	internal static string GetMethodKey(MethodDef method, bool includeReturn = false)
	{
		var sb = new StringBuilder();
		sb.Append(method.Name?.String ?? "");
		sb.Append('`').Append(method.GenericParameters.Count);
		sb.Append(GetMethodSigKey(method.MethodSig, includeReturn));
		return sb.ToString();
	}

	internal static string GetMethodSigLookupKey(string name, uint genericParamCount, MethodBaseSig? sig, bool includeReturn = false)
	{
		var sb = new StringBuilder();
		sb.Append(name);
		sb.Append('`').Append(genericParamCount);
		sb.Append(GetMethodSigKey(sig, includeReturn));
		return sb.ToString();
	}

	internal static string GetPropertyKey(PropertyDef property, bool includeReturn = false)
	{
		var sb = new StringBuilder();
		sb.Append(property.Name?.String ?? "");
		sb.Append(GetMethodSigKey(property.PropertySig, includeReturn));
		return sb.ToString();
	}
}
