using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class DecompilerSettingsTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
		return (workspace, assembly);
	}

	private static int TypeToken(LoadedAssembly assembly, string fullName)
	{
		var node = assembly.FindTypeNode(fullName);
		Assert.NotNull(node);
		return node!.Token;
	}

	private static int MethodToken(LoadedAssembly assembly, string fullName, string methodName)
	{
		var type = assembly.FindTypeNode(fullName)!;
		var node = type.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == methodName);
		return node.Token;
	}

	[Fact]
	public void CSharpSettings_ShowXmlDocumentation_ChangesOutput()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var token = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
			workspace.Decompiler.Preferences.ShowXmlDocumentation = true;
			var withDocs = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(withDocs.Success, withDocs.Error);
			Assert.Contains("Small service that exercises", withDocs.Text);

			workspace.Decompiler.Preferences.ShowXmlDocumentation = false;
			var withoutDocs = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(withoutDocs.Success, withoutDocs.Error);
			Assert.DoesNotContain("Small service that exercises", withoutDocs.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharpSettings_LanguageConstructOptions_MapToDecompilerSettings()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var token = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
			var prefs = workspace.Decompiler.Preferences;
			var defaults = workspace.Decompiler.CreateSettings();
			Assert.True(defaults.ShowXmlDocumentation);
			Assert.True(defaults.UseDebugSymbols);
			Assert.True(defaults.AsyncAwait);
			Assert.True(defaults.SwitchExpressions);
			Assert.True(defaults.UsingDeclarations);

			var defaultOutput = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(defaultOutput.Success, defaultOutput.Error);
			Assert.Contains("await foreach", defaultOutput.Text);

			prefs.AsyncAwait = false;
			prefs.SwitchExpressions = false;
			prefs.UsingDeclarations = false;
			prefs.FoldBraces = true;
			prefs.ExpandMemberDefinitions = true;
			prefs.NullableReferenceTypes = false;
			prefs.FileScopedNamespaces = false;
			prefs.AlwaysUseBraces = false;
			prefs.SortCustomAttributes = true;

			var settings = workspace.Decompiler.CreateSettings();
			Assert.False(settings.AsyncAwait);
			Assert.False(settings.SwitchExpressions);
			Assert.False(settings.UsingDeclarations);
			Assert.True(settings.FoldBraces);
			Assert.True(settings.ExpandMemberDefinitions);
			Assert.False(settings.NullableReferenceTypes);
			Assert.False(settings.FileScopedNamespaces);
			Assert.False(settings.AlwaysUseBraces);
			Assert.True(settings.SortCustomAttributes);

			var withConstructs = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(withConstructs.Success, withConstructs.Error);
			Assert.NotEqual(defaultOutput.Text, withConstructs.Text);

			prefs.AsyncAwait = true;
			prefs.SwitchExpressions = true;
			var changed = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(changed.Success, changed.Error);
			Assert.NotEqual(withConstructs.Text, changed.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharpSettings_DecompileMemberBodies_False_OmitsMethodBodies()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var token = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
			workspace.Decompiler.Preferences.DecompileMemberBodies = true;
			var full = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(full.Success, full.Error);
			Assert.Contains("throw new ArgumentNullException", full.Text);

			workspace.Decompiler.Preferences.DecompileMemberBodies = false;
			var declarations = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(declarations.Success, declarations.Error);
			Assert.DoesNotContain("throw new ArgumentNullException", declarations.Text);
			Assert.Contains("class TaskBoard", declarations.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void ILSettings_MetadataTokenAndRvaOptions_ChangeDisassembly()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var methodToken = MethodToken(assembly, "DnSpy.SampleLibrary.TaskBoard", "Classify");
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.ILShowMetadataTokens);

			prefs.ILShowMetadataTokens = true;
			prefs.ILShowMetadataTokensInBase10 = false;
			prefs.ILShowInstructionBytes = false;
			prefs.ILShowRawRVAOffsetAndBytes = false;
			var tokens = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(tokens.Success, tokens.Error);
			Assert.Contains("ldstr", tokens.Text);
			var methodTokenHex = methodToken.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
			Assert.Contains("/* " + methodTokenHex + " */", tokens.Text);

			prefs.ILShowMetadataTokens = false;
			var noTokens = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(noTokens.Success, noTokens.Error);
			Assert.NotEqual(tokens.Text, noTokens.Text);
			Assert.DoesNotContain("/* " + methodTokenHex + " */", noTokens.Text);

			prefs.ILShowMetadataTokens = true;
			prefs.ILShowMetadataTokensInBase10 = true;
			var base10 = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(base10.Success, base10.Error);
			Assert.NotEqual(tokens.Text, base10.Text);

			prefs.ILShowMetadataTokensInBase10 = false;
			prefs.ILShowRawRVAOffsetAndBytes = true;
			var withBytes = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(withBytes.Success, withBytes.Error);
			Assert.NotEqual(tokens.Text, withBytes.Text);
			Assert.Contains("IL_0000", withBytes.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void ILSettings_WholeModuleDisassembly_HonorsOptions()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			prefs.ILShowMetadataTokens = true;
			var withTokens = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
			Assert.True(withTokens.Success, withTokens.Error);
			prefs.ILShowMetadataTokens = false;
			var withoutTokens = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
			Assert.True(withoutTokens.Success, withoutTokens.Error);
			Assert.NotEqual(withTokens.Text, withoutTokens.Text);
			Assert.Contains(".method", withoutTokens.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharpLayoutOptions_ChangeOutput()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			Assert.False(prefs.SortMembers);
			Assert.True(prefs.SortSystemUsingStatementsFirst);
			Assert.True(prefs.AllowFieldInitializers);
			Assert.True(prefs.RemoveEmptyDefaultConstructors);
			Assert.True(prefs.TypeAddInternalModifier);
			Assert.True(prefs.MemberAddPrivateModifier);

			var taskBoardToken = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
			var defaultTaskBoard = workspace.Decompiler.Decompile(assembly, taskBoardToken, DecompilerLanguage.CSharp);
			Assert.True(defaultTaskBoard.Success, defaultTaskBoard.Error);
			Assert.Contains("private readonly ITaskRepository _repository;", defaultTaskBoard.Text);
			Assert.Contains("private void Notify", defaultTaskBoard.Text);
			Assert.Contains("_listeners = new List<Action<string>>();", defaultTaskBoard.Text);
			Assert.True(
				defaultTaskBoard.Text.IndexOf("using System;", StringComparison.Ordinal) <
				defaultTaskBoard.Text.IndexOf("using DnSpy.SampleLibrary;", StringComparison.Ordinal),
				"System usings should come first by default.");

			prefs.SortMembers = true;
			var sortedTaskBoard = workspace.Decompiler.Decompile(assembly, taskBoardToken, DecompilerLanguage.CSharp);
			Assert.True(sortedTaskBoard.Success, sortedTaskBoard.Error);
			Assert.NotEqual(defaultTaskBoard.Text, sortedTaskBoard.Text);
			Assert.True(
				sortedTaskBoard.Text.IndexOf("BuildReportAsync(", StringComparison.Ordinal) <
				sortedTaskBoard.Text.IndexOf("Classify(", StringComparison.Ordinal));
			Assert.True(
				sortedTaskBoard.Text.IndexOf("Classify(", StringComparison.Ordinal) <
				sortedTaskBoard.Text.IndexOf("Subscribe(", StringComparison.Ordinal));

			prefs.SortMembers = false;
			prefs.SortSystemUsingStatementsFirst = false;
			var alphaUsings = workspace.Decompiler.Decompile(assembly, taskBoardToken, DecompilerLanguage.CSharp);
			Assert.True(alphaUsings.Success, alphaUsings.Error);
			Assert.True(
				alphaUsings.Text.IndexOf("using DnSpy.SampleLibrary;", StringComparison.Ordinal) <
				alphaUsings.Text.IndexOf("using System;", StringComparison.Ordinal));

			prefs.SortSystemUsingStatementsFirst = true;
			prefs.AllowFieldInitializers = false;
			var constructorInitializers = workspace.Decompiler.Decompile(assembly, taskBoardToken, DecompilerLanguage.CSharp);
			Assert.True(constructorInitializers.Success, constructorInitializers.Error);
			Assert.NotEqual(defaultTaskBoard.Text, constructorInitializers.Text);
			Assert.DoesNotContain("_listeners = new List<Action<string>>();", constructorInitializers.Text.Split('\n').First(l => l.Contains("_listeners", StringComparison.Ordinal) && l.Contains("private", StringComparison.Ordinal)));
			Assert.Contains("this._listeners = new List<Action<string>>();", constructorInitializers.Text);

			var workItemToken = TypeToken(assembly, "DnSpy.SampleLibrary.WorkItem");
			var workItemCtorInit = workspace.Decompiler.Decompile(assembly, workItemToken, DecompilerLanguage.CSharp);
			Assert.True(workItemCtorInit.Success, workItemCtorInit.Error);
			Assert.Contains("this.Title = \"\";", workItemCtorInit.Text);
			Assert.Contains("this.Tags = new List<string>();", workItemCtorInit.Text);
			Assert.DoesNotContain("public string Title { get; set; } = \"\";", workItemCtorInit.Text);

			prefs.AllowFieldInitializers = true;
			prefs.RemoveEmptyDefaultConstructors = false;
			var repoToken = TypeToken(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository");
			var repoWithDefaultCtor = workspace.Decompiler.Decompile(assembly, repoToken, DecompilerLanguage.CSharp);
			Assert.True(repoWithDefaultCtor.Success, repoWithDefaultCtor.Error);
			Assert.Contains("public InMemoryTaskRepository()", repoWithDefaultCtor.Text);

			prefs.RemoveEmptyDefaultConstructors = true;
			var repoWithoutDefaultCtor = workspace.Decompiler.Decompile(assembly, repoToken, DecompilerLanguage.CSharp);
			Assert.True(repoWithoutDefaultCtor.Success, repoWithoutDefaultCtor.Error);
			Assert.DoesNotContain("public InMemoryTaskRepository()", repoWithoutDefaultCtor.Text);

			prefs.MemberAddPrivateModifier = false;
			var noPrivate = workspace.Decompiler.Decompile(assembly, taskBoardToken, DecompilerLanguage.CSharp);
			Assert.True(noPrivate.Success, noPrivate.Error);
			Assert.DoesNotContain("private readonly ITaskRepository _repository;", noPrivate.Text);
			Assert.DoesNotContain("private void Notify", noPrivate.Text);
			Assert.Contains("readonly ITaskRepository _repository;", noPrivate.Text);
			Assert.Contains("void Notify(", noPrivate.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharpTypeInternalModifier_ChangesInternalTypeOutput()
	{
		var workspace = new AssemblyWorkspace();
		try
		{
			var corePath = typeof(DecompilerService).Assembly.Location;
			var assembly = workspace.LoadAssembly(corePath, new AssemblyLoadOptions { LoadSymbols = false });
			var internalType = assembly.Module.GetTypes().First(t => !t.IsNested && t.IsNotPublic && t.Name == "PortablePdbDebugInfoProvider");
			var token = unchecked((int)internalType.MDToken.Raw);
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.TypeAddInternalModifier);
			var withInternal = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(withInternal.Success, withInternal.Error);
			Assert.Contains("internal", withInternal.Text);
			Assert.Contains("PortablePdbDebugInfoProvider", withInternal.Text);

			prefs.TypeAddInternalModifier = false;
			var withoutInternal = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
			Assert.True(withoutInternal.Success, withoutInternal.Error);
			Assert.NotEqual(withInternal.Text, withoutInternal.Text);
			var firstLine = withoutInternal.Text.Split('\n').First(l => l.Contains("class PortablePdbDebugInfoProvider", StringComparison.Ordinal));
			Assert.DoesNotContain("internal", firstLine);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void CSharpDefaultFormatting_MatchesBaselineLayout()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.FileScopedNamespaces);
			Assert.True(prefs.NullableReferenceTypes);
			Assert.True(prefs.AlwaysUseBraces);
			Assert.True(prefs.RemoveEmptyDefaultConstructors);
			Assert.True(prefs.AllowFieldInitializers);
			Assert.True(prefs.SortSystemUsingStatementsFirst);

			var settings = workspace.Decompiler.CreateSettings();
			Assert.Equal("\t", settings.CSharpFormattingOptions.IndentationString);
			Assert.True(settings.CSharpFormattingOptions.RemoveEndOfLineWhiteSpace);
			Assert.Equal(1, settings.CSharpFormattingOptions.MinimumBlankLinesAfterUsings);
			Assert.Equal(1, settings.CSharpFormattingOptions.MinimumBlankLinesBetweenMembers);
			Assert.Equal(1, settings.CSharpFormattingOptions.MinimumBlankLinesBetweenTypes);
			Assert.True(settings.FileScopedNamespaces);
			Assert.True(settings.NullableReferenceTypes);
			Assert.True(settings.AlwaysUseBraces);

			var whole = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(whole.Success, whole.Error);
			Assert.Contains("namespace DnSpy.SampleLibrary;", whole.Text);
			Assert.Contains("\n\t", whole.Text);
			Assert.Contains("object?", whole.Text);
			Assert.DoesNotContain("\n    using System;", whole.Text);
			var lines = whole.Text.Split('\n');
			Assert.All(lines, line => Assert.Equal(line.TrimEnd(' ', '\t'), line));
			Assert.Contains("}\n\n", whole.Text);

			// Checkboxes that are already mapped must also change output.
			prefs.FileScopedNamespaces = false;
			var blockNamespace = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(blockNamespace.Success, blockNamespace.Error);
			Assert.Contains("namespace DnSpy.SampleLibrary\n{", blockNamespace.Text);

			prefs.FileScopedNamespaces = true;
			prefs.NullableReferenceTypes = false;
			var noNullable = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(noNullable.Success, noNullable.Error);
			Assert.DoesNotContain("object?", noNullable.Text);

			prefs.NullableReferenceTypes = true;
			prefs.AlwaysUseBraces = false;
			var noBraces = workspace.Decompiler.Decompile(assembly, TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard"), DecompilerLanguage.CSharp);
			var braces = workspace.Decompiler.Decompile(assembly, TypeToken(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository"), DecompilerLanguage.CSharp);
			Assert.True(noBraces.Success, noBraces.Error);
			Assert.True(braces.Success, braces.Error);
			// With braces disabled, a single-statement if body is not wrapped in braces.
			var repoWithBraces = braces.Text;
			prefs.AlwaysUseBraces = true;
			var repoDefault = workspace.Decompiler.Decompile(assembly, TypeToken(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository"), DecompilerLanguage.CSharp);
			Assert.True(repoDefault.Success, repoDefault.Error);
			Assert.Contains("if (flag)\n\t\t{\n\t\t\tItemRemoved", repoDefault.Text.Replace("\r\n", "\n"));
			Assert.DoesNotContain("if (flag)\n\t\t{\n\t\t\tItemRemoved", repoWithBraces.Replace("\r\n", "\n"));
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void ILXmlDocSortAndHexOptions_ChangeDisassembly()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var prefs = workspace.Decompiler.Preferences;
			Assert.True(prefs.ILShowXmlDocumentation);
			Assert.False(prefs.ILSortMembers);
			Assert.False(prefs.ILHexadecimalNumbers);
			Assert.True(prefs.ILShowInstructionBytes);

			var typeToken = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
			var withDocs = workspace.Decompiler.Decompile(assembly, typeToken, DecompilerLanguage.IL);
			Assert.True(withDocs.Success, withDocs.Error);
			Assert.Contains("/// <summary>", withDocs.Text);
			Assert.Contains("Small service that exercises", withDocs.Text);

			prefs.ILShowXmlDocumentation = false;
			var withoutDocs = workspace.Decompiler.Decompile(assembly, typeToken, DecompilerLanguage.IL);
			Assert.True(withoutDocs.Success, withoutDocs.Error);
			Assert.DoesNotContain("/// <summary>", withoutDocs.Text);
			Assert.DoesNotContain("Small service that exercises", withoutDocs.Text);

			prefs.ILShowXmlDocumentation = true;
			var unsorted = withDocs.Text;
			prefs.ILSortMembers = true;
			var sorted = workspace.Decompiler.Decompile(assembly, typeToken, DecompilerLanguage.IL);
			Assert.True(sorted.Success, sorted.Error);
			Assert.NotEqual(unsorted, sorted.Text);
			Assert.True(
				sorted.Text.IndexOf("BuildReportAsync", StringComparison.Ordinal) <
				sorted.Text.IndexOf("Classify", StringComparison.Ordinal));
			Assert.True(
				sorted.Text.IndexOf("Classify", StringComparison.Ordinal) <
				sorted.Text.IndexOf("Subscribe", StringComparison.Ordinal));

			prefs.ILSortMembers = false;
			var methodToken = MethodToken(assembly, "DnSpy.SampleLibrary.TaskBoard", "Classify");
			var decimalNumbers = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(decimalNumbers.Success, decimalNumbers.Error);
			Assert.Contains("ldc.i4.s 100", decimalNumbers.Text);

			prefs.ILHexadecimalNumbers = true;
			var hexNumbers = workspace.Decompiler.Decompile(assembly, methodToken, DecompilerLanguage.IL);
			Assert.True(hexNumbers.Success, hexNumbers.Error);
			Assert.Contains("ldc.i4.s 0x64", hexNumbers.Text);
			Assert.Contains("IL_0000:", hexNumbers.Text);
			Assert.NotEqual(decimalNumbers.Text, hexNumbers.Text);

			prefs.ILHexadecimalNumbers = false;
			prefs.ILSortMembers = true;
			var wholeSorted = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
			Assert.True(wholeSorted.Success, wholeSorted.Error);
			Assert.Contains("/// <summary>", wholeSorted.Text);
			Assert.Contains("Small service that exercises", wholeSorted.Text);
			Assert.True(
				wholeSorted.Text.IndexOf("BuildReportAsync", StringComparison.Ordinal) <
				wholeSorted.Text.IndexOf("Classify", StringComparison.Ordinal));
		}
		finally
		{
			workspace.Dispose();
		}
	}
}
