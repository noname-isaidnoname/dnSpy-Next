using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Resources;
using dnSpy.Contracts.Documents.TreeView.Resources;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacyImageStreamParityTests
{
    private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private const string ImageListStreamerType = "System.Windows.Forms.ImageListStreamer, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string ImageListStreamerAssembly = "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string BitmapType = "System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
    private const string IconType = "System.Drawing.Icon, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
    private const string SerializationFormatType = "dnlib.DotNet.Resources.SerializationFormat";

    private static byte[] MakeBmp32(int width, int height, Func<int, int, (byte B, byte G, byte R, byte A)> pixel)
    {
        int stride = width * 4;
        int size = 54 + stride * height;
        var bmp = new byte[size];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(34), (uint)(stride * height));
        for (int y = 0; y < height; y++) {
            int row = 54 + (height - 1 - y) * stride;
            for (int x = 0; x < width; x++) {
                var p = pixel(x, y);
                int di = row + x * 4;
                bmp[di] = p.B; bmp[di + 1] = p.G; bmp[di + 2] = p.R; bmp[di + 3] = p.A;
            }
        }
        return bmp;
    }

    private static System.Windows.Media.Imaging.BitmapImage MakeImageSource(byte[] imageBytes)
    {
        var bmp = new System.Windows.Media.Imaging.BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = new MemoryStream(imageBytes);
        bmp.EndInit();
        return bmp;
    }

    private static byte[] GetImageBytes(System.Windows.Media.ImageSource source)
    {
        var bmp = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(source);
        var ms = Assert.IsAssignableFrom<MemoryStream>(bmp.StreamSource);
        return ms.ToArray();
    }

    // Independent decoder for the standard BMPs produced by ReadImageData.
    private static (int Width, int Height, byte[] Bgra) DecodeBmp(byte[] data)
    {
        Assert.Equal((byte)'B', data[0]);
        Assert.Equal((byte)'M', data[1]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(18));
        int height = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(22));
        Assert.True(height > 0);
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28));
        Assert.Equal(32, bpp);
        int offBits = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10));
        int stride = width * 4;
        Assert.Equal(offBits + stride * height, data.Length);
        var bgra = new byte[stride * height];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(data, offBits + (height - 1 - y) * stride, bgra, y * stride, stride);
        return (width, height, bgra);
    }

    private static (byte B, byte G, byte R, byte A) PixelAt(byte[] bgra, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);
    }

    private static ImageListOptions CreateOptions(byte[] frame, int size = 16, System.Windows.Forms.ColorDepth depth = System.Windows.Forms.ColorDepth.Depth32Bit,
        System.Drawing.Color? transparent = null, string name = "test")
    {
        var opts = new ImageListOptions {
            Name = name,
            ImageSize = new System.Drawing.Size(size, size),
            ColorDepth = depth,
            TransparentColor = transparent ?? System.Drawing.Color.Transparent,
        };
        opts.ImageSources.Add(MakeImageSource(frame));
        return opts;
    }

    [Fact]
    public void Contract_metadata_and_surface_match_old_definitions()
    {
        var il = typeof(SerializedImageListStreamerUtilities);
        var ser = il.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ImageListOptions) }, null);
        Assert.NotNull(ser);
        Assert.Equal(typeof(ResourceElement), ser!.ReturnType);
        var read = il.GetMethod("ReadImageData", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte[]) }, null);
        Assert.NotNull(read);
        Assert.Equal(typeof(ImageListOptions), read!.ReturnType);
        var get = il.GetMethod("GetImageData", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ModuleDef), typeof(string), typeof(byte[]), typeof(byte[]).MakeByRefType() }, null);
        Assert.NotNull(get);
        Assert.Equal(typeof(bool), get!.ReturnType);
        var check = il.GetMethod("CheckCanUpdateData", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ModuleDef), typeof(ResourceElement) }, null);
        Assert.NotNull(check);
        Assert.Equal(typeof(string), check!.ReturnType);

        var img = typeof(SerializedImageUtilities);
        Assert.NotNull(img.GetMethod("CreateSerializedImage", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null));
        Assert.NotNull(img.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ResourceElement) }, null));
        Assert.NotNull(img.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ResourceElement), typeof(SerializationFormat) }, null));
        Assert.NotNull(img.GetMethod("CheckType", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ModuleDef), typeof(string), typeof(TypeRef) }, null));
        Assert.NotNull(img.GetMethod("GetImageData", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ModuleDef), typeof(string), typeof(byte[]), typeof(byte[]).MakeByRefType() }, null));
        Assert.NotNull(img.GetMethod("GetImageData", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ModuleDef), typeof(string), typeof(byte[]), typeof(SerializationFormat), typeof(byte[]).MakeByRefType() }, null));
        // The old shim placeholder took Int32 instead of SerializationFormat.
        Assert.Null(img.GetMethod("GetImageData", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ModuleDef), typeof(string), typeof(byte[]), typeof(int), typeof(byte[]).MakeByRefType() }, null));

        var su = typeof(SerializationUtilities);
        Assert.NotNull(su.GetMethod("DeserializeToByteArray", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(byte[]), typeof(string), typeof(string), typeof(bool) }, null));
        Assert.NotNull(su.GetMethod("SerializeIcon", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(byte[]), typeof(System.Drawing.Size), typeof(string) }, null));
        Assert.NotNull(su.GetMethod("SerializeBitmap", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(byte[]), typeof(string) }, null));
        Assert.NotNull(su.GetMethod("SerializeImageListStreamer", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(byte[]), typeof(string) }, null));

        var opts = new ImageListOptions();
        Assert.Equal(string.Empty, opts.Name);
        Assert.Equal(System.Windows.Forms.ColorDepth.Depth32Bit, opts.ColorDepth);
        Assert.Equal(new System.Drawing.Size(16, 16), opts.ImageSize);
        Assert.Equal(System.Drawing.Color.Transparent, opts.TransparentColor);
        Assert.Empty(opts.ImageSources);
        var copy = new ImageListOptions(opts) { Name = "copy", ColorDepth = System.Windows.Forms.ColorDepth.Depth24Bit };
        var copy2 = new ImageListOptions(copy);
        Assert.Equal("copy", copy2.Name);
        Assert.Equal(System.Windows.Forms.ColorDepth.Depth24Bit, copy2.ColorDepth);
        Assert.Equal(opts.TransparentColor, copy2.TransparentColor);
    }

    [Fact]
    public void ImageList_roundtrip_preserves_size_depth_transparent_color_and_pixels()
    {
        var frame0 = MakeBmp32(16, 16, (x, y) => x < 8
            ? ((byte)255, (byte)0, (byte)255, (byte)255)
            : ((byte)30, (byte)20, (byte)10, (byte)255));
        var frame1 = MakeBmp32(16, 16, (x, y) => ((byte)7, (byte)8, (byte)9, (byte)255));
        var magenta = System.Drawing.Color.FromArgb(255, 255, 0, 255);
        var opts = CreateOptions(frame0, transparent: magenta, name: "images");
        opts.ImageSources.Add(MakeImageSource(frame1));

        var elem = SerializedImageListStreamerUtilities.Serialize(opts);
        Assert.Equal("images", elem.Name);
        var bin = Assert.IsType<BinaryResourceData>(elem.ResourceData);
        Assert.Equal(SerializationFormat.BinaryFormatter, bin.Format);
        Assert.Equal(ImageListStreamerType, bin.TypeName);

        Assert.True(SerializedImageListStreamerUtilities.GetImageData(null, bin.TypeName, bin.Data, out var imageData));
        Assert.NotNull(imageData);
        var read = SerializedImageListStreamerUtilities.ReadImageData(imageData!);
        Assert.Equal(string.Empty, read.Name);
        Assert.Equal(opts.ImageSize, read.ImageSize);
        Assert.Equal(opts.ColorDepth, read.ColorDepth);
        Assert.Equal(magenta, read.TransparentColor);
        Assert.Equal(2, read.ImageSources.Count);

        var (w0, h0, bgra0) = DecodeBmp(GetImageBytes(read.ImageSources[0]));
        Assert.Equal(16, w0);
        Assert.Equal(16, h0);
        Assert.Equal(((byte)0, (byte)0, (byte)0, (byte)0), PixelAt(bgra0, w0, 0, 0)); // magenta transparent
        Assert.Equal(((byte)30, (byte)20, (byte)10, (byte)255), PixelAt(bgra0, w0, 12, 5));
        var (w1, h1, bgra1) = DecodeBmp(GetImageBytes(read.ImageSources[1]));
        Assert.Equal(16, w1);
        Assert.Equal(16, h1);
        Assert.Equal(((byte)7, (byte)8, (byte)9, (byte)255), PixelAt(bgra1, w1, 3, 4));
    }

    [Fact]
    public void ImageList_all_color_depths_roundtrip_and_old_winforms_fixtures_match()
    {
        // Old Windows Forms contract output (4x4 source with R=x*40, G=y*50, B=100, A=255).
        var oldWinForms = new Dictionary<int, string> {
            [4] = "TVNGdAFJAUwDAQEAAQUBAAEEAQABBAEAAQQBAAT/AQUBAAj/AUIBTQF2BwABdgMAASgDAAEQAwABCAMAAQEBAAEEBQABQBkAAYACAAGAAwACgAEAAYADAAGAAQABgAEAAoACAAPAAQADgAMAAf8CAAH/AwAC/wEAAf8DAAH/AQAB/wEAAv8CAAP/IQABZgGIBgABZgGIBgABRAFVBgABRAFVBgABQgFNAT4HAAE+AwABKAMAARADAAEIAwABAQEAAQEFAAEgFwAD/yEA",
            [16] = "TVNGdAFJAUwDAQEAAQUBAAEEAQABBAEAAQQBAAT/AREBAAj/AUIBTQE2BwABNgMAASgDAAEQAwABCAMAAQEBAAEQBgABAZIAAUwBAgFMARYBTAEqAUwBPhgAAYwBAQGMARUBjAEpAYwBPRgAAcwBAAHMARQBzAEoAcwBPBgAAQwBAAEMARQBDAEoAQwBPBgAAUIBTQE+BwABPgMAASgDAAEQAwABCAMAAQEBAAEBBQABIBcAA/8hAA==",
            [24] = "TVNGdAFJAUwDAQEAAQUBAAEEAQABBAEAAQQBAAT/ARkBAAj/AUIBTQE2BwABNgMAASgDAAEQAwABCAMAAQEBAAEYBQABgAEB0gABZAGWAQABZAGWASgBZAGWAVABZAGWAXgkAAJkAQACZAEoAmQBUAJkAXgkAAFkATIBAAFkATIBKAFkATIBUAFkATIBeCQAAWQCAAFkAQABKAFkAQABUAFkAQABeCQAAUIBTQE+BwABPgMAASgDAAEQAwABCAMAAQEBAAEBBQABIBcAA/8hAA==",
            [32] = "TVNGdAFJAUwDAQEAAQUBAAEEAQABBAEAAQQBAAT/ASEBAAj/AUIBTQE2BwABNgMAASgDAAEQAwABCAMAAQEBAAEgBgABAv8AEwABZAGWAQAB/wFkAZYBKAH/AWQBlgFQAf8BZAGWAXgB/zAAAmQBAAH/AmQBKAH/AmQBUAH/AmQBeAH/MAABZAEyAQAB/wFkATIBKAH/AWQBMgFQAf8BZAEyAXgB/zAAAWQCAAH/AWQBAAEoAf8BZAEAAVAB/wFkAQABeAH/MAABQgFNAT4HAAE+AwABKAMAARADAAEIAwABAQEAAQEFAAEgFwAD/yEA",
        };
        var sourceBmp = MakeBmp32(4, 4, (x, y) => ((byte)100, (byte)(y * 50), (byte)(x * 40), (byte)255));
        foreach (var depth in new[] { 4, 8, 16, 24, 32 }) {
            var opts = CreateOptions(sourceBmp, size: 4, depth: (System.Windows.Forms.ColorDepth)depth);
            var elem = SerializedImageListStreamerUtilities.Serialize(opts);
            var bin = Assert.IsType<BinaryResourceData>(elem.ResourceData);
            Assert.True(SerializedImageListStreamerUtilities.GetImageData(null, bin.TypeName, bin.Data, out var imageData));
            if (oldWinForms.TryGetValue(depth, out var expectedBase64)) {
                Assert.Equal(Convert.FromBase64String(expectedBase64), imageData);
            }
            var read = SerializedImageListStreamerUtilities.ReadImageData(imageData!);
            Assert.Equal((System.Windows.Forms.ColorDepth)depth, read.ColorDepth);
            Assert.Equal(new System.Drawing.Size(4, 4), read.ImageSize);
            Assert.Single(read.ImageSources);
            var (w, h, bgra) = DecodeBmp(GetImageBytes(read.ImageSources[0]));
            Assert.Equal(4, w);
            Assert.Equal(4, h);
            if (depth == 32) {
                Assert.Equal(((byte)100, (byte)0, (byte)0, (byte)255), PixelAt(bgra, 4, 0, 0));
                Assert.Equal(((byte)100, (byte)150, (byte)120, (byte)255), PixelAt(bgra, 4, 3, 3));
            }
            if (depth == 24) {
                Assert.Equal(((byte)100, (byte)0, (byte)0, (byte)255), PixelAt(bgra, 4, 0, 0));
                Assert.Equal(((byte)100, (byte)150, (byte)120, (byte)255), PixelAt(bgra, 4, 3, 3));
            }
        }
    }

    [Fact]
    public void ImageList_check_update_data_error_strings_and_malformed_inputs()
    {
        var frame = MakeBmp32(16, 16, (x, y) => ((byte)1, (byte)2, (byte)3, (byte)255));
        var valid = SerializedImageListStreamerUtilities.Serialize(CreateOptions(frame));
        Assert.Equal(string.Empty, SerializedImageListStreamerUtilities.CheckCanUpdateData(null, valid));

        const string notImageList = "The new data is not an image list.";
        var badNrb = new ResourceElement {
            Name = "bad",
            ResourceData = new BinaryResourceData(new UserResourceType(ImageListStreamerType, ResourceTypeCode.UserTypes),
                new byte[] { 1, 2, 3 }, SerializationFormat.BinaryFormatter),
        };
        Assert.Equal(notImageList, SerializedImageListStreamerUtilities.CheckCanUpdateData(null, badNrb));

        var corruptInner = new ResourceElement {
            Name = "bad",
            ResourceData = new BinaryResourceData(new UserResourceType(ImageListStreamerType, ResourceTypeCode.UserTypes),
                SerializationUtilities.SerializeImageListStreamer(new byte[] { 1, 2, 3, 4, 5 }, ImageListStreamerAssembly),
                SerializationFormat.BinaryFormatter),
        };
        Assert.Equal(notImageList, SerializedImageListStreamerUtilities.CheckCanUpdateData(null, corruptInner));

        var bitmap = SerializedImageUtilities.Serialize(new ResourceElement {
            Name = "bmp",
            ResourceData = new BuiltInResourceData(ResourceTypeCode.ByteArray, TinyPng),
        });
        Assert.Equal(notImageList, SerializedImageListStreamerUtilities.CheckCanUpdateData(null, bitmap));

        foreach (var malformed in new[] { Array.Empty<byte>(), new byte[] { 1, 2, 3 }, new byte[100], new byte[] { 77, 83, 70, 116, 1, 2, 3 } }) {
            var ex = Assert.Throws<InvalidOperationException>(() => SerializedImageListStreamerUtilities.ReadImageData(malformed));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }
        Assert.False(SerializedImageListStreamerUtilities.GetImageData(null, BitmapType, valid.ResourceData is BinaryResourceData b ? b.Data : Array.Empty<byte>(), out _));
    }

    [Fact]
    public void NRBF_outer_layout_is_exact_old_serializer_format()
    {
        var frame = MakeBmp32(4, 4, (x, y) => ((byte)100, (byte)(y * 50), (byte)(x * 40), (byte)255));
        var elem = SerializedImageListStreamerUtilities.Serialize(CreateOptions(frame, size: 4));
        var bin = Assert.IsType<BinaryResourceData>(elem.ResourceData);
        var data = bin.Data;
        Assert.True(data.Length > 60);
        Assert.Equal((byte)0, data[0]);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1)));
        Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(5)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(9)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(13)));
        int pos = 17;
        Assert.Equal((byte)0x0C, data[pos++]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4;
        int libLen = data[pos++];
        Assert.Equal(ImageListStreamerAssembly, Encoding.UTF8.GetString(data, pos, libLen)); pos += libLen;
        Assert.Equal((byte)0x05, data[pos++]); // ClassWithMembersAndTypes
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4;
        int typeLen = data[pos++];
        Assert.Equal("System.Windows.Forms.ImageListStreamer", Encoding.UTF8.GetString(data, pos, typeLen)); pos += typeLen;
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4;
        int memberLen = data[pos++];
        Assert.Equal("Data", Encoding.UTF8.GetString(data, pos, memberLen)); pos += memberLen;
        Assert.Equal((byte)7, data[pos++]); // BinaryType.PrimitiveArray
        Assert.Equal((byte)2, data[pos++]); // PrimitiveType.Byte
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4; // library id
        Assert.Equal((byte)0x09, data[pos++]); // MemberReference
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4;
        Assert.Equal((byte)0x0F, data[pos++]); // ArraySinglePrimitive
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))); pos += 4;
        int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos)); pos += 4;
        Assert.Equal((byte)2, data[pos++]);
        Assert.Equal(data.Length - pos - 1, payloadLen);
        Assert.Equal((byte)0x0B, data[data.Length - 1]);
        Assert.Equal((byte)'M', data[pos]); // MSFt compressed image list payload
        Assert.Equal((byte)'S', data[pos + 1]);
        Assert.Equal((byte)'F', data[pos + 2]);
        Assert.Equal((byte)'t', data[pos + 3]);

        byte[] payload = data.AsSpan(pos, payloadLen).ToArray();
        Assert.Equal(payload, SerializationUtilities.DeserializeToByteArray(data, "System.Windows.Forms.ImageListStreamer", "Data"));
        Assert.Equal(payload, SerializationUtilities.DeserializeToByteArray(data, "System.Windows.Forms.ImageListStreamer", "data", ignoreCase: true));
        Assert.Null(SerializationUtilities.DeserializeToByteArray(data, "System.Windows.Forms.ImageListStreamer", "data", ignoreCase: false));
        Assert.Null(SerializationUtilities.DeserializeToByteArray(data, "System.Drawing.Bitmap", "Data"));
        Assert.Null(SerializationUtilities.DeserializeToByteArray(new byte[] { 1, 2, 3 }, "System.Windows.Forms.ImageListStreamer", "Data"));
        Assert.Null(SerializationUtilities.DeserializeToByteArray(data, "System.Windows.Forms.ImageListStreamer", "Missing"));

        // SerializationUtilities writer matches old layout for bitmap and icon wrappers too.
        var bmp = SerializationUtilities.SerializeBitmap(TinyPng, "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
        Assert.Equal(TinyPng, SerializationUtilities.DeserializeToByteArray(bmp, "System.Drawing.Bitmap", "data", ignoreCase: true));
        var ico = new byte[] { 0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 22, 0, 0, 0, 1, 2, 3, 4 };
        var icon = SerializationUtilities.SerializeIcon(ico, new System.Drawing.Size(16, 16), "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
        Assert.Equal(ico, SerializationUtilities.DeserializeToByteArray(icon, "System.Drawing.Icon", "IconData"));
        Assert.Null(SerializationUtilities.DeserializeToByteArray(icon, "System.Drawing.Icon", "IconSize"));
        Assert.Equal(ico, SerializationUtilities.DeserializeToByteArray(icon, "System.Drawing.Icon", "IconData", ignoreCase: false));
    }

    [Fact]
    public void SerializedImageUtilities_roundtrip_and_type_checks()
    {
        var drawingAsm = new AssemblyRefUser(new AssemblyNameInfo("System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"));
        var bitmapRef = new TypeRefUser(null, "System.Drawing", "Bitmap", drawingAsm);
        var iconRef = new TypeRefUser(null, "System.Drawing", "Icon", drawingAsm);
        Assert.True(SerializedImageUtilities.CheckType(null, BitmapType, bitmapRef));
        Assert.True(SerializedImageUtilities.CheckType(null, IconType, iconRef));
        Assert.True(SerializedImageUtilities.CheckType(null, "System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a", bitmapRef));
        Assert.False(SerializedImageUtilities.CheckType(null, ImageListStreamerType, bitmapRef));

        var bmpBytes = MakeBmp32(2, 2, (x, y) => ((byte)(10 + x), (byte)(20 + y), (byte)30, (byte)255));
        var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-legacy-image-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try {
            var pngPath = Path.Combine(tempDir, "logo.png");
            File.WriteAllBytes(pngPath, TinyPng);
            var pngElem = SerializedImageUtilities.CreateSerializedImage(pngPath);
            Assert.Equal("logo.png", pngElem.Name);
            var pngBin = Assert.IsType<BinaryResourceData>(pngElem.ResourceData);
            Assert.Equal(BitmapType, pngBin.TypeName);
            Assert.Equal(SerializationFormat.BinaryFormatter, pngBin.Format);
            Assert.True(SerializedImageUtilities.GetImageData(null, pngBin.TypeName, pngBin.Data, out var pngExtracted));
            Assert.Equal(TinyPng, pngExtracted);

            var icoPath = Path.Combine(tempDir, "app.ico");
            var icoBytes = new byte[] { 0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 22, 0, 0, 0, 1, 2, 3, 4 };
            File.WriteAllBytes(icoPath, icoBytes);
            var icoElem = SerializedImageUtilities.CreateSerializedImage(icoPath);
            Assert.Equal("app.ico", icoElem.Name);
            var icoBin = Assert.IsType<BinaryResourceData>(icoElem.ResourceData);
            Assert.Equal(IconType, icoBin.TypeName);
            Assert.True(SerializedImageUtilities.GetImageData(null, icoBin.TypeName, icoBin.Data, out var icoExtracted));
            Assert.Equal(icoBytes, icoExtracted);

            var builtIn = new ResourceElement { Name = "bmp", ResourceData = new BuiltInResourceData(ResourceTypeCode.ByteArray, bmpBytes) };
            var serialized = SerializedImageUtilities.Serialize(builtIn);
            var serBin = Assert.IsType<BinaryResourceData>(serialized.ResourceData);
            Assert.Equal(BitmapType, serBin.TypeName);
            Assert.True(SerializedImageUtilities.GetImageData(null, serBin.TypeName, serBin.Data, out var extractedBmp));
            Assert.Equal(bmpBytes, extractedBmp);

            foreach (var format in new[] { SerializationFormat.ActivatorStream, SerializationFormat.TypeConverterByteArray }) {
                var converted = SerializedImageUtilities.Serialize(builtIn, format);
                var cbin = Assert.IsType<BinaryResourceData>(converted.ResourceData);
                Assert.Equal(format, cbin.Format);
                Assert.True(SerializedImageUtilities.GetImageData(null, cbin.TypeName, cbin.Data, format, out var cdata));
                Assert.Equal(bmpBytes, cdata);
            }

            var iconBuiltIn = new ResourceElement { Name = "ico", ResourceData = new BuiltInResourceData(ResourceTypeCode.ByteArray, icoBytes) };
            var iconSerialized = SerializedImageUtilities.Serialize(iconBuiltIn);
            var iconBin = Assert.IsType<BinaryResourceData>(iconSerialized.ResourceData);
            Assert.Equal(IconType, iconBin.TypeName);
            Assert.True(SerializedImageUtilities.GetImageData(null, iconBin.TypeName, iconBin.Data, out var iconExtracted));
            Assert.Equal(icoBytes, iconExtracted);

            // Legacy ImageConverter PBrush wrapper is stripped by GetBitmapData on read.
            var wrapped = new byte[78 + bmpBytes.Length];
            wrapped[0] = 0x15; wrapped[1] = 0x1C; wrapped[2] = 2; wrapped[3] = 0;
            Encoding.ASCII.GetBytes("PBrush").CopyTo(wrapped, 14);
            Buffer.BlockCopy(bmpBytes, 0, wrapped, 78, bmpBytes.Length);
            Assert.True(SerializedImageUtilities.GetImageData(null, BitmapType, wrapped, SerializationFormat.TypeConverterByteArray, out var unwrapped));
            Assert.Equal(bmpBytes, unwrapped);
        }
        finally {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
