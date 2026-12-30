using System.Buffers.Binary;
using System.Text;
using dnlib.DotNet;
using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class SaveResourcesParityTests
{
	private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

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

	private static byte[] SolidFrame(int w, int h, byte b, byte g, byte r, byte a)
	{
		var data = new byte[w * h * 4];
		for (int i = 0; i < data.Length; i += 4)
		{
			data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = a;
		}
		return data;
	}

	private static byte[] BamlBytes()
	{
		var sig = Encoding.Unicode.GetBytes("MSBAML");
		var data = new byte[4 + sig.Length + 16];
		BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)sig.Length);
		Buffer.BlockCopy(sig, 0, data, 4, sig.Length);
		data[^1] = 0x42;
		return data;
	}

	[Fact]
	public void SerializedImageCreation_BitmapAndIcon_RoundTripsExtractedBytes()
	{
		var bitmap = SerializedImageUtilities.CreateSerializedImage(TinyPng, "logo.png");
		Assert.Equal(ResourceElementType.SerializedType, bitmap.Type);
		Assert.Contains("System.Drawing.Bitmap", bitmap.TypeName);
		Assert.Equal("logo.png", bitmap.Name);
		Assert.True(SerializedImageUtilities.TryGetImageData(bitmap.TypeName, bitmap.Data!, bitmap.Format, out var extracted, out var error), error);
		Assert.Equal(TinyPng, extracted);

		var icoBytes = new byte[] { 0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 22, 0, 0, 0, 1, 2, 3, 4 };
		var icon = SerializedImageUtilities.CreateSerializedImage(icoBytes, "app.ico");
		Assert.Contains("System.Drawing.Icon", icon.TypeName);
		Assert.True(SerializedImageUtilities.TryGetImageData(icon.TypeName, icon.Data!, icon.Format, out var extractedIcon, out error), error);
		Assert.Equal(icoBytes, extractedIcon);

		var bmp = TinyBmp(2, 2, 1, 2, 3);
		Assert.True(SerializedImageUtilities.TryReplaceImage(bitmap.Data!, bitmap.TypeName, bmp, out var replaced, out error), error);
		Assert.True(SerializedImageUtilities.TryGetImageData(bitmap.TypeName, replaced!, bitmap.Format, out var replacedData, out error), error);
		Assert.Equal(bmp, replacedData);
		Assert.Equal(bitmap.Data!.AsSpan(0, 30).ToArray(), replaced!.AsSpan(0, 30).ToArray());
	}

	[Fact]
	public void ImageListStreamerCreation_AllColorDepths_RoundTripsAndValidates()
	{
		var frame = SolidFrame(16, 16, 30, 60, 90, 255);
		foreach (var depth in new[] { 4, 8, 16, 24, 32 })
		{
			var options = ImageListStreamerCodec.CreateResourceElementOptions("my.ImageStream", 16, 16, depth, 0x00112233, new[] { frame }, compressed: false);
			Assert.Equal(ResourceElementType.SerializedType, options.Type);
			Assert.Contains("System.Windows.Forms.ImageListStreamer", options.TypeName);
			Assert.True(ImageListStreamerCodec.TryParse(options.Data!, out var doc, out var error), error);
			Assert.NotNull(doc);
			Assert.Equal(16, doc!.ImageWidth);
			Assert.Equal(16, doc.ImageHeight);
			Assert.Equal(depth, doc.ColorDepth);
			Assert.Equal(1, doc.FrameCount);
			Assert.Equal(0x00112233u, doc.BackgroundColor);
			var pixel = doc.Frames[0].Bgra;
			Assert.Equal(255, pixel[3]);
			if (depth >= 24)
			{
				Assert.Equal(30, pixel[0]);
				Assert.Equal(60, pixel[1]);
				Assert.Equal(90, pixel[2]);
			}
			Assert.True(ImageListStreamerCodec.TryReadOptions(options.Data!, out var w, out var h, out var readDepth, out var bg, out var frames, out error), error);
			Assert.Equal(16, w);
			Assert.Equal(depth, readDepth);
			Assert.Single(frames);
		}

		Assert.Throws<InvalidOperationException>(() =>
			ImageListStreamerCodec.CreateResourceElementOptions("empty", 16, 16, 32, 0, Array.Empty<byte[]>()));
		var valid = ImageListStreamerCodec.CreateResourceElementOptions("valid", 16, 16, 32, 0, new[] { frame });
		var invalid = valid.Clone();
		invalid.Data = new byte[] { 1, 2, 3, 4 };
		Assert.Equal("The new data is not an image list.", ResourceOperations.ValidateElementUpdate(valid, invalid));
		Assert.Equal(string.Empty, ResourceOperations.ValidateElementUpdate(valid, valid.Clone()));
	}

	[Fact]
	public void ResourceSaveScope_Element_Container_Deserialized_And_Raw()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location);
		var bmp = TinyBmp(12, 12, 7, 8, 9);
		var serializedImage = SerializedImageUtilities.CreateSerializedImage(TinyPng, "logo.png");
		var imageListFrame = SolidFrame(16, 16, 200, 100, 50, 255);
		var imageList = ImageListStreamerCodec.CreateResourceElementOptions("my.ImageStream", 16, 16, 32, 0x00FFFFFF, new[] { imageListFrame }, false);
		Assert.True(ImageListStreamerCodec.TryGetSerializedData(imageList.Data!, imageList.TypeName, out var imageListInner, out var err), err);
		var baml = new ResourceElementOptions { Name = "views/test.baml", Type = ResourceElementType.ByteArray, Data = BamlBytes() };
		var elements = new List<ResourceElementOptions>
		{
			new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "hello" },
			new() { Name = "data.json", Type = ResourceElementType.ByteArray, Data = Encoding.UTF8.GetBytes("{\"a\":1}") },
			serializedImage,
			imageList,
			baml,
		};
		var create = new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "scope.resources",
			Elements = elements,
		});
		Assert.True(create.Success, create.Error);
		var containerBytes = ((EmbeddedResource)assembly.Module.Resources.First(r => r.Name == "scope.resources")).CreateReader().ToArray();

		var deserialized = ResourceOperations.GetResourceSaveData(assembly, "scope.resources", raw: false,
			(LoadedAssembly asm, string resName, string elemName, byte[] bamlBytes, out string? xaml, out string? outputName) =>
			{
				xaml = "<UserControl/>";
				outputName = elemName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase) ? elemName[..^5] + ".xaml" : elemName;
				return true;
			});
		Assert.Equal(5, deserialized.Count);
		Assert.Equal("Greeting", deserialized[0].Name);
		Assert.Equal(ResourceOperations.StringToStreamBytes("hello"), deserialized[0].Data);
		Assert.Equal(Encoding.UTF8.GetBytes("{\"a\":1}"), deserialized[1].Data);
		Assert.Equal("logo.png", deserialized[2].Name);
		Assert.Equal(TinyPng, deserialized[2].Data);
		Assert.Equal("my.ImageStream", deserialized[3].Name);
		Assert.Equal(imageListInner, deserialized[3].Data);
		Assert.Equal("views/test.xaml", deserialized[4].Name);
		Assert.Equal(ResourceOperations.StringToStreamBytes("<UserControl/>"), deserialized[4].Data);

		var raw = ResourceOperations.GetResourceSaveData(assembly, "scope.resources", raw: true);
		Assert.Single(raw);
		Assert.Equal("scope.resources", raw[0].Name);
		Assert.Equal(containerBytes, raw[0].Data);

		// Selected element scope: only the element, never the whole container.
		var elementDeser = ResourceOperations.GetElementSaveData(assembly, "scope.resources", serializedImage, raw: false);
		Assert.Equal("logo.png", elementDeser.OutputName);
		Assert.Equal(TinyPng, elementDeser.Data);
		var elementRaw = ResourceOperations.GetElementSaveData(assembly, "scope.resources", serializedImage, raw: true);
		Assert.Equal("logo.png", elementRaw.OutputName);
		Assert.Equal(serializedImage.Data, elementRaw.Data);

		var imageListDeser = ResourceOperations.GetElementSaveData(assembly, "scope.resources", imageList, raw: false);
		Assert.Equal(imageListInner, imageListDeser.Data);
		var imageListRaw = ResourceOperations.GetElementSaveData(assembly, "scope.resources", imageList, raw: true);
		Assert.Equal(imageList.Data, imageListRaw.Data);

		var stringRaw = ResourceOperations.GetElementSaveData(assembly, "scope.resources", elements[0], raw: true);
		Assert.Equal(5, stringRaw.Data[0]);
		Assert.Equal("hello", Encoding.UTF8.GetString(stringRaw.Data, 1, 5));

		var bamlRaw = ResourceOperations.GetElementSaveData(assembly, "scope.resources", baml, raw: true);
		Assert.Equal("views/test.baml", bamlRaw.OutputName);
		Assert.Equal(baml.Data, bamlRaw.Data);

		// Validation semantics ported from CheckCanUpdateData.
		var changedType = elements[0].Clone();
		changedType.Type = ResourceElementType.Int32;
		changedType.Value = 5;
		Assert.Equal("Resource type can't be changed", ResourceOperations.ValidateElementUpdate(elements[0], changedType));
		var rawImage = new ResourceElementOptions { Name = "pic.png", Type = ResourceElementType.ByteArray, Data = bmp };
		var badRawImage = rawImage.Clone();
		badRawImage.Data = new byte[] { 1, 2, 3 };
		Assert.Equal("The new data is not an image.", ResourceOperations.ValidateElementUpdate(rawImage, badRawImage));
		var badSerializedImage = serializedImage.Clone();
		badSerializedImage.Data = new byte[] { 1, 2, 3 };
		Assert.Equal("The new data is not an image.", ResourceOperations.ValidateElementUpdate(serializedImage, badSerializedImage));
	}

	[Fact]
	public void CreateImageResource_UsesSerializedBitmapElement()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location);
		var result = ResourceOperations.CreateImageResource(assembly, "images.resources", "logo.png", TinyPng);
		Assert.True(result.Success, result.Error);
		var read = MetadataEditor.ReadResourceElements(assembly, "images.resources");
		Assert.True(read.Success, read.Error);
		var element = Assert.Single(read.Elements);
		Assert.Equal(ResourceElementType.SerializedType, element.Type);
		Assert.Contains("System.Drawing.Bitmap", element.TypeName);
		var saved = ResourceOperations.GetElementFileBytes(element);
		Assert.Equal(TinyPng, saved);
	}
}
