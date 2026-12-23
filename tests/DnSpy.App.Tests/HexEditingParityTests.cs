using System.Text;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using dnlib.DotNet;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class HexEditingParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	[Fact]
	public void HexDocument_DirtyTracksSavedContent_AfterUndoAndDivergentEdit()
	{
		using var doc = HexDocument.FromBytes(new byte[] { 0x01, 0x02, 0x03, 0x04 });
		Assert.True(doc.SetByte(0, 0x11));
		doc.MarkSaved();
		Assert.False(doc.IsDirty);
		Assert.True(doc.Undo());
		Assert.True(doc.IsDirty);
		Assert.True(doc.SetByte(1, 0x22));
		Assert.True(doc.IsDirty); // redo stack discarded; content differs from the saved bytes
		Assert.Equal(new byte[] { 0x01, 0x22, 0x03, 0x04 }, doc.Bytes);

		// Saving at an undone state stays clean after redo/undo round trips only when content matches.
		doc.MarkSaved();
		Assert.False(doc.IsDirty);
		Assert.True(doc.Undo());
		Assert.True(doc.IsDirty);
		Assert.True(doc.Redo());
		Assert.False(doc.IsDirty);
	}

	[Fact]
	public void HexDocument_Edits_UndoRedo_Dirty_AndSearch()
	{
		var bytes = new byte[] { 0x10, 0x20, 0x30, 0xAA, 0xBB, 0xAA, 0xBB, 0x40 };
		using var doc = HexDocument.FromBytes(bytes, "test.bin");
		Assert.False(doc.IsDirty);
		Assert.True(doc.SetByte(0, 0xFF));
		Assert.Equal(0xFF, doc[0]);
		Assert.True(doc.IsDirty);
		Assert.True(doc.InsertBytes(2, new byte[] { 0x77, 0x88 }));
		Assert.Equal(10, doc.Length);
		Assert.Equal(0x77, doc[2]);
		Assert.True(doc.ReplaceBytes(0, 1, new byte[] { 0x11, 0x22 }));
		Assert.Equal(11, doc.Length);
		Assert.True(doc.Undo());
		Assert.True(doc.Undo());
		Assert.True(doc.Undo());
		Assert.False(doc.IsDirty);
		Assert.Equal(bytes, doc.Bytes);
		Assert.True(doc.Redo());
		Assert.Equal(0xFF, doc[0]);
		Assert.True(doc.Fill(0, 2, 0x99));
		Assert.Equal(new byte[] { 0x99, 0x99 }, doc.Bytes.Take(2).ToArray());
		Assert.True(doc.DeleteBytes(6, 2));
		doc.MarkSaved();
		Assert.False(doc.IsDirty);

		var pattern = new byte[] { 0xAA, 0xBB };
		using var searchDoc = HexDocument.FromBytes(bytes);
		var matches = searchDoc.FindAll(pattern);
		Assert.Equal(new long[] { 3, 5 }, matches);
		Assert.Equal(3, searchDoc.Find(pattern, 0, forward: true));
		Assert.Equal(5, searchDoc.Find(pattern, 4, forward: true));
		Assert.Equal(5, searchDoc.Find(pattern, 5, forward: false));
		Assert.Equal(5, searchDoc.Find(pattern, 0, forward: false)); // wrap to last match
	}

	[AvaloniaFact]
	public void HexView_Typing_Paste_Fill_CopyFormats_AndSearch()
	{
		var view = new HexView { Bytes = new byte[16], BytesPerRow = 16, GroupSize = 4 };
		try
		{
			Assert.False(view.IsDirty);
			Assert.True(view.TypeHexDigit(0x4));
			Assert.True(view.TypeHexDigit(0x1));
			Assert.Equal(0x41, view.Document![0]);
			Assert.Equal(1, view.CaretOffset);
			Assert.True(view.IsDirty);
			Assert.True(view.TypeHexString("4243"));
			Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, view.Document.Bytes.Take(3).ToArray());
			Assert.True(view.UndoEdit());
			Assert.Equal(new byte[] { 0x41, 0x00, 0x00 }, view.Document.Bytes.Take(3).ToArray());
			Assert.True(view.RedoEdit());
			Assert.Equal(0x42, view.Document.Bytes[1]);

			view.GoToOffset(4);
			Assert.True(view.PasteText("Hello", insert: false, format: HexPasteFormat.Utf8));
			Assert.Equal("Hello", Encoding.UTF8.GetString(view.Document.Bytes, 4, 5));
			view.GoToOffset(0);
			Assert.True(view.PasteText("6869", insert: false, format: HexPasteFormat.HexBytes));
			Assert.Equal(0x68, view.Document.Bytes[0]);
			Assert.Equal(0x69, view.Document.Bytes[1]);
			var utf16 = Encoding.Unicode.GetBytes("AB");
			view.GoToOffset(6);
			Assert.True(view.PasteText("AB", insert: false, format: HexPasteFormat.Unicode));
			Assert.Equal(utf16, view.Document.Bytes.Skip(6).Take(4).ToArray());
			var blob = view.PasteText("010203", insert: false, format: HexPasteFormat.MetadataBlob);
			Assert.True(blob);

			view.SelectRange(2, 4);
			Assert.True(view.FillSelection(0xCC));
			Assert.All(view.GetSelectedBytes(), b => Assert.Equal(0xCC, b));
			view.SelectRange(0, 4);
			Assert.Equal("new byte[] { 0x68, 0x69, 0xCC, 0xCC }", view.GetSelectedText(HexCopyFormat.CSharpByteArray));
			Assert.Equal("New Byte() { &H68, &H69, &HCC, &HCC }", view.GetSelectedText(HexCopyFormat.VbByteArray));
			Assert.Equal("0x0", view.GetSelectedText(HexCopyFormat.Offset).Replace("00000000", "0"));
			Assert.Equal(4, view.GetSelectedBytes().Length);
			Assert.Contains("Bytes:", view.GetSelectedText(HexCopyFormat.CopySpecial));
			Assert.StartsWith("hi", view.GetSelectedText(HexCopyFormat.Utf8String));

			var pattern = new byte[] { 0xCC, 0xCC };
			var found = view.FindNext(pattern, forward: true);
			Assert.Equal(2, found);
			Assert.Equal(3, view.SearchMatchCount);
			Assert.Equal(2, view.SelectionLength);
			Assert.True(view.HasSelection);
			view.ClearSearch();
			Assert.Equal(0, view.SearchMatchCount);

			view.InsertMode = true;
			view.GoToOffset(0);
			Assert.True(view.TypeAsciiChar('Z'));
			Assert.Equal(0x5A, view.Document.Bytes[0]);
			Assert.Equal(18, view.Document.Length);
		}
		finally
		{
			view.Document?.Dispose();
		}
	}

	[Fact]
	public void HexStructureMap_And_MetadataTableSorter_WorkOnRealAssembly()
	{
		var bytes = File.ReadAllBytes(SamplePath);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var map = HexStructureMap.TryBuild(assembly, bytes);
		var dos = map.Find(0);
		Assert.NotNull(dos);
		Assert.Contains("DOS Header", dos!.Description, StringComparison.Ordinal);
		var method = assembly.Module.GetTypes().SelectMany(t => t.Methods).First(m => m.RVA != 0);
		long methodOffset = HexAddressing.RvaToFileOffset(bytes, (long)method.RVA);
		var methodRange = map.Find(methodOffset);
		Assert.NotNull(methodRange);
		Assert.Contains("Method", methodRange!.Description, StringComparison.Ordinal);

		uint token = method.MDToken.Raw;
		Assert.True(HexAddressing.TryTokenToFileOffset(bytes, token, out long tokenOffset, out var tokenDesc));
		Assert.InRange(tokenOffset, 0, bytes.Length - 1);
		Assert.Contains("MethodDef", tokenDesc, StringComparison.Ordinal);
		var rva = HexAddressing.FileOffsetToRva(bytes, methodOffset);
		Assert.Equal(methodOffset, HexAddressing.RvaToFileOffset(bytes, rva));

		using var doc = HexDocument.FromBytes(bytes, "sample.dll");
		var before = (byte[])bytes.Clone();
		Assert.True(MetadataTableSorter.TrySort(doc, "CustomAttribute", out var table, out var error), error);
		Assert.Equal("CustomAttribute", table);
		byte[] sortedOnce = (byte[])doc.Bytes.Clone();
		// Reverse rows of the CustomAttribute table, then sort it back.
		using (var md0 = ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			var caTable = md0.TablesStream.Get(dnlib.DotNet.MD.Table.CustomAttribute);
			Assert.NotNull(caTable);
			long start = (long)caTable!.StartOffset;
			int rowSize = (int)caTable.RowSize;
			int rows = (int)caTable.Rows;
			Assert.True(rows >= 2);
			var reversed = new byte[rows * rowSize];
			for (int i = 0; i < rows; i++)
				Buffer.BlockCopy(sortedOnce, (int)(start + i * rowSize), reversed, (rows - 1 - i) * rowSize, rowSize);
			doc.Bytes = sortedOnce;
			doc.ReplaceBytes(start, reversed.Length, reversed);
		}
		Assert.True(doc.IsDirty);
		var reversedBytes = (byte[])doc.Bytes.Clone();
		Assert.False(reversedBytes.AsSpan().SequenceEqual(before));
		Assert.True(MetadataTableSorter.TrySort(doc, "CustomAttribute", out table, out error), error);
		using (var reloaded = ModuleDefMD.Load(doc.Bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			Assert.NotNull(reloaded.Assembly);
		Assert.False(doc.Bytes.AsSpan().SequenceEqual(reversedBytes));
		Assert.True(doc.Undo());
		Assert.True(doc.Undo());
		Assert.Equal(before, doc.Bytes);
	}

	[AvaloniaFact]
	public void HexGoToDialog_ResolvesOffsets_Rva_Percentage_And_MetadataTokens()
	{
		var bytes = File.ReadAllBytes(SamplePath);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		using var doc = HexDocument.FromBytes(bytes, "sample.dll");
		var dialog = new HexGoToDialog(assembly, bytes, doc, currentOffset: 123);
		try
		{
			Assert.Equal(7, HexGoToDialog.ModeNames.Count);
			dialog.KindIndex = 0;
			dialog.AddressText = "0x40";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.Equal(0x40, dialog.ResultOffset);

			dialog.KindIndex = 3; // current position
			dialog.AddressText = "";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.Equal(123, dialog.ResultOffset);

			dialog.KindIndex = 4; // percentage
			dialog.AddressText = "50";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.Equal(doc.Length / 2, dialog.ResultOffset);

			dialog.KindIndex = 2; // RVA
			dialog.AddressText = "0x2000";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.Equal(HexAddressing.RvaToFileOffset(bytes, 0x2000), dialog.ResultOffset);

			var method = assembly.Module.GetTypes().SelectMany(t => t.Methods).First(m => m.RVA != 0);
			dialog.KindIndex = 5; // metadata token
			dialog.AddressText = $"0x{method.MDToken.Raw:X8}";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.True(HexAddressing.TryTokenToFileOffset(bytes, method.MDToken.Raw, out long expected, out _));
			Assert.Equal(expected, dialog.ResultOffset);

			dialog.KindIndex = 6; // metadata table row
			dialog.AddressText = "MethodDef 1";
			Assert.True(dialog.Validate(), dialog.ValidationError);

			dialog.KindIndex = 0;
			dialog.AddressText = "0x10";
			dialog.SelectRange = true;
			dialog.RangeLengthText = "32";
			Assert.True(dialog.Validate(), dialog.ValidationError);
			Assert.Equal(32, dialog.ResultLength);

			dialog.AddressText = "not-an-address";
			Assert.False(dialog.Validate());
			Assert.NotNull(dialog.ValidationError);
		}
		finally
		{
			dialog.Close();
		}
	}

	[AvaloniaFact]
	public async Task ResourceElementEditor_Preview_ImageListStreamer_And_Apply()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var editor = new MetadataEditor();
		var create = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "test.resources",
			Elements = new List<ResourceElementOptions>
			{
				new() { Name = "Text", Type = ResourceElementType.String, StringValue = "hello" },
				new() { Name = "Number", Type = ResourceElementType.Int32, Value = 7 },
			},
		});
		Assert.True(create.Success, create.Error);

		var vm = new ResourceElementEditorViewModel(assembly, "test.resources");
		Assert.Equal(2, vm.Elements.Count);
		vm.AddElement(ResourceElementType.ByteArray);
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
		Assert.True(vm.SetSelectedData(png, imageStream: true, name: "image.png"));
		Assert.Equal(ResourceElementType.Stream, vm.SelectedElement!.Type);
		Assert.NotNull(vm.SelectedImagePreview);
		vm.SelectedElement = vm.Elements.First(e => e.Name == "Text");
		vm.SelectedElement.ValueText = "changed";
		Assert.True(vm.CommitSelected(), vm.Error);

		var streamer = vm.AddElement(ResourceElementType.SerializedType);
		streamer.SerializedTypeName = "System.Windows.Forms.ImageListStreamer, System.Windows.Forms";
		var initialFrame = new byte[16 * 16 * 4];
		for (int i = 0; i < initialFrame.Length; i += 4) { initialFrame[i + 3] = 255; initialFrame[i + 2] = 200; }
		var payload = ImageListStreamerCodec.CreateSerializedPayload(16, 16, hasMask: true, new[] { initialFrame }, compressed: true);
		streamer.DataHex = Convert.ToHexString(payload);
		Assert.True(streamer.IsImageListStreamer);
		Assert.False(streamer.IsReadOnlyElement);
		Assert.Equal(string.Empty, streamer.ReadOnlyReason);
		Assert.Single(streamer.ImageListFrames);
		Assert.NotNull(vm.GetSelectedImageListFramePreview(0));
		Assert.True(vm.AddSelectedImageListFrame(png));
		Assert.Equal(2, streamer.ImageListFrames.Count);
		var bmp = MakeTinyBmp(16, 16, 9, 8, 7);
		Assert.True(vm.ReplaceSelectedImageListFrame(1, bmp));
		Assert.Equal(2, streamer.ImageListFrames.Count);
		Assert.True(vm.RemoveSelectedImageListFrame(0));
		Assert.Single(streamer.ImageListFrames);
		var imageListBytes = Convert.FromHexString(streamer.DataHex);
		Assert.True(ImageListStreamerCodec.TryParse(imageListBytes, out var parsedStreamer, out var streamerError), streamerError);
		Assert.Equal(1, parsedStreamer!.FrameCount);

		var serializedImage = vm.AddElement(ResourceElementType.SerializedType);
		serializedImage.SerializedTypeName = "System.Drawing.Bitmap, System.Drawing";
		var originalPngWrapper = SerializedImageUtilities.SerializeBitmap(png);
		serializedImage.DataHex = Convert.ToHexString(originalPngWrapper);
		Assert.False(serializedImage.IsReadOnlyElement);
		Assert.Equal("PNG", serializedImage.SerializedImage!.ImageFormat);
		Assert.True(vm.ReplaceSelectedSerializedImage(bmp));
		var replacedWrapper = Convert.FromHexString(serializedImage.DataHex);
		Assert.True(SerializedImageUtilities.TryParse(replacedWrapper, serializedImage.SerializedTypeName, out var replacedInfo, out var imageError), imageError);
		Assert.Equal("BMP", replacedInfo!.ImageFormat);
		Assert.Equal(bmp, replacedInfo.GetImageBytes());
		// The serialized wrapper prefix/suffix bytes are identical; only the inner image changed.
		Assert.Equal(originalPngWrapper.AsSpan(0, 40).ToArray(), replacedWrapper.AsSpan(0, 40).ToArray());

		vm.SelectedElement = vm.Elements.First(e => e.Name == "Text");
		Assert.True(vm.CommitSelected(), vm.Error);
		var result = vm.Save();
		Assert.True(result.Success, result.Error);
		var read = MetadataEditor.ReadResourceElements(assembly, "test.resources");
		Assert.True(read.Success, read.Error);
		Assert.Equal("changed", read.Elements.First(e => e.Name == "Text").StringValue);
		Assert.Contains(read.Elements, e => e.Name == "image.png" && e.Type == ResourceElementType.Stream);
		Assert.Contains(read.Elements, e => e.Name.StartsWith("SerializedType", StringComparison.Ordinal) && e.TypeName!.Contains("ImageListStreamer"));
		Assert.Contains(read.Elements, e => e.Name.StartsWith("SerializedType", StringComparison.Ordinal) && e.TypeName!.Contains("System.Drawing.Bitmap"));
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public void ResourceElementEditorDialog_RendersImageListAndSerializedImageEditors()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var editor = new MetadataEditor();
		var create = editor.CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "ui.resources",
			Elements = new List<ResourceElementOptions>(),
		});
		Assert.True(create.Success, create.Error);
		var vm = new ResourceElementEditorViewModel(assembly, "ui.resources");
		var streamer = vm.AddElement(ResourceElementType.SerializedType);
		streamer.SerializedTypeName = "System.Windows.Forms.ImageListStreamer, System.Windows.Forms";
		var frame = new byte[16 * 16 * 4];
		for (int i = 0; i < frame.Length; i += 4) { frame[i + 3] = 255; frame[i + 2] = 180; }
		streamer.DataHex = Convert.ToHexString(ImageListStreamerCodec.CreateSerializedPayload(16, 16, true, new[] { frame }, true));
		var dialog = new ResourceElementEditorDialog(vm) { Width = 860, Height = 620 };
		try
		{
			dialog.Show();
			Dispatcher.UIThread.RunJobs();
			AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
			Dispatcher.UIThread.RunJobs();
			var bitmap = dialog.CaptureRenderedFrame();
			Assert.NotNull(bitmap);
			var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
			Directory.CreateDirectory(dir);
			var path = Path.Combine(dir, "resource-element-editor-imagelist.png");
			bitmap!.Save(path, PngBitmapEncoderOptions.Default);
			Assert.True(new FileInfo(path).Length > 5_000);
		}
		finally
		{
			dialog.Close();
			Dispatcher.UIThread.RunJobs();
			ThemeManager.Apply(ThemeKind.Dark);
		}
	}

	private static byte[] MakeTinyBmp(int w, int h, byte b, byte g, byte r)
	{
		int stride = ((w * 24 + 31) / 32) * 4;
		int size = 54 + stride * h;
		var data = new byte[size];
		data[0] = (byte)'B'; data[1] = (byte)'M';
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), size);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), w);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), h);
		System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
		System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), 24);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), stride * h);
		for (int y = 0; y < h; y++)
		{
			int row = 54 + (h - 1 - y) * stride;
			for (int x = 0; x < w; x++)
			{
				data[row + x * 3] = b; data[row + x * 3 + 1] = g; data[row + x * 3 + 2] = r;
			}
		}
		return data;
	}

	private sealed class FakeBamlExtension : DnSpy.Extensions.IBamlDecompilerExtension
	{
		public string Id => "fake";
		public string Name => "Fake";
		public string Version => "1";
		public string Description => "fake";
		public string Category => "test";
		public void Initialize(DnSpy.Extensions.IExtensionHost host) { }
		public bool IsBamlResource(LoadedAssembly assembly, string resourceName, out string? entryName) { entryName = null; return false; }
		public IReadOnlyList<string> ListBamlEntries(LoadedAssembly assembly, string resourceName) => Array.Empty<string>();
		public DnSpy.Extensions.BamlDecompileResult Decompile(LoadedAssembly assembly, string resourceName, string? entryName = null, CancellationToken cancellationToken = default) =>
			new(false, null, "not used");
		public DnSpy.Extensions.BamlDecompileResult DecompileBytes(byte[] bamlBytes, LoadedAssembly? assembly, CancellationToken cancellationToken = default) =>
			new(true, "<UserControl/>", null, "test.baml", new[] { "warning-not-a-reference" })
			{
				TypeName = "TestNs.TestControl",
				ReferencedAssemblies = new[] { "PresentationCore" },
			};
	}

	[AvaloniaFact]
	public void ExportViewModel_Language_DontReferenceStdLib_And_BamlCallbackContract()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var vm = new ExportToProjectViewModel(new[] { assembly }, bamlDecompiler: new FakeBamlExtension())
		{
			Directory = Path.Combine(Path.GetTempPath(), "dnspy-export-vm-" + Guid.NewGuid().ToString("N")),
			SolutionFilename = "Test.sln",
		};
		try
		{
			Assert.Equal(new[] { "C#", "VB" }, vm.LanguageNames);
			vm.LanguageIndex = 1;
			vm.DontReferenceStdLib = true;
			vm.UseSdkStyleProjectFormat = true;
			vm.DecompileXaml = true;
			var options = vm.BuildOptions();
			Assert.Equal(ProjectExportLanguage.VisualBasic, options.Language);
			Assert.True(options.DontReferenceStdLib);
			Assert.NotNull(options.BamlDecompiler);
			var bamlResult = options.BamlDecompiler!(assembly, "Test.g.resources", "test.baml", new byte[] { 1, 2 }, CancellationToken.None);
			Assert.NotNull(bamlResult);
			Assert.Equal("<UserControl/>", bamlResult!.Xaml);
			Assert.Equal(new[] { "PresentationCore" }, bamlResult.ReferencedAssemblies);
			Assert.Equal("TestNs.TestControl", bamlResult.TypeName);
			Assert.DoesNotContain("warning-not-a-reference", bamlResult.ReferencedAssemblies ?? Array.Empty<string>());
		}
		finally
		{
			try { if (Directory.Exists(vm.Directory)) Directory.Delete(vm.Directory, true); } catch { }
		}
	}
}
