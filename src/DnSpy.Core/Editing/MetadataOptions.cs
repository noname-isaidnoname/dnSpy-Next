using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>Kind of a manifest resource.</summary>
public enum MetadataResourceKind
{
	Embedded,
	AssemblyLinked,
	Linked,
}

/// <summary>Entry point selection for module metadata editing.</summary>
public enum MetadataEntryPointKind
{
	None,
	Managed,
	Native,
}

/// <summary>One constructor argument of a custom attribute.</summary>
public sealed class CustomAttributeArgumentOptions
{
	/// <summary>Type of the argument (C#-style or full name, e.g. <c>string</c>, <c>int</c>, <c>System.Type</c>).</summary>
	public string Type { get; set; } = "System.String";
	/// <summary>Text representation of the value (string, number, bool, type name, enum value or <c>{ F1=v1, ... }</c> struct literal).</summary>
	public string Value { get; set; } = "";
	/// <summary>Recursive struct field values (dnlib field declaration order) when this argument is a struct.</summary>
	public List<CustomAttributeNamedArgumentOptions>? Fields { get; set; }
	/// <summary>Recursive array/object-array elements when this argument is an array.</summary>
	public List<CustomAttributeArgumentOptions>? Elements { get; set; }
	/// <summary>True when this row is an unchanged copy of an existing argument (preserves original value).</summary>
	public bool IsUnchanged { get; set; }
}

/// <summary>One named field/property argument of a custom attribute.</summary>
public sealed class CustomAttributeNamedArgumentOptions
{
	public bool IsField { get; set; }
	public string Name { get; set; } = "";
	public string Type { get; set; } = "System.String";
	public string Value { get; set; } = "";
	/// <summary>Recursive value model for struct/array/nested arguments (null falls back to <see cref="Value"/>).</summary>
	public CustomAttributeArgumentOptions? Argument { get; set; }
	public bool IsUnchanged { get; set; }
	public int? ExistingIndex { get; set; }
}

/// <summary>Options for creating or editing a custom attribute.</summary>
public sealed class CustomAttributeOptions
{
	/// <summary>Attribute type full name, e.g. <c>System.ObsoleteAttribute</c>.</summary>
	public string? ConstructorType { get; set; }
	/// <summary>Parameter type names of the constructor. Used for raw data and synthesized references.</summary>
	public List<string> ConstructorParameterTypes { get; set; } = new();
	public List<CustomAttributeArgumentOptions> ConstructorArguments { get; set; } = new();
	public List<CustomAttributeNamedArgumentOptions> NamedArguments { get; set; } = new();
	/// <summary>Raw attribute blob. When set, argument lists are ignored.</summary>
	public byte[]? RawData { get; set; }
	/// <summary>Display text shown in the editor rows.</summary>
	public string DisplayText { get; set; } = "";
	/// <summary>Index of the original attribute when editing an existing entity.</summary>
	public int? ExistingIndex { get; set; }
	/// <summary>True when the row is an unchanged copy of an existing attribute (preserves raw data exactly).</summary>
	public bool IsUnchanged { get; set; }
}

/// <summary>One security attribute inside a declarative security row.</summary>
public sealed class SecurityAttributeOptions
{
	public string Type { get; set; } = "";
	public List<CustomAttributeNamedArgumentOptions> NamedArguments { get; set; } = new();
	public string DisplayText { get; set; } = "";
	public int? ExistingIndex { get; set; }
	public bool IsUnchanged { get; set; }
}

/// <summary>Options for creating or editing a declarative security entry.</summary>
public sealed class DeclSecurityOptions
{
	public SecurityAction Action { get; set; } = SecurityAction.Demand;
	public List<SecurityAttributeOptions> SecurityAttributes { get; set; } = new();
	public List<CustomAttributeOptions> CustomAttributes { get; set; } = new();
	/// <summary>When non-null, creates the declaration from .NET 1.x permission-set XML.</summary>
	public string? Xml { get; set; }
	public string DisplayText { get; set; } = "";
	public int? ExistingIndex { get; set; }
	public bool IsUnchanged { get; set; }
}

/// <summary>One interface implementation with optional custom attributes.</summary>
public sealed class InterfaceImplOptions
{
	public string TypeName { get; set; } = "";
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
	public string DisplayText { get; set; } = "";
	public int? ExistingIndex { get; set; }
	public bool IsUnchanged { get; set; }
}

/// <summary>Options for an ImplMap row (P/Invoke mapping).</summary>
public sealed class ImplMapOptions
{
	public string ModuleName { get; set; } = "";
	public string Name { get; set; } = "";
	public PInvokeAttributes Attributes { get; set; } = PInvokeAttributes.CallConvWinapi | PInvokeAttributes.CharSetNotSpec |
		PInvokeAttributes.BestFitUseAssem | PInvokeAttributes.ThrowOnUnmappableCharUseAssem;
}

/// <summary>Options for a field marshal descriptor.</summary>
public sealed class MarshalTypeOptions
{
	/// <summary>dnlib <see cref="dnlib.DotNet.NativeType"/> name, or empty/null for no marshal info.</summary>
	public string? NativeType { get; set; }
	public byte[]? RawData { get; set; }
	public uint? Size { get; set; }
	public string? ElementType { get; set; }
	public uint? ParamNumber { get; set; }
	public uint? NumElements { get; set; }
	public uint? Flags { get; set; }
	public string? VariantType { get; set; }
	public string? UserDefinedSubType { get; set; }
	public string? Guid { get; set; }
	public string? NativeTypeName { get; set; }
	public string? CustomMarshalerType { get; set; }
	public string? Cookie { get; set; }
	public uint? IidParamIndex { get; set; }
}

/// <summary>One explicit method override (MethodImpl) entry.</summary>
public sealed class MethodOverrideOptions
{
	public int? MethodDeclarationToken { get; set; }
	public int? MethodBodyToken { get; set; }
	/// <summary>Fallback display/name for an existing override that does not reference a local method.</summary>
	public string? MethodDeclarationName { get; set; }
	public string? MethodBodyName { get; set; }
	/// <summary>External method declaration descriptor (workspace method imported as a MemberRef).</summary>
	public string? MethodDeclarationParentType { get; set; }
	public string? MethodDeclarationParentAssembly { get; set; }
	public string? MethodDeclarationMemberName { get; set; }
	public string? MethodDeclarationReturnType { get; set; }
	public List<string>? MethodDeclarationParameterTypes { get; set; }
	public bool MethodDeclarationHasThis { get; set; } = true;
	public CallingConvention? MethodDeclarationCallingConvention { get; set; }
	public int? ExistingIndex { get; set; }
	public bool IsUnchanged { get; set; }
}

/// <summary>Options for editing the module header, PE and metadata flags.</summary>
public sealed class ModuleMetadataOptions
{
	public string Name { get; set; } = "";
	public ModuleKind Kind { get; set; } = ModuleKind.Dll;
	public Guid? Mvid { get; set; }
	public Guid? EncId { get; set; }
	public Guid? EncBaseId { get; set; }
	public string? RuntimeVersion { get; set; }
	public ushort? TablesHeaderVersion { get; set; }
	public uint? Cor20HeaderRuntimeVersion { get; set; }
	public ComImageFlags Cor20HeaderFlags { get; set; }
	public Machine Machine { get; set; }
	public Characteristics Characteristics { get; set; }
	public DllCharacteristics DllCharacteristics { get; set; }
	public MetadataEntryPointKind EntryPointKind { get; set; }
	public int? ManagedEntryPointToken { get; set; }
	public uint? NativeEntryPointRva { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing a manifest resource.</summary>
public sealed class ResourceOptions
{
	public MetadataResourceKind Kind { get; set; } = MetadataResourceKind.Embedded;
	public string Name { get; set; } = "";
	public ManifestResourceAttributes Attributes { get; set; } = ManifestResourceAttributes.Public;
	public byte[] Data { get; set; } = Array.Empty<byte>();
	/// <summary>
	/// Optional editable elements for an embedded .resources container. When non-null the
	/// container is serialized from these elements with dnlib's ResourceWriter instead of using
	/// <see cref="Data"/> verbatim.
	/// </summary>
	public List<ResourceElementOptions>? Elements { get; set; }
	public string? AssemblyName { get; set; }
	public Version? AssemblyVersion { get; set; }
	public string? AssemblyCulture { get; set; }
	public string? AssemblyPublicKeyToken { get; set; }
	public string? FileName { get; set; }
	public byte[] FileHash { get; set; } = Array.Empty<byte>();
	public bool FileContainsNoMetadata { get; set; } = true;
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for one generic parameter when creating or editing a type or method.</summary>
public sealed class GenericParamOptions
{
	public string Name { get; set; } = "";
	public GenericParamAttributes Flags { get; set; }
	public List<string> Constraints { get; set; } = new();
	/// <summary>Optional <see cref="GenericParam.Kind"/> base type/constraint (for example <c>System.ValueType</c> or <c>System.Object</c>).</summary>
	public string? Kind { get; set; }
	/// <summary>Custom attributes. Null preserves existing attributes on edit; empty removes all.</summary>
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }

	public bool AllowByRefLike
	{
		get => (Flags & GenericParamAttributes.AllowByRefLike) != 0;
		set => Flags = value ? Flags | GenericParamAttributes.AllowByRefLike : Flags & ~GenericParamAttributes.AllowByRefLike;
	}

	public bool Covariant
	{
		get => (Flags & GenericParamAttributes.VarianceMask) == GenericParamAttributes.Covariant;
		set
		{
			Flags = (Flags & ~GenericParamAttributes.VarianceMask) |
				(value ? GenericParamAttributes.Covariant : (GenericParamAttributes)0);
		}
	}

	public bool Contravariant
	{
		get => (Flags & GenericParamAttributes.VarianceMask) == GenericParamAttributes.Contravariant;
		set
		{
			Flags = (Flags & ~GenericParamAttributes.VarianceMask) |
				(value ? GenericParamAttributes.Contravariant : (GenericParamAttributes)0);
		}
	}

	public bool ReferenceTypeConstraint
	{
		get => (Flags & GenericParamAttributes.ReferenceTypeConstraint) != 0;
		set
		{
			Flags = value ? Flags | GenericParamAttributes.ReferenceTypeConstraint : Flags & ~GenericParamAttributes.ReferenceTypeConstraint;
		}
	}

	public bool NotNullableValueTypeConstraint
	{
		get => (Flags & GenericParamAttributes.NotNullableValueTypeConstraint) != 0;
		set
		{
			Flags = value ? Flags | GenericParamAttributes.NotNullableValueTypeConstraint : Flags & ~GenericParamAttributes.NotNullableValueTypeConstraint;
		}
	}

	public bool DefaultConstructorConstraint
	{
		get => (Flags & GenericParamAttributes.DefaultConstructorConstraint) != 0;
		set
		{
			Flags = value ? Flags | GenericParamAttributes.DefaultConstructorConstraint : Flags & ~GenericParamAttributes.DefaultConstructorConstraint;
		}
	}
}

/// <summary>Options for one method parameter.</summary>
public sealed class ParameterOptions
{
	public string Name { get; set; } = "";
	/// <summary>C#-style or full type name, including <c>ref</c>/<c>out</c>/<c>in</c> prefixes.</summary>
	public string Type { get; set; } = "System.Int32";
	public ParamAttributes Attributes { get; set; }
	/// <summary>True when the caller explicitly specified <see cref="Attributes"/> (including clearing bits).</summary>
	public bool AttributesSpecified { get; set; }
	/// <summary>Explicit parameter row sequence (0 is the return parameter). Null uses the positional sequence.</summary>
	public ushort? Sequence { get; set; }
	public bool HasDefault { get; set; }
	public object? DefaultValue { get; set; }
	public ElementType? DefaultValueType { get; set; }
	/// <summary>Marshal descriptor. Null preserves existing marshal info unless <see cref="MarshalTypeSpecified"/> is true.</summary>
	public MarshalTypeOptions? MarshalType { get; set; }
	public bool MarshalTypeSpecified { get; set; }
	/// <summary>Custom attributes. Null preserves existing attributes on edit; empty removes all.</summary>
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing a TypeDef.</summary>
public sealed class TypeDefOptions
{
	public string Namespace { get; set; } = "";
	public string Name { get; set; } = "";
	public TypeAttributes Attributes { get; set; } =
		TypeAttributes.Public | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass;
	/// <summary>Base type name (for example <c>System.Object</c>). Empty or null means no base type.</summary>
	public string? BaseType { get; set; } = "System.Object";
	public ushort? PackingSize { get; set; }
	public uint? ClassSize { get; set; }
	public List<GenericParamOptions> GenericParameters { get; set; } = new();
	/// <summary>Legacy interface type names implemented by the type.</summary>
	public List<string> Interfaces { get; set; } = new();
	/// <summary>Interface implementations with custom attributes. Null preserves existing interfaces on edit.</summary>
	public List<InterfaceImplOptions>? InterfaceImpls { get; set; }
	/// <summary>Custom attributes. Null preserves existing attributes on edit; empty removes all.</summary>
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
	/// <summary>Declarative security entries. Null preserves existing entries on edit; empty removes all.</summary>
	public List<DeclSecurityOptions>? DeclSecurities { get; set; }
}

/// <summary>Options for creating or editing a MethodDef.</summary>
public sealed class MethodDefOptions
{
	public string Name { get; set; } = "";
	public MethodAttributes Attributes { get; set; } = MethodAttributes.Public | MethodAttributes.HideBySig;
	public MethodImplAttributes ImplAttributes { get; set; } = MethodImplAttributes.IL | MethodImplAttributes.Managed;
	public string ReturnType { get; set; } = "System.Void";
	public List<ParameterOptions> Parameters { get; set; } = new();
	public List<GenericParamOptions> GenericParameters { get; set; } = new();
	/// <summary>When set overrides the HasThis flag normally derived from <see cref="Attributes"/>.</summary>
	public bool? HasThis { get; set; }
	public bool ExplicitThis { get; set; }
	/// <summary>Base calling convention (without HasThis/Generic/ExplicitThis flags).</summary>
	public CallingConvention? CallingConvention { get; set; }
	/// <summary>Explicit Generic calling-convention flag override. Null derives it from the generic parameters/count.</summary>
	public bool? GenericFlag { get; set; }
	/// <summary>Explicit method signature generic parameter count. Null uses the GenericParameters count.</summary>
	public uint? GenericParameterCount { get; set; }
	/// <summary>Number of leading parameters before the vararg sentinel. Null means no sentinel.</summary>
	public int? SentinelParameterIndex { get; set; }
	public ImplMapOptions? ImplMap { get; set; }
	public bool ImplMapSpecified { get; set; }
	public List<MethodOverrideOptions>? Overrides { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
	public List<DeclSecurityOptions>? DeclSecurities { get; set; }
}

/// <summary>Options for creating or editing a FieldDef.</summary>
public sealed class FieldDefOptions
{
	public string Name { get; set; } = "";
	public FieldAttributes Attributes { get; set; } = FieldAttributes.Public;
	public string FieldType { get; set; } = "System.Int32";
	public bool HasConstant { get; set; }
	public object? ConstantValue { get; set; }
	public ElementType? ConstantType { get; set; }
	public uint? FieldOffset { get; set; }
	public MarshalTypeOptions? MarshalType { get; set; }
	public bool MarshalTypeSpecified { get; set; }
	public ImplMapOptions? ImplMap { get; set; }
	public bool ImplMapSpecified { get; set; }
	public bool FieldRvaSpecified { get; set; }
	public byte[]? InitialValue { get; set; }
	public uint? RVA { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing a PropertyDef.</summary>
public sealed class PropertyDefOptions
{
	public string Name { get; set; } = "";
	public PropertyAttributes Attributes { get; set; }
	public string ReturnType { get; set; } = "System.Int32";
	public bool HasThis { get; set; } = true;
	public List<string> IndexParameterTypes { get; set; } = new();
	public int? GetterMethodToken { get; set; }
	public int? SetterMethodToken { get; set; }
	public List<int> GetterMethodTokens { get; set; } = new();
	public List<int> SetterMethodTokens { get; set; } = new();
	public List<int> OtherMethodTokens { get; set; } = new();
	public bool HasDefault { get; set; }
	public object? DefaultValue { get; set; }
	public ElementType? DefaultValueType { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing an EventDef.</summary>
public sealed class EventDefOptions
{
	public string Name { get; set; } = "";
	public EventAttributes Attributes { get; set; }
	public string EventType { get; set; } = "System.EventHandler";
	public int? AddMethodToken { get; set; }
	public int? RemoveMethodToken { get; set; }
	public int? InvokeMethodToken { get; set; }
	public List<int> OtherMethodTokens { get; set; } = new();
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for editing assembly manifest metadata.</summary>
public sealed class AssemblyMetadataOptions
{
	public string Name { get; set; } = "";
	public Version Version { get; set; } = new(0, 0, 0, 0);
	public string? Culture { get; set; } = "";
	public AssemblyHashAlgorithm HashAlgorithm { get; set; } = AssemblyHashAlgorithm.SHA1;
	public AssemblyAttributes Attributes { get; set; }
	public byte[] PublicKey { get; set; } = Array.Empty<byte>();
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
	public List<DeclSecurityOptions>? DeclSecurities { get; set; }
}

/// <summary>Options for duplicating an entity. <see cref="Namespace"/> only applies to types.</summary>
public sealed class DuplicateOptions
{
	public string Name { get; set; } = "";
	public string? Namespace { get; set; }
}

/// <summary>Parses constant text values for fields, property defaults and parameters.</summary>
public static class ConstantValueParser
{
	public static readonly IReadOnlyList<string> Kinds = new[]
	{
		"Auto", "Null", "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32",
		"Int64", "UInt64", "Single", "Double", "String",
	};

	public static bool TryParse(string? text, string? kind, TypeSig? targetType, out object? value, out ElementType elementType, out string? error)
	{
		value = null;
		elementType = ElementType.Class;
		error = null;
		kind = string.IsNullOrWhiteSpace(kind) ? "Auto" : kind!.Trim();

		if (string.Equals(kind, "Auto", StringComparison.OrdinalIgnoreCase))
		{
			var inferred = TryInferElementType(targetType);
			if (inferred is null)
			{
				error = "The constant type cannot be inferred from the target type. Select a constant kind explicitly.";
				return false;
			}
			kind = KindForElementType(inferred.Value);
			if (kind is null)
			{
				error = $"Constants of element type {inferred.Value} are not supported.";
				return false;
			}
			elementType = inferred.Value;
		}

		text ??= "";
		try
		{
			switch (kind!.ToLowerInvariant())
			{
			case "null":
				value = null;
				elementType = ElementType.Class;
				return true;
			case "boolean":
				elementType = ElementType.Boolean;
				if (bool.TryParse(text.Trim(), out var b)) { value = b; return true; }
				if (text.Trim() == "1") { value = true; return true; }
				if (text.Trim() == "0") { value = false; return true; }
				error = $"'{text}' is not a valid Boolean constant.";
				return false;
			case "char":
				elementType = ElementType.Char;
				if (!TryParseChar(text, out var ch))
				{
					error = $"'{text}' is not a valid Char constant.";
					return false;
				}
				value = ch;
				return true;
			case "sbyte":
				elementType = ElementType.I1;
				if (TryParseInteger(text, out var i1) && i1 >= sbyte.MinValue && i1 <= sbyte.MaxValue) { value = (sbyte)i1; return true; }
				error = $"'{text}' is not a valid SByte constant.";
				return false;
			case "byte":
				elementType = ElementType.U1;
				if (TryParseInteger(text, out var u1) && u1 >= byte.MinValue && u1 <= byte.MaxValue) { value = (byte)u1; return true; }
				error = $"'{text}' is not a valid Byte constant.";
				return false;
			case "int16":
				elementType = ElementType.I2;
				if (TryParseInteger(text, out var i2) && i2 >= short.MinValue && i2 <= short.MaxValue) { value = (short)i2; return true; }
				error = $"'{text}' is not a valid Int16 constant.";
				return false;
			case "uint16":
				elementType = ElementType.U2;
				if (TryParseInteger(text, out var u2) && u2 >= ushort.MinValue && u2 <= ushort.MaxValue) { value = (ushort)u2; return true; }
				error = $"'{text}' is not a valid UInt16 constant.";
				return false;
			case "int32":
				elementType = ElementType.I4;
				if (TryParseInteger(text, out var i4) && i4 >= int.MinValue && i4 <= int.MaxValue) { value = (int)i4; return true; }
				error = $"'{text}' is not a valid Int32 constant.";
				return false;
			case "uint32":
				elementType = ElementType.U4;
				if (TryParseInteger(text, out var u4) && u4 >= uint.MinValue && u4 <= uint.MaxValue) { value = (uint)u4; return true; }
				error = $"'{text}' is not a valid UInt32 constant.";
				return false;
			case "int64":
				elementType = ElementType.I8;
				if (TryParseInteger(text, out var i8)) { value = (long)i8; return true; }
				error = $"'{text}' is not a valid Int64 constant.";
				return false;
			case "uint64":
				elementType = ElementType.U8;
				if (ulong.TryParse(StripIntegerSuffix(text.Trim()), NumberStyles.Integer | NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var u8)) { value = u8; return true; }
				if (ulong.TryParse(StripIntegerSuffix(text.Trim()), NumberStyles.Integer, CultureInfo.InvariantCulture, out u8)) { value = u8; return true; }
				error = $"'{text}' is not a valid UInt64 constant.";
				return false;
			case "single":
				elementType = ElementType.R4;
				if (float.TryParse(StripFloatSuffix(text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) { value = f; return true; }
				error = $"'{text}' is not a valid Single constant.";
				return false;
			case "double":
				elementType = ElementType.R8;
				if (double.TryParse(StripFloatSuffix(text.Trim()), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) { value = d; return true; }
				error = $"'{text}' is not a valid Double constant.";
				return false;
			case "string":
				elementType = ElementType.String;
				value = text;
				return true;
			default:
				error = $"Unknown constant kind '{kind}'.";
				return false;
			}
		}
		catch (Exception ex) when (ex is FormatException or OverflowException)
		{
			error = $"Invalid constant value '{text}': {ex.Message}";
			return false;
		}
	}

	private static ElementType? TryInferElementType(TypeSig? targetType)
	{
		if (targetType is null)
			return null;
		var sig = targetType.RemovePinnedAndModifiers();
		if (sig is ByRefSig byRef)
			sig = byRef.Next.RemovePinnedAndModifiers();
		if (sig is CorLibTypeSig corLib)
			return corLib.ElementType;
		if (sig is TypeDefOrRefSig tdr)
		{
			var fullName = tdr.FullName;
			var alias = fullName switch
			{
				"System.String" => ElementType.String,
				"System.Boolean" => ElementType.Boolean,
				"System.Char" => ElementType.Char,
				"System.Single" => ElementType.R4,
				"System.Double" => ElementType.R8,
				"System.Int32" => ElementType.I4,
				"System.UInt32" => ElementType.U4,
				"System.Int64" => ElementType.I8,
				"System.UInt64" => ElementType.U8,
				"System.Int16" => ElementType.I2,
				"System.UInt16" => ElementType.U2,
				"System.Byte" => ElementType.U1,
				"System.SByte" => ElementType.I1,
				_ => (ElementType?)null,
			};
			if (alias is not null)
				return alias;
			var td = tdr.TypeDefOrRef?.ResolveTypeDef();
			if (td is { IsEnum: true })
			{
				var underlying = td.GetEnumUnderlyingType();
				if (underlying is not null)
					return underlying.RemovePinnedAndModifiers().GetElementType();
			}
			if (td is not null)
				return td.IsValueType ? null : ElementType.Class;
			return ElementType.Class;
		}
		return null;
	}

	private static string? KindForElementType(ElementType elementType) => elementType switch
	{
		ElementType.Boolean => "Boolean",
		ElementType.Char => "Char",
		ElementType.I1 => "SByte",
		ElementType.U1 => "Byte",
		ElementType.I2 => "Int16",
		ElementType.U2 => "UInt16",
		ElementType.I4 => "Int32",
		ElementType.U4 => "UInt32",
		ElementType.I8 => "Int64",
		ElementType.U8 => "UInt64",
		ElementType.R4 => "Single",
		ElementType.R8 => "Double",
		ElementType.String => "String",
		_ => null,
	};

	public static ElementType InferElementType(object? value) => value switch
	{
		null => ElementType.Class,
		bool => ElementType.Boolean,
		char => ElementType.Char,
		sbyte => ElementType.I1,
		byte => ElementType.U1,
		short => ElementType.I2,
		ushort => ElementType.U2,
		int => ElementType.I4,
		uint => ElementType.U4,
		long => ElementType.I8,
		ulong => ElementType.U8,
		float => ElementType.R4,
		double => ElementType.R8,
		string => ElementType.String,
		_ => ElementType.Class,
	};

	private static string StripIntegerSuffix(string text)
	{
		if (text.EndsWith("UL", StringComparison.OrdinalIgnoreCase) || text.EndsWith("LU", StringComparison.OrdinalIgnoreCase))
			return text[..^2];
		if (text.EndsWith("U", StringComparison.OrdinalIgnoreCase) || text.EndsWith("L", StringComparison.OrdinalIgnoreCase))
			return text[..^1];
		return text;
	}

	private static string StripFloatSuffix(string text)
	{
		if (text.EndsWith("F", StringComparison.OrdinalIgnoreCase) || text.EndsWith("D", StringComparison.OrdinalIgnoreCase) || text.EndsWith("M", StringComparison.OrdinalIgnoreCase))
			return text[..^1];
		return text;
	}

	private static bool TryParseInteger(string text, out long value)
	{
		text = StripIntegerSuffix(text.Trim());
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			if (ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) && hex <= long.MaxValue)
			{
				value = (long)hex;
				return true;
			}
			value = 0;
			return false;
		}
		if (text.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
		{
			if (ulong.TryParse(text[3..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) && hex <= (ulong)long.MaxValue + 1)
			{
				value = unchecked(-(long)hex);
				return true;
			}
			value = 0;
			return false;
		}
		return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	private static bool TryParseChar(string text, out char ch)
	{
		ch = '\0';
		var t = text;
		if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'')
			t = t[1..^1];
		if (t.Length == 0)
			return false;
		if (t[0] != '\\')
		{
			if (t.Length != 1)
				return false;
			ch = t[0];
			return true;
		}
		var sb = new StringBuilder();
		for (var i = 0; i < t.Length; i++)
		{
			if (t[i] != '\\' || i + 1 >= t.Length)
			{
				sb.Append(t[i]);
				continue;
			}
			i++;
			switch (t[i])
			{
			case 'n': sb.Append('\n'); break;
			case 'r': sb.Append('\r'); break;
			case 't': sb.Append('\t'); break;
			case '0': sb.Append('\0'); break;
			case '\\': sb.Append('\\'); break;
			case '\'': sb.Append('\''); break;
			case '"': sb.Append('"'); break;
			case 'u':
				if (i + 4 >= t.Length || !int.TryParse(t.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
					return false;
				sb.Append((char)code);
				i += 4;
				break;
			default: sb.Append(t[i]); break;
			}
		}
		if (sb.Length != 1)
			return false;
		ch = sb[0];
		return true;
	}

	public static string FormatConstant(object? value) => value switch
	{
		null => "",
		bool b => b ? "true" : "false",
		char c => c.ToString(),
		string s => s,
		float f => f.ToString("R", CultureInfo.InvariantCulture),
		double d => d.ToString("R", CultureInfo.InvariantCulture),
		IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
		_ => value.ToString() ?? "",
	};
}

/// <summary>Formats dnlib type signatures as C#-style text accepted by <see cref="TypeNameParser"/>.</summary>
public static class TypeNameFormatter
{
	public static string FormatEditable(TypeSig? sig) => sig is null ? "" : FormatCore(sig, 0);

	private static string FormatCore(TypeSig sig, int depth)
	{
		if (depth > 16)
			return "System.Object";
		if (sig is ByRefSig byRef)
			return "ref " + FormatCore(byRef.Next, depth + 1);
		if (sig is PtrSig ptr)
			return FormatCore(ptr.Next, depth + 1) + "*";
		if (sig is SZArraySig szArray)
			return FormatCore(szArray.Next, depth + 1) + "[]";
		if (sig is ArraySig array)
		{
			var rank = Math.Max(1, (int)array.Rank);
			var sizes = array.Sizes;
			var lower = array.LowerBounds;
			if (sizes.Count > 0 || lower.Count > 0)
			{
				var entries = new List<string>(rank);
				for (var i = 0; i < rank; i++)
				{
					var hasLb = i < lower.Count;
					var hasSize = i < sizes.Count;
					if (hasLb || hasSize)
					{
						var lb = hasLb ? lower[i] : 0;
						entries.Add(hasSize ? $"{lb}:{sizes[i]}" : $"{lb}:");
					}
					else
					{
						entries.Add("");
					}
				}
				return FormatCore(array.Next, depth + 1) + "[" + string.Join(",", entries) + "]";
			}
			return FormatCore(array.Next, depth + 1) + "[" + new string(',', Math.Max(0, rank - 1)) + "]";
		}
		if (sig is PinnedSig pinned)
			return "pinned " + FormatCore(pinned.Next, depth + 1);
		if (sig is CModReqdSig modReqd)
			return "modreq(" + FormatTypeDefOrRef(modReqd.Modifier) + ") " + FormatCore(modReqd.Next, depth + 1);
		if (sig is CModOptSig modOpt)
			return "modopt(" + FormatTypeDefOrRef(modOpt.Modifier) + ") " + FormatCore(modOpt.Next, depth + 1);
		if (sig is FnPtrSig fnPtr)
		{
			var msig = fnPtr.MethodSig ?? fnPtr.Signature as MethodSig;
			if (msig is null)
				return "fnptr()";
			return FormatFnPtr(msig, depth);
		}
		if (sig is GenericInstSig genericInst)
		{
			var name = genericInst.GenericType is null ? "?" : FormatTypeDefOrRef(genericInst.GenericType.TypeDefOrRef);
			var stripped = StripLastArity(name);
			return stripped + "<" + string.Join(", ", genericInst.GenericArguments.Select(a => FormatCore(a, depth + 1))) + ">";
		}
		if (sig is GenericVar genericVar)
		{
			var name = genericVar.GenericParam?.Name?.String;
			return string.IsNullOrEmpty(name) ? "!" + genericVar.Number : name;
		}
		if (sig is GenericMVar genericMVar)
		{
			var name = genericMVar.GenericParam?.Name?.String;
			return string.IsNullOrEmpty(name) ? "!!" + genericMVar.Number : name;
		}
		if (sig is CorLibTypeSig corLib)
			return FormatCorLib(corLib.ElementType, corLib.TypeName);
		if (sig is TypeDefOrRefSig tdr)
			return FormatTypeDefOrRef(tdr.TypeDefOrRef);
		return sig.TypeName ?? "System.Object";
	}

	private static string FormatFnPtr(MethodSig msig, int depth)
	{
		var baseConv = msig.CallingConvention & CallingConvention.Mask;
		var isGeneric = (msig.CallingConvention & CallingConvention.Generic) != 0 || msig.GenParamCount != 0;
		var hasThis = (msig.CallingConvention & CallingConvention.HasThis) != 0;
		var explicitThis = (msig.CallingConvention & CallingConvention.ExplicitThis) != 0;
		var hasSentinel = msig.ParamsAfterSentinel is { Count: > 0 } || (msig.ParamsAfterSentinel is not null && msig.CallingConvention == CallingConvention.VarArg);
		var simple = !isGeneric && !hasThis && !explicitThis && !hasSentinel &&
			baseConv is CallingConvention.Default or CallingConvention.C or CallingConvention.StdCall or
				CallingConvention.ThisCall or CallingConvention.FastCall or CallingConvention.VarArg;
		if (simple)
		{
			var convText = baseConv switch
			{
				CallingConvention.C => " unmanaged[Cdecl]",
				CallingConvention.StdCall => " unmanaged[Stdcall]",
				CallingConvention.ThisCall => " unmanaged[Thiscall]",
				CallingConvention.FastCall => " unmanaged[Fastcall]",
				CallingConvention.VarArg => " vararg",
				_ => "",
			};
			var all = msig.Params.Select(p => FormatCore(p, depth + 1)).ToList();
			all.Add(msig.RetType is null ? "void" : FormatCore(msig.RetType, depth + 1));
			return "delegate*" + convText + "<" + string.Join(", ", all) + ">";
		}
		var flags = new List<string> { baseConv.ToString() };
		if (isGeneric)
			flags.Add("Generic=" + msig.GenParamCount.ToString(CultureInfo.InvariantCulture));
		if (hasThis)
			flags.Add("HasThis");
		if (explicitThis)
			flags.Add("ExplicitThis");
		if (msig.ParamsAfterSentinel is not null)
			flags.Add("Sentinel=" + msig.Params.Count.ToString(CultureInfo.InvariantCulture));
		var allTypes = new List<string> { msig.RetType is null ? "void" : FormatCore(msig.RetType, depth + 1) };
		allTypes.AddRange(msig.Params.Select(p => FormatCore(p, depth + 1)));
		allTypes.AddRange((msig.ParamsAfterSentinel ?? new List<TypeSig>()).Select(p => FormatCore(p, depth + 1)));
		return "fnptr[" + string.Join(", ", flags) + "](" + string.Join(", ", allTypes) + ")";
	}

	private static string FormatCorLib(ElementType elementType, string? fallback) => elementType switch
	{
		ElementType.Void => "void",
		ElementType.Boolean => "bool",
		ElementType.Char => "char",
		ElementType.I1 => "sbyte",
		ElementType.U1 => "byte",
		ElementType.I2 => "short",
		ElementType.U2 => "ushort",
		ElementType.I4 => "int",
		ElementType.U4 => "uint",
		ElementType.I8 => "long",
		ElementType.U8 => "ulong",
		ElementType.R4 => "float",
		ElementType.R8 => "double",
		ElementType.String => "string",
		ElementType.Object => "object",
		ElementType.I => "System.IntPtr",
		ElementType.U => "System.UIntPtr",
		_ => fallback ?? "System.Object",
	};

	public static string FormatTypeDefOrRef(ITypeDefOrRef? tdr)
	{
		if (tdr is null)
			return "";
		if (tdr is TypeDef td)
			return FormatTypeDef(td);
		if (tdr is TypeRef tr)
		{
			if (tr.DeclaringType is not null)
				return FormatTypeDefOrRef(tr.DeclaringType) + "." + (tr.Name?.String ?? "");
			var ns = tr.Namespace?.String ?? "";
			return string.IsNullOrEmpty(ns) ? tr.Name?.String ?? "" : ns + "." + (tr.Name?.String ?? "");
		}
		if (tdr is TypeSpec ts)
			return FormatEditable(ts.TypeSig);
		return tdr.FullName;
	}

	private static string FormatTypeDef(TypeDef td)
	{
		if (td.DeclaringType is not null)
			return FormatTypeDef(td.DeclaringType) + "." + (td.Name?.String ?? "");
		var ns = td.Namespace?.String ?? "";
		return string.IsNullOrEmpty(ns) ? td.Name?.String ?? "" : ns + "." + (td.Name?.String ?? "");
	}

	private static string StripLastArity(string fullName)
	{
		var lastDot = fullName.LastIndexOf('.');
		var prefix = lastDot >= 0 ? fullName[..(lastDot + 1)] : "";
		var last = lastDot >= 0 ? fullName[(lastDot + 1)..] : fullName;
		var tick = last.IndexOf('`');
		if (tick >= 0)
			last = last[..tick];
		return prefix + last;
	}
}
