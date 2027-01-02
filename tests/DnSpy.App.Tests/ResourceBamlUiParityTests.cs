using System.Buffers.Binary;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ResourceBamlUiParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public string TempDir { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-resbaml-profile-" + Guid.NewGuid().ToString("N"));
			TempDir = Path.Combine(Path.GetTempPath(), "dnspy-next-resbaml-files-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(TempDir);
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<LoadedAssembly> LoadSampleCopyAsync(string name = "SampleCopy.dll")
		{
			var path = Path.Combine(TempDir, name);
			File.Copy(SamplePath, path, overwrite: true);
			Assert.True(await Vm.OpenAssemblyAsync(path, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Vm.Workspace.Assemblies.Single(a => string.Equals(a.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
			try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); } catch { }
		}
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 8000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (!condition())
		{
			if (Environment.TickCount64 > deadline)
				Assert.Fail(message);
			await Task.Delay(5);
			Dispatcher.UIThread.RunJobs();
		}
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] BuildBmp(int w, int h, Func<int, int, (byte B, byte G, byte R)> pixel)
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
				var (b, g, r) = pixel(x, y);
				data[row + x * 3] = b;
				data[row + x * 3 + 1] = g;
				data[row + x * 3 + 2] = r;
			}
		}
		return data;
	}

	private const string PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	private static void Write7Bit(BinaryWriter bw, int value)
	{
		uint v = unchecked((uint)value);
		while (v >= 0x80) { bw.Write((byte)(v | 0x80)); v >>= 7; }
		bw.Write((byte)v);
	}

	private static int EncodedIntSize(int value)
	{
		int size = 1;
		while ((value & ~0x7F) != 0) { value >>= 7; size++; }
		return size;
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

	private static byte[] BuildBaml(string text = "ExtraText")
	{
		using var ms = new MemoryStream();
		using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
		{
			bw.Write((uint)12);
			bw.Write(Encoding.Unicode.GetBytes("MSBAML"));
			for (int i = 0; i < 3; i++) { bw.Write((ushort)0); bw.Write((ushort)0x60); }
		}
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write("UiAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"); });
		SizedRecord(ms, 0x1b, bw => { bw.Write(PresentationNs); bw.Write("System.Windows.Controls"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write("System.Windows.Controls.TextBlock"); });
		SizedRecord(ms, 0x1f, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Text"); });
		SizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write(PresentationNs); bw.Write((ushort)0); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		SizedRecord(ms, 0x05, bw => { bw.Write((ushort)0); bw.Write(text); });
		FixedRecord(ms, 0x1a);
		SizedRecord(ms, 0x10, bw => bw.Write("Element text"));
		FixedRecord(ms, 0x39);
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	private static AssemblyTreeNode FindResourceNode(LoadedAssembly assembly, string resourceName, string? moduleName = null)
	{
		foreach (var moduleNode in assembly.Tree.GetChildren().Where(n => n.Category == AssemblyNodeCategory.Module))
		{
			var name = moduleNode.MetadataObject is ModuleDef md ? md.Name?.String : null;
			if (moduleName is not null && !string.Equals(name, moduleName, StringComparison.Ordinal))
				continue;
			var resources = moduleNode.GetChildren().FirstOrDefault(n => n.FullName == "Resources");
			var node = resources?.GetChildren().FirstOrDefault(n => string.Equals(n.Name, resourceName, StringComparison.Ordinal));
			if (node is not null)
				return node;
		}
		throw new Xunit.Sdk.XunitException($"Resource node '{resourceName}' not found.");
	}

	private static AssemblyTreeNode FindElementNode(LoadedAssembly assembly, string resourceName, string elementName, string? moduleName = null)
	{
		var res = FindResourceNode(assembly, resourceName, moduleName);
		return res.GetChildren().FirstOrDefault(n => string.Equals(n.Name, elementName, StringComparison.Ordinal))
			?? throw new Xunit.Sdk.XunitException($"Element node '{elementName}' not found.");
	}

	[Fact]
	public void ImageListSettingsViewModel_ScalesMismatchedSourceImages_AndRejectsEmptyLists()
	{
		var vm = new ImageListSettingsViewModel("scaled.ImageList");
		// Smaller source (8x8) used to be skipped leaving a blank frame.
		vm.AddImageFileBytes(BuildBmp(8, 8, (_, _) => ((byte)10, (byte)20, (byte)30)));
		// Wider source (32x16) used to be copied with the wrong 16-pixel row stride.
		vm.AddImageFileBytes(BuildBmp(32, 16, (x, _) => x < 16 ? ((byte)0, (byte)0, (byte)200) : ((byte)0, (byte)200, (byte)0)));
		vm.WidthText = "16";
		vm.HeightText = "16";
		vm.ColorDepthIndex = 4;
		vm.TransparentColorText = "Transparent";
		var options = vm.BuildOptions(out var error);
		Assert.NotNull(options);
		Assert.Null(error);
		Assert.True(ImageListStreamerCodec.TryParse(options!.Data!, out var doc, out var parseError), parseError);
		Assert.Equal(2, doc!.FrameCount);
		Assert.All(doc.Frames, f => Assert.Equal(16, f.Width));
		Assert.All(doc.Frames, f => Assert.Equal(16, f.Height));
		Assert.All(Enumerable.Range(0, 16 * 16), i =>
		{
			Assert.Equal(10, doc.Frames[0].Bgra[i * 4]);
			Assert.Equal(20, doc.Frames[0].Bgra[i * 4 + 1]);
			Assert.Equal(30, doc.Frames[0].Bgra[i * 4 + 2]);
			Assert.Equal(255, doc.Frames[0].Bgra[i * 4 + 3]);
		});
		// Scaled 32x16 frame: left half red (blue byte 200), right half green (green byte 200).
		Assert.Equal(0, doc.Frames[1].Bgra[(8 * 16 + 3) * 4]);
		Assert.Equal(200, doc.Frames[1].Bgra[(8 * 16 + 3) * 4 + 2]);
		Assert.Equal(200, doc.Frames[1].Bgra[(8 * 16 + 12) * 4 + 1]);

		// Zero-frame edge case: creation/edit cannot build or save an empty image list.
		var empty = new ImageListSettingsViewModel("empty.ImageList");
		Assert.False(empty.CanSave);
		Assert.Null(empty.BuildOptions(out var emptyError));
		Assert.NotNull(emptyError);
		vm.RemoveImageAt(0);
		vm.RemoveImageAt(0);
		Assert.False(vm.CanSave);
		Assert.Null(vm.BuildOptions(out var removedError));
		Assert.NotNull(removedError);
	}

	[AvaloniaFact]
	public async Task BamlDisassembly_OpensAsText_HighlightsAndInlineSaves_MarkSaved_AndRawBamlSavePreservesPayload()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("BamlUi.dll");
		var baml = BuildBaml("UiText");
		var create = new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "views/ui.baml",
			Data = baml,
			Attributes = ManifestResourceAttributes.Public,
		});
		Assert.True(create.Success, create.Error);
		var settings = vm.CreateSettingsSnapshot();
		settings.BamlDisassembleBaml = true;
		vm.ApplySettings(settings);
		var node = FindResourceNode(assembly, "views/ui.baml");
		await vm.OpenNodeAsync(node);
		await WaitUntilAsync(() => vm.ActiveDocument?.Node == node, "BAML document did not open.");
		var doc = vm.ActiveDocument!;
		Assert.Equal(CodeDocumentKind.Baml, doc.Kind);
		Assert.True(doc.BamlDisassemble);
		Assert.Equal(CodeLanguage.Text, doc.Highlighted.Language);
		Assert.NotNull(doc.BamlRawBytes);
		Assert.Equal(baml, doc.BamlRawBytes!);
		Assert.Contains("ElementStart", doc.Text);

		// Toggle back to XAML, modify preview, then inline-save as XAML and verify it is marked saved.
		Assert.True(await vm.ToggleBamlDisassembleAsync(doc));
		Assert.False(doc.BamlDisassemble);
		Assert.Equal(CodeLanguage.Xml, doc.Highlighted.Language);
		Assert.Contains("UiText", doc.Text);
		doc.FindQuery = "TextBlock";
		doc.ReplaceText = "Label";
		Assert.True(doc.ReplaceAll() > 0);
		Assert.True(doc.IsModified);
		var xamlPath = Path.Combine(session.TempDir, "inline-ui.xaml");
		session.Dialogs.NextSaveFile = xamlPath;
		Assert.Equal(1, await vm.SaveResourceDocumentAsync(doc));
		Assert.Contains("Label", await File.ReadAllTextAsync(xamlPath));
		Assert.False(doc.IsModified);

		// Disassembly mode accepts the inline save but must preserve the raw BAML payload, not the
		// human-readable disassembly listing, under the .baml extension.
		Assert.True(await vm.ToggleBamlDisassembleAsync(doc));
		Assert.True(doc.BamlDisassemble);
		var inlineRawPath = Path.Combine(session.TempDir, "inline-ui.baml");
		session.Dialogs.NextSaveFile = inlineRawPath;
		Assert.Equal(1, await vm.SaveResourceDocumentAsync(doc));
		Assert.Equal(baml, await File.ReadAllBytesAsync(inlineRawPath));

		var codeRawPath = Path.Combine(session.TempDir, "code-ui.baml");
		session.Dialogs.NextSaveFile = codeRawPath;
		await vm.SaveCodeDocumentAsync(doc);
		Assert.Equal(baml, await File.ReadAllBytesAsync(codeRawPath));
	}

	[AvaloniaFact]
	public async Task MultiModule_ResourceUI_SaveAndBamlOpen_TargetOwningNetModule()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("MultiResUi.dll");
		var editor = new MetadataEditor();
		var add = editor.AddNewNetModuleToAssembly(assembly, "Extra.netmodule", Guid.NewGuid());
		Assert.True(add.Success, add.Error);
		var extra = assembly.AdditionalModules.Single();
		var createRes = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "extra.resources",
			Elements = new List<ResourceElementOptions>
			{
				new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "extra-ui-1" },
			},
		}, extra);
		Assert.True(createRes.Success, createRes.Error);
		extra = assembly.AdditionalModules.Single();
		var baml = BuildBaml("NetModuleText");
		var createBaml = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "views/extra.baml",
			Data = baml,
			Attributes = ManifestResourceAttributes.Public,
		}, extra);
		Assert.True(createBaml.Success, createBaml.Error);
		assembly.RefreshTree();

		// ResourceElementEditorViewModel resolves the owning netmodule (explicit or via resource lookup).
		var resNode = FindResourceNode(assembly, "extra.resources", "Extra.netmodule");
		var model = vm.CreateResourceElementEditorModel(resNode);
		Assert.NotNull(model);
		Assert.Equal("Extra.netmodule", model!.TargetModule.Name?.String);
		model.SelectedElement!.ValueText = "extra-ui-2";
		Assert.True(vm.ApplyResourceElementEditor(model, "Edited netmodule resource"));
		Assert.Equal("extra-ui-2", MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single()).Elements.Single().StringValue);
		Assert.DoesNotContain(assembly.Module.Resources, r => r.Name == "extra.resources");

		// Specialized edit and delete element also target the netmodule.
		var elementNode = FindElementNode(assembly, "extra.resources", "Greeting", "Extra.netmodule");
		var refOptions = Assert.IsType<ResourceElementRef>(elementNode.MetadataObject).Options.Clone();
		refOptions.StringValue = "extra-ui-3";
		Assert.True(vm.ApplyResourceElementSettings(elementNode, refOptions));
		Assert.Equal("extra-ui-3", MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single()).Elements.Single().StringValue);
		Assert.True(await vm.DeleteResourceElementAsync(FindElementNode(assembly, "extra.resources", "Greeting", "Extra.netmodule")));
		Assert.Empty(MetadataEditor.ReadResourceElements(assembly, "extra.resources", assembly.AdditionalModules.Single()).Elements);

		// Raw container save reads the netmodule bytes, not the manifest module.
		resNode = FindResourceNode(assembly, "extra.resources", "Extra.netmodule");
		var rawPath = Path.Combine(session.TempDir, "extra-raw.resources");
		session.Dialogs.NextSaveFile = rawPath;
		Assert.Equal(1, await vm.SaveResourcesAsync(resNode, raw: true, useSubDirectories: false));
		var expectedRaw = ((EmbeddedResource)assembly.AdditionalModules.Single().Resources.First(r => r.Name == "extra.resources")).CreateReader().ToArray();
		Assert.Equal(expectedRaw, await File.ReadAllBytesAsync(rawPath));

		// BAML decompilation/read also operates on the netmodule resource.
		var bamlNode = FindResourceNode(assembly, "views/extra.baml", "Extra.netmodule");
		await vm.OpenNodeAsync(bamlNode);
		await WaitUntilAsync(() => vm.ActiveDocument?.Node == bamlNode, "Netmodule BAML document did not open.");
		var doc = vm.ActiveDocument!;
		Assert.Equal(CodeDocumentKind.Baml, doc.Kind);
		Assert.Contains("NetModuleText", doc.Text);
		Assert.Equal(baml, doc.BamlRawBytes);
		Assert.DoesNotContain(assembly.Module.Resources, r => r.Name == "views/extra.baml");
	}

	[AvaloniaFact]
	public async Task MergeWithAssembly_LogsDurableWarningsToOutput()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("MergeWarnTarget.dll");
		var sourcePath = Path.Combine(session.TempDir, "MergeWarnSource.dll");
		using var sourceWs = new AssemblyWorkspace();
		var sourceAssembly = sourceWs.CreateAssembly("MergeWarnSource", sourcePath);
		sourceAssembly.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 1 }, ManifestResourceAttributes.Public));
		sourceAssembly.Module.Resources.Add(new EmbeddedResource("dup.bin", new byte[] { 2 }, ManifestResourceAttributes.Public));
		File.WriteAllBytes(sourcePath, ModuleUtils.SerializeModule(sourceAssembly.Module, preserveAll: true)!);
		var result = await vm.MergeWithAssemblyAsync(assembly, sourcePath);
		Assert.True(result.Success, result.Error);
		Assert.NotNull(result.Warnings);
		Assert.Contains(result.Warnings!, w => w.Contains("dup.bin", StringComparison.Ordinal));
		Assert.Contains(vm.Output.Entries, e => e.Message.Contains("dup.bin", StringComparison.Ordinal) && e.Message.Contains(Localization.T("Warning"), StringComparison.Ordinal));
	}
}
