using System.Globalization;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

/// <summary>
/// Port of dnSpy.AsmEditor's ModuleImporter/Merge With Assembly: imports all non-conflicting
/// types, members and resources from a source module into a target module, remapping tokens
/// through a custom <see cref="ImportMapper"/>. Top-level type name conflicts are renamed using
/// the baseline <c>Name__N</c> convention; embedded Microsoft.VisualBasic/Roslyn and COM TIA
/// types are merged with matching target types. Complex marshal descriptors, declarative
/// security attributes/custom attributes and PDB sequence points are copied from the source.
/// </summary>
public sealed class ModuleMerger
{
	private sealed class MergeContext
	{
		public required ModuleDef Target;
		public required ModuleDef Source;
		public Importer Importer;
		public Dictionary<TypeDef, TypeDef> TypeMap { get; } = new();
		public Dictionary<FieldDef, FieldDef> FieldMap { get; } = new();
		public Dictionary<MethodDef, MethodDef> MethodMap { get; } = new();
		public Dictionary<PropertyDef, PropertyDef> PropertyMap { get; } = new();
		public Dictionary<EventDef, EventDef> EventMap { get; } = new();
		public Dictionary<GenericParam, GenericParam> GenericParamMap { get; } = new();
		public HashSet<TypeDef> MergedExistingTypes { get; } = new();
		public List<string> Warnings { get; } = new();
		public int ImportedTypes;
		public int ImportedResources;
	}

	private sealed class MergeImportMapper : ImportMapper
	{
		private readonly MergeContext _ctx;
		public MergeImportMapper(MergeContext ctx) => _ctx = ctx;

		public override ITypeDefOrRef? Map(ITypeDefOrRef type) =>
			type is TypeDef td && _ctx.TypeMap.TryGetValue(td, out var mapped) ? mapped : null;

		public override IField? Map(FieldDef field) =>
			_ctx.FieldMap.TryGetValue(field, out var mapped) ? mapped : null;

		public override IMethod? Map(MethodDef method) =>
			_ctx.MethodMap.TryGetValue(method, out var mapped) ? mapped : null;

		public override MemberRef? Map(MemberRef memberRef) => null;

		public override ITypeDefOrRef? Map(Type type) => null;
	}

	public sealed record MergeSummary(int ImportedTypes, int ImportedResources, IReadOnlyList<string> Warnings);

	/// <summary>Baseline MergeWithAssemblyCommand.IsNonSupportedAssembly check.</summary>
	public static bool IsNonSupportedAssembly(ModuleDef targetModule, AssemblyDef targetAssembly, IAssembly? candidate)
	{
		if (candidate is null)
			return false;
		if (AssemblyNameComparer.NameAndPublicKeyTokenOnly.Equals(targetAssembly, candidate))
			return true;
		foreach (var asmRef in targetModule.GetAssemblyRefs())
		{
			if (AssemblyNameComparer.NameAndPublicKeyTokenOnly.Equals(asmRef, candidate))
				return true;
		}
		return false;
	}

	/// <summary>True when <paramref name="source"/> cannot be merged into <paramref name="target"/> (self/dependency).</summary>
	public static bool IsNonSupportedMerge(LoadedAssembly target, ModuleDef source)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(source);
		var targetAsm = target.Assembly;
		if (targetAsm is null || source.Assembly is null)
			return false;
		return IsNonSupportedAssembly(target.Module, targetAsm, source.Assembly);
	}

	/// <summary>Merges source module bytes into a clone of the target module, validates and swaps it.</summary>
	public MetadataEditResult Merge(LoadedAssembly target, byte[] sourceModuleBytes, byte[]? sourcePdbBytes = null)
	{
		if (target is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		if (sourceModuleBytes is null || sourceModuleBytes.Length == 0)
			return MetadataEditResult.Fail("Source module bytes are required.");
		try
		{
			var currentBytes = MetadataEditor.CaptureSnapshot(target);
			var targetPdbBytes = TryReadModulePdb(target, currentBytes);
			var targetOptions = new ModuleCreationOptions
			{
				Context = new ModuleContext(target.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
				PdbFileOrData = targetPdbBytes,
			};
			using var targetClone = ModuleDefMD.Load(currentBytes, targetOptions);
			var sourcePdb = sourcePdbBytes ?? TryReadEmbeddedPdb(sourceModuleBytes);
			var sourceOptions = new ModuleCreationOptions
			{
				Context = new ModuleContext(targetClone.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
				PdbFileOrData = sourcePdb,
			};
			using var sourceModule = ModuleDefMD.Load(sourceModuleBytes, sourceOptions);
			var earlyWarnings = new List<string>();
			if (targetClone.PdbState is null && sourceModule.PdbState is not null)
				CreatePortablePdbStateFromSource(targetClone, sourceModule, earlyWarnings);
			if (IsNonSupportedMerge(target, sourceModule))
				return MetadataEditResult.Fail($"Can't merge with {sourceModule.Assembly} because it's a dependency");
			var summary = MergeInto(targetClone, sourceModule);
			var warnings = new List<string>(earlyWarnings);
			warnings.AddRange(summary.Warnings);
			var (bytes, pdbBytes) = SerializeCloneWithPdb(targetClone, warnings);
			var checkOptions = new ModuleCreationOptions { TryToLoadPdbFromDisk = false, PdbFileOrData = pdbBytes };
			using (var check = ModuleDefMD.Load(bytes, checkOptions))
			{
				if (check is null)
					return MetadataEditResult.Fail("Merged module failed validation.");
			}
			target.ReplaceEditedModule(bytes, pdbBytes);
			return MetadataEditResult.Ok(null, $"Merged {summary.ImportedTypes} type(s), {summary.ImportedResources} resource(s)", bytes, warnings);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail($"Merge failed: {ex.Message}");
		}
	}

	/// <summary>Reads a portable or Windows PDB next to <paramref name="modulePath"/> or an embedded portable PDB in <paramref name="moduleBytes"/>.</summary>
	public static byte[]? TryReadPdb(byte[] moduleBytes, string? modulePath = null)
	{
		if (!string.IsNullOrWhiteSpace(modulePath))
		{
			try
			{
				var pdbPath = Path.ChangeExtension(modulePath, ".pdb");
				if (File.Exists(pdbPath))
				{
					var bytes = File.ReadAllBytes(pdbPath);
					if (IsSupportedPdb(bytes))
						return bytes;
				}
			}
			catch
			{
			}
		}
		return TryReadEmbeddedPdb(moduleBytes);
	}

	private static byte[]? TryReadModulePdb(LoadedAssembly assembly, byte[] moduleBytes)
	{
		try
		{
			var modulePath = assembly.GetModulePath(assembly.Module);
			if (!string.IsNullOrWhiteSpace(modulePath))
			{
				var pdbPath = Path.ChangeExtension(modulePath, ".pdb");
				if (File.Exists(pdbPath))
				{
					var bytes = File.ReadAllBytes(pdbPath);
					if (IsSupportedPdb(bytes))
						return bytes;
				}
			}
		}
		catch
		{
		}
		return TryReadEmbeddedPdb(moduleBytes);
	}

	private static readonly byte[] WindowsPdbMagic = Encoding.ASCII.GetBytes("Microsoft C/C++ MSF 7.00\r\n");

	private static bool IsPortablePdb(byte[] bytes) =>
		bytes.Length >= 4 && BitConverter.ToUInt32(bytes, 0) == 0x424A5342;

	private static bool IsWindowsPdb(byte[] bytes) =>
		bytes.Length >= WindowsPdbMagic.Length && bytes.AsSpan(0, WindowsPdbMagic.Length).SequenceEqual(WindowsPdbMagic);

	private static bool IsSupportedPdb(byte[] bytes) => IsPortablePdb(bytes) || IsWindowsPdb(bytes);

	private static void CreatePortablePdbStateFromSource(ModuleDef target, ModuleDef source, List<string> warnings)
	{
		try
		{
			target.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.PortablePDB);
			if (target.PdbState is not { } targetPdb || source.PdbState is not { } sourcePdb)
				return;
			targetPdb.UserEntryPoint = null;
			foreach (var doc in sourcePdb.Documents)
				targetPdb.Add(doc);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			target.SetPdbState(null);
			warnings.Add($"Portable PDB sequences could not be initialized from the source PDB: {ex.Message}");
		}
	}

	private static byte[]? TryReadEmbeddedPdb(byte[] peBytes)
	{
		try
		{
			using var stream = new MemoryStream(peBytes, writable: false);
			using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
			if (!pe.HasMetadata)
				return null;
			foreach (var entry in pe.ReadDebugDirectory())
			{
				if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
					continue;
				var offset = entry.DataPointer;
				var size = entry.DataSize;
				if (offset <= 0 || size <= 8 || offset + size > peBytes.Length)
					continue;
				using var image = new MemoryStream(peBytes, offset, size, writable: false, publiclyVisible: true);
				var header = new byte[8];
				if (image.Read(header, 0, header.Length) != header.Length)
					continue;
				if (header[0] != 'M' || header[1] != 'P' || header[2] != 'D' || header[3] != 'B')
					continue;
				using var deflate = new DeflateStream(image, CompressionMode.Decompress);
				using var output = new MemoryStream();
				deflate.CopyTo(output);
				var pdb = output.ToArray();
				if (IsPortablePdb(pdb))
					return pdb;
			}
		}
		catch
		{
		}
		return null;
	}

	private static (byte[] ModuleBytes, byte[]? PdbBytes) SerializeCloneWithPdb(ModuleDef module, List<string> warnings)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll | MetadataFlags.KeepOldMaxStack;
		MetadataEditor.EnsureGenericParamKindConstraints(module);
		MemoryStream? pdbStream = null;
		if (module.PdbState is not null)
		{
			if (module.PdbState.PdbFileKind == dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB && !OperatingSystem.IsWindows())
			{
				warnings.Add($"Windows PDB symbols for '{module.Name}' cannot be written on this platform; the merged module was serialized without updated PDB symbols.");
			}
			else
			{
				pdbStream = new MemoryStream();
				options.WritePdb = true;
				options.PdbStream = pdbStream;
			}
		}
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new InvalidOperationException("Merged module serialized to zero bytes.");
		var pdbBytes = pdbStream is { Length: > 0 } ? pdbStream.ToArray() : null;
		return (stream.ToArray(), pdbBytes);
	}

	public MergeSummary MergeInto(ModuleDef target, ModuleDef source)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(source);
		var ctx = new MergeContext { Target = target, Source = source };
		var mapper = new MergeImportMapper(ctx);
		ctx.Importer = new Importer(target, ImporterOptions.TryToUseExistingAssemblyRefs, new GenericParamContext(), mapper);

		// Phase 1: create all type shells (top-level conflicts renamed with __N), except
		// embedded VB/Roslyn/COM TIA types that are merged with a matching target type.
		var existingTopLevel = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
		foreach (var t in target.Types)
		{
			if (t.IsGlobalModuleType)
				continue;
			existingTopLevel.TryAdd((t.Namespace?.String ?? "") + "\0" + (t.Name?.String ?? ""), t);
		}
		var usedTopLevel = new HashSet<string>(existingTopLevel.Keys, StringComparer.Ordinal);
		var shells = new List<(TypeDef Source, TypeDef Target)>();
		foreach (var sourceType in source.Types)
		{
			if (sourceType.IsGlobalModuleType)
				continue;
			var key = (sourceType.Namespace?.String ?? "") + "\0" + (sourceType.Name?.String ?? "");
			if (existingTopLevel.TryGetValue(key, out var existingType) && ShouldMergeExistingType(sourceType, existingType))
			{
				ctx.MergedExistingTypes.Add(existingType);
				MergeExistingType(ctx, sourceType, existingType, shells);
				continue;
			}
			var name = GetUniqueTopLevelName(sourceType, usedTopLevel);
			var shell = new TypeDefUser(sourceType.Namespace, name) { Attributes = sourceType.Attributes };
			target.Types.Add(shell);
			target.UpdateRowId(shell);
			ctx.TypeMap[sourceType] = shell;
			shells.Add((sourceType, shell));
			ctx.ImportedTypes++;
			// Nested type shells are created recursively after their parent is mapped.
			CreateNestedTypeShells(ctx, sourceType, shell, shells);
		}
		// Also create shells for any nested types not traversed above (global type nested etc).
		foreach (var sourceType in source.GetTypes().ToList())
		{
			if (ctx.TypeMap.ContainsKey(sourceType) || sourceType.IsGlobalModuleType)
				continue;
			var parent = sourceType.DeclaringType;
			if (parent is not null && ctx.TypeMap.TryGetValue(parent, out var mappedParent))
			{
				var nested = new TypeDefUser(sourceType.Namespace, sourceType.Name) { Attributes = sourceType.Attributes };
				mappedParent.NestedTypes.Add(nested);
				target.UpdateRowId(nested);
				ctx.TypeMap[sourceType] = nested;
				shells.Add((sourceType, nested));
				ctx.ImportedTypes++;
			}
		}
		// Create field/method/property/event shells (merged existing types built their own shells).
		foreach (var (sourceType, targetType) in shells)
		{
			if (ctx.MergedExistingTypes.Contains(targetType))
				continue;
			CreateMemberShells(ctx, sourceType, targetType);
		}
		// Global module members.
		CreateMemberShells(ctx, source.GlobalType, target.GlobalType);

		// Phase 2: fill type definitions, members, bodies, attributes.
		foreach (var (sourceType, targetType) in shells)
			FillType(ctx, sourceType, targetType);
		FillTypeMembers(ctx, source.GlobalType, target.GlobalType);

		// Resources.
		ImportResources(ctx);
		return new MergeSummary(ctx.ImportedTypes, ctx.ImportedResources, ctx.Warnings.ToArray());
	}

	private static string GetUniqueTopLevelName(TypeDef sourceType, HashSet<string> used)
	{
		var ns = sourceType.Namespace?.String ?? "";
		var original = sourceType.Name?.String ?? "";
		var candidate = original;
		for (var counter = 0; ; counter++)
		{
			var key = ns + "\0" + candidate;
			if (!used.Contains(key))
			{
				used.Add(key);
				return candidate;
			}
			var tick = original.LastIndexOf('`');
			var cut = tick < 0 ? original.Length : tick;
			candidate = original[..cut] + "__" + counter.ToString(CultureInfo.InvariantCulture) + original[cut..];
		}
	}

	private static bool ShouldMergeExistingType(TypeDef source, TypeDef target)
	{
		if (HasEmbeddedAttribute(source, "Microsoft.VisualBasic.Embedded") && HasEmbeddedAttribute(target, "Microsoft.VisualBasic.Embedded"))
			return true;
		if (HasEmbeddedAttribute(source, "Microsoft.CodeAnalysis.EmbeddedAttribute") && HasEmbeddedAttribute(target, "Microsoft.CodeAnalysis.EmbeddedAttribute"))
			return true;
		if (IsTiaEquivalentType(source) && new SigComparer(SigComparerOptions.IgnoreModifiers | SigComparerOptions.DontCompareTypeScope).Equals(source, target))
			return true;
		return false;
	}

	private static bool HasEmbeddedAttribute(TypeDef type, string fullName)
	{
		var ca = type.CustomAttributes.Find(fullName);
		return ca?.Constructor is MethodDef;
	}

	private static bool IsTiaEquivalentType(TypeDef type)
	{
		// Ported from dnSpy.AsmEditor's TIAHelper.IsTypeDefEquivalent: COM interop types
		// embedding a TypeIdentifierAttribute or CompilerGenerated/InterfaceType attribute.
		try
		{
			if (type.CustomAttributes.Find("System.Runtime.InteropServices.TypeIdentifierAttribute") is not null)
				return true;
			return false;
		}
		catch
		{
			return false;
		}
	}

	private static readonly SigComparerOptions MergeSigOptions =
		SigComparerOptions.IgnoreModifiers | SigComparerOptions.DontCompareTypeScope |
		SigComparerOptions.TypeRefCanReferenceGlobalType | SigComparerOptions.PrivateScopeIsComparable;

	private static string TypeKey(TypeDef type) => (type.Namespace?.String ?? "") + "\0" + (type.Name?.String ?? "");

	private static bool FieldSigEquals(FieldDef a, FieldDef b)
	{
		if (!UTF8String.Equals(a.Name, b.Name))
			return false;
		var cmp = new SigComparer(MergeSigOptions);
		try { return cmp.Equals(a.FieldSig, b.FieldSig); }
		catch { return string.Equals(a.FieldSig?.Type?.FullName, b.FieldSig?.Type?.FullName, StringComparison.Ordinal); }
	}

	private static bool MethodSigEquals(MethodDef a, MethodDef b)
	{
		if (!UTF8String.Equals(a.Name, b.Name))
			return false;
		if (a.GenericParameters.Count != b.GenericParameters.Count)
			return false;
		var cmp = new SigComparer(MergeSigOptions);
		try { return cmp.Equals(a.MethodSig, b.MethodSig); }
		catch { return string.Equals(MethodSigFallback(a.MethodSig), MethodSigFallback(b.MethodSig), StringComparison.Ordinal); }
	}

	private static bool PropertySigEquals(PropertyDef a, PropertyDef b)
	{
		if (!UTF8String.Equals(a.Name, b.Name))
			return false;
		var cmp = new SigComparer(MergeSigOptions);
		try { return cmp.Equals(a.PropertySig, b.PropertySig); }
		catch { return string.Equals(PropertySigFallback(a.PropertySig), PropertySigFallback(b.PropertySig), StringComparison.Ordinal); }
	}

	private static string MethodSigFallback(MethodSig? sig) =>
		sig is null ? "" : $"{sig.CallingConvention}|{sig.GenParamCount}|{sig.RetType?.FullName}({string.Join(",", sig.Params.Select(p => p.FullName))})";

	private static string PropertySigFallback(PropertySig? sig) =>
		sig is null ? "" : $"{sig.HasThis}|{sig.RetType?.FullName}({string.Join(",", sig.Params.Select(p => p.FullName))})";

	private static bool EventSigEquals(EventDef a, EventDef b)
	{
		if (!UTF8String.Equals(a.Name, b.Name))
			return false;
		var cmp = new SigComparer(MergeSigOptions);
		try { return cmp.Equals(a.EventType, b.EventType); }
		catch { return string.Equals(a.EventType?.FullName, b.EventType?.FullName, StringComparison.Ordinal); }
	}

	private static void MergeExistingType(MergeContext ctx, TypeDef sourceType, TypeDef targetType, List<(TypeDef Source, TypeDef Target)> shells)
	{
		if (!ctx.TypeMap.ContainsKey(sourceType))
		{
			ctx.TypeMap[sourceType] = targetType;
			shells.Add((sourceType, targetType));
			ctx.MergedExistingTypes.Add(targetType);
		}
		// Generic parameters are rebuilt from the source type.
		targetType.GenericParameters.Clear();
		CreateGenericParamShells(ctx, sourceType.GenericParameters, targetType.GenericParameters);

		// Match existing fields/methods/properties/events by signature; unmatched target members
		// are deleted (baseline MergeEditedTypes semantics), unmatched source members are added.
		var targetFields = targetType.Fields.ToList();
		var matchedFields = new HashSet<FieldDef>();
		foreach (var src in sourceType.Fields)
		{
			var match = targetFields.FirstOrDefault(t => !matchedFields.Contains(t) && FieldSigEquals(src, t));
			if (match is not null)
			{
				matchedFields.Add(match);
				ctx.FieldMap[src] = match;
			}
			else
			{
				var used = new HashSet<string>(targetType.Fields.Select(f => f.Name?.String ?? ""), StringComparer.Ordinal);
				var shell = new FieldDefUser(MakeUnique(src.Name?.String ?? "", used), new FieldSig(ctx.Target.CorLibTypes.Object), src.Attributes);
				targetType.Fields.Add(shell);
				ctx.Target.UpdateRowId(shell);
				ctx.FieldMap[src] = shell;
			}
		}
		foreach (var field in targetFields)
			if (!matchedFields.Contains(field))
				targetType.Fields.Remove(field);

		var targetMethods = targetType.Methods.ToList();
		var matchedMethods = new HashSet<MethodDef>();
		foreach (var src in sourceType.Methods)
		{
			var match = targetMethods.FirstOrDefault(t => !matchedMethods.Contains(t) && MethodSigEquals(src, t));
			if (match is not null)
			{
				matchedMethods.Add(match);
				ctx.MethodMap[src] = match;
			}
			else
			{
				var used = new HashSet<string>(targetType.Methods.Select(m => MethodKey(m)), StringComparer.Ordinal);
				var name = src.Name?.String ?? "";
				var key = MethodKey(src);
				if (!used.Add(key))
				{
					var baseName = name;
					var suffix = 0;
					do
					{
						name = baseName + "__" + suffix.ToString(CultureInfo.InvariantCulture);
						suffix++;
						key = name + "(" + (src.MethodSig?.Params.Count ?? 0) + ")";
					} while (!used.Add(key));
				}
				var shell = new MethodDefUser(name, null, src.ImplAttributes, src.Attributes);
				targetType.Methods.Add(shell);
				ctx.Target.UpdateRowId(shell);
				ctx.MethodMap[src] = shell;
			}
		}
		foreach (var method in targetMethods)
			if (!matchedMethods.Contains(method))
				targetType.Methods.Remove(method);

		var targetProps = targetType.Properties.ToList();
		var matchedProps = new HashSet<PropertyDef>();
		foreach (var src in sourceType.Properties)
		{
			var match = targetProps.FirstOrDefault(t => !matchedProps.Contains(t) && PropertySigEquals(src, t));
			if (match is not null)
			{
				matchedProps.Add(match);
				ctx.PropertyMap[src] = match;
			}
			else
			{
				var used = new HashSet<string>(targetType.Properties.Select(p => p.Name?.String ?? ""), StringComparer.Ordinal);
				var shell = new PropertyDefUser(MakeUnique(src.Name?.String ?? "", used));
				targetType.Properties.Add(shell);
				ctx.Target.UpdateRowId(shell);
				ctx.PropertyMap[src] = shell;
			}
		}
		foreach (var prop in targetProps)
			if (!matchedProps.Contains(prop))
				targetType.Properties.Remove(prop);

		var targetEvents = targetType.Events.ToList();
		var matchedEvents = new HashSet<EventDef>();
		foreach (var src in sourceType.Events)
		{
			var match = targetEvents.FirstOrDefault(t => !matchedEvents.Contains(t) && EventSigEquals(src, t));
			if (match is not null)
			{
				matchedEvents.Add(match);
				ctx.EventMap[src] = match;
			}
			else
			{
				var used = new HashSet<string>(targetType.Events.Select(e => e.Name?.String ?? ""), StringComparer.Ordinal);
				var shell = new EventDefUser(MakeUnique(src.Name?.String ?? "", used), ctx.Target.CorLibTypes.Object.TypeDefOrRef);
				targetType.Events.Add(shell);
				ctx.Target.UpdateRowId(shell);
				ctx.EventMap[src] = shell;
			}
		}
		foreach (var evt in targetEvents)
			if (!matchedEvents.Contains(evt))
				targetType.Events.Remove(evt);

		// Generic parameter shells for newly added methods (matched methods keep target lists rebuilt below).
		foreach (var method in sourceType.Methods)
		{
			if (method.GenericParameters.Count > 0 && ctx.MethodMap.TryGetValue(method, out var mapped))
			{
				mapped.GenericParameters.Clear();
				CreateGenericParamShells(ctx, method.GenericParameters, mapped.GenericParameters);
			}
		}

		// Nested types: merge matching nested types, add new ones, delete stale target nested types.
		var targetNestedByName = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
		foreach (var nested in targetType.NestedTypes)
			targetNestedByName[TypeKey(nested)] = nested;
		var keptTargetNested = new HashSet<TypeDef>();
		foreach (var srcNested in sourceType.NestedTypes)
		{
			var nestedKey = TypeKey(srcNested);
			if (targetNestedByName.TryGetValue(nestedKey, out var targetNested))
			{
				keptTargetNested.Add(targetNested);
				MergeExistingType(ctx, srcNested, targetNested, shells);
			}
			else
			{
				var used = new HashSet<string>(targetType.NestedTypes.Select(t => t.Name?.String ?? ""), StringComparer.Ordinal);
				var shell = new TypeDefUser(srcNested.Namespace, MakeUnique(srcNested.Name?.String ?? "", used)) { Attributes = srcNested.Attributes };
				targetType.NestedTypes.Add(shell);
				ctx.Target.UpdateRowId(shell);
				ctx.TypeMap[srcNested] = shell;
				shells.Add((srcNested, shell));
				ctx.ImportedTypes++;
				CreateNestedTypeShells(ctx, srcNested, shell, shells);
			}
		}
		foreach (var nested in targetType.NestedTypes.ToList())
		{
			if (!keptTargetNested.Contains(nested) && !ctx.TypeMap.Values.Contains(nested))
				targetType.NestedTypes.Remove(nested);
		}
	}

	private static void CreateNestedTypeShells(MergeContext ctx, TypeDef sourceParent, TypeDef targetParent, List<(TypeDef, TypeDef)> shells)
	{
		foreach (var nested in sourceParent.NestedTypes)
		{
			if (ctx.TypeMap.ContainsKey(nested))
				continue;
			var shell = new TypeDefUser(nested.Namespace, nested.Name) { Attributes = nested.Attributes };
			targetParent.NestedTypes.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.TypeMap[nested] = shell;
			shells.Add((nested, shell));
			ctx.ImportedTypes++;
			CreateNestedTypeShells(ctx, nested, shell, shells);
		}
	}

	private static void CreateMemberShells(MergeContext ctx, TypeDef sourceType, TypeDef targetType)
	{
		var usedFieldNames = new HashSet<string>(targetType.Fields.Select(f => f.Name?.String ?? ""), StringComparer.Ordinal);
		foreach (var field in sourceType.Fields)
		{
			var name = MakeUnique(field.Name?.String ?? "", usedFieldNames);
			var shell = new FieldDefUser(name, new FieldSig(ctx.Target.CorLibTypes.Object), field.Attributes);
			targetType.Fields.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.FieldMap[field] = shell;
		}
		var usedMethodNames = new HashSet<string>(targetType.Methods.Select(m => MethodKey(m)), StringComparer.Ordinal);
		foreach (var method in sourceType.Methods)
		{
			var name = method.Name?.String ?? "";
			var key = MethodKey(method);
			if (!usedMethodNames.Add(key))
			{
				var suffix = 0;
				var baseName = name;
				do
				{
					name = baseName + "__" + suffix.ToString(CultureInfo.InvariantCulture);
					suffix++;
					key = name + "(" + (method.MethodSig?.Params.Count ?? 0) + ")";
				} while (!usedMethodNames.Add(key));
			}
			var shell = new MethodDefUser(name, null, method.ImplAttributes, method.Attributes);
			targetType.Methods.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.MethodMap[method] = shell;
		}
		var usedPropNames = new HashSet<string>(targetType.Properties.Select(p => p.Name?.String ?? ""), StringComparer.Ordinal);
		foreach (var prop in sourceType.Properties)
		{
			var shell = new PropertyDefUser(MakeUnique(prop.Name?.String ?? "", usedPropNames));
			targetType.Properties.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.PropertyMap[prop] = shell;
		}
		var usedEventNames = new HashSet<string>(targetType.Events.Select(e => e.Name?.String ?? ""), StringComparer.Ordinal);
		foreach (var evt in sourceType.Events)
		{
			var shell = new EventDefUser(MakeUnique(evt.Name?.String ?? "", usedEventNames), ctx.Target.CorLibTypes.Object.TypeDefOrRef);
			targetType.Events.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.EventMap[evt] = shell;
		}
		// Create generic parameter shells (type + methods).
		CreateGenericParamShells(ctx, sourceType.GenericParameters, targetType.GenericParameters);
		foreach (var method in sourceType.Methods)
		{
			if (method.GenericParameters.Count > 0 && ctx.MethodMap.TryGetValue(method, out var mapped))
				CreateGenericParamShells(ctx, method.GenericParameters, mapped.GenericParameters);
		}
	}

	private static string MethodKey(MethodDef method)
	{
		var name = method.Name?.String ?? "";
		var g = method.GenericParameters.Count;
		var ret = method.ReturnType?.FullName ?? "";
		var ps = string.Join(",", (method.MethodSig?.Params ?? new List<TypeSig>()).Select(p => p.FullName));
		return $"{name}`{g}({ps}):{ret}";
	}

	private static string MakeUnique(string name, HashSet<string> used)
	{
		if (used.Add(name))
			return name;
		for (var i = 0; ; i++)
		{
			var candidate = name + "__" + i.ToString(CultureInfo.InvariantCulture);
			if (used.Add(candidate))
				return candidate;
		}
	}

	private static void CreateGenericParamShells(MergeContext ctx, IList<GenericParam> source, IList<GenericParam> target)
	{
		foreach (var gp in source)
		{
			var shell = new GenericParamUser(gp.Number, gp.Flags, gp.Name);
			target.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.GenericParamMap[gp] = shell;
		}
	}

	private static void FillType(MergeContext ctx, TypeDef source, TypeDef target)
	{
		var importer = ctx.Importer;
		target.Attributes = source.Attributes;
		target.BaseType = source.BaseType is null ? null : importer.Import(source.BaseType);
		target.ClassLayout = source.ClassLayout is { } cl
			? ctx.Target.UpdateRowId(new ClassLayoutUser(cl.PackingSize, cl.ClassSize))
			: null;
		target.Interfaces.Clear();
		foreach (var iface in source.Interfaces)
		{
			var newIface = new InterfaceImplUser(ctx.Target.UpdateRowId(importer.Import(iface.Interface)));
			CopyCustomAttributes(ctx, iface.CustomAttributes, newIface.CustomAttributes, $"interface '{iface.Interface?.FullName}' on type '{source.FullName}'");
			target.Interfaces.Add(newIface);
		}
		FillGenericParams(ctx, source.GenericParameters, target.GenericParameters);
		target.CustomAttributes.Clear();
		target.DeclSecurities.Clear();
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes, $"type '{source.FullName}'");
		CopyDeclSecurities(ctx, source.DeclSecurities, target.DeclSecurities, $"type '{source.FullName}'");
		FillTypeMembers(ctx, source, target);
	}

	private static void FillTypeMembers(MergeContext ctx, TypeDef source, TypeDef target)
	{
		foreach (var field in source.Fields)
		{
			if (!ctx.FieldMap.TryGetValue(field, out var targetField))
				continue;
			var sig = field.FieldSig is null ? null : ctx.Importer.Import(field.FieldSig);
			targetField.FieldSig = sig ?? new FieldSig(ctx.Target.CorLibTypes.Object);
			CopyFieldMetadata(ctx, field, targetField);
		}
		foreach (var method in source.Methods)
		{
			if (!ctx.MethodMap.TryGetValue(method, out var targetMethod))
				continue;
			FillMethod(ctx, method, targetMethod);
		}
		foreach (var prop in source.Properties)
		{
			if (!ctx.PropertyMap.TryGetValue(prop, out var targetProp))
				continue;
			FillProperty(ctx, prop, targetProp);
		}
		foreach (var evt in source.Events)
		{
			if (!ctx.EventMap.TryGetValue(evt, out var targetEvt))
				continue;
			FillEvent(ctx, evt, targetEvt);
		}
	}

	private static void FillGenericParams(MergeContext ctx, IList<GenericParam> source, IList<GenericParam> target)
	{
		for (var i = 0; i < source.Count && i < target.Count; i++)
		{
			var src = source[i];
			var dst = target[i];
			dst.Kind = src.Kind is null ? null : ctx.Importer.Import(src.Kind);
			dst.GenericParamConstraints.Clear();
			foreach (var c in src.GenericParamConstraints)
			{
				if (c.Constraint is null)
					continue;
				var constraint = new GenericParamConstraintUser(ctx.Target.UpdateRowId(ctx.Importer.Import(c.Constraint)));
				CopyCustomAttributes(ctx, c.CustomAttributes, constraint.CustomAttributes, $"generic parameter constraint on '{src.Name}'");
				dst.GenericParamConstraints.Add(constraint);
			}
			CopyCustomAttributes(ctx, src.CustomAttributes, dst.CustomAttributes, $"generic parameter '{src.Name}'");
		}
	}

	private static void FillMethod(MergeContext ctx, MethodDef source, MethodDef target)
	{
		var importer = ctx.Importer;
		target.ImplAttributes = source.ImplAttributes;
		target.Attributes = source.Attributes;
		target.SemanticsAttributes = source.SemanticsAttributes;
		target.MethodSig = source.MethodSig is null ? null : importer.Import(source.MethodSig);
		target.ParamDefs.Clear();
		foreach (var param in source.ParamDefs)
		{
			var p = new ParamDefUser(param.Name, param.Sequence, param.Attributes);
			ctx.Target.UpdateRowId(p);
			if (param.HasConstant && param.Constant is not null)
				p.Constant = ctx.Target.UpdateRowId(new ConstantUser(param.Constant.Value, param.Constant.Type));
			if (param.MarshalType is not null)
				p.MarshalType = CopyMarshalType(ctx, param.MarshalType, $"parameter '{param.Name}' of method '{source.FullName}'");
			CopyCustomAttributes(ctx, param.CustomAttributes, p.CustomAttributes, $"parameter '{param.Name}' of method '{source.FullName}'");
			target.ParamDefs.Add(p);
		}
		target.Parameters.UpdateParameterTypes();
		FillGenericParams(ctx, source.GenericParameters, target.GenericParameters);
		target.CustomAttributes.Clear();
		target.DeclSecurities.Clear();
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes, $"method '{source.FullName}'");
		CopyDeclSecurities(ctx, source.DeclSecurities, target.DeclSecurities, $"method '{source.FullName}'");
		if (source.ExportInfo is not null)
			target.ExportInfo = new MethodExportInfo(source.ExportInfo.Name, source.ExportInfo.Ordinal, source.ExportInfo.Options);
		if (source.ImplMap is not null)
		{
			var moduleName = source.ImplMap.Module?.Name?.String ?? "";
			if (moduleName.Length == 0)
				throw new InvalidOperationException($"P/Invoke method '{source.FullName}' has no module reference.");
			var modRef = FindOrCreateModuleRef(ctx.Target, moduleName);
			target.ImplMap = ctx.Target.UpdateRowId(new ImplMapUser(modRef, source.ImplMap.Name, source.ImplMap.Attributes));
		}
		foreach (var ovr in source.Overrides)
		{
			var body = MapMethod(ctx, ovr.MethodBody) as IMethodDefOrRef;
			var decl = MapMethod(ctx, ovr.MethodDeclaration) as IMethodDefOrRef;
			if (body is not null && decl is not null && !target.Overrides.Any(o => ReferenceEquals(o.MethodBody, body) && ReferenceEquals(o.MethodDeclaration, decl)))
				target.Overrides.Add(new MethodOverride(body, decl));
		}
		if (source.Body is CilBody cil)
			target.Body = CopyCilBody(ctx, source, target, cil);
		else if (source.NativeBody is { } native)
		{
			target.Body = null;
			target.NativeBody = new dnlib.DotNet.Emit.NativeMethodBody(native.RVA);
		}
		else
			target.Body = null;
	}

	private static IMethod? MapMethod(MergeContext ctx, IMethod? method) => method switch
	{
		MethodDef md => ctx.MethodMap.TryGetValue(md, out var mapped) ? mapped : ctx.Importer.Import(md),
		MemberRef mr => ctx.Importer.Import(mr),
		MethodSpec ms => ctx.Importer.Import(ms),
		_ => null,
	};

	private static void CopyFieldMetadata(MergeContext ctx, FieldDef source, FieldDef target)
	{
		target.Attributes = source.Attributes;
		target.Constant = source.HasConstant && source.Constant is not null
			? ctx.Target.UpdateRowId(new ConstantUser(source.Constant.Value, source.Constant.Type))
			: null;
		target.MarshalType = source.MarshalType is not null
			? CopyMarshalType(ctx, source.MarshalType, $"field '{source.FullName}'")
			: null;
		target.FieldOffset = source.FieldOffset;
		if (source.HasFieldRVA)
		{
			target.InitialValue = source.InitialValue?.ToArray();
			target.RVA = 0;
		}
		else
		{
			target.InitialValue = null;
			target.RVA = 0;
		}
		if (source.ImplMap is not null)
		{
			var moduleName = source.ImplMap.Module?.Name?.String ?? "";
			if (moduleName.Length == 0)
				throw new InvalidOperationException($"P/Invoke field '{source.FullName}' has no module reference.");
			var modRef = FindOrCreateModuleRef(ctx.Target, moduleName);
			target.ImplMap = ctx.Target.UpdateRowId(new ImplMapUser(modRef, source.ImplMap.Name, source.ImplMap.Attributes));
		}
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes, $"field '{source.FullName}'");
	}

	private static MarshalType CopyMarshalType(MergeContext ctx, MarshalType src, string owner)
	{
		try
		{
			switch (src)
			{
			case RawMarshalType raw:
				return new RawMarshalType(raw.Data);
			case FixedSysStringMarshalType fixedSysString:
				return new FixedSysStringMarshalType(fixedSysString.Size);
			case SafeArrayMarshalType safeArray:
				return new SafeArrayMarshalType(safeArray.VariantType, ImportCaTypeOrNull(ctx, safeArray.UserDefinedSubType));
			case FixedArrayMarshalType fixedArray:
				return new FixedArrayMarshalType(fixedArray.Size, fixedArray.ElementType);
			case ArrayMarshalType array:
				return new ArrayMarshalType(array.ElementType, array.ParamNumber, array.Size, array.Flags);
			case CustomMarshalType custom:
				return new CustomMarshalType(custom.Guid, custom.NativeTypeName,
					custom.CustomMarshaler is null ? null : ctx.Importer.Import(custom.CustomMarshaler), custom.Cookie);
			case InterfaceMarshalType @interface:
				return new InterfaceMarshalType(@interface.NativeType, @interface.IidParamIndex);
			default:
				if (src.GetType() != typeof(MarshalType))
					throw new NotSupportedException($"Unsupported marshal descriptor type '{src.GetType().Name}'.");
				return new MarshalType(src.NativeType);
			}
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			throw new InvalidOperationException($"Failed to import marshal descriptor on {owner}: {ex.Message}", ex);
		}
	}

	private static ITypeDefOrRef? ImportCaTypeOrNull(MergeContext ctx, ITypeDefOrRef? type) =>
		type is null ? null : ctx.Importer.Import(type);

	private static ModuleRef FindOrCreateModuleRef(ModuleDef target, string name)
	{
		var existing = target.GetModuleRefs().FirstOrDefault(m => string.Equals(m.Name?.String, name, StringComparison.Ordinal));
		if (existing is not null)
			return existing;
		return target.UpdateRowId(new ModuleRefUser(target, name));
	}

	private static void FillProperty(MergeContext ctx, PropertyDef source, PropertyDef target)
	{
		target.Attributes = source.Attributes;
		target.PropertySig = source.PropertySig is null ? null : ctx.Importer.Import(source.PropertySig);
		if (source.HasConstant && source.Constant is not null)
			target.Constant = ctx.Target.UpdateRowId(new ConstantUser(source.Constant.Value, source.Constant.Type));
		if (!(source.HasConstant && source.Constant is not null))
			target.Constant = null;
		target.GetMethods.Clear();
		target.SetMethods.Clear();
		target.OtherMethods.Clear();
		foreach (var m in source.GetMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.GetMethods.Add(mapped); mapped.IsGetter = true; }
		foreach (var m in source.SetMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.SetMethods.Add(mapped); mapped.IsSetter = true; }
		foreach (var m in source.OtherMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.OtherMethods.Add(mapped); mapped.IsOther = true; }
		target.CustomAttributes.Clear();
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes, $"property '{source.FullName}'");
	}

	private static void FillEvent(MergeContext ctx, EventDef source, EventDef target)
	{
		target.Attributes = source.Attributes;
		target.EventType = source.EventType is null ? null : ctx.Importer.Import(source.EventType);
		if (source.AddMethod is not null && ctx.MethodMap.TryGetValue(source.AddMethod, out var add)) { target.AddMethod = add; add.IsAddOn = true; }
		if (source.RemoveMethod is not null && ctx.MethodMap.TryGetValue(source.RemoveMethod, out var rem)) { target.RemoveMethod = rem; rem.IsRemoveOn = true; }
		if (source.InvokeMethod is not null && ctx.MethodMap.TryGetValue(source.InvokeMethod, out var inv)) { target.InvokeMethod = inv; inv.IsFire = true; }
		target.OtherMethods.Clear();
		foreach (var m in source.OtherMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.OtherMethods.Add(mapped); mapped.IsOther = true; }
		target.CustomAttributes.Clear();
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes, $"event '{source.FullName}'");
	}

	private static CilBody CopyCilBody(MergeContext ctx, MethodDef sourceMethod, MethodDef targetMethod, CilBody sourceBody)
	{
		var importer = ctx.Importer;
		var body = new CilBody
		{
			KeepOldMaxStack = sourceBody.KeepOldMaxStack,
			InitLocals = sourceBody.InitLocals,
			MaxStack = sourceBody.MaxStack,
			LocalVarSigTok = 0,
			HeaderSize = sourceBody.HeaderSize,
		};
		var localMap = new Dictionary<Local, Local>();
		foreach (var local in sourceBody.Variables)
		{
			var sig = local.Type is null ? ctx.Target.CorLibTypes.Object : importer.Import(local.Type);
			var newLocal = new Local(sig, local.Name, local.Index) { Attributes = local.Attributes };
			body.Variables.Add(newLocal);
			localMap[local] = newLocal;
		}
		var instrMap = new Dictionary<Instruction, Instruction>();
		foreach (var instr in sourceBody.Instructions)
		{
			var copy = new Instruction();
			instrMap[instr] = copy;
		}
		var targetParameters = targetMethod.Parameters;
		foreach (var instr in sourceBody.Instructions)
		{
			var copy = instrMap[instr];
			copy.OpCode = instr.OpCode;
			copy.Operand = MapOperand(ctx, instr.Operand, instrMap, localMap, targetParameters);
			if (instr.SequencePoint is not null)
				copy.SequencePoint = instr.SequencePoint.Clone();
			body.Instructions.Add(copy);
		}
		void MapInstructionEndpoint(Instruction? i, Action<Instruction?> set) => set(i is not null && instrMap.TryGetValue(i, out var mapped) ? mapped : null);
		foreach (var eh in sourceBody.ExceptionHandlers)
		{
			var copy = new ExceptionHandler(eh.HandlerType);
			MapInstructionEndpoint(eh.TryStart, i => copy.TryStart = i);
			MapInstructionEndpoint(eh.TryEnd, i => copy.TryEnd = i);
			MapInstructionEndpoint(eh.FilterStart, i => copy.FilterStart = i);
			MapInstructionEndpoint(eh.HandlerStart, i => copy.HandlerStart = i);
			MapInstructionEndpoint(eh.HandlerEnd, i => copy.HandlerEnd = i);
			if (eh.CatchType is not null)
				copy.CatchType = importer.Import(eh.CatchType);
			body.ExceptionHandlers.Add(copy);
		}
		body.UpdateInstructionOffsets();
		return body;
	}

	private static object? MapOperand(MergeContext ctx, object? operand, Dictionary<Instruction, Instruction> instrMap,
		Dictionary<Local, Local> localMap, ParameterList targetParameters)
	{
		var importer = ctx.Importer;
		switch (operand)
		{
		case null:
			return null;
		case Instruction target:
			return instrMap.TryGetValue(target, out var mapped) ? mapped : null;
		case IList<Instruction> targets:
		{
			var list = new Instruction?[targets.Count];
			for (var i = 0; i < targets.Count; i++)
				list[i] = instrMap.TryGetValue(targets[i], out var t) ? t : null;
			return list;
		}
		case Local local:
			return localMap.TryGetValue(local, out var mappedLocal) ? mappedLocal : local;
		case Parameter parameter:
			try
			{
				var index = parameter.Index;
				if (index >= 0 && index < targetParameters.Count)
					return targetParameters[index];
			}
			catch { }
			return parameter;
		case ITypeDefOrRef type:
			return importer.Import(type);
		case IField field:
			return importer.Import(field);
		case IMethod method:
			return MapMethod(ctx, method);
		case MethodSig msig:
			return importer.Import(msig);
		case StandAloneSig sas:
			return importer.Import(sas.Signature);
		case string or sbyte or byte or short or ushort or int or uint or long or ulong or float or double:
			return operand;
		default:
			return operand;
		}
	}

	private static void CopyCustomAttributes(MergeContext ctx, IList<CustomAttribute> source, IList<CustomAttribute> target, string owner)
	{
		foreach (var ca in source)
		{
			var attributeName = ca.TypeFullName ?? "<unknown>";
			try
			{
				ICustomAttributeType? ctor = null;
				if (ca.Constructor is MethodDef md)
					ctor = ctx.MethodMap.TryGetValue(md, out var mapped)
						? mapped
						: ctx.Target.UpdateRowId(ctx.Importer.Import(md)) as ICustomAttributeType;
				else if (ca.Constructor is MemberRef mr)
					ctor = ctx.Target.UpdateRowId(ctx.Importer.Import(mr)) as ICustomAttributeType;
				else if (ca.Constructor is MethodSpec ms)
					ctor = ctx.Target.UpdateRowId(ctx.Importer.Import(ms)) as ICustomAttributeType;
				if (ctor is null)
					throw new InvalidOperationException("The attribute constructor could not be mapped.");
				var raw = ca.RawData;
				if (ca.IsRawBlob || (raw is not null && raw.Length > 0))
				{
					target.Add(new CustomAttribute(ctor, raw ?? Array.Empty<byte>()));
				}
				else
				{
					var args = new List<CAArgument>();
					foreach (var arg in ca.ConstructorArguments)
					{
						if (arg.Type is null)
							throw new InvalidOperationException("A constructor argument has no type.");
						var type = ctx.Importer.Import(arg.Type);
						args.Add(new CAArgument(type, ImportCaValue(ctx, arg.Value)));
					}
					var named = new List<CANamedArgument>();
					foreach (var na in ca.NamedArguments)
					{
						if (na.Type is null)
							throw new InvalidOperationException($"Named argument '{na.Name}' has no type.");
						var type = ctx.Importer.Import(na.Type);
						var value = na.Argument is { } caArg ? caArg.Value : na.Value;
						named.Add(new CANamedArgument(na.IsField, type, na.Name, new CAArgument(type, ImportCaValue(ctx, value))));
					}
					target.Add(new CustomAttribute(ctor, args, named));
				}
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				throw new InvalidOperationException($"Failed to import custom attribute '{attributeName}' on {owner}: {ex.Message}", ex);
			}
		}
	}

	private static object? ImportCaValue(MergeContext ctx, object? value)
	{
		switch (value)
		{
		case null:
			return null;
		case CAArgument boxed:
			return new CAArgument(ctx.Importer.Import(boxed.Type), ImportCaValue(ctx, boxed.Value));
		case TypeSig ts:
			return ctx.Importer.Import(ts);
		case ITypeDefOrRef tdr:
			return ctx.Importer.Import(tdr);
		case IList<CAArgument> list:
			var result = new List<CAArgument>(list.Count);
			foreach (var item in list)
				result.Add(new CAArgument(ctx.Importer.Import(item.Type), ImportCaValue(ctx, item.Value)));
			return result;
		default:
			return value;
		}
	}

	private static void CopyDeclSecurities(MergeContext ctx, IList<DeclSecurity> source, IList<DeclSecurity> target, string owner)
	{
		foreach (var ds in source)
		{
			try
			{
				var attrs = new List<SecurityAttribute>();
				foreach (var sa in ds.SecurityAttributes)
				{
					if (sa.AttributeType is null)
						throw new InvalidOperationException("A security attribute has no attribute type.");
					var type = ctx.Importer.Import(sa.AttributeType);
					var newSa = new SecurityAttribute(type);
					foreach (var na in sa.NamedArguments)
					{
						if (na.Type is null)
							throw new InvalidOperationException($"Named argument '{na.Name}' has no type.");
						var sig = ctx.Importer.Import(na.Type);
						var value = na.Argument is { } caArg ? caArg.Value : na.Value;
						newSa.NamedArguments.Add(new CANamedArgument(na.IsField, sig, na.Name, new CAArgument(sig, ImportCaValue(ctx, value))));
					}
					attrs.Add(newSa);
				}
				var imported = ctx.Target.UpdateRowId(new DeclSecurityUser(ds.Action, attrs));
				CopyCustomAttributes(ctx, ds.CustomAttributes, imported.CustomAttributes, $"declarative security on {owner}");
				target.Add(imported);
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				throw new InvalidOperationException($"Failed to import declarative security on {owner}: {ex.Message}", ex);
			}
		}
	}

	private static void ImportResources(MergeContext ctx)
	{
		// Baseline ModuleImporter.ImportResources imports every source resource; duplicate names
		// are preserved so metadata stays faithful to the merged source assembly, but are reported
		// as durable warnings because duplicate manifest-resource names are ambiguous at runtime.
		var seenResourceNames = new HashSet<string>(ctx.Target.Resources.Select(r => r.Name?.String ?? ""), StringComparer.Ordinal);
		foreach (var resource in ctx.Source.Resources)
		{
			var owner = $"resource '{resource.Name}'";
			try
			{
				if (!seenResourceNames.Add(resource.Name?.String ?? ""))
					ctx.Warnings.Add($"Resource '{resource.Name}' was imported with a duplicate name; the merged module contains multiple resources with that name.");
				Resource imported = resource switch
				{
					EmbeddedResource er => new EmbeddedResource(er.Name, er.CreateReader().ToArray(), er.Attributes),
					AssemblyLinkedResource alr => new AssemblyLinkedResource(alr.Name, ImportAssemblyRef(ctx, alr.Assembly), alr.Attributes),
					LinkedResource lr => ImportLinkedResource(ctx, lr),
					_ => throw new NotSupportedException($"Unsupported resource type '{resource.GetType().Name}'."),
				};
				CopyCustomAttributes(ctx, resource.CustomAttributes, imported.CustomAttributes, owner);
				ctx.Target.Resources.Add(imported);
				ctx.ImportedResources++;
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				throw new InvalidOperationException($"Failed to import {owner}: {ex.Message}", ex);
			}
		}
	}

	private static LinkedResource ImportLinkedResource(MergeContext ctx, LinkedResource lr)
	{
		FileDef? file = null;
		if (lr.File is not null)
		{
			file = ctx.Target.UpdateRowId(new FileDefUser(lr.File.Name, lr.File.Flags, lr.File.HashValue ?? Array.Empty<byte>()));
			CopyCustomAttributes(ctx, lr.File.CustomAttributes, file.CustomAttributes, $"linked resource file '{lr.File.Name}'");
		}
		return new LinkedResource(lr.Name, file, lr.Attributes) { Hash = lr.Hash };
	}

	private static AssemblyRef? ImportAssemblyRef(MergeContext ctx, IAssembly? assembly)
	{
		if (assembly is null)
			return null;
		var existing = ctx.Target.GetAssemblyRefs().FirstOrDefault(r =>
			string.Equals(r.Name?.String, assembly.Name?.String, StringComparison.Ordinal) &&
			(r.Version?.ToString() ?? "") == (assembly.Version?.ToString() ?? ""));
		if (existing is not null)
			return existing;
		var pk = assembly.PublicKeyOrToken is null ? new PublicKeyToken() : assembly.PublicKeyOrToken;
		if (pk is PublicKey publicKey)
			pk = publicKey.Token;
		return ctx.Target.UpdateRowId(new AssemblyRefUser(assembly.Name, assembly.Version, pk, assembly.Culture ?? ""));
	}
}
