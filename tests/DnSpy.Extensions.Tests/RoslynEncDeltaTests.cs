using DnSpy.Extension.Debugger;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class RoslynEncDeltaTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleConsole.Program).Assembly.Location;

	private static string FindSampleSource()
	{
		var current = new DirectoryInfo(Path.GetDirectoryName(SampleAssemblyPath)!);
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
	public void BuildDelta_MethodBodyEdit_ProducesRealMetadataIlAndPdbDeltas()
	{
		string source = FindSampleSource();
		string original = File.ReadAllText(source);
		string edited = original.Replace("\t\treturn sum;", "\t\treturn sum + 100;", StringComparison.Ordinal);
		var result = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			SampleAssemblyPath, original, edited, source, Path.GetFileName(SampleAssemblyPath)));

		Assert.True(result.Success, result.Error);
		Assert.NotNull(result.Edit);
		Assert.Equal("DnSpy.SampleConsole.dll", result.Edit!.Module);
		Assert.NotEmpty(result.Edit.MetadataDelta!);
		Assert.NotEmpty(result.Edit.IlDelta!);
		Assert.NotEmpty(result.Edit.PdbDelta!);
	}

	[Fact]
	public void BuildDelta_RejectsSignatureChangesAndNewMembers()
	{
		string source = FindSampleSource();
		string original = File.ReadAllText(source);
		string signatureEdited = original.Replace(
			"public static int Add(int a, int b)",
			"public static int Add(int a, int b, int c = 0)",
			StringComparison.Ordinal);
		Assert.NotEqual(original, signatureEdited);
		var signature = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			SampleAssemblyPath, original, signatureEdited, source));
		Assert.False(signature.Success);
		Assert.NotNull(signature.Error);
		Assert.Contains("method-body edits only", signature.Error!, StringComparison.OrdinalIgnoreCase);

		string newMemberEdited = original.Replace(
			"public static int Add(int a, int b)",
			"public static int Extra() => 1;\\n\\n\\tpublic static int Add(int a, int b)",
			StringComparison.Ordinal);
		Assert.NotEqual(original, newMemberEdited);
		var newMember = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			SampleAssemblyPath, original, newMemberEdited, source));
		Assert.False(newMember.Success);
		Assert.NotNull(newMember.Error);
	}

	[Fact]
	public void SpliceEditedMethodBody_ReplacesOnlyBodyAndProducesDelta()
	{
		string source = FindSampleSource();
		string original = File.ReadAllText(source);
		string editedMethod = """
			public static int Add(int a, int b)
			{
				int sum = a + b;
				return sum + 100;
			}
			""";
		var splice = RoslynEnCDeltaBuilder.SpliceEditedMethodBody(original, editedMethod, source, "Add", 2, "Program");
		Assert.True(splice.Success, splice.Error);
		Assert.Contains("return sum + 100;", splice.EditedSource!, StringComparison.Ordinal);
		Assert.DoesNotContain("\t\treturn sum;", splice.EditedSource);
		var delta = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			SampleAssemblyPath, original, splice.EditedSource!, source));
		Assert.True(delta.Success, delta.Error);
	}
}
