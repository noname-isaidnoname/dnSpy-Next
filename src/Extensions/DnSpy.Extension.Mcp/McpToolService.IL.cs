using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private sealed class MethodSnapshot
	{
		public MethodSnapshot(byte[] moduleBytes, uint token)
		{
			ModuleBytes = moduleBytes;
			Token = token;
		}

		public byte[] ModuleBytes { get; }
		public uint Token { get; }
	}

	private readonly Dictionary<(string AssemblyId, uint Token), MethodSnapshot> _ilSnapshots = new();

	// ---------------------------------------------------------------------
	// get_method_il
	// ---------------------------------------------------------------------

	private string GetMethodIL(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var method = ResolveMethodForArgs(args, assembly, type);
		if (!method.HasBody || method.Body is null)
			throw new McpToolException($"Method {DescribeSignature(method)} has no IL body (abstract / extern / P/Invoke).");
		var body = method.Body;
		body.UpdateInstructionOffsets();
		return SerializePretty(SerializeBody(assembly, method, body));
	}

	// ---------------------------------------------------------------------
	// patch_method_il
	// ---------------------------------------------------------------------

	private string PatchMethodIL(JsonObject args)
	{
		var editsNode = GetOptionalNode(args, "edits");
		if (editsNode is null)
			throw new McpToolException("Missing required argument 'edits'.");
		var edits = ParseEditsList(editsNode);
		var optimizeMacros = GetOptionalBool(args, "optimize_macros", false);

		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var method = ResolveMethodForArgs(args, assembly, type);
		if (!method.HasBody || method.Body is null)
			throw new McpToolException($"Method {DescribeSignature(method)} has no IL body.");
		var body = method.Body;
		var module = method.Module ?? assembly.Module;
		var token = method.MDToken.Raw;

		var originalList = body.Instructions.ToList();
		var importer = new Importer(module, ImporterOptions.TryToUseDefs);
		var resolved = edits.Select(e => ResolveEdit(e, originalList, body, method, importer, assembly)).ToList();

		EnsureSnapshot(assembly, method);

		foreach (var edit in resolved)
		{
			switch (edit.Op)
			{
				case "replace":
					edit.Target!.OpCode = edit.NewOpCode!;
					edit.Target.Operand = edit.NewOperand;
					break;
				case "insert":
					var newInstruction = new Instruction(edit.NewOpCode!) { Operand = edit.NewOperand };
					if (edit.Target is null)
					{
						body.Instructions.Add(newInstruction);
					}
					else
					{
						var index = body.Instructions.IndexOf(edit.Target);
						if (index < 0)
							throw new McpToolException("insert target no longer in body (was it deleted earlier in this batch?)");
						body.Instructions.Insert(index, newInstruction);
					}
					break;
				case "delete":
					if (edit.Target is null || !body.Instructions.Remove(edit.Target))
						throw new McpToolException($"delete index {edit.Index} out of range or already removed");
					break;
				case "set_init_locals":
					body.InitLocals = edit.BoolValue ?? body.InitLocals;
					break;
				default:
					throw new McpToolException($"Unknown edit op: {edit.Op}");
			}
		}

		if (optimizeMacros)
			body.OptimizeMacros();
		body.UpdateInstructionOffsets();

		CommitModuleEdits(assembly);
		var updatedMethod = FindMethodByToken(assembly.Module, token) ?? method;
		var projection = SerializeBody(assembly, updatedMethod, updatedMethod.Body!);
		projection["edits_applied"] = resolved.Count;
		return SerializePretty(projection);
	}

	// ---------------------------------------------------------------------
	// force_return / nop_method
	// ---------------------------------------------------------------------

	private string ForceReturn(JsonObject args) => RewriteBodyToReturn(args, nop: false);

	private string NopMethod(JsonObject args) => RewriteBodyToReturn(args, nop: true);

	private string RewriteBodyToReturn(JsonObject args, bool nop)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var method = ResolveMethodForArgs(args, assembly, type);
		if (!method.HasBody || method.Body is null)
			throw new McpToolException($"Method {DescribeSignature(method)} has no IL body (abstract/extern?); cannot rewrite.");
		var valueNode = nop ? null : GetOptionalNode(args, "value");
		var (instructions, local, describe) = BuildReturnSequence(method, valueNode, nop);
		var body = method.Body;
		var token = method.MDToken.Raw;
		EnsureSnapshot(assembly, method);

		body.ExceptionHandlers.Clear();
		body.Variables.Clear();
		if (local is not null)
		{
			body.Variables.Add(local);
			body.InitLocals = true;
		}
		body.Instructions.Clear();
		foreach (var instruction in instructions)
			body.Instructions.Add(instruction);
		body.KeepOldMaxStack = false;
		body.UpdateInstructionOffsets();

		CommitModuleEdits(assembly);
		var updatedMethod = FindMethodByToken(assembly.Module, token) ?? method;
		var projection = SerializeBody(assembly, updatedMethod, updatedMethod.Body!);
		projection[nop ? "nopped" : "forced_return"] = true;
		projection["return_behavior"] = describe;
		return SerializePretty(projection);
	}

	private enum RetKind { Default, Null, Bool, Int, Float }

	private readonly struct RetValue
	{
		public readonly RetKind Kind;
		public readonly bool Bool;
		public readonly long Long;
		public readonly double Double;

		private RetValue(RetKind kind, bool b, long l, double d)
		{
			Kind = kind;
			Bool = b;
			Long = l;
			Double = d;
		}

		public static RetValue Def => new(RetKind.Default, false, 0, 0);
		public static RetValue Nul => new(RetKind.Null, false, 0, 0);
		public static RetValue B(bool b) => new(RetKind.Bool, b, b ? 1 : 0, 0);
		public static RetValue I(long l) => new(RetKind.Int, l != 0, l, l);
		public static RetValue F(double d) => new(RetKind.Float, d != 0, 0, d);
		public long RequireInt() => Kind == RetKind.Int ? Long : throw new McpToolException("expected an integer 'value' for this return type.");
		public double RequireFloat() => Kind == RetKind.Float ? Double : Kind == RetKind.Int ? Long : throw new McpToolException("expected a numeric 'value' for this return type.");
	}

	private static RetValue ParseReturnValue(JsonNode? raw)
	{
		if (raw is null)
			return RetValue.Def;
		if (raw is not JsonValue value)
			throw new McpToolException("'value' must be a bool, number, null, or default.");
		if (value.TryGetValue<bool>(out var b))
			return RetValue.B(b);
		if (value.TryGetValue<long>(out var l))
			return RetValue.I(l);
		if (value.TryGetValue<int>(out var i))
			return RetValue.I(i);
		if (value.TryGetValue<double>(out var d))
			return RetValue.F(d);
		if (value.TryGetValue<decimal>(out var dec))
			return decimal.Truncate(dec) == dec ? RetValue.I((long)dec) : RetValue.F((double)dec);
		if (value.TryGetValue<string>(out var s))
			return ParseReturnString(s);
		throw new McpToolException("'value' must be a bool, number, null, or default.");
	}

	private static RetValue ParseReturnString(string? s)
	{
		s = (s ?? "").Trim();
		if (s.Length == 0 || s.Equals("default", StringComparison.OrdinalIgnoreCase))
			return RetValue.Def;
		if (s.Equals("null", StringComparison.OrdinalIgnoreCase))
			return RetValue.Nul;
		if (s.Equals("true", StringComparison.OrdinalIgnoreCase))
			return RetValue.B(true);
		if (s.Equals("false", StringComparison.OrdinalIgnoreCase))
			return RetValue.B(false);
		if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
			return RetValue.I(l);
		if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
			return RetValue.F(d);
		throw new McpToolException($"could not parse 'value' = '{s}' (use true/false, a number, null, or default).");
	}

	private static (List<Instruction> Instructions, Local? Local, string Describe) BuildReturnSequence(
		MethodDef method, JsonNode? valueRaw, bool nop)
	{
		var retSig = method.ReturnType;
		var elementType = retSig?.ElementType ?? ElementType.Void;
		var instructions = new List<Instruction>();

		if (elementType == ElementType.Void)
		{
			if (!nop && ParseReturnValue(valueRaw).Kind != RetKind.Default)
				throw new McpToolException("method returns void; omit 'value' (or use nop_method) — there is nothing to return.");
			instructions.Add(Instruction.Create(OpCodes.Ret));
			return (instructions, null, "void → returns immediately (no-op)");
		}

		var rv = ParseReturnValue(valueRaw);
		switch (elementType)
		{
			case ElementType.Boolean:
			{
				var b = rv.Kind == RetKind.Default ? 0 : rv.Bool ? 1 : 0;
				instructions.Add(Instruction.CreateLdcI4(b));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, $"bool → {(b != 0 ? "true" : "false")}");
			}
			case ElementType.Char:
			case ElementType.I1:
			case ElementType.U1:
			case ElementType.I2:
			case ElementType.U2:
			case ElementType.I4:
			case ElementType.U4:
			{
				var n = rv.Kind == RetKind.Default ? 0L : rv.RequireInt();
				instructions.Add(LdcI4InRange(n, retSig!));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, $"int → {n}");
			}
			case ElementType.I8:
			case ElementType.U8:
			{
				var n = rv.Kind == RetKind.Default ? 0L : rv.RequireInt();
				instructions.Add(Instruction.Create(OpCodes.Ldc_I8, n));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, $"long → {n}");
			}
			case ElementType.R4:
			{
				var n = rv.Kind == RetKind.Default ? 0f : (float)rv.RequireFloat();
				instructions.Add(Instruction.Create(OpCodes.Ldc_R4, n));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, $"float → {n}");
			}
			case ElementType.R8:
			{
				var n = rv.Kind == RetKind.Default ? 0d : rv.RequireFloat();
				instructions.Add(Instruction.Create(OpCodes.Ldc_R8, n));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, $"double → {n}");
			}
			case ElementType.String:
			case ElementType.Object:
			case ElementType.Class:
			case ElementType.Array:
			case ElementType.SZArray:
			case ElementType.Ptr:
			case ElementType.FnPtr:
			{
				if (rv.Kind != RetKind.Default && rv.Kind != RetKind.Null)
					throw new McpToolException($"return type {retSig} is a reference type; only null/default is supported.");
				instructions.Add(Instruction.Create(OpCodes.Ldnull));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, null, "reference type → null");
			}
			default:
			{
				var tdr = retSig!.ToTypeDefOrRef();
				var td = tdr is TypeDef typeDef ? typeDef : TryResolve(() => tdr?.ResolveTypeDef());
				if (td is not null && td.IsEnum)
				{
					var n = rv.Kind == RetKind.Default ? 0L : rv.RequireInt();
					var underlying = td.GetEnumUnderlyingType()?.ElementType ?? ElementType.I4;
					if (underlying is ElementType.I8 or ElementType.U8)
						instructions.Add(Instruction.Create(OpCodes.Ldc_I8, n));
					else
						instructions.Add(LdcI4InRange(n, retSig!));
					instructions.Add(Instruction.Create(OpCodes.Ret));
					return (instructions, null, $"enum → {n}");
				}
				if (rv.Kind != RetKind.Default)
					throw new McpToolException($"return type {retSig} is a value type; only 'default' is supported (cannot synthesize a concrete struct).");
				var local = new Local(retSig);
				instructions.Add(Instruction.Create(OpCodes.Ldloca, local));
				instructions.Add(Instruction.Create(OpCodes.Initobj, tdr));
				instructions.Add(Instruction.Create(OpCodes.Ldloc, local));
				instructions.Add(Instruction.Create(OpCodes.Ret));
				return (instructions, local, $"value type → default({retSig})");
			}
		}
	}

	private static Instruction LdcI4InRange(long raw, TypeSig retSig)
	{
		if (raw < int.MinValue || raw > uint.MaxValue)
			throw new McpToolException($"value {raw} does not fit in a 32-bit return type ({retSig}).");
		return Instruction.CreateLdcI4(unchecked((int)raw));
	}

	// ---------------------------------------------------------------------
	// revert_method_il
	// ---------------------------------------------------------------------

	private string RevertMethodIL(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var method = ResolveMethodForArgs(args, assembly, type);
		var key = (assembly.Id, method.MDToken.Raw);
		if (!_ilSnapshots.TryGetValue(key, out var snapshot))
			throw new McpToolException($"No pending patch to revert for {DescribeSignature(method)}.");
		if (!method.HasBody || method.Body is null)
			throw new McpToolException($"Method {DescribeSignature(method)} has no IL body anymore.");

		RestoreBodyFromSnapshot(assembly, method, snapshot);
		_ilSnapshots.Remove(key);
		var token = method.MDToken.Raw;
		CommitModuleEdits(assembly);
		var updatedMethod = FindMethodByToken(assembly.Module, token) ?? method;
		var projection = SerializeBody(assembly, updatedMethod, updatedMethod.Body!);
		projection["reverted"] = true;
		return SerializePretty(projection);
	}

	private void RestoreBodyFromSnapshot(LoadedAssembly assembly, MethodDef target, MethodSnapshot snapshot)
	{
		ModuleCreationOptions options;
		try
		{
			options = new ModuleCreationOptions
			{
				Context = assembly.Module.Context,
				TryToLoadPdbFromDisk = false,
			};
		}
		catch
		{
			options = new ModuleCreationOptions { TryToLoadPdbFromDisk = false };
		}

		using var snapshotModule = ModuleDefMD.Load(snapshot.ModuleBytes, options);
		var snapshotMethod = FindMethodByToken(snapshotModule, snapshot.Token)
			?? throw new McpToolException($"Snapshot for 0x{snapshot.Token:X8} no longer contains that method.");
		if (!snapshotMethod.HasBody || snapshotMethod.Body is null)
			throw new McpToolException("Snapshot method has no body.");
		var source = snapshotMethod.Body;
		var targetBody = target.Body!;

		var importer = new Importer(target.Module, ImporterOptions.TryToUseDefs);
		var newInstructions = source.Instructions.Select(i => new Instruction(i.OpCode)).ToList();
		var oldToNew = new Dictionary<Instruction, Instruction>();
		for (var i = 0; i < source.Instructions.Count; i++)
			oldToNew[source.Instructions[i]] = newInstructions[i];

		var newLocals = source.Variables
			.Select(v => new Local(importer.Import(v.Type)) { Name = v.Name })
			.ToList();

		for (var i = 0; i < source.Instructions.Count; i++)
		{
			var oldOperand = source.Instructions[i].Operand;
			newInstructions[i].Operand = CloneOperand(
				oldOperand, snapshotModule, target.Module, target, importer, oldToNew, newLocals);
		}

		var newHandlers = new List<ExceptionHandler>();
		foreach (var eh in source.ExceptionHandlers)
		{
			Instruction? MapInstruction(Instruction? instruction) =>
				instruction is not null && oldToNew.TryGetValue(instruction, out var mapped) ? mapped : null;

			var cloned = new ExceptionHandler(eh.HandlerType)
			{
				TryStart = MapInstruction(eh.TryStart),
				TryEnd = MapInstruction(eh.TryEnd),
				HandlerStart = MapInstruction(eh.HandlerStart),
				HandlerEnd = MapInstruction(eh.HandlerEnd),
				FilterStart = MapInstruction(eh.FilterStart),
			};
			if (eh.CatchType is not null)
			{
				cloned.CatchType = eh.CatchType is TypeDef td && ReferenceEquals(td.Module, snapshotModule)
					? FindTypeByToken(target.Module, td.MDToken.Raw) ?? importer.Import(eh.CatchType)
					: importer.Import(eh.CatchType);
			}
			newHandlers.Add(cloned);
		}

		targetBody.Instructions.Clear();
		foreach (var instruction in newInstructions)
			targetBody.Instructions.Add(instruction);
		targetBody.Variables.Clear();
		foreach (var local in newLocals)
			targetBody.Variables.Add(local);
		targetBody.ExceptionHandlers.Clear();
		foreach (var handler in newHandlers)
			targetBody.ExceptionHandlers.Add(handler);
		targetBody.MaxStack = source.MaxStack;
		targetBody.InitLocals = source.InitLocals;
		targetBody.KeepOldMaxStack = source.KeepOldMaxStack;
		targetBody.LocalVarSigTok = source.LocalVarSigTok;
		targetBody.UpdateInstructionOffsets();
	}

	private object? CloneOperand(
		object? operand,
		ModuleDef sourceModule,
		ModuleDef targetModule,
		MethodDef targetMethod,
		Importer importer,
		Dictionary<Instruction, Instruction> oldToNew,
		List<Local> newLocals)
	{
		switch (operand)
		{
			case null:
				return null;
			case Instruction target:
				return oldToNew.TryGetValue(target, out var mapped) ? mapped : null;
			case Instruction[] array:
				return array.Select(i => oldToNew.TryGetValue(i, out var mapped) ? mapped : null!).ToArray();
			case IList<Instruction> list:
				return list.Select(i => oldToNew.TryGetValue(i, out var mapped) ? mapped : null!).ToArray();
			case Local local:
				return local.Index >= 0 && local.Index < newLocals.Count ? newLocals[local.Index] : local;
			case Parameter parameter:
				return parameter.Index >= 0 && parameter.Index < targetMethod.Parameters.Count
					? targetMethod.Parameters[parameter.Index]
					: parameter;
			case MethodSpec methodSpec:
			{
				if (methodSpec.Method is MethodDef md && ReferenceEquals(md.Module, sourceModule))
				{
					var targetMethodDef = FindMethodByToken(targetModule, md.MDToken.Raw);
					if (targetMethodDef is not null)
					{
						if (methodSpec.Instantiation is null)
							return targetMethodDef;
						var importedInst = importer.Import(methodSpec.Instantiation);
						if (importedInst is GenericInstMethodSig genericInst)
							return new MethodSpecUser(targetMethodDef, genericInst);
					}
				}
				return importer.Import(methodSpec);
			}
			case MethodDef methodDef:
				if (ReferenceEquals(methodDef.Module, sourceModule))
				{
					var target = FindMethodByToken(targetModule, methodDef.MDToken.Raw);
					if (target is not null)
						return target;
				}
				return importer.Import(methodDef);
			case MemberRef memberRef:
				return importer.Import(memberRef);
			case FieldDef fieldDef:
				if (ReferenceEquals(fieldDef.Module, sourceModule))
				{
					var target = FindFieldByToken(targetModule, fieldDef.MDToken.Raw);
					if (target is not null)
						return target;
				}
				return importer.Import(fieldDef);
			case TypeDef typeDef:
				if (ReferenceEquals(typeDef.Module, sourceModule))
				{
					var target = FindTypeByToken(targetModule, typeDef.MDToken.Raw);
					if (target is not null)
						return target;
				}
				return importer.Import(typeDef);
			case TypeRef typeRef:
				return importer.Import(typeRef);
			case TypeSpec typeSpec:
				return importer.Import(typeSpec);
			default:
				return operand;
		}
	}

	// ---------------------------------------------------------------------
	// save_assembly
	// ---------------------------------------------------------------------

	private string SaveAssembly(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var outputSpec = GetOptionalSpecString(args, "output_path", "save_as", "path");
		var originalPath = Path.GetFullPath(assembly.Path);
		string outputPath;
		try
		{
			outputPath = Path.GetFullPath(outputSpec ?? originalPath);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new McpToolException($"Invalid output path '{outputSpec}': {ex.Message}");
		}

		if (IsGacPath(originalPath))
			throw new McpToolException($"Refusing to save GAC assembly '{originalPath}' (GAC paths are read-only by policy).");
		if (IsGacPath(outputPath))
			throw new McpToolException($"Refusing to save to GAC path '{outputPath}' (GAC paths are read-only by policy).");
		if (IsReadOnlyPath(originalPath))
			throw new McpToolException($"Refusing to save read-only assembly '{originalPath}'.");
		if (File.Exists(outputPath) && IsReadOnlyPath(outputPath))
			throw new McpToolException($"Refusing to overwrite read-only file '{outputPath}'.");

		string? backupPath = null;
		var overwritingOriginal = string.Equals(outputPath, originalPath, StringComparison.OrdinalIgnoreCase);
		if (overwritingOriginal && File.Exists(outputPath))
		{
			var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
			backupPath = outputPath + "." + stamp + ".bak";
			var suffix = 1;
			while (File.Exists(backupPath))
				backupPath = outputPath + "." + stamp + "-" + suffix++ + ".bak";
			try
			{
				File.Copy(outputPath, backupPath, overwrite: false);
			}
			catch (Exception ex)
			{
				throw new McpToolException($"Could not create backup '{backupPath}': {ex.Message}");
			}
		}

		try
		{
			var saveOptions = ModuleSaveOptions.CreateDefault(assembly);
			if (assembly.Module is ModuleDefMD)
				saveOptions.UseNativeModuleWriter = true;
			_editor.SaveAs(assembly, outputPath, saveOptions);
		}
		catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			throw new McpToolException($"Failed to save assembly to '{outputPath}': {ex.Message}");
		}

		long bytes = 0;
		try
		{
			bytes = new FileInfo(outputPath).Length;
		}
		catch
		{
			// best effort
		}

		return SerializePretty(new Dictionary<string, object?>
		{
			["saved_to"] = outputPath,
			["bytes_written"] = bytes,
			["backup_path"] = backupPath,
			["note"] = overwritingOriginal
				? "Saved over the original assembly with a timestamped backup. Reload or reopen if another consumer cached the old image."
				: "Saved the current in-memory module to the requested output path.",
		});
	}

	// ---------------------------------------------------------------------
	// Snapshots and commit
	// ---------------------------------------------------------------------

	private void EnsureSnapshot(LoadedAssembly assembly, MethodDef method)
	{
		var key = (assembly.Id, method.MDToken.Raw);
		if (_ilSnapshots.ContainsKey(key))
			return;
		byte[] bytes;
		var inMemory = assembly.GetInMemoryModuleBytes();
		if (inMemory is not null)
			bytes = inMemory;
		else if (File.Exists(assembly.Path))
			bytes = File.ReadAllBytes(assembly.Path);
		else
			bytes = SerializeModuleBytes(assembly.Module);
		_ilSnapshots[key] = new MethodSnapshot(bytes, method.MDToken.Raw);
	}

	private static byte[] SerializeModuleBytes(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, options);
		return stream.ToArray();
	}

	private void CommitModuleEdits(LoadedAssembly assembly)
	{
		var bytes = SerializeModuleBytes(assembly.Module);
		assembly.ReplaceEditedModule(bytes);
		try { _appHost?.RefreshDecompiledViews(assembly, "MCP edit"); } catch { }
	}

	private static bool IsGacPath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return false;
		var normalized = path.Replace('\\', '/');
		return normalized.Contains("/gac/", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/mono/gac/", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/microsoft.net/assembly/", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/windows/assembly/", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsReadOnlyPath(string path)
	{
		try
		{
			if (!File.Exists(path))
				return false;
			var attributes = System.IO.File.GetAttributes(path);
			if ((attributes & System.IO.FileAttributes.ReadOnly) != 0)
				return true;
			if (!OperatingSystem.IsWindows())
			{
				var mode = File.GetUnixFileMode(path);
				const UnixFileMode writeBits = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
				if ((mode & writeBits) == 0)
					return true;
				if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
					return true;
			}
			return false;
		}
		catch
		{
			return false;
		}
	}

	private static MethodDef? FindMethodByToken(ModuleDef module, uint token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if (method.MDToken.Raw == token)
					return method;
			}
		}
		return null;
	}

	private static FieldDef? FindFieldByToken(ModuleDef module, uint token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var field in type.Fields)
			{
				if (field.MDToken.Raw == token)
					return field;
			}
		}
		return null;
	}

	private static TypeDef? FindTypeByToken(ModuleDef module, uint token)
	{
		foreach (var type in module.GetTypes())
		{
			if (type.MDToken.Raw == token)
				return type;
		}
		return null;
	}

	// ---------------------------------------------------------------------
	// Body projection
	// ---------------------------------------------------------------------

	private Dictionary<string, object?> SerializeBody(LoadedAssembly assembly, MethodDef method, CilBody body)
	{
		var instructions = body.Instructions;
		var indexMap = new Dictionary<Instruction, int>(instructions.Count);
		for (var i = 0; i < instructions.Count; i++)
			indexMap[instructions[i]] = i;

		var rendered = new List<object>(instructions.Count);
		for (var i = 0; i < instructions.Count; i++)
		{
			var ins = instructions[i];
			rendered.Add(new Dictionary<string, object?>
			{
				["index"] = i,
				["offset"] = (int)ins.Offset,
				["opcode"] = ins.OpCode.Name,
				["operand"] = RenderOperand(ins, indexMap),
			});
		}

		var locals = body.Variables.Select((v, i) => new Dictionary<string, object?>
		{
			["index"] = i,
			["type"] = v.Type?.FullName ?? "?",
			["name"] = string.IsNullOrEmpty(v.Name) ? null : v.Name,
		}).ToList();

		var handlers = body.ExceptionHandlers.Select(eh => new Dictionary<string, object?>
		{
			["handler_type"] = eh.HandlerType.ToString(),
			["try_start"] = IndexOrEnd(eh.TryStart, indexMap, instructions.Count),
			["try_end"] = IndexOrEnd(eh.TryEnd, indexMap, instructions.Count),
			["handler_start"] = IndexOrEnd(eh.HandlerStart, indexMap, instructions.Count),
			["handler_end"] = IndexOrEnd(eh.HandlerEnd, indexMap, instructions.Count),
			["filter_start"] = IndexOrEnd(eh.FilterStart, indexMap, instructions.Count),
			["catch_type"] = eh.CatchType?.FullName,
		}).ToList();

		return new Dictionary<string, object?>
		{
			["method"] = new Dictionary<string, object?>
			{
				["name"] = method.Name?.String ?? "",
				["token"] = method.MDToken.Raw,
				["signature"] = method.FullName,
			},
			["instructions"] = rendered,
			["max_stack"] = (int)body.MaxStack,
			["init_locals"] = body.InitLocals,
			["keep_old_max_stack"] = body.KeepOldMaxStack,
			["local_var_sig_tok"] = body.LocalVarSigTok,
			["locals"] = locals,
			["exception_handlers"] = handlers,
			["has_pending_patch"] = _ilSnapshots.ContainsKey((assembly.Id, method.MDToken.Raw)),
		};
	}

	private static int? IndexOrEnd(Instruction? target, Dictionary<Instruction, int> indexMap, int count)
	{
		if (target is null)
			return null;
		return indexMap.TryGetValue(target, out var index) ? index : count;
	}

	private static string RenderOperand(Instruction ins, Dictionary<Instruction, int> indexMap)
	{
		var op = ins.Operand;
		switch (ins.OpCode.OperandType)
		{
			case OperandType.InlineNone:
				return string.Empty;
			case OperandType.InlineI:
				return op is null ? "int:0" : "int:" + Convert.ToInt32(op, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
			case OperandType.ShortInlineI:
				if (op is null)
					return "int8:0";
				return op is byte b
					? "uint8:" + b.ToString(CultureInfo.InvariantCulture)
					: "int8:" + Convert.ToSByte(op, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
			case OperandType.InlineI8:
				return op is null ? "long:0" : "long:" + Convert.ToInt64(op, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
			case OperandType.ShortInlineR:
				return op is null ? "float:0" : "float:" + Convert.ToSingle(op, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
			case OperandType.InlineR:
				return op is null ? "double:0" : "double:" + Convert.ToDouble(op, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
			case OperandType.InlineString:
				return "str:" + JsonSerializer.Serialize(op as string ?? string.Empty);
			case OperandType.InlineMethod:
				return op is null ? "method:?" : "method:" + ((IMethod)op).FullName;
			case OperandType.InlineField:
				return op is null ? "field:?" : "field:" + ((IField)op).FullName;
			case OperandType.InlineType:
				return op is null ? "type:?" : "type:" + ((ITypeDefOrRef)op).FullName;
			case OperandType.InlineTok:
				return op switch
				{
					IMethod m => "token:method:" + m.FullName,
					IField f => "token:field:" + f.FullName,
					ITypeDefOrRef t => "token:type:" + t.FullName,
					null => "token:?",
					_ => "token:?:" + op,
				};
			case OperandType.InlineBrTarget:
			case OperandType.ShortInlineBrTarget:
				if (op is Instruction target && indexMap.TryGetValue(target, out var targetIndex))
					return "label:" + targetIndex.ToString(CultureInfo.InvariantCulture);
				return "label:-1";
			case OperandType.InlineSwitch:
				if (op is Instruction[] array)
				{
					var ids = array.Select(t => t is not null && indexMap.TryGetValue(t, out var x) ? x : -1);
					return "switch:[" + string.Join(",", ids) + "]";
				}
				if (op is IList<Instruction> list)
				{
					var ids = list.Select(t => t is not null && indexMap.TryGetValue(t, out var x) ? x : -1);
					return "switch:[" + string.Join(",", ids) + "]";
				}
				return "switch:[]";
			case OperandType.InlineVar:
			case OperandType.ShortInlineVar:
				if (op is Local local)
					return "local:" + local.Index.ToString(CultureInfo.InvariantCulture);
				if (op is Parameter parameter)
					return "arg:" + parameter.Index.ToString(CultureInfo.InvariantCulture);
				return op?.ToString() ?? "?";
			case OperandType.InlineSig:
				return "sig:" + (op?.ToString() ?? "?");
			case OperandType.InlinePhi:
				return "phi:" + (op?.ToString() ?? "?");
			default:
				return op?.ToString() ?? string.Empty;
		}
	}

	// ---------------------------------------------------------------------
	// Edit parsing / resolving
	// ---------------------------------------------------------------------

	private sealed class EditOp
	{
		public string Op { get; set; } = string.Empty;
		public int Index { get; set; }
		public string? OpCodeName { get; set; }
		public string? OperandRaw { get; set; }
		public bool? BoolValue { get; set; }
	}

	private sealed class ResolvedEdit
	{
		public string Op { get; set; } = string.Empty;
		public int Index { get; set; }
		public Instruction? Target { get; set; }
		public OpCode? NewOpCode { get; set; }
		public object? NewOperand { get; set; }
		public bool? BoolValue { get; set; }
	}

	private static List<EditOp> ParseEditsList(JsonNode raw)
	{
		if (raw is not JsonArray array)
			throw new McpToolException("edits must be a JSON array.");
		var list = new List<EditOp>();
		foreach (var item in array)
		{
			if (item is not JsonObject obj)
				throw new McpToolException("each edit must be an object.");
			var edit = new EditOp();
			var op = GetOptionalSpecString(obj, "op")
				?? throw new McpToolException("edit.op (string) is required.");
			edit.Op = op;
			if (obj.TryGetPropertyValue("index", out var indexNode) && indexNode is not null)
			{
				if (indexNode is JsonValue indexValue && indexValue.TryGetValue<int>(out var index))
					edit.Index = index;
				else if (indexNode is JsonValue indexLong && indexLong.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
					edit.Index = (int)l;
				else
					throw new McpToolException("edit.index must be an integer.");
			}
			edit.OpCodeName = GetOptionalSpecString(obj, "opcode");
			if (obj.TryGetPropertyValue("operand", out var operandNode) && operandNode is not null)
			{
				edit.OperandRaw = operandNode is JsonValue value && value.TryGetValue<string>(out var s)
					? s
					: operandNode.ToJsonString();
			}
			if (obj.TryGetPropertyValue("value", out var valueNode) && valueNode is not null)
			{
				if (valueNode is JsonValue value)
				{
					if (value.TryGetValue<bool>(out var b))
						edit.BoolValue = b;
					else if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed))
						edit.BoolValue = parsed;
				}
			}
			list.Add(edit);
		}
		return list;
	}

	private ResolvedEdit ResolveEdit(
		EditOp edit,
		IList<Instruction> originalList,
		CilBody body,
		MethodDef method,
		Importer importer,
		LoadedAssembly assembly)
	{
		var resolved = new ResolvedEdit { Op = edit.Op, Index = edit.Index, BoolValue = edit.BoolValue };
		switch (edit.Op)
		{
			case "replace":
			case "delete":
				if (edit.Index < 0 || edit.Index >= originalList.Count)
					throw new McpToolException($"{edit.Op} index {edit.Index} out of range [0,{originalList.Count})");
				resolved.Target = originalList[edit.Index];
				if (edit.Op == "replace")
				{
					if (string.IsNullOrEmpty(edit.OpCodeName))
						throw new McpToolException("replace requires opcode");
					resolved.NewOpCode = ParseOpCode(edit.OpCodeName!);
					resolved.NewOperand = ParseOperand(edit.OperandRaw ?? string.Empty, resolved.NewOpCode!, originalList, body, method, importer, assembly);
				}
				return resolved;
			case "insert":
				if (edit.Index < 0 || edit.Index > originalList.Count)
					throw new McpToolException($"insert index {edit.Index} out of range [0,{originalList.Count}]");
				resolved.Target = edit.Index < originalList.Count ? originalList[edit.Index] : null;
				if (string.IsNullOrEmpty(edit.OpCodeName))
					throw new McpToolException("insert requires opcode");
				resolved.NewOpCode = ParseOpCode(edit.OpCodeName!);
				resolved.NewOperand = ParseOperand(edit.OperandRaw ?? string.Empty, resolved.NewOpCode!, originalList, body, method, importer, assembly);
				return resolved;
			case "set_init_locals":
				if (!edit.BoolValue.HasValue)
					throw new McpToolException("set_init_locals requires value (bool)");
				return resolved;
			default:
				throw new McpToolException($"Unknown edit op: {edit.Op}");
		}
	}

	private static Dictionary<string, OpCode>? _opCodeByName;
	private static readonly object OpCodeByNameLock = new();

	private static OpCode ParseOpCode(string name)
	{
		if (_opCodeByName is null)
		{
			lock (OpCodeByNameLock)
			{
				if (_opCodeByName is null)
				{
					var map = new Dictionary<string, OpCode>(StringComparer.OrdinalIgnoreCase);
					foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
					{
						if (field.FieldType != typeof(OpCode))
							continue;
						var opCode = (OpCode)field.GetValue(null)!;
						map[opCode.Name] = opCode;
					}
					_opCodeByName = map;
				}
			}
		}
		if (_opCodeByName!.TryGetValue(name, out var result))
			return result;
		throw new McpToolException($"Unknown opcode: '{name}'. Use dnlib names like 'ldarg.0', 'ldc.i4.s', 'brtrue.s', 'callvirt'.");
	}

	private object? ParseOperand(
		string operandRaw,
		OpCode opcode,
		IList<Instruction> originalList,
		CilBody body,
		MethodDef method,
		Importer importer,
		LoadedAssembly assembly)
	{
		var operandType = opcode.OperandType;
		if (operandType == OperandType.InlineNone)
			return null;

		var s = operandRaw ?? string.Empty;
		var colon = s.IndexOf(':');
		if (colon < 0)
			throw new McpToolException($"operand '{s}' for {opcode.Name} must be tagged (e.g. 'int:1', 'str:\"x\"', 'label:3').");
		var tag = s[..colon];
		var rest = s[(colon + 1)..];

		switch (operandType)
		{
			case OperandType.InlineI:
				ExpectTag(tag, opcode, "int");
				return int.Parse(rest, CultureInfo.InvariantCulture);
			case OperandType.ShortInlineI:
				if (tag == "int8") return sbyte.Parse(rest, CultureInfo.InvariantCulture);
				if (tag == "uint8") return byte.Parse(rest, CultureInfo.InvariantCulture);
				throw new McpToolException($"operand for {opcode.Name} needs 'int8:' or 'uint8:' tag, got '{tag}:'");
			case OperandType.InlineI8:
				ExpectTag(tag, opcode, "long");
				return long.Parse(rest, CultureInfo.InvariantCulture);
			case OperandType.ShortInlineR:
				ExpectTag(tag, opcode, "float");
				return float.Parse(rest, CultureInfo.InvariantCulture);
			case OperandType.InlineR:
				ExpectTag(tag, opcode, "double");
				return double.Parse(rest, CultureInfo.InvariantCulture);
			case OperandType.InlineString:
				ExpectTag(tag, opcode, "str");
				try
				{
					using var doc = JsonDocument.Parse(rest);
					if (doc.RootElement.ValueKind != JsonValueKind.String)
						throw new McpToolException("str: operand must be a JSON-quoted string");
					return doc.RootElement.GetString() ?? string.Empty;
				}
				catch (JsonException ex)
				{
					throw new McpToolException($"Invalid JSON string in str: operand: {ex.Message}");
				}
			case OperandType.InlineMethod:
				ExpectTag(tag, opcode, "method");
				return ResolveMethodRef(rest, importer, method.Module, assembly);
			case OperandType.InlineField:
				ExpectTag(tag, opcode, "field");
				return ResolveFieldRef(rest, importer, method.Module, assembly);
			case OperandType.InlineType:
				ExpectTag(tag, opcode, "type");
				return ResolveTypeRef(rest, importer, method.Module, assembly);
			case OperandType.InlineTok:
				ExpectTag(tag, opcode, "token");
				var tokenColon = rest.IndexOf(':');
				if (tokenColon < 0)
					throw new McpToolException("token operand must be 'token:method:...', 'token:field:...', or 'token:type:...'");
				var innerTag = rest[..tokenColon];
				var innerRest = rest[(tokenColon + 1)..];
				return innerTag switch
				{
					"method" => (object)ResolveMethodRef(innerRest, importer, method.Module, assembly),
					"field" => ResolveFieldRef(innerRest, importer, method.Module, assembly),
					"type" => ResolveTypeRef(innerRest, importer, method.Module, assembly),
					_ => throw new McpToolException($"unknown token inner tag '{innerTag}'"),
				};
			case OperandType.InlineBrTarget:
			case OperandType.ShortInlineBrTarget:
				ExpectTag(tag, opcode, "label");
				{
					var index = int.Parse(rest, CultureInfo.InvariantCulture);
					if (index < 0 || index >= originalList.Count)
						throw new McpToolException($"label:{index} out of range [0,{originalList.Count})");
					return originalList[index];
				}
			case OperandType.InlineSwitch:
				ExpectTag(tag, opcode, "switch");
				if (!rest.StartsWith("[", StringComparison.Ordinal) || !rest.EndsWith("]", StringComparison.Ordinal))
					throw new McpToolException("switch operand must be 'switch:[<i>,<i>,...]'");
				var inner = rest[1..^1];
				if (string.IsNullOrWhiteSpace(inner))
					return Array.Empty<Instruction>();
				return inner.Split(',').Select(part =>
				{
					var index = int.Parse(part.Trim(), CultureInfo.InvariantCulture);
					if (index < 0 || index >= originalList.Count)
						throw new McpToolException($"switch label {index} out of range [0,{originalList.Count})");
					return originalList[index];
				}).ToArray();
			case OperandType.InlineVar:
			case OperandType.ShortInlineVar:
				if (tag == "local")
				{
					var index = int.Parse(rest, CultureInfo.InvariantCulture);
					if (index < 0 || index >= body.Variables.Count)
						throw new McpToolException($"local:{index} out of range [0,{body.Variables.Count})");
					return body.Variables[index];
				}
				if (tag == "arg")
				{
					var index = int.Parse(rest, CultureInfo.InvariantCulture);
					if (index < 0 || index >= method.Parameters.Count)
						throw new McpToolException($"arg:{index} out of range [0,{method.Parameters.Count})");
					return method.Parameters[index];
				}
				throw new McpToolException($"operand for {opcode.Name} needs 'local:' or 'arg:', got '{tag}:'");
			case OperandType.InlineSig:
				throw new McpToolException("calli / InlineSig operands are not supported in this release");
			default:
				throw new McpToolException($"operand type {operandType} not supported in this release");
		}
	}

	private static void ExpectTag(string actual, OpCode opcode, string expected)
	{
		if (!string.Equals(actual, expected, StringComparison.Ordinal))
			throw new McpToolException($"operand for {opcode.Name} needs '{expected}:' tag, got '{actual}:'");
	}

	private IEnumerable<ModuleDef> OperandSearchOrder(ModuleDef? own)
	{
		if (own is not null)
			yield return own;
		foreach (var assembly in _workspace.Assemblies)
		{
			if (!ReferenceEquals(assembly.Module, own))
				yield return assembly.Module;
		}
	}

	private IMethod ResolveMethodRef(string fullName, Importer importer, ModuleDef? own, LoadedAssembly assembly)
	{
		var needle = fullName.Trim();
		foreach (var module in OperandSearchOrder(own))
		{
			foreach (var type in module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					if (!string.Equals(method.FullName, needle, StringComparison.Ordinal))
						continue;
					return ReferenceEquals(module, own) ? method : importer.Import(method);
				}
			}
		}
		if (own is not null)
		{
			var memberRef = own.GetMemberRefs().FirstOrDefault(m => m.IsMethodRef && string.Equals(m.FullName, needle, StringComparison.Ordinal));
			if (memberRef is not null)
				return memberRef;
		}
		throw new McpToolException($"No method with FullName '{needle}' in any loaded assembly. Copy the 'signature' field from list_methods.");
	}

	private IField ResolveFieldRef(string fullName, Importer importer, ModuleDef? own, LoadedAssembly assembly)
	{
		var needle = fullName.Trim();
		foreach (var module in OperandSearchOrder(own))
		{
			foreach (var type in module.GetTypes())
			{
				foreach (var field in type.Fields)
				{
					if (!string.Equals(field.FullName, needle, StringComparison.Ordinal))
						continue;
					return ReferenceEquals(module, own) ? field : importer.Import(field);
				}
			}
		}
		if (own is not null)
		{
			var memberRef = own.GetMemberRefs().FirstOrDefault(m => m.IsFieldRef && string.Equals(m.FullName, needle, StringComparison.Ordinal));
			if (memberRef is not null)
				return memberRef;
		}
		throw new McpToolException($"No field with FullName '{needle}' in any loaded assembly. Copy from get_type_info.Fields[].");
	}

	private ITypeDefOrRef ResolveTypeRef(string fullName, Importer importer, ModuleDef? own, LoadedAssembly assembly)
	{
		var needle = fullName.Trim();
		foreach (var module in OperandSearchOrder(own))
		{
			foreach (var type in module.GetTypes())
			{
				if (!string.Equals(type.FullName, needle, StringComparison.Ordinal))
					continue;
				return ReferenceEquals(module, own) ? type : importer.Import(type);
			}
		}
		if (own is not null)
		{
			var typeRef = own.GetTypeRefs().FirstOrDefault(t => string.Equals(t.FullName, needle, StringComparison.Ordinal));
			if (typeRef is not null)
				return typeRef;
		}
		throw new McpToolException($"No type with FullName '{needle}' in any loaded assembly.");
	}
}
