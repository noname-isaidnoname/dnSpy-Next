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
				var msig = MethodSig.CreateInstance(ctx.ParseTypeSig(options.ReturnType, allowVoid: true));
				foreach (var pt in options.ParameterTypes)
					msig.Params.Add(ctx.ParseTypeSig(pt, allowVoid: false));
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

	private static void ReplaceCustomAttributes(ModuleDef module, IHasCustomAttribute target, List<CustomAttributeOptions> options)
	{
		var ctx = new TypeNameParserContext(module);
		var method = typeof(MetadataEditor).GetMethod("ApplyCustomAttributes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
		// MetadataEditor exposes validation/create helpers; use its public validation and import via helper.
		target.CustomAttributes.Clear();
		if (method is null)
			return;
		var old = new List<CustomAttribute>();
		method.Invoke(null, new object?[] { module, ctx, target.CustomAttributes, old, options, null, null });
	}

	/// <summary>Returns the MemberRef row referenced by a metadata token, or null.</summary>
	public static MemberRef? GetMemberRef(LoadedAssembly assembly, uint token) =>
		assembly is null ? null : LoadedAssembly.ResolveToken(assembly.Module, (int)token) as MemberRef;

	/// <summary>Returns the MethodSpec row referenced by a metadata token, or null.</summary>
	public static MethodSpec? GetMethodSpec(LoadedAssembly assembly, uint token) =>
		assembly is null ? null : LoadedAssembly.ResolveToken(assembly.Module, (int)token) as MethodSpec;
}
