using System.Resources;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Resources;
using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ResourceElementTests
{
	private static AssemblyWorkspace LoadSample(out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location);
		return workspace;
	}

	private static List<ResourceElementOptions> AllKinds() => new()
	{
		new() { Name = "null", Type = ResourceElementType.Null },
		new() { Name = "string", Type = ResourceElementType.String, StringValue = "hello" },
		new() { Name = "bool", Type = ResourceElementType.Boolean, Value = true },
		new() { Name = "char", Type = ResourceElementType.Char, Value = 'Z' },
		new() { Name = "byte", Type = ResourceElementType.Byte, Value = (byte)200 },
		new() { Name = "sbyte", Type = ResourceElementType.SByte, Value = (sbyte)-5 },
		new() { Name = "short", Type = ResourceElementType.Int16, Value = (short)-1234 },
		new() { Name = "ushort", Type = ResourceElementType.UInt16, Value = (ushort)65000 },
		new() { Name = "int", Type = ResourceElementType.Int32, Value = -42 },
		new() { Name = "uint", Type = ResourceElementType.UInt32, Value = 4000000000u },
		new() { Name = "long", Type = ResourceElementType.Int64, Value = -9876543210L },
		new() { Name = "ulong", Type = ResourceElementType.UInt64, Value = 18000000000000000000UL },
		new() { Name = "float", Type = ResourceElementType.Single, Value = 1.25f },
		new() { Name = "double", Type = ResourceElementType.Double, Value = 2.5d },
		new() { Name = "decimal", Type = ResourceElementType.Decimal, Value = 12.34m },
		new() { Name = "datetime", Type = ResourceElementType.DateTime, Value = new DateTime(2026, 12, 22, 10, 11, 12, DateTimeKind.Utc) },
		new() { Name = "timespan", Type = ResourceElementType.TimeSpan, Value = new TimeSpan(1, 2, 3, 4) },
		new() { Name = "bytes", Type = ResourceElementType.ByteArray, Data = new byte[] { 1, 2, 3, 4 } },
		new() { Name = "stream", Type = ResourceElementType.Stream, Data = new byte[] { 9, 8, 7 } },
		new() { Name = "serialized", Type = ResourceElementType.SerializedType, TypeName = "System.Object, mscorlib", Data = new byte[] { 0, 1, 0, 0, 0, 0xFF }, Format = SerializationFormat.BinaryFormatter },
		new() { Name = "serialized-string", Type = ResourceElementType.SerializedType, TypeName = "MyType, MyAsm", Data = Encoding.UTF8.GetBytes("abc"), Format = SerializationFormat.BinaryFormatter },
	};

	[Fact]
	public void RoundTrip_AllResourceTypeCodes_ThroughClonedModule()
	{
		using var workspace = LoadSample(out var assembly);
		var options = AllKinds();
		var create = new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "all.resources",
			Elements = options,
		});
		Assert.True(create.Success, create.Error);

		var read = MetadataEditor.ReadResourceElements(assembly, "all.resources");
		Assert.True(read.Success, read.Error);
		Assert.Equal(options.Count, read.Elements.Count);
		Assert.Equal("hello", read.Elements.First(e => e.Name == "string").StringValue);
		Assert.Equal(-42, read.Elements.First(e => e.Name == "int").Value);
		Assert.Equal(new byte[] { 9, 8, 7 }, read.Elements.First(e => e.Name == "stream").Data);
		Assert.StartsWith("System.Object", read.Elements.First(e => e.Name == "serialized").TypeName);
		Assert.Equal(SerializationFormat.BinaryFormatter, read.Elements.First(e => e.Name == "serialized-string").Format);

		// Byte-for-byte round-trip when unchanged.
		var before = ((EmbeddedResource)assembly.Module.Resources.First(r => r.Name == "all.resources")).CreateReader().ToArray();
		var unchanged = new MetadataEditor().SetResourceElements(assembly, "all.resources", read.Elements);
		Assert.True(unchanged.Success, unchanged.Error);
		var after = ((EmbeddedResource)assembly.Module.Resources.First(r => r.Name == "all.resources")).CreateReader().ToArray();
		Assert.Equal(before, after);

		// Edit/delete/create element operations.
		var edited = read.Elements.First(e => e.Name == "int").Clone();
		edited.Value = 123456;
		var edit = new MetadataEditor().EditResourceElement(assembly, "all.resources", "int", edited);
		Assert.True(edit.Success, edit.Error);
		var read2 = MetadataEditor.ReadResourceElements(assembly, "all.resources");
		Assert.Equal(123456, read2.Elements.First(e => e.Name == "int").Value);

		var del = new MetadataEditor().DeleteResourceElement(assembly, "all.resources", "bool");
		Assert.True(del.Success, del.Error);
		Assert.DoesNotContain(MetadataEditor.ReadResourceElements(assembly, "all.resources").Elements, e => e.Name == "bool");

		var add = new MetadataEditor().CreateResourceElement(assembly, "all.resources", new ResourceElementOptions
		{
			Name = "added-image",
			Type = ResourceElementType.ByteArray,
			Data = new byte[] { 0x89, 0x50, 0x4E, 0x47 },
		});
		Assert.True(add.Success, add.Error);
		Assert.Contains(MetadataEditor.ReadResourceElements(assembly, "all.resources").Elements, e => e.Name == "added-image" && e.Type == ResourceElementType.ByteArray);
	}

	[Fact]
	public void ResourceElementCodec_ReadsWithoutOwnerModule_AndSupportsResourceDataCompatibility()
	{
		using var workspace = LoadSample(out var assembly);
		var bytes = ResourceElementCodec.Write(assembly.Module, new[]
		{
			new ResourceElementOptions { Name = "Greeting", Type = ResourceElementType.String, StringValue = "Hi" },
		});
		var read = ResourceElementCodec.Read(null, bytes);
		Assert.True(read.Success, read.Error);
		Assert.Equal("Hi", read.Elements[0].StringValue);
		Assert.True(ResourceElementCodec.IsResourcesContainer(bytes));

		var compat = new ResourceElementOptions();
		compat.Name = "raw";
		compat.ResourceData = new BuiltInResourceData(ResourceTypeCode.Int32, 99);
		var element = compat.Create();
		Assert.Equal("raw", element.Name);
		Assert.Equal(ResourceTypeCode.Int32, ((BuiltInResourceData)element.ResourceData!).Code);
		Assert.Equal(99, ((BuiltInResourceData)element.ResourceData!).Data);
	}

	[Fact]
	public void MalformedResources_FallsBackToRawBytes_AndExplorerShowsChildElements()
	{
		using var workspace = LoadSample(out var assembly);
		var editor = new MetadataEditor();
		var bad = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
		var createBad = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "bad.resources",
			Data = bad,
		});
		Assert.True(createBad.Success, createBad.Error);
		Assert.False(MetadataEditor.ReadResourceElements(assembly, "bad.resources").Success);
		var saved = ResourceOperations.GetSaveFiles(assembly, new[] { "bad.resources" }, raw: false, useSubDirectories: false);
		Assert.Single(saved);
		Assert.Equal(bad, saved[0].Data);

		var createGood = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "good.resources",
			Elements = new List<ResourceElementOptions>
			{
				new() { Name = "greeting", Type = ResourceElementType.String, StringValue = "hi" },
				new() { Name = "data.bin", Type = ResourceElementType.ByteArray, Data = new byte[] { 1, 2 } },
			},
		});
		Assert.True(createGood.Success, createGood.Error);
		var resourceNode = assembly.Tree.DescendantsAndSelf().First(n => n.FullName == "Resources");
		var child = resourceNode.GetChildren().First(n => n.Name == "good.resources");
		Assert.True(child.HasChildren);
		var elements = child.GetChildren();
		Assert.Contains(elements, e => e.Name == "greeting" && e.MetadataObject is ResourceElementRef r && r.OptionSafeString() == "hi");
	}

	[Fact]
	public void SaveResources_Subdirectories_AndMultiFileCreation()
	{
		using var workspace = LoadSample(out var assembly);
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-resource-test-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var f1 = Path.Combine(dir, "one.txt");
			var f2 = Path.Combine(dir, "two.bin");
			File.WriteAllText(f1, "one");
			File.WriteAllBytes(f2, new byte[] { 4, 5, 6 });
			var multi = ResourceOperations.CreateMultiFileResource(assembly, "multi.resources", new[] { f1, f2 }, asStream: true);
			Assert.True(multi.Success, multi.Error);
			var read = MetadataEditor.ReadResourceElements(assembly, "multi.resources");
			Assert.True(read.Success, read.Error);
			Assert.Equal(2, read.Elements.Count);
			Assert.All(read.Elements, e => Assert.Equal(ResourceElementType.Stream, e.Type));

			var outDir = Path.Combine(dir, "out");
			var files = ResourceOperations.SaveResources(assembly, new[] { "multi.resources" }, outDir, raw: false, useSubDirectories: true);
			Assert.Equal(2, files.Count);
			Assert.Contains(files, f => f.EndsWith("one.txt"));
			Assert.Equal("one", File.ReadAllText(files.First(f => f.EndsWith("one.txt"))));

			var rawDir = Path.Combine(dir, "raw");
			var rawFiles = ResourceOperations.SaveResources(assembly, new[] { "multi.resources" }, rawDir, raw: true, useSubDirectories: false);
			Assert.Single(rawFiles);
			var rawBytes = File.ReadAllBytes(rawFiles[0]);
			Assert.True(ResourceElementCodec.IsResourcesContainer(rawBytes));
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}
}

internal static class ResourceElementRefExtensions
{
	public static string? OptionSafeString(this ResourceElementRef r) => r.Options.StringValue;
}
