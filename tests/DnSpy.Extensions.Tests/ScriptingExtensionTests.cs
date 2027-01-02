using DnSpy.Extensions;
using DnSpy.Extension.Scripting;
using Xunit;

namespace DnSpy.Extensions.Tests;

public class ScriptingExtensionTests
{
    private static async Task<ScriptExecutionResult> RunAsync(
        ScriptingExtension extension,
        string code,
        params string[] referencePaths)
    {
        return await extension.ExecuteAsync(code, referencePaths);
    }

    [Fact]
    public async Task Evaluate_SimpleExpression_ReturnsResult()
    {
        var extension = new ScriptingExtension();

        var result = await RunAsync(extension, "1 + 2");

        Assert.True(result.Success, result.Error);
        Assert.Null(result.Error);
        Assert.Contains("3", result.ReturnValues);
        Assert.Contains("3", result.Output);
    }

    [Fact]
    public async Task Execute_StateIsPreservedBetweenSnippets()
    {
        var extension = new ScriptingExtension();

        var declare = await RunAsync(extension, "var x = 10;");
        Assert.True(declare.Success, declare.Error);

        var multiply = await RunAsync(extension, "x * 2");
        Assert.True(multiply.Success, multiply.Error);
        Assert.Contains("20", multiply.ReturnValues);
    }

    [Fact]
    public async Task Execute_ConsoleOutputIsCaptured()
    {
        var extension = new ScriptingExtension();

        var result = await RunAsync(extension, "Console.WriteLine(\"hello repl\");");

        Assert.True(result.Success, result.Error);
        Assert.Contains("hello repl", result.Output);
    }

    [Fact]
    public async Task ConcurrentSessions_CaptureOwnConsoleOutput()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-script-console-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var readyA = Path.Combine(dir, "a.ready");
            var readyB = Path.Combine(dir, "b.ready");
            static string MakeScript(string own, string other, string marker) =>
                $"System.IO.File.WriteAllText(@\"{own}\", \"ready\"); " +
                $"var deadline = System.DateTime.UtcNow.AddSeconds(15); " +
                $"while (!System.IO.File.Exists(@\"{other}\") && System.DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(5); " +
                $"Console.WriteLine(\"{marker}\");";

            using var sessionA = new ScriptingSession("C#");
            using var sessionB = new ScriptingSession("C#");
            var options = new ScriptExecutionOptions { LoadConfig = false };
            var taskA = sessionA.ExecuteAsync(MakeScript(readyA, readyB, "alpha-console"), options);
            var taskB = sessionB.ExecuteAsync(MakeScript(readyB, readyA, "beta-console"), options);
            var results = await Task.WhenAll(taskA, taskB).WaitAsync(TimeSpan.FromSeconds(60));

            Assert.True(results[0].Success, results[0].Error);
            Assert.True(results[1].Success, results[1].Error);
            Assert.Contains("alpha-console", results[0].Output);
            Assert.DoesNotContain("beta-console", results[0].Output);
            Assert.Contains("beta-console", results[1].Output);
            Assert.DoesNotContain("alpha-console", results[1].Output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Execute_CompileError_FailsAndPreservesState()
    {
        var extension = new ScriptingExtension();

        var declare = await RunAsync(extension, "var x = 10;");
        Assert.True(declare.Success, declare.Error);

        var invalid = await RunAsync(extension, "this is not valid c#");
        Assert.False(invalid.Success);
        Assert.NotNull(invalid.Error);
        Assert.Contains("error", invalid.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(invalid.ReturnValues);

        var valid = await RunAsync(extension, "x + 1");
        Assert.True(valid.Success, valid.Error);
        Assert.Contains("11", valid.ReturnValues);
    }

    [Fact]
    public async Task Execute_RuntimeException_FailsWithError()
    {
        var extension = new ScriptingExtension();

        var result = await RunAsync(extension, "throw new InvalidOperationException(\"boom\");");

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Contains("boom", result.Error);
        Assert.Empty(result.ReturnValues);
    }

    [Fact]
    public async Task Reset_ClearsPreviousVariables()
    {
        var extension = new ScriptingExtension();

        var declare = await RunAsync(extension, "var y = 5;");
        Assert.True(declare.Success, declare.Error);

        extension.Reset();

        var result = await RunAsync(extension, "y");
        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Execute_ReferencesLoadedSampleAssembly()
    {
        var extension = new ScriptingExtension();
        var samplePath = typeof(DnSpy.SampleLibrary.WorkItem).Assembly.Location;

        var result = await RunAsync(
            extension,
            "new DnSpy.SampleLibrary.WorkItem(7, \"demo\").ToString()",
            samplePath);

        Assert.True(result.Success, result.Error);
        var text = string.Join("\n", result.ReturnValues) + "\n" + result.Output;
        Assert.Contains("#7", text);
        Assert.Contains("demo", text);
    }

    [Fact]
    public void Extension_MetadataAndInitialize_RegistersFeatures()
    {
        var extension = new ScriptingExtension();
        var host = new FakeExtensionHost();

        extension.Initialize(host);

        Assert.Equal("DnSpy.Scripting.Roslyn", extension.Id);
        Assert.Equal("C# Scripting", extension.Name);
        Assert.Equal(DnSpy.Core.ProductInfo.Version, extension.Version);
        Assert.Equal("Scripting", extension.Category);
        Assert.Contains("Roslyn", extension.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, host.Features.Count);
        Assert.Contains(host.Features, f => f.Id == "scripting-repl");
        Assert.Contains(host.Features, f => f.Id == "scripting-assemblies");
        Assert.Contains(host.Features, f => f.Id == "scripting-reset");
        Assert.All(host.Features, f => Assert.Equal("Scripting", f.Category));
        Assert.NotEmpty(host.Logs);
    }

    private sealed class FakeExtensionHost : IExtensionHost
    {
        public string AppVersion => "1.0.0-test";
        public List<ExtensionFeature> Features { get; } = [];
        public List<(string Message, ExtensionLogLevel Level)> Logs { get; } = [];

        public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);

        public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) =>
            Logs.Add((message, level));
    }
}
