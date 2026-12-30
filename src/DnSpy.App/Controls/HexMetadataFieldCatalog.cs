using BindingFlags = System.Reflection.BindingFlags;
using FieldInfo = System.Reflection.FieldInfo;
using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.App.Controls;

/// <summary>Descriptor for a flags/enum metadata or PE field.</summary>
public sealed record HexFieldDescriptor(string Name, HexFieldEditKind Kind, IReadOnlyList<HexFieldOption> Options);

/// <summary>Maps metadata table columns and PE header fields to flags/enum option definitions.</summary>
public static class HexMetadataFieldCatalog
{
	public static HexFieldDescriptor? TryGetField(Table table, HexMetadataColumnInfo column)
	{
		string col = column.Name ?? string.Empty;
		switch (table)
		{
			case Table.TypeDef when IsColumn(col, column, 0, "Flags"):
				return new("TypeDef.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(TypeAttributes)));
			case Table.Field when IsColumn(col, column, 0, "Flags"):
				return new("Field.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(FieldAttributes)));
			case Table.Method when IsColumn(col, column, 1, "ImplFlags"):
				return new("Method.ImplFlags", HexFieldEditKind.Flags, FlagsOptions(typeof(MethodImplAttributes)));
			case Table.Method when IsColumn(col, column, 2, "Flags"):
				return new("Method.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(MethodAttributes)));
			case Table.Param when IsColumn(col, column, 0, "Flags"):
				return new("Param.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(ParamAttributes)));
			case Table.Constant when IsColumn(col, column, 0, "Type"):
				return new("Constant.Type", HexFieldEditKind.Enum, ElementTypeOptions());
			case Table.DeclSecurity when IsColumn(col, column, 0, "Action"):
				return new("DeclSecurity.Action", HexFieldEditKind.Enum, SecurityActionOptions());
			case Table.Event when IsColumn(col, column, 0, "EventFlags"):
				return new("Event.EventFlags", HexFieldEditKind.Flags, FlagsOptions(typeof(EventAttributes)));
			case Table.Property when IsColumn(col, column, 0, "PropFlags"):
				return new("Property.PropFlags", HexFieldEditKind.Flags, FlagsOptions(typeof(PropertyAttributes)));
			case Table.MethodSemantics when IsColumn(col, column, 0, "Semantics"):
				return new("MethodSemantics.Semantics", HexFieldEditKind.Flags, FlagsOptions(typeof(MethodSemanticsAttributes)));
			case Table.ImplMap when IsColumn(col, column, 0, "MappingFlags"):
				return new("ImplMap.MappingFlags", HexFieldEditKind.Flags, FlagsOptions(typeof(PInvokeAttributes)));
			case Table.Assembly when IsColumn(col, column, 5, "Flags"):
				return new("Assembly.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(AssemblyAttributes)));
			case Table.AssemblyRef when IsColumn(col, column, 4, "Flags"):
				return new("AssemblyRef.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(AssemblyAttributes)));
			case Table.File when IsColumn(col, column, 0, "Flags"):
				return new("File.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(dnlib.DotNet.FileAttributes)));
			case Table.ExportedType when IsColumn(col, column, 0, "Flags"):
				return new("ExportedType.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(TypeAttributes)));
			case Table.ManifestResource when IsColumn(col, column, 1, "Flags"):
				return new("ManifestResource.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(ManifestResourceAttributes)));
			case Table.GenericParam when IsColumn(col, column, 1, "Flags"):
				return new("GenericParam.Flags", HexFieldEditKind.Flags, FlagsOptions(typeof(GenericParamAttributes)));
		}
		return null;
	}

	private static bool IsColumn(string name, HexMetadataColumnInfo info, int index, string expected) =>
		string.Equals(name, expected, StringComparison.OrdinalIgnoreCase) ||
		(info.Index == index && string.IsNullOrEmpty(name));

	private static IReadOnlyList<HexFieldOption> FlagsOptions(Type flagType)
	{
		var list = new List<HexFieldOption>();
		var seen = new HashSet<(ulong, string)>();
		// dnlib attribute "enums" are static classes with public const fields; System enums expose
		// literal fields as well, so reflection over const fields covers both.
		foreach (var fi in flagType.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
		{
			if (!fi.IsLiteral)
				continue;
			ulong value;
			try
			{
				object? raw = fi.GetRawConstantValue();
				value = raw is null ? 0 : Convert.ToUInt64(raw);
			}
			catch { continue; }
			if (value == 0)
				continue;
			string name = fi.Name;
			if (name.EndsWith("Mask", StringComparison.OrdinalIgnoreCase))
				continue;
			// Only expose individual flag bits; multi-bit mask/alias constants are not toggleable
			// fields in the baseline Edit Field menu.
			if ((value & (value - 1)) != 0)
				continue;
			if (!seen.Add((value, name)))
				continue;
			list.Add(new HexFieldOption(name, value, value, true));
		}
		return list;
	}

	private static IReadOnlyList<HexFieldOption> ElementTypeOptions() => new[]
	{
		new HexFieldOption("Void", 1, 1, false),
		new HexFieldOption("Boolean", 2, 2, false),
		new HexFieldOption("Char", 3, 3, false),
		new HexFieldOption("SByte", 4, 4, false),
		new HexFieldOption("Byte", 5, 5, false),
		new HexFieldOption("Int16", 6, 6, false),
		new HexFieldOption("UInt16", 7, 7, false),
		new HexFieldOption("Int32", 8, 8, false),
		new HexFieldOption("UInt32", 9, 9, false),
		new HexFieldOption("Int64", 10, 10, false),
		new HexFieldOption("UInt64", 11, 11, false),
		new HexFieldOption("Single", 12, 12, false),
		new HexFieldOption("Double", 13, 13, false),
		new HexFieldOption("String", 14, 14, false),
		new HexFieldOption("ValueType", 17, 17, false),
		new HexFieldOption("Class", 18, 18, false),
		new HexFieldOption("Var", 19, 19, false),
		new HexFieldOption("Array", 20, 20, false),
		new HexFieldOption("GenericInst", 21, 21, false),
		new HexFieldOption("TypedByRef", 22, 22, false),
		new HexFieldOption("IntPtr", 24, 24, false),
		new HexFieldOption("UIntPtr", 25, 25, false),
		new HexFieldOption("FnPtr", 27, 27, false),
		new HexFieldOption("Object", 28, 28, false),
		new HexFieldOption("SZArray", 29, 29, false),
		new HexFieldOption("MVar", 30, 30, false),
		new HexFieldOption("CModReqd", 31, 31, false),
		new HexFieldOption("CModOpt", 32, 32, false),
		new HexFieldOption("Pinned", 45, 45, false),
		new HexFieldOption("Sentinel", 65, 65, false),
	};

	private static IReadOnlyList<HexFieldOption> SecurityActionOptions() => new[]
	{
		new HexFieldOption("Request", 1, 1, false),
		new HexFieldOption("Demand", 2, 2, false),
		new HexFieldOption("Assert", 3, 3, false),
		new HexFieldOption("Deny", 4, 4, false),
		new HexFieldOption("PermitOnly", 5, 5, false),
		new HexFieldOption("LinkDemand", 6, 6, false),
		new HexFieldOption("InheritanceDemand", 7, 7, false),
		new HexFieldOption("RequestMinimum", 8, 8, false),
		new HexFieldOption("RequestOptional", 9, 9, false),
		new HexFieldOption("RequestRefuse", 10, 10, false),
		new HexFieldOption("PreJitGrant", 11, 11, false),
		new HexFieldOption("PreJitDeny", 12, 12, false),
		new HexFieldOption("NonCasDemand", 13, 13, false),
		new HexFieldOption("NonCasLinkDemand", 14, 14, false),
		new HexFieldOption("NonCasInheritance", 15, 15, false),
	};
}

/// <summary>PE header flags/enums option lists for inline Edit Field editing.</summary>
public static class PeFlagOptions
{
	private static HexFieldOption Flag(string name, ulong value) => new(name, value, value, true);

	public static IReadOnlyList<HexFieldOption> Characteristics() => new[]
	{
		Flag("RelocsStripped", 0x0001), Flag("ExecutableImage", 0x0002), Flag("LineNumsStripped", 0x0004),
		Flag("LocalSymsStripped", 0x0008), Flag("AggressiveWsTrim", 0x0010), Flag("LargeAddressAware", 0x0020),
		Flag("BytesReversedLo", 0x0080), Flag("32BitMachine", 0x0100), Flag("DebugStripped", 0x0200),
		Flag("RemovableRunFromSwap", 0x0400), Flag("NetRunFromSwap", 0x0800), Flag("System", 0x1000),
		Flag("Dll", 0x2000), Flag("UpSystemOnly", 0x4000), Flag("BytesReversedHi", 0x8000),
	};

	public static IReadOnlyList<HexFieldOption> DllCharacteristics() => new[]
	{
		Flag("HighEntropyVA", 0x0020), Flag("DynamicBase", 0x0040), Flag("ForceIntegrity", 0x0080),
		Flag("NxCompat", 0x0100), Flag("NoIsolation", 0x0200), Flag("NoSeh", 0x0400),
		Flag("NoBind", 0x0800), Flag("AppContainer", 0x1000), Flag("WdmDriver", 0x2000),
		Flag("GuardCf", 0x4000), Flag("TerminalServerAware", 0x8000),
	};

	public static IReadOnlyList<HexFieldOption> SectionCharacteristics() => new[]
	{
		Flag("ContainsCode", 0x00000020), Flag("ContainsInitializedData", 0x00000040),
		Flag("ContainsUninitializedData", 0x00000080), Flag("LinkInfo", 0x00000200),
		Flag("LinkRemove", 0x00000800), Flag("LinkComdat", 0x00001000), Flag("NoDeferSpecExc", 0x00004000),
		Flag("Gprel", 0x00008000), Flag("MemDiscardable", 0x02000000), Flag("MemNotCached", 0x04000000),
		Flag("MemNotPaged", 0x08000000), Flag("MemShared", 0x10000000), Flag("MemExecute", 0x20000000),
		Flag("MemRead", 0x40000000), Flag("MemWrite", 0x80000000),
	};

	public static IReadOnlyList<HexFieldOption> CorFlags() => new[]
	{
		Flag("ILOnly", 0x00000001), Flag("Requires32Bit", 0x00000002), Flag("ILLibrary", 0x00000004),
		Flag("StrongNameSigned", 0x00000008), Flag("NativeEntryPoint", 0x00000010),
		Flag("TrackDebugData", 0x00010000), Flag("Prefers32Bit", 0x00020000),
	};
}
