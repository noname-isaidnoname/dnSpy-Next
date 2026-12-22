using System.Globalization;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

/// <summary>
/// Simplified port of dnSpy.AsmEditor's ModuleImporter/Merge With Assembly: imports all
/// non-conflicting types, members and resources from a source module into a target module,
/// remapping tokens through a custom <see cref="ImportMapper"/>. Top-level type name conflicts
/// are renamed using the baseline <c>Name__N</c> convention.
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
	public MetadataEditResult Merge(LoadedAssembly target, byte[] sourceModuleBytes)
	{
		if (target is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		if (sourceModuleBytes is null || sourceModuleBytes.Length == 0)
			return MetadataEditResult.Fail("Source module bytes are required.");
		try
		{
			var currentBytes = MetadataEditor.CaptureSnapshot(target);
			using var targetClone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(target.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			using var sourceModule = ModuleDefMD.Load(sourceModuleBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(targetClone.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			if (IsNonSupportedMerge(target, sourceModule))
				return MetadataEditResult.Fail($"Can't merge with {sourceModule.Assembly} because it's a dependency");
			var summary = MergeInto(targetClone, sourceModule);
			var bytes = MetadataEditor.SerializeClone(targetClone);
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check is null)
					return MetadataEditResult.Fail("Merged module failed validation.");
			}
			target.ReplaceEditedModule(bytes);
			return MetadataEditResult.Ok(null, $"Merged {summary.ImportedTypes} type(s), {summary.ImportedResources} resource(s)", bytes);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail($"Merge failed: {ex.Message}");
		}
	}

	public MergeSummary MergeInto(ModuleDef target, ModuleDef source)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(source);
		var ctx = new MergeContext { Target = target, Source = source };
		var mapper = new MergeImportMapper(ctx);
		ctx.Importer = new Importer(target, ImporterOptions.TryToUseExistingAssemblyRefs, new GenericParamContext(), mapper);

		// Phase 1: create all type shells (top-level conflicts renamed with __N).
		var usedTopLevel = new HashSet<string>(target.Types.Select(t => (t.Namespace?.String ?? "") + "\0" + (t.Name?.String ?? "")), StringComparer.Ordinal);
		var shells = new List<(TypeDef Source, TypeDef Target)>();
		foreach (var sourceType in source.Types)
		{
			if (sourceType.IsGlobalModuleType)
				continue;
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
		// Create field/method/property/event shells.
		foreach (var (sourceType, targetType) in shells)
			CreateMemberShells(ctx, sourceType, targetType);
		// Global module members.
		CreateMemberShells(ctx, source.GlobalType, target.GlobalType);

		// Phase 2: fill type definitions, members, bodies, attributes.
		foreach (var (sourceType, targetType) in shells)
			FillType(ctx, sourceType, targetType);
		FillTypeMembers(ctx, source.GlobalType, target.GlobalType);

		// Resources.
		ImportResources(ctx);
		return new MergeSummary(ctx.ImportedTypes, ctx.ImportedResources, Array.Empty<string>());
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
		foreach (var prop in sourceType.Properties)
		{
			var shell = new PropertyDefUser(prop.Name);
			targetType.Properties.Add(shell);
			ctx.Target.UpdateRowId(shell);
			ctx.PropertyMap[prop] = shell;
		}
		foreach (var evt in sourceType.Events)
		{
			var shell = new EventDefUser(evt.Name, ctx.Target.CorLibTypes.Object.TypeDefOrRef);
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
		target.BaseType = source.BaseType is null ? null : importer.Import(source.BaseType);
		if (source.ClassLayout is { } cl)
			target.ClassLayout = ctx.Target.UpdateRowId(new ClassLayoutUser(cl.PackingSize, cl.ClassSize));
		target.Interfaces.Clear();
		foreach (var iface in source.Interfaces)
		{
			var newIface = new InterfaceImplUser(ctx.Target.UpdateRowId(importer.Import(iface.Interface)));
			CopyCustomAttributes(ctx, iface.CustomAttributes, newIface.CustomAttributes);
			target.Interfaces.Add(newIface);
		}
		FillGenericParams(ctx, source.GenericParameters, target.GenericParameters);
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes);
		CopyDeclSecurities(ctx, source.DeclSecurities, target.DeclSecurities);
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
				CopyCustomAttributes(ctx, c.CustomAttributes, constraint.CustomAttributes);
				dst.GenericParamConstraints.Add(constraint);
			}
			CopyCustomAttributes(ctx, src.CustomAttributes, dst.CustomAttributes);
		}
	}

	private static void FillMethod(MergeContext ctx, MethodDef source, MethodDef target)
	{
		var importer = ctx.Importer;
		target.ImplAttributes = source.ImplAttributes;
		target.Attributes = source.Attributes;
		target.MethodSig = source.MethodSig is null ? null : importer.Import(source.MethodSig);
		target.ParamDefs.Clear();
		foreach (var param in source.ParamDefs)
		{
			var p = new ParamDefUser(param.Name, param.Sequence, param.Attributes);
			ctx.Target.UpdateRowId(p);
			if (param.HasConstant && param.Constant is not null)
				p.Constant = ctx.Target.UpdateRowId(new ConstantUser(param.Constant.Value, param.Constant.Type));
			if (param.HasFieldMarshal && param.MarshalType is not null)
				p.MarshalType = CopyMarshalType(param.MarshalType);
			CopyCustomAttributes(ctx, param.CustomAttributes, p.CustomAttributes);
			target.ParamDefs.Add(p);
		}
		target.Parameters.UpdateParameterTypes();
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes);
		CopyDeclSecurities(ctx, source.DeclSecurities, target.DeclSecurities);
		if (source.ImplMap is not null)
		{
			var modRef = FindOrCreateModuleRef(ctx.Target, source.ImplMap.Module?.Name?.String ?? "");
			if (modRef is not null)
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
		if (source.HasConstant && source.Constant is not null)
			target.Constant = ctx.Target.UpdateRowId(new ConstantUser(source.Constant.Value, source.Constant.Type));
		if (source.HasFieldMarshal && source.MarshalType is not null)
			target.MarshalType = CopyMarshalType(source.MarshalType);
		target.FieldOffset = source.FieldOffset;
		if (source.HasFieldRVA)
		{
			target.InitialValue = source.InitialValue?.ToArray();
			target.RVA = source.RVA;
		}
		if (source.ImplMap is not null)
		{
			var modRef = FindOrCreateModuleRef(ctx.Target, source.ImplMap.Module?.Name?.String ?? "");
			if (modRef is not null)
				target.ImplMap = ctx.Target.UpdateRowId(new ImplMapUser(modRef, source.ImplMap.Name, source.ImplMap.Attributes));
		}
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes);
	}

	private static MarshalType? CopyMarshalType(MarshalType src)
	{
		try { return new MarshalType(src.NativeType); }
		catch { return null; }
	}

	private static ModuleRef? FindOrCreateModuleRef(ModuleDef target, string name)
	{
		if (string.IsNullOrEmpty(name))
			return null;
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
		target.GetMethods.Clear();
		target.SetMethods.Clear();
		target.OtherMethods.Clear();
		foreach (var m in source.GetMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.GetMethods.Add(mapped); mapped.IsGetter = true; }
		foreach (var m in source.SetMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.SetMethods.Add(mapped); mapped.IsSetter = true; }
		foreach (var m in source.OtherMethods)
			if (ctx.MethodMap.TryGetValue(m, out var mapped)) { target.OtherMethods.Add(mapped); mapped.IsOther = true; }
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes);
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
		CopyCustomAttributes(ctx, source.CustomAttributes, target.CustomAttributes);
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

	private static void CopyCustomAttributes(MergeContext ctx, IList<CustomAttribute> source, IList<CustomAttribute> target)
	{
		foreach (var ca in source)
		{
			try
			{
				ICustomAttributeType? ctor = null;
				if (ca.Constructor is MethodDef md)
					ctor = ctx.MethodMap.TryGetValue(md, out var mapped) ? mapped : ctx.Importer.Import(md) as ICustomAttributeType;
				else if (ca.Constructor is MemberRef mr)
					ctor = ctx.Target.UpdateRowId(ctx.Importer.Import(mr)) as ICustomAttributeType;
				if (ctor is null)
					continue;
				var raw = ca.RawData;
				if (raw is not null && raw.Length > 0)
				{
					target.Add(new CustomAttribute(ctor, raw));
				}
				else
				{
					var args = new List<CAArgument>();
					foreach (var arg in ca.ConstructorArguments)
					{
						var type = ctx.Importer.Import(arg.Type);
						args.Add(new CAArgument(type, ImportCaValue(ctx, arg.Value)));
					}
					var named = new List<CANamedArgument>();
					foreach (var na in ca.NamedArguments)
					{
						var type = ctx.Importer.Import(na.Type);
						named.Add(new CANamedArgument(na.IsField, type, na.Name, new CAArgument(type, ImportCaValue(ctx, na.Argument is { } caArg ? caArg.Value : na.Value))));
					}
					target.Add(new CustomAttribute(ctor, args, named));
				}
			}
			catch
			{
				// Skip malformed attribute that cannot be imported.
			}
		}
	}

	private static object? ImportCaValue(MergeContext ctx, object? value)
	{
		switch (value)
		{
		case null:
			return null;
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

	private static void CopyDeclSecurities(MergeContext ctx, IList<DeclSecurity> source, IList<DeclSecurity> target)
	{
		foreach (var ds in source)
		{
			try
			{
				var attrs = new List<SecurityAttribute>();
				foreach (var sa in ds.SecurityAttributes)
				{
					var type = sa.AttributeType is null ? null : ctx.Importer.Import(sa.AttributeType);
					if (type is null)
						continue;
					var newSa = new SecurityAttribute(type);
					foreach (var na in sa.NamedArguments)
					{
						var sig = na.Type is null ? null : ctx.Importer.Import(na.Type);
						if (sig is null)
							continue;
						object? value = na.Value;
						if (value is ITypeDefOrRef tdr)
							value = ctx.Importer.Import(tdr);
						newSa.NamedArguments.Add(new CANamedArgument(na.IsField, sig, na.Name, new CAArgument(sig, value)));
					}
					attrs.Add(newSa);
				}
				target.Add(ctx.Target.UpdateRowId(new DeclSecurityUser(ds.Action, attrs)));
			}
			catch
			{
			}
		}
	}

	private static void ImportResources(MergeContext ctx)
	{
		var existingNames = new HashSet<string>(ctx.Target.Resources.Select(r => r.Name?.String ?? ""), StringComparer.Ordinal);
		foreach (var resource in ctx.Source.Resources)
		{
			var name = resource.Name?.String ?? "";
			if (!existingNames.Add(name))
				continue;
			try
			{
				Resource? imported = resource switch
				{
					EmbeddedResource er => new EmbeddedResource(er.Name, er.CreateReader().ToArray(), er.Attributes),
					AssemblyLinkedResource alr => new AssemblyLinkedResource(alr.Name, ImportAssemblyRef(ctx, alr.Assembly), alr.Attributes),
					LinkedResource lr => ImportLinkedResource(ctx, lr),
					_ => null,
				};
				if (imported is null)
					continue;
				CopyCustomAttributes(ctx, resource.CustomAttributes, imported.CustomAttributes);
				ctx.Target.Resources.Add(imported);
				ctx.ImportedResources++;
			}
			catch
			{
			}
		}
	}

	private static LinkedResource ImportLinkedResource(MergeContext ctx, LinkedResource lr)
	{
		FileDef? file = null;
		if (lr.File is not null)
		{
			file = ctx.Target.UpdateRowId(new FileDefUser(lr.File.Name, lr.File.Flags, lr.File.HashValue ?? Array.Empty<byte>()));
			CopyCustomAttributes(ctx, lr.File.CustomAttributes, file.CustomAttributes);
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
