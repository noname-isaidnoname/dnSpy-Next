using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

public sealed partial class IlMethodEditor
{
	/// <summary>
	/// Enumerates token candidates from the target assembly and every other loaded workspace
	/// assembly. Cross-module candidates carry <see cref="IlTokenCandidate.SourceAssembly"/>.
	/// </summary>
	public static IReadOnlyList<IlTokenCandidate> EnumerateWorkspaceTokenCandidates(
		AssemblyWorkspace workspace, LoadedAssembly targetAssembly, IlOperandKind kind)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(targetAssembly);
		return EnumerateWorkspaceTokenCandidates(workspace.Assemblies, targetAssembly, kind);
	}

	public static IReadOnlyList<IlTokenCandidate> EnumerateWorkspaceTokenCandidates(
		IReadOnlyList<LoadedAssembly> assemblies, LoadedAssembly targetAssembly, IlOperandKind kind)
	{
		ArgumentNullException.ThrowIfNull(assemblies);
		ArgumentNullException.ThrowIfNull(targetAssembly);
		var result = new List<IlTokenCandidate>();
		foreach (var assembly in assemblies)
		{
			IReadOnlyList<IlTokenCandidate> local;
			try { local = EnumerateTokenCandidates(assembly, kind); }
			catch { continue; }
			if (ReferenceEquals(assembly, targetAssembly))
			{
				result.AddRange(local);
				continue;
			}
			var prefix = assembly.Name;
			foreach (var c in local)
				result.Add(new IlTokenCandidate(c.Token, $"[{prefix}] {c.Display}", c.Kind) { SourceAssembly = assembly });
		}
		return result;
	}

	/// <summary>
	/// Imports a token operand from <paramref name="sourceAssembly"/> into
	/// <paramref name="targetAssembly"/>, creating TypeRef/TypeSpec/MemberRef/MethodSpec/
	/// StandAloneSig rows with valid row IDs, validates the serialized clone and swaps the live
	/// module. On failure the live assembly is never modified.
	/// </summary>
	public static IlTokenImportResult ImportOperandToken(
		LoadedAssembly targetAssembly, IlOperandKind kind, LoadedAssembly sourceAssembly, uint sourceToken)
	{
		if (targetAssembly is null)
			return IlTokenImportResult.Fail("No target assembly is loaded.");
		if (sourceAssembly is null)
			return IlTokenImportResult.Fail("No source assembly is loaded.");
		if (sourceToken == 0)
			return IlTokenImportResult.Fail("Source token is zero.");
		try
		{
			if (ReferenceEquals(targetAssembly, sourceAssembly))
			{
				var localResolved = LoadedAssembly.ResolveToken(targetAssembly.Module, (int)sourceToken);
				if (localResolved is null)
					return IlTokenImportResult.Fail($"Token 0x{sourceToken:X8} could not be resolved in the target module.");
				if (!MatchesOperandKind(kind, localResolved))
					return IlTokenImportResult.Fail($"Token 0x{sourceToken:X8} is not valid for {kind} operand.");
				return new IlTokenImportResult(true, null, sourceToken, localResolved.ToString() ?? "");
			}

			var sourceModule = sourceAssembly.Module;
			object? sourceObj;
			try { sourceObj = sourceModule.ResolveToken((int)sourceToken); }
			catch { sourceObj = null; }
			if (sourceObj is null)
				return IlTokenImportResult.Fail($"Source token 0x{sourceToken:X8} could not be resolved.");
			if (!MatchesOperandKind(kind, sourceObj))
				return IlTokenImportResult.Fail($"Source token 0x{sourceToken:X8} is not valid for {kind} operand.");

			var currentBytes = targetAssembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(targetAssembly);
			using var clone = ModuleDefMD.Load(currentBytes, new ModuleCreationOptions
			{
				Context = new ModuleContext(targetAssembly.Module.Context.AssemblyResolver),
				TryToLoadPdbFromDisk = false,
			});
			var importer = new Importer(clone, ImporterOptions.TryToUseExistingAssemblyRefs);
			uint newToken = 0;
			IMDTokenProvider? imported = null;
			switch (kind)
			{
			case IlOperandKind.Type:
			case IlOperandKind.Token:
			{
				if (sourceObj is ITypeDefOrRef type)
				{
					var t = clone.UpdateRowId(importer.Import(type));
					imported = t;
				}
				else if (kind == IlOperandKind.Token && sourceObj is IField field)
				{
					imported = ImportFieldReference(clone, importer, field);
				}
				else if (kind == IlOperandKind.Token && sourceObj is IMethod method)
				{
					imported = ImportMethodReference(clone, importer, method);
				}
				else if (kind == IlOperandKind.Token && sourceObj is MethodSpec ms)
				{
					imported = clone.UpdateRowId(importer.Import(ms));
				}
				else if (kind == IlOperandKind.Token && sourceObj is ITypeDefOrRef t2)
				{
					imported = clone.UpdateRowId(importer.Import(t2));
				}
				break;
			}
			case IlOperandKind.Field:
			{
				if (sourceObj is IField field)
					imported = ImportFieldReference(clone, importer, field);
				break;
			}
			case IlOperandKind.Method:
			{
				if (sourceObj is IMethod method)
				{
					imported = ImportMethodReference(clone, importer, method);
				}
				else if (sourceObj is MethodSpec ms)
				{
					if (kind == IlOperandKind.Method)
					{
						// A method operand can be a MethodSpec (generic instantiation).
						imported = clone.UpdateRowId(importer.Import(ms));
					}
				}
				break;
			}
			case IlOperandKind.MethodSig:
			{
				if (sourceObj is StandAloneSig sas)
				{
					if (sas.MethodSig is { } msig)
						imported = clone.UpdateRowId(new StandAloneSigUser(importer.Import(msig)));
					else if (sas.Signature is LocalSig lsig)
						imported = clone.UpdateRowId(new StandAloneSigUser(importer.Import(lsig)));
				}
				break;
			}
			default:
				return IlTokenImportResult.Fail($"Operand kind {kind} does not use a metadata token.");
			}
			if (imported is null || imported.MDToken.Raw == 0)
				return IlTokenImportResult.Fail($"Could not import token 0x{sourceToken:X8} from '{sourceAssembly.Name}'.");
			newToken = imported.MDToken.Raw;
			EnsureImportedTokenPersists(clone, imported);
			var bytes = SerializeCloneModule(clone);
			// Byte-count check: the serialized module always validates by loading it again.
			using (var check = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				if (check.ResolveToken((int)newToken) is null)
					return IlTokenImportResult.Fail($"Imported token 0x{newToken:X8} did not survive serialization.");
			}
			targetAssembly.ReplaceEditedModule(bytes);
			string display;
			try { display = clone.ResolveToken((int)newToken)?.ToString() ?? sourceObj.ToString() ?? ""; }
			catch { display = sourceObj.ToString() ?? ""; }
			return new IlTokenImportResult(true, null, newToken, display);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlTokenImportResult.Fail($"Importing token 0x{sourceToken:X8} failed: {ex.Message}");
		}
	}

	private static bool MatchesOperandKind(IlOperandKind kind, object resolved)
	{
		return kind switch
		{
			IlOperandKind.Field => resolved is IField field && field.FieldSig is not null,
			IlOperandKind.Method => resolved is IMethod method && method.MethodSig is not null,
			IlOperandKind.Token => resolved is ITokenOperand || resolved is IMethod || resolved is IField || resolved is ITypeDefOrRef,
			IlOperandKind.Type => resolved is ITypeDefOrRef,
			IlOperandKind.MethodSig => resolved is StandAloneSig sas && (sas.MethodSig ?? sas.Signature as MethodSig) is not null,
			_ => false,
		};
	}

	private static IMDTokenProvider? ImportFieldReference(ModuleDef target, Importer importer, IField field)
	{
		if (field is FieldDef fd)
		{
			if (fd.Module == target)
				return fd;
			var parent = importer.Import(fd.DeclaringType);
			if (parent is null)
				return null;
			var parentRef = ToMemberRefParent(target, parent);
			if (parentRef is null)
				return null;
			var sig = importer.Import(fd.FieldSig);
			if (sig is null)
				return null;
			return target.UpdateRowId(new MemberRefUser(target, fd.Name, sig, parentRef));
		}
		if (field is MemberRef mr)
		{
			var imported = importer.Import(mr);
			return imported is null ? null : target.UpdateRowId(imported);
		}
		return null;
	}

	private static IMDTokenProvider? ImportMethodReference(ModuleDef target, Importer importer, IMethod method)
	{
		if (method is MethodDef md)
		{
			if (md.Module == target)
				return md;
			var parent = importer.Import(md.DeclaringType);
			if (parent is null)
				return null;
			var parentRef = ToMemberRefParent(target, parent);
			if (parentRef is null)
				return null;
			var sig = importer.Import(md.MethodSig);
			if (sig is null)
				return null;
			return target.UpdateRowId(new MemberRefUser(target, md.Name, sig, parentRef));
		}
		if (method is MemberRef mr)
		{
			var imported = importer.Import(mr);
			return imported is null ? null : target.UpdateRowId(imported);
		}
		if (method is MethodSpec ms)
		{
			var imported = importer.Import(ms);
			return imported is null ? null : target.UpdateRowId(imported);
		}
		return null;
	}

	private static IMemberRefParent? ToMemberRefParent(ModuleDef target, ITypeDefOrRef type)
	{
		if (type is IMemberRefParent parent)
			return parent;
		if (type is TypeSpec ts)
			return ts;
		if (type is TypeDef td)
			return td;
		if (type is TypeRef tr)
			return tr;
		return null;
	}

	/// <summary>
	/// dnlib's writer only emits newly created TypeRef/MemberRef/MethodSpec/StandAloneSig rows
	/// when they are referenced from serialized metadata/IL. Park the imported token in a hidden
	/// global helper method body (ldtoken/calli) so the row survives the clone/validate/swap and
	/// is ready for the caller's IL instruction edit.
	/// </summary>
	internal static void EnsureImportedTokenPersists(ModuleDef target, IMDTokenProvider imported)
	{
		if (imported is TypeDef or FieldDef or MethodDef)
			return;
		var global = target.GlobalType;
		if (global is null)
			return;
		const string parkingName = "<Module>__dnspy_imported_tokens";
		var method = global.Methods.FirstOrDefault(m => string.Equals(m.Name?.String, parkingName, StringComparison.Ordinal));
		if (method is null)
		{
			var sig = MethodSig.CreateStatic(target.CorLibTypes.Void);
			method = new MethodDefUser(parkingName, sig, MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.CompilerControlled);
			var body = new CilBody { InitLocals = false, MaxStack = 2 };
			body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			body.UpdateInstructionOffsets();
			method.Body = body;
			global.Methods.Add(method);
			target.UpdateRowId(method);
		}
		var cil = method.Body as CilBody;
		if (cil is null)
		{
			cil = new CilBody { InitLocals = false, MaxStack = 2 };
			cil.Instructions.Add(Instruction.Create(OpCodes.Ret));
			method.Body = cil;
		}
		Instruction? parkingInstr = null;
		switch (imported)
		{
		case ITypeDefOrRef typeRef:
			parkingInstr = Instruction.Create(OpCodes.Ldtoken, typeRef);
			break;
		case IField fieldRef:
			parkingInstr = Instruction.Create(OpCodes.Ldtoken, fieldRef);
			break;
		case IMethod methodRef:
			parkingInstr = Instruction.Create(OpCodes.Ldtoken, methodRef);
			break;
		case StandAloneSig sas:
			parkingInstr = new Instruction(OpCodes.Calli, sas);
			break;
		}
		if (parkingInstr is null)
			return;
		var insertIndex = cil.Instructions.Count > 0 && cil.Instructions[^1].OpCode.Code == Code.Ret
			? cil.Instructions.Count - 1
			: cil.Instructions.Count;
		cil.Instructions.Insert(insertIndex, parkingInstr);
		if (parkingInstr.OpCode.Code == Code.Ldtoken)
			cil.Instructions.Insert(insertIndex + 1, Instruction.Create(OpCodes.Pop));
		cil.UpdateInstructionOffsets();
	}

	private static byte[] SerializeCloneModule(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll | MetadataFlags.KeepOldMaxStack;
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new InvalidOperationException("Edited module serialized to zero bytes.");
		return stream.ToArray();
	}
}
