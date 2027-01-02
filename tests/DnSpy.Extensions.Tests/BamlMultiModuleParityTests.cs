using System.Text;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extension.BamlDecompiler;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class BamlMultiModuleParityTests
{
	private const string PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	private static byte[] BuildHeader()
	{
		using var ms = new MemoryStream();
		using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
		bw.Write((uint)12);
		bw.Write(Encoding.Unicode.GetBytes("MSBAML"));
		for (int i = 0; i < 3; i++)
		{
			bw.Write((ushort)0);
			bw.Write((ushort)0x60);
		}
		bw.Flush();
		return ms.ToArray();
	}

	private static int EncodedIntSize(int value)
	{
		int size = 1;
		while ((value & ~0x7F) != 0) { value >>= 7; size++; }
		return size;
	}

	private static void Write7Bit(BinaryWriter bw, int value)
	{
		uint v = unchecked((uint)value);
		while (v >= 0x80) { bw.Write((byte)(v | 0x80)); v >>= 7; }
		bw.Write((byte)v);
	}

	private static void FixedRecord(MemoryStream ms, byte type, Action<BinaryWriter>? payload = null)
	{
		ms.WriteByte(type);
		using var pms = new MemoryStream();
		using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true))
			payload?.Invoke(bw);
		ms.Write(pms.ToArray());
	}

	private static void SizedRecord(MemoryStream ms, byte type, Action<BinaryWriter> payload)
	{
		byte[] data;
		using (var pms = new MemoryStream())
		{
			using (var bw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true))
				payload(bw);
			data = pms.ToArray();
		}
		int size = data.Length + EncodedIntSize(EncodedIntSize(data.Length) + data.Length);
		ms.WriteByte(type);
		using var wms = new MemoryStream();
		using (var bw = new BinaryWriter(wms, Encoding.UTF8, leaveOpen: true))
			Write7Bit(bw, size);
		ms.Write(wms.ToArray());
		ms.Write(data);
	}

	private static byte[] BuildBaml()
	{
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write("ExtraAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"); });
		SizedRecord(ms, 0x1b, bw => { bw.Write(PresentationNs); bw.Write("System.Windows.Controls"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write("System.Windows.Controls.TextBlock"); });
		SizedRecord(ms, 0x1f, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Text"); });
		SizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write(PresentationNs); bw.Write((ushort)0); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		SizedRecord(ms, 0x05, bw => { bw.Write((ushort)0); bw.Write("ExtraText"); });
		FixedRecord(ms, 0x1a);
		SizedRecord(ms, 0x10, bw => bw.Write("Element text"));
		FixedRecord(ms, 0x39);
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	[Fact]
	public void MultiModule_NetModuleBamlResource_IsFoundReadAndDecompiledThroughOwningModule()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-baml-multimod-", Guid.NewGuid().ToString("N"));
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
			var baml = BuildBaml();
			var create = editor.CreateResource(assembly, new ResourceOptions
			{
				Kind = MetadataResourceKind.Embedded,
				Name = "views/extra.baml",
				Data = baml,
				Attributes = ManifestResourceAttributes.Public,
			}, extra);
			Assert.True(create.Success, create.Error);
			extra = assembly.AdditionalModules.Single();
			// Also place a .resources bundle containing a BAML Stream element in the netmodule.
			var bundleBytes = ResourceElementCodec.Write(extra, new[]
			{
				new ResourceElementOptions { Name = "views/bundle.baml", Type = ResourceElementType.Stream, Data = baml },
			});
			var createBundle = editor.CreateResource(assembly, new ResourceOptions
			{
				Kind = MetadataResourceKind.Embedded,
				Name = "extra.g.resources",
				Data = bundleBytes,
				Attributes = ManifestResourceAttributes.Public,
			}, extra);
			Assert.True(createBundle.Success, createBundle.Error);
			extra = assembly.AdditionalModules.Single();
			Assert.DoesNotContain(assembly.Module.Resources, r => r.Name == "views/extra.baml" || r.Name == "extra.g.resources");

			var ext = new BamlDecompilerExtension();
			Assert.True(ext.IsBamlResourceInModule(assembly, extra, "views/extra.baml", out var entry));
			Assert.Equal("views/extra.baml", entry);
			Assert.True(ext.IsBamlResource(assembly, "views/extra.baml", out entry));
			Assert.True(ext.IsBamlResourceInModule(assembly, extra, "extra.g.resources", out var bundleEntry));
			Assert.Equal("views/bundle.baml", bundleEntry);
			Assert.True(ext.IsBamlResource(assembly, "extra.g.resources", out _));

			Assert.True(ext.TryGetBamlEntryBytesInModule(assembly, extra, "views/extra.baml", null, out var raw, out var error), error);
			Assert.Equal(baml, raw);
			Assert.True(ext.TryGetBamlEntryBytes(assembly, "views/extra.baml", null, out var rawFallback, out error), error);
			Assert.Equal(baml, rawFallback);
			Assert.True(ext.TryGetBamlEntryBytesInModule(assembly, extra, "extra.g.resources", "views/bundle.baml", out var bundleRaw, out error), error);
			Assert.Equal(baml, bundleRaw);

			var options = new BamlDecompilationOptions();
			var standalone = ext.DecompileInModule(assembly, extra, "views/extra.baml", null, options);
			Assert.True(standalone.Success, standalone.Error);
			Assert.Contains("TextBlock", standalone.Xaml);
			Assert.Contains("ExtraText", standalone.Xaml);
			var bundle = ext.DecompileInModule(assembly, extra, "extra.g.resources", "views/bundle.baml", options);
			Assert.True(bundle.Success, bundle.Error);
			Assert.Contains("ExtraText", bundle.Xaml);
			var bytesOnly = ext.DecompileBytesForModule(baml, assembly, extra, options);
			Assert.True(bytesOnly.Success, bytesOnly.Error);
			Assert.Contains("ExtraText", bytesOnly.Xaml);
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}
}
