using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>Result of applying a method body edit to a live assembly.</summary>
public sealed record IlEditResult(
	bool Success,
	string? Error = null,
	IReadOnlyList<IlValidationIssue>? Issues = null,
	int MethodToken = 0,
	string? MethodFullName = null,
	byte[]? BeforeBytes = null,
	byte[]? EditedBytes = null,
	bool BeforeHadInMemoryEdits = false,
	bool BeforeWasDirty = false)
{
	public static IlEditResult Fail(
		string error,
		IReadOnlyList<IlValidationIssue>? issues = null,
		int methodToken = 0,
		string? methodFullName = null,
		byte[]? beforeBytes = null,
		bool beforeHadInMemoryEdits = false,
		bool beforeWasDirty = false) =>
		new(false, error, issues, methodToken, methodFullName, beforeBytes, null, beforeHadInMemoryEdits, beforeWasDirty);

	public static IlEditResult Ok(
		int methodToken,
		string? methodFullName,
		byte[] beforeBytes,
		byte[] editedBytes,
		bool beforeHadInMemoryEdits,
		bool beforeWasDirty,
		IReadOnlyList<IlValidationIssue>? issues = null) =>
		new(true, null, issues, methodToken, methodFullName, beforeBytes, editedBytes, beforeHadInMemoryEdits, beforeWasDirty);
}

/// <summary>Raw IL instruction bytes copied for the current (or selected) instructions.</summary>
public sealed record IlBytesResult(
	bool Success,
	string? Error,
	string Hex,
	byte[] Bytes,
	bool HadUnknownBytes)
{
	public string Base64 => Convert.ToBase64String(Bytes);

	public static IlBytesResult Fail(string error) => new(false, error, "", Array.Empty<byte>(), false);
}

/// <summary>A metadata token candidate shown by the IL operand token picker.</summary>
public sealed record IlTokenCandidate(uint Token, string Display, string Kind)
{
	/// <summary>When non-null, the candidate belongs to another loaded assembly and must be imported before use.</summary>
	public LoadedAssembly? SourceAssembly { get; init; }
	public string TokenText => $"0x{Token:X8}";
	public override string ToString() => $"{TokenText}  {Display}";
}

/// <summary>Result of importing a token operand from another loaded module into the target module.</summary>
public sealed record IlTokenImportResult(bool Success, string? Error, uint Token, string Display)
{
	public static IlTokenImportResult Fail(string error) => new(false, error, 0, "");
}

/// <summary>A user string (#US heap) candidate shown by the string token picker.</summary>
public sealed record IlUserStringCandidate(uint Token, string Value, string Display)
{
	public string TokenText => Token == 0 ? "" : $"0x{Token:X8}";
	public override string ToString() => Token == 0 ? IlFormatter.QuoteString(Value) : $"0x{Token:X8}  {IlFormatter.QuoteString(Value)}";
}

/// <summary>Stub bodies available from "Replace Method Body with Stub".</summary>
public enum IlStubKind
{
	/// <summary>Baseline dnSpy default stub: base ctor call / out param defaults / return default.</summary>
	Default,
	ReturnDefault,
	ReturnTrue,
	ReturnFalse,
	ReturnNull,
	ThrowNull,
}

/// <summary>
/// UI-free per-method IL editing service: loads a method body into an editable model, validates
/// and builds CIL, applies edits to a fresh clone of the module image, replaces stub bodies and
/// copies raw IL instruction bytes. Failures never mutate the live <see cref="LoadedAssembly"/>.
/// </summary>
public sealed partial class IlMethodEditor
{
	private static readonly Dictionary<Code, Code> ShortToLong = new()
	{
		[Code.Br_S] = Code.Br,
		[Code.Brfalse_S] = Code.Brfalse,
		[Code.Brtrue_S] = Code.Brtrue,
		[Code.Beq_S] = Code.Beq,
		[Code.Bge_S] = Code.Bge,
		[Code.Bge_Un_S] = Code.Bge_Un,
		[Code.Bgt_S] = Code.Bgt,
		[Code.Bgt_Un_S] = Code.Bgt_Un,
		[Code.Ble_S] = Code.Ble,
		[Code.Ble_Un_S] = Code.Ble_Un,
		[Code.Blt_S] = Code.Blt,
		[Code.Blt_Un_S] = Code.Blt_Un,
		[Code.Bne_Un_S] = Code.Bne_Un,
		[Code.Leave_S] = Code.Leave,
	};

	// ---------------------------------------------------------------------
	// Load / decode
	// ---------------------------------------------------------------------

	public IlMethodBodyModel Load(LoadedAssembly assembly, int methodToken)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		return LoadFromModule(assembly.Module, methodToken);
	}

	public static IlMethodBodyModel LoadFromModule(ModuleDef module, int methodToken)
	{
		ArgumentNullException.ThrowIfNull(module);
		var method = FindMethodByToken(module, methodToken) ??
			throw new InvalidOperationException($"Method token 0x{methodToken:X8} was not found in the module.");
		var model = Decode(module, method);
		// Initialize offsets and stack depths for display.
		model.Renumber();
		var editor = new IlMethodEditor();
		editor.Validate(model);
		return model;
	}

	private static IlMethodBodyModel Decode(ModuleDef module, MethodDef method)
	{
		var token = (int)method.MDToken.Raw;
		var body = method.Body as CilBody;
		var (kind, reason) = GetBodyKind(method);
		var parameters = new List<IlParameterInfo>();
		foreach (var p in method.Parameters)
		{
			parameters.Add(new IlParameterInfo
			{
				Index = p.Index,
				Name = p.ParamDef?.Name?.String ?? p.Name ?? "",
				TypeText = DisplayFormatter.FormatType(p.Type),
				IsThis = p.IsHiddenThisParameter,
			});
		}
		var returnType = method.ReturnType;
		var returnsValue = returnType is not null && returnType.RemovePinnedAndModifiers().ElementType != ElementType.Void;
		var model = new IlMethodBodyModel
		{
			SourceModule = module,
			MethodToken = token,
			DeclaringTypeName = method.DeclaringType is null ? "" : DisplayFormatter.FormatTypeDefFullName(method.DeclaringType),
			MethodName = method.Name?.String ?? "",
			MethodSignature = $"{DisplayFormatter.FormatMethodSignature(method)} : {DisplayFormatter.FormatType(returnType)}",
			ReturnTypeText = DisplayFormatter.FormatType(returnType),
			CodeTypeText = (method.ImplAttributes & MethodImplAttributes.CodeTypeMask).ToString(),
			BodyKind = kind,
			NotEditableReason = reason,
			ReturnsValue = returnsValue,
			Parameters = parameters,
		};
		if (body is null)
		{
			if (kind == IlBodyKind.None)
				model.BodyKindExplicitlySet = false;
			if (method.NativeBody is { } nativeBody)
			{
				model.NativeRva = (uint)nativeBody.RVA;
				model.HeaderRva = (uint)method.RVA;
				model.HeaderFileOffset = GetHeaderFileOffset(module, (uint)method.RVA);
				model.Rva = (uint)nativeBody.RVA;
				model.FileOffset = GetHeaderFileOffset(module, (uint)nativeBody.RVA);
			}
			return model;
		}

		model.KeepOldMaxStack = body.KeepOldMaxStack;
		model.InitLocals = body.InitLocals;
		model.MaxStack = body.MaxStack;
		model.HeaderSize = (ushort)body.HeaderSize;
		model.LocalVarSigTok = body.LocalVarSigTok;
		var headerRva = (uint)method.RVA;
		model.HeaderRva = headerRva;
		model.HeaderFileOffset = GetHeaderFileOffset(module, headerRva);
		model.Rva = headerRva + (uint)body.HeaderSize;
		model.FileOffset = model.HeaderFileOffset + (uint)body.HeaderSize;

		// Locals first so local operands can reference them directly.
		var localMap = new List<IlLocalModel>();
		foreach (var local in body.Variables)
		{
			var localModel = new IlLocalModel
			{
				Owner = model,
				TypeText = TypeNameFormatter.FormatEditable(local.Type),
				Name = local.Name ?? "",
				IsPinned = local.Type is PinnedSig,
				DebuggerHidden = (local.Attributes & PdbLocalAttributes.DebuggerHidden) != 0,
				OriginalTypeSig = local.Type,
			};
			if (string.IsNullOrEmpty(localModel.TypeText))
				localModel.TypeText = "System.Object";
			localModel.OriginalTypeText = localModel.TypeText;
			model.Locals.Add(localModel);
			localMap.Add(localModel);
		}

		var instrMap = new Dictionary<Instruction, IlInstructionModel>();
		foreach (var instr in body.Instructions)
		{
			var mi = new IlInstructionModel
			{
				Owner = model,
				Index = instrMap.Count,
				Offset = instr.Offset,
			};
			mi.SetOpCode(instr.OpCode);
			DecodeOperand(module, mi, instr, model, localMap);
			instrMap[instr] = mi;
			model.Instructions.Add(mi);
		}

		// Second pass: branch/switch targets and exception handlers reference instructions.
		for (var i = 0; i < body.Instructions.Count; i++)
		{
			var di = body.Instructions[i];
			var mi = model.Instructions[i];
			if (mi.OperandKind == IlOperandKind.BranchTarget)
			{
				if (di.Operand is Instruction target && instrMap.TryGetValue(target, out var tm))
					mi.BranchTarget = tm;
				else if (di.Operand is null)
					mi.BranchTarget = null;
			}
			else if (mi.OperandKind == IlOperandKind.SwitchTargets)
			{
				mi.SwitchTargets.Clear();
				if (di.Operand is IList<Instruction> targets)
				{
					foreach (var target in targets)
						if (target is not null && instrMap.TryGetValue(target, out var tm))
							mi.SwitchTargets.Add(tm);
				}
			}
		}

		foreach (var eh in body.ExceptionHandlers)
		{
			var modelEh = new IlExceptionHandlerModel
			{
				Owner = model,
				HandlerType = eh.HandlerType,
				CatchTypeText = eh.CatchType is null ? "" : TypeNameFormatter.FormatTypeDefOrRef(eh.CatchType),
				TryStart = MapInstruction(eh.TryStart, instrMap),
				TryEnd = MapInstruction(eh.TryEnd, instrMap),
				FilterStart = MapInstruction(eh.FilterStart, instrMap),
				HandlerStart = MapInstruction(eh.HandlerStart, instrMap),
				HandlerEnd = MapInstruction(eh.HandlerEnd, instrMap),
			};
			model.ExceptionHandlers.Add(modelEh);
		}

		model.Renumber();
		return model;
	}

	private static IlInstructionModel? MapInstruction(Instruction? instr, Dictionary<Instruction, IlInstructionModel> map)
	{
		if (instr is null)
			return null;
		return map.TryGetValue(instr, out var model) ? model : null;
	}

	private static void DecodeOperand(
		ModuleDef module,
		IlInstructionModel mi,
		Instruction instr,
		IlMethodBodyModel model,
		IList<IlLocalModel> localMap)
	{
		switch (mi.OperandKind)
		{
			case IlOperandKind.None:
				break;
			case IlOperandKind.SByte:
				mi.SByteValue = instr.Operand is sbyte sb ? sb : Convert.ToInt32(instr.Operand, CultureInfo.InvariantCulture) is var iv ? unchecked((sbyte)iv) : (sbyte)0;
				break;
			case IlOperandKind.Byte:
				mi.ByteValue = instr.Operand is byte b ? b : unchecked((byte)Convert.ToInt32(instr.Operand, CultureInfo.InvariantCulture));
				break;
			case IlOperandKind.Int32:
				mi.Int32Value = instr.Operand is null ? 0 : Convert.ToInt32(instr.Operand, CultureInfo.InvariantCulture);
				break;
			case IlOperandKind.Int64:
				mi.Int64Value = instr.Operand is null ? 0 : Convert.ToInt64(instr.Operand, CultureInfo.InvariantCulture);
				break;
			case IlOperandKind.Single:
				mi.SingleValue = instr.Operand is float f ? f : 0f;
				break;
			case IlOperandKind.Double:
				mi.DoubleValue = instr.Operand is double d ? d : 0d;
				break;
			case IlOperandKind.String:
				mi.StringValue = instr.Operand as string ?? instr.Operand?.ToString() ?? "";
				break;
			case IlOperandKind.Field:
			case IlOperandKind.Method:
			case IlOperandKind.Token:
			case IlOperandKind.Type:
				mi.MetadataToken = GetOperandToken(instr.Operand);
				break;
			case IlOperandKind.MethodSig:
				mi.MetadataToken = GetOperandToken(instr.Operand);
				if (mi.MetadataToken == 0 && instr.Operand is MethodSig sig)
					mi.MetadataToken = sig.OriginalToken;
				break;
			case IlOperandKind.Local:
				if (instr.Operand is Local local)
				{
					var idx = local.Index;
					if (idx < 0 || idx >= localMap.Count)
					{
						// Fall back to searching by reference.
						for (var i = 0; i < localMap.Count; i++)
						{
							if (ReferenceEquals(localMap[i], local))
							{
								idx = i;
								break;
							}
						}
					}
					mi.Local = idx >= 0 && idx < localMap.Count ? localMap[idx] : null;
				}
				break;
			case IlOperandKind.Parameter:
				mi.ParameterIndex = instr.Operand is Parameter p ? p.Index : -1;
				break;
			case IlOperandKind.BranchTarget:
			case IlOperandKind.SwitchTargets:
				// Resolved in the second pass.
				break;
		}
	}

	private static uint GetOperandToken(object? operand)
	{
		if (operand is IMDTokenProvider provider)
			return provider.MDToken.Raw;
		if (operand is MethodSig msig)
			return msig.OriginalToken;
		if (operand is StandAloneSig sas)
			return sas.MDToken.Raw;
		return 0;
	}

	private static (IlBodyKind Kind, string? Reason) GetBodyKind(MethodDef method)
	{
		if (method.Body is CilBody)
			return (IlBodyKind.Cil, null);
		if (method.NativeBody is not null || (method.Body is not null && method.Body.GetType().Name == "NativeMethodBody"))
			return (IlBodyKind.Native, null);
		var attrs = method.Attributes;
		var impl = method.ImplAttributes;
		if ((attrs & MethodAttributes.Abstract) != 0)
			return (IlBodyKind.None, "This method is abstract and has no CIL body.");
		if ((attrs & MethodAttributes.PinvokeImpl) != 0)
			return (IlBodyKind.None, "This method is a P/Invoke declaration and has no CIL body.");
		if ((impl & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
			return (IlBodyKind.None, $"This method has {((impl & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Native ? "native" : "runtime-provided")} code and no editable CIL body.");
		if ((impl & MethodImplAttributes.InternalCall) != 0)
			return (IlBodyKind.None, "This method is an internal call implemented by the runtime and has no editable CIL body.");
		if ((impl & MethodImplAttributes.Runtime) != 0)
			return (IlBodyKind.None, "This method is implemented by the runtime and has no editable CIL body.");
		return (IlBodyKind.None, "This method has no CIL body.");
	}

	private static ulong GetHeaderFileOffset(ModuleDef module, uint rva)
	{
		try
		{
			if (module is ModuleDefMD md && md.Metadata?.PEImage is { } pe)
				return (ulong)pe.ToFileOffset((RVA)rva);
		}
		catch
		{
			// fall back to the raw RVA
		}
		return rva;
	}

	// ---------------------------------------------------------------------
	// Validation
	// ---------------------------------------------------------------------

	public IlValidationResult Validate(IlMethodBodyModel model)
	{
		ArgumentNullException.ThrowIfNull(model);
		if (!model.IsEditable)
			return IlValidationResult.Empty;
		if (model.BodyKind == IlBodyKind.Native)
		{
			if (model.NativeRva == 0)
				return new IlValidationResult(new[]
				{
					new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Syntax, "Native method body RVA must be non-zero."),
				});
			return IlValidationResult.Empty;
		}
		model.Renumber();
		var issues = new List<IlValidationIssue>();
		var module = model.SourceModule;
		MethodDef? method = null;
		TypeNameParserContext? ctx = null;
		if (module is null)
		{
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Module,
				"The method body is not attached to a loaded module."));
		}
		else
		{
			method = FindMethodByToken(module, model.MethodToken);
			if (method is null)
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Module,
					$"Method token 0x{model.MethodToken:X8} was not found in the module."));
			else
				ctx = new TypeNameParserContext(module, method.DeclaringType, method);
		}

		if (model.Instructions.Count == 0)
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Syntax,
				"Method body must contain at least one instruction."));

		// Instructions / operands.
		for (var i = 0; i < model.Instructions.Count; i++)
		{
			var instr = model.Instructions[i];
			if (instr.OpCode is null || instr.OpCode.Code is Code.UNKNOWN1 or Code.UNKNOWN2)
			{
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Syntax,
					"Unknown opcodes cannot be serialized.", i));
				continue;
			}
			var expectedKind = IlInstructionModel.GetOperandKind(instr.OpCode.Code);
			if (expectedKind != instr.OperandKind)
			{
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
					$"Operand type {instr.OperandKind} does not match opcode '{instr.OpCode.Name}'.", i));
			}
			switch (instr.OperandKind)
			{
				case IlOperandKind.BranchTarget:
					if (instr.BranchTarget is null)
					{
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.BranchTarget,
							"Operand must be an instruction.", i));
					}
					else if (instr.BranchTarget.Index < 0)
					{
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.BranchTarget,
							"Instruction target has been removed.", i));
					}
					else if (!model.ContainsInstruction(instr.BranchTarget))
					{
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.BranchTarget,
							"Branch target is not part of this method body.", i));
					}
					else if (!model.AutoRelaxBranches && instr.OpCode.OperandType == OperandType.ShortInlineBrTarget)
					{
						var after = (long)instr.Offset + instr.OpCode.Size + 1;
						var displ = (long)instr.BranchTarget.Offset - after;
						if (displ < sbyte.MinValue || displ > sbyte.MaxValue)
						{
							issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.BranchTarget,
								$"Branch target is out of range for the short branch '{instr.OpCode.Name}' (displacement {displ}); use a long branch or enable branch relaxation.", i));
						}
					}
					break;
				case IlOperandKind.SwitchTargets:
					if (instr.SwitchTargets.Count == 0)
						break;
					for (var t = 0; t < instr.SwitchTargets.Count; t++)
					{
						var target = instr.SwitchTargets[t];
						if (target is null)
							issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.SwitchTarget,
								$"Switch target #{t} is missing.", i));
						else if (target.Index < 0)
							issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.SwitchTarget,
								$"Switch target #{t} has been removed.", i));
						else if (!model.ContainsInstruction(target))
							issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.SwitchTarget,
								$"Switch target #{t} is not part of this method body.", i));
					}
					break;
				case IlOperandKind.Local:
					if (instr.Local is null)
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Local,
							"Operand must be a local.", i));
					else if (instr.Local.Index < 0 || !model.Locals.Contains(instr.Local))
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Local,
							"Local has been removed.", i));
					break;
				case IlOperandKind.Parameter:
					if (instr.ParameterIndex < 0 || instr.ParameterIndex >= model.Parameters.Count)
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
							"Operand must be a parameter.", i));
					break;
				case IlOperandKind.Field:
				case IlOperandKind.Method:
				case IlOperandKind.Token:
				case IlOperandKind.Type:
				case IlOperandKind.MethodSig:
					ValidateTokenOperand(model, module, instr, i, issues);
					break;
			}
		}

		// Locals.
		for (var i = 0; i < model.Locals.Count; i++)
		{
			var local = model.Locals[i];
			if (string.IsNullOrWhiteSpace(local.TypeText))
			{
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.LocalType,
					$"Local {i}: a type is required."));
				continue;
			}
			if (ctx is null)
				continue;
			if (local.OriginalTypeSig is not null &&
				string.Equals(local.TypeText, local.OriginalTypeText, StringComparison.Ordinal))
				continue;
			try
			{
				ctx.ParseTypeSig(local.TypeText, allowVoid: false);
			}
			catch (TypeNameParseException ex)
			{
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.LocalType,
					$"Local {i}: {ex.Message}"));
			}
		}

		// Exception handlers.
		for (var i = 0; i < model.ExceptionHandlers.Count; i++)
		{
			var eh = model.ExceptionHandlers[i];
			ValidateHandlerEndpoint(model, eh.TryStart, "TryStart", i, required: true, issues);
			ValidateHandlerEndpoint(model, eh.TryEnd, "TryEnd", i, required: false, issues);
			ValidateHandlerEndpoint(model, eh.HandlerStart, "HandlerStart", i, required: true, issues);
			ValidateHandlerEndpoint(model, eh.HandlerEnd, "HandlerEnd", i, required: false, issues);
			if (eh.HandlerType == ExceptionHandlerType.Filter)
				ValidateHandlerEndpoint(model, eh.FilterStart, "FilterStart", i, required: true, issues);
			else if (eh.FilterStart is not null)
				ValidateHandlerEndpoint(model, eh.FilterStart, "FilterStart", i, required: false, issues);

			if (eh.TryStart is { Index: >= 0 } ts && eh.TryEnd is { Index: >= 0 } te && ts.Index >= te.Index)
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
					$"Exception handler {i}: TryStart must be before TryEnd."));
			if (eh.HandlerStart is { Index: >= 0 } hs && eh.HandlerEnd is { Index: >= 0 } he && hs.Index >= he.Index)
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
					$"Exception handler {i}: HandlerStart must be before HandlerEnd."));
			if (eh.HandlerType == ExceptionHandlerType.Filter)
			{
				if (eh.FilterStart is { Index: >= 0 } fs && eh.HandlerStart is { Index: >= 0 } hss && fs.Index >= hss.Index)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
						$"Exception handler {i}: FilterStart must be before HandlerStart."));
			}
			if (eh.HandlerType == ExceptionHandlerType.Catch)
			{
				if (string.IsNullOrWhiteSpace(eh.CatchTypeText))
				{
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
						$"Exception handler {i}: catch handlers require a catch type."));
				}
				else if (ctx is not null)
				{
					try
					{
						ctx.ParseTypeDefOrRef(eh.CatchTypeText);
					}
					catch (TypeNameParseException ex)
					{
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
							$"Exception handler {i}: catch type: {ex.Message}"));
					}
				}
			}
		}

		// Stack analysis only runs when syntax/operands are basically valid so cascades stay readable.
		var hasStructuralErrors = issues.Any(i => i.IsError);
		if (model.Instructions.Count > 0 && module is not null && method is not null)
		{
			try
			{
				var (analysis, depths) = AnalyzeStack(model, module);
				for (var i = 0; i < model.Instructions.Count && i < depths.Length; i++)
					model.Instructions[i].StackDepth = depths[i];

				if (hasStructuralErrors)
				{
					foreach (var instr in model.Instructions)
						if (instr.StackDepth < 0)
							instr.StackDepth = -1;
				}
				else
				{
					foreach (var issue in analysis.Issues)
					{
						var severity = issue.Kind == IlStackIssueKind.UnreachableCode ? IlIssueSeverity.Warning : IlIssueSeverity.Error;
						var kind = issue.Kind switch
						{
							IlStackIssueKind.StackUnderflow => IlIssueKind.StackUnderflow,
							IlStackIssueKind.InconsistentStackDepth => IlIssueKind.InconsistentStackDepth,
							IlStackIssueKind.UnreachableCode => IlIssueKind.UnreachableCode,
							IlStackIssueKind.MaxStackTooSmall => IlIssueKind.MaxStackTooSmall,
							_ => IlIssueKind.StackUnderflow,
						};
						issues.Add(new IlValidationIssue(severity, kind, issue.Message, issue.InstructionIndex));
					}
					var effectiveMaxStack = model.MaxStack == 0 && !model.KeepOldMaxStack ? analysis.MaxStack : model.MaxStack;
					foreach (var issue in IlStackAnalyzer.CheckMaxStack(analysis, effectiveMaxStack))
					{
						issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.MaxStackTooSmall,
							issue.Message, issue.InstructionIndex));
					}
				}
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				if (!hasStructuralErrors)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Syntax,
						$"Stack analysis failed: {ex.Message}"));
			}
		}

		// Deterministic ordering by instruction index, keeping non-instruction issues in place.
		return new IlValidationResult(issues);
	}

	private static void ValidateHandlerEndpoint(
		IlMethodBodyModel model,
		IlInstructionModel? endpoint,
		string name,
		int handlerIndex,
		bool required,
		List<IlValidationIssue> issues)
	{
		if (endpoint is null)
		{
			if (required)
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
					$"Exception handler {handlerIndex}: {name} is required."));
			return;
		}
		if (endpoint.Index < 0)
		{
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
				$"Exception handler {handlerIndex}: {name} instruction has been removed."));
		}
		else if (!model.ContainsInstruction(endpoint))
		{
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.ExceptionHandler,
				$"Exception handler {handlerIndex}: {name} is not part of this method body."));
		}
	}

	private static void ValidateTokenOperand(
		IlMethodBodyModel model,
		ModuleDef? module,
		IlInstructionModel instr,
		int index,
		List<IlValidationIssue> issues)
	{
		if (instr.MetadataToken == 0)
		{
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
				ExpectedOperandMessage(instr.OperandKind), index));
			return;
		}
		if (module is null)
			return;
		object? resolved;
		try
		{
			resolved = module.ResolveToken(instr.MetadataToken);
		}
		catch
		{
			resolved = null;
		}
		if (resolved is null)
		{
			issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
				$"Metadata token 0x{instr.MetadataToken:X8} could not be resolved.", index));
			return;
		}
		switch (instr.OperandKind)
		{
			case IlOperandKind.Field:
				if (resolved is not IField || (resolved is IMethod fm && fm.MethodSig is not null))
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						"Operand must be a field.", index));
				break;
			case IlOperandKind.Method:
				if (resolved is not IMethod || (resolved is IField mf && mf.FieldSig is not null))
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						"Operand must be a method.", index));
				break;
			case IlOperandKind.Token:
				if (resolved is not ITokenOperand)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						"Operand must be a type, method or field.", index));
				break;
			case IlOperandKind.Type:
				if (resolved is not ITypeDefOrRef)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						"Operand must be a type.", index));
				break;
			case IlOperandKind.MethodSig:
				var msig = resolved is StandAloneSig sas ? sas.MethodSig ?? sas.Signature as MethodSig : null;
				if (msig is null)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						"Operand must be a method signature.", index));
				break;
		}
	}

	private static string ExpectedOperandMessage(IlOperandKind kind) => kind switch
	{
		IlOperandKind.Field => "Operand must be a field.",
		IlOperandKind.Method => "Operand must be a method.",
		IlOperandKind.Token => "Operand must be a type, method or field.",
		IlOperandKind.Type => "Operand must be a type.",
		IlOperandKind.MethodSig => "Operand must be a method signature.",
		_ => "Operand is invalid.",
	};

	private static (IlStackAnalysis Analysis, int[] Depths) AnalyzeStack(IlMethodBodyModel model, ModuleDef module)
	{
		var map = new Dictionary<IlInstructionModel, Instruction>();
		foreach (var mi in model.Instructions)
			map[mi] = new Instruction();
		var instructions = new List<Instruction>(model.Instructions.Count);
		foreach (var mi in model.Instructions)
		{
			var instr = map[mi];
			instr.OpCode = mi.OpCode;
			instr.Operand = mi.OperandKind switch
			{
				IlOperandKind.None => null,
				IlOperandKind.SByte => mi.SByteValue,
				IlOperandKind.Byte => mi.ByteValue,
				IlOperandKind.Int32 => mi.Int32Value,
				IlOperandKind.Int64 => mi.Int64Value,
				IlOperandKind.Single => mi.SingleValue,
				IlOperandKind.Double => mi.DoubleValue,
				IlOperandKind.String => mi.StringValue,
				IlOperandKind.Field or IlOperandKind.Method or IlOperandKind.Token or IlOperandKind.Type => ResolveAnalysisToken(module, mi.MetadataToken),
				IlOperandKind.MethodSig => ResolveAnalysisMethodSig(module, mi.MetadataToken),
				IlOperandKind.BranchTarget => mi.BranchTarget is { } t && map.TryGetValue(t, out var ti) ? ti : null,
				IlOperandKind.SwitchTargets => mi.SwitchTargets.Where(map.ContainsKey).Select(t => map[t]).ToArray(),
				IlOperandKind.Local => new Local(module.CorLibTypes.Int32),
				IlOperandKind.Parameter => new Parameter(mi.ParameterIndex),
				_ => null,
			};
			instructions.Add(instr);
		}
		var handlers = new List<ExceptionHandler>();
		foreach (var eh in model.ExceptionHandlers)
		{
			Instruction? Resolve(IlInstructionModel? x) =>
				x is not null && map.TryGetValue(x, out var ins) ? ins : null;
			if (eh.HandlerType == ExceptionHandlerType.Filter && eh.FilterStart is null)
				continue;
			handlers.Add(new ExceptionHandler(eh.HandlerType)
			{
				TryStart = Resolve(eh.TryStart),
				TryEnd = Resolve(eh.TryEnd),
				FilterStart = Resolve(eh.FilterStart),
				HandlerStart = Resolve(eh.HandlerStart),
				HandlerEnd = Resolve(eh.HandlerEnd),
			});
		}
		var analysis = IlStackAnalyzer.Analyze(instructions, handlers, model.ReturnsValue);
		var depths = new int[model.Instructions.Count];
		for (var i = 0; i < depths.Length; i++)
			depths[i] = i < analysis.Depths.Length ? analysis.Depths[i] : -1;
		return (analysis, depths);
	}

	private static object? ResolveAnalysisToken(ModuleDef module, uint token)
	{
		if (token == 0)
			return null;
		try
		{
			return module.ResolveToken(token);
		}
		catch
		{
			return null;
		}
	}

	private static MethodSig? ResolveAnalysisMethodSig(ModuleDef module, uint token)
	{
		if (token == 0)
			return null;
		try
		{
			var obj = module.ResolveToken(token);
			return (obj as StandAloneSig)?.MethodSig ?? (obj as StandAloneSig)?.Signature as MethodSig;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>Computes the maximum stack depth required by the current model, or -1 if it cannot be analyzed.</summary>
	public int ComputeRequiredMaxStack(IlMethodBodyModel model)
	{
		ArgumentNullException.ThrowIfNull(model);
		if (model.SourceModule is not { } module || FindMethodByToken(module, model.MethodToken) is null)
			return -1;
		if (model.Instructions.Count == 0)
			return 0;
		try
		{
			var (analysis, _) = AnalyzeStack(model, module);
			return analysis.MaxStack;
		}
		catch
		{
			return -1;
		}
	}

	// ---------------------------------------------------------------------
	// Build
	// ---------------------------------------------------------------------

	/// <summary>Builds a dnlib <see cref="CilBody"/> from an already validated model. Does not
	/// modify or attach the body to <paramref name="method"/>.</summary>
	public CilBody BuildBody(ModuleDef module, MethodDef method, IlMethodBodyModel model)
	{
		ArgumentNullException.ThrowIfNull(module);
		ArgumentNullException.ThrowIfNull(method);
		ArgumentNullException.ThrowIfNull(model);
		var ctx = new TypeNameParserContext(module, method.DeclaringType, method);
		var locals = new List<Local>();
		for (var i = 0; i < model.Locals.Count; i++)
		{
			var lm = model.Locals[i];
			TypeSig sig;
			if (lm.OriginalTypeSig is not null &&
				string.Equals(lm.TypeText, lm.OriginalTypeText, StringComparison.Ordinal))
			{
				sig = MapOriginalTypeSig(module, method, lm.OriginalTypeSig);
			}
			else
			{
				sig = ctx.ParseTypeSig(lm.TypeText, allowVoid: false);
				if (lm.IsPinned)
					sig = new PinnedSig(sig);
			}
			var local = new Local(sig, lm.Name, i);
			if (lm.DebuggerHidden)
				local.Attributes |= PdbLocalAttributes.DebuggerHidden;
			locals.Add(local);
		}
		var map = new Dictionary<IlInstructionModel, Instruction>(ReferenceEqualityComparer.Instance);
		foreach (var mi in model.Instructions)
			map[mi] = new Instruction();
		var body = new CilBody
		{
			KeepOldMaxStack = model.KeepOldMaxStack,
			InitLocals = model.InitLocals,
			MaxStack = model.MaxStack,
			LocalVarSigTok = model.LocalVarSigTok,
			HeaderSize = (byte)Math.Clamp((int)model.HeaderSize, 0, 255),
		};
		var ordered = new List<Instruction>(model.Instructions.Count);
		foreach (var mi in model.Instructions)
		{
			var instr = map[mi];
			instr.OpCode = mi.OpCode;
			instr.Operand = BuildOperand(module, method, ctx, mi, map, locals);
			ordered.Add(instr);
		}
		foreach (var l in locals)
			body.Variables.Add(l);
		foreach (var ins in ordered)
			body.Instructions.Add(ins);
		foreach (var eh in model.ExceptionHandlers)
		{
			var handler = new ExceptionHandler(eh.HandlerType)
			{
				TryStart = MapModelInstruction(eh.TryStart, map),
				TryEnd = MapModelInstruction(eh.TryEnd, map),
				FilterStart = MapModelInstruction(eh.FilterStart, map),
				HandlerStart = MapModelInstruction(eh.HandlerStart, map),
				HandlerEnd = MapModelInstruction(eh.HandlerEnd, map),
			};
			if (eh.HandlerType == ExceptionHandlerType.Catch)
				handler.CatchType = ctx.ParseTypeDefOrRef(eh.CatchTypeText);
			body.ExceptionHandlers.Add(handler);
		}
		body.UpdateInstructionOffsets();
		if (model.AutoRelaxBranches)
			RelaxShortBranches(body);
		if (model.OptimizeMacros)
		{
			body.OptimizeMacros();
			body.UpdateInstructionOffsets();
		}
		return body;
	}

	private static TypeSig MapOriginalTypeSig(ModuleDef targetModule, MethodDef targetMethod, TypeSig sig)
	{
		switch (sig)
		{
			case PinnedSig pinned:
				return new PinnedSig(MapOriginalTypeSig(targetModule, targetMethod, pinned.Next));
			case ByRefSig byRef:
				return new ByRefSig(MapOriginalTypeSig(targetModule, targetMethod, byRef.Next));
			case PtrSig ptr:
				return new PtrSig(MapOriginalTypeSig(targetModule, targetMethod, ptr.Next));
			case SZArraySig szArray:
				return new SZArraySig(MapOriginalTypeSig(targetModule, targetMethod, szArray.Next));
			case ArraySig array:
				return new ArraySig(MapOriginalTypeSig(targetModule, targetMethod, array.Next), array.Rank, array.Sizes, array.LowerBounds);
			case CModOptSig cModOpt:
				return new CModOptSig(ImportTypeDefOrRef(targetModule, cModOpt.Modifier), MapOriginalTypeSig(targetModule, targetMethod, cModOpt.Next));
			case CModReqdSig cModReqd:
				return new CModReqdSig(ImportTypeDefOrRef(targetModule, cModReqd.Modifier), MapOriginalTypeSig(targetModule, targetMethod, cModReqd.Next));
			case GenericInstSig genericInst:
				var mappedGeneric = MapOriginalTypeSig(targetModule, targetMethod, genericInst.GenericType);
				if (mappedGeneric is not ClassOrValueTypeSig classOrValue)
					throw new InvalidOperationException("Generic instance type is not a class or value type.");
				var args = genericInst.GenericArguments.Select(a => MapOriginalTypeSig(targetModule, targetMethod, a)).ToList();
				return new GenericInstSig(classOrValue, args);
			case GenericVar genericVar:
				var declaring = targetMethod.DeclaringType;
				if (declaring is not null && genericVar.Number < declaring.GenericParameters.Count)
					return new GenericVar(genericVar.Number, declaring);
				return new GenericVar(genericVar.Number);
			case GenericMVar genericMVar:
				if (genericMVar.Number < targetMethod.GenericParameters.Count)
					return new GenericMVar(genericMVar.Number, targetMethod);
				return new GenericMVar(genericMVar.Number);
			case CorLibTypeSig corLib:
				return MapCorLibType(targetModule, corLib.ElementType);
			case ClassSig classSig:
				return new ClassSig(ImportTypeDefOrRef(targetModule, classSig.TypeDefOrRef));
			case ValueTypeSig valueTypeSig:
				return new ValueTypeSig(ImportTypeDefOrRef(targetModule, valueTypeSig.TypeDefOrRef));
			default:
				try
				{
					return new Importer(targetModule, ImporterOptions.TryToUseDefs).Import(sig);
				}
				catch
				{
					return targetModule.CorLibTypes.Object;
				}
		}
	}

	private static CorLibTypeSig MapCorLibType(ModuleDef module, ElementType elementType)
	{
		var cor = module.CorLibTypes;
		return elementType switch
		{
			ElementType.Void => cor.Void,
			ElementType.Boolean => cor.Boolean,
			ElementType.Char => cor.Char,
			ElementType.I1 => cor.SByte,
			ElementType.U1 => cor.Byte,
			ElementType.I2 => cor.Int16,
			ElementType.U2 => cor.UInt16,
			ElementType.I4 => cor.Int32,
			ElementType.U4 => cor.UInt32,
			ElementType.I8 => cor.Int64,
			ElementType.U8 => cor.UInt64,
			ElementType.R4 => cor.Single,
			ElementType.R8 => cor.Double,
			ElementType.String => cor.String,
			ElementType.TypedByRef => cor.TypedReference,
			ElementType.I => cor.IntPtr,
			ElementType.U => cor.UIntPtr,
			ElementType.Object => cor.Object,
			_ => cor.Object,
		};
	}

	private static ITypeDefOrRef ImportTypeDefOrRef(ModuleDef targetModule, ITypeDefOrRef? type)
	{
		if (type is null)
			return targetModule.CorLibTypes.Object.TypeDefOrRef;
		if (type is TypeDef td)
		{
			if (td.Module == targetModule)
				return td;
			var sameName = targetModule.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, td.FullName, StringComparison.Ordinal));
			if (sameName is not null)
				return sameName;
		}
		var importer = new Importer(targetModule, ImporterOptions.TryToUseDefs);
		return importer.Import(type) ?? targetModule.CorLibTypes.Object.TypeDefOrRef;
	}

	private static Instruction? MapModelInstruction(IlInstructionModel? instr, Dictionary<IlInstructionModel, Instruction> map)
	{
		if (instr is null || !map.TryGetValue(instr, out var ins))
			return null;
		return ins;
	}

	private static object? BuildOperand(
		ModuleDef module,
		MethodDef method,
		TypeNameParserContext ctx,
		IlInstructionModel mi,
		Dictionary<IlInstructionModel, Instruction> map,
		IList<Local> locals)
	{
		switch (mi.OperandKind)
		{
			case IlOperandKind.None:
				return null;
			case IlOperandKind.SByte:
				return mi.SByteValue;
			case IlOperandKind.Byte:
				return mi.ByteValue;
			case IlOperandKind.Int32:
				return mi.Int32Value;
			case IlOperandKind.Int64:
				return mi.Int64Value;
			case IlOperandKind.Single:
				return mi.SingleValue;
			case IlOperandKind.Double:
				return mi.DoubleValue;
			case IlOperandKind.String:
				return mi.StringValue ?? "";
			case IlOperandKind.Field:
			case IlOperandKind.Method:
			case IlOperandKind.Token:
			case IlOperandKind.Type:
				var resolved = module.ResolveToken(mi.MetadataToken) ??
					throw new InvalidOperationException($"Metadata token 0x{mi.MetadataToken:X8} could not be resolved.");
				return resolved;
			case IlOperandKind.MethodSig:
				var sigObj = module.ResolveToken(mi.MetadataToken) ??
					throw new InvalidOperationException($"Metadata token 0x{mi.MetadataToken:X8} could not be resolved.");
				var msig = sigObj is StandAloneSig sas ? sas.MethodSig ?? sas.Signature as MethodSig : null;
				if (msig is null)
					throw new InvalidOperationException($"Metadata token 0x{mi.MetadataToken:X8} is not a method signature.");
				return msig;
			case IlOperandKind.BranchTarget:
				if (mi.BranchTarget is null || !map.TryGetValue(mi.BranchTarget, out var target))
					throw new InvalidOperationException("Branch target is not part of this method body.");
				return target;
			case IlOperandKind.SwitchTargets:
				var targets = new List<Instruction>(mi.SwitchTargets.Count);
				foreach (var t in mi.SwitchTargets)
				{
					if (!map.TryGetValue(t, out var targetInstr))
						throw new InvalidOperationException("Switch target is not part of this method body.");
					targets.Add(targetInstr);
				}
				return targets.ToArray();
			case IlOperandKind.Local:
				if (mi.Local is null || mi.Local.Index < 0 || mi.Local.Index >= locals.Count)
					throw new InvalidOperationException("Local operand is not part of this method body.");
				return locals[mi.Local.Index];
			case IlOperandKind.Parameter:
				if (mi.ParameterIndex < 0 || mi.ParameterIndex >= method.Parameters.Count)
					throw new InvalidOperationException("Parameter operand is not valid for this method.");
				return method.Parameters[mi.ParameterIndex];
			default:
				return null;
		}
	}

	private static void RelaxShortBranches(CilBody body)
	{
		while (true)
		{
			body.UpdateInstructionOffsets();
			var changed = false;
			foreach (var instr in body.Instructions)
			{
				if (instr.OpCode?.Code is not { } code || !ShortToLong.TryGetValue(code, out var longCode))
					continue;
				if (instr.Operand is not Instruction target)
					continue;
				var after = (long)instr.Offset + instr.OpCode.Size + 1;
				var displ = (long)target.Offset - after;
				if (displ < sbyte.MinValue || displ > sbyte.MaxValue)
				{
					instr.OpCode = longCode.ToOpCode();
					changed = true;
				}
			}
			if (!changed)
				break;
		}
		body.UpdateInstructionOffsets();
	}

	// ---------------------------------------------------------------------
	// Apply
	// ---------------------------------------------------------------------

	public IlEditResult Apply(LoadedAssembly assembly, IlMethodBodyModel model)
	{
		if (assembly is null)
			return IlEditResult.Fail("No assembly is loaded.");
		if (model is null)
			return IlEditResult.Fail("No method body model was provided.");
		var beforeBytes = MetadataEditor.CaptureSnapshot(assembly);
		var beforeHadEdits = assembly.HasInMemoryEdits;
		var beforeDirty = assembly.IsDirty;
		var methodFullName = model.MethodSignature;
		if (!model.IsEditable && !(model.BodyKind == IlBodyKind.None && model.BodyKindExplicitlySet))
		{
			return IlEditResult.Fail(
				model.NotEditableReason ?? "This method has no editable CIL body.",
				Array.Empty<IlValidationIssue>(), model.MethodToken, methodFullName,
				beforeBytes, beforeHadEdits, beforeDirty);
		}
		var validation = Validate(model);
		if (validation.HasErrors)
		{
			var first = validation.Errors.First();
			var message = first.InstructionIndex >= 0
				? $"Instruction {first.InstructionIndex}: {first.Message}"
				: first.Message;
			return IlEditResult.Fail($"Method body validation failed: {message}", validation.Issues,
				model.MethodToken, methodFullName, beforeBytes, beforeHadEdits, beforeDirty);
		}
		try
		{
			using var clone = LoadClone(assembly, beforeBytes);
			var method = FindMethodByToken(clone, model.MethodToken) ??
				throw new InvalidOperationException($"Method token 0x{model.MethodToken:X8} was not found in the module.");
			PreserveOtherMethodMaxStacks(clone, method);
			switch (model.BodyKind)
			{
			case IlBodyKind.Cil:
			{
				// Body-less methods (abstract/PInvoke/internal etc.) get a real CIL body; also
				// allow replacing a native body with CIL.
				if (method.Body is not CilBody)
				{
					method.NativeBody = null;
					method.Body = null;
				}
				method.ImplAttributes = (method.ImplAttributes & ~MethodImplAttributes.CodeTypeMask) | MethodImplAttributes.IL;
				if (model.MaxStack == 0 && !model.KeepOldMaxStack)
				{
					var needed = ComputeRequiredMaxStack(model);
					model.MaxStack = (ushort)Math.Clamp(needed > 0 ? needed : 8, 0, ushort.MaxValue);
				}
				var body = BuildBody(clone, method, model);
				method.Body = body;
				break;
			}
			case IlBodyKind.Native:
			{
				if (model.NativeRva == 0)
					throw new InvalidOperationException("Native method body RVA must be non-zero.");
				method.Body = null;
				method.NativeBody = new dnlib.DotNet.Emit.NativeMethodBody((dnlib.PE.RVA)model.NativeRva);
				method.ImplAttributes = (method.ImplAttributes & ~MethodImplAttributes.CodeTypeMask) | MethodImplAttributes.Native;
				break;
			}
			case IlBodyKind.None:
				method.Body = null;
				method.ImplAttributes = (method.ImplAttributes & ~MethodImplAttributes.CodeTypeMask) | MethodImplAttributes.IL;
				break;
			default:
				throw new InvalidOperationException("Unknown method body kind.");
			}
			var bytes = SerializeModule(clone);
			assembly.ReplaceEditedModule(bytes);
			model.SourceModule = assembly.Module;
			model.BodyKind = model.BodyKind;
			if (model.BodyKind == IlBodyKind.Native)
				model.NotEditableReason = null;
			return IlEditResult.Ok(model.MethodToken, methodFullName, beforeBytes, bytes,
				beforeHadEdits, beforeDirty, validation.Issues);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlEditResult.Fail(FormatError(ex), validation.Issues, model.MethodToken,
				methodFullName, beforeBytes, beforeHadEdits, beforeDirty);
		}
	}

	public IlEditResult ApplyStub(LoadedAssembly assembly, int methodToken, IlStubKind kind = IlStubKind.Default)
	{
		if (assembly is null)
			return IlEditResult.Fail("No assembly is loaded.");
		var beforeBytes = MetadataEditor.CaptureSnapshot(assembly);
		var beforeHadEdits = assembly.HasInMemoryEdits;
		var beforeDirty = assembly.IsDirty;
		string? methodName = null;
		try
		{
			var liveMethod = FindMethodByToken(assembly.Module, methodToken);
			methodName = liveMethod is null ? $"0x{methodToken:X8}" : DisplayFormatter.FormatMethodSignature(liveMethod);
			if (liveMethod is null)
				return IlEditResult.Fail($"Method token 0x{methodToken:X8} was not found in the module.", null,
					methodToken, methodName, beforeBytes, beforeHadEdits, beforeDirty);
			if (liveMethod.Body is not CilBody)
			{
				var reason = GetBodyKind(liveMethod).Reason ?? "This method has no CIL body to replace.";
				return IlEditResult.Fail(reason, null, methodToken, methodName, beforeBytes, beforeHadEdits, beforeDirty);
			}
			using var clone = LoadClone(assembly, beforeBytes);
			var method = FindMethodByToken(clone, methodToken) ??
				throw new InvalidOperationException($"Method token 0x{methodToken:X8} was not found in the module.");
			if (method.Body is not CilBody)
				throw new InvalidOperationException("The method no longer has an editable CIL body.");
			PreserveOtherMethodMaxStacks(clone, method);
			method.Body = IlStubBuilder.Create(method, kind);
			var bytes = SerializeModule(clone);
			assembly.ReplaceEditedModule(bytes);
			return IlEditResult.Ok(methodToken, methodName, beforeBytes, bytes, beforeHadEdits, beforeDirty);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return IlEditResult.Fail(FormatError(ex), null, methodToken, methodName,
				beforeBytes, beforeHadEdits, beforeDirty);
		}
	}

	private static ModuleDefMD LoadClone(LoadedAssembly assembly, byte[] moduleBytes)
	{
		var creationOptions = new ModuleCreationOptions
		{
			Context = new ModuleContext(assembly.Module.Context.AssemblyResolver),
			TryToLoadPdbFromDisk = false,
		};
		return ModuleDefMD.Load(moduleBytes, creationOptions);
	}

	private static void PreserveOtherMethodMaxStacks(ModuleDef module, MethodDef target)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if (!ReferenceEquals(method, target) && method.Body is CilBody body)
					body.KeepOldMaxStack = true;
			}
		}
	}

	private static byte[] SerializeModule(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new InvalidOperationException("Edited module serialized to zero bytes.");
		return stream.ToArray();
	}

	private static string FormatError(Exception ex)
	{
		if (ex is InvalidOperationException or TypeNameParseException or ArgumentException)
			return ex.Message;
		if (ex is ModuleWriterException)
		{
			var firstLine = (ex.Message ?? "Metadata write failed.").Split('\n')[0].Trim();
			return "Metadata write failed: " + firstLine;
		}
		return $"Method body edit failed: {ex.Message}";
	}

	// ---------------------------------------------------------------------
	// Copy IL bytes
	// ---------------------------------------------------------------------

	/// <summary>
	/// Copies the raw IL instruction bytes (uppercase hex pairs, like baseline dnSpy's
	/// Copy IL Bytes command) for the selected instructions or the entire method body.
	/// Reads the module image at the method RVA when available and falls back to encoding the
	/// body instructions.
	/// </summary>
	public static IlBytesResult GetILBytes(LoadedAssembly assembly, int methodToken, IReadOnlyList<int>? instructionIndices = null)
	{
		if (assembly is null)
			return IlBytesResult.Fail("No assembly is loaded.");
		var method = FindMethodByToken(assembly.Module, methodToken);
		if (method is null)
			return IlBytesResult.Fail($"Method token 0x{methodToken:X8} was not found in the module.");
		if (method.Body is not CilBody body)
			return IlBytesResult.Fail("This method has no CIL body.");
		if (body.Instructions.Count == 0)
			return IlBytesResult.Fail("The method body has no instructions.");
		body.UpdateInstructionOffsets();
		var indices = instructionIndices is { Count: > 0 }
			? instructionIndices.ToList()
			: Enumerable.Range(0, body.Instructions.Count).ToList();
		foreach (var index in indices)
		{
			if (index < 0 || index >= body.Instructions.Count)
				return IlBytesResult.Fail($"Instruction index {index} is out of range (0..{body.Instructions.Count - 1}).");
		}

		var hex = new StringBuilder();
		var bytes = new List<byte>();
		var unknown = false;

		DataReader? reader = null;
		try
		{
			if (method.Module is ModuleDefMD md && md.Metadata?.PEImage is { } pe && method.RVA > 0)
				reader = pe.CreateReader(method.RVA + (uint)body.HeaderSize);
		}
		catch
		{
			reader = null;
		}

		foreach (var index in indices)
		{
			var instr = body.Instructions[index];
			var size = instr.GetSize();
			if (size <= 0)
				continue;
			var raw = new byte[size];
			var rawOk = false;
			if (reader is { } r)
			{
				try
				{
					r.Position = instr.Offset;
					if (instr.Offset + (uint)size <= r.Length)
					{
						for (var i = 0; i < size; i++)
							raw[i] = r.ReadByte();
						rawOk = true;
					}
				}
				catch
				{
					rawOk = false;
				}
			}
			if (rawOk)
			{
				foreach (var b in raw)
				{
					hex.Append(b.ToString("X2", CultureInfo.InvariantCulture));
					bytes.Add(b);
				}
				continue;
			}

			var encoded = IlInstructionEncoder.Encode(method.Module, instr);
			foreach (var item in encoded)
			{
				if (item < 0)
				{
					hex.Append("??");
					bytes.Add(0);
					unknown = true;
				}
				else
				{
					var b = (byte)item;
					hex.Append(b.ToString("X2", CultureInfo.InvariantCulture));
					bytes.Add(b);
				}
			}
		}
		return new IlBytesResult(true, null, hex.ToString(), bytes.ToArray(), unknown);
	}

	public static string GetILBytesHex(LoadedAssembly assembly, int methodToken, IReadOnlyList<int>? instructionIndices = null) =>
		GetILBytes(assembly, methodToken, instructionIndices).Hex;

	// ---------------------------------------------------------------------
	// Token / string candidates
	// ---------------------------------------------------------------------

	public static IReadOnlyList<IlTokenCandidate> EnumerateTokenCandidates(LoadedAssembly assembly, IlOperandKind kind)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var module = assembly.Module;
		var result = new List<IlTokenCandidate>();
		var seen = new HashSet<uint>();
		void Add(uint token, string display, string itemKind)
		{
			if (token == 0 || !seen.Add(token))
				return;
			result.Add(new IlTokenCandidate(token, display, itemKind));
		}

		if (kind is IlOperandKind.Field or IlOperandKind.Token)
		{
			foreach (var type in module.GetTypes())
			{
				foreach (var field in type.Fields)
					Add(field.MDToken.Raw, field.FullName, "FieldDef");
			}
			foreach (var mr in module.GetMemberRefs())
			{
				if (mr.FieldSig is not null)
					Add(mr.MDToken.Raw, mr.FullName, "MemberRef");
			}
		}
		if (kind is IlOperandKind.Method or IlOperandKind.Token)
		{
			foreach (var type in module.GetTypes())
			{
				foreach (var method in type.Methods)
					Add(method.MDToken.Raw, method.FullName, "MethodDef");
			}
			foreach (var mr in module.GetMemberRefs())
			{
				if (mr.MethodSig is not null)
					Add(mr.MDToken.Raw, mr.FullName, "MemberRef");
			}
			foreach (var token in EnumerateTableTokens(module, 0x2B))
			{
				try
				{
					var obj = module.ResolveToken(token);
					if (obj is IMethod method)
						Add(token, method.FullName ?? method.ToString() ?? "", "MethodSpec");
				}
				catch
				{
					// skip invalid row
				}
			}
		}
		if (kind is IlOperandKind.Type or IlOperandKind.Token)
		{
			foreach (var type in module.GetTypes())
				Add(type.MDToken.Raw, type.FullName, "TypeDef");
			foreach (var tr in module.GetTypeRefs())
				Add(tr.MDToken.Raw, tr.FullName, "TypeRef");
			foreach (var token in EnumerateTableTokens(module, 0x1B))
			{
				try
				{
					var obj = module.ResolveToken(token);
					if (obj is ITypeDefOrRef tdr)
						Add(token, tdr.FullName ?? tdr.ToString() ?? "", "TypeSpec");
				}
				catch
				{
					// skip invalid row
				}
			}
		}
		if (kind == IlOperandKind.MethodSig)
		{
			foreach (var token in EnumerateTableTokens(module, 0x11))
			{
				try
				{
					var obj = module.ResolveToken(token);
					var sig = obj is StandAloneSig sas ? sas.MethodSig ?? sas.Signature as MethodSig : null;
					if (sig is not null)
						Add(token, IlFormatter.FormatMethodSig(sig), "StandAloneSig");
				}
				catch
				{
					// skip invalid row
				}
			}
		}
		result.Sort((a, b) =>
		{
			var c = StringComparer.OrdinalIgnoreCase.Compare(a.Kind, b.Kind);
			return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Display, b.Display);
		});
		return result;
	}

	public static IReadOnlyList<IlUserStringCandidate> EnumerateUserStrings(LoadedAssembly assembly)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var result = new List<IlUserStringCandidate>();
		var seen = new HashSet<uint>();
		if (assembly.Module is ModuleDefMD md && md.Metadata?.USStream is { } us)
		{
			try
			{
				var reader = us.CreateReader();
				if (reader.Length > 0)
				{
					reader.Position = 1; // heap starts with a single zero byte
					while (reader.Position < reader.Length)
					{
						var entryOffset = (uint)reader.Position;
						var first = reader.ReadByte();
						uint length;
						if ((first & 0x80) == 0)
							length = (uint)first;
						else if ((first & 0xC0) == 0x80)
							length = (uint)(((first & 0x3F) << 8) | reader.ReadByte());
						else
							length = (uint)(((first & 0x1F) << 24) | (reader.ReadByte() << 16) | (reader.ReadByte() << 8) | reader.ReadByte());
						if (length == 0 || reader.Position + length > reader.Length)
							break;
						var bytes = new byte[length];
						for (var i = 0; i < bytes.Length; i++)
							bytes[i] = reader.ReadByte();
						var strLen = (int)length - 1;
						var value = strLen > 0 ? Encoding.Unicode.GetString(bytes, 0, strLen) : "";
						var token = 0x70000000u | entryOffset;
						if (seen.Add(token))
							result.Add(new IlUserStringCandidate(token, value, $"0x{token:X8}  {IlFormatter.QuoteString(value)}"));
					}
				}
			}
			catch
			{
				// fall through
			}
		}
		if (result.Count == 0)
		{
			// Fallback: collect string literals used by instructions across the module.
			foreach (var type in assembly.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					if (method.Body is not CilBody body)
						continue;
					foreach (var instr in body.Instructions)
					{
						if (instr.OpCode.Code == Code.Ldstr && instr.Operand is string s)
						{
							var token = 0x70000000u | (uint)(result.Count + 1);
							if (seen.Add(token))
								result.Add(new IlUserStringCandidate(token, s, $"0x{token:X8}  {IlFormatter.QuoteString(s)}"));
						}
					}
				}
			}
		}
		result.Sort((a, b) => StringComparer.Ordinal.Compare(a.Value, b.Value));
		return result;
	}

	private static IEnumerable<uint> EnumerateTableTokens(ModuleDef module, uint table)
	{
		// Table parameter is the metadata table byte (e.g. 0x1B TypeSpec, 0x2B MethodSpec, 0x11 StandAloneSig).
		if (module is not ModuleDefMD md)
			yield break;
		var tables = md.Metadata?.TablesStream;
		if (tables is null)
			yield break;
		var rows = table switch
		{
			0x1B => tables.TypeSpecTable.Rows,
			0x2B => tables.MethodSpecTable.Rows,
			0x11 => tables.StandAloneSigTable.Rows,
			_ => 0u,
		};
		for (uint rid = 1; rid <= rows; rid++)
			yield return (table << 24) | rid;
	}

	// ---------------------------------------------------------------------
	// Misc helpers
	// ---------------------------------------------------------------------

	public static MethodDef? FindMethodByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if ((int)method.MDToken.Raw == token)
					return method;
			}
		}
		return null;
	}

	public static bool TryGetMethodToken(AssemblyTreeNode? node, out int methodToken)
	{
		if (node is not null && node.Kind == AssemblyNodeKind.Method && node.Token != 0 &&
			node.MetadataObject is MethodDef method)
		{
			methodToken = (int)method.MDToken.Raw;
			return true;
		}
		methodToken = 0;
		return false;
	}
}

// -------------------------------------------------------------------------
// Stack analyzer (ported from baseline dnSpy.AsmEditor/MethodBody/CilStackAnalyzer.cs)
// -------------------------------------------------------------------------

internal enum IlStackIssueKind
{
	StackUnderflow,
	InconsistentStackDepth,
	UnreachableCode,
	MaxStackTooSmall,
}

internal readonly record struct IlStackIssue(IlStackIssueKind Kind, int InstructionIndex, string Message);

internal sealed class IlStackAnalysis
{
	public int[] Depths { get; }
	public int MaxStack { get; }
	public List<IlStackIssue> Issues { get; }

	public IlStackAnalysis(int[] depths, int maxStack, List<IlStackIssue> issues)
	{
		Depths = depths;
		MaxStack = maxStack;
		Issues = issues;
	}
}

internal static class IlStackAnalyzer
{
	public static IlStackAnalysis Analyze(IList<Instruction> instructions, IList<ExceptionHandler>? exceptionHandlers, bool methodHasReturnValue)
	{
		var count = instructions.Count;
		var depths = new int[count];
		Array.Fill(depths, -1);
		var issues = new List<IlStackIssue>();
		var indexOf = new Dictionary<Instruction, int>(ReferenceEqualityComparer.Instance);
		for (var i = 0; i < count; i++)
			indexOf[instructions[i]] = i;

		var maxStack = 0;
		var worklist = new Stack<(int Index, int Depth)>();
		var inconsistentReported = new HashSet<int>();

		void AddSuccessor(Instruction? target, int depth)
		{
			if (target is null)
				return;
			if (!indexOf.TryGetValue(target, out var index))
				return;
			if (depths[index] == -1)
			{
				depths[index] = depth;
				worklist.Push((index, depth));
			}
			else if (depths[index] != depth && inconsistentReported.Add(index))
			{
				issues.Add(new IlStackIssue(IlStackIssueKind.InconsistentStackDepth, index,
					$"The stack depth is {depths[index]} here, but {depth} was expected"));
			}
		}

		if (count > 0)
		{
			depths[0] = 0;
			worklist.Push((0, 0));
		}

		if (exceptionHandlers is not null)
		{
			foreach (var eh in exceptionHandlers)
			{
				switch (eh.HandlerType)
				{
					case ExceptionHandlerType.Catch:
					case ExceptionHandlerType.Filter:
						AddSuccessor(eh.HandlerStart, 1);
						AddSuccessor(eh.FilterStart, 1);
						break;
					case ExceptionHandlerType.Finally:
					case ExceptionHandlerType.Fault:
						AddSuccessor(eh.HandlerStart, 0);
						break;
				}
			}
		}

		while (worklist.Count > 0)
		{
			var (index, depth) = worklist.Pop();
			var instr = instructions[index];
			instr.CalculateStackUsage(methodHasReturnValue, out var pushes, out var pops);

			if (depth > maxStack)
				maxStack = depth;

			int depthAfter;
			if (pops == -1)
			{
				depthAfter = 0;
			}
			else if (depth < pops)
			{
				issues.Add(new IlStackIssue(IlStackIssueKind.StackUnderflow, index,
					$"The stack contains {depth} value(s), but the instruction pops {pops} value(s)"));
				depthAfter = 0;
			}
			else
			{
				depthAfter = depth - pops + pushes;
			}

			if (depthAfter > maxStack)
				maxStack = depthAfter;

			var successorDepth = pops == -1 ? 0 : depthAfter;
			var hasFallThrough = true;
			switch (instr.OpCode.FlowControl)
			{
				case FlowControl.Branch:
					AddSuccessor(instr.Operand as Instruction, successorDepth);
					hasFallThrough = false;
					break;
				case FlowControl.Cond_Branch:
					AddSuccessor(instr.Operand as Instruction, successorDepth);
					break;
				case FlowControl.Return:
				case FlowControl.Throw:
					hasFallThrough = false;
					break;
				case FlowControl.Call:
					if (instr.OpCode.Code == Code.Jmp)
						hasFallThrough = false;
					break;
			}
			if (instr.OpCode.Code == Code.Switch && instr.Operand is IList<Instruction> targets)
			{
				foreach (var target in targets)
					AddSuccessor(target, successorDepth);
			}
			if (hasFallThrough && index + 1 < count)
				AddSuccessor(instructions[index + 1], successorDepth);
		}

		for (var i = 0; i < count; i++)
		{
			if (depths[i] == -1)
				issues.Add(new IlStackIssue(IlStackIssueKind.UnreachableCode, i, "This instruction can never be reached"));
		}
		return new IlStackAnalysis(depths, maxStack, issues);
	}

	public static IEnumerable<IlStackIssue> CheckMaxStack(IlStackAnalysis analysis, int maxStack)
	{
		if (analysis.MaxStack > maxStack)
		{
			yield return new IlStackIssue(IlStackIssueKind.MaxStackTooSmall, -1,
				$"The max stack is {maxStack}, but the method body needs {analysis.MaxStack}");
		}
	}
}

// -------------------------------------------------------------------------
// Instruction byte encoder fallback (ported from baseline dnSpy.Decompiler.IL.InstructionUtils)
// -------------------------------------------------------------------------

internal static class IlInstructionEncoder
{
	public static List<short> Encode(ModuleDef module, Instruction instr)
	{
		var bytes = new List<short>(16);
		var code = instr.OpCode.Code;
		if ((uint)code <= 0xFF)
			bytes.Add((byte)code);
		else if (((uint)code >> 8) == 0xFE)
		{
			bytes.Add((byte)((uint)code >> 8));
			bytes.Add(unchecked((byte)code));
		}
		else if (code == Code.UNKNOWN1)
			bytes.Add(-1);
		else if (code == Code.UNKNOWN2)
		{
			bytes.Add(-1);
			bytes.Add(-1);
		}
		else
			throw new InvalidOperationException();

		AddOperand(bytes, module, instr.Offset + (uint)instr.OpCode.Size, instr.OpCode, instr.Operand);
		return bytes;
	}

	private static void AddUnknownInt16(List<short> l) { l.Add(-1); l.Add(-1); }
	private static void AddUnknownInt32(List<short> l) { l.Add(-1); l.Add(-1); l.Add(-1); l.Add(-1); }
	private static void AddUnknownInt64(List<short> l) { AddUnknownInt32(l); AddUnknownInt32(l); }

	private static void AddInt16(List<short> l, short val)
	{
		l.Add(unchecked((byte)val));
		l.Add(unchecked((byte)(val >> 8)));
	}

	private static void AddInt32(List<short> l, int val)
	{
		l.Add(unchecked((byte)val));
		l.Add(unchecked((byte)(val >> 8)));
		l.Add(unchecked((byte)(val >> 16)));
		l.Add(unchecked((byte)(val >> 24)));
	}

	private static void AddInt64(List<short> l, long val)
	{
		l.Add(unchecked((byte)val));
		l.Add(unchecked((byte)(val >> 8)));
		l.Add(unchecked((byte)(val >> 16)));
		l.Add(unchecked((byte)(val >> 24)));
		l.Add(unchecked((byte)(val >> 32)));
		l.Add(unchecked((byte)(val >> 40)));
		l.Add(unchecked((byte)(val >> 48)));
		l.Add(unchecked((byte)(val >> 56)));
	}

	private static void AddToken(List<short> l, ModuleDef module, uint token)
	{
		if (token == 0 || Resolve(module, token) is null)
			AddUnknownInt32(l);
		else
			AddInt32(l, unchecked((int)token));
	}

	private static object? Resolve(ModuleDef module, uint token)
	{
		try
		{
			return module.ResolveToken(token);
		}
		catch
		{
			return null;
		}
	}

	private static void AddOperand(List<short> l, ModuleDef module, uint offset, OpCode opCode, object? operand)
	{
		switch (opCode.OperandType)
		{
			case OperandType.InlineBrTarget:
				if (operand is Instruction target)
					AddInt32(l, unchecked((int)target.Offset - (int)(offset + 4)));
				else
					AddUnknownInt32(l);
				break;
			case OperandType.InlineField:
			case OperandType.InlineMethod:
			case OperandType.InlineTok:
			case OperandType.InlineType:
				AddToken(l, module, operand is ITokenOperand tok ? tok.MDToken.Raw : 0);
				break;
			case OperandType.InlineSig:
				AddToken(l, module, operand is MethodSig msig ? msig.OriginalToken : operand is IMDTokenProvider p ? p.MDToken.Raw : 0);
				break;
			case OperandType.InlineString:
				// Match baseline ModifiedInstructionBytesReader: the #US token is not retained by dnlib.
				AddUnknownInt32(l);
				break;
			case OperandType.InlineI:
				if (operand is int i)
					AddInt32(l, i);
				else
					AddUnknownInt32(l);
				break;
			case OperandType.InlineI8:
				if (operand is long i8)
					AddInt64(l, i8);
				else
					AddUnknownInt64(l);
				break;
			case OperandType.InlineR:
				if (operand is double d)
				{
					foreach (var b in BitConverter.GetBytes(d))
						l.Add(b);
				}
				else
					AddUnknownInt64(l);
				break;
			case OperandType.ShortInlineR:
				if (operand is float f)
				{
					foreach (var b in BitConverter.GetBytes(f))
						l.Add(b);
				}
				else
					AddUnknownInt32(l);
				break;
			case OperandType.InlineSwitch:
				if (operand is IList<Instruction> targets)
				{
					var after = offset + 4 + (uint)targets.Count * 4;
					AddInt32(l, targets.Count);
					foreach (var t in targets)
					{
						if (t is null)
							AddUnknownInt32(l);
						else
							AddInt32(l, unchecked((int)t.Offset - (int)after));
					}
				}
				else
				{
					AddUnknownInt32(l);
				}
				break;
			case OperandType.InlineVar:
				if (operand is IVariable var && var.Index >= ushort.MinValue && var.Index <= ushort.MaxValue)
					AddInt16(l, unchecked((short)var.Index));
				else
					AddUnknownInt16(l);
				break;
			case OperandType.ShortInlineVar:
				if (operand is IVariable svar && svar.Index >= byte.MinValue && svar.Index <= byte.MaxValue)
					l.Add((byte)svar.Index);
				else
					l.Add(-1);
				break;
			case OperandType.ShortInlineBrTarget:
				if (operand is Instruction st)
				{
					var displ = unchecked((int)st.Offset - (int)(offset + 1));
					if (displ >= sbyte.MinValue && displ <= sbyte.MaxValue)
						l.Add((short)(displ & 0xFF));
					else
						l.Add(-1);
				}
				else
					l.Add(-1);
				break;
			case OperandType.ShortInlineI:
				if (operand is sbyte sb)
					l.Add((short)(sb & 0xFF));
				else if (operand is byte b)
					l.Add(b);
				else
					l.Add(-1);
				break;
			case OperandType.InlineNone:
			case OperandType.InlinePhi:
				break;
			default:
				throw new InvalidOperationException();
		}
	}
}

// -------------------------------------------------------------------------
// Default stub body builder (ported from baseline dnSpy.AsmEditor/MethodBody/DefaultCilBodyBuilder.cs)
// -------------------------------------------------------------------------

internal static class IlStubBuilder
{
	public static CilBody Create(MethodDef methodDef, IlStubKind kind)
	{
		var body = kind switch
		{
			IlStubKind.Default => CreateDefaultCilMethodBody(methodDef),
			IlStubKind.ReturnDefault => CreateReturnDefaultBody(methodDef),
			IlStubKind.ReturnTrue => CreateSimpleBody(OpCodes.Ldc_I4_1),
			IlStubKind.ReturnFalse => CreateSimpleBody(OpCodes.Ldc_I4_0),
			IlStubKind.ReturnNull => CreateSimpleBody(OpCodes.Ldnull),
			IlStubKind.ThrowNull => CreateThrowNullBody(),
			_ => CreateDefaultCilMethodBody(methodDef),
		};
		body.UpdateInstructionOffsets();
		var returnsValue = methodDef.ReturnType is not null &&
			methodDef.ReturnType.RemovePinnedAndModifiers().ElementType != ElementType.Void;
		try
		{
			var analysis = IlStackAnalyzer.Analyze(body.Instructions, body.ExceptionHandlers, returnsValue);
			body.MaxStack = (ushort)Math.Min(analysis.MaxStack, ushort.MaxValue);
		}
		catch
		{
			body.MaxStack = 8;
		}
		body.KeepOldMaxStack = false;
		return body;
	}

	private static CilBody CreateSimpleBody(OpCode pushOpCode)
	{
		var body = new CilBody();
		body.Instructions.Add(Instruction.Create(pushOpCode));
		body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		return body;
	}

	private static CilBody CreateThrowNullBody()
	{
		var body = new CilBody();
		body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
		body.Instructions.Add(Instruction.Create(OpCodes.Throw));
		return body;
	}

	private static CilBody CreateReturnDefaultBody(MethodDef methodDef)
	{
		var body = new CilBody();
		var builder = new Builder(methodDef, body);
		builder.PushDefaultValue(methodDef.ReturnType, false);
		body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		return body;
	}

	private static CilBody CreateDefaultCilMethodBody(MethodDef methodDef)
	{
		var body = new CilBody();
		var builder = new Builder(methodDef, body);
		if (methodDef.IsInstanceConstructor)
		{
			if (!methodDef.DeclaringType.IsValueType)
			{
				var baseCtor = builder.GetBaseConstructorForEmptyBody();
				if (baseCtor is not null)
				{
					var methodSig = methodDef.DeclaringType.BaseType is null
						? baseCtor.MethodSig
						: GetMethodBaseSig(methodDef.DeclaringType.BaseType, baseCtor.MethodSig);
					body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
					if (methodSig is not null)
					{
						foreach (var methodSigParam in methodSig.Params)
							builder.PushDefaultValue(methodSigParam, false);
					}
					var callTarget = baseCtor.Module == methodDef.Module
						? (IMethod)baseCtor
						: new Importer(methodDef.Module, ImporterOptions.TryToUseDefs).Import(baseCtor);
					body.Instructions.Add(Instruction.Create(OpCodes.Call, callTarget));
				}
			}
			else if (!methodDef.DeclaringType.IsEnum)
			{
				foreach (var field in methodDef.DeclaringType.Fields)
				{
					if (field.IsStatic || field.IsLiteral)
						continue;
					var useLdflda = AcceptsAddressOnStack(field.FieldType);
					body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
					if (useLdflda)
						body.Instructions.Add(Instruction.Create(OpCodes.Ldflda, field));
					builder.PushDefaultValue(field.FieldType, useLdflda);
					if (!useLdflda)
						body.Instructions.Add(Instruction.Create(OpCodes.Stfld, field));
				}
			}
		}

		foreach (var parameter in methodDef.Parameters)
		{
			if (!parameter.HasParamDef || !parameter.ParamDef.IsOut)
				continue;
			var unwrapped = UnwrapFirstByRef(parameter.Type);
			body.Instructions.Add(GetLdarg(parameter));
			builder.PushDefaultValue(unwrapped, true);
			if (!AcceptsAddressOnStack(unwrapped))
				body.Instructions.Add(CreateAddressStore(unwrapped));
		}

		builder.PushDefaultValue(methodDef.ReturnType, false);
		body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		return body;
	}

	private sealed class Builder
	{
		private readonly MethodDef methodDef;
		private readonly CilBody body;

		public Builder(MethodDef methodDef, CilBody body)
		{
			this.methodDef = methodDef;
			this.body = body;
		}

		public void PushDefaultValue(TypeSig? type, bool addressOnStack, bool pushAsRef = false)
		{
			if (type is null)
				return;
			switch (type.ElementType)
			{
				case ElementType.Void:
					return;
				case ElementType.Boolean:
				case ElementType.Char:
				case ElementType.I1:
				case ElementType.U1:
				case ElementType.I2:
				case ElementType.U2:
				case ElementType.I4:
				case ElementType.U4:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
					break;
				case ElementType.I8:
				case ElementType.U8:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I8, 0L));
					break;
				case ElementType.R4:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldc_R4, 0F));
					break;
				case ElementType.R8:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldc_R8, 0D));
					break;
				case ElementType.String:
				case ElementType.Class:
				case ElementType.Array:
				case ElementType.Object:
				case ElementType.SZArray:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
					break;
				case ElementType.Ptr:
				case ElementType.FnPtr:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
					body.Instructions.Add(Instruction.Create(OpCodes.Conv_U));
					break;
				case ElementType.ValueType:
					var resolved = TryResolveType(type);
					if (resolved is { IsEnum: true })
					{
						PushDefaultValue(resolved.GetEnumUnderlyingType(), addressOnStack, pushAsRef);
						return;
					}
					PushValueTypeDefault(type, addressOnStack, pushAsRef);
					break;
				case ElementType.Var:
				case ElementType.TypedByRef:
				case ElementType.I:
				case ElementType.U:
				case ElementType.MVar:
					PushValueTypeDefault(type, addressOnStack, pushAsRef);
					break;
				case ElementType.GenericInst:
					var genericInst = (GenericInstSig)type;
					if (genericInst.GenericType.RemovePinnedAndModifiers() is ClassSig)
					{
						body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
						break;
					}
					PushValueTypeDefault(type, addressOnStack, pushAsRef);
					break;
				case ElementType.ByRef:
					PushDefaultValue(type.Next, addressOnStack, true);
					return;
				case ElementType.CModOpt:
				case ElementType.CModReqd:
					PushDefaultValue(type.Next, addressOnStack, pushAsRef);
					return;
				default:
					body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
					break;
			}
			if (pushAsRef)
			{
				var local = new Local(type);
				body.Variables.Add(local);
				body.Instructions.Add(Instruction.Create(OpCodes.Stloc, local));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldloca, local));
			}
		}

		private void PushValueTypeDefault(TypeSig type, bool addressOnStack, bool pushAsRef)
		{
			var tdr = TryToTypeDefOrRef(type);
			if (addressOnStack && !pushAsRef)
			{
				if (tdr is not null)
					body.Instructions.Add(Instruction.Create(OpCodes.Initobj, tdr));
				return;
			}
			var local = new Local(type);
			body.Variables.Add(local);
			body.Instructions.Add(Instruction.Create(OpCodes.Ldloca, local));
			if (tdr is not null)
				body.Instructions.Add(Instruction.Create(OpCodes.Initobj, tdr));
			body.Instructions.Add(Instruction.Create(pushAsRef ? OpCodes.Ldloca : OpCodes.Ldloc, local));
		}

		private static ITypeDefOrRef? TryToTypeDefOrRef(TypeSig type)
		{
			try
			{
				return type.ToTypeDefOrRef();
			}
			catch
			{
				return null;
			}
		}

		private static TypeDef? TryResolveType(TypeSig type)
		{
			try
			{
				return ((ValueTypeSig)type).TypeDefOrRef.ResolveTypeDef();
			}
			catch
			{
				return null;
			}
		}

		public MethodDef? GetBaseConstructorForEmptyBody()
		{
			var baseTypeRef = methodDef.DeclaringType.BaseType;
			if (baseTypeRef is null)
				return null;
			var baseType = baseTypeRef.ResolveTypeDef();
			return baseType is null ? null : GetAccessibleConstructorForEmptyBody(baseType, methodDef.DeclaringType);
		}

		private static MethodDef? GetAccessibleConstructorForEmptyBody(TypeDef baseType, TypeDef type)
		{
			var list = new List<MethodDef>(baseType.FindConstructors());
			if (list.Count == 0)
				return null;
			var isAssem = baseType.Module.Assembly == type.Module.Assembly ||
				(type.Module.Assembly is not null && baseType.Module.Assembly is not null && type.Module.Assembly.IsFriendAssemblyOf(baseType.Module.Assembly));
			list.Sort((a, b) =>
			{
				var c = GetAccessForEmptyBody(a, isAssem) - GetAccessForEmptyBody(b, isAssem);
				if (c != 0)
					return c;
				c = GetParamTypeOrderForEmptyBody(a) - GetParamTypeOrderForEmptyBody(b);
				if (c != 0)
					return c;
				return a.Parameters.Count - b.Parameters.Count;
			});
			return list[0];
		}

		private static int GetParamTypeOrderForEmptyBody(MethodDef m) =>
			m.MethodSig is not null && m.MethodSig.Params.Any(a => a.RemovePinnedAndModifiers() is ByRefSig) ? 1 : 0;

		private static int GetAccessForEmptyBody(MethodDef m, bool isAssem) => m.Access switch
		{
			MethodAttributes.Public => 0,
			MethodAttributes.FamORAssem => 0,
			MethodAttributes.Family => 0,
			MethodAttributes.Assembly => isAssem ? 0 : 1,
			MethodAttributes.FamANDAssem => isAssem ? 0 : 1,
			MethodAttributes.Private => 2,
			MethodAttributes.PrivateScope => 3,
			_ => 3,
		};
	}

	private static TypeSig UnwrapFirstByRef(TypeSig sig)
	{
		sig = sig.RemovePinnedAndModifiers();
		return sig is ByRefSig byRef ? byRef.Next : sig;
	}

	private static bool AcceptsAddressOnStack(TypeSig type)
	{
		while (true)
		{
			switch (type.ElementType)
			{
				case ElementType.GenericInst:
					var genericInst = (GenericInstSig)type;
					if (genericInst.GenericType.RemovePinnedAndModifiers() is ClassSig)
						return false;
					goto case ElementType.ValueType;
				case ElementType.ValueType:
					var resolved = ((ValueTypeSig)type).TypeDefOrRef.ResolveTypeDef();
					if (resolved is not null && resolved.IsEnum)
					{
						type = resolved.GetEnumUnderlyingType();
						continue;
					}
					goto case ElementType.Var;
				case ElementType.Var:
				case ElementType.TypedByRef:
				case ElementType.I:
				case ElementType.U:
				case ElementType.MVar:
					return true;
				case ElementType.CModOpt:
				case ElementType.CModReqd:
					type = type.Next;
					continue;
				default:
					return false;
			}
		}
	}

	private static Instruction GetLdarg(Parameter parameter)
	{
		if (parameter.Index == 0)
			return Instruction.Create(OpCodes.Ldarg_0);
		if (parameter.Index == 1)
			return Instruction.Create(OpCodes.Ldarg_1);
		if (parameter.Index == 2)
			return Instruction.Create(OpCodes.Ldarg_2);
		if (parameter.Index == 3)
			return Instruction.Create(OpCodes.Ldarg_3);
		if (byte.MinValue <= parameter.Index && parameter.Index <= byte.MaxValue)
			return Instruction.Create(OpCodes.Ldarg_S, parameter);
		return Instruction.Create(OpCodes.Ldarg, parameter);
	}

	private static Instruction CreateAddressStore(TypeSig sig)
	{
		switch (sig.RemovePinnedAndModifiers().ElementType)
		{
			case ElementType.Boolean:
			case ElementType.I1:
			case ElementType.U1:
				return Instruction.Create(OpCodes.Stind_I1);
			case ElementType.Char:
			case ElementType.I2:
			case ElementType.U2:
				return Instruction.Create(OpCodes.Stind_I2);
			case ElementType.I4:
			case ElementType.U4:
				return Instruction.Create(OpCodes.Stind_I4);
			case ElementType.I8:
			case ElementType.U8:
				return Instruction.Create(OpCodes.Stind_I8);
			case ElementType.R4:
				return Instruction.Create(OpCodes.Stind_R4);
			case ElementType.R8:
				return Instruction.Create(OpCodes.Stind_R8);
			case ElementType.String:
			case ElementType.Class:
			case ElementType.Array:
			case ElementType.Object:
			case ElementType.SZArray:
				return Instruction.Create(OpCodes.Stind_Ref);
			case ElementType.I:
			case ElementType.U:
				return Instruction.Create(OpCodes.Stind_I);
			case ElementType.Ptr:
			case ElementType.ByRef:
			case ElementType.ValueType:
			case ElementType.Var:
			case ElementType.TypedByRef:
			case ElementType.FnPtr:
			case ElementType.MVar:
				return Instruction.Create(OpCodes.Stobj, sig.ToTypeDefOrRef());
			case ElementType.GenericInst:
				var genericInst = (GenericInstSig)sig;
				if (genericInst.GenericType.RemovePinnedAndModifiers() is ClassSig)
					return Instruction.Create(OpCodes.Stind_Ref);
				return Instruction.Create(OpCodes.Stobj, sig.ToTypeDefOrRef());
			default:
				return Instruction.Create(OpCodes.Nop);
		}
	}

	private static MethodBaseSig GetMethodBaseSig(ITypeDefOrRef type, MethodBaseSig msig)
	{
		IList<TypeSig>? typeGenArgs = null;
		if (type is TypeSpec ts)
		{
			var genSig = ts.TypeSig.ToGenericInstSig();
			if (genSig is not null)
				typeGenArgs = genSig.GenericArguments;
		}
		if (typeGenArgs is null)
			return msig;
		return GenericArgumentResolver.Resolve(msig, typeGenArgs, null) ?? msig;
	}
}
