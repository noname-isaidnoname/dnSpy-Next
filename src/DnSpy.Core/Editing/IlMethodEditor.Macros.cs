namespace DnSpy.Core;

public sealed partial class IlMethodEditor
{
	/// <summary>Expands all short macro instructions/branches to long forms.</summary>
	public void SimplifyAll(IlMethodBodyModel model)
	{
		ArgumentNullException.ThrowIfNull(model);
		model.SimplifyAll();
	}

	/// <summary>Contracts instructions/branches to short forms when legal.</summary>
	public void OptimizeAll(IlMethodBodyModel model)
	{
		ArgumentNullException.ThrowIfNull(model);
		model.OptimizeAll();
	}

	/// <summary>Formats the metadata token operand(s) for copy commands (one 0xXXXXXXXX per line).</summary>
	public static IReadOnlyList<uint> GetMetadataTokens(IlMethodBodyModel model, IEnumerable<int>? instructionIndices = null)
	{
		ArgumentNullException.ThrowIfNull(model);
		var result = new List<uint>();
		foreach (var instr in EnumerateSelected(model, instructionIndices))
		{
			if (instr.OperandKind.Metadata())
				result.Add(instr.MetadataToken);
		}
		return result;
	}

	/// <summary>Formats RVA(s) of selected instructions (RVA + instruction offset) as 0xXXXXXXXX.</summary>
	public static IReadOnlyList<uint> GetInstructionRvas(IlMethodBodyModel model, IEnumerable<int>? instructionIndices = null)
	{
		ArgumentNullException.ThrowIfNull(model);
		var baseRva = model.Rva;
		return EnumerateSelected(model, instructionIndices).Select(i => unchecked(baseRva + i.Offset)).ToList();
	}

	/// <summary>Formats file offset(s) of selected instructions as 0xXXXXXXXX.</summary>
	public static IReadOnlyList<ulong> GetInstructionFileOffsets(IlMethodBodyModel model, IEnumerable<int>? instructionIndices = null)
	{
		ArgumentNullException.ThrowIfNull(model);
		var baseOffset = model.FileOffset;
		return EnumerateSelected(model, instructionIndices).Select(i => baseOffset + i.Offset).ToList();
	}

	private static IEnumerable<IlInstructionModel> EnumerateSelected(IlMethodBodyModel model, IEnumerable<int>? indices)
	{
		if (indices is null)
			return model.Instructions;
		var list = new List<IlInstructionModel>();
		foreach (var idx in indices)
		{
			if (idx >= 0 && idx < model.Instructions.Count)
				list.Add(model.Instructions[idx]);
		}
		return list;
	}
}
