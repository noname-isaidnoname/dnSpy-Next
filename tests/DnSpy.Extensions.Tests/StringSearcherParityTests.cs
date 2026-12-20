using dnlib.DotNet;
using dnlib.DotNet.Emit;
using DnSpy.Core;
using DnSpy.Extension.StringSearcher;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Extensions.Tests;

public sealed class StringSearcherParityTests
{
	private static string SamplePath => typeof(SampleTaskBoard).Assembly.Location;

	private sealed class TempAssembly : IDisposable
	{
		public string Directory { get; }
		public string Path { get; }
		public TempAssembly(string name, Action<ModuleDefUser> populate)
		{
			Directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dnspy-stringsearcher-tests", Guid.NewGuid().ToString("N"));
			System.IO.Directory.CreateDirectory(Directory);
			Path = System.IO.Path.Combine(Directory, name + ".dll");
			var module = new ModuleDefUser(name) { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			populate(module);
			module.Write(Path);
		}
		public void Dispose()
		{
			try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
		}
	}

	private static TempAssembly BuildSynthetic()
	{
		return new TempAssembly("StringSynthetic", module => {
			var stringSig = module.CorLibTypes.String;
			var voidSig = module.CorLibTypes.Void;
			var objectRef = new TypeRefUser(module, "System", "Object", module.CorLibTypes.AssemblyRef);

			var attr = new TypeDefUser("StringSynthetic", "MyAttr", new TypeRefUser(module, "System", "Attribute", module.CorLibTypes.AssemblyRef)) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class,
			};
			module.Types.Add(attr);
			var attrCtor = new MethodDefUser(".ctor", MethodSig.CreateInstance(voidSig, stringSig),
				MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName) {
				Body = new CilBody(),
			};
			attrCtor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			attrCtor.ParamDefs.Add(new ParamDefUser("text", 1));
			attr.Methods.Add(attrCtor);

			var type = new TypeDefUser("StringSynthetic", "Holder", objectRef) {
				Attributes = TypeAttributes.Public | TypeAttributes.Class,
			};
			module.Types.Add(type);
			var field = new FieldDefUser("Label", new FieldSig(stringSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal) {
				Constant = new ConstantUser("synthetic constant"),
			};
			type.Fields.Add(field);
			var method = new MethodDefUser("Run", MethodSig.CreateStatic(voidSig),
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) {
				Body = new CilBody(),
			};
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Nop));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "synthetic il literal"));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			type.Methods.Add(method);

			var ca = new CustomAttribute(attrCtor);
			ca.ConstructorArguments.Add(new CAArgument(stringSig, new UTF8String("synthetic attr value")));
			type.CustomAttributes.Add(ca);
		});
	}

	[Fact]
	public void Extension_RichSearch_ReturnsIlConstantsAndAttributes()
	{
		using var synthetic = BuildSynthetic();
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(synthetic.Path);
		var extension = new StringSearcherExtension();
		var host = new TestHost();
		extension.Initialize(host);

		var ilResponse = extension.SearchReferences(workspace, new StringReferenceSearchOptions {
			Query = "synthetic il",
			Assembly = assembly,
		});
		Assert.Null(ilResponse.Error);
		var il = Assert.Single(ilResponse.References);
		Assert.Equal(StringReferenceKind.IL, il.Kind);
		Assert.Equal("synthetic il literal", il.Literal);
		Assert.True(il.ILOffset > 0);
		Assert.NotNull(il.UserStringToken);
		Assert.NotEmpty(il.MatchSpans);
		Assert.Equal("synthetic il", il.MatchText.Substring(il.MatchSpans[0].Start, il.MatchSpans[0].Length));
		Assert.Equal("StringSynthetic.Holder", il.TypeFullName);
		Assert.StartsWith("Run(", il.MemberName);

		var constants = extension.SearchReferences(workspace, "constant", kinds: StringReferenceKinds.Constant, assembly: assembly);
		var constant = Assert.Single(constants);
		Assert.Equal(StringReferenceKind.Constant, constant.Kind);
		Assert.Equal("synthetic constant", constant.Literal);
		Assert.Equal("synthetic constant", constant.MatchText);

		var attrs = extension.SearchReferences(workspace, "attr value", kinds: StringReferenceKinds.Attribute, assembly: assembly);
		var attribute = Assert.Single(attrs);
		Assert.Equal(StringReferenceKind.Attribute, attribute.Kind);
		Assert.Equal("synthetic attr value", attribute.Literal);
		Assert.Equal("StringSynthetic.MyAttr", attribute.AttributeTypeName);
		Assert.Equal("Argument #0", attribute.ArgumentName);

		// Existing public contract still works and remains IL-only.
		var hits = extension.SearchStrings(workspace, "synthetic", assembly: assembly);
		Assert.Equal("synthetic il literal", Assert.Single(hits).Value);
		Assert.Empty(extension.SearchStrings(workspace, "synthetic constant", assembly: assembly));
		Assert.Empty(extension.SearchStrings(workspace, "synthetic attr value", assembly: assembly));
		Assert.Empty(extension.SearchStrings(workspace, ""));
	}

	[Fact]
	public void Extension_Options_MatchSpansAndFiltering()
	{
		using var workspace = new AssemblyWorkspace();
		var sample = workspace.LoadAssembly(SamplePath);
		var extension = new StringSearcherExtension();

		var exact = extension.SearchReferences(workspace, "critical:", matchCase: true, assembly: sample);
		Assert.Contains(exact, r => r.Kind == StringReferenceKind.IL && r.Literal == "critical: ");
		Assert.Empty(extension.SearchReferences(workspace, "CRITICAL:", matchCase: true, assembly: sample));
		Assert.NotEmpty(extension.SearchReferences(workspace, "CRITICAL:", matchCase: false, assembly: sample));

		var regex = extension.SearchReferences(workspace, new StringReferenceSearchOptions {
			Query = @"crit.*:",
			UseRegex = true,
			Assembly = sample,
		});
		Assert.Null(regex.Error);
		Assert.Contains(regex.References, r => r.Literal == "critical: ");

		var badRegex = extension.SearchReferences(workspace, new StringReferenceSearchOptions {
			Query = "[",
			UseRegex = true,
			Assembly = sample,
		});
		Assert.NotNull(badRegex.Error);
		Assert.Empty(badRegex.References);
		Assert.Empty(extension.SearchStrings(workspace, "[", useRegex: true, assembly: sample));

		Assert.Empty(extension.SearchReferences(workspace, "crit", wholeWord: true, assembly: sample));
		Assert.NotEmpty(extension.SearchReferences(workspace, "critical", wholeWord: true, assembly: sample));

		var formatted = extension.SearchReferences(workspace, new StringReferenceSearchOptions {
			Query = "\\n",
			MatchFormattedString = true,
			Assembly = sample,
		});
		// The sample has escaped newline literals in generated report strings.
		Assert.All(formatted.References, r => Assert.Contains("\\n", r.FormattedLiteral));

		var emptyQuery = extension.SearchReferences(workspace, new StringReferenceSearchOptions { Query = "", Assembly = sample });
		Assert.Null(emptyQuery.Error);
		Assert.NotEmpty(emptyQuery.References);

		var limited = extension.SearchReferences(workspace, new StringReferenceSearchOptions {
			Query = "",
			Assembly = sample,
			MaxResults = 3,
		});
		Assert.Equal(3, limited.References.Count);
		Assert.True(limited.Truncated);
	}

	[Fact]
	public void Extension_MultipleAssembliesScopingAndCancellation()
	{
		using var synthetic = BuildSynthetic();
		using var workspace = new AssemblyWorkspace();
		var sample = workspace.LoadAssembly(SamplePath);
		var other = workspace.LoadAssembly(synthetic.Path);
		var extension = new StringSearcherExtension();

		var all = extension.SearchReferences(workspace, "synthetic il", assembly: null);
		Assert.Contains(all, r => r.Assembly == other);
		Assert.Empty(extension.SearchReferences(workspace, "synthetic il", assembly: sample));
		Assert.Contains(extension.SearchReferences(workspace, "critical:", assembly: sample), r => r.Assembly == sample);

		using var cts = new CancellationTokenSource();
		cts.Cancel();
		Assert.Throws<OperationCanceledException>(() =>
			extension.SearchReferences(workspace, new StringReferenceSearchOptions { Query = "critical:" }, cts.Token));
		Assert.Throws<OperationCanceledException>(() =>
			extension.SearchStrings(workspace, "critical:", cancellationToken: cts.Token));

		var host = new TestHost();
		extension.Initialize(host);
		Assert.Equal(2, host.Features.Count);
	}

	private sealed class TestHost : IExtensionHost
	{
		public string AppVersion => "test";
		public List<ExtensionFeature> Features { get; } = new();
		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);
		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) { }
	}
}
