using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class VisualBasicDecompilerTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
    {
        var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
        return (workspace, assembly);
    }

    [Fact]
    public void VisualBasic_DecompileType_ProducesReadableVb_WithMethodsAsyncLinqCommentsAndTokens()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
            Assert.NotNull(typeNode);
            var methodNode = typeNode!.GetChildren().First(n =>
                n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

            var result = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);

            Assert.True(result.Success, result.Error);
            Assert.Equal(DecompilerLanguage.VisualBasic, result.Language);
            Assert.Equal("VB", result.LanguageDisplayName);
            Assert.Contains("Imports System.Threading.Tasks", result.Text);
            Assert.Contains("Public NotInheritable Class TaskBoard", result.Text);
            Assert.Contains("Public Async Function BuildReportAsync", result.Text);
            Assert.Contains("Await ", result.Text);
            Assert.Contains("From g In items.GroupByPriority()", result.Text);
            Assert.Contains("''' <summary>Small service that exercises", result.Text);
            Assert.Contains("' Token: 0x", result.Text);
            Assert.DoesNotContain("// Token:", result.Text);
            Assert.DoesNotContain("public sealed class TaskBoard", result.Text);

            // Token→line map is rebuilt from the converted VB token comments and covers the
            // declaring type and member tokens (including getter/setter/accessor aliases).
            Assert.NotNull(result.TokenLines);
            Assert.True(result.TokenLines!.Count > 0);
            int? typeLine = result.GetTokenLine(typeNode.Token);
            Assert.NotNull(typeLine);
            Assert.InRange(typeLine!.Value, 1, result.Text.Split('\n').Length);
            int? methodLine = result.GetTokenLine(methodNode.Token);
            Assert.NotNull(methodLine);
            var lines = result.Text.Split('\n');
            Assert.Contains("BuildReportAsync", lines[methodLine!.Value - 1]);

            // Cached second call returns the same shape.
            workspace.Decompiler.Preferences.ShowTokenAndRvaComments = true;
            var again = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(again.Success, again.Error);
            Assert.Equal(result.Text, again.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_DecompileWorkItem_HasPropertiesConstructorAndComment()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
            var result = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.Contains("Public NotInheritable Class WorkItem", result.Text);
            Assert.Contains("''' <summary>Describes a unit of work tracked by the sample task board.</summary>", result.Text);
            Assert.Contains("Public Property Id As Integer", result.Text);
            Assert.Contains("Public Property Title As String = \"\"", result.Text);
            Assert.Contains("Public Sub New(id As Integer, title As String, Optional priority As Priority = Priority.Normal)", result.Text);
            Assert.Contains("Public Function IsOverdue(now As Date) As Boolean", result.Text);
            Assert.Contains("End Class", result.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_DecompileType_PreservesEventsFieldsInterfacesAndAttributes()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
            var result = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.Contains("Implements ITaskRepository", result.Text);
            Assert.Contains("Public Event ItemAdded As EventHandler(Of WorkItem)", result.Text);
            Assert.Contains("Public Event ItemRemoved As EventHandler(Of Integer)", result.Text);
            Assert.Contains("Private ReadOnly _items As ConcurrentDictionary(Of Integer, WorkItem)", result.Text);
            Assert.Contains("Public ReadOnly Property Count As Integer", result.Text);
            Assert.Contains("Public Function GetAllAsync", result.Text);
            Assert.Contains("Implements ITaskRepository.GetAllAsync", result.Text);
            // The [EnumeratorCancellation] parameter attribute is converted to VB attribute syntax.
            Assert.Contains("EnumeratorCancellation", result.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_DecompileWholeModule_Succeeds_WithTypesAndTokenComments()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var result = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.Contains("Namespace DnSpy.SampleLibrary", result.Text);
            Assert.Contains("Public NotInheritable Class TaskBoard", result.Text);
            Assert.Contains("Public NotInheritable Class WorkItem", result.Text);
            Assert.Contains("Public NotInheritable Class InMemoryTaskRepository", result.Text);
            Assert.Contains("' Token: 0x", result.Text);
            Assert.DoesNotContain("// Token:", result.Text);
            // Assembly/module attributes are emitted as native VB attribute blocks.
            Assert.Contains("<Assembly: AssemblyTitle(\"DnSpy.SampleLibrary\")>", result.Text);
            Assert.DoesNotContain("' Assembly-level attributes", result.Text);
            Assert.DoesNotContain("[assembly:", result.Text);
            Assert.True(result.Text.Split('\n').Length > 100);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_Options_HexadecimalAndIndentationApply()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            workspace.Decompiler.Preferences.ShowTokenAndRvaComments = false;
            var defaults = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(defaults.Success, defaults.Error);
            Assert.Contains("\tPublic NotInheritable Class TaskBoard", defaults.Text);
            Assert.Contains("\t\tPublic Sub New", defaults.Text);
            Assert.DoesNotContain("&H64", defaults.Text);

            workspace.Decompiler.Preferences.HexadecimalNumbers = true;
            workspace.Decompiler.Preferences.IndentationString = "  ";
            var changed = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(changed.Success, changed.Error);
            Assert.Contains("\n  Public NotInheritable Class TaskBoard", changed.Text);
            Assert.Contains("\n    Public Sub New", changed.Text);
            Assert.DoesNotContain("\tPublic Sub New", changed.Text);
            Assert.Contains("&H64", changed.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_TokenCommentsCanBeDisabled()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            workspace.Decompiler.Preferences.ShowTokenAndRvaComments = false;
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            var result = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.DoesNotContain("Token: 0x", result.Text);
            Assert.Null(result.TokenLines);
            Assert.Contains("Public NotInheritable Class TaskBoard", result.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void VisualBasic_ParseTokenLines_MapsTokensToFollowingDeclaration()
    {
        var text = string.Join("\n", new[]
        {
            "Imports System",
            "' Token: 0x02000001 RID: 1",
            "Public Class Foo",
            "    ' Token: 0x06000001 RID: 1 RVA: 0x00001",
            "    Public Sub Bar()",
            "    End Sub",
            "End Class",
        });
        var map = VisualBasicDecompiler.ParseTokenLines(text);
        Assert.Equal(3, map[0x02000001]);
        Assert.Equal(5, map[0x06000001]);
    }

    [Fact]
    public void VisualBasic_DecompileMemberMethod_FallsBackToReadableErrorOrVbOutput()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            var methodNode = typeNode.GetChildren().First(n =>
                n.Kind == AssemblyNodeKind.Method && n.Name == "Subscribe");
            var result = workspace.Decompiler.Decompile(assembly, methodNode.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.Contains("Public Sub Subscribe(listener As Action(Of String))", result.Text);
            Assert.Contains("_listeners.Add(listener)", result.Text);
            Assert.Contains("' Token: 0x", result.Text);
            Assert.DoesNotContain("SurroundingClass", result.Text);
            Assert.DoesNotContain("__DnSpyVbMemberContainer", result.Text);
            Assert.DoesNotContain("Conversion failed", result.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }
}
