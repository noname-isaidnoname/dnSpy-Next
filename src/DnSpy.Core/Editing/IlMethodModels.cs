using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>Kind of method body stored in a metadata method definition.</summary>
public enum IlBodyKind
{
	None,
	Cil,
	Native,
}

/// <summary>Editable operand category derived from <see cref="OpCode.OperandType"/>.</summary>
public enum IlOperandKind
{
	None,
	SByte,
	Byte,
	Int32,
	Int64,
	Single,
	Double,
	String,
	Field,
	Method,
	Token,
	Type,
	MethodSig,
	BranchTarget,
	SwitchTargets,
	Local,
	Parameter,
}

public enum IlIssueSeverity
{
	Error,
	Warning,
}

public enum IlIssueKind
{
	Syntax,
	Operand,
	BranchTarget,
	SwitchTarget,
	Local,
	LocalType,
	ExceptionHandler,
	StackUnderflow,
	InconsistentStackDepth,
	UnreachableCode,
	MaxStackTooSmall,
	Module,
}

/// <summary>A problem found while validating an editable method body.</summary>
public sealed record IlValidationIssue(
	IlIssueSeverity Severity,
	IlIssueKind Kind,
	string Message,
	int InstructionIndex = -1)
{
	public bool IsError => Severity == IlIssueSeverity.Error;
}

public sealed class IlValidationResult
{
	public IlValidationResult(IReadOnlyList<IlValidationIssue> issues) => Issues = issues;

	public IReadOnlyList<IlValidationIssue> Issues { get; }
	public IEnumerable<IlValidationIssue> Errors => Issues.Where(i => i.IsError);
	public IEnumerable<IlValidationIssue> Warnings => Issues.Where(i => !i.IsError);
	public bool HasErrors => Issues.Any(i => i.IsError);
	public bool HasIssues => Issues.Count > 0;

	public static IlValidationResult Empty { get; } = new(Array.Empty<IlValidationIssue>());
}

/// <summary>Parameter descriptor used by argument operand editors.</summary>
public sealed class IlParameterInfo
{
	public int Index { get; init; }
	public string Name { get; init; } = "";
	public string TypeText { get; init; } = "";
	public bool IsThis { get; init; }

	public string Display
	{
		get
		{
			if (IsThis)
				return $"this ({Index})";
			var name = string.IsNullOrEmpty(Name) ? $"A_{Index}" : Name;
			return $"{name} ({Index})";
		}
	}

	public override string ToString() => Display;
}

/// <summary>Editable local variable.</summary>
public sealed class IlLocalModel
{
	internal IlMethodBodyModel? Owner;

	public int Index { get; internal set; } = -1;
	public string TypeText { get; set; } = "int";
	public string Name { get; set; } = "";
	public bool IsPinned { get; set; }
	public bool DebuggerHidden { get; set; }

	/// <summary>Original signature decoded from the module, used to preserve compiler-generated
	/// type names that cannot be represented as C#-style text.</summary>
	internal TypeSig? OriginalTypeSig { get; set; }
	internal string? OriginalTypeText { get; set; }

	public string DisplayName
	{
		get
		{
			var name = string.IsNullOrEmpty(Name) ? $"V_{Index}" : Name;
			return $"{name} ({Index})";
		}
	}

	public override string ToString() => DisplayName;
}

/// <summary>Editable CIL instruction. Branch and switch targets are instruction references so
/// insertion/removal/renumbering keeps them valid.</summary>
public sealed class IlInstructionModel
{
	internal IlMethodBodyModel? Owner;

	private OpCode _opCode = OpCodes.Nop;

	/// <summary>Opcode. Assigning updates <see cref="OperandKind"/> and preserves operands when
	/// the operand category is unchanged.</summary>
	public OpCode OpCode
	{
		get => _opCode;
		set => SetOpCode(value);
	}

	public IlOperandKind OperandKind { get; private set; } = IlOperandKind.None;

	public sbyte SByteValue { get; set; }
	public byte ByteValue { get; set; }
	public int Int32Value { get; set; }
	public long Int64Value { get; set; }
	public float SingleValue { get; set; }
	public double DoubleValue { get; set; }
	public string StringValue { get; set; } = "";

	/// <summary>Metadata token for InlineField/InlineMethod/InlineTok/InlineType/InlineSig.</summary>
	public uint MetadataToken { get; set; }

	public IlInstructionModel? BranchTarget { get; set; }
	public List<IlInstructionModel> SwitchTargets { get; } = new();
	public IlLocalModel? Local { get; set; }
	public int ParameterIndex { get; set; }

	public int Index { get; internal set; } = -1;
	public uint Offset { get; internal set; }
	public int StackDepth { get; internal set; } = -1;
	public string? Label { get; internal set; }

	public bool IsRemoved => Index < 0;

	/// <summary>Convenience accessor for numeric/unsigned display and editing.</summary>
	public uint UInt32Value
	{
		get => unchecked((uint)Int32Value);
		set => Int32Value = unchecked((int)value);
	}

	public int BranchTargetIndex
	{
		get => BranchTarget?.Index ?? -1;
		set => BranchTarget = value >= 0 ? Owner?.GetInstruction(value) : null;
	}

	public int LocalIndex
	{
		get => Local?.Index ?? -1;
		set => Local = value >= 0 && Owner is not null && value < Owner.Locals.Count ? Owner.Locals[value] : null;
	}

	public int[] GetSwitchTargetIndices() => SwitchTargets.Select(t => t.Index).ToArray();

	public void SetSwitchTargets(params int[] indices)
	{
		SwitchTargets.Clear();
		if (Owner is null || indices is null)
			return;
		foreach (var index in indices)
		{
			if (index >= 0 && index < Owner.Instructions.Count)
				SwitchTargets.Add(Owner.Instructions[index]);
		}
	}

	public uint GetInstructionSize()
	{
		var opCode = _opCode ?? OpCodes.Nop;
		var size = (uint)opCode.Size;
		switch (opCode.OperandType)
		{
			case OperandType.InlineBrTarget:
			case OperandType.InlineField:
			case OperandType.InlineI:
			case OperandType.InlineMethod:
			case OperandType.InlineSig:
			case OperandType.InlineString:
			case OperandType.InlineTok:
			case OperandType.InlineType:
			case OperandType.ShortInlineR:
				return size + 4;
			case OperandType.InlineI8:
			case OperandType.InlineR:
				return size + 8;
			case OperandType.InlineNone:
			case OperandType.InlinePhi:
			default:
				return size;
			case OperandType.InlineSwitch:
				return size + 4 + (uint)SwitchTargets.Count * 4;
			case OperandType.InlineVar:
				return size + 2;
			case OperandType.ShortInlineBrTarget:
			case OperandType.ShortInlineI:
			case OperandType.ShortInlineVar:
				return size + 1;
		}
	}

	public static IlOperandKind GetOperandKind(Code code)
	{
		var opCode = code.ToOpCode();
		switch (opCode.OperandType)
		{
			case OperandType.InlineBrTarget:
			case OperandType.ShortInlineBrTarget:
				return IlOperandKind.BranchTarget;
			case OperandType.InlineField:
				return IlOperandKind.Field;
			case OperandType.InlineI:
				return IlOperandKind.Int32;
			case OperandType.InlineI8:
				return IlOperandKind.Int64;
			case OperandType.InlineMethod:
				return IlOperandKind.Method;
			case OperandType.InlineNone:
			case OperandType.InlinePhi:
				return IlOperandKind.None;
			case OperandType.InlineR:
				return IlOperandKind.Double;
			case OperandType.InlineSig:
				return IlOperandKind.MethodSig;
			case OperandType.InlineString:
				return IlOperandKind.String;
			case OperandType.InlineSwitch:
				return IlOperandKind.SwitchTargets;
			case OperandType.InlineTok:
				return IlOperandKind.Token;
			case OperandType.InlineType:
				return IlOperandKind.Type;
			case OperandType.ShortInlineR:
				return IlOperandKind.Single;
			case OperandType.ShortInlineI:
				return code == Code.Ldc_I4_S ? IlOperandKind.SByte : IlOperandKind.Byte;
			case OperandType.InlineVar:
			case OperandType.ShortInlineVar:
				return code switch
				{
					Code.Ldloc or Code.Ldloc_S or Code.Ldloca or Code.Ldloca_S or Code.Stloc or Code.Stloc_S => IlOperandKind.Local,
					Code.Ldarg or Code.Ldarg_S or Code.Ldarga or Code.Ldarga_S or Code.Starg or Code.Starg_S => IlOperandKind.Parameter,
					_ => IlOperandKind.None,
				};
			default:
				return IlOperandKind.None;
		}
	}

	public void SetOpCode(OpCode code)
	{
		if (code is null)
			throw new ArgumentNullException(nameof(code));
		var newKind = GetOperandKind(code.Code);
		var oldKind = OperandKind;
		if (ReferenceEquals(_opCode, code) && newKind == oldKind)
			return;
		_opCode = code;
		if (newKind == oldKind)
			return;
		OperandKind = newKind;
		ConvertOperand(oldKind, newKind);
	}

	private void ConvertOperand(IlOperandKind oldKind, IlOperandKind newKind)
	{
		// Preserve values between compatible numeric / integer representations where possible.
		long? integer = oldKind switch
		{
			IlOperandKind.SByte => SByteValue,
			IlOperandKind.Byte => ByteValue,
			IlOperandKind.Int32 => Int32Value,
			IlOperandKind.Int64 => Int64Value,
			_ => null,
		};
		double? floating = oldKind switch
		{
			IlOperandKind.Single => SingleValue,
			IlOperandKind.Double => DoubleValue,
			_ => null,
		};
		switch (newKind)
		{
			case IlOperandKind.SByte:
				SByteValue = integer is { } i1 && i1 >= sbyte.MinValue && i1 <= sbyte.MaxValue ? (sbyte)i1 : (sbyte)0;
				break;
			case IlOperandKind.Byte:
				ByteValue = integer is { } i2 && i2 >= byte.MinValue && i2 <= byte.MaxValue ? (byte)i2 : (byte)0;
				break;
			case IlOperandKind.Int32:
				if (oldKind == IlOperandKind.Byte)
					Int32Value = ByteValue;
				else if (oldKind == IlOperandKind.SByte)
					Int32Value = SByteValue;
				else if (oldKind != IlOperandKind.Int32 && integer is { } i3)
					Int32Value = unchecked((int)i3);
				else if (oldKind != IlOperandKind.Int32)
					Int32Value = 0;
				break;
			case IlOperandKind.Int64:
				Int64Value = integer ?? 0;
				break;
			case IlOperandKind.Single:
				SingleValue = oldKind == IlOperandKind.Double ? (float)(floating ?? 0) : (float)(floating ?? 0);
				break;
			case IlOperandKind.Double:
				DoubleValue = floating ?? 0;
				break;
			case IlOperandKind.String:
				break;
			case IlOperandKind.Field:
			case IlOperandKind.Method:
			case IlOperandKind.Token:
			case IlOperandKind.Type:
			case IlOperandKind.MethodSig:
				MetadataToken = 0;
				break;
			case IlOperandKind.BranchTarget:
				BranchTarget = null;
				SwitchTargets.Clear();
				break;
			case IlOperandKind.SwitchTargets:
				SwitchTargets.Clear();
				if (oldKind == IlOperandKind.BranchTarget && BranchTarget is not null)
					SwitchTargets.Add(BranchTarget);
				BranchTarget = null;
				break;
			case IlOperandKind.Local:
				Local = Owner?.Locals.FirstOrDefault();
				break;
			case IlOperandKind.Parameter:
				ParameterIndex = 0;
				break;
			case IlOperandKind.None:
				BranchTarget = null;
				SwitchTargets.Clear();
				break;
		}
	}

	public IlInstructionModel Clone(IlMethodBodyModel newOwner)
	{
		var clone = new IlInstructionModel
		{
			Owner = newOwner,
			_opCode = _opCode,
			OperandKind = OperandKind,
			SByteValue = SByteValue,
			ByteValue = ByteValue,
			Int32Value = Int32Value,
			Int64Value = Int64Value,
			SingleValue = SingleValue,
			DoubleValue = DoubleValue,
			StringValue = StringValue,
			MetadataToken = MetadataToken,
			ParameterIndex = ParameterIndex,
			Index = Index,
			Offset = Offset,
			StackDepth = StackDepth,
			Label = Label,
		};
		return clone;
	}

	public override string ToString()
	{
		var opName = _opCode?.Name ?? "?";
		var operand = OperandKind switch
		{
			IlOperandKind.None => "",
			IlOperandKind.SByte => SByteValue.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Byte => ByteValue.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Int32 => Int32Value.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Int64 => Int64Value.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Single => SingleValue.ToString("R", CultureInfo.InvariantCulture),
			IlOperandKind.Double => DoubleValue.ToString("R", CultureInfo.InvariantCulture),
			IlOperandKind.String => IlFormatter.QuoteString(StringValue),
			IlOperandKind.Field or IlOperandKind.Method or IlOperandKind.Token or IlOperandKind.Type or IlOperandKind.MethodSig =>
				$"0x{MetadataToken:X8}",
			IlOperandKind.BranchTarget => BranchTarget?.Label ?? (BranchTarget is null ? "null" : $"#{BranchTarget.Index}"),
			IlOperandKind.SwitchTargets => "[" + string.Join(", ", SwitchTargets.Select(t => t.Label ?? $"#{t.Index}")) + "]",
			IlOperandKind.Local => Local?.DisplayName ?? "null",
			IlOperandKind.Parameter => $"A_{ParameterIndex}",
			_ => "",
		};
		return string.IsNullOrEmpty(operand) ? opName : $"{opName} {operand}";
	}
}

internal static class IlOperandKindExtensions
{
	public static bool Metadata(this IlOperandKind kind) =>
		kind is IlOperandKind.Field or IlOperandKind.Method or IlOperandKind.Token or IlOperandKind.Type or IlOperandKind.MethodSig;
}

/// <summary>Editable exception handler clause. Endpoints are instruction references (-1/null index
/// means end-of-body for TryEnd/HandlerEnd).</summary>
public sealed class IlExceptionHandlerModel
{
	internal IlMethodBodyModel? Owner;

	public IlInstructionModel? TryStart { get; set; }
	public IlInstructionModel? TryEnd { get; set; }
	public IlInstructionModel? FilterStart { get; set; }
	public IlInstructionModel? HandlerStart { get; set; }
	public IlInstructionModel? HandlerEnd { get; set; }
	public ExceptionHandlerType HandlerType { get; set; } = ExceptionHandlerType.Catch;
	public string CatchTypeText { get; set; } = "System.Exception";

	public int TryStartIndex { get => TryStart?.Index ?? -1; set => TryStart = Resolve(value); }
	public int TryEndIndex { get => TryEnd?.Index ?? -1; set => TryEnd = Resolve(value); }
	public int FilterStartIndex { get => FilterStart?.Index ?? -1; set => FilterStart = Resolve(value); }
	public int HandlerStartIndex { get => HandlerStart?.Index ?? -1; set => HandlerStart = Resolve(value); }
	public int HandlerEndIndex { get => HandlerEnd?.Index ?? -1; set => HandlerEnd = Resolve(value); }

	private IlInstructionModel? Resolve(int index) => index >= 0 ? Owner?.GetInstruction(index) : null;

	public IlExceptionHandlerModel Clone(IlMethodBodyModel newOwner) => new()
	{
		Owner = newOwner,
		HandlerType = HandlerType,
		CatchTypeText = CatchTypeText,
	};
}

/// <summary>Editable CIL method body model decoded from a dnlib <see cref="CilBody"/>.</summary>
public sealed class IlMethodBodyModel
{
	public ModuleDef? SourceModule { get; set; }

	public int MethodToken { get; init; }
	public string DeclaringTypeName { get; init; } = "";
	public string MethodName { get; init; } = "";
	public string MethodSignature { get; init; } = "";
	public string ReturnTypeText { get; init; } = "";
	public string CodeTypeText { get; set; } = "IL";
	private IlBodyKind _bodyKind = IlBodyKind.Cil;
	/// <summary>True when the user explicitly switched <see cref="BodyKind"/> (allows applying a
	/// None body removal to a method that originally had a CIL/Native body).</summary>
	public bool BodyKindExplicitlySet { get; set; }
	/// <summary>Body kind. Changing it to CIL or Native makes a body-less method editable (clears the
	/// original non-editable reason).</summary>
	public IlBodyKind BodyKind
	{
		get => _bodyKind;
		set
		{
			if (_bodyKind == value)
				return;
			_bodyKind = value;
			BodyKindExplicitlySet = true;
			if (value is IlBodyKind.Cil or IlBodyKind.Native)
				NotEditableReason = null;
		}
	}
	public string? NotEditableReason { get; set; }
	public bool IsEditable => BodyKind switch
	{
		IlBodyKind.Cil => NotEditableReason is null,
		IlBodyKind.Native => NotEditableReason is null,
		_ => false,
	};
	/// <summary>True when the body kind is None or an empty CIL body can be attached.</summary>
	public bool CanCreateCilBody => BodyKind == IlBodyKind.None;
	public bool ReturnsValue { get; init; }

	public IReadOnlyList<IlParameterInfo> Parameters { get; internal set; } = Array.Empty<IlParameterInfo>();
	public List<IlLocalModel> Locals { get; } = new();
	public List<IlInstructionModel> Instructions { get; } = new();
	public List<IlExceptionHandlerModel> ExceptionHandlers { get; } = new();

	public bool KeepOldMaxStack { get; set; }
	public bool InitLocals { get; set; }
	public bool OptimizeMacros { get; set; }
	public bool AutoRelaxBranches { get; set; } = true;
	public ushort MaxStack { get; set; }
	public ushort HeaderSize { get; set; }
	public uint LocalVarSigTok { get; set; }
	public uint HeaderRva { get; set; }
	public ulong HeaderFileOffset { get; set; }
	public uint Rva { get; set; }
	public ulong FileOffset { get; set; }
	/// <summary>RVA of an existing or newly created <see cref="dnlib.DotNet.Emit.NativeMethodBody"/>.</summary>
	public uint NativeRva { get; set; }
	public uint MethodBodySize { get; private set; }

	public string HeaderDisplay
	{
		get
		{
			var sig = string.IsNullOrEmpty(MethodSignature) ? MethodName : MethodSignature;
			return $"{sig} @0x{MethodToken:X8}";
		}
	}

	public IlInstructionModel? GetInstruction(int index) =>
		index >= 0 && index < Instructions.Count ? Instructions[index] : null;

	public int IndexOf(IlInstructionModel? instruction) =>
		instruction is null ? -1 : Instructions.IndexOf(instruction);

	public bool ContainsInstruction(IlInstructionModel? instruction) =>
		instruction is not null && Instructions.Contains(instruction);

	/// <summary>Recomputes indexes, offsets, branch labels and total body size.</summary>
	public void Renumber()
	{
		for (var i = 0; i < Locals.Count; i++)
		{
			Locals[i].Owner = this;
			Locals[i].Index = i;
		}
		uint offset = 0;
		for (var i = 0; i < Instructions.Count; i++)
		{
			var instr = Instructions[i];
			instr.Owner = this;
			instr.Index = i;
			instr.Offset = offset;
			offset += instr.GetInstructionSize();
		}
		MethodBodySize = offset;

		var targets = new HashSet<IlInstructionModel>();
		foreach (var instr in Instructions)
		{
			switch (instr.OperandKind)
			{
				case IlOperandKind.BranchTarget:
					if (instr.BranchTarget is { } target && Instructions.Contains(target))
						targets.Add(target);
					break;
				case IlOperandKind.SwitchTargets:
					foreach (var t in instr.SwitchTargets)
						if (Instructions.Contains(t))
							targets.Add(t);
					break;
			}
		}
		foreach (var eh in ExceptionHandlers)
		{
			eh.Owner = this;
			AddTarget(targets, eh.TryStart);
			AddTarget(targets, eh.TryEnd);
			AddTarget(targets, eh.FilterStart);
			AddTarget(targets, eh.HandlerStart);
			AddTarget(targets, eh.HandlerEnd);
		}
		var labels = new Dictionary<IlInstructionModel, string>();
		foreach (var target in targets.OrderBy(t => t.Offset))
			labels[target] = $"IL_{target.Offset:X4}";
		foreach (var instr in Instructions)
			instr.Label = labels.TryGetValue(instr, out var label) ? label : null;
	}

	private static void AddTarget(HashSet<IlInstructionModel> targets, IlInstructionModel? instr)
	{
		if (instr is not null)
			targets.Add(instr);
	}

	public IlInstructionModel InsertInstruction(int index, OpCode? opCode = null)
	{
		index = Math.Clamp(index, 0, Instructions.Count);
		var instr = new IlInstructionModel { Owner = this };
		instr.SetOpCode(opCode ?? OpCodes.Nop);
		Instructions.Insert(index, instr);
		Renumber();
		return instr;
	}

	public IlInstructionModel AddInstruction(OpCode? opCode = null) => InsertInstruction(Instructions.Count, opCode);

	/// <summary>Inserts a copy of the instruction at <paramref name="index"/> directly after it.</summary>
	public IlInstructionModel DuplicateInstruction(int index)
	{
		if (index < 0 || index >= Instructions.Count)
			throw new ArgumentOutOfRangeException(nameof(index));
		var source = Instructions[index];
		var copy = new IlInstructionModel
		{
			Owner = this,
			SByteValue = source.SByteValue,
			ByteValue = source.ByteValue,
			Int32Value = source.Int32Value,
			Int64Value = source.Int64Value,
			SingleValue = source.SingleValue,
			DoubleValue = source.DoubleValue,
			StringValue = source.StringValue,
			MetadataToken = source.MetadataToken,
			BranchTarget = source.BranchTarget,
			Local = source.Local,
			ParameterIndex = source.ParameterIndex,
		};
		copy.SetOpCode(source.OpCode);
		// SetOpCode may reset operands when changing kind from default Nop; restore them afterwards.
		copy.SByteValue = source.SByteValue;
		copy.ByteValue = source.ByteValue;
		copy.Int32Value = source.Int32Value;
		copy.Int64Value = source.Int64Value;
		copy.SingleValue = source.SingleValue;
		copy.DoubleValue = source.DoubleValue;
		copy.StringValue = source.StringValue;
		copy.MetadataToken = source.MetadataToken;
		copy.BranchTarget = source.BranchTarget;
		copy.SwitchTargets.Clear();
		copy.SwitchTargets.AddRange(source.SwitchTargets);
		copy.Local = source.Local;
		copy.ParameterIndex = source.ParameterIndex;
		Instructions.Insert(index + 1, copy);
		Renumber();
		return copy;
	}

	public bool RemoveInstruction(IlInstructionModel instruction)
	{
		if (!Instructions.Remove(instruction))
			return false;
		instruction.Index = -1;
		Renumber();
		return true;
	}

	public bool RemoveInstructionAt(int index)
	{
		if (index < 0 || index >= Instructions.Count)
			return false;
		return RemoveInstruction(Instructions[index]);
	}

	public bool MoveInstruction(int from, int to)
	{
		if (from < 0 || from >= Instructions.Count || to < 0 || to >= Instructions.Count || from == to)
			return false;
		var instr = Instructions[from];
		Instructions.RemoveAt(from);
		Instructions.Insert(to, instr);
		Renumber();
		return true;
	}

	public IlLocalModel AddLocal(string typeText = "int", string name = "")
	{
		var local = new IlLocalModel { Owner = this, TypeText = typeText, Name = name };
		Locals.Add(local);
		Renumber();
		return local;
	}

	public bool RemoveLocal(IlLocalModel local)
	{
		if (!Locals.Remove(local))
			return false;
		local.Index = -1;
		Renumber();
		return true;
	}

	public IlExceptionHandlerModel AddExceptionHandler()
	{
		var eh = new IlExceptionHandlerModel { Owner = this };
		ExceptionHandlers.Add(eh);
		Renumber();
		return eh;
	}

	public bool RemoveExceptionHandler(IlExceptionHandlerModel handler)
	{
		if (!ExceptionHandlers.Remove(handler))
			return false;
		Renumber();
		return true;
	}

	/// <summary>Expands short instruction/branch macros to their long forms (Simplify All).</summary>
	public void SimplifyAll()
	{
		foreach (var instr in Instructions)
		{
			var code = instr.OpCode.Code;
			OpCode? replacement = code switch
			{
				Code.Beq_S => OpCodes.Beq,
				Code.Bge_S => OpCodes.Bge,
				Code.Bge_Un_S => OpCodes.Bge_Un,
				Code.Bgt_S => OpCodes.Bgt,
				Code.Bgt_Un_S => OpCodes.Bgt_Un,
				Code.Ble_S => OpCodes.Ble,
				Code.Ble_Un_S => OpCodes.Ble_Un,
				Code.Blt_S => OpCodes.Blt,
				Code.Blt_Un_S => OpCodes.Blt_Un,
				Code.Bne_Un_S => OpCodes.Bne_Un,
				Code.Br_S => OpCodes.Br,
				Code.Brfalse_S => OpCodes.Brfalse,
				Code.Brtrue_S => OpCodes.Brtrue,
				Code.Leave_S => OpCodes.Leave,
				Code.Ldarg_S => OpCodes.Ldarg,
				Code.Ldarga_S => OpCodes.Ldarga,
				Code.Ldloc_S => OpCodes.Ldloc,
				Code.Ldloca_S => OpCodes.Ldloca,
				Code.Starg_S => OpCodes.Starg,
				Code.Stloc_S => OpCodes.Stloc,
				_ => null,
			};
			if (replacement is not null)
			{
				instr.SetOpCode(replacement);
				continue;
			}
			switch (code)
			{
			case Code.Ldarg_0: case Code.Ldarg_1: case Code.Ldarg_2: case Code.Ldarg_3:
				instr.SetOpCode(OpCodes.Ldarg);
				instr.ParameterIndex = code - Code.Ldarg_0;
				break;
			case Code.Ldc_I4_0: case Code.Ldc_I4_1: case Code.Ldc_I4_2: case Code.Ldc_I4_3:
			case Code.Ldc_I4_4: case Code.Ldc_I4_5: case Code.Ldc_I4_6: case Code.Ldc_I4_7:
			case Code.Ldc_I4_8:
				instr.SetOpCode(OpCodes.Ldc_I4);
				instr.Int32Value = code - Code.Ldc_I4_0;
				break;
			case Code.Ldc_I4_M1:
				instr.SetOpCode(OpCodes.Ldc_I4);
				instr.Int32Value = -1;
				break;
			case Code.Ldc_I4_S:
			{
				var v = instr.SByteValue;
				instr.SetOpCode(OpCodes.Ldc_I4);
				instr.Int32Value = v;
				break;
			}
			case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3:
			{
				var idx = code - Code.Ldloc_0;
				instr.SetOpCode(OpCodes.Ldloc);
				instr.Local = idx < Locals.Count ? Locals[idx] : null;
				break;
			}
			case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3:
			{
				var idx = code - Code.Stloc_0;
				instr.SetOpCode(OpCodes.Stloc);
				instr.Local = idx < Locals.Count ? Locals[idx] : null;
				break;
			}
			}
		}
		Renumber();
	}

	/// <summary>Contracts instructions/branches to their short macro forms when legal (Optimize All).</summary>
	public void OptimizeAll()
	{
		foreach (var instr in Instructions)
		{
			switch (instr.OpCode.Code)
			{
			case Code.Ldarg:
			case Code.Ldarg_S:
			{
				var idx = instr.ParameterIndex;
				if (idx is >= 0 and <= 3)
					instr.SetOpCode(idx switch { 0 => OpCodes.Ldarg_0, 1 => OpCodes.Ldarg_1, 2 => OpCodes.Ldarg_2, _ => OpCodes.Ldarg_3 });
				else if (idx is >= byte.MinValue and <= byte.MaxValue)
					instr.SetOpCode(OpCodes.Ldarg_S);
				break;
			}
			case Code.Ldarga:
				if (instr.ParameterIndex is >= byte.MinValue and <= byte.MaxValue)
					instr.SetOpCode(OpCodes.Ldarga_S);
				break;
			case Code.Starg:
				if (instr.ParameterIndex is >= byte.MinValue and <= byte.MaxValue)
					instr.SetOpCode(OpCodes.Starg_S);
				break;
			case Code.Ldc_I4:
			case Code.Ldc_I4_S:
			{
				var v = instr.OpCode.Code == Code.Ldc_I4 ? instr.Int32Value : instr.SByteValue;
				if (v is >= -1 and <= 8)
				{
					instr.SetOpCode(v switch
					{
						-1 => OpCodes.Ldc_I4_M1,
						0 => OpCodes.Ldc_I4_0,
						1 => OpCodes.Ldc_I4_1,
						2 => OpCodes.Ldc_I4_2,
						3 => OpCodes.Ldc_I4_3,
						4 => OpCodes.Ldc_I4_4,
						5 => OpCodes.Ldc_I4_5,
						6 => OpCodes.Ldc_I4_6,
						7 => OpCodes.Ldc_I4_7,
						_ => OpCodes.Ldc_I4_8,
					});
				}
				else if (v is >= sbyte.MinValue and <= sbyte.MaxValue)
				{
					instr.SetOpCode(OpCodes.Ldc_I4_S);
					instr.SByteValue = (sbyte)v;
				}
				break;
			}
			case Code.Ldloc:
			case Code.Ldloc_S:
			{
				var idx = instr.Local?.Index ?? -1;
				if (idx is >= 0 and <= 3 && instr.Local is not null)
					instr.SetOpCode(idx switch { 0 => OpCodes.Ldloc_0, 1 => OpCodes.Ldloc_1, 2 => OpCodes.Ldloc_2, _ => OpCodes.Ldloc_3 });
				else if (idx is >= byte.MinValue and <= byte.MaxValue && instr.Local is not null)
					instr.SetOpCode(OpCodes.Ldloc_S);
				break;
			}
			case Code.Ldloca:
				if (instr.Local is not null && instr.Local.Index is >= byte.MinValue and <= byte.MaxValue)
					instr.SetOpCode(OpCodes.Ldloca_S);
				break;
			case Code.Stloc:
			case Code.Stloc_S:
			{
				var idx = instr.Local?.Index ?? -1;
				if (idx is >= 0 and <= 3 && instr.Local is not null)
					instr.SetOpCode(idx switch { 0 => OpCodes.Stloc_0, 1 => OpCodes.Stloc_1, 2 => OpCodes.Stloc_2, _ => OpCodes.Stloc_3 });
				else if (idx is >= byte.MinValue and <= byte.MaxValue && instr.Local is not null)
					instr.SetOpCode(OpCodes.Stloc_S);
				break;
			}
			}
		}
		// Tighten long branches to short forms while targets stay in range; repeat because
		// shrinking one branch can bring another target into range.
		while (true)
		{
			Renumber();
			var changed = false;
			foreach (var instr in Instructions)
			{
				OpCode? shortCode = instr.OpCode.Code switch
				{
					Code.Beq => OpCodes.Beq_S,
					Code.Bge => OpCodes.Bge_S,
					Code.Bge_Un => OpCodes.Bge_Un_S,
					Code.Bgt => OpCodes.Bgt_S,
					Code.Bgt_Un => OpCodes.Bgt_Un_S,
					Code.Ble => OpCodes.Ble_S,
					Code.Ble_Un => OpCodes.Ble_Un_S,
					Code.Blt => OpCodes.Blt_S,
					Code.Blt_Un => OpCodes.Blt_Un_S,
					Code.Bne_Un => OpCodes.Bne_Un_S,
					Code.Br => OpCodes.Br_S,
					Code.Brfalse => OpCodes.Brfalse_S,
					Code.Brtrue => OpCodes.Brtrue_S,
					Code.Leave => OpCodes.Leave_S,
					_ => null,
				};
				if (shortCode is null || instr.BranchTarget is not { } target)
					continue;
				var afterShort = (long)instr.Offset + shortCode.Size + 1;
				var displ = (long)target.Offset - afterShort;
				if (displ >= sbyte.MinValue && displ <= sbyte.MaxValue)
				{
					instr.SetOpCode(shortCode);
					changed = true;
				}
			}
			if (!changed)
				break;
		}
		Renumber();
	}

	public IlMethodBodyModel Clone()
	{
		var clone = new IlMethodBodyModel
		{
			SourceModule = SourceModule,
			MethodToken = MethodToken,
			DeclaringTypeName = DeclaringTypeName,
			MethodName = MethodName,
			MethodSignature = MethodSignature,
			ReturnTypeText = ReturnTypeText,
			CodeTypeText = CodeTypeText,
			BodyKind = BodyKind,
			BodyKindExplicitlySet = BodyKindExplicitlySet,
			NotEditableReason = NotEditableReason,
			ReturnsValue = ReturnsValue,
			Parameters = Parameters,
			KeepOldMaxStack = KeepOldMaxStack,
			InitLocals = InitLocals,
			OptimizeMacros = OptimizeMacros,
			AutoRelaxBranches = AutoRelaxBranches,
			MaxStack = MaxStack,
			HeaderSize = HeaderSize,
			LocalVarSigTok = LocalVarSigTok,
			HeaderRva = HeaderRva,
			HeaderFileOffset = HeaderFileOffset,
			Rva = Rva,
			FileOffset = FileOffset,
			NativeRva = NativeRva,
		};
		var localMap = new Dictionary<IlLocalModel, IlLocalModel>();
		foreach (var local in Locals)
		{
			var l = new IlLocalModel
			{
				Owner = clone,
				Index = local.Index,
				TypeText = local.TypeText,
				Name = local.Name,
				IsPinned = local.IsPinned,
				DebuggerHidden = local.DebuggerHidden,
				OriginalTypeSig = local.OriginalTypeSig,
				OriginalTypeText = local.OriginalTypeText,
			};
			localMap[local] = l;
			clone.Locals.Add(l);
		}
		var instrMap = new Dictionary<IlInstructionModel, IlInstructionModel>();
		foreach (var instr in Instructions)
		{
			var c = instr.Clone(clone);
			instrMap[instr] = c;
			clone.Instructions.Add(c);
		}
		// Map any target references that point to removed instructions to detached clones so
		// validation still reports them as removed.
		IlInstructionModel MapInstruction(IlInstructionModel? instr)
		{
			if (instr is null)
				return null!;
			if (instrMap.TryGetValue(instr, out var mapped))
				return mapped;
			var detached = instr.Clone(clone);
			detached.Index = -1;
			instrMap[instr] = detached;
			return detached;
		}
		IlLocalModel? MapLocal(IlLocalModel? local)
		{
			if (local is null)
				return null;
			if (localMap.TryGetValue(local, out var mapped))
				return mapped;
			var detached = new IlLocalModel
			{
				Owner = clone,
				Index = -1,
				TypeText = local.TypeText,
				Name = local.Name,
				IsPinned = local.IsPinned,
				DebuggerHidden = local.DebuggerHidden,
				OriginalTypeSig = local.OriginalTypeSig,
				OriginalTypeText = local.OriginalTypeText,
			};
			localMap[local] = detached;
			return detached;
		}
		foreach (var instr in Instructions)
		{
			var c = instrMap[instr];
			if (instr.OperandKind == IlOperandKind.BranchTarget && instr.BranchTarget is not null)
				c.BranchTarget = MapInstruction(instr.BranchTarget);
			foreach (var t in instr.SwitchTargets)
				c.SwitchTargets.Add(MapInstruction(t));
			if (instr.OperandKind == IlOperandKind.Local)
				c.Local = MapLocal(instr.Local);
		}
		foreach (var eh in ExceptionHandlers)
		{
			var c = eh.Clone(clone);
			c.TryStart = MapInstructionOrNull(eh.TryStart, instrMap, clone);
			c.TryEnd = MapInstructionOrNull(eh.TryEnd, instrMap, clone);
			c.FilterStart = MapInstructionOrNull(eh.FilterStart, instrMap, clone);
			c.HandlerStart = MapInstructionOrNull(eh.HandlerStart, instrMap, clone);
			c.HandlerEnd = MapInstructionOrNull(eh.HandlerEnd, instrMap, clone);
			clone.ExceptionHandlers.Add(c);
		}
		clone.Renumber();
		return clone;
	}

	private static IlInstructionModel? MapInstructionOrNull(
		IlInstructionModel? instr,
		Dictionary<IlInstructionModel, IlInstructionModel> map,
		IlMethodBodyModel owner)
	{
		if (instr is null)
			return null;
		if (map.TryGetValue(instr, out var mapped))
			return mapped;
		var detached = instr.Clone(owner);
		detached.Index = -1;
		map[instr] = detached;
		return detached;
	}
}

/// <summary>Formatting helpers shared by the editor dialog and diagnostics.</summary>
public static class IlFormatter
{
	public static string QuoteString(string? value)
	{
		var s = value ?? "";
		var sb = new StringBuilder(s.Length + 2);
		sb.Append('"');
		foreach (var ch in s)
		{
			switch (ch)
			{
				case '\\': sb.Append("\\\\"); break;
				case '"': sb.Append("\\\""); break;
				case '\r': sb.Append("\\r"); break;
				case '\n': sb.Append("\\n"); break;
				case '\t': sb.Append("\\t"); break;
				default:
					if (char.IsControl(ch))
						sb.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
					else
						sb.Append(ch);
					break;
			}
		}
		sb.Append('"');
		return sb.ToString();
	}

	public static string FormatOperand(IlMethodBodyModel body, IlInstructionModel instr)
	{
		switch (instr.OperandKind)
		{
			case IlOperandKind.None:
				return "";
			case IlOperandKind.SByte:
				return instr.SByteValue.ToString(CultureInfo.InvariantCulture);
			case IlOperandKind.Byte:
				return instr.ByteValue.ToString(CultureInfo.InvariantCulture);
			case IlOperandKind.Int32:
				return instr.Int32Value.ToString(CultureInfo.InvariantCulture);
			case IlOperandKind.Int64:
				return instr.Int64Value.ToString(CultureInfo.InvariantCulture);
			case IlOperandKind.Single:
				return instr.SingleValue.ToString("R", CultureInfo.InvariantCulture);
			case IlOperandKind.Double:
				return instr.DoubleValue.ToString("R", CultureInfo.InvariantCulture);
			case IlOperandKind.String:
				return QuoteString(instr.StringValue);
			case IlOperandKind.Field:
			case IlOperandKind.Method:
			case IlOperandKind.Token:
			case IlOperandKind.Type:
			case IlOperandKind.MethodSig:
				return FormatTokenOperand(body.SourceModule, instr.OperandKind, instr.MetadataToken);
			case IlOperandKind.BranchTarget:
				if (instr.BranchTarget is null)
					return "null";
				return instr.BranchTarget.Index < 0
					? "IL_removed"
					: instr.BranchTarget.Label ?? $"IL_{instr.BranchTarget.Offset:X4}";
			case IlOperandKind.SwitchTargets:
				if (instr.SwitchTargets.Count == 0)
					return "[]";
				return "[" + string.Join(", ", instr.SwitchTargets.Select(t =>
					t.Index < 0 ? "IL_removed" : t.Label ?? $"IL_{t.Offset:X4}")) + "]";
			case IlOperandKind.Local:
				return instr.Local is null ? "null" : instr.Local.DisplayName;
			case IlOperandKind.Parameter:
				if (body.Parameters.Count > instr.ParameterIndex && instr.ParameterIndex >= 0)
					return body.Parameters[instr.ParameterIndex].Display;
				return $"A_{instr.ParameterIndex}";
			default:
				return "";
		}
	}

	public static string FormatInstruction(IlMethodBodyModel body, IlInstructionModel instr)
	{
		var operand = FormatOperand(body, instr);
		var opName = instr.OpCode?.Name ?? "?";
		return string.IsNullOrEmpty(operand) ? opName : $"{opName} {operand}";
	}

	public static string FormatTokenOperand(ModuleDef? module, IlOperandKind kind, uint token)
	{
		if (token == 0)
			return "null";
		if (module is not null)
		{
			try
			{
				var obj = module.ResolveToken(token);
				if (obj is not null)
				{
					if (obj is StandAloneSig sas)
						return FormatMethodSig(sas.MethodSig ?? sas.Signature as MethodSig) + $" /* 0x{token:X8} */";
					if (obj is IMethod method)
						return (method.FullName ?? method.ToString() ?? "") + $" /* 0x{token:X8} */";
					if (obj is IField field)
						return (field.FullName ?? field.ToString() ?? "") + $" /* 0x{token:X8} */";
					if (obj is ITypeDefOrRef tdr)
						return (tdr.FullName ?? tdr.ToString() ?? "") + $" /* 0x{token:X8} */";
					if (obj is IMDTokenProvider provider)
						return $"{provider} /* 0x{token:X8} */";
				}
			}
			catch
			{
				// Fall through and display the raw token.
			}
		}
		return $"0x{token:X8}";
	}

	public static string FormatMethodSig(MethodSig? sig)
	{
		if (sig is null)
			return "?";
		var sb = new StringBuilder();
		sb.Append(DisplayFormatter.FormatType(sig.RetType));
		sb.Append(" (");
		for (var i = 0; i < sig.Params.Count; i++)
		{
			if (i > 0)
				sb.Append(", ");
			sb.Append(DisplayFormatter.FormatType(sig.Params[i]));
		}
		sb.Append(')');
		return sb.ToString();
	}
}
