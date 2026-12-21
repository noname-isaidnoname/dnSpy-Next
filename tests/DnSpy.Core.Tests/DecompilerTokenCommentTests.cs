using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class DecompilerTokenCommentTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
		return (workspace, assembly);
	}

	private static TypeDef FindType(LoadedAssembly assembly, string name) =>
		assembly.Module.GetTypes().First(t => t.Name?.String == name);

	private static MethodDef FindMethod(TypeDef type, string name) =>
		type.Methods.First(m => m.Name?.String == name);

	[Fact]
	public void DecompiledMemberLocator_Constructor_FindsDeclarationBeforeCallSites()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var workItem = FindType(assembly, "WorkItem");
			var ctor = FindMethod(workItem, ".ctor");
			const string text =
				"public sealed class WorkItem\n" +
				"{\n" +
				"\tpublic void Make() => new WorkItem(1, \"x\");\n" +
				"}";
			// No explicit constructor declaration in this text: fall back to the type declaration,
			// not the `new WorkItem(...)` call site.
			var line = DecompiledMemberLocator.FindDeclarationLine(text, assembly, unchecked((int)ctor.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.Equal(1, line);

			const string withDecl =
				"public sealed class WorkItem\n" +
				"{\n" +
				"\tpublic void Make() => new WorkItem(1, \"x\");\n" +
				"\tpublic WorkItem(int id, string title) { }\n" +
				"}";
			var declLine = DecompiledMemberLocator.FindDeclarationLine(withDecl, assembly, unchecked((int)ctor.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.Equal(4, declLine);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharp_TokenRvaComments_AreEmittedByDefault_ForTypesMembersPropertiesAndEvents()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.ShowTokenAndRvaComments);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeResult = workspace.Decompiler.Decompile(assembly, unchecked((int)taskBoard.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(typeResult.Success, typeResult.Error);
			Assert.Contains($"// Token: 0x{taskBoard.MDToken.Raw:X8} RID: {taskBoard.MDToken.Rid}", typeResult.Text);
			Assert.Contains("Small service that exercises", typeResult.Text);

			var classify = FindMethod(taskBoard, "Classify");
			var classifyComment = $"// Token: 0x{classify.MDToken.Raw:X8} RID: {classify.MDToken.Rid} RVA: 0x{(uint)classify.RVA:X8} File Offset: 0x";
			Assert.Contains(classifyComment, typeResult.Text);
			var idx = typeResult.Text.IndexOf(classifyComment, StringComparison.Ordinal);
			var afterComment = typeResult.Text[(idx + classifyComment.Length)..];
			var newline = afterComment.IndexOf('\n');
			var nextLine = afterComment[(newline + 1)..];
			Assert.Contains("Classify(", nextLine);

			var workItem = FindType(assembly, "WorkItem");
			var workItemResult = workspace.Decompiler.Decompile(assembly, unchecked((int)workItem.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(workItemResult.Success, workItemResult.Error);
			var title = workItem.Properties.First(p => p.Name?.String == "Title");
			Assert.Contains($"// Token: 0x{title.MDToken.Raw:X8} RID: {title.MDToken.Rid}", workItemResult.Text);
			Assert.Contains($"// (get) Token: 0x{title.GetMethod!.MDToken.Raw:X8}", workItemResult.Text);
			Assert.Contains($"// (set) Token: 0x{title.SetMethod!.MDToken.Raw:X8}", workItemResult.Text);

			var priority = FindType(assembly, "Priority");
			var priorityResult = workspace.Decompiler.Decompile(assembly, unchecked((int)priority.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(priorityResult.Success, priorityResult.Error);
			var low = priority.Fields.First(f => f.Name?.String == "Low");
			Assert.Contains($"// Token: 0x{low.MDToken.Raw:X8} RID: {low.MDToken.Rid}", priorityResult.Text);
			var lowIdx = priorityResult.Text.IndexOf($"// Token: 0x{low.MDToken.Raw:X8}", StringComparison.Ordinal);
			Assert.Contains("Low", priorityResult.Text[lowIdx..]);

			var repository = FindType(assembly, "InMemoryTaskRepository");
			var repoResult = workspace.Decompiler.Decompile(assembly, unchecked((int)repository.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(repoResult.Success, repoResult.Error);
			var added = repository.Events.First(e => e.Name?.String == "ItemAdded");
			Assert.Contains($"// Token: 0x{added.MDToken.Raw:X8} RID: {added.MDToken.Rid}", repoResult.Text);
			Assert.Contains($"// (add) Token: 0x{added.AddMethod!.MDToken.Raw:X8}", repoResult.Text);
			Assert.Contains($"// (remove) Token: 0x{added.RemoveMethod!.MDToken.Raw:X8}", repoResult.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharp_TokenRvaComments_CanBeDisabled_AndWholeModuleIncludesThem()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var whole = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(whole.Success, whole.Error);
			Assert.Contains("// Token: 0x", whole.Text);
			Assert.Contains("RVA: 0x", whole.Text);
			Assert.Contains("File Offset: 0x", whole.Text);
			var firstAssemblyAttr = whole.Text.IndexOf("[assembly:", StringComparison.Ordinal);
			var firstTokenComment = whole.Text.IndexOf("// Token: 0x", StringComparison.Ordinal);
			Assert.True(firstAssemblyAttr >= 0);
			Assert.True(firstTokenComment > firstAssemblyAttr, "Assembly/module attributes must not steal the first type's token comment.");
			var repositoryType = FindType(assembly, "InMemoryTaskRepository");
			Assert.Contains($"// Token: 0x{repositoryType.MDToken.Raw:X8} RID: {repositoryType.MDToken.Rid}", whole.Text);

			workspace.Decompiler.Preferences.ShowTokenAndRvaComments = false;
			var taskBoard = FindType(assembly, "TaskBoard");
			var noComments = workspace.Decompiler.Decompile(assembly, unchecked((int)taskBoard.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(noComments.Success, noComments.Error);
			Assert.DoesNotContain("// Token: 0x", noComments.Text);
			Assert.DoesNotContain("File Offset: 0x", noComments.Text);
			Assert.Contains("class TaskBoard", noComments.Text);

			var noCommentsWhole = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(noCommentsWhole.Success, noCommentsWhole.Error);
			Assert.DoesNotContain("// Token: 0x", noCommentsWhole.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharp_TokenRvaComments_WorkWithBlockScopedNamespaces()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			workspace.Decompiler.Preferences.FileScopedNamespaces = false;
			var taskBoard = FindType(assembly, "TaskBoard");
			var result = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(result.Success, result.Error);
			Assert.Contains("namespace DnSpy.SampleLibrary", result.Text);
			Assert.DoesNotContain("namespace DnSpy.SampleLibrary;", result.Text);
			Assert.Contains($"// Token: 0x{taskBoard.MDToken.Raw:X8} RID: {taskBoard.MDToken.Rid}", result.Text);
			var classify = FindMethod(taskBoard, "Classify");
			Assert.Contains($"// Token: 0x{classify.MDToken.Raw:X8} RID: {classify.MDToken.Rid} RVA: 0x", result.Text);
			var count = result.Text.Split("// Token: 0x").Length - 1;
			Assert.True(count >= taskBoard.Methods.Count + taskBoard.Fields.Count + taskBoard.Properties.Count + taskBoard.Events.Count);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void IL_TokenRvaComments_AreIndependentOfInlineMetadataTokens()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.ILShowTokenAndRvaComments);
			prefs.ILShowMetadataTokens = false;
			var taskBoard = FindType(assembly, "TaskBoard");
			var classify = FindMethod(taskBoard, "Classify");
			var withComments = workspace.Decompiler.Decompile(assembly, unchecked((int)classify.MDToken.Raw), DecompilerLanguage.IL);
			Assert.True(withComments.Success, withComments.Error);
			Assert.Contains($"// Token: 0x{classify.MDToken.Raw:X8} RID: {classify.MDToken.Rid}", withComments.Text);
			Assert.Contains("RVA: 0x", withComments.Text);
			Assert.Contains("File Offset: 0x", withComments.Text);

			// Whole type disassembly resolves members even without inline /* token */ comments.
			var typeIl = workspace.Decompiler.Decompile(assembly, unchecked((int)taskBoard.MDToken.Raw), DecompilerLanguage.IL);
			Assert.True(typeIl.Success, typeIl.Error);
			Assert.Contains($"// Token: 0x{classify.MDToken.Raw:X8}", typeIl.Text);
			var workItem = FindType(assembly, "WorkItem");
			var workItemIl = workspace.Decompiler.Decompile(assembly, unchecked((int)workItem.MDToken.Raw), DecompilerLanguage.IL);
			Assert.True(workItemIl.Success, workItemIl.Error);
			var title = workItem.Properties.First(p => p.Name?.String == "Title");
			Assert.Contains($"// Token: 0x{title.MDToken.Raw:X8}", workItemIl.Text);

			prefs.ILShowTokenAndRvaComments = false;
			var without = workspace.Decompiler.Decompile(assembly, unchecked((int)taskBoard.MDToken.Raw), DecompilerLanguage.IL);
			Assert.True(without.Success, without.Error);
			Assert.DoesNotContain("// Token: 0x", without.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}
}
