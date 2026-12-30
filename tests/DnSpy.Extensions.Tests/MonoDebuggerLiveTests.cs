using System.Diagnostics;
using System.Threading.Channels;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class MonoDebuggerLiveTests
{
	private static string? FindMono()
	{
		string? configured = Environment.GetEnvironmentVariable("MONO_PATH_EXE");
		if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
			return Path.GetFullPath(configured);
		if (OperatingSystem.IsWindows())
			return null;
		string? path = Environment.GetEnvironmentVariable("PATH") ?? "";
		foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			string candidate = Path.Combine(dir, "mono");
			if (File.Exists(candidate))
				return candidate;
		}
		return null;
	}

	private static bool TryCompileSample(string mono, string dir, string sourceText, out string exe, out string source)
	{
		exe = Path.Combine(dir, "MonoSample.exe");
		source = Path.Combine(dir, "MonoSample.cs");
		File.WriteAllText(source, sourceText);
		string monoDir = Path.GetDirectoryName(mono) ?? "";
		string mcsExe = Path.GetFullPath(Path.Combine(monoDir, "..", "lib", "mono", "4.5", "mcs.exe"));
		if (!File.Exists(mcsExe))
		{
			string wrapper = Path.Combine(monoDir, "mcs");
			if (!File.Exists(wrapper))
				return false;
			mcsExe = wrapper;
		}
		using var process = new Process
		{
			StartInfo = new ProcessStartInfo(mono)
			{
				WorkingDirectory = dir,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			},
		};
		if (mcsExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
			process.StartInfo.ArgumentList.Add(mcsExe);
		process.StartInfo.ArgumentList.Add("-debug");
		process.StartInfo.ArgumentList.Add("-out:" + exe);
		process.StartInfo.ArgumentList.Add(source);
		process.Start();
		string stderr = process.StandardError.ReadToEnd();
		process.WaitForExit(30000);
		return process.ExitCode == 0 && File.Exists(exe) && File.Exists(exe + ".mdb");
	}

	private const string LaunchSample = @"using System;
public static class Program
{
    public static int Add(int a, int b)
    {
        int sum = a + b;
        return sum;
    }
    public static int Main(string[] args)
    {
        Console.WriteLine(""start"");
        System.Threading.Thread.Sleep(700);
        int result = Add(2, 3);
        Console.WriteLine(""sum="" + result);
        return 0;
    }
}
";

	[Fact]
	public async Task MonoLaunch_LiveBreakpointInspectEvaluateSetVariableStepAndTerminate()
	{
		string? mono = FindMono();
		if (mono is null)
			return;
		string dir = Path.Combine(Path.GetTempPath(), "dnspy-mono-live-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			if (!TryCompileSample(mono, dir, LaunchSample, out string exe, out string source))
				return;
			using var service = new MonoDebuggerService();
			var stops = Channel.CreateUnbounded<DebugStopEvent>();
			var terminated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			service.Stopped += (_, e) => stops.Writer.TryWrite(e);
			service.Terminated += (_, _) => terminated.TrySetResult();
			await service.SetBreakpointsAsync(source, new[] { 7 });
			var request = new DapLaunchRequest(exe, null, dir, null, true, DebugProgramEngines.DotNetFramework) { MonoExecutablePath = mono };
			var session = await service.LaunchAsync(request);
			Assert.True(session.ProcessId > 0);
			var entry = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("entry", entry.Reason);
			await service.ContinueAsync();
			var hit = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", hit.Reason);
			var frames = await service.GetStackTraceAsync(hit.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Equal(7, frames[0].Line);
			var scopes = await service.GetScopesAsync(frames[0].Id);
			Assert.Contains(scopes, s => s.Name == "Locals");
			var args = Assert.Single(scopes, s => s.Name == "Arguments");
			var vars = await service.GetVariablesAsync(args.VariablesReference);
			Assert.Contains(vars, v => v.Name == "a" && v.Value == "2");
			Assert.Contains(vars, v => v.Name == "b" && v.Value == "3");
			var cs = await service.EvaluateAsync(frames[0].Id, "a + b * 2");
			Assert.True(cs.Success, cs.Error);
			Assert.Equal("8", cs.Result);
			var vb = await service.EvaluateInLanguageAsync(frames[0].Id, "a + b * 2", "Visual Basic");
			Assert.True(vb.Success, vb.Error);
			Assert.Equal("8", vb.Result);
			var set = await service.SetVariableWithResultAsync(args.VariablesReference, "a", "10");
			Assert.True(set.Success, set.Error);
			var after = await service.EvaluateAsync(frames[0].Id, "a + b");
			Assert.True(after.Success, after.Error);
			Assert.Equal("13", after.Result);
			Assert.True(service.Modules.Count >= 2);
			await service.StepOverAsync();
			var step = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
			Assert.Equal("step", step.Reason);
			await service.ContinueAsync();
			await terminated.Task.WaitAsync(TimeSpan.FromSeconds(10));
		}
		finally
		{
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	private const string AttachSample = @"using System;
public static class Program
{
    public static int Add(int a, int b)
    {
        int sum = a + b;
        return sum;
    }
    public static int Main(string[] args)
    {
        Console.WriteLine(""attached"");
        System.Threading.Thread.Sleep(4000);
        int result = Add(2, 3);
        Console.WriteLine(""sum="" + result);
        return 0;
    }
}
";

	[Fact]
	public async Task MonoAttach_LiveConnectsToListeningAgentHitsBreakpointAndEvaluates()
	{
		string? mono = FindMono();
		if (mono is null || OperatingSystem.IsWindows())
			return;
		string dir = Path.Combine(Path.GetTempPath(), "dnspy-mono-attach-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		Process? process = null;
		try
		{
			if (!TryCompileSample(mono, dir, AttachSample, out string exe, out string source))
				return;
			int port = FindFreePort();
			var startInfo = new ProcessStartInfo(mono)
			{
				WorkingDirectory = dir,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			startInfo.ArgumentList.Add("--debug");
			startInfo.ArgumentList.Add($"--debugger-agent=transport=dt_socket,server=y,address=127.0.0.1:{port}");
			startInfo.ArgumentList.Add(exe);
			process = Process.Start(startInfo);
			Assert.NotNull(process);
			await Task.Delay(700);
			using var service = new MonoDebuggerService();
			var stops = Channel.CreateUnbounded<DebugStopEvent>();
			service.Stopped += (_, e) => stops.Writer.TryWrite(e);
			var session = await service.AttachAsync(process!.Id);
			Assert.Equal(process.Id, session.ProcessId);
			var bps = await service.SetBreakpointsAsync(source, new[] { 7 });
			Assert.Contains(bps, b => b.Verified);
			var hit = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", hit.Reason);
			var frames = await service.GetStackTraceAsync(hit.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Equal(7, frames[0].Line);
			var eval = await service.EvaluateAsync(frames[0].Id, "a + b");
			Assert.True(eval.Success, eval.Error);
			Assert.Equal("5", eval.Result);
			await service.TerminateAsync();
		}
		finally
		{
			try
			{
				if (process is { HasExited: false })
					process.Kill(entireProcessTree: true);
			}
			catch
			{
			}
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	[Fact]
	public async Task UnityLaunch_LiveInjectedAgentEnvironmentConnectsAndHitsBreakpoint()
	{
		string? mono = FindMono();
		if (mono is null || OperatingSystem.IsWindows())
			return;
		string dir = Path.Combine(Path.GetTempPath(), "dnspy-unity-live-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			if (!TryCompileSample(mono, dir, LaunchSample, out string exe, out string source))
				return;
			string script = Path.Combine(dir, "unity-player.sh");
			string scriptText = """
#!/bin/sh
agent="$DNSPY_UNITY_DBG2"
[ -z "$agent" ] && agent="$DNSPY_UNITY_DBG"
port=$(printf '%s' "$agent" | sed -n 's/.*address=127.0.0.1:\([0-9]*\).*/\1/p')
exec __MONO__ --debug "--debugger-agent=transport=dt_socket,server=y,address=127.0.0.1:$port" __EXE__
""";
			scriptText = scriptText.Replace("__MONO__", mono).Replace("__EXE__", exe);
			File.WriteAllText(script, scriptText);
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			using var service = new MonoDebuggerService();
			var stops = Channel.CreateUnbounded<DebugStopEvent>();
			service.Stopped += (_, e) => stops.Writer.TryWrite(e);
			await service.SetBreakpointsAsync(source, new[] { 7 });
			var request = new DapLaunchRequest(script, null, dir, null, true, DebugProgramEngines.Unity) { MonoExecutablePath = mono };
			var session = await service.LaunchAsync(request);
			Assert.True(session.ProcessId > 0);
			var entry = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("entry", entry.Reason);
			await service.ContinueAsync();
			var hit = await stops.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", hit.Reason);
			var frames = await service.GetStackTraceAsync(hit.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Equal(7, frames[0].Line);
			var eval = await service.EvaluateAsync(frames[0].Id, "a + b");
			Assert.True(eval.Success, eval.Error);
			Assert.Equal("5", eval.Result);
			await service.TerminateAsync();
		}
		finally
		{
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	private static int FindFreePort()
	{
		using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
		listener.Start();
		return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
	}
}
