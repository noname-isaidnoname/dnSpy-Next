using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

public sealed partial class IlMethodEditor
{
	private readonly struct InstructionPushPopInfo
	{
		public int PopCount { get; }
		public bool Pushes { get; }
		public TypeSig? PushType { get; }

		public InstructionPushPopInfo(int pops)
		{
			PopCount = pops;
			Pushes = false;
			PushType = null;
		}

		public InstructionPushPopInfo(int pops, TypeSig? pushType)
		{
			PopCount = pops;
			Pushes = true;
			PushType = pushType;
		}
	}

	/// <summary>
	/// Removes instructions by replacing each with the necessary pop instructions (keeping the
	/// stack balanced) and pushes a default value when the removed instruction pushed one.
	/// Ported from dnSpy.AsmEditor CilBodyVM.RemoveInstructionAndAddPops/GetInstructionPops.
	/// </summary>
	public static int RemoveInstructionsAndAddPops(IlMethodBodyModel body, IEnumerable<IlInstructionModel> instructions)
	{
		ArgumentNullException.ThrowIfNull(body);
		ArgumentNullException.ThrowIfNull(instructions);
		var module = body.SourceModule ?? throw new InvalidOperationException("The method body has no source module.");
		var selected = instructions
			.Where(i => i is not null && body.Instructions.Contains(i))
			.Distinct()
			.OrderByDescending(i => i.Index)
			.ToList();
		var changed = 0;
		foreach (var instr in selected)
		{
			var info = GetInstructionPops(module, body, instr);
			if (info is null)
				continue;
			var popCount = info.Value.PopCount;
			var origCode = instr.OpCode.Code;
			if (origCode == Code.Callvirt && instr.Index >= 1 && body.Instructions[instr.Index - 1].OpCode.Code == Code.Constrained)
				body.Instructions[instr.Index - 1].SetOpCode(OpCodes.Nop);
			var index = instr.Index + 1;
			if (popCount == 0)
			{
				instr.SetOpCode(OpCodes.Nop);
			}
			else
			{
				instr.SetOpCode(OpCodes.Pop);
				while (--popCount > 0)
					body.InsertInstruction(index++, OpCodes.Pop);
			}
			if (info.Value.Pushes)
				AddPushDefaultValue(module, body, 0, ref index, info.Value.PushType);
			changed++;
		}
		if (changed > 0)
			body.Renumber();
		return changed;
	}

	/// <summary>Returns true when <paramref name="instr"/> can be removed and replaced with pops.</summary>
	public static bool CanRemoveInstructionAndAddPops(IlMethodBodyModel body, IlInstructionModel instr)
	{
		if (body is null || instr is null)
			return false;
		var module = body.SourceModule;
		return module is not null && GetInstructionPops(module, body, instr) is not null;
	}

	private static InstructionPushPopInfo? GetInstructionPops(ModuleDef module, IlMethodBodyModel body, IlInstructionModel instr)
	{
		var code = instr.OpCode.Code;
		if (code == Code.Pop || code == Code.Nop)
			return null;
		try
		{
			if (code is Code.Call or Code.Callvirt or Code.Calli or Code.Newobj)
			{
				var sig = GetMethodSig(module, instr);
				if (sig is null)
					return null;
				int paramCount = sig.Params.Count + (sig.ParamsAfterSentinel?.Count ?? 0);
				bool hasThis = (sig.CallingConvention & CallingConvention.HasThis) != 0 || code == Code.Newobj;
				int popCount = paramCount + (hasThis ? 1 : 0);
				if (code == Code.Newobj)
				{
					var ctor = ResolveMethodOperand(module, instr);
					return new InstructionPushPopInfo(popCount, ctor?.DeclaringType?.ToTypeSig());
				}
				var retType = sig.RetType;
				if (retType is null || retType.RemovePinnedAndModifiers().GetElementType() == ElementType.Void)
					return new InstructionPushPopInfo(popCount);
				return new InstructionPushPopInfo(popCount, retType);
			}
			var temp = new Instruction(instr.OpCode, null);
			temp.CalculateStackUsage(body.ReturnsValue, out var pushes, out var pops);
			if (pops < 0)
				return null;
			if (pushes != 0)
				return null;
			return new InstructionPushPopInfo(pops);
		}
		catch
		{
			return null;
		}
	}

	private static MethodBaseSig? GetMethodSig(ModuleDef module, IlInstructionModel instr)
	{
		if (instr.MetadataToken == 0)
			return null;
		try
		{
			return module.ResolveToken((int)instr.MetadataToken) switch
			{
				MethodDef md => md.MethodSig,
				MemberRef mr => ResolveMethodSig(mr.DeclaringType, mr.MethodSig, null),
				MethodSpec ms => ResolveMethodSpecSig(ms),
				StandAloneSig sas => sas.MethodSig ?? sas.Signature as MethodSig,
				_ => null,
			};
		}
		catch
		{
			return null;
		}
	}

	private static MethodBaseSig? ResolveMethodSpecSig(MethodSpec ms)
	{
		MethodBaseSig? baseSig = ms.Method switch
		{
			MethodDef md => md.MethodSig,
			MemberRef mr => ResolveMethodSig(mr.DeclaringType, mr.MethodSig, null),
			_ => null,
		};
		var methodGenArgs = ms.GenericInstMethodSig?.GenericArguments;
		return ResolveMethodSig(ms.DeclaringType, baseSig, methodGenArgs);
	}

	private static MethodBaseSig? ResolveMethodSig(ITypeDefOrRef? type, MethodBaseSig? msig, IList<TypeSig>? methodGenArgs)
	{
		if (msig is null)
			return null;
		IList<TypeSig>? typeGenArgs = null;
		if (type is TypeSpec ts)
		{
			var genSig = ts.TypeSig.ToGenericInstSig();
			if (genSig is not null)
				typeGenArgs = genSig.GenericArguments;
		}
		if (typeGenArgs is null && methodGenArgs is null)
			return msig;
		return GenericArgumentResolver.Resolve(msig, typeGenArgs, methodGenArgs) ?? msig;
	}

	private static IMethod? ResolveMethodOperand(ModuleDef module, IlInstructionModel instr)
	{
		if (instr.OperandKind != IlOperandKind.Method && instr.MetadataToken == 0)
			return null;
		if (instr.MetadataToken == 0)
			return null;
		try
		{
			return module.ResolveToken((int)instr.MetadataToken) switch
			{
				MethodDef md => md,
				MemberRef mr => mr,
				MethodSpec ms => ms.Method,
				_ => null,
			};
		}
		catch
		{
			return null;
		}
	}

	private static void AddPushDefaultValue(ModuleDef module, IlMethodBodyModel body, int count, ref int index, TypeSig? pushType)
	{
		if (pushType is null)
		{
			body.InsertInstruction(index++, OpCodes.Ldnull);
			return;
		}
		pushType = pushType.RemovePinned();
		var element = count > 10 ? ElementType.End : pushType.RemovePinnedAndModifiers().GetElementType();
		switch (element)
		{
		case ElementType.Void:
			break;
		case ElementType.Boolean:
		case ElementType.Char:
		case ElementType.I1:
		case ElementType.U1:
		case ElementType.I2:
		case ElementType.U2:
		case ElementType.I4:
		case ElementType.U4:
			body.InsertInstruction(index++, OpCodes.Ldc_I4_0);
			break;
		case ElementType.I8:
		case ElementType.U8:
			body.InsertInstruction(index++, OpCodes.Ldc_I4_0);
			body.InsertInstruction(index++, OpCodes.Conv_I8);
			break;
		case ElementType.R4:
		{
			var i = body.InsertInstruction(index++, OpCodes.Ldc_R4);
			i.SingleValue = 0;
			break;
		}
		case ElementType.R8:
		{
			var i = body.InsertInstruction(index++, OpCodes.Ldc_R8);
			i.DoubleValue = 0;
			break;
		}
		case ElementType.I:
			body.InsertInstruction(index++, OpCodes.Ldc_I4_0);
			body.InsertInstruction(index++, OpCodes.Conv_I);
			break;
		case ElementType.U:
		case ElementType.Ptr:
		case ElementType.FnPtr:
			body.InsertInstruction(index++, OpCodes.Ldc_I4_0);
			body.InsertInstruction(index++, OpCodes.Conv_U);
			break;
		case ElementType.ValueType:
			if (pushType.RemovePinnedAndModifiers() is ValueTypeSig vts)
			{
				var td = vts.TypeDefOrRef.ResolveTypeDef();
				if (td is { IsEnum: true })
				{
					var underlying = td.GetEnumUnderlyingType()?.RemovePinnedAndModifiers();
					if (underlying is not null)
					{
						var et = underlying.GetElementType();
						if ((ElementType.Boolean <= et && et <= ElementType.R8) || et == ElementType.I || et == ElementType.U)
						{
							AddPushDefaultValue(module, body, count + 1, ref index, underlying);
							break;
						}
					}
				}
			}
			goto case ElementType.TypedByRef;
		case ElementType.TypedByRef:
		case ElementType.Var:
		case ElementType.MVar:
		{
			var local = body.AddLocal(TypeNameFormatter.FormatEditable(pushType), "");
			var ldloca = body.InsertInstruction(index++, OpCodes.Ldloca);
			ldloca.Local = local;
			SetTypeOperand(module, body, index++, OpCodes.Initobj, pushType);
			var ldloc = body.InsertInstruction(index++, OpCodes.Ldloc);
			ldloc.Local = local;
			break;
		}
		case ElementType.GenericInst:
			if (pushType is GenericInstSig gis && gis.GenericType is ValueTypeSig)
				goto case ElementType.TypedByRef;
			goto default;
		default:
			body.InsertInstruction(index++, OpCodes.Ldnull);
			break;
		}
	}

	private static void SetTypeOperand(ModuleDef module, IlMethodBodyModel body, int index, OpCode opCode, TypeSig type)
	{
		var instr = body.InsertInstruction(index, opCode);
		try
		{
			var ctx = new TypeNameParserContext(module);
			ITypeDefOrRef tdr = type.RemovePinnedAndModifiers() is TypeDefOrRefSig tds ? tds.TypeDefOrRef : new TypeSpecUser(type);
			var imported = new Importer(module, ImporterOptions.TryToUseExistingAssemblyRefs).Import(tdr);
			if (imported is not null)
				tdr = tdr.Module == module ? tdr : imported;
			instr.MetadataToken = tdr.MDToken.Raw;
			if (instr.MetadataToken == 0)
			{
				var added = module.UpdateRowId(tdr);
				instr.MetadataToken = added.MDToken.Raw;
			}
		}
		catch
		{
			// Best effort; validation/reporting happens when the body is built.
		}
	}
}
