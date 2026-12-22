using System.Runtime.InteropServices;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

/// <summary>
/// Offline tests for the real process-memory and native disassembly fallbacks used by the
/// debugger Memory/Disassembly panes. No debug adapter is started here: ClrMD reads the test
/// process's own real memory and Iced.Intel decodes known real instruction bytes.
/// </summary>
public sealed class MemoryDisassemblyTests
{
	[Fact]
	public void Iced_Disassembles_KnownX64Bytes_AtExactAddresses()
	{
		// 55                push rbp
		// 48 89 E5          mov rbp, rsp
		// B8 01 00 00 00    mov eax, 1
		// C3                ret
		byte[] code = { 0x55, 0x48, 0x89, 0xE5, 0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3 };
		const ulong baseAddress = 0x1234_5678;

		var result = NativeDisassembler.Disassemble(code, baseAddress, instructionCount: 8, is64Bit: true);

		Assert.True(result.Success, result.Error);
		Assert.Equal("Iced.Intel", result.Source);
		Assert.Equal(4, result.Instructions.Count);

		Assert.Equal(baseAddress, result.Instructions[0].Address);
		Assert.Equal(new byte[] { 0x55 }, result.Instructions[0].Bytes);
		Assert.Contains("push", result.Instructions[0].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("rbp", result.Instructions[0].Instruction, StringComparison.OrdinalIgnoreCase);

		Assert.Equal(baseAddress + 1, result.Instructions[1].Address);
		Assert.Equal(new byte[] { 0x48, 0x89, 0xE5 }, result.Instructions[1].Bytes);
		Assert.Contains("mov", result.Instructions[1].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("rbp", result.Instructions[1].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("rsp", result.Instructions[1].Instruction, StringComparison.OrdinalIgnoreCase);

		Assert.Equal(baseAddress + 4, result.Instructions[2].Address);
		Assert.Equal(new byte[] { 0xB8, 0x01, 0x00, 0x00, 0x00 }, result.Instructions[2].Bytes);
		Assert.Contains("mov", result.Instructions[2].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("eax", result.Instructions[2].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("1", result.Instructions[2].Instruction, StringComparison.Ordinal);

		Assert.Equal(baseAddress + 9, result.Instructions[3].Address);
		Assert.Equal(new byte[] { 0xC3 }, result.Instructions[3].Bytes);
		Assert.Equal("ret", result.Instructions[3].Instruction.Trim().ToLowerInvariant());
	}

	[Fact]
	public void Iced_Disassembles_KnownX86Bytes_AndRejectsUnsupportedArchitecture()
	{
		// B8 2A 00 00 00   mov eax, 42
		// C3                ret
		byte[] code = { 0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3 };
		var result = NativeDisassembler.Disassemble(code, 0x401000, instructionCount: 4, is64Bit: false);

		Assert.True(result.Success, result.Error);
		Assert.Equal(2, result.Instructions.Count);
		Assert.Equal(0x401000UL, result.Instructions[0].Address);
		Assert.Contains("mov", result.Instructions[0].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("2Ah", result.Instructions[0].Instruction, StringComparison.OrdinalIgnoreCase);
		Assert.Equal("ret", result.Instructions[1].Instruction.Trim().ToLowerInvariant());

		var empty = NativeDisassembler.Disassemble(Array.Empty<byte>(), 0x401000);
		Assert.False(empty.Success);
		Assert.NotNull(empty.Error);
		Assert.True(NativeDisassembler.SupportsArchitecture("X64"));
		Assert.True(NativeDisassembler.SupportsArchitecture("X86"));
		Assert.False(NativeDisassembler.SupportsArchitecture("Arm64"));
	}

	[Fact]
	public void ClrMd_ReadsOwnProcessMemoryBytes()
	{
		byte[] pattern = { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB };
		IntPtr buffer = Marshal.AllocHGlobal(pattern.Length);
		try
		{
			Marshal.Copy(pattern, 0, buffer, pattern.Length);
			using var service = new ClrMdMemoryService(Environment.ProcessId);

			var result = service.ReadMemory((ulong)buffer.ToInt64(), pattern.Length);

			Assert.True(result.Success, result.Error);
			Assert.Equal("ClrMD", result.Source);
			Assert.Equal(pattern.Length, result.Bytes.Length);
			Assert.Equal(pattern, result.Bytes);
			Assert.Equal((ulong)buffer.ToInt64(), result.Address);
		}
		finally
		{
			Marshal.FreeHGlobal(buffer);
		}
	}

	[Fact]
	public void ClrMd_ReadsOwnProcessModuleRanges_AndReportsUnmappedAddressError()
	{
		using var service = new ClrMdMemoryService(Environment.ProcessId);

		Assert.True(service.ProcessId == Environment.ProcessId);
		Assert.NotEmpty(service.Modules);
		Assert.All(service.Modules, m =>
		{
			Assert.True(m.BaseAddress != 0);
			Assert.True(m.Size > 0);
			Assert.False(string.IsNullOrWhiteSpace(m.FileName));
			Assert.Equal(m.BaseAddress + m.Size, m.EndAddress);
		});
		Assert.Contains(service.Modules, m =>
			m.FileName.Contains("dotnet", StringComparison.OrdinalIgnoreCase) ||
			m.FileName.Contains("libcoreclr", StringComparison.OrdinalIgnoreCase) ||
			Path.GetFileName(m.FileName).StartsWith("DnSpy.", StringComparison.OrdinalIgnoreCase) ||
			m.FileName.Contains("testhost", StringComparison.OrdinalIgnoreCase));

		var bad = service.ReadMemory(1, 8);
		Assert.False(bad.Success);
		Assert.Empty(bad.Bytes);
		Assert.NotNull(bad.Error);
		Assert.Contains("ClrMD", bad.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ExtendedService_WithoutSession_ReportsHonestErrors_AndUnsupportedEngineOps()
	{
		using var service = new DapDebuggerService();

		var memory = await service.ReadMemoryAsync(0x1000, 8);
		Assert.False(memory.Success);
		Assert.NotNull(memory.Error);

		var disassembly = await service.DisassembleAsync(0x1000, 4);
		Assert.False(disassembly.Success);
		Assert.NotNull(disassembly.Error);

		var gotoTargets = await service.GotoTargetsAsync("/tmp/none.cs", 1);
		Assert.False(gotoTargets.Success);
		Assert.Equal("No active debug session.", gotoTargets.Error);

		var next = await service.SetNextStatementAsync(1, "/tmp/none.cs", 1);
		Assert.False(next.Success);
		Assert.Equal("No active debug session.", next.Error);

		var unwind = await service.UnwindToFrameAsync(1, 1);
		Assert.False(unwind.Success);
		Assert.False(unwind.Supported);
		Assert.Equal(DapDebuggerService.UnwindToFrameUnsupportedMessage, unwind.Error);

		var enc = await service.ApplyEditAndContinueAsync(new[] { new DebugManagedEdit(0x06000001, new byte[] { 0x2A }) });
		Assert.False(enc.Success);
		Assert.False(enc.Supported);
		Assert.Equal(DapDebuggerService.EditAndContinueUnsupportedMessage, enc.Error);
	}
}
