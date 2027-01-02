using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DnSpy.Core;
using DnSpy.Extension.Mcp;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class McpTargetTokenParityTests
{
    private static string SampleAssemblyPath => Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");

    private static JsonObject Args(params (string Key, object? Value)[] pairs)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in pairs)
            obj[key] = value is null ? null : JsonValue.Create(value.ToString());
        return obj;
    }

    private static string Token(dnlib.DotNet.IMDTokenProvider token) =>
        "0x" + ((uint)token.MDToken.Raw).ToString("X8", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Mcp_TypeAndMemberTokenTargetsValidateOwnershipAndKind()
    {
        Assert.True(File.Exists(SampleAssemblyPath));
        using var service = new McpToolService();
        await service.InvokeAsync("load_assembly", Args(("path", SampleAssemblyPath)));
        var assembly = Assert.Single(service.Workspace.Assemblies);
        var taskBoard = assembly.Module.GetTypes().First(t => t.FullName == "DnSpy.SampleLibrary.TaskBoard");
        var workItem = assembly.Module.GetTypes().First(t => t.FullName == "DnSpy.SampleLibrary.WorkItem");
        var foreignFieldToken = Token(workItem.Fields.First());

        // Type arguments accept metadata tokens (documented MCP target syntax).
        var byToken = await service.InvokeAsync("decompile_type",
            Args(("assembly", "DnSpy.SampleLibrary"), ("type", Token(taskBoard)), ("language", "il")));
        Assert.Contains("TaskBoard", byToken);

        // A field token must not be accepted as a type token.
        var badType = await Assert.ThrowsAsync<McpToolException>(() => service.InvokeAsync("list_members",
            Args(("assembly", "DnSpy.SampleLibrary"), ("type", foreignFieldToken))));
        Assert.Contains("not a type token", badType.Message);

        // A member token belonging to another type is rejected by method_token and analyze.
        var badMethod = await Assert.ThrowsAsync<McpToolException>(() => service.InvokeAsync("decompile_method",
            Args(("assembly", "DnSpy.SampleLibrary"), ("type", "DnSpy.SampleLibrary.TaskBoard"), ("method_token", foreignFieldToken))));
        Assert.Contains("No method in", badMethod.Message);

        var badAnalyze = await Assert.ThrowsAsync<McpToolException>(() => service.InvokeAsync("analyze",
            Args(("assembly", "DnSpy.SampleLibrary"), ("target", "DnSpy.SampleLibrary.TaskBoard::" + foreignFieldToken))));
        Assert.Contains("No member with token", badAnalyze.Message);

        // A nested type token passed after Type:: is not a member of that type.
        var nested = assembly.Module.GetTypes().First(t => t.IsNested && t.DeclaringType is not null);
        Assert.NotNull(nested);
        var declaring = DisplayFormatter.FormatTypeDefFullName(nested.DeclaringType!);
        var badNested = await Assert.ThrowsAsync<McpToolException>(() => service.InvokeAsync("analyze",
            Args(("assembly", "DnSpy.SampleLibrary"), ("target", declaring + "::" + Token(nested)))));
        Assert.Contains("No member with token", badNested.Message);
    }
}
