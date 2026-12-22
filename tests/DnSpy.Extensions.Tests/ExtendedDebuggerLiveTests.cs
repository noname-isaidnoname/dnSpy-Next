using System.Diagnostics;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

/// <summary>
/// Live netcoredbg checks for the real memory/disassembly fallbacks and the honest
/// capability-gated errors for Set Next Statement, Unwind to Frame and Edit and Continue.
/// </summary>
public sealed class ExtendedDebuggerLiveTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleConsole.Program).Assembly.Location;

	private static string FindSampleSource()
	{
		var current = new DirectoryInfo(Path.GetDirectoryName(SampleAssemblyPath)!);
		while (current is not null)
		{
			string candidate = Path.Combine(current.FullName, "Program.cs");
			if (current.Name == "DnSpy.SampleConsole" && File.Exists(candidate))
				return candidate;
			current = current.Parent;
		}
		current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			string candidate = Path.Combine(current.FullName, "samples", "DnSpy.SampleConsole", "Program.cs");
			if (File.Exists(candidate))
				return candidate;
			current = current.Parent;
		}
		throw new InvalidOperationException("Could not locate DnSpy.SampleConsole/Program.cs.");
	}

	[Fact]
	public async Task NetCoreDbg_ReadMemoryAndDisassemble_FallBackToClrMdAndIced_WithRealBytes()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int line = DnSpy.SampleConsole.Program.AddBreakpointLine;
		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		try
		{
			await service.SetBreakpointsAsync(source, new[] { line });
			await service.LaunchAsync(assembly, null, Path.GetDirectoryName(assembly), stopAtEntry: false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", stop.Reason);

			// The vendored netcoredbg 3.2.0-1092 does not advertise or implement these requests.
			var caps = service.AdapterCapabilities;
			Assert.False(caps.SupportsReadMemoryRequest);
			Assert.False(caps.SupportsDisassembleRequest);
			Assert.False(caps.SupportsGotoTargetsRequest);

			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			var top = frames.First(f => f.SourcePath == source && f.Line == line);
			var ip = await service.ResolveInstructionPointerAsync(stop.ThreadId, 0, top);
			Assert.True(ip.Success, ip.Error);
			Assert.True(ip.Address != 0);
			Assert.Equal("ClrMD stack walk", ip.Source);

			var memory = await service.ReadMemoryAsync(ip.Address, 32);
			Assert.True(memory.Success, memory.Error);
			Assert.Equal(32, memory.Bytes.Length);
			Assert.Equal("ClrMD", memory.Source);
			Assert.Contains("readMemory", memory.AdapterError, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("0x80004001", memory.AdapterError, StringComparison.OrdinalIgnoreCase);

			var disassembly = await service.DisassembleAsync(ip.Address, 8);
			Assert.True(disassembly.Success, disassembly.Error);
			Assert.NotEmpty(disassembly.Instructions);
			Assert.Contains("Iced.Intel", disassembly.Source, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("disassemble", disassembly.AdapterError, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("0x80004001", disassembly.AdapterError, StringComparison.OrdinalIgnoreCase);
			Assert.All(disassembly.Instructions, ins =>
			{
				Assert.True(ins.Address != 0);
				Assert.NotEmpty(ins.Bytes);
				Assert.False(string.IsNullOrWhiteSpace(ins.Instruction));
			});

			var modules = await service.GetModuleRangesAsync();
			Assert.True(modules.Success, modules.Error);
			Assert.NotEmpty(modules.Modules);
			Assert.Contains(modules.Modules, m => m.FileName.EndsWith("DnSpy.SampleConsole.dll", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}

	[Fact]
	public async Task NetCoreDbg_SetNextStatementUnwindAndEnC_ReportHonestUnsupportedErrors()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int line = DnSpy.SampleConsole.Program.AddBreakpointLine;
		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		try
		{
			await service.SetBreakpointsAsync(source, new[] { line });
			await service.LaunchAsync(assembly, null, Path.GetDirectoryName(assembly), stopAtEntry: false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			var frames = await service.GetStackTraceAsync(stop.ThreadId);

			var targets = await service.GotoTargetsAsync(source, line);
			Assert.False(targets.Success);
			Assert.True(targets.Unsupported);
			Assert.Equal(DapDebuggerService.GotoTargetsUnsupportedMessage, targets.Error);
			Assert.Contains("gotoTargets", targets.AdapterError, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("0x80004001", targets.AdapterError, StringComparison.OrdinalIgnoreCase);

			var next = await service.SetNextStatementAsync(stop.ThreadId, source, line);
			Assert.False(next.Success);
			Assert.True(next.Unsupported);
			Assert.False(next.Moved);
			Assert.Equal(DapDebuggerService.GotoTargetsUnsupportedMessage, next.Error);
			Assert.NotNull(next.AdapterError);

			var unwind = await service.UnwindToFrameAsync(stop.ThreadId, frames[0].Id);
			Assert.False(unwind.Success);
			Assert.False(unwind.Supported);
			Assert.Equal(DapDebuggerService.UnwindToFrameUnsupportedMessage, unwind.Error);

			var enc = await service.ApplyEditAndContinueAsync(new[] { new DebugManagedEdit(0x06000001, new byte[] { 0x2A }) });
			Assert.False(enc.Success);
			Assert.False(enc.Supported);
			Assert.Equal(DapDebuggerService.EditAndContinueUnsupportedMessage, enc.Error);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}
}
