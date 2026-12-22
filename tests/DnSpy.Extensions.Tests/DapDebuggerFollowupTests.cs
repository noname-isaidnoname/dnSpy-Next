using System.Collections.Concurrent;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DapDebuggerFollowupTests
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
	public void TracepointCallerKeywords_FabricatedFrames_FormatModuleOffsetTokenAndEmptyWhenUnavailable()
	{
		var frames = new List<TracepointFrameInfo>
		{
			new("DnSpy.SampleConsole.Program.Add()", "DnSpy.SampleConsole.dll", "/tmp/DnSpy.SampleConsole.dll", "/tmp/Program.cs", 13),
			new("DnSpy.SampleConsole.Program.Main()", "DnSpy.SampleConsole.dll", "/tmp/DnSpy.SampleConsole.dll", "/tmp/Program.cs", 18),
		};
		TracepointCallerInfo Resolver(TracepointFrameInfo frame) =>
			new(frame.ModuleName, MethodToken: 0x06000002, ILOffset: 0x1A);

		Assert.Equal("DnSpy.SampleConsole.dll", TracepointMessageFormatter.ResolveCallerKeyword("CALLERMODULE", frames, Resolver));
		Assert.Equal("DnSpy.SampleConsole.dll", TracepointMessageFormatter.ResolveCallerKeyword("CALLERMODULE1", frames, Resolver));
		Assert.Equal("0x0000001A", TracepointMessageFormatter.ResolveCallerKeyword("CALLEROFFSET", frames, Resolver));
		Assert.Equal("0x0000001A", TracepointMessageFormatter.ResolveCallerKeyword("CALLEROFFSET1", frames, Resolver));
		Assert.Equal("0x06000002", TracepointMessageFormatter.ResolveCallerKeyword("CALLERTOKEN", frames, Resolver));
		Assert.Equal("0x06000002", TracepointMessageFormatter.ResolveCallerKeyword("CALLERTOKEN1", frames, Resolver));
		// Frame 2 does not exist: all caller keywords emit empty consistently.
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLERMODULE2", frames, Resolver));
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLEROFFSET2", frames, Resolver));
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLERTOKEN2", frames, Resolver));
		// Only the top frame exists: caller frame 1 is unavailable -> empty.
		var onlyTop = new List<TracepointFrameInfo> { frames[0] };
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLERMODULE", onlyTop, Resolver));
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLEROFFSET", onlyTop, Resolver));
		Assert.Equal("", TracepointMessageFormatter.ResolveCallerKeyword("CALLERTOKEN", onlyTop, Resolver));
	}

	[Fact]
	public async Task TracepointCallerKeywords_LiveSampleConsole_ResolvesRealCallerModuleOffsetAndToken()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string directory = Path.GetDirectoryName(assembly)!;
		string source = FindSampleSource();
		int line = DnSpy.SampleConsole.Program.AddBreakpointLine;
		var outputs = new ConcurrentQueue<string>();
		using var service = new DapDebuggerService();
		service.OutputEntryReceived += (_, e) =>
		{
			if (e.Text.Contains("caller-test", StringComparison.Ordinal))
				outputs.Enqueue(e.Text);
		};
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		service.Stopped += (_, e) => stopped.TrySetResult(e);
		await service.SetBreakpointSpecsAsync(source, new[]
		{
			new DapBreakpointSpec(line,
				LogMessage: "caller-test module=$CALLERMODULE offset=$CALLEROFFSET token=$CALLERTOKEN",
				ContinueOnHit: false),
		});
		try
		{
			await service.LaunchAsync(new DapLaunchRequest(assembly, WorkingDirectory: directory));
			await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20));
			var deadline = DateTime.UtcNow.AddSeconds(5);
			string? lineText = null;
			while (DateTime.UtcNow < deadline)
			{
				if (outputs.TryDequeue(out lineText) && lineText.Contains("caller-test", StringComparison.Ordinal))
					break;
				lineText = null;
				await Task.Delay(10);
			}
			Assert.NotNull(lineText);
			string text = lineText!.Trim();
			Assert.Contains("caller-test", text);
			int moduleStart = text.IndexOf("module=", StringComparison.Ordinal);
			int offsetStart = text.IndexOf(" offset=", StringComparison.Ordinal);
			int tokenStart = text.IndexOf(" token=", StringComparison.Ordinal);
			Assert.True(moduleStart >= 0 && offsetStart > moduleStart && tokenStart > offsetStart, text);
			string module = text[(moduleStart + "module=".Length)..offsetStart].Trim();
			string offset = text[(offsetStart + " offset=".Length)..tokenStart].Trim();
			string token = text[(tokenStart + " token=".Length)..].Trim();
			Assert.Contains("DnSpy.SampleConsole", module, StringComparison.OrdinalIgnoreCase);
			Assert.Matches("^0x[0-9A-Fa-f]{8}$", offset);
			Assert.Matches("^0x[0-9A-Fa-f]{8}$", token);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}

	[Fact]
	public async Task FreezeThaw_WithoutCapability_ReturnsHonestUnsupportedResult()
	{
		using var service = new DapDebuggerService();
		var freeze = await service.FreezeThreadAsync(1);
		Assert.False(freeze.Success);
		Assert.False(freeze.Supported);
		Assert.Contains("supportsFreezeThread", freeze.Error ?? "");
		var thaw = await service.ThawThreadAsync(1);
		Assert.False(thaw.Success);
		Assert.False(thaw.Supported);
		Assert.Contains("supportsThawThread", thaw.Error ?? "");
	}
}
