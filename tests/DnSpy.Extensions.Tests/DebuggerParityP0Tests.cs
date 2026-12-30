using System.Collections.Concurrent;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DebuggerParityP0Tests
{
	[Fact]
	public void VisualBasicExpressionTranslator_TranslatesOperatorsCastsConditionalsAndRejectsInvalid()
	{
		Assert.True(VisualBasicExpressionTranslator.TryTranslate("a = b AndAlso c <> 0", out string translated, out string? error), error);
		Assert.Contains("==", translated);
		Assert.Contains("&&", translated);
		Assert.Contains("!=", translated);

		Assert.True(VisualBasicExpressionTranslator.TryTranslate("If(x > 0, x, -x)", out translated, out error), error);
		Assert.Contains("?", translated);
		Assert.Contains(":", translated);

		Assert.True(VisualBasicExpressionTranslator.TryTranslate("Not flag OrElse value Is Nothing", out translated, out error), error);
		Assert.Contains("!", translated);
		Assert.Contains("||", translated);
		Assert.Contains("null", translated);

		Assert.True(VisualBasicExpressionTranslator.TryTranslate("CInt(items(0)) + &H10", out translated, out error), error);
		Assert.Contains("(int)", translated);
		Assert.Contains("[0]", translated);
		Assert.Contains("0x10", translated);

		Assert.True(VisualBasicExpressionTranslator.TryTranslate("String.IsNullOrEmpty(name)", out translated, out error), error);
		Assert.Contains("IsNullOrEmpty(name)", translated);

		Assert.False(VisualBasicExpressionTranslator.TryTranslate("1 +", out _, out error));
		Assert.False(string.IsNullOrWhiteSpace(error));
		Assert.False(VisualBasicExpressionTranslator.TryTranslate("   ", out _, out error));
	}

	[Fact]
	public void DebugBreakpointXml_RoundTripsCodeAndModuleBreakpointsAndReadsBaselineFormat()
	{
		var code = new SavedDebugBreakpoint
		{
			FilePath = "/src/App.cs",
			Line = 42,
			Enabled = false,
			Condition = "x > 0",
			ConditionKind = 1,
			HitCondition = "% 3",
			Filter = "ProcessName == \"app\"",
			LogMessage = "x={x}",
			ContinueOnHit = false,
			Labels = "alpha, beta",
		};
		var function = new SavedDebugBreakpoint
		{
			FunctionName = "App.Main::Run",
			Enabled = true,
			Condition = "true",
		};
		var module = new SavedDebuggerModuleBreakpoint
		{
			NamePattern = "*.dll",
			PathPattern = "/bin/*",
			Enabled = true,
			Order = 4,
			Kind = (int)DapModuleBreakpointKind.FunctionBreakpoint,
			FunctionName = "App.Main::Run",
			IsDynamic = false,
			IsInMemory = true,
			IsLoaded = true,
			ModuleLoadOrder = 7,
			AppDomainName = "Default",
			ProcessName = "app*",
		};
		string xml = DebugBreakpointXml.Serialize(new[] { code, function }, new[] { module });
		Assert.Contains(DebugBreakpointXml.CodeSectionGuid, xml);
		Assert.Contains(DebugBreakpointXml.ModuleSectionGuid, xml);
		Assert.Contains("BPL", xml);

		var imported = DebugBreakpointXml.Deserialize(xml);
		Assert.Empty(imported.Errors);
		Assert.Equal(2, imported.CodeBreakpoints.Count);
		var roundCode = imported.CodeBreakpoints[0];
		Assert.Equal(code.FilePath, roundCode.FilePath);
		Assert.Equal(code.Line, roundCode.Line);
		Assert.False(roundCode.Enabled);
		Assert.Equal(code.Condition, roundCode.Condition);
		Assert.Equal(1, roundCode.ConditionKind);
		Assert.Equal(code.HitCondition, roundCode.HitCondition);
		Assert.Equal(code.Filter, roundCode.Filter);
		Assert.Equal(code.LogMessage, roundCode.LogMessage);
		Assert.False(roundCode.ContinueOnHit);
		Assert.Equal(code.Labels, roundCode.Labels);
		Assert.Equal(function.FunctionName, imported.CodeBreakpoints[1].FunctionName);
		var roundModule = Assert.Single(imported.ModuleBreakpoints);
		Assert.Equal(module.NamePattern, roundModule.NamePattern);
		Assert.Equal(module.PathPattern, roundModule.PathPattern);
		Assert.Equal(module.Order, roundModule.Order);
		Assert.Equal(module.Kind, roundModule.Kind);
		Assert.Equal(module.FunctionName, roundModule.FunctionName);
		Assert.Equal(module.IsDynamic, roundModule.IsDynamic);
		Assert.Equal(module.IsInMemory, roundModule.IsInMemory);
		Assert.Equal(module.IsLoaded, roundModule.IsLoaded);
		Assert.Equal(module.ModuleLoadOrder, roundModule.ModuleLoadOrder);
		Assert.Equal(module.AppDomainName, roundModule.AppDomainName);
		Assert.Equal(module.ProcessName, roundModule.ProcessName);

		// Baseline dnSpy XML format (BPL token/offset, no FilePath/Line) resolves through the legacy resolver.
		string baselineXml = """
<settings>
  <section _="FBC6039C-8A7A-49DC-9C32-52C1B73DE0A3">
    <section _="Breakpoint" IsEnabled="True">
      <section _="BPL" __BPT="DotNet" Token="100663297" Offset="16" AssemblyFullName="App, Version=1.0.0.0" ModuleName="App.dll" ModuleNameOnly="False" />
      <section _="Condition" Kind="IsTrue" Condition="i == 3" />
      <section _="HitCount" Kind="GreaterThanOrEquals" Count="2" />
      <section _="Filter" Filter="ThreadId == 4" />
      <section _="Trace" Message="hit {i}" Continue="False" />
      <section _="Labels" Labels="base, keep" />
    </section>
  </section>
  <section _="A7C5956E-593B-4B04-A237-F837CF17E44E">
    <section _="Breakpoint" IsEnabled="False" ModuleName="Unity*.dll" IsDynamic="True" IsLoaded="False" LoadOrder="3" AppDomainName="Unity" ProcessName="Game" />
  </section>
</settings>
""";
		bool resolverCalled = false;
		var baseline = DebugBreakpointXml.Deserialize(baselineXml, (module, assembly, token, offset) =>
		{
			resolverCalled = true;
			Assert.Equal("App.dll", module);
			Assert.Equal(100663297u, token);
			Assert.Equal(16u, offset);
			return new SavedDebugBreakpoint { FilePath = "/src/App.cs", Line = 7, Enabled = true };
		});
		Assert.True(resolverCalled);
		Assert.Empty(baseline.Errors);
		var baseCode = Assert.Single(baseline.CodeBreakpoints);
		Assert.Equal("/src/App.cs", baseCode.FilePath);
		Assert.Equal(7, baseCode.Line);
		Assert.Equal("i == 3", baseCode.Condition);
		Assert.Equal(">= 2", baseCode.HitCondition);
		Assert.Equal("ThreadId == 4", baseCode.Filter);
		Assert.Equal("hit {i}", baseCode.LogMessage);
		Assert.False(baseCode.ContinueOnHit);
		Assert.Equal("base, keep", baseCode.Labels);
		var baseModule = Assert.Single(baseline.ModuleBreakpoints);
		Assert.False(baseModule.Enabled);
		Assert.Equal("Unity*.dll", baseModule.NamePattern);
		Assert.True(baseModule.IsDynamic);
		Assert.False(baseModule.IsLoaded);
		Assert.Equal(3, baseModule.ModuleLoadOrder);
		Assert.Equal("Unity", baseModule.AppDomainName);
		Assert.Equal("Game", baseModule.ProcessName);

		var invalid = DebugBreakpointXml.Deserialize("<not-xml");
		Assert.NotEmpty(invalid.Errors);
		var empty = DebugBreakpointXml.Deserialize("");
		Assert.NotEmpty(empty.Errors);
	}

	[Fact]
	public async Task MonoDebuggerService_WithoutSessionReportsRealUnsupportedOperationsAndEngineRouting()
	{
		using var mono = new MonoDebuggerService();
		Assert.Null(mono.CurrentSession);
		Assert.Contains("C#", mono.EvaluatorLanguages);
		Assert.Contains("Visual Basic", mono.EvaluatorLanguages);
		Assert.False(mono.IsStopped);
		var ranges = await mono.GetModuleRangesAsync();
		Assert.False(ranges.Success);
		var gotoResult = await mono.GotoTargetsAsync("/tmp/x.cs", 1);
		Assert.False(gotoResult.Success);
		Assert.True(gotoResult.Unsupported);
		var next = await mono.SetNextStatementAsync(1, "/tmp/x.cs", 1);
		Assert.False(next.Success);
		Assert.True(next.Unsupported);
		var unwind = await mono.UnwindToFrameAsync(1, 1);
		Assert.False(unwind.Success);
		var enc = await mono.ApplyEditAndContinueAsync(Array.Empty<DebugManagedEdit>());
		Assert.False(enc.Success);
		var freeze = await mono.FreezeThreadAsync(1);
		Assert.False(freeze.Success);
		Assert.False(freeze.Supported);
		var write = await mono.WriteMemoryAsync(0x1000, new byte[] { 1, 2 });
		Assert.False(write.Success);
		var eval = await mono.EvaluateAsync(123, "1");
		Assert.False(eval.Success);

		var extension = new global::DnSpy.Extension.Debugger.DebuggerExtension();
		Assert.IsType<MultiEngineDebuggerService>(extension.Debugging);
		Assert.IsType<MonoDebuggerService>(extension.CreateDebugSession(DebugProgramEngines.Unity));
		Assert.IsType<MonoDebuggerService>(extension.CreateDebugSession(DebugProgramEngines.UnityConnect));
		Assert.IsType<DapDebuggerService>(extension.CreateDebugSession(DebugProgramEngines.DotNet));
		Assert.IsType<MultiEngineDebuggerService>(extension.CreateDebugSession());
	}

	[Fact]
	public async Task DapDebuggerService_EvaluatesVisualBasicExpressionsLive()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string sampleAssembly = typeof(DnSpy.SampleConsole.Program).Assembly.Location;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int addLine = DnSpy.SampleConsole.Program.AddBreakpointLine;
		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		try
		{
			await service.SetBreakpointsAsync(sourcePath, new[] { addLine });
			await service.LaunchAsync(sampleAssembly, null, sampleDirectory, false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);

			var vbArithmetic = await service.EvaluateInLanguageAsync(frames[0].Id, "a + b * 2", "Visual Basic");
			Assert.True(vbArithmetic.Success, vbArithmetic.Error);
			Assert.Equal("8", vbArithmetic.Result);
			var vbComparison = await service.EvaluateInLanguageAsync(frames[0].Id, "a <> b", "Visual Basic");
			Assert.True(vbComparison.Success, vbComparison.Error);
			Assert.Equal("true", vbComparison.Result);
			var vbLogical = await service.EvaluateInLanguageAsync(frames[0].Id, "Not (a > b) AndAlso b > a", "Visual Basic");
			Assert.True(vbLogical.Success, vbLogical.Error);
			Assert.Equal("true", vbLogical.Result);
			var vbError = await service.EvaluateInLanguageAsync(frames[0].Id, "1 +", "Visual Basic");
			Assert.False(vbError.Success);
			Assert.False(string.IsNullOrWhiteSpace(vbError.Error));
			var csharp = await service.EvaluateInLanguageAsync(frames[0].Id, "a + b", "C#");
			Assert.True(csharp.Success, csharp.Error);
			Assert.Equal("5", csharp.Result);
		}
		finally
		{
			await service.TerminateAsync();
			service.Dispose();
		}
	}

	private static string FindSampleSource()
	{
		string sampleAssembly = typeof(DnSpy.SampleConsole.Program).Assembly.Location;
		var current = new DirectoryInfo(Path.GetDirectoryName(sampleAssembly)!);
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
}
