// GPLv3-compatible classic dnSpy contract shims adapted from dnSpy
// (Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Resources;

namespace dnSpy.Contracts.Documents.TreeView.Resources
{
    /// <summary>Serialized image list streamer utilities.</summary>
    public static class SerializedImageListStreamerUtilities
    {
        /// <summary>Gets the image data.</summary>
        public static bool GetImageData(ModuleDef? module, string typeName, byte[] serializedData, [NotNullWhen(true)] out byte[]? imageData)
        {
            imageData = null;
            if (typeName is null || serializedData is null)
                return false;
            if (!SerializedImageUtilities.CheckType(module, typeName, SystemWindowsFormsImageListStreamer))
                return false;

            imageData = SerializationUtilities.DeserializeToByteArray(serializedData, "System.Windows.Forms.ImageListStreamer", "Data");
            return imageData is not null;
        }

        static readonly AssemblyRef SystemWindowsForms = new AssemblyRefUser(new AssemblyNameInfo("System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
        static readonly TypeRef SystemWindowsFormsImageListStreamer = new TypeRefUser(null, "System.Windows.Forms", "ImageListStreamer", SystemWindowsForms);

        const string NewDataNotImageList = "The new data is not an image list.";

        /// <summary>Serialize an image list.</summary>
        public static ResourceElement Serialize(ImageListOptions opts)
        {
            ArgumentNullException.ThrowIfNull(opts);
            byte[] data = ImageListStreamerDataCodec.Encode(opts);
            byte[] blob = SerializationUtilities.SerializeImageListStreamer(data, SystemWindowsForms.FullName);
            var typeName = SystemWindowsFormsImageListStreamer.AssemblyQualifiedName;
            return new ResourceElement {
                Name = opts.Name,
                ResourceData = new BinaryResourceData(new UserResourceType(typeName, ResourceTypeCode.UserTypes),
                    blob, SerializationFormat.BinaryFormatter),
            };
        }

        /// <summary>Checks whether the data can be updated.</summary>
        public static string CheckCanUpdateData(ModuleDef? module, ResourceElement newResElem)
        {
            if (newResElem?.ResourceData is not BinaryResourceData binData)
                return NewDataNotImageList;
            if (!GetImageData(module, binData.TypeName, binData.Data, out var imageData))
                return NewDataNotImageList;

            try {
                ReadImageData(imageData);
            }
            catch {
                return NewDataNotImageList;
            }

            return string.Empty;
        }

        /// <summary>Reads an image list.</summary>
        public static ImageListOptions ReadImageData(byte[] imageData)
        {
            if (imageData is null)
                throw new InvalidOperationException("ImageListStreamer data is null.");
            var parsed = ImageListStreamerDataCodec.Decode(imageData);
            var opts = new ImageListOptions();
            opts.ColorDepth = parsed.ColorDepth;
            opts.ImageSize = new System.Drawing.Size(parsed.ImageWidth, parsed.ImageHeight);
            opts.TransparentColor = parsed.TransparentColor;
            for (int i = 0; i < parsed.Frames.Count; i++) {
                var frame = parsed.Frames[i];
                var bmp = PortableImageCodec.EncodeBmp32(frame, parsed.ImageWidth, parsed.ImageHeight);
                opts.ImageSources.Add(ImageResourceUtilities.CreateImageSource(bmp));
            }
            return opts;
        }
    }

    internal sealed class DecodedImageList
    {
        public int ImageWidth;
        public int ImageHeight;
        public System.Windows.Forms.ColorDepth ColorDepth;
        public System.Drawing.Color TransparentColor;
        public List<byte[]> Frames = new();
    }

    internal static class ImageListStreamerDataCodec
    {
        static readonly byte[] CustomTransparentColorMagic = { (byte)'d', (byte)'S', (byte)'I', (byte)'C' };

        public static byte[] Encode(ImageListOptions opts)
        {
            if (opts.ImageSources.Count == 0)
                throw new InvalidOperationException("It's not possible to create an empty image list.");
            if (opts.ImageSize.IsEmpty)
                throw new ArgumentException("ImageSize cannot be empty.", nameof(opts));
            if (opts.ImageSize.Width < 1 || opts.ImageSize.Width > 256 || opts.ImageSize.Height < 1 || opts.ImageSize.Height > 256)
                throw new ArgumentOutOfRangeException(nameof(opts), "ImageList dimensions must be between 1 and 256 pixels.");
            int bitDepth = opts.ColorDepth switch {
                System.Windows.Forms.ColorDepth.Depth4Bit => 4,
                System.Windows.Forms.ColorDepth.Depth8Bit => 8,
                System.Windows.Forms.ColorDepth.Depth16Bit => 16,
                System.Windows.Forms.ColorDepth.Depth24Bit => 24,
                System.Windows.Forms.ColorDepth.Depth32Bit => 32,
                _ => throw new ArgumentException("Invalid ColorDepth value.", nameof(opts)),
            };

            int cx = opts.ImageSize.Width;
            int cy = opts.ImageSize.Height;
            var frames = new List<byte[]>(opts.ImageSources.Count);
            int transparentArgb = opts.TransparentColor.ToArgb();
            bool useTransparentColor = opts.TransparentColor.A > 0;
            int transparentRgb = transparentArgb & 0x00FFFFFF;
            foreach (var imageSource in opts.ImageSources) {
                if (imageSource is not System.Windows.Media.Imaging.BitmapSource bitmapSource)
                    throw new InvalidOperationException("Only BitmapSources can be used");
                byte[] imageBytes = GetBitmapSourceBytes(bitmapSource);
                byte[] bgra = PortableImageCodec.Decode(imageBytes, out int w, out int h);
                bgra = PortableImageCodec.ScaleTo(bgra, w, h, cx, cy);
                var frame = new byte[cx * cy * 4];
                for (int i = 0; i < frame.Length; i += 4) {
                    byte b = bgra[i];
                    byte g = bgra[i + 1];
                    byte r = bgra[i + 2];
                    byte a = bgra[i + 3];
                    if (useTransparentColor && (((r << 16) | (g << 8) | b) == transparentRgb)) {
                        frame[i] = 0; frame[i + 1] = 0; frame[i + 2] = 0; frame[i + 3] = 0;
                    }
                    else {
                        frame[i] = b; frame[i + 1] = g; frame[i + 2] = r; frame[i + 3] = a;
                    }
                }
                frames.Add(frame);
            }

            int count = frames.Count;
            if (count > ushort.MaxValue / 5)
                throw new InvalidOperationException("Too many images for an image list.");
            int cMax = 5 * (count / 5 + 1);
            const int tileColumns = 4;
            int rows = (cMax + tileColumns - 1) / tileColumns;
            int atlasWidth = cx * tileColumns;
            int atlasHeight = cy * rows;

            var atlas = new byte[atlasWidth * atlasHeight * 4];
            for (int i = 0; i < count; i++) {
                int tileX = (i % tileColumns) * cx;
                int tileY = (i / tileColumns) * cy;
                var frame = frames[i];
                for (int y = 0; y < cy; y++)
                    Buffer.BlockCopy(frame, y * cx * 4, atlas, ((tileY + y) * atlasWidth + tileX) * 4, cx * 4);
            }

            var palette = bitDepth == 4 ? PortableImageCodec.Palette4Bgrx : bitDepth == 8 ? PortableImageCodec.Palette8Bgrx : null;
            byte[] colorDib = BuildColorDib(atlas, atlasWidth, atlasHeight, bitDepth, palette);
            byte[] maskDib = BuildMaskDib(atlas, atlasWidth, atlasHeight, cx, cy, count);

            using var inner = new MemoryStream();
            var header = new byte[28];
            header[0] = (byte)'I';
            header[1] = (byte)'L';
            header[2] = 1;
            header[3] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)count);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)cMax);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)cx);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)cy);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), 0xFFFFFFFFu);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), (ushort)(bitDepth | 1));
            for (int i = 20; i < 28; i++)
                header[i] = 0xFF;
            inner.Write(header);
            inner.Write(colorDib);
            inner.Write(maskDib);
            if (transparentArgb != System.Drawing.Color.Transparent.ToArgb()) {
                inner.Write(CustomTransparentColorMagic);
                Span<byte> argb = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(argb, transparentArgb);
                inner.Write(argb);
            }
            return Compress(inner.ToArray());
        }

        static byte[] GetBitmapSourceBytes(System.Windows.Media.Imaging.BitmapSource source)
        {
            if (source is System.Windows.Media.Imaging.BitmapImage bitmapImage) {
                if (bitmapImage.StreamSource is Stream stream) {
                    if (stream.CanSeek) {
                        long oldPos = stream.Position;
                        try {
                            stream.Position = 0;
                            using var copy = new MemoryStream();
                            stream.CopyTo(copy);
                            return copy.ToArray();
                        }
                        finally {
                            stream.Position = oldPos;
                        }
                    }
                    else {
                        using var copy = new MemoryStream();
                        stream.CopyTo(copy);
                        return copy.ToArray();
                    }
                }
                if (bitmapImage.UriSource is Uri uri) {
                    string? path = uri.IsFile ? uri.LocalPath : uri.OriginalString;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        return File.ReadAllBytes(path);
                    throw new InvalidOperationException("Could not load BitmapSource URI: " + uri);
                }
            }
            throw new InvalidOperationException("Only BitmapSources with image stream data can be used");
        }

        static byte[] BuildColorDib(byte[] atlas, int width, int height, int bpp, byte[]? paletteBgrx)
        {
            int stride = ((width * bpp + 31) / 32) * 4;
            int paletteBytes = paletteBgrx?.Length ?? 0;
            int offBits = 54 + paletteBytes;
            int bitsSize = stride * height;
            var dib = new byte[offBits + bitsSize];
            WriteDibFileAndInfoHeader(dib, width, height, bpp, offBits, offBits, bitsSize);
            if (paletteBgrx is not null)
                Buffer.BlockCopy(paletteBgrx, 0, dib, 54, paletteBgrx.Length);
            int bits = offBits;
            for (int y = 0; y < height; y++) {
                int dibRow = height - 1 - y;
                int rowStart = bits + dibRow * stride;
                for (int x = 0; x < width; x++) {
                    int si = (y * width + x) * 4;
                    byte b = atlas[si], g = atlas[si + 1], r = atlas[si + 2], a = atlas[si + 3];
                    bool transparent = a == 0;
                    switch (bpp) {
                        case 32: {
                            int di = rowStart + x * 4;
                            if (transparent) { dib[di] = 0; dib[di + 1] = 0; dib[di + 2] = 0; dib[di + 3] = 0; }
                            else { dib[di] = b; dib[di + 1] = g; dib[di + 2] = r; dib[di + 3] = a; }
                            break;
                        }
                        case 24: {
                            int di = rowStart + x * 3;
                            if (!transparent) { dib[di] = b; dib[di + 1] = g; dib[di + 2] = r; }
                            break;
                        }
                        case 16: {
                            ushort v = transparent ? (ushort)0 : (ushort)(((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3));
                            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(rowStart + x * 2), v);
                            break;
                        }
                        case 8: {
                            int idx = transparent ? 0 : PortableImageCodec.FindNearestPaletteIndex(paletteBgrx!, b, g, r);
                            dib[rowStart + x] = (byte)Math.Clamp(idx, 0, 255);
                            break;
                        }
                        case 4: {
                            int idx = transparent ? 0 : PortableImageCodec.FindNearestPaletteIndex(paletteBgrx!, b, g, r);
                            idx = Math.Clamp(idx, 0, 15);
                            int bi = rowStart + x / 2;
                            if ((x & 1) == 0)
                                dib[bi] = (byte)((dib[bi] & 0x0F) | (idx << 4));
                            else
                                dib[bi] = (byte)((dib[bi] & 0xF0) | idx);
                            break;
                        }
                        default:
                            throw new InvalidOperationException("Unsupported image list color depth.");
                    }
                }
            }
            return dib;
        }

        static byte[] BuildMaskDib(byte[] atlas, int width, int height, int imageWidth, int imageHeight, int imageCount)
        {
            int stride = ((width + 31) / 32) * 4;
            int offBits = 62;
            int bitsSize = stride * height;
            var dib = new byte[offBits + bitsSize];
            WriteDibFileAndInfoHeader(dib, width, height, 1, offBits, offBits, bitsSize);
            dib[54] = 0; dib[55] = 0; dib[56] = 0; dib[57] = 0;
            dib[58] = 0xFF; dib[59] = 0xFF; dib[60] = 0xFF; dib[61] = 0;
            int tileColumns = width / imageWidth;
            for (int y = 0; y < height; y++) {
                int dibRow = height - 1 - y;
                int rowStart = offBits + dibRow * stride;
                int tileRow = y / imageHeight;
                for (int x = 0; x < width; x++) {
                    int tileIndex = tileRow * tileColumns + x / imageWidth;
                    if (tileIndex >= imageCount)
                        continue;
                    byte a = atlas[(y * width + x) * 4 + 3];
                    if (a == 0) {
                        int bi = rowStart + x / 8;
                        dib[bi] |= (byte)(0x80 >> (x % 8));
                    }
                }
            }
            return dib;
        }

        static void WriteDibFileAndInfoHeader(byte[] dib, int width, int height, int bpp, int offBits, int fileSizeField, int sizeImage)
        {
            dib[0] = (byte)'B';
            dib[1] = (byte)'M';
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(2), (uint)fileSizeField);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(10), (uint)offBits);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(14), 40);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(18), width);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(22), height);
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(26), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(28), (ushort)bpp);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(30), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(34), (uint)sizeImage);
        }

        static byte[] Compress(byte[] inner)
        {
            var output = new List<byte>(inner.Length + 4) { (byte)'M', (byte)'S', (byte)'F', (byte)'t' };
            int i = 0;
            while (i < inner.Length) {
                byte value = inner[i];
                int run = 1;
                while (i + run < inner.Length && inner[i + run] == value && run < 255)
                    run++;
                output.Add((byte)run);
                output.Add(value);
                i += run;
            }
            return output.ToArray();
        }

        static byte[] Decompress(byte[] input)
        {
            if (input.Length >= 4 && input[0] == (byte)'M' && input[1] == (byte)'S' && input[2] == (byte)'F' && input[3] == (byte)'t') {
                var encoded = input.AsSpan(4);
                if ((encoded.Length & 1) != 0)
                    throw new InvalidOperationException("Invalid ImageListStreamer data: truncated RLE stream.");
                var output = new List<byte>();
                for (int i = 0; i < encoded.Length; i += 2) {
                    int count = encoded[i];
                    byte value = encoded[i + 1];
                    if (output.Count + count > 64 * 1024 * 1024)
                        throw new InvalidOperationException("Invalid ImageListStreamer data: decompressed stream is too large.");
                    for (int j = 0; j < count; j++)
                        output.Add(value);
                }
                return output.ToArray();
            }
            return input;
        }

        sealed class ParsedDib
        {
            public int Width;
            public int Height;
            public int BitCount;
            public bool TopDown;
            public int Stride;
            public int BitsOffset;
            public byte[] Bits = Array.Empty<byte>();
            public (byte B, byte G, byte R)[] Palette = Array.Empty<(byte, byte, byte)>();
        }

        public static DecodedImageList Decode(byte[] imageData)
        {
            byte[] raw = Decompress(imageData);
            if (raw.Length < 28)
                throw new InvalidOperationException("Invalid ImageListStreamer data: header is truncated.");
            ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2));
            if (magic != 0x4C49 || version != 0x0101)
                throw new InvalidOperationException("Invalid ImageListStreamer data: missing IL 1.1 header.");
            int count = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(4));
            int cx = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(10));
            int cy = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(12));
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(18));
            if (count <= 0)
                throw new InvalidOperationException("Invalid ImageListStreamer data: image list is empty.");
            if (cx < 1 || cx > 256 || cy < 1 || cy > 256)
                throw new InvalidOperationException("Invalid ImageListStreamer data: image dimensions are invalid.");

            int pos = 28;
            var color = ParseDib(raw, ref pos, "color bitmap");
            ParsedDib? mask = null;
            if ((flags & 1) != 0)
                mask = ParseDib(raw, ref pos, "mask bitmap");
            if (mask is not null && mask.BitCount != 1)
                throw new InvalidOperationException("Invalid ImageListStreamer data: mask bitmap is not 1bpp.");
            if (mask is not null && (mask.Width != color.Width || mask.Height != color.Height))
                throw new InvalidOperationException("Invalid ImageListStreamer data: mask bitmap dimensions differ from the color bitmap.");

            int tileColumns = color.Width >= cx && color.Width % cx == 0 ? color.Width / cx : 0;
            if (tileColumns <= 0)
                throw new InvalidOperationException("Invalid ImageListStreamer data: atlas width is not a multiple of the image width.");
            int requiredRows = (count + tileColumns - 1) / tileColumns;
            if (color.Height < requiredRows * cy)
                throw new InvalidOperationException("Invalid ImageListStreamer data: atlas is too small for the image count.");

            System.Drawing.Color transparentColor = System.Drawing.Color.Transparent;
            if (raw.Length - pos >= CustomTransparentColorMagic.Length + 4) {
                bool marker = true;
                for (int i = 0; i < CustomTransparentColorMagic.Length; i++) {
                    if (raw[pos + i] != CustomTransparentColorMagic[i]) { marker = false; break; }
                }
                if (marker) {
                    int argb = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos + CustomTransparentColorMagic.Length));
                    transparentColor = System.Drawing.Color.FromArgb(argb);
                }
            }

            bool colorHasAlpha = false;
            if (color.BitCount == 32) {
                for (int i = 3; i < color.Bits.Length; i += 4) {
                    if (color.Bits[i] != 0) { colorHasAlpha = true; break; }
                }
            }

            var frames = new List<byte[]>(count);
            for (int fi = 0; fi < count; fi++) {
                int tileX = (fi % tileColumns) * cx;
                int tileY = (fi / tileColumns) * cy;
                var frame = new byte[cx * cy * 4];
                for (int y = 0; y < cy; y++) {
                    for (int x = 0; x < cx; x++) {
                        int ax = tileX + x;
                        int ay = tileY + y;
                        GetPixel(color, ax, ay, out byte b, out byte g, out byte r, out byte a);
                        bool maskBit = mask is not null && GetMaskBit(mask, ax, ay);
                        int di = (y * cx + x) * 4;
                        if (color.BitCount == 32 && colorHasAlpha) {
                            frame[di] = b; frame[di + 1] = g; frame[di + 2] = r; frame[di + 3] = a;
                        }
                        else if (maskBit) {
                            frame[di] = 0; frame[di + 1] = 0; frame[di + 2] = 0; frame[di + 3] = 0;
                        }
                        else {
                            frame[di] = b; frame[di + 1] = g; frame[di + 2] = r; frame[di + 3] = 255;
                        }
                    }
                }
                frames.Add(frame);
            }

            return new DecodedImageList {
                ImageWidth = cx,
                ImageHeight = cy,
                ColorDepth = color.BitCount switch {
                    4 => System.Windows.Forms.ColorDepth.Depth4Bit,
                    8 => System.Windows.Forms.ColorDepth.Depth8Bit,
                    16 => System.Windows.Forms.ColorDepth.Depth16Bit,
                    24 => System.Windows.Forms.ColorDepth.Depth24Bit,
                    32 => System.Windows.Forms.ColorDepth.Depth32Bit,
                    _ => System.Windows.Forms.ColorDepth.Depth32Bit,
                },
                TransparentColor = transparentColor,
                Frames = frames,
            };
        }

        static ParsedDib ParseDib(byte[] raw, ref int pos, string name)
        {
            if (pos < 0 || pos + 54 > raw.Length)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " header is truncated.");
            if (raw[pos] != (byte)'B' || raw[pos + 1] != (byte)'M')
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " is missing the BM header.");
            int dibStart = pos;
            uint offBits = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 10));
            int headerStart = pos + 14;
            uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart));
            if (biSize < 40 || biSize > int.MaxValue || headerStart + (long)biSize > raw.Length)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " DIB header size is invalid.");
            int width = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(headerStart + 4));
            int height = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(headerStart + 8));
            if (width <= 0 || height == 0 || height == int.MinValue)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " dimensions are invalid.");
            ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(headerStart + 14));
            uint compression = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 16));
            uint sizeImage = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 20));
            uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(headerStart + 32));
            if (bitCount is not (1 or 4 or 8 or 16 or 24 or 32))
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " bit depth is unsupported.");
            if (compression != 0)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " compression is unsupported.");
            int absHeight = Math.Abs(height);
            int paletteCount = bitCount <= 8 ? (clrUsed > 0 ? checked((int)clrUsed) : 1 << bitCount) : (clrUsed > 0 ? checked((int)clrUsed) : 0);
            if (paletteCount < 0 || paletteCount > 65536)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " palette size is invalid.");
            int paletteOffset = headerStart + (int)biSize;
            int paletteBytes = paletteCount * 4;
            if (paletteOffset + paletteBytes > raw.Length)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " palette is truncated.");
            var palette = new (byte B, byte G, byte R)[paletteCount];
            for (int i = 0; i < paletteCount; i++) {
                int p = paletteOffset + i * 4;
                palette[i] = (raw[p], raw[p + 1], raw[p + 2]);
            }
            int stride = ((width * bitCount + 31) / 32) * 4;
            int bitsOffset = paletteOffset + paletteBytes;
            if (offBits > 0 && offBits >= (uint)(bitsOffset - dibStart) && dibStart + (long)offBits < raw.Length)
                bitsOffset = dibStart + (int)offBits;
            long computedSize = (long)stride * absHeight;
            long bitsLength = computedSize;
            if (sizeImage > 0 && sizeImage >= computedSize && bitsOffset + (long)sizeImage <= raw.Length)
                bitsLength = sizeImage;
            if (bitsLength <= 0 || bitsOffset + bitsLength > raw.Length)
                throw new InvalidOperationException("Invalid ImageListStreamer data: " + name + " pixels are truncated.");
            var dib = new ParsedDib {
                Width = width,
                Height = absHeight,
                BitCount = bitCount,
                TopDown = height < 0,
                Stride = stride,
                BitsOffset = bitsOffset,
                Bits = raw.AsSpan(bitsOffset, (int)bitsLength).ToArray(),
                Palette = palette,
            };
            pos = bitsOffset + (int)bitsLength;
            return dib;
        }

        static void GetPixel(ParsedDib dib, int x, int y, out byte b, out byte g, out byte r, out byte a)
        {
            if (x < 0 || y < 0 || x >= dib.Width || y >= dib.Height) {
                b = g = r = a = 0;
                return;
            }
            int row = dib.TopDown ? y : dib.Height - 1 - y;
            int rowStart = row * dib.Stride;
            a = 255;
            switch (dib.BitCount) {
                case 32: {
                    int i = rowStart + x * 4;
                    b = dib.Bits[i]; g = dib.Bits[i + 1]; r = dib.Bits[i + 2]; a = dib.Bits[i + 3];
                    return;
                }
                case 24: {
                    int i = rowStart + x * 3;
                    b = dib.Bits[i]; g = dib.Bits[i + 1]; r = dib.Bits[i + 2];
                    return;
                }
                case 16: {
                    int i = rowStart + x * 2;
                    ushort v = (ushort)(dib.Bits[i] | dib.Bits[i + 1] << 8);
                    r = (byte)(((v >> 10) & 0x1F) * 255 / 31);
                    g = (byte)(((v >> 5) & 0x1F) * 255 / 31);
                    b = (byte)((v & 0x1F) * 255 / 31);
                    return;
                }
                default: {
                    int index;
                    if (dib.BitCount == 8)
                        index = dib.Bits[rowStart + x];
                    else if (dib.BitCount == 4) {
                        byte v = dib.Bits[rowStart + x / 2];
                        index = (x & 1) == 0 ? (v >> 4) : (v & 0x0F);
                    }
                    else {
                        byte v = dib.Bits[rowStart + x / 8];
                        index = (v >> (7 - (x & 7))) & 1;
                    }
                    if ((uint)index < (uint)dib.Palette.Length) {
                        b = dib.Palette[index].B;
                        g = dib.Palette[index].G;
                        r = dib.Palette[index].R;
                    }
                    else {
                        b = g = r = 0;
                    }
                    return;
                }
            }
        }

        static bool GetMaskBit(ParsedDib mask, int x, int y)
        {
            if (x < 0 || y < 0 || x >= mask.Width || y >= mask.Height)
                return false;
            int row = mask.TopDown ? y : mask.Height - 1 - y;
            byte b = mask.Bits[row * mask.Stride + x / 8];
            return ((b >> (7 - (x & 7))) & 1) != 0;
        }
    }
}
