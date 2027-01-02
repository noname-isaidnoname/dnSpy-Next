// GPLv3-compatible portable image decoder/encoder used by classic dnSpy resource contracts.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace dnSpy.Contracts.Documents.TreeView.Resources
{
    internal static class PortableImageCodec
    {
        // Standard Windows 16-color palette (BGRX entries).
        public static readonly byte[] Palette4Bgrx = Convert.FromBase64String("AAAAAAAAgAAAgAAAAICAAIAAAACAAIAAgIAAAMDAwACAgIAAAAD/AAD/AAAA//8A/wAAAP8A/wD//wAA////AA==");

        // Standard Windows halftone 256-color palette (BGRX entries).
        public static readonly byte[] Palette8Bgrx = Convert.FromBase64String("AAAAAAAAgAAAgAAAAICAAIAAAACAAIAAgIAAAMDAwADA3MAA8MqmAAAgQAAAIGAAACCAAAAgoAAAIMAAACDgAABAAAAAQCAAAEBAAABAYAAAQIAAAECgAABAwAAAQOAAAGAAAABgIAAAYEAAAGBgAABggAAAYKAAAGDAAABg4AAAgAAAAIAgAACAQAAAgGAAAICAAACAoAAAgMAAAIDgAACgAAAAoCAAAKBAAACgYAAAoIAAAKCgAACgwAAAoOAAAMAAAADAIAAAwEAAAMBgAADAgAAAwKAAAMDAAADA4AAA4AAAAOAgAADgQAAA4GAAAOCAAADgoAAA4MAAAODgAEAAAABAACAAQABAAEAAYABAAIAAQACgAEAAwABAAOAAQCAAAEAgIABAIEAAQCBgAEAggABAIKAAQCDAAEAg4ABAQAAAQEAgAEBAQABAQGAAQECAAEBAoABAQMAAQEDgAEBgAABAYCAAQGBAAEBgYABAYIAAQGCgAEBgwABAYOAAQIAAAECAIABAgEAAQIBgAECAgABAgKAAQIDAAECA4ABAoAAAQKAgAECgQABAoGAAQKCAAECgoABAoMAAQKDgAEDAAABAwCAAQMBAAEDAYABAwIAAQMCgAEDAwABAwOAAQOAAAEDgIABA4EAAQOBgAEDggABA4KAAQODAAEDg4ACAAAAAgAAgAIAAQACAAGAAgACAAIAAoACAAMAAgADgAIAgAACAICAAgCBAAIAgYACAIIAAgCCgAIAgwACAIOAAgEAAAIBAIACAQEAAgEBgAIBAgACAQKAAgEDAAIBA4ACAYAAAgGAgAIBgQACAYGAAgGCAAIBgoACAYMAAgGDgAICAAACAgCAAgIBAAICAYACAgIAAgICgAICAwACAgOAAgKAAAICgIACAoEAAgKBgAICggACAoKAAgKDAAICg4ACAwAAAgMAgAIDAQACAwGAAgMCAAIDAoACAwMAAgMDgAIDgAACA4CAAgOBAAIDgYACA4IAAgOCgAIDgwACA4OAAwAAAAMAAIADAAEAAwABgAMAAgADAAKAAwADAAMAA4ADAIAAAwCAgAMAgQADAIGAAwCCAAMAgoADAIMAAwCDgAMBAAADAQCAAwEBAAMBAYADAQIAAwECgAMBAwADAQOAAwGAAAMBgIADAYEAAwGBgAMBggADAYKAAwGDAAMBg4ADAgAAAwIAgAMCAQADAgGAAwICAAMCAoADAgMAAwIDgAMCgAADAoCAAwKBAAMCgYADAoIAAwKCgAMCgwADAoOAAwMAAAMDAIADAwEAAwMBgAMDAgADAwKAA8Pv/AKSgoACAgIAAAAD/AAD/AAAA//8A/wAAAP8A/wD//wAA////AA==");

        public static int FindNearestPaletteIndex(byte[] paletteBgrx, byte b, byte g, byte r)
        {
            int count = paletteBgrx.Length / 4;
            int best = 0;
            long bestDist = long.MaxValue;
            for (int i = 0; i < count; i++) {
                int o = i * 4;
                int db = paletteBgrx[o] - b;
                int dg = paletteBgrx[o + 1] - g;
                int dr = paletteBgrx[o + 2] - r;
                long dist = (long)db * db + (long)dg * dg + (long)dr * dr;
                if (dist < bestDist) {
                    bestDist = dist;
                    best = i;
                }
            }
            return best;
        }

        public static void ValidateImage(byte[] data, bool expectIcon)
        {
            if (data is null || data.Length < 8)
                throw new InvalidOperationException("Failed to serialize image");
            try {
                if (expectIcon) {
                    if (data[0] != 0 || data[1] != 0 || (data[2] != 1 && data[2] != 2) || data[3] != 0)
                        throw new InvalidOperationException("Not an ICO/CUR image.");
                    DecodeIco(data, out _, out _, out _);
                }
                else {
                    Decode(data, out _, out _);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) {
                throw new InvalidOperationException("Failed to serialize image: " + ex.Message, ex);
            }
        }

        public static byte[] Decode(byte[] data, out int width, out int height)
        {
            if (data is null || data.Length < 8)
                throw new InvalidOperationException("Unsupported image format: image data is empty.");
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
                return DecodePng(data, out width, out height);
            if (data[0] == (byte)'B' && data[1] == (byte)'M')
                return DecodeBmp(data, out width, out height);
            if (data.Length >= 6 && data[0] == 0 && data[1] == 0 && (data[2] == 1 || data[2] == 2) && data[3] == 0)
                return DecodeIco(data, out width, out height, out _);
            throw new InvalidOperationException("Unsupported image format (expected PNG, BMP, or ICO).");
        }

        public static byte[] ScaleTo(byte[] bgra, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
        {
            if (srcWidth == dstWidth && srcHeight == dstHeight)
                return bgra;
            if (bgra.Length < srcWidth * srcHeight * 4)
                throw new InvalidOperationException("Invalid decoded image buffer.");
            var dst = new byte[dstWidth * dstHeight * 4];
            for (int y = 0; y < dstHeight; y++) {
                int sy = Math.Min(srcHeight - 1, y * srcHeight / Math.Max(1, dstHeight));
                for (int x = 0; x < dstWidth; x++) {
                    int sx = Math.Min(srcWidth - 1, x * srcWidth / Math.Max(1, dstWidth));
                    int si = (sy * srcWidth + sx) * 4;
                    int di = (y * dstWidth + x) * 4;
                    dst[di] = bgra[si];
                    dst[di + 1] = bgra[si + 1];
                    dst[di + 2] = bgra[si + 2];
                    dst[di + 3] = bgra[si + 3];
                }
            }
            return dst;
        }

        public static byte[] EncodeBmp32(byte[] bgra, int width, int height)
        {
            int stride = width * 4;
            int fileSize = 54 + stride * height;
            var bmp = new byte[fileSize];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)fileSize);
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 54);
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40);
            BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
            BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
            BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(30), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(34), (uint)(stride * height));
            for (int y = 0; y < height; y++) {
                int dstRow = height - 1 - y;
                Buffer.BlockCopy(bgra, y * stride, bmp, 54 + dstRow * stride, stride);
            }
            return bmp;
        }

        static byte[] DecodePng(byte[] data, out int width, out int height)
        {
            width = 0;
            height = 0;
            try {
                int pos = 8;
                int bitDepth = 0, colorType = 0, interlace = 0;
                byte[]? palette = null;
                byte[]? trns = null;
                using var idat = new MemoryStream();
                bool gotIhdr = false;
                while (pos + 12 <= data.Length) {
                    uint lenU = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
                    if (lenU > int.MaxValue - 12)
                        throw new InvalidOperationException("PNG chunk is too large.");
                    int len = (int)lenU;
                    if (pos + 12 + len > data.Length)
                        throw new InvalidOperationException("PNG chunk is truncated.");
                    string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                    int chunk = pos + 8;
                    if (type == "IHDR") {
                        if (len < 13)
                            throw new InvalidOperationException("PNG IHDR is truncated.");
                        width = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk));
                        height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(chunk + 4));
                        bitDepth = data[chunk + 8];
                        colorType = data[chunk + 9];
                        interlace = data[chunk + 12];
                        gotIhdr = true;
                    }
                    else if (type == "PLTE")
                        palette = data.AsSpan(chunk, len).ToArray();
                    else if (type == "tRNS")
                        trns = data.AsSpan(chunk, len).ToArray();
                    else if (type == "IDAT")
                        idat.Write(data, chunk, len);
                    else if (type == "IEND")
                        break;
                    pos = chunk + len + 4;
                }
                if (!gotIhdr || width <= 0 || height <= 0 || width > 16384 || height > 16384)
                    throw new InvalidOperationException("PNG has invalid dimensions.");
                if (interlace != 0)
                    throw new InvalidOperationException("Interlaced PNG images are not supported.");
                int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidOperationException("Unsupported PNG color type.") };
                bool validDepth = colorType switch {
                    0 => bitDepth is 1 or 2 or 4 or 8 or 16,
                    2 => bitDepth is 8 or 16,
                    3 => bitDepth is 1 or 2 or 4 or 8,
                    4 => bitDepth is 8 or 16,
                    6 => bitDepth is 8 or 16,
                    _ => false,
                };
                if (!validDepth)
                    throw new InvalidOperationException("Unsupported PNG bit depth.");
                if (colorType == 3 && palette is null)
                    throw new InvalidOperationException("Indexed PNG has no palette.");

                int bitsPerPixel = channels * bitDepth;
                int stride = (width * bitsPerPixel + 7) / 8;
                int filterBpp = Math.Max(1, (bitsPerPixel + 7) / 8);
                long expected = ((long)stride + 1) * height;
                if (expected > 512L * 1024 * 1024)
                    throw new InvalidOperationException("PNG image is too large.");
                idat.Position = 0;
                using var z = new ZLibStream(idat, CompressionMode.Decompress);
                using var rawStream = new MemoryStream();
                z.CopyTo(rawStream);
                var raw = rawStream.ToArray();
                if (raw.Length < expected)
                    throw new InvalidOperationException("PNG image data is truncated.");
                var unfiltered = new byte[stride * height];
                for (int y = 0; y < height; y++) {
                    int filter = raw[y * (stride + 1)];
                    int src = y * (stride + 1) + 1;
                    int dst = y * stride;
                    for (int x = 0; x < stride; x++) {
                        byte left = x >= filterBpp ? unfiltered[dst + x - filterBpp] : (byte)0;
                        byte up = y > 0 ? unfiltered[dst - stride + x] : (byte)0;
                        byte upLeft = y > 0 && x >= filterBpp ? unfiltered[dst - stride + x - filterBpp] : (byte)0;
                        byte val = filter switch {
                            0 => raw[src + x],
                            1 => (byte)(raw[src + x] + left),
                            2 => (byte)(raw[src + x] + up),
                            3 => (byte)(raw[src + x] + ((left + up) >> 1)),
                            4 => (byte)(raw[src + x] + Paeth(left, up, upLeft)),
                            _ => throw new InvalidOperationException("Unsupported PNG filter type."),
                        };
                        unfiltered[dst + x] = val;
                    }
                }
                var bgra = new byte[width * height * 4];
                for (int y = 0; y < height; y++) {
                    int rowStart = y * stride;
                    for (int x = 0; x < width; x++) {
                        int rawSample0 = ReadPngSample(unfiltered, rowStart, x * channels, bitDepth);
                        int rawSample1 = channels > 1 ? ReadPngSample(unfiltered, rowStart, x * channels + 1, bitDepth) : rawSample0;
                        int rawSample2 = channels > 2 ? ReadPngSample(unfiltered, rowStart, x * channels + 2, bitDepth) : rawSample0;
                        int rawSample3 = channels > 3 ? ReadPngSample(unfiltered, rowStart, x * channels + 3, bitDepth) : 0;
                        byte r, g, b, a = 255;
                        if (colorType == 0) {
                            b = g = r = ScalePngSample(rawSample0, bitDepth);
                            if (trns is { Length: >= 2 }) {
                                int tv = (trns[0] << 8) | trns[1];
                                if (rawSample0 == tv) a = 0;
                            }
                        }
                        else if (colorType == 2) {
                            r = ScalePngSample(rawSample0, bitDepth);
                            g = ScalePngSample(rawSample1, bitDepth);
                            b = ScalePngSample(rawSample2, bitDepth);
                            if (trns is { Length: >= 6 }) {
                                int tr = (trns[0] << 8) | trns[1];
                                int tg = (trns[2] << 8) | trns[3];
                                int tb = (trns[4] << 8) | trns[5];
                                if (rawSample0 == tr && rawSample1 == tg && rawSample2 == tb) a = 0;
                            }
                        }
                        else if (colorType == 3) {
                            int idx = rawSample0;
                            int pi = idx * 3;
                            if (pi + 2 < palette!.Length) { r = palette[pi]; g = palette[pi + 1]; b = palette[pi + 2]; }
                            else { r = g = b = 0; }
                            if (trns is not null && idx < trns.Length) a = trns[idx];
                        }
                        else if (colorType == 4) {
                            b = g = r = ScalePngSample(rawSample0, bitDepth);
                            a = ScalePngSample(rawSample1, bitDepth);
                        }
                        else {
                            r = ScalePngSample(rawSample0, bitDepth);
                            g = ScalePngSample(rawSample1, bitDepth);
                            b = ScalePngSample(rawSample2, bitDepth);
                            a = ScalePngSample(rawSample3, bitDepth);
                        }
                        int di = (y * width + x) * 4;
                        bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
                    }
                }
                return bgra;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) {
                throw new InvalidOperationException("Invalid PNG image: " + ex.Message, ex);
            }
        }

        static int ReadPngSample(byte[] unfiltered, int rowStart, int sampleIndex, int bitDepth)
        {
            int bitOffset = sampleIndex * bitDepth;
            if (bitDepth == 8)
                return unfiltered[rowStart + bitOffset / 8];
            if (bitDepth == 16) {
                int i = rowStart + bitOffset / 8;
                return (unfiltered[i] << 8) | unfiltered[i + 1];
            }
            byte value = unfiltered[rowStart + bitOffset / 8];
            int shift = 8 - bitDepth - (bitOffset & 7);
            return (value >> shift) & ((1 << bitDepth) - 1);
        }

        static byte ScalePngSample(int sample, int bitDepth) => bitDepth switch {
            1 => (byte)(sample != 0 ? 255 : 0),
            2 => (byte)(sample * 85),
            4 => (byte)(sample * 17),
            8 => (byte)sample,
            16 => (byte)(sample >> 8),
            _ => (byte)0,
        };

        static byte Paeth(byte a, byte b, byte c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a);
            int pb = Math.Abs(p - b);
            int pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc)
                return a;
            if (pb <= pc)
                return b;
            return c;
        }

        static byte[] DecodeBmp(byte[] data, out int width, out int height)
        {
            width = 0;
            height = 0;
            try {
                if (data.Length < 26)
                    throw new InvalidOperationException("BMP is truncated.");
                uint offBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10));
                int headerStart = 14;
                uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart));
                if (biSize == 12) {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 4));
                    int h = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 6));
                    ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 10));
                    height = h;
                    return DecodeBmpCore(data, width, height, false, bpp, 0, offBits, 12, 3, 0, 0, 0, 0, 0, 26);
                }
                if (biSize < 40 || headerStart + biSize > data.Length)
                    throw new InvalidOperationException("Unsupported BMP header.");
                width = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerStart + 4));
                int rawH = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(headerStart + 8));
                if (width <= 0 || rawH == 0 || rawH == int.MinValue)
                    throw new InvalidOperationException("BMP has invalid dimensions.");
                if (width > 16384 || Math.Abs(rawH) > 16384)
                    throw new InvalidOperationException("BMP is too large.");
                height = Math.Abs(rawH);
                bool topDown = rawH < 0;
                ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(headerStart + 14));
                uint compression = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 16));
                uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerStart + 32));
                if (bitCount is not (1 or 4 or 8 or 16 or 24 or 32))
                    throw new InvalidOperationException("Unsupported BMP bit depth.");
                if (compression is not (0 or 3 or 6))
                    throw new InvalidOperationException("Unsupported BMP compression.");
                uint rMask = 0, gMask = 0, bMask = 0, aMask = 0;
                int paletteOffset = headerStart + (int)biSize;
                int entrySize = 4;
                if (bitCount <= 8 && biSize == 12) {
                    entrySize = 3;
                    paletteOffset = headerStart + 12;
                }
                if (compression is 3 or 6) {
                    int masksOff = headerStart + 40;
                    if (masksOff + 12 > data.Length)
                        throw new InvalidOperationException("BMP masks are truncated.");
                    rMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(masksOff));
                    gMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(masksOff + 4));
                    bMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(masksOff + 8));
                    if ((compression == 6 || biSize >= 108) && masksOff + 16 <= data.Length)
                        aMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(masksOff + 12));
                    if (biSize >= 52 && paletteOffset < headerStart + (int)biSize)
                        paletteOffset = headerStart + (int)biSize;
                }
                if (bitCount == 16 && rMask == 0 && gMask == 0 && bMask == 0) {
                    rMask = 0x7C00; gMask = 0x03E0; bMask = 0x001F;
                }
                if (bitCount == 32 && compression == 0) {
                    rMask = 0x00FF0000; gMask = 0x0000FF00; bMask = 0x000000FF; aMask = 0xFF000000;
                }
                return DecodeBmpCore(data, width, height, topDown, bitCount, compression, offBits, (int)biSize, entrySize, clrUsed, rMask, gMask, bMask, aMask, paletteOffset);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) {
                throw new InvalidOperationException("Invalid BMP image: " + ex.Message, ex);
            }
        }

        static byte[] DecodeBmpCore(byte[] data, int width, int height, bool topDown, int bpp, uint compression, uint offBits, int biSize, int entrySize, uint clrUsed, uint rMask, uint gMask, uint bMask, uint aMask, int paletteOffset = -1)
        {
            if (paletteOffset < 0)
                paletteOffset = 14 + biSize;
            int paletteCount = 0;
            if (bpp <= 8) {
                paletteCount = clrUsed > 0 ? checked((int)clrUsed) : 1 << bpp;
                if (paletteCount < 0 || paletteCount > 65536)
                    throw new InvalidOperationException("BMP palette size is invalid.");
            }
            int paletteBytes = paletteCount * entrySize;
            if (paletteOffset + paletteBytes > data.Length)
                throw new InvalidOperationException("BMP palette is truncated.");
            var palette = new (byte B, byte G, byte R)[paletteCount];
            for (int i = 0; i < paletteCount; i++) {
                int p = paletteOffset + i * entrySize;
                palette[i] = (data[p], data[p + 1], data[p + 2]);
            }
            int stride = ((width * bpp + 31) / 32) * 4;
            int bitsOffset = offBits > 0 && offBits < (uint)data.Length ? (int)offBits : paletteOffset + paletteBytes;
            if ((long)bitsOffset + (long)stride * height > data.Length)
                throw new InvalidOperationException("BMP pixel data is truncated.");
            int rShift, gShift, bShift, aShift;
            int rBits, gBits, bBits, aBits;
            if (bpp is 16 or 32) {
                ComputeMask(rMask, out rShift, out rBits);
                ComputeMask(gMask, out gShift, out gBits);
                ComputeMask(bMask, out bShift, out bBits);
                ComputeMask(aMask, out aShift, out aBits);
                if (rBits == 0 || gBits == 0 || bBits == 0)
                    throw new InvalidOperationException("BMP color masks are invalid.");
            }
            else { rShift = gShift = bShift = aShift = 0; rBits = gBits = bBits = aBits = 0; }
            bool anyAlpha = false;
            if (bpp == 32) {
                for (int y = 0; y < height && !anyAlpha; y++) {
                    int row = topDown ? y : height - 1 - y;
                    int rowStart = bitsOffset + row * stride;
                    for (int x = 0; x < width; x++) {
                        if (data[rowStart + x * 4 + 3] != 0) { anyAlpha = true; break; }
                    }
                }
            }
            var bgra = new byte[width * height * 4];
            for (int y = 0; y < height; y++) {
                int row = topDown ? y : height - 1 - y;
                int rowStart = bitsOffset + row * stride;
                for (int x = 0; x < width; x++) {
                    byte b, g, r, a = 255;
                    switch (bpp) {
                        case 32:
                            if (compression == 0) {
                                int i = rowStart + x * 4;
                                b = data[i]; g = data[i + 1]; r = data[i + 2]; a = data[i + 3];
                                if (!anyAlpha) a = 255;
                            }
                            else {
                                uint v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rowStart + x * 4));
                                r = ExtractMask(v, rMask, rShift, rBits);
                                g = ExtractMask(v, gMask, gShift, gBits);
                                b = ExtractMask(v, bMask, bShift, bBits);
                                a = aBits > 0 ? ExtractMask(v, aMask, aShift, aBits) : (byte)255;
                            }
                            break;
                        case 24: {
                            int i = rowStart + x * 3;
                            b = data[i]; g = data[i + 1]; r = data[i + 2];
                            break;
                        }
                        case 16: {
                            ushort v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(rowStart + x * 2));
                            r = ExtractMask(v, rMask, rShift, rBits);
                            g = ExtractMask(v, gMask, gShift, gBits);
                            b = ExtractMask(v, bMask, bShift, bBits);
                            a = aBits > 0 ? ExtractMask(v, aMask, aShift, aBits) : (byte)255;
                            break;
                        }
                        default: {
                            int index;
                            if (bpp == 8)
                                index = data[rowStart + x];
                            else if (bpp == 4) {
                                byte v = data[rowStart + x / 2];
                                index = (x & 1) == 0 ? (v >> 4) : (v & 0x0F);
                            }
                            else {
                                byte v = data[rowStart + x / 8];
                                index = (v >> (7 - (x & 7))) & 1;
                            }
                            if ((uint)index < (uint)palette.Length) { b = palette[index].B; g = palette[index].G; r = palette[index].R; }
                            else { b = g = r = 0; }
                            break;
                        }
                    }
                    int di = (y * width + x) * 4;
                    bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
                }
            }
            return bgra;
        }

        static void ComputeMask(uint mask, out int shift, out int bits)
        {
            shift = 0;
            bits = 0;
            if (mask == 0) return;
            while ((mask & 1) == 0) { mask >>= 1; shift++; }
            while ((mask & 1) != 0) { mask >>= 1; bits++; }
        }

        static byte ExtractMask(uint value, uint mask, int shift, int bits)
        {
            if (mask == 0 || bits == 0)
                return 0;
            uint v = (value & mask) >> shift;
            uint max = (1u << bits) - 1;
            if (bits >= 8)
                return (byte)(v >> (bits - 8));
            return (byte)(v * 255 / max);
        }

        static byte[] DecodeIco(byte[] data, out int width, out int height, out string? error)
        {
            width = 0; height = 0; error = null;
            try {
                if (data.Length < 6)
                    throw new InvalidOperationException("ICO header is truncated.");
                int type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
                if (type is not (1 or 2))
                    throw new InvalidOperationException("Invalid ICO type.");
                int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
                if (count <= 0 || 6 + count * 16 > data.Length)
                    throw new InvalidOperationException("ICO directory is invalid.");
                int bestIndex = -1, bestArea = -1;
                for (int i = 0; i < count; i++) {
                    int e = 6 + i * 16;
                    int w = data[e] == 0 ? 256 : data[e];
                    int h = data[e + 1] == 0 ? 256 : data[e + 1];
                    int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 8));
                    int off = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 12));
                    if (size <= 0 || off <= 0 || (long)off + size > data.Length)
                        continue;
                    int area = w * h;
                    if (area > bestArea) { bestArea = area; bestIndex = i; }
                }
                if (bestIndex < 0)
                    throw new InvalidOperationException("ICO has no valid image entries.");
                int entry = 6 + bestIndex * 16;
                int imgSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 8));
                int imgOff = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
                var img = data.AsSpan(imgOff, imgSize).ToArray();
                if (img.Length >= 8 && img[0] == 0x89 && img[1] == 0x50 && img[2] == 0x4E && img[3] == 0x47)
                    return DecodePng(img, out width, out height);
                if (img.Length < 40)
                    throw new InvalidOperationException("ICO bitmap header is truncated.");
                int headerSize = BinaryPrimitives.ReadInt32LittleEndian(img);
                if (headerSize < 40 || headerSize > img.Length)
                    throw new InvalidOperationException("ICO bitmap header is invalid.");
                int w2 = BinaryPrimitives.ReadInt32LittleEndian(img.AsSpan(4));
                int rawH = BinaryPrimitives.ReadInt32LittleEndian(img.AsSpan(8));
                int h2 = Math.Abs(rawH) / 2;
                ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(14));
                if (w2 <= 0 || h2 <= 0 || bpp is not (1 or 4 or 8 or 16 or 24 or 32))
                    throw new InvalidOperationException("Unsupported ICO bitmap format.");
                uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(32));
                int paletteCount = bpp <= 8 ? (clrUsed > 0 ? checked((int)clrUsed) : 1 << bpp) : 0;
                int paletteOffset = headerSize;
                if (paletteOffset + paletteCount * 4 > img.Length)
                    throw new InvalidOperationException("ICO palette is truncated.");
                var palette = new (byte B, byte G, byte R)[paletteCount];
                for (int i = 0; i < paletteCount; i++) {
                    int p = paletteOffset + i * 4;
                    palette[i] = (img[p], img[p + 1], img[p + 2]);
                }
                int xorStride = ((w2 * bpp + 31) / 32) * 4;
                int xorOffset = paletteOffset + paletteCount * 4;
                int andStride = ((w2 + 31) / 32) * 4;
                int andOffset = xorOffset + xorStride * h2;
                if ((long)andOffset + (long)andStride * h2 > img.Length)
                    throw new InvalidOperationException("ICO bitmap data is truncated.");
                var bgra = new byte[w2 * h2 * 4];
                bool anyXorAlpha = false;
                if (bpp == 32) {
                    for (int y = 0; y < h2 && !anyXorAlpha; y++) {
                        int rowStart = xorOffset + (h2 - 1 - y) * xorStride;
                        for (int x = 0; x < w2; x++) {
                            if (img[rowStart + x * 4 + 3] != 0) { anyXorAlpha = true; break; }
                        }
                    }
                }
                for (int y = 0; y < h2; y++) {
                    int srcRow = xorOffset + (h2 - 1 - y) * xorStride;
                    int andRow = andOffset + (h2 - 1 - y) * andStride;
                    for (int x = 0; x < w2; x++) {
                        byte b, g, r, a = 255;
                        if (bpp == 32) {
                            int i = srcRow + x * 4;
                            b = img[i]; g = img[i + 1]; r = img[i + 2]; a = img[i + 3];
                            if (!anyXorAlpha)
                                a = IsAndTransparent(img, andRow, x) ? (byte)0 : (byte)255;
                        }
                        else {
                            b = 0; g = 0; r = 0;
                            switch (bpp) {
                                case 24: { int i = srcRow + x * 3; b = img[i]; g = img[i + 1]; r = img[i + 2]; break; }
                                case 16: {
                                    ushort v = BinaryPrimitives.ReadUInt16LittleEndian(img.AsSpan(srcRow + x * 2));
                                    r = (byte)(((v >> 10) & 0x1F) * 255 / 31);
                                    g = (byte)(((v >> 5) & 0x1F) * 255 / 31);
                                    b = (byte)((v & 0x1F) * 255 / 31);
                                    break;
                                }
                                default: {
                                    int index;
                                    if (bpp == 8) index = img[srcRow + x];
                                    else if (bpp == 4) { byte v = img[srcRow + x / 2]; index = (x & 1) == 0 ? (v >> 4) : (v & 0x0F); }
                                    else { byte v = img[srcRow + x / 8]; index = (v >> (7 - (x & 7))) & 1; }
                                    if ((uint)index < (uint)palette.Length) { b = palette[index].B; g = palette[index].G; r = palette[index].R; }
                                    break;
                                }
                            }
                            a = IsAndTransparent(img, andRow, x) ? (byte)0 : (byte)255;
                        }
                        int di = (y * w2 + x) * 4;
                        bgra[di] = b; bgra[di + 1] = g; bgra[di + 2] = r; bgra[di + 3] = a;
                    }
                }
                width = w2; height = h2;
                return bgra;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) {
                throw new InvalidOperationException("Invalid ICO image: " + ex.Message, ex);
            }
        }

        static bool IsAndTransparent(byte[] img, int andRow, int x)
        {
            byte v = img[andRow + x / 8];
            return ((v >> (7 - (x & 7))) & 1) != 0;
        }
    }
}
