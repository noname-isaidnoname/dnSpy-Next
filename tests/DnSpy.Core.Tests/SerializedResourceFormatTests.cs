using System.Buffers.Binary;
using dnlib.DotNet.Resources;
using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class SerializedResourceFormatTests
{
	private const string ClassicBfImageListStreamer =
		"AAEAAAD/////AQAAAAAAAAAMAgAAAFdTeXN0ZW0uV2luZG93cy5Gb3JtcywgVmVyc2lvbj00LjAuMC4wLCBDdWx0dXJlPW5ldXRyYWwsIFB1YmxpY0tleVRva2VuPWI3N2E1YzU2MTkzNGUwODkFAQAAACZTeXN0ZW0uV2luZG93cy5Gb3Jtcy5JbWFnZUxpc3RTdHJlYW1lcgEAAAAERGF0YQcCAgAAAAkDAAAADwMAAAAqBwAAAk1TRnQBSQFMAwEBAAEIAQABCAEAARABAAEQAQAE/wEJAQAI/wFCAU0BNgEEBgABNgEEAgABKAMAAUADAAEQAwABAQEAAQgGAAEEGAABgAIAAYADAAKAAQABgAMAAYABAAGAAQACgAIAA8ABAAHAAdwBwAEAAfABygGmAQABMwUAATMBAAEzAQABMwEAAjMCAAMWAQADHAEAAyIBAAMpAQADVQEAA00BAANCAQADOQEAAYABfAH/AQACUAH/AQABkwEAAdYBAAH/AewBzAEAAcYB1gHvAQAB1gLnAQABkAGpAa0CAAH/ATMDAAFmAwABmQMAAcwCAAEzAwACMwIAATMBZgIAATMBmQIAATMBzAIAATMB/wIAAWYDAAFmATMCAAJmAgABZgGZAgABZgHMAgABZgH/AgABmQMAAZkBMwIAAZkBZgIAApkCAAGZAcwCAAGZAf8CAAHMAwABzAEzAgABzAFmAgABzAGZAgACzAIAAcwB/wIAAf8BZgIAAf8BmQIAAf8BzAEAATMB/wIAAf8BAAEzAQABMwEAAWYBAAEzAQABmQEAATMBAAHMAQABMwEAAf8BAAH/ATMCAAMzAQACMwFmAQACMwGZAQACMwHMAQACMwH/AQABMwFmAgABMwFmATMBAAEzAmYBAAEzAWYBmQEAATMBZgHMAQABMwFmAf8BAAEzAZkCAAEzAZkBMwEAATMBmQFmAQABMwKZAQABMwGZAcwBAAEzAZkB/wEAATMBzAIAATMBzAEzAQABMwHMAWYBAAEzAcwBmQEAATMCzAEAATMBzAH/AQABMwH/ATMBAAEzAf8BZgEAATMB/wGZAQABMwH/AcwBAAEzAv8BAAFmAwABZgEAATMBAAFmAQABZgEAAWYBAAGZAQABZgEAAcwBAAFmAQAB/wEAAWYBMwIAAWYCMwEAAWYBMwFmAQABZgEzAZkBAAFmATMBzAEAAWYBMwH/AQACZgIAAmYBMwEAA2YBAAJmAZkBAAJmAcwBAAFmAZkCAAFmAZkBMwEAAWYBmQFmAQABZgKZAQABZgGZAcwBAAFmAZkB/wEAAWYBzAIAAWYBzAEzAQABZgHMAZkBAAFmAswBAAFmAcwB/wEAAWYB/wIAAWYB/wEzAQABZgH/AZkBAAFmAf8BzAEAAcwBAAH/AQAB/wEAAcwBAAKZAgABmQEzAZkBAAGZAQABmQEAAZkBAAHMAQABmQMAAZkCMwEAAZkBAAFmAQABmQEzAcwBAAGZAQAB/wEAAZkBZgIAAZkBZgEzAQABmQEzAWYBAAGZAWYBmQEAAZkBZgHMAQABmQEzAf8BAAKZATMBAAKZAWYBAAOZAQACmQHMAQACmQH/AQABmQHMAgABmQHMATMBAAFmAcwBZgEAAZkBzAGZAQABmQLMAQABmQHMAf8BAAGZAf8CAAGZAf8BMwEAAZkBzAFmAQABmQH/AZkBAAGZAf8BzAEAAZkC/wEAAcwDAAGZAQABMwEAAcwBAAFmAQABzAEAAZkBAAHMAQABzAEAAZkBMwIAAcwCMwEAAcwBMwFmAQABzAEzAZkBAAHMATMBzAEAAcwBMwH/AQABzAFmAgABzAFmATMBAAGZAmYBAAHMAWYBmQEAAcwBZgHMAQABmQFmAf8BAAHMAZkCAAHMAZkBMwEAAcwBmQFmAQABzAKZAQABzAGZAcwBAAHMAZkB/wEAAswCAALMATMBAALMAWYBAALMAZkBAAPMAQACzAH/AQABzAH/AgABzAH/ATMBAAGZAf8BZgEAAcwB/wGZAQABzAH/AcwBAAHMAv8BAAHMAQABMwEAAf8BAAFmAQAB/wEAAZkBAAHMATMCAAH/AjMBAAH/ATMBZgEAAf8BMwGZAQAB/wEzAcwBAAH/ATMB/wEAAf8BZgIAAf8BZgEzAQABzAJmAQAB/wFmAZkBAAH/AWYBzAEAAcwBZgH/AQAB/wGZAgAB/wGZATMBAAH/AZkBZgEAAf8CmQEAAf8BmQHMAQAB/wGZAf8BAAH/AcwCAAH/AcwBMwEAAf8BzAFmAQAB/wHMAZkBAAH/AswBAAH/AcwB/wEAAv8BMwEAAcwB/wFmAQAC/wGZAQAC/wHMAQACZgH/AQABZgH/AWYBAAFmAv8BAAH/AmYBAAH/AWYB/wEAAv8BZgEAASEBAAGlAQADXwEAA3cBAAOGAQADlgEAA8sBAAOyAQAD1wEAA90BAAPjAQAD6gEAA/EBAAP4AQAB8AH7Af8BAAGkAqABAAOAAwAB/wIAAf8DAAL/AQAB/wMAAf8BAAH/AQAC/wIAA///AP8A/wD/AAUAAUIBTQE+BwABPgMAASgDAAFAAwABEAMAAQEBAAEBBQABgBcAA/8BAAL/BgAC/wYAAv8GAAL/BgAC/wYAAv8GAAL/BgAC/wYAAv8GAAL/BgAC/wYAAv8GAAL/BgAC/wYAAv8GAAL/BgAL";

	private static byte[] SolidFrame(int w, int h, byte b, byte g, byte r, byte a)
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

	[Fact]
	public void RealImageListStreamerFixture_RoundTripsByteIdentical_AndEditsFrames()
	{
		var original = Convert.FromBase64String(ClassicBfImageListStreamer);
		Assert.True(ImageListStreamerCodec.TryParse(original, out var doc, out var error), error);
		Assert.NotNull(doc);
		Assert.True(doc!.IsCompressed);
		Assert.Equal(1, doc.FrameCount);
		Assert.Equal(16, doc.ImageWidth);
		Assert.Equal(16, doc.ImageHeight);
		Assert.Equal(64, doc.ColorAtlasWidth);
		Assert.Equal(16, doc.ColorAtlasHeight);
		Assert.Equal(4, doc.TileColumns);
		Assert.True(doc.Frames[0].Bgra.Length == 16 * 16 * 4);
		Assert.Equal(original, doc.ToBytes());

		var red = doc.ReplaceFrame(0, SolidFrame(16, 16, 0, 0, 255, 255), 16, 16);
		Assert.Equal(255, red.Bgra[2]);
		var blue = doc.AddFrame(SolidFrame(16, 16, 255, 0, 0, 255), 16, 16);
		Assert.Equal(2, doc.FrameCount);
		Assert.Equal(1, blue.Index);
		var editedBytes = doc.ToBytes();
		Assert.False(editedBytes.AsSpan().SequenceEqual(original));
		Assert.True(ImageListStreamerCodec.TryParse(editedBytes, out var roundTripped, out error), error);
		Assert.NotNull(roundTripped);
		Assert.Equal(2, roundTripped!.FrameCount);
		Assert.Equal(255, roundTripped.Frames[0].Bgra[2]); // red
		Assert.Equal(255, roundTripped.Frames[1].Bgra[0]); // blue
		Assert.Equal(64, roundTripped.ColorAtlasWidth);
		Assert.True(roundTripped.IsCompressed);
		// Unmodified read of edited bytes is byte-identical again.
		Assert.Equal(editedBytes, roundTripped.ToBytes());

		roundTripped.RemoveFrame(0);
		Assert.Equal(1, roundTripped.FrameCount);
		Assert.True(ImageListStreamerCodec.TryParse(roundTripped.ToBytes(), out var oneFrame, out error), error);
		Assert.Equal(255, oneFrame!.Frames[0].Bgra[0]); // blue remained
		Assert.Equal(1, oneFrame.FrameCount);
	}

	[Fact]
	public void GeneratedImageListStreamer_RoundTrips_AndReplacesFrameFromPngAndBmp()
	{
		var frame0 = SolidFrame(16, 16, 10, 20, 30, 255);
		var frame1 = SolidFrame(16, 16, 40, 50, 60, 255);
		var payload = ImageListStreamerCodec.CreateSerializedPayload(16, 16, hasMask: true, new[] { frame0, frame1 }, compressed: true);
		Assert.True(ImageListStreamerCodec.TryParse(payload, out var doc, out var error), error);
		Assert.NotNull(doc); Assert.Equal(2, doc!.FrameCount);
		Assert.Equal(30, doc.Frames[0].Bgra[2]);
		Assert.Equal(payload, doc.ToBytes());

		var bmp = TinyBmp(16, 16, 1, 2, 3);
		doc.ReplaceFrameFromImageBytes(0, bmp);
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
		var added = doc.AddFrameFromImageBytes(png);
		Assert.Equal(3, doc.FrameCount);
		Assert.Equal(16, added.Width);
		var bytes = doc.ToBytes();
		Assert.True(ImageListStreamerCodec.TryParse(bytes, out var parsed, out error), error);
		Assert.Equal(3, parsed!.FrameCount);
		Assert.Equal(3, parsed.Frames[0].Bgra[2]);
	}

	[Fact]
	public void SerializedBitmapWrapper_PreservesWrapperBytes_AndReplacesEmbeddedImage()
	{
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
		var wrapper = SerializedImageUtilities.SerializeBitmap(png);
		Assert.True(SerializedImageUtilities.TryParse(wrapper, "System.Drawing.Bitmap, System.Drawing", out var info, out var error), error);
		Assert.NotNull(info);
		Assert.Equal("PNG", info!.ImageFormat);
		Assert.Equal(png, info.GetImageBytes());
		Assert.Equal(wrapper, info.Wrapper.ToBytes());

		var bmp = TinyBmp(4, 4, 9, 8, 7);
		Assert.True(SerializedImageUtilities.TryReplaceImage(wrapper, "System.Drawing.Bitmap, System.Drawing", bmp, out var replaced, out error), error);
		Assert.NotNull(replaced);
		Assert.True(SerializedImageUtilities.TryParse(replaced!, "System.Drawing.Bitmap, System.Drawing", out var info2, out error), error);
		Assert.Equal("BMP", info2!.ImageFormat);
		Assert.Equal(bmp, info2.GetImageBytes());
		Assert.Equal(wrapper.AsSpan(0, 40).ToArray(), replaced.AsSpan(0, 40).ToArray());

		// Unchanged replacement preserves byte-identical outer payload.
		Assert.True(SerializedImageUtilities.TryReplaceImage(wrapper, "System.Drawing.Bitmap", png, out var same, out error), error);
		Assert.Equal(wrapper, same);
		Assert.True(SimpleImageCodec.TryDecode(png, out int w, out int h, out var bgra, out error), error);
		Assert.Equal(1, w); Assert.Equal(1, h); Assert.Equal(4, bgra.Length);
		Assert.True(SimpleImageCodec.TryDecode(bmp, out w, out h, out bgra, out error), error);
		Assert.Equal(4, w); Assert.Equal(4, h); Assert.Equal(7, bgra[2]);
	}
}
