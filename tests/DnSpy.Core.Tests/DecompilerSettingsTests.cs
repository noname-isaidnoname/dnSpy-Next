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
}
