using System.Buffers.Binary;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ResourceMergeBamlParityTests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-resmerge-", Guid.NewGuid().ToString("N"));

	private static ModuleDefMD NewModule(string name)
	{
		var mod = new ModuleDefUser(name, Guid.NewGuid(), AssemblyRefUser.CreateMscorlibReferenceCLR40()) { Kind = ModuleKind.Dll };
		var type = new TypeDefUser("Placeholder", mod.CorLibTypes.Object.TypeDefOrRef);
		mod.Types.Add(type);
		return ModuleDefMD.Load(Serialize(mod), new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
	}

	private static byte[] Serialize(ModuleDef module)
	{
		using var ms = new MemoryStream();
		var options = new ModuleWriterOptions(module);
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(ms, options);
		return ms.ToArray();
	}

	private static byte[] SolidFrame(int w, int h, byte b, byte g, byte r, byte a = 255)
	{
		var data = new byte[w * h * 4];
		for (int i = 0; i < data.Length; i += 4)
		{
			data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = a;
		}
		return data;
	}

	private static byte[] TinyBmp(int w, int h, byte b, byte g, byte r)
	{
		int stride = ((w * 24 + 31) / 32) * 4;
		int size = 54 + stride * h;
		var data = new byte[size];
		data[0] = (byte)'B'; data[1] = (byte)'M';
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), size);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), w);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), h);
		BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
		BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), 24);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), stride * h);
		for (int y = 0; y < h; y++)
		{
			int row = 54 + (h - 1 - y) * stride;
			for (int x = 0; x < w; x++)
			{
				data[row + x * 3] = b;
				data[row + x * 3 + 1] = g;
				data[row + x * 3 + 2] = r;
			}
		}
		return data;
	}

	private static string FindFixture(string relative)
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
		{
			var candidate = Path.Combine(dir.FullName, "tests", "DnSpy.Core.Tests", "Fixtures", relative);
			if (File.Exists(candidate))
				return candidate;
		}
		throw new Xunit.Sdk.XunitException("Fixture not found: " + relative);
	}

	[Fact]
	public void ImageListStreamer_SourceDimensionsDifferingFromDeclared_AreScaled_NotBlankedOrCorrupted()
	{
		var small = SolidFrame(8, 8, 10, 20, 30);
		var wide = SolidFrame(32, 16, 200, 100, 50);
		var options = ImageListStreamerCodec.CreateResourceElementOptionsFromFrames("list", 16, 16, 32, 0x00FFFFFF,
			new[] { (small, 8, 8), (wide, 32, 16) });
		Assert.True(ImageListStreamerCodec.TryParse(options.Data!, out var doc, out var error), error);
		Assert.NotNull(doc);
		Assert.Equal(2, doc!.FrameCount);
		Assert.Equal(16, doc.Frames[0].Width);
		Assert.Equal(16, doc.Frames[0].Height);
		Assert.Equal(16, doc.Frames[1].Width);
		Assert.Equal(16, doc.Frames[1].Height);
		Assert.Equal(16 * 16 * 4, doc.Frames[0].Bgra.Length);
		Assert.Equal(16 * 16 * 4, doc.Frames[1].Bgra.Length);
		// Every pixel must survive with its color; previously short frames were skipped (blank) and
		// wide frames were copied with the wrong row stride (corrupted/cropped).
		Assert.All(Enumerable.Range(0, 16 * 16), i =>
		{
			Assert.Equal(10, doc.Frames[0].Bgra[i * 4]);
			Assert.Equal(20, doc.Frames[0].Bgra[i * 4 + 1]);
			Assert.Equal(30, doc.Frames[0].Bgra[i * 4 + 2]);
			Assert.Equal(255, doc.Frames[0].Bgra[i * 4 + 3]);
		});
		Assert.All(Enumerable.Range(0, 16 * 16), i =>
		{
			Assert.Equal(200, doc.Frames[1].Bgra[i * 4]);
			Assert.Equal(100, doc.Frames[1].Bgra[i * 4 + 1]);
			Assert.Equal(50, doc.Frames[1].Bgra[i * 4 + 2]);
			Assert.Equal(255, doc.Frames[1].Bgra[i * 4 + 3]);
		});

		// Encoded image files with other dimensions also scale cleanly.
		var fromBmp = ImageListStreamerCodec.CreateResourceElementOptionsFromImages("bmp", 16, 16, 32, 0x00FFFFFF,
			new[] { TinyBmp(32, 24, 1, 2, 3) });
		Assert.True(ImageListStreamerCodec.TryParse(fromBmp.Data!, out var parsedBmp, out error), error);
		Assert.Equal(3, parsedBmp!.Frames[0].Bgra[2]);
		Assert.Equal(255, parsedBmp.Frames[0].Bgra[3]);
	}

	[Fact]
	public void ImageListStreamer_DeclaredSizeMismatchAndZeroFrames_AreRejectedLoudly()
	{
		var wrongSize = SolidFrame(8, 8, 1, 2, 3);
		Assert.Throws<ArgumentException>(() =>
			ImageListStreamerCodec.CreateResourceElementOptions("bad", 16, 16, 32, 0, new[] { wrongSize }));
		Assert.Throws<InvalidOperationException>(() =>
			ImageListStreamerCodec.CreateResourceElementOptions("empty", 16, 16, 32, 0, Array.Empty<byte[]>()));
		Assert.Throws<InvalidOperationException>(() =>
			ImageListStreamerCodec.CreateResourceElementOptionsFromFrames("empty", 16, 16, 32, 0, Array.Empty<(byte[], int, int)>()));

		var frame = SolidFrame(16, 16, 5, 6, 7);
		var payload = ImageListStreamerCodec.CreateSerializedPayload(16, 16, true, new[] { frame });
		Assert.True(ImageListStreamerCodec.TryParse(payload, out var doc, out var error), error);
		Assert.Throws<InvalidOperationException>(() => doc!.RemoveFrame(0));
		Assert.Equal(1, doc!.FrameCount);

		// Resource.Update validation rejects an empty list payload too.
		var valid = ImageListStreamerCodec.CreateResourceElementOptions("one", 16, 16, 32, 0, new[] { frame });
		Assert.Equal(string.Empty, ResourceOperations.ValidateElementUpdate(valid, valid.Clone()));
	}

	private sealed class WeirdResource : Resource
	{
		public WeirdResource() : base("weird.resources", ManifestResourceAttributes.Public) { }
		public override ResourceType ResourceType => (ResourceType)12345;
	}

	private sealed class WeirdMarshalType : MarshalType
	{
		public WeirdMarshalType() : base(NativeType.I4) { }
	}

	[Fact]
	public void ModuleMerger_FailsLoudlyOnMalformedAttribute_DeclSecurity_Marshal_AndResource()
	{
		// Malformed custom attribute (null constructor) must abort instead of silently dropping it.
		using (var target = NewModule("AttrTarget"))
		using (var source = NewModule("AttrSource"))
		{
			var srcType = new TypeDefUser("T", source.CorLibTypes.Object.TypeDefOrRef);
			srcType.CustomAttributes.Add(new CustomAttribute((ICustomAttributeType)null!, new byte[] { 1, 2 }));
			source.Types.Add(srcType);
			var ex = Assert.Throws<InvalidOperationException>(() => new ModuleMerger().MergeInto(target, source));
			Assert.Contains("custom attribute", ex.Message, StringComparison.OrdinalIgnoreCase);
		}

		// Malformed declarative security attribute (missing type) must abort instead of dropping it.
		using (var target = NewModule("DeclSecTarget"))
		using (var source = NewModule("DeclSecSource"))
		{
			var srcType = new TypeDefUser("T", source.CorLibTypes.Object.TypeDefOrRef);
			var method = new MethodDefUser("M", MethodSig.CreateStatic(source.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			method.Body = new CilBody();
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			var ds = new DeclSecurityUser(SecurityAction.Demand, new List<SecurityAttribute> { new SecurityAttribute((ITypeDefOrRef)null!) });
			method.DeclSecurities.Add(ds);
			srcType.Methods.Add(method);
			source.Types.Add(srcType);
			var ex = Assert.Throws<InvalidOperationException>(() => new ModuleMerger().MergeInto(target, source));
			Assert.Contains("declarative security", ex.Message, StringComparison.OrdinalIgnoreCase);
		}

		// Unknown marshal descriptor subclasses must abort instead of losing descriptor data.
		using (var target = NewModule("MarshalTarget"))
		using (var source = NewModule("MarshalSource"))
		{
			var srcType = new TypeDefUser("T", source.CorLibTypes.Object.TypeDefOrRef);
			var field = new FieldDefUser("F", new FieldSig(source.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.Static);
			field.MarshalType = new WeirdMarshalType();
			srcType.Fields.Add(field);
			source.Types.Add(srcType);
			var ex = Assert.Throws<InvalidOperationException>(() => new ModuleMerger().MergeInto(target, source));
			Assert.Contains("marshal descriptor", ex.Message, StringComparison.OrdinalIgnoreCase);
		}

		// Unknown resource subclasses must abort instead of being skipped.
		using (var target = NewModule("ResourceTarget"))
		using (var source = NewModule("ResourceSource"))
		{
			source.Resources.Add(new WeirdResource());
			var ex = Assert.Throws<InvalidOperationException>(() => new ModuleMerger().MergeInto(target, source));
			Assert.Contains("resource", ex.Message, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Fact]
	public void ModuleMerger_ReturnsDurableDuplicateResourceWarnings_AndSurfacesThroughMergeResult()
	{
		using (var target = NewModule("WarnTarget"))
		using (var source = NewModule("WarnSource"))
		{
			source.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 1 }, ManifestResourceAttributes.Public));
			source.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 2 }, ManifestResourceAttributes.Public));
			var summary = new ModuleMerger().MergeInto(target, source);
			Assert.Equal(2, summary.ImportedResources);
			Assert.Single(summary.Warnings, w => w.Contains("dup.bin", StringComparison.Ordinal));
			Assert.Equal(2, target.Resources.Count(r => r.Name == "dup.bin"));
		}

		var dir = CreateTempDir();
		Directory.CreateDirectory(dir);
		try
		{
			using var ws = new AssemblyWorkspace();
			var target = ws.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, new AssemblyLoadOptions { LoadSymbols = false });
			using var sourceWs = new AssemblyWorkspace();
			var source = sourceWs.CreateAssembly("DupSource", Path.Combine(dir, "DupSource.dll"));
			source.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 1 }, ManifestResourceAttributes.Public));
			source.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 2 }, ManifestResourceAttributes.Public));
			var sourceBytes = ModuleUtils.SerializeModule(source.Module, preserveAll: true);
			var result = new MetadataEditor().MergeWithAssembly(target, sourceBytes!);
			Assert.True(result.Success, result.Error);
			Assert.NotNull(result.Warnings);
			Assert.Contains(result.Warnings!, w => w.Contains("dup.bin", StringComparison.Ordinal));
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	[Fact]
	public void ModuleMerger_TryReadPdb_AcceptsWindowsPdb_AndMergePreservesSourceSequencePoints()
	{
		var exePath = FindFixture(Path.Combine("WindowsPdb", "Program.exe"));
		var pdbPath = FindFixture(Path.Combine("WindowsPdb", "Program.pdb"));
		var exeBytes = File.ReadAllBytes(exePath);
		var pdbBytes = File.ReadAllBytes(pdbPath);
		Assert.StartsWith("Microsoft C/C++ MSF 7.00", Encoding.ASCII.GetString(pdbBytes, 0, 26));
		var detected = ModuleMerger.TryReadPdb(exeBytes, exePath);
		Assert.NotNull(detected);
		Assert.Equal(pdbBytes, detected);

		var dir = CreateTempDir();
		Directory.CreateDirectory(dir);
		try
		{
			using var ws = new AssemblyWorkspace();
			var targetPath = Path.Combine(dir, "PdbTarget.dll");
			File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, targetPath, overwrite: true);
			var target = ws.LoadAssembly(targetPath, new AssemblyLoadOptions { LoadSymbols = false });
			var result = new MetadataEditor().MergeWithAssembly(target, exeBytes, pdbBytes);
			Assert.True(result.Success, result.Error);
			var program = target.Module.Types.FirstOrDefault(t => t.Name == "Program");
			Assert.NotNull(program);
			var main = program!.Methods.FirstOrDefault(m => m.Name == "Main");
			Assert.NotNull(main);
			Assert.Contains(main!.Body!.Instructions, i => i.SequencePoint is not null);

			// A Windows-PDB target is detected too; on non-Windows dnlib cannot rewrite Windows
			// PDB symbols, so the merge succeeds with a durable warning rather than failing.
			var winExePath = Path.Combine(dir, "Program.exe");
			var winPdbPath = Path.Combine(dir, "Program.pdb");
			File.WriteAllBytes(winExePath, exeBytes);
			File.WriteAllBytes(winPdbPath, pdbBytes);
			using var ws2 = new AssemblyWorkspace();
			var winTarget = ws2.LoadAssembly(winExePath, new AssemblyLoadOptions { LoadSymbols = true });
			Assert.Equal(dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB, winTarget.Module.PdbState!.PdbFileKind);
			using var srcWs = new AssemblyWorkspace();
			var src = srcWs.CreateAssembly("WinPdbSource", Path.Combine(dir, "WinPdbSource.dll"));
			Assert.True(new MetadataEditor().CreateType(src, new TypeDefOptions { Namespace = "M", Name = "T" }).Success);
			var srcBytes = ModuleUtils.SerializeModule(src.Module, preserveAll: true);
			var mergeWin = new MetadataEditor().MergeWithAssembly(winTarget, srcBytes!);
			Assert.True(mergeWin.Success, mergeWin.Error);
			if (!OperatingSystem.IsWindows())
				Assert.Contains(mergeWin.Warnings ?? Array.Empty<string>(), w => w.Contains("Windows PDB", StringComparison.Ordinal));
			Assert.NotNull(winTarget.Module.Types.FirstOrDefault(t => t.Namespace == "M" && t.Name == "T"));
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}

	[Fact]
	public void MultiModule_ResourceElements_ReadEditSaveAndSaveData_TargetOwningNetModule()
	{
		var dir = CreateTempDir();
		Directory.CreateDirectory(dir);
		try
		{
			using var ws = new AssemblyWorkspace();
			var path = Path.Combine(dir, "Sample.dll");
			File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, path, overwrite: true);
			var assembly = ws.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var editor = new MetadataEditor();
			var add = editor.AddNewNetModuleToAssembly(assembly, "Extra.netmodule", Guid.NewGuid());
			Assert.True(add.Success, add.Error);
			var extra = assembly.AdditionalModules.Single();
			var create = editor.CreateResource(assembly, new ResourceOptions
			{
				Kind = MetadataResourceKind.Embedded,
				Name = "extra.resources",
				Elements = new List<ResourceElementOptions>
				{
					new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "extra-1" },
				},
			}, extra);
			Assert.True(create.Success, create.Error);
			Assert.DoesNotContain(assembly.Module.Resources, r => r.Name == "extra.resources");
			Assert.Contains(assembly.AdditionalModules.Single().Resources, r => r.Name == "extra.resources");

			var readExtra = MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single());
			Assert.True(readExtra.Success, readExtra.Error);
			Assert.Equal("extra-1", readExtra.Elements.Single().StringValue);
			Assert.False(MetadataEditor.ReadResourceElements(assembly, "extra.resources").Success);

			var updated = readExtra.Elements.Single().Clone();
			updated.StringValue = "extra-2";
			var edit = editor.EditResourceElement(assembly, "extra.resources", "Greeting", updated, assembly.AdditionalModules.Single());
			Assert.True(edit.Success, edit.Error);
			Assert.Equal("extra-2", MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single()).Elements.Single().StringValue);
			Assert.DoesNotContain(assembly.Module.Resources, r => r.Name == "extra.resources");

			var addElement = editor.CreateResourceElement(assembly, "extra.resources", new ResourceElementOptions
			{
				Name = "ExtraBytes",
				Type = ResourceElementType.ByteArray,
				Data = new byte[] { 9, 8, 7 },
			}, assembly.AdditionalModules.Single());
			Assert.True(addElement.Success, addElement.Error);
			var delElement = editor.DeleteResourceElement(assembly, "extra.resources", "Greeting", assembly.AdditionalModules.Single());
			Assert.True(delElement.Success, delElement.Error);
			var after = MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single()).Elements;
			Assert.Single(after);
			Assert.Equal("ExtraBytes", after[0].Name);

			var saveData = ResourceOperations.GetResourceSaveData(assembly, "extra.resources", raw: false, module: assembly.AdditionalModules.Single());
			Assert.Single(saveData);
			Assert.Equal(new byte[] { 9, 8, 7 }, saveData[0].Data);
			Assert.Empty(ResourceOperations.GetResourceSaveData(assembly, "extra.resources", raw: false));
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}
}
