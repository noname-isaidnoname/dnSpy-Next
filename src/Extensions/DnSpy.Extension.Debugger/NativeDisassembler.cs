using DnSpy.Core;
using DnSpy.Extensions;
using Iced.Intel;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Native x86/x64 disassembler backed by Iced.Intel. Used as the real fallback when a DAP
/// adapter does not implement the DAP <c>disassemble</c> request; callers supply process bytes
/// read from ClrMD or a module image. Never fabricates bytes or addresses.
/// </summary>
public static class NativeDisassembler
{
	/// <summary>Returns true when Iced can disassemble the given ClrMD architecture.</summary>
	public static bool SupportsArchitecture(string? architecture) =>
		architecture is null ||
		architecture.Equals("X64", StringComparison.OrdinalIgnoreCase) ||
		architecture.Equals("Amd64", StringComparison.OrdinalIgnoreCase) ||
		architecture.Equals("X86", StringComparison.OrdinalIgnoreCase) ||
		architecture.Equals("I386", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Decodes instructions from <paramref name="bytes"/> starting at <paramref name="address"/>.
	/// The returned instructions carry their real virtual address and exact source bytes.
	/// </summary>
	public static DebugDisassemblyResult Disassemble(
		byte[] bytes,
		ulong address,
		int instructionCount = 32,
		bool is64Bit = true,
		string source = "Iced.Intel",
		string? adapterError = null)
	{
		if (bytes is null || bytes.Length == 0)
		{
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(),
				"No process bytes were available to disassemble.", Source: source, AdapterError: adapterError);
		}
		if (instructionCount <= 0)
			instructionCount = 32;
		try
		{
			var settings = DisassemblerSettingsStore.Current;
			var codeReader = new ByteArrayCodeReader(bytes);
			Decoder decoder = Decoder.Create(is64Bit ? 64 : 32, codeReader, address);
			var instructions = new List<DebugDisassemblyInstruction>(Math.Min(instructionCount, 256));
			int consumed = 0;
			for (int i = 0; i < instructionCount && decoder.IP < address + (ulong)bytes.Length; i++)
			{
				Instruction instruction = decoder.Decode();
				if (instruction.IsInvalid && instruction.Length == 0)
					break;
				int offset = (int)(instruction.IP - address);
				int length = Math.Max(0, Math.Min(instruction.Length, bytes.Length - offset));
				if (length <= 0)
					break;
				byte[] instructionBytes = new byte[length];
				Buffer.BlockCopy(bytes, offset, instructionBytes, 0, length);
				instructions.Add(new DebugDisassemblyInstruction(
					instruction.IP,
					X86DisassemblyFormatter.FormatInstruction(instruction, settings),
					instructionBytes));
				consumed = offset + length;
				if (instruction.IsInvalid)
					break;
			}
			if (instructions.Count == 0)
				return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(),
					$"Iced.Intel could not decode any instructions at 0x{address:X}.", Source: source, AdapterError: adapterError);
			return new DebugDisassemblyResult(true, instructions, Source: source, AdapterError: adapterError);
		}
		catch (Exception ex)
		{
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(),
				$"Iced.Intel disassembly at 0x{address:X} failed: {ex.Message}", Source: source, AdapterError: adapterError);
		}
	}
}
