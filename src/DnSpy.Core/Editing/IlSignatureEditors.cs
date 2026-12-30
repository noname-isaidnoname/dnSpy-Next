using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Options for editing a MemberRef signature (fmr. DnlibDialogs MemberRefVM).</summary>
public sealed class MemberRefEditOptions
{
	public uint? ExistingToken { get; set; }
	public string ParentType { get; set; } = "System.Object";
	public string Name { get; set; } = "";
	public bool IsField { get; set; }
	public string FieldType { get; set; } = "System.Object";
	public string ReturnType { get; set; } = "System.Void";
	public List<string> ParameterTypes { get; set; } = new();
	public List<string> ParameterTypesAfterSentinel { get; set; } = new();
	public CallingConvention? CallingConvention { get; set; }
	public bool HasThis { get; set; } = true;
	public bool ExplicitThis { get; set; }
	public bool? GenericFlag { get; set; }
	public uint GenericParameterCount { get; set; }
	public int? SentinelParameterIndex { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing a StandAloneSig method signature (calli/calli-like operands).</summary>
public sealed class MethodSigEditOptions
{
	public uint? ExistingToken { get; set; }
	public string ReturnType { get; set; } = "System.Void";
	public List<string> ParameterTypes { get; set; } = new();
	public List<string> ParameterTypesAfterSentinel { get; set; } = new();
	public CallingConvention? CallingConvention { get; set; }
	public bool HasThis { get; set; }
	public bool ExplicitThis { get; set; }
	public bool? GenericFlag { get; set; }
	public uint GenericParameterCount { get; set; }
	public int? SentinelParameterIndex { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for creating or editing a TypeSpec row from signature text.</summary>
public sealed class TypeSpecEditOptions
{
	public uint? ExistingToken { get; set; }
	public string Signature { get; set; } = "System.Object";
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

/// <summary>Options for editing a MethodSpec instantiation (fmr. DnlibDialogs MethodSpecVM).</summary>
public sealed class MethodSpecEditOptions
{
	public uint? ExistingToken { get; set; }
	public uint MethodToken { get; set; }
	public List<string> GenericArguments { get; set; } = new();
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
}

public sealed partial class IlMethodEditor
{
	/// <summary>Creates or updates a MemberRef (field or method) row and validates/swaps the module clone.</summary>
	public static IlTokenImportResult EditMemberRef(LoadedAssembly assembly, MemberRefEditOptions options)
	{
		if (assembly is null)
			return IlTokenImportResult.Fail("No assembly is loaded.");
		if (options is null)
			return IlTokenImportResult.Fail("MemberRef options are required.");
		try
		{
			var currentBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
			using var clone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(assembly.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			var ctx = new TypeNameParserContext(clone);
			var parentSig = ctx.ParseTypeDefOrRef(options.ParentType);
			var name = (options.Name ?? "").Trim();
			if (name.Length == 0)
				return IlTokenImportResult.Fail("MemberRef name cannot be empty.");
			CallingConventionSig sig;
			if (options.IsField)
			{
				var fieldType = ctx.ParseTypeSig(options.FieldType, allowVoid: false);
				sig = new FieldSig(fieldType);
			}
			else
			{
				var msig = BuildMethodSig(ctx, options.ReturnType, options.ParameterTypes, options.ParameterTypesAfterSentinel,
					options.CallingConvention, options.HasThis, options.ExplicitThis, options.GenericFlag,
					options.GenericParameterCount, options.SentinelParameterIndex);
				sig = msig;
			}
			MemberRef memberRef;
			if (options.ExistingToken is { } existingToken && existingToken != 0 &&
				LoadedAssembly.ResolveToken(clone, (int)existingToken) is MemberRef existing)
			{
				existing.Class = parentSig;
				existing.Name = name;
				existing.Signature = sig;
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, existing, options.CustomAttributes);
				memberRef = existing;
			}
			else
			{
				memberRef = clone.UpdateRowId(sig is FieldSig fieldSig
					? new MemberRefUser(clone, name, fieldSig, parentSig)
					: new MemberRefUser(clone, name, (MethodSig)sig, parentSig));
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, memberRef, options.CustomAttributes);
				EnsureImportedTokenPersists(clone, memberRef);
			}
			var token = memberRef.MDToken.Raw;
			var bytes = SerializeCloneModule(clone);
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check.ResolveToken((int)token) is null)
					return IlTokenImportResult.Fail("Edited MemberRef did not survive serialization.");
			}
			assembly.ReplaceEditedModule(bytes);
			return new IlTokenImportResult(true, null, token, memberRef.ToString());
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlTokenImportResult.Fail($"Editing MemberRef failed: {ex.Message}");
		}
	}

	/// <summary>Creates or updates a MethodSpec row and validates/swaps the module clone.</summary>
	public static IlTokenImportResult EditMethodSpec(LoadedAssembly assembly, MethodSpecEditOptions options)
	{
		if (assembly is null)
			return IlTokenImportResult.Fail("No assembly is loaded.");
		if (options is null)
			return IlTokenImportResult.Fail("MethodSpec options are required.");
		try
		{
			var currentBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
			using var clone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(assembly.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			var ctx = new TypeNameParserContext(clone);
			var resolved = LoadedAssembly.ResolveToken(clone, (int)options.MethodToken);
			IMethodDefOrRef method = resolved switch
			{
				MethodDef md => md,
				MemberRef mr => mr,
				MethodSpec ms => (IMethodDefOrRef)ms.Method,
				_ => throw new InvalidOperationException($"Token 0x{options.MethodToken:X8} is not a method or MemberRef."),
			};
			var instArgs = options.GenericArguments.Select(a => ctx.ParseTypeSig(a, allowVoid: false)).ToList();
			var inst = new GenericInstMethodSig(instArgs);
			MethodSpec spec;
			if (options.ExistingToken is { } existingToken && existingToken != 0 &&
				LoadedAssembly.ResolveToken(clone, (int)existingToken) is MethodSpec existing)
			{
				existing.Method = method;
				existing.Instantiation = inst;
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, existing, options.CustomAttributes);
				spec = existing;
			}
			else
			{
				spec = clone.UpdateRowId(new MethodSpecUser(method, inst));
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, spec, options.CustomAttributes);
				EnsureImportedTokenPersists(clone, spec);
			}
			var token = spec.MDToken.Raw;
			var bytes = SerializeCloneModule(clone);
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check.ResolveToken((int)token) is null)
					return IlTokenImportResult.Fail("Edited MethodSpec did not survive serialization.");
			}
			assembly.ReplaceEditedModule(bytes);
			return new IlTokenImportResult(true, null, token, spec.ToString());
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlTokenImportResult.Fail($"Editing MethodSpec failed: {ex.Message}");
		}
	}

	private static MethodSig BuildMethodSig(TypeNameParserContext ctx, string returnType, IList<string> parameterTypes,
		IList<string> parameterTypesAfterSentinel, CallingConvention? callingConvention, bool hasThis, bool explicitThis,
		bool? genericFlag, uint genericParameterCount, int? sentinelParameterIndex)
	{
		var ret = ctx.ParseTypeSig(returnType, allowVoid: true);
		var conv = (callingConvention ?? CallingConvention.Default) & CallingConvention.Mask;
		if (genericFlag ?? (genericParameterCount > 0))
			conv |= CallingConvention.Generic;
		if (hasThis)
			conv |= CallingConvention.HasThis;
		if (explicitThis)
		{
			if (!hasThis)
				throw new InvalidOperationException("ExplicitThis requires HasThis.");
			conv |= CallingConvention.ExplicitThis;
		}
		var msig = new MethodSig(conv)
		{
			RetType = ret,
			GenParamCount = genericParameterCount,
		};
		var all = parameterTypes.Select(p => ctx.ParseTypeSig(p, allowVoid: false)).ToList();
		if (sentinelParameterIndex is { } sentinel)
		{
			if (sentinel < 0 || sentinel > all.Count)
				throw new InvalidOperationException($"Sentinel parameter index {sentinel} is outside the parameter list.");
			if (all.Count > 0 && (conv & CallingConvention.Mask) == 0)
				conv |= CallingConvention.VarArg;
			msig.CallingConvention = conv;
			for (var i = 0; i < sentinel; i++)
				msig.Params.Add(all[i]);
			msig.ParamsAfterSentinel = new List<TypeSig>();
			for (var i = sentinel; i < all.Count; i++)
				msig.ParamsAfterSentinel.Add(all[i]);
			if (parameterTypesAfterSentinel is { Count: > 0 })
			{
				foreach (var pt in parameterTypesAfterSentinel)
					msig.ParamsAfterSentinel.Add(ctx.ParseTypeSig(pt, allowVoid: false));
			}
		}
		else
		{
			foreach (var p in all)
				msig.Params.Add(p);
		}
		return msig;
	}

	/// <summary>Creates or updates a StandAloneSig method signature row and validates/swaps the module clone.</summary>
	public static IlTokenImportResult EditStandAloneMethodSig(LoadedAssembly assembly, MethodSigEditOptions options)
	{
		if (assembly is null)
			return IlTokenImportResult.Fail("No assembly is loaded.");
		if (options is null)
			return IlTokenImportResult.Fail("Method signature options are required.");
		try
		{
			var currentBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
			using var clone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(assembly.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			var ctx = new TypeNameParserContext(clone);
			var msig = BuildMethodSig(ctx, options.ReturnType, options.ParameterTypes, options.ParameterTypesAfterSentinel,
				options.CallingConvention, options.HasThis, options.ExplicitThis, options.GenericFlag,
				options.GenericParameterCount, options.SentinelParameterIndex);
			StandAloneSig sas;
			if (options.ExistingToken is { } existingToken && existingToken != 0 &&
				LoadedAssembly.ResolveToken(clone, (int)existingToken) is StandAloneSig existing)
			{
				existing.Signature = msig;
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, existing, options.CustomAttributes);
				sas = existing;
			}
			else
			{
				sas = clone.UpdateRowId(new StandAloneSigUser(msig));
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, sas, options.CustomAttributes);
				EnsureImportedTokenPersists(clone, sas);
			}
			var token = sas.MDToken.Raw;
			var bytes = SerializeCloneModule(clone);
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check.ResolveToken((int)token) is not StandAloneSig)
					return IlTokenImportResult.Fail("Edited standalone signature did not survive serialization.");
			}
			assembly.ReplaceEditedModule(bytes);
			return new IlTokenImportResult(true, null, token, IlFormatter.FormatMethodSig(msig));
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlTokenImportResult.Fail($"Editing method signature failed: {ex.Message}");
		}
	}

	/// <summary>Creates or updates a TypeSpec row from signature text and validates/swaps the module clone.</summary>
	public static IlTokenImportResult EditTypeSpec(LoadedAssembly assembly, TypeSpecEditOptions options)
	{
		if (assembly is null)
			return IlTokenImportResult.Fail("No assembly is loaded.");
		if (options is null)
			return IlTokenImportResult.Fail("TypeSpec options are required.");
		try
		{
			var currentBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
			using var clone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(assembly.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			var ctx = new TypeNameParserContext(clone);
			var sig = ctx.ParseTypeSig(options.Signature, allowVoid: false);
			IMDTokenProvider created;
			var existing = options.ExistingToken is { } existingToken && existingToken != 0
				? LoadedAssembly.ResolveToken(clone, (int)existingToken)
				: null;
			if (existing is TypeSpec ts)
			{
				ts.TypeSig = sig;
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, ts, options.CustomAttributes);
				created = ts;
			}
			else if (existing is ITypeDefOrRef existingType && sig.RemovePinnedAndModifiers() is TypeDefOrRefSig tdrSig && !ReferenceEquals(existingType, tdrSig.TypeDefOrRef))
			{
				var imported = clone.UpdateRowId(new TypeSpecUser(sig));
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, imported, options.CustomAttributes);
				created = imported;
			}
			else if (sig.RemovePinnedAndModifiers() is TypeDefOrRefSig plain && (plain.TypeDefOrRef is TypeDef or TypeRef))
			{
				if (plain.TypeDefOrRef is TypeDef typeDef && typeDef.Module == clone)
					created = typeDef;
				else if (plain.TypeDefOrRef is TypeRef typeRef &&
					clone.GetTypeRefs().FirstOrDefault(r => r.FullName == typeRef.FullName &&
						string.Equals(r.ResolutionScope?.FullName, typeRef.ResolutionScope?.FullName, StringComparison.Ordinal)) is { } existingRef)
					created = existingRef;
				else
				{
					created = clone.UpdateRowId(plain.TypeDefOrRef);
					EnsureImportedTokenPersists(clone, created);
				}
			}
			else
			{
				var imported = clone.UpdateRowId(new TypeSpecUser(sig));
				if (options.CustomAttributes is not null)
					ReplaceCustomAttributes(clone, imported, options.CustomAttributes);
				EnsureImportedTokenPersists(clone, imported);
				created = imported;
			}
			var token = created.MDToken.Raw;
			var bytes = SerializeCloneModule(clone);
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check.ResolveToken((int)token) is null)
					return IlTokenImportResult.Fail("Edited TypeSpec did not survive serialization.");
			}
			assembly.ReplaceEditedModule(bytes);
			return new IlTokenImportResult(true, null, token, sig.FullName ?? options.Signature);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlTokenImportResult.Fail($"Editing TypeSpec failed: {ex.Message}");
		}
	}

	private static void ReplaceCustomAttributes(ModuleDef module, IHasCustomAttribute target, List<CustomAttributeOptions> options)
	{
		var ctx = new TypeNameParserContext(module);
		var old = target.CustomAttributes.ToList();
		MetadataEditor.ApplyCustomAttributes(module, ctx, target.CustomAttributes, old, options, null, null);
	}

	/// <summary>Returns the MemberRef row referenced by a metadata token, or null.</summary>
	public static MemberRef? GetMemberRef(LoadedAssembly assembly, uint token) =>
		assembly is null ? null : LoadedAssembly.ResolveToken(assembly.Module, (int)token) as MemberRef;

	/// <summary>Returns the MethodSpec row referenced by a metadata token, or null.</summary>
	public static MethodSpec? GetMethodSpec(LoadedAssembly assembly, uint token) =>
		assembly is null ? null : LoadedAssembly.ResolveToken(assembly.Module, (int)token) as MethodSpec;
}
