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

	[Fact]
	public void WindowsProcessDetection_ClassifiesManagedEnginesFromModules()
	{
		var core = DebuggerProcessClassifier.Classify("MyApp", "C:\\bin\\MyApp.exe", new[] { "MyApp.exe", "coreclr.dll", "hostfxr.dll" }, "C:\\bin\\MyApp.exe");
		Assert.True(core.IsDotNet);
		Assert.False(core.IsMono);
		Assert.False(core.IsUnity);
		Assert.Equal(DebugProgramEngines.DotNet, core.EngineId);

		var framework = DebuggerProcessClassifier.Classify("MyFrameworkApp", "C:\\bin\\MyFrameworkApp.exe", new[] { "clr.dll", "mscorwks.dll" }, "C:\\bin\\MyFrameworkApp.exe");
		Assert.True(framework.IsDotNet);
		Assert.False(framework.IsMono);
		Assert.Equal(DebugProgramEngines.DotNetFramework, framework.EngineId);

		var mono = DebuggerProcessClassifier.Classify("Game", "mono Game.exe", new[] { "libmonosgen-2.0.so" }, "/usr/bin/mono");
		Assert.True(mono.IsMono);
		Assert.Equal(DebugProgramEngines.DotNetFramework, mono.EngineId);

		var unity = DebuggerProcessClassifier.Classify("MyGame", "", new[] { "UnityPlayer.dll", "GameAssembly.dll" }, "C:\\Game\\MyGame.exe");
		Assert.True(unity.IsUnity);
		Assert.Equal(DebugProgramEngines.UnityConnect, unity.EngineId);

		var native = DebuggerProcessClassifier.Classify("notepad", "notepad.exe", new[] { "notepad.exe", "kernel32.dll" }, "notepad.exe");
		Assert.False(native.IsDotNet);
		Assert.Null(native.EngineId);

		var agent = DebuggerProcessClassifier.ParseDebuggerAgent("Unity.exe --debugger-agent=transport=dt_socket,server=y,address=127.0.0.1:56234");
		Assert.Equal("127.0.0.1", agent.Address);
		Assert.Equal(56234, agent.Port);
	}

	[Fact]
	public void DapExceptionSettingsMatcher_BaselineAndDapSemantics()
	{
		var empty = new DapExceptionSettings(Array.Empty<string>());
		Assert.True(DapExceptionSettingsMatcher.ShouldBreak(empty, "System.InvalidOperationException", isUnhandled: true, thrownModuleName: "App.dll"));
		Assert.False(DapExceptionSettingsMatcher.ShouldBreak(empty, "System.InvalidOperationException", isUnhandled: false, thrownModuleName: "App.dll"));
		Assert.False(DapExceptionSettingsMatcher.ShouldBreak(empty with { IgnoreUnhandledExceptions = true }, "System.InvalidOperationException", isUnhandled: true, thrownModuleName: "App.dll"));

		var perType = new DapExceptionSettings(Array.Empty<string>(), new[] { new DapExceptionFilterOption("all", "System.ArgumentOutOfRangeException") });
		Assert.True(DapExceptionSettingsMatcher.ShouldBreak(perType, "System.ArgumentOutOfRangeException", false, "App.dll"));
		Assert.False(DapExceptionSettingsMatcher.ShouldBreak(perType, "System.InvalidOperationException", false, "App.dll"));

		var all = new DapExceptionSettings(new[] { "all" });
		Assert.True(DapExceptionSettingsMatcher.ShouldBreak(all, "System.Exception", false, "mscorlib.dll"));

		var conditioned = new DapExceptionSettings(
			Array.Empty<string>(),
			new[] { new DapExceptionFilterOption("all", "System.ArgumentException") },
			new[] { new DapExceptionConditionSpec("System.ArgumentException", true, new[] { new DebuggerExceptionCondition(DebuggerExceptionConditionKind.ModuleNameNotEquals, "System.*") }) });
		Assert.True(DapExceptionSettingsMatcher.ShouldBreak(conditioned, "System.ArgumentException", false, "App.dll"));
		Assert.False(DapExceptionSettingsMatcher.ShouldBreak(conditioned, "System.ArgumentException", false, "System.Private.CoreLib.dll"));

		var userUnhandled = new DapExceptionSettings(new[] { "user-unhandled" });
		Assert.True(DapExceptionSettingsMatcher.ShouldBreak(userUnhandled, "System.Exception", false, "App.dll", isUserUnhandled: true));
		Assert.False(DapExceptionSettingsMatcher.ShouldBreak(userUnhandled, "System.Exception", false, "App.dll", isUserUnhandled: false));
	}

	[Fact]
	public async Task MonoDebuggerService_CapabilitiesAndExceptionRequestPlanning()
	{
		using var mono = new MonoDebuggerService();
		var caps = mono.BuildCapabilities();
		Assert.True(caps.SupportsReadMemoryRequest);
		Assert.True(caps.SupportsWriteMemoryRequest);
		Assert.True(caps.SupportsDisassembleRequest);
		Assert.True(caps.SupportsExceptionFilterOptions);
		Assert.True(caps.ExceptionFilters.Any(f => f.Filter == "all"));
		Assert.False(caps.SupportsGotoTargetsRequest);
		Assert.False(caps.SupportsEditAndContinue);
		Assert.False(caps.SupportsFreezeThread);
		Assert.False(caps.SupportsThawThread);
		Assert.False(caps.SupportsReloadAllMethodBodies);

		Assert.False(MonoDebuggerService.NeedsCaughtExceptionEvents(new DapExceptionSettings(Array.Empty<string>())));
		Assert.True(MonoDebuggerService.NeedsCaughtExceptionEvents(new DapExceptionSettings(new[] { "all" })));
		Assert.True(MonoDebuggerService.NeedsCaughtExceptionEvents(new DapExceptionSettings(Array.Empty<string>(), new[] { new DapExceptionFilterOption("all", "System.Exception") })));
		Assert.False(MonoDebuggerService.NeedsCaughtExceptionEvents(new DapExceptionSettings(new[] { "uncaught" }, null, null, IgnoreUnhandledExceptions: true)));

		var reload = await mono.ReloadAllMethodBodiesAsync();
		Assert.False(reload.Success);
		Assert.False(reload.Supported);
		Assert.NotNull(reload.Error);
	}

	[Fact]
	public void MonoLaunchArguments_PutTargetBeforeProgramArguments()
	{
		var args = MonoDebuggerService.BuildMonoLaunchArguments("/tmp/App.exe", "127.0.0.1", 55555, "--flag value \"two words\"");
		Assert.Equal(new[] { "--debug", "--debugger-agent=transport=dt_socket,server=y,address=127.0.0.1:55555", "/tmp/App.exe", "--flag", "value", "two words" }, args);
		int targetIndex = args.ToList().IndexOf("/tmp/App.exe");
		Assert.True(targetIndex > 1);
		Assert.True(targetIndex < args.ToList().IndexOf("--flag"));
	}

	[Fact]
	public void EngineCapabilities_CorDebugAdvertisesImplementedOperations()
	{
		var caps = DebuggerEngineCapabilities.CorDebug();
		Assert.True(caps.SupportsGotoTargetsRequest);
		Assert.True(caps.SupportsEditAndContinue);
		Assert.True(caps.SupportsReloadAllMethodBodies);
		Assert.True(caps.SupportsFreezeThread);
		Assert.True(caps.SupportsThawThread);
		Assert.True(caps.SupportsReadMemoryRequest);
		Assert.True(caps.SupportsWriteMemoryRequest);
		Assert.True(caps.SupportsDisassembleRequest);
		Assert.False(caps.SupportsUnwindToFrame);
		Assert.True(caps.ExceptionFilters.Any(f => f.Filter == "all"));
		Assert.True(caps.ExceptionFilters.Any(f => f.Filter == "unhandled"));
	}

	[Fact]
	public void ModuleEntryResolver_ResolvesModuleCctorAndEntryPoint()
	{
		string sample = typeof(DnSpy.SampleConsole.Program).Assembly.Location;
		var entries = DebuggerModuleEntryResolver.Resolve(sample);
		Assert.Contains(entries, e => !e.IsModuleCctor && e.Token != 0 && e.FunctionName.EndsWith("::Main", StringComparison.Ordinal));

		string temp = Path.Combine(Path.GetTempPath(), "dnspy-modinit-" + Guid.NewGuid().ToString("N") + ".dll");
		try
		{
			string source = "using System.Runtime.CompilerServices; internal static class Init { [ModuleInitializer] internal static void Run() { } }";
			var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source);
			var refs = new[]
			{
				Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
				Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.ModuleInitializerAttribute).Assembly.Location),
			};
			var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("ModInit", new[] { tree }, refs,
				new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
			using (var output = File.Create(temp))
			{
				var emit = compilation.Emit(output);
				Assert.True(emit.Success, string.Join("; ", emit.Diagnostics));
			}
			var resolved = DebuggerModuleEntryResolver.Resolve(temp);
			Assert.Contains(resolved, e => e.IsModuleCctor && e.FunctionName == "<Module>::.cctor" && e.Token != 0);
		}
		finally
		{
			try { File.Delete(temp); } catch { }
		}
	}

	[Fact]
	public void EncLineUpdatesParser_AndArrayIndexMath_AreCorrect()
	{
		byte[] payload = System.Text.Encoding.UTF8.GetBytes("0x06000001|12|C:\\src\\App.cs|14|5\n16|0|/src/Other.cs|20\n");
		var updates = DebuggerEnCLineUpdateParser.Parse(payload, "/src");
		Assert.Equal(2, updates.Count);
		Assert.Equal(0x06000001, updates[0].MethodToken);
		Assert.Equal(12, updates[0].Offset);
		Assert.Equal(14, updates[0].Line);
		Assert.Equal(5, updates[0].Column);
		Assert.Equal(20, updates[1].Line);
		Assert.Equal(1, updates[1].Column);
		Assert.Empty(DebuggerEnCLineUpdateParser.Parse(new byte[] { 0, 1, 2, 3 }, "/src"));

		Assert.Equal(5, DebuggerArrayIndexMath.ToLinearIndex(new[] { 2, 3 }, new[] { 0, 0 }, new[] { 1, 2 }));
		Assert.Equal(new[] { 1, 2 }, DebuggerArrayIndexMath.ToCoordinates(new[] { 2, 3 }, new[] { 0, 0 }, 5));
		Assert.Equal(0, DebuggerArrayIndexMath.ToLinearIndex(new[] { 2, 3 }, new[] { 1, -2 }, new[] { 1, -2 }));
		Assert.Equal(5, DebuggerArrayIndexMath.ToLinearIndex(new[] { 2, 3 }, new[] { 1, -2 }, new[] { 2, 0 }));
		Assert.Throws<IndexOutOfRangeException>(() => DebuggerArrayIndexMath.ToLinearIndex(new[] { 2, 3 }, new[] { 0, 0 }, new[] { 2, 0 }));
	}

	private sealed class FakeConfigTarget : IDebuggerConfigurationTarget
	{
		public int ImportCount;
		public DebuggerConfigurationSnapshot? LastImport;
		public string? LastCodeFile;
		public IReadOnlyList<DapBreakpointSpec>? LastCode;
		public IReadOnlyList<DapFunctionBreakpointSpec>? LastFunctions;
		public IReadOnlyList<DapModuleBreakpointSpec>? LastModules;
		public DapExceptionSettings? LastExceptions;

		public Task ApplyCodeBreakpointsFromHubAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			LastCodeFile = filePath;
			LastCode = breakpoints;
			return Task.CompletedTask;
		}

		public Task ApplyFunctionBreakpointsFromHubAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			LastFunctions = breakpoints;
			return Task.CompletedTask;
		}

		public Task ApplyModuleBreakpointsFromHubAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			LastModules = breakpoints;
			return Task.CompletedTask;
		}

		public Task ApplyExceptionSettingsFromHubAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
		{
			LastExceptions = settings;
			return Task.CompletedTask;
		}

		public void ImportConfigurationSnapshot(DebuggerConfigurationSnapshot snapshot)
		{
			ImportCount++;
			LastImport = snapshot;
		}
	}

	[Fact]
	public async Task ConfigurationHub_BroadcastsGlobalStateAndAppliesToNewTargets()
	{
		var hub = new DebuggerConfigurationHub();
		var a = new FakeConfigTarget();
		var b = new FakeConfigTarget();
		hub.Register(a);
		hub.Register(b);
		Assert.Equal(1, a.ImportCount);
		Assert.Equal(1, b.ImportCount);

		var specs = new[] { new DapBreakpointSpec(12, Condition: "x > 0") };
		await hub.PublishCodeBreakpointsAsync(a, "/tmp/App.cs", specs);
		Assert.Equal("/tmp/App.cs", b.LastCodeFile);
		Assert.Equal(12, Assert.Single(b.LastCode!).Line);
		Assert.Null(a.LastCode); // origin applies locally; hub only broadcasts to other sessions

		var functions = new[] { new DapFunctionBreakpointSpec("App.Main::Run") };
		await hub.PublishFunctionBreakpointsAsync(a, functions);
		Assert.Equal("App.Main::Run", Assert.Single(b.LastFunctions!).Name);

		var modules = new[] { new DapModuleBreakpointSpec("*.dll", Order: 2) };
		await hub.PublishModuleBreakpointsAsync(a, modules);
		Assert.Equal("*.dll", Assert.Single(b.LastModules!).NamePattern);

		var exceptions = new DapExceptionSettings(new[] { "all" }, IgnoreUnhandledExceptions: true);
		await hub.PublishExceptionSettingsAsync(a, exceptions);
		Assert.True(b.LastExceptions!.BreakOnAll);
		Assert.True(b.LastExceptions.IgnoreUnhandledExceptions);

		var c = new FakeConfigTarget();
		hub.Register(c);
		Assert.Equal(1, c.ImportCount);
		var snapshot = c.LastImport!;
		Assert.Equal("/tmp/App.cs", Assert.Single(snapshot.CodeBreakpoints).FilePath);
		Assert.Equal("App.Main::Run", Assert.Single(snapshot.FunctionBreakpoints).Name);
		Assert.Equal("*.dll", Assert.Single(snapshot.ModuleBreakpoints).NamePattern);
		Assert.True(snapshot.ExceptionSettings!.IgnoreUnhandledExceptions);
	}

	[Fact]
	public void AttachRequest_ResolvesExplicitEngineAndAgentMetadata()
	{
		using var multi = new MultiEngineDebuggerService();
		var request = multi.ResolveAttachRequest(Environment.ProcessId, new DebuggerAttachRequest(
			Environment.ProcessId,
			DebugProgramEngines.UnityConnect,
			ConnectionAddress: "127.0.0.1",
			ConnectionPort: 55666,
			ProcessIsSuspended: true));
		Assert.Equal(Environment.ProcessId, request.ProcessId);
		Assert.Equal(DebugProgramEngines.UnityConnect, request.EngineId);
		Assert.Equal("127.0.0.1", request.ConnectionAddress);
		Assert.Equal(55666, request.ConnectionPort);
		Assert.True(request.ProcessIsSuspended);
	}
}
