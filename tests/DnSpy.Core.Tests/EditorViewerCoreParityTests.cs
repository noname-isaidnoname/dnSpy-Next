using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Core.Tests;

public sealed class EditorViewerCoreParityTests
{
	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly, TypeDef Type) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(SampleTaskBoard).Assembly.Location, new AssemblyLoadOptions { LoadSymbols = false });
		var type = assembly.Module.GetTypes().First(t => t.Name?.String == "TaskBoard" && t.Namespace?.String == "DnSpy.SampleLibrary");
		return (workspace, assembly, type);
	}

	[Fact]
	public void TextSearch_UnicodeWholeWord_AndRegexWholeWord()
	{
		string text = "café cafés café_1 (café)";
		var unicode = TextSearch.FindAll(text, "café", matchCase: true, wholeWord: true);
		Assert.Equal(2, unicode.Count);
		Assert.DoesNotContain(unicode, m => text.Substring(m.Start, m.Length) == "café_");
		var regex = TextSearch.FindAll("alpha beta alphabet _alpha alpha_", "alpha", matchCase: true, wholeWord: true, useRegex: true);
		Assert.Single(regex);
		Assert.Equal(0, regex[0].Start);
		var invalid = TextSearch.FindAll("abc", "(", useRegex: true);
		Assert.Empty(invalid);
	}

	[Fact]
	public void UriFinder_FindsUrls_TrimsPunctuationAndBrackets()
	{
		var spans = UriFinder.FindAll("See <https://example.com/a?b=c> and http://foo.bar/x; done.");
		Assert.Equal(2, spans.Count);
		Assert.Equal("https://example.com/a?b=c", spans[0].Text);
		Assert.Equal("http://foo.bar/x", spans[1].Text);
		Assert.Empty(UriFinder.FindAll("no urls here"));
	}

	[Fact]
	public void SmartIndentation_RoslynHandlesSwitchLabelsLambdasCommentsPreprocessorAndTabs()
	{
		string text = """
			class C
			{
				void M(int x)
				{
					switch (x)
					{
			case 1:
			Foo();
			break;
			default:
			break;
					}
			if (x > 0)
			{
				Action a = () =>
				{
			Bar();
				};
					}
			// comment
			#if DEBUG
			#endif
				}
			}
			""";
		var lines = text.Split('\n');
		int CaseLineIndex = Array.FindIndex(lines, l => l.Trim() == "case 1:") + 1; // 1-based
		Assert.Equal("\t\t\t", CSharpSmartIndentation.ComputeIndent(text, CaseLineIndex, 4, convertTabsToSpaces: false, 4));
		int FooLineIndex = Array.FindIndex(lines, l => l.Trim() == "Foo();") + 1;
		Assert.Equal("\t\t\t\t", CSharpSmartIndentation.ComputeIndent(text, FooLineIndex, 4, convertTabsToSpaces: false, 4));
		int BarLineIndex = Array.FindIndex(lines, l => l.Trim() == "Bar();") + 1;
		Assert.Equal("\t\t\t\t", CSharpSmartIndentation.ComputeIndent(text, BarLineIndex, 4, convertTabsToSpaces: false, 4));
		int Preprocessor = Array.FindIndex(lines, l => l.Trim().StartsWith("#if", StringComparison.Ordinal)) + 1;
		Assert.Equal("", CSharpSmartIndentation.ComputeIndent(text, Preprocessor, 4, convertTabsToSpaces: true, 4));
		// Tabs are emitted when ConvertTabsToSpaces is off.
		Assert.Contains('\t', CSharpSmartIndentation.ComputeIndent(text, FooLineIndex, 4, convertTabsToSpaces: false, 4));
		// Braces inside strings/comments never affect indentation.
		string withString = "class C\n{\n\tvoid M()\n\t{\n\t\tvar s = \"{\";\n\t}\n}";
		int afterStringLine = Array.FindIndex(withString.Split('\n'), l => l.Trim() == "}") + 1;
		Assert.Equal("\t", CSharpSmartIndentation.ComputeIndent(withString, afterStringLine, 4, false, 4));
	}

	[Fact]
	public void MixedDecompiler_EmitsIlWithCSharpMethodComments()
	{
		var (ws, assembly, type) = LoadSample();
		try
		{
			var service = new DecompilerService();
			var mixed = service.Decompile(assembly, unchecked((int)type.MDToken.Raw), DecompilerLanguage.Mixed);
			Assert.True(mixed.Success);
			Assert.Equal("IL with C#", mixed.LanguageDisplayName);
			Assert.Contains(".method", mixed.Text);
			Assert.Contains("// C#:", mixed.Text);
			Assert.Contains("Classify", mixed.Text);
			Assert.Contains("public string Classify", mixed.Text);
			Assert.Contains("// ", mixed.Text);
			// Assembly-level mixed output also interleaves C# comments.
			var moduleMixed = service.DecompileAssembly(assembly, DecompilerLanguage.Mixed);
			Assert.True(moduleMixed.Success);
			Assert.Contains(".method", moduleMixed.Text);
			Assert.Contains("// C#:", moduleMixed.Text);
		}
		finally
		{
			ws.Dispose();
		}
	}

	[Fact]
	public void AdvancedSearch_ScansCustomAttributeConstructorAndNamedArgumentsRecursively()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-ca-search", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		var path = Path.Combine(dir, "CA.dll");
		var module = new ModuleDefUser("CA") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
		var corlib = module.CorLibTypes.AssemblyRef;
		var objectBase = new TypeRefUser(module, "System", "Object", corlib);
		var stringSig = module.CorLibTypes.String;
		var type = new TypeDefUser("CA", "Target", objectBase) { Attributes = TypeAttributes.Public | TypeAttributes.Class };
		module.Types.Add(type);
		var attrCtor = new MemberRefUser(module, ".ctor",
			MethodSig.CreateInstance(module.CorLibTypes.Void, stringSig, stringSig),
			new TypeRefUser(module, "System", "ObsoleteAttribute", corlib));
		var attribute = new CustomAttribute(attrCtor);
		attribute.ConstructorArguments.Add(new CAArgument(stringSig, new UTF8String("ctor-value-needle")));
		var arraySig = new SZArraySig(stringSig);
		attribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String("nested-value-needle")));
		attribute.NamedArguments.Add(new CANamedArgument(false, stringSig, "Note", new CAArgument(stringSig, new UTF8String("named-value-needle"))));
		type.CustomAttributes.Add(attribute);
		module.Write(path, new ModuleWriterOptions(module));
		var workspace = new AssemblyWorkspace();
		try
		{
			workspace.LoadAssembly(path);
			var service = new AssemblySearchService();
			foreach (var needle in new[] { "ctor-value-needle", "nested-value-needle", "named-value-needle" })
			{
				var result = service.SearchAdvanced(workspace, new AdvancedSearchOptions
				{
					Query = needle,
					Target = SearchTargetKind.Literal,
				});
				Assert.Contains(result.Results, r => r.Kind == AdvancedSearchResultKind.Literal &&
					r.FindText == needle && r.Title.Contains(needle, StringComparison.Ordinal));
				var any = service.SearchAdvanced(workspace, new AdvancedSearchOptions
				{
					Query = needle,
					Target = SearchTargetKind.Any,
				});
				Assert.Contains(any.Results, r => r.FindText == needle && r.Kind == AdvancedSearchResultKind.Type);
			}
			var missing = service.SearchAdvanced(workspace, new AdvancedSearchOptions
			{
				Query = "no-such-attribute-value",
				Target = SearchTargetKind.Literal,
			});
			Assert.DoesNotContain(missing.Results, r => r.Kind == AdvancedSearchResultKind.Literal);
		}
		finally
		{
			workspace.Dispose();
			try { Directory.Delete(dir, true); } catch { }
		}
	}
}
