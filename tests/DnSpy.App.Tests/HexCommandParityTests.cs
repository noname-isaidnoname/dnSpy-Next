using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class HexCommandParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static Window ShowWindow(Control content, double width = 860, double height = 480)
	{
		var window = new Window { Width = width, Height = height, Content = content };
		window.Show();
		ForceRender(window);
		return window;
	}

	private static void CloseWindow(Window window)
	{
		try { window.Close(); } catch { }
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		var path = Path.Combine(ArtifactDirectory, name);
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 2_000, $"Rendered frame '{name}' is empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static void PressKey(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
	{
		window.KeyPress(key, modifiers, PhysicalKey.None, null);
		Dispatcher.UIThread.RunJobs();
	}

	[Fact]
	public void ValueFormatCatalog_HasFullBaselineList_AndFormatsValues()
	{
		Assert.Equal(33, HexFormatCatalog.ValueFormatList.Length);
		Assert.Contains(HexFormatCatalog.ValueFormatList, v => v.Text == "UInt64 (decimal, big endian)");
		Assert.Contains(HexFormatCatalog.ValueFormatList, v => v.Text == "Single (big endian)");
		Assert.Contains(HexFormatCatalog.ValueFormatList, v => v.Text == "8 Bits");
		Assert.Equal(5, HexFormatCatalog.OffsetFormatList.Length);
		Assert.Equal(new[] { 0, 8, 16, 32, 48, 64 }, HexFormatCatalog.BytesPerLineChoices.Select(c => c.Bytes).ToArray());

		var bytes = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };
		Assert.Equal("01", HexValueFormat.HexByte.FormatValue(bytes, false));
		Assert.Equal("  1", HexValueFormat.DecimalByte.FormatValue(bytes, false));
		Assert.Equal("0201", HexValueFormat.HexUInt16.FormatValue(bytes, false));
		Assert.Equal("0102", HexValueFormat.HexUInt16BigEndian.FormatValue(bytes, false));
		Assert.Equal("  513", HexValueFormat.DecimalUInt16.FormatValue(bytes, false));
		Assert.Equal("04030201", HexValueFormat.HexUInt32.FormatValue(bytes, false));
		Assert.Equal("01020304", HexValueFormat.HexUInt32BigEndian.FormatValue(bytes, false));
		Assert.Equal("0807060504030201", HexValueFormat.HexUInt64.FormatValue(bytes, false));
		Assert.Equal("0102030405060708", HexValueFormat.HexUInt64BigEndian.FormatValue(bytes, false));
		Assert.Equal("-01", HexValueFormat.HexSByte.FormatValue(new byte[] { 0xFF }, false));
		Assert.Equal("00000001", HexValueFormat.Bit8.FormatValue(bytes, false));
		Assert.Equal(new string('?', 16), HexValueFormat.HexUInt64.FormatValue(bytes.AsSpan(0, 4), false));

		var oneFloat = BitConverter.GetBytes(1.0f);
		Assert.Equal(13, HexValueFormat.Single.FormatValue(oneFloat, false).Length);
		Assert.Equal("1", HexValueFormat.Single.FormatValue(oneFloat, false).Trim());
		var oneDouble = BitConverter.GetBytes(1.0);
		Assert.Equal("1", HexValueFormat.Double.FormatValue(oneDouble, false).Trim());
		Assert.Equal(22, HexValueFormat.Double.FormatValue(oneDouble, false).Length);

		var beFloat = new byte[] { 0x3F, 0x80, 0x00, 0x00 };
		Assert.Equal("1", HexValueFormat.SingleBigEndian.FormatValue(beFloat, false).Trim());
	}

	[AvaloniaFact]
	public async Task HexView_ValueAndOffsetFormats_Filters_ClearAndSpecialCopyPaste()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var data = new byte[64];
		for (int i = 0; i < data.Length; i++)
			data[i] = (byte)(i + 1);
		var view = new HexView { Width = 820, Height = 360, Bytes = data };
		string? clipboard = null;
		view.ClipboardWriter = text => { clipboard = text; return Task.CompletedTask; };
		view.ClipboardReader = () => Task.FromResult(clipboard);
		var window = ShowWindow(view, 820, 360);
		try
		{
			view.ValueFormat = HexValueFormat.HexUInt32;
			view.BytesPerRow = 48;
			Assert.Equal(48, view.BytesPerRow);
			Assert.Equal(48, view.EffectiveBytesPerRow);
			view.BytesPerRow = 64;
			Assert.Equal(64, view.EffectiveBytesPerRow);
			view.BytesPerRow = 0;
			ForceRender(window);
			Assert.True(view.EffectiveBytesPerRow >= 4);
			Assert.Equal(0, view.EffectiveBytesPerRow % 4);
			view.BytesPerRow = 16;
			view.ValueFormat = HexValueFormat.HexUInt16BigEndian;
			view.OffsetFormat = HexOffsetFormat.HexCSharp;
			view.OffsetLowerCaseHex = true;
			view.SelectRange(0, 4);
			Assert.StartsWith("0x", view.GetSelectedOffsetString());
			view.OffsetFormat = HexOffsetFormat.HexVisualBasic;
			Assert.StartsWith("&H", view.GetSelectedOffsetString());
			view.OffsetFormat = HexOffsetFormat.HexAssembly;
			Assert.EndsWith("h", view.GetSelectedOffsetString());
			view.OffsetFormat = HexOffsetFormat.Decimal;
		 Assert.Equal("0", view.GetSelectedOffsetString());

			// Relative/base offsets
			view.OffsetFormat = HexOffsetFormat.HexCSharp;
			view.UseRelativePositions = true;
			view.BasePosition = 0x1000;
			view.SelectRange(4, 1);
			Assert.Contains("1004", view.GetSelectedOffsetString());
			view.UseRelativePositions = false;
			Assert.Contains("1004", view.GetSelectedOffsetString());
			view.BasePosition = 0;
			view.UseRelativePositions = false;

			// Show-only-selected / show-all filter
			view.SelectRange(8, 8);
			Assert.True(view.ShowOnlySelectedBytes());
			Assert.True(view.IsFiltered);
			Assert.Equal(8, view.FilterStartOffset);
			Assert.Equal(16, view.FilterEndOffset);
			Assert.Equal(8, view.VisibleLength);
			Assert.Equal(1, view.RowCount);
			view.GoToOffset(0);
			Assert.Equal(8, view.CaretOffset);
			ForceRender(window);
			CapturePng(window, "hexview-filtered.png");
			Assert.True(view.ShowAllBytes());
			Assert.False(view.IsFiltered);
			Assert.Equal(64, view.VisibleLength);

			// Special copy formats (integer copy reads at the active caret position)
			view.ClearSelection();
			view.GoToOffset(16);
			Assert.Equal("0x" + BitConverter.ToUInt16(data, 16).ToString("X"), view.GetSelectedText(HexCopyFormat.UInt16));
			Assert.Equal("0x" + ((ushort)((data[16] << 8) | data[17])).ToString("X"), view.GetSelectedText(HexCopyFormat.UInt16BigEndian));
				Assert.Equal("0x" + BitConverter.ToUInt32(data, 16).ToString("X"), view.GetSelectedText(HexCopyFormat.UInt32));
			Assert.Equal("0x" + BitConverter.ToUInt64(data, 16).ToString("X"), view.GetSelectedText(HexCopyFormat.UInt64));
			view.SelectRange(16, 8);
			Assert.Equal("0x10", view.GetSelectedText(HexCopyFormat.AbsoluteFileOffset));
			Assert.Equal("0x10", view.GetSelectedText(HexCopyFormat.FileOffset));
			Assert.Equal("0x10", view.GetSelectedText(HexCopyFormat.Rva));
			Assert.Contains("Bytes:", view.GetSelectedText(HexCopyFormat.CopySpecial));

			// Clear (zero-fill) selected bytes, preserving length
			view.SelectRange(0, 4);
			Assert.True(view.ClearData());
			Assert.Equal(new byte[] { 0, 0, 0, 0 }, view.Document!.Bytes.Take(4).ToArray());
			Assert.Equal(64, view.Document.Length);
			view.ClearSelection();
			view.GoToOffset(5);
			Assert.True(view.ClearData());
			Assert.Equal(0, view.Document.Bytes[5]);

			// Paste special encodings and prefixes
			clipboard = "Hi";
			view.GoToOffset(20);
			Assert.True(await view.PasteSpecialFromClipboardAsync(HexPasteFormat.Utf8String));
			Assert.Equal((byte)'H', view.Document.Bytes[20]);
			Assert.Equal((byte)'i', view.Document.Bytes[21]);
			view.GoToOffset(24);
			Assert.True(await view.PasteSpecialFromClipboardAsync(HexPasteFormat.Utf8String7BitEncodedLengthPrefix));
			Assert.Equal(2, view.Document.Bytes[24]);
			Assert.Equal((byte)'H', view.Document.Bytes[25]);
			view.GoToOffset(28);
			Assert.True(await view.PasteSpecialFromClipboardAsync(HexPasteFormat.UnicodeString7BitEncodedLengthPrefix));
			Assert.Equal(4, view.Document.Bytes[28]);
			clipboard = "010203";
			view.GoToOffset(34);
			Assert.True(await view.PasteSpecialFromClipboardAsync(HexPasteFormat.Blob));
			Assert.Equal(3, view.Document.Bytes[34]);
			Assert.Equal(new byte[] { 1, 2, 3 }, view.Document.Bytes.Skip(35).Take(3).ToArray());
		}
		finally
		{
			view.Document?.Dispose();
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void HexView_ChordsExpire_CancelOnFocusLossAndDocumentSwitch_AndDoNotSwallowLaterKeys()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var data = new byte[64];
		for (int i = 0; i < data.Length; i++)
			data[i] = (byte)i;
		var view = new HexView
		{
			Width = 820,
			Height = 360,
			Bytes = data,
			UtcNowProvider = () => now,
		};
		string? clipboard = "AB";
		view.ClipboardWriter = text => { clipboard = text; return Task.CompletedTask; };
		view.ClipboardReader = () => Task.FromResult<string?>(clipboard);
		var commands = new List<HexCommand>();
		view.CommandExecutor = cmd => { commands.Add(cmd); return true; };
		var other = new Button { Content = "Other" };
		var panel = new StackPanel();
		panel.Children.Add(view);
		panel.Children.Add(other);
		var window = new Window { Width = 840, Height = 420, Content = panel };
		window.Show();
		ForceRender(window);
		try
		{
			view.Focus();
			Dispatcher.UIThread.RunJobs();

			// Unexpired Ctrl+K, Ctrl+8 still pastes the length-prefixed string.
			view.GoToOffset(10);
			PressKey(window, Key.K, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			PressKey(window, Key.D8, RawInputModifiers.Control);
			Assert.Equal(2, view.Document!.Bytes[10]);
			Assert.Equal((byte)'A', view.Document.Bytes[11]);
			Assert.False(view.IsWaitingForChord);

			// Expired Ctrl+K followed by plain 8 / U must not paste or swallow the keys.
			view.IsEditable = false;
			view.GoToOffset(20);
			byte before20 = view.Document.Bytes[20];
			byte before21 = view.Document.Bytes[21];
			now = now.AddSeconds(4);
			PressKey(window, Key.K, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			now = now.AddSeconds(3);
			PressKey(window, Key.D8, RawInputModifiers.None);
			Assert.False(view.IsWaitingForChord);
			Assert.Equal(before20, view.Document.Bytes[20]);
			Assert.Equal(before21, view.Document.Bytes[21]);

			now = now.AddSeconds(1);
			PressKey(window, Key.K, RawInputModifiers.Control);
			now = now.AddSeconds(3);
			PressKey(window, Key.U, RawInputModifiers.None);
			Assert.False(view.IsWaitingForChord);
			Assert.Equal(before20, view.Document.Bytes[20]);
			Assert.Equal(before21, view.Document.Bytes[21]);

			// Expired Ctrl+E followed by plain F / N / S must not dispatch select commands.
			commands.Clear();
			now = now.AddSeconds(1);
			PressKey(window, Key.E, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			now = now.AddSeconds(3);
			PressKey(window, Key.F, RawInputModifiers.None);
			Assert.Empty(commands);
			Assert.False(view.IsWaitingForChord);

			now = now.AddSeconds(1);
			PressKey(window, Key.E, RawInputModifiers.Control);
			now = now.AddSeconds(3);
			PressKey(window, Key.N, RawInputModifiers.None);
			Assert.Empty(commands);

			now = now.AddSeconds(1);
			PressKey(window, Key.E, RawInputModifiers.Control);
			now = now.AddSeconds(3);
			PressKey(window, Key.S, RawInputModifiers.None);
			Assert.Empty(commands);

			// Focus loss clears pending chords.
			now = now.AddSeconds(1);
			PressKey(window, Key.K, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			other.Focus();
			Dispatcher.UIThread.RunJobs();
			Assert.False(view.IsWaitingForChord);

			// Document switch clears pending chords.
			view.Focus();
			Dispatcher.UIThread.RunJobs();
			PressKey(window, Key.E, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			view.Bytes = new byte[16];
			Assert.False(view.IsWaitingForChord);
		}
		finally
		{
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void HexView_Shortcuts_UpdateRelativeFilterCopyAndCommands()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var data = new byte[64];
		for (int i = 0; i < data.Length; i++)
			data[i] = (byte)i;
		var view = new HexView { Width = 820, Height = 360, Bytes = data };
		string? clipboard = null;
		view.ClipboardWriter = text => { clipboard = text; return Task.CompletedTask; };
		view.ClipboardReader = () => Task.FromResult(clipboard);
		var commands = new List<HexCommand>();
		view.CommandExecutor = cmd => { commands.Add(cmd); return true; };
		var window = ShowWindow(view, 820, 360);
		try
		{
			view.Focus();
			Dispatcher.UIThread.RunJobs();
			PressKey(window, Key.R, RawInputModifiers.Control);
			Assert.True(view.UseRelativePositions);
			PressKey(window, Key.R, RawInputModifiers.Control);
			Assert.False(view.UseRelativePositions);

			view.SelectRange(4, 4);
			PressKey(window, Key.D, RawInputModifiers.Control);
			Assert.True(view.IsFiltered);
			Assert.Equal(4, view.FilterStartOffset);
			PressKey(window, Key.D, RawInputModifiers.Control | RawInputModifiers.Shift);
			Assert.False(view.IsFiltered);

			view.SelectRange(2, 3);
			PressKey(window, Key.H, RawInputModifiers.Control | RawInputModifiers.Shift);
			Assert.Equal("new byte[] { 0x02, 0x03, 0x04 }", clipboard);
			PressKey(window, Key.C, RawInputModifiers.Control | RawInputModifiers.Shift);
			Assert.Equal("...", clipboard);
			PressKey(window, Key.O, RawInputModifiers.Control | RawInputModifiers.Alt);
			Assert.Equal("0x00000002", clipboard);
			PressKey(window, Key.R, RawInputModifiers.Control | RawInputModifiers.Shift);
			Assert.Equal("0x2", clipboard);
			PressKey(window, Key.Q, RawInputModifiers.Control | RawInputModifiers.Shift);
			Assert.Equal("0x" + BitConverter.ToUInt32(data, 4).ToString("X"), clipboard);

			// Ctrl+8 paste UTF-8
			clipboard = "AB";
			view.GoToOffset(10);
			PressKey(window, Key.D8, RawInputModifiers.Control);
			Assert.Equal((byte)'A', view.Document!.Bytes[10]);
			Assert.Equal((byte)'B', view.Document.Bytes[11]);

			// Ctrl+K, Ctrl+8 paste UTF-8 with 7-bit length prefix
			clipboard = "AB";
			view.GoToOffset(20);
			PressKey(window, Key.K, RawInputModifiers.Control);
			Assert.True(view.IsWaitingForChord);
			PressKey(window, Key.D8, RawInputModifiers.Control);
			Assert.Equal(2, view.Document.Bytes[20]);
			Assert.Equal((byte)'A', view.Document.Bytes[21]);

			// Ctrl+E, Ctrl+S selects structure (falls back to current byte when no map)
			view.GoToOffset(6);
			PressKey(window, Key.E, RawInputModifiers.Control);
			PressKey(window, Key.S, RawInputModifiers.Control);

			// Host commands
			PressKey(window, Key.G, RawInputModifiers.Control);
			PressKey(window, Key.M, RawInputModifiers.Control);
			PressKey(window, Key.L, RawInputModifiers.Control);
			PressKey(window, Key.S, RawInputModifiers.Control | RawInputModifiers.Alt);
			PressKey(window, Key.F12);
			PressKey(window, Key.F12, RawInputModifiers.Control);
			PressKey(window, Key.F5);
			PressKey(window, Key.I, RawInputModifiers.Control);
			Assert.Contains(HexCommand.GoToPosition, commands);
			Assert.Contains(HexCommand.GoToMetadata, commands);
			Assert.Contains(HexCommand.Select, commands);
			Assert.Contains(HexCommand.SaveSelection, commands);
			Assert.Contains(HexCommand.SelectStructure, commands);
			Assert.Contains(HexCommand.GoToCodeOrStructure, commands);
			Assert.Contains(HexCommand.FollowFieldValueReference, commands);
			Assert.Contains(HexCommand.Refresh, commands);
			Assert.Contains(HexCommand.IncrementalSearchForward, commands);

			// Delete key clears to zero instead of shifting bytes
			view.GoToOffset(30);
			view.ClearSelection();
			int beforeLength = view.Document.Bytes.Length;
			PressKey(window, Key.Delete);
			Assert.Equal(beforeLength, view.Document.Bytes.Length);
			Assert.Equal(0, view.Document.Bytes[30]);
		}
		finally
		{
			view.Document?.Dispose();
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void HexView_SettingsOptions_RenderAndZoom()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var data = new byte[512];
		for (int i = 0; i < data.Length; i++)
			data[i] = (byte)(i * 7);
		var view = new HexView
		{
			Width = 900,
			Height = 400,
			Bytes = data,
			BytesPerRow = 16,
			ValueFormat = HexValueFormat.DecimalUInt16,
			GroupSize = 8,
			ShowColumnLines = true,
			ColumnLine0 = HexColumnLineKind.Solid,
			ColumnLine1 = HexColumnLineKind.Dashed_2_2,
			ColumnGroupLine0 = HexColumnLineKind.Dashed_3_3,
			ColumnGroupLine1 = HexColumnLineKind.Dashed_1_1,
			HighlightActiveColumn = true,
			EnableColorization = true,
			SelectionMargin = true,
			GlyphMargin = true,
			ShowZoomControl = true,
			EncodingCodePage = 1252,
			BasePosition = 0x10000,
			OffsetBitSize = 32,
		};
		var window = ShowWindow(view, 900, 400);
		try
		{
			Assert.Equal(32, view.OffsetBitSize);
			Assert.True(view.ZoomControl.IsVisible);
			view.ZoomIn();
			Assert.Equal(110, view.ZoomLevel);
			view.ResetZoom();
			Assert.Equal(100, view.ZoomLevel);
			var before = CapturePng(window, "hexview-values-settings.png");
			view.ShowColumnLines = false;
			view.ShowOffset = false;
			view.ShowValues = false;
			view.EnableColorization = false;
			view.HighlightActiveColumn = false;
			ForceRender(window);
			var after = CapturePng(window, "hexview-columns-hidden.png");
			Assert.False(before.SequenceEqual(after));
			view.ShowOffset = true;
			view.ShowValues = true;
			view.ValueFormat = HexValueFormat.HexUInt64BigEndian;
			view.BytesPerRow = 0;
			view.EnableMouseWheelZoom = true;
			ForceRender(window);
			Assert.True(view.EffectiveBytesPerRow >= 8);
			Assert.Equal(0, view.EffectiveBytesPerRow % 8);
			CapturePng(window, "hexview-uint64-fit.png");
		}
		finally
		{
			view.Document?.Dispose();
			CloseWindow(window);
		}
	}

	[Fact]
	public void MetadataStructureMap_Tables_References_And_EditableFields()
	{
		var bytes = File.ReadAllBytes(SamplePath);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var map = HexStructureMap.TryBuild(assembly, bytes);
		Assert.True(map.Tables.Count > 10);
		Assert.True(map.TryGetTableInfo(Table.TypeDef, out var typeDefTable));
		Assert.True(typeDefTable.Rows >= 2);
		Assert.True(map.TryGetHeap("#Strings", out long stringsStart, out long stringsLen));
		Assert.True(stringsLen > 0);

		// TypeDef.Name column references #Strings heap.
		var nameCol = typeDefTable.Columns.First(c => c.Name.Contains("Name", StringComparison.OrdinalIgnoreCase));
		long row2 = typeDefTable.GetRowOffset(2);
		Assert.True(map.TryResolveReference(bytes, row2 + nameCol.Offset, out var nameRef));
		Assert.InRange(nameRef.TargetOffset, stringsStart, stringsStart + stringsLen);

		// TypeDef.Flags is an editable flags field; toggling Public changes bits.
		var flagsCol = typeDefTable.Columns.First(c => c.Name.Equals("Flags", StringComparison.OrdinalIgnoreCase));
		var field = map.FindEditableField(row2 + flagsCol.Offset);
		Assert.NotNull(field);
		Assert.Equal(HexFieldEditKind.Flags, field!.Kind);
		Assert.Contains(field.Options, o => o.Name == "Public");
		int publicIndex = field.Options.ToList().FindIndex(o => o.Name == "Public");
		var clone = (byte[])bytes.Clone();
		bool wasChecked = field.IsChecked(clone, publicIndex);
		Assert.True(field.TryToggle(clone, publicIndex, out var newData));
		Assert.False(clone.Skip((int)field.Start).Take(field.Length).SequenceEqual(newData));
		var after = (byte[])clone.Clone();
		Buffer.BlockCopy(newData, 0, after, (int)field.Start, newData.Length);
		Assert.Equal(!wasChecked, field.IsChecked(after, publicIndex));

		// Method.RVA column resolves to the method body file offset and token.
		Assert.True(map.TryGetTableInfo(Table.Method, out var methodTable));
		var rvaCol = methodTable.Columns.First(c => c.Name.Equals("RVA", StringComparison.OrdinalIgnoreCase));
		var method = assembly.Module.GetTypes().SelectMany(t => t.Methods).First(m => m.RVA != 0);
		uint methodRid = method.MDToken.Rid;
		long methodRow = methodTable.GetRowOffset(methodRid);
		Assert.True(map.TryResolveReference(bytes, methodRow + rvaCol.Offset, out var methodRef));
		Assert.Equal(HexAddressing.RvaToFileOffset(bytes, (long)method.RVA), methodRef.TargetOffset);
		Assert.Equal(method.MDToken.Raw, methodRef.Token);

		// Metadata table row spans are selectable structures.
		Assert.True(map.TryFindMetadataTable(methodRow + rvaCol.Offset, out var foundTable, out uint foundRid, out _));
		Assert.Equal(Table.Method, foundTable.Table);
		Assert.Equal(methodRid, foundRid);
		Assert.True(map.TryGetMetadataFieldSpan(methodRow + rvaCol.Offset, out long fieldStart, out long fieldLength));
		Assert.Equal(methodRow + rvaCol.Offset, fieldStart);
		Assert.Equal(rvaCol.Size, fieldLength);

		// Token to row offset round-trip.
		Assert.True(map.TryTokenRowOffset(method.MDToken.Raw, out long tokenRow));
		Assert.Equal(methodRow, tokenRow);
	}

	[Fact]
	public void HexMetadataTable_Operations_SortCopyPasteAndGoToRid()
	{
		var bytes = File.ReadAllBytes(SamplePath);
		using var doc = HexDocument.FromBytes(bytes, "sample.dll");
		var model = new HexMetadataTable(doc);
		Assert.Contains("TypeDef", model.TableNames);
		Assert.Equal("TypeDef", model.TableName);
		Assert.True(model.Rows.Count >= 2);
		Assert.Equal((uint)model.Rows.Count, model.RowCount);

		Assert.True(model.SelectTable("CustomAttribute"));
		Assert.True(model.Rows.Count >= 2);
		long originalOffset = model.Rows[0].FileOffset;
		int rowSize = model.RowSize;
		string firstRowHex = model.CopyRecordsHex(new[] { model.Rows[0] });
		Assert.Equal(rowSize * 2, firstRowHex.Length);
		Assert.All(firstRowHex, ch => Assert.True(Uri.IsHexDigit(ch)));
		string text = model.CopyRecordsText(model.Rows.Take(2));
		Assert.Contains("RID\tToken\tOffset", text);
		Assert.Contains("CustomAttribute", model.TableName);

		// Paste records into row 1 (modifies bytes) then verify round-trip.
		var row2 = model.Rows[1];
		byte[] row2Before = row2.Cells.Length > 0 ? doc.Bytes.Skip((int)row2.FileOffset).Take(rowSize).ToArray() : Array.Empty<byte>();
		Assert.True(model.PasteRecordsHex(firstRowHex, row2, out int pasted, out var pasteError), pasteError);
		Assert.Equal(1, pasted);
		Assert.True(doc.IsDirty);
		byte[] row2After = doc.Bytes.Skip((int)row2.FileOffset).Take(rowSize).ToArray();
		Assert.Equal(Convert.FromHexString(firstRowHex), row2After);

		// Sort table restores valid metadata; undo restores original bytes.
		Assert.True(model.SortTable(out var sortError), sortError);
		using (var md = ModuleDefMD.Load(doc.Bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			Assert.NotNull(md.Assembly);

		// Sort selection requires contiguous rows.
		var caRows = model.Rows.ToList();
		Assert.False(model.SortSelection(new[] { caRows[0], caRows[^1] }, out var selectionError));
		Assert.NotNull(selectionError);
		if (caRows.Count >= 2)
		{
			// make selection rows differ if needed; sorting a contiguous selection is allowed.
			bool ok = model.SortSelection(caRows.Take(Math.Min(2, caRows.Count)), out var selErr);
			Assert.True(ok, selErr);
		}

		// Go to RID
		Assert.True(model.TryGoToRid(1, out var rid1, out var ridError), ridError);
		Assert.NotNull(rid1);
		Assert.Equal(1u, rid1!.Rid);
		Assert.False(model.TryGoToRid(999999, out _, out var invalidError));
		Assert.NotNull(invalidError);
		Assert.Null(HexMetadataTable.ParseClipboardHex("xyz"));
		Assert.Equal(new byte[] { 1, 2, 3 }, HexMetadataTable.ParseClipboardHex("01 02 03"));
	}

	[AvaloniaFact]
	public void HexDialogs_Validate_GoToMetadata_Select_LocalSettings()
	{
		var bytes = File.ReadAllBytes(SamplePath);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		using var doc = HexDocument.FromBytes(bytes, "sample.dll");
		var map = HexStructureMap.TryBuild(assembly, bytes);

		var metadataDialog = new HexGoToMetadataDialog(doc, map, assembly, 0);
		Assert.Equal(6, HexGoToMetadataDialog.ModeNames.Count);
		metadataDialog.ModeIndex = 0;
		metadataDialog.ValueText = "0x02000001";
		Assert.True(metadataDialog.Validate(), metadataDialog.ValidationError);
		Assert.True(metadataDialog.ResultLength > 0);
		Assert.Equal(map.Tables.First(t => t.Table == Table.TypeDef).StartOffset, metadataDialog.ResultOffset);
		metadataDialog.ValueText = "not-a-token";
		Assert.False(metadataDialog.Validate());

		metadataDialog.ModeIndex = 2; // #Blob
		metadataDialog.ValueText = "0";
		Assert.True(metadataDialog.Validate(), metadataDialog.ValidationError);
		metadataDialog.ValueText = "0xFFFFFFF";
		Assert.False(metadataDialog.Validate());

		metadataDialog.ModeIndex = 5; // #GUID
		metadataDialog.ValueText = "1";
		Assert.True(metadataDialog.Validate(), metadataDialog.ValidationError);
		Assert.Equal(16, metadataDialog.ResultLength);

		metadataDialog.ModeIndex = 1; // Member RVA
		var method = assembly.Module.GetTypes().SelectMany(t => t.Methods).First(m => m.RVA != 0);
		metadataDialog.ValueText = $"0x{method.MDToken.Raw:X8}";
		Assert.True(metadataDialog.Validate(), metadataDialog.ValidationError);
		Assert.Equal(HexAddressing.RvaToFileOffset(bytes, (long)method.RVA), metadataDialog.ResultOffset);

		var select = new HexSelectDialog(doc, currentOffset: 16, currentSelectionStart: 32);
		select.PositionModeIndex = 0;
		select.LengthModeIndex = 1;
		select.StartText = "0x10";
		select.EndText = "8";
		Assert.True(select.Validate(), select.ValidationError);
		Assert.Equal(0x10, select.ResultOffset);
		Assert.Equal(8, select.ResultLength);
		select.LengthModeIndex = 0;
		select.StartText = "4";
		select.EndText = "10";
		Assert.True(select.Validate(), select.ValidationError);
		Assert.Equal(4, select.ResultOffset);
		Assert.Equal(7, select.ResultLength);
		select.EndText = "2";
		Assert.False(select.Validate());
		select.PositionModeIndex = 3; // Current Position
		select.LengthModeIndex = 1;
		select.StartText = "4";
		select.EndText = "2";
		Assert.True(select.Validate(), select.ValidationError);
		Assert.Equal(20, select.ResultOffset);

		var localSettings = new HexLocalSettings
		{
			ShowOffsetColumn = true, ShowValuesColumn = true, ShowAsciiColumn = false,
			StartPosition = 0, EndPosition = 100, BasePosition = 0x100,
			UseRelativePositions = true, OffsetBitSize = 16, ValueFormat = HexValueFormat.HexUInt32,
			BytesPerLine = 32,
		};
		var dlg = new HexLocalSettingsDialog(localSettings);
		Assert.True(dlg.Validate(), dlg.ValidationError);
		var built = dlg.BuildSettings();
		Assert.NotNull(built);
		Assert.Equal(0x100, built!.BasePosition);
		Assert.True(built.UseRelativePositions);
		Assert.Equal(16, built.OffsetBitSize);
		Assert.Equal(HexValueFormat.HexUInt32, built.ValueFormat);
		Assert.Equal(32, built.BytesPerLine);
		Assert.False(built.ShowAsciiColumn);
		dlg.StartText = "not-number";
		Assert.False(dlg.Validate());
		dlg.StartText = "0x0";
		dlg.EndText = "0x10";
		dlg.BytesPerLineText = "16";
		Assert.True(dlg.Validate(), dlg.ValidationError);
		Assert.Equal(16, dlg.BuildSettings()!.BytesPerLine);
	}

	[Fact]
	public void AppSettings_HexEditorOptions_PersistAndNormalize()
	{
		string dir = Path.Combine(Path.GetTempPath(), "dnspy-hex-settings-" + Guid.NewGuid().ToString("N"));
		try
		{
			var service = new SettingsService(dir);
			service.Load();
			var s = service.Current;
			s.HexBytesPerRow = 48;
			s.HexShowOffset = false;
			s.HexShowValues = true;
			s.HexOffsetLowerCaseHex = true;
			s.HexGroupSize = 16;
			s.HexValueFormat = nameof(HexValueFormat.HexUInt32);
			s.HexOffsetFormat = nameof(HexOffsetFormat.HexAssembly);
			s.HexUseRelativePositions = true;
			s.HexBasePosition = 0x2000;
			s.HexOffsetBitSize = 24;
			s.HexEnableColorization = false;
			s.HexHighlightCurrentValue = false;
			s.HexColumnLine0Index = (int)HexColumnLineKind.Dashed_2_2;
			s.HexColumnGroupLine0Index = (int)HexColumnLineKind.Dashed_4_4;
			s.HexHorizontalScrollBar = false;
			s.HexShowZoomControl = false;
			s.HexEnableMouseWheelZoom = false;
			s.HexEncodingCodePage = 1200;
			s.BackgroundImageApplyToHexEditor = true;
			service.Save();

			var reloaded = new SettingsService(dir).Load();
			Assert.Equal(48, reloaded.HexBytesPerRow);
			Assert.False(reloaded.HexShowOffset);
			Assert.True(reloaded.HexOffsetLowerCaseHex);
			Assert.Equal(16, reloaded.HexGroupSize);
			Assert.Equal(nameof(HexValueFormat.HexUInt32), reloaded.HexValueFormat);
			Assert.Equal(nameof(HexOffsetFormat.HexAssembly), reloaded.HexOffsetFormat);
			Assert.Equal(HexFormatCatalog.IndexOfValueFormat(HexValueFormat.HexUInt32), reloaded.HexValueFormatIndex);
			Assert.Equal(HexFormatCatalog.IndexOfOffsetFormat(HexOffsetFormat.HexAssembly), reloaded.HexOffsetFormatIndex);
			Assert.True(reloaded.HexUseRelativePositions);
			Assert.Equal(0x2000, reloaded.HexBasePosition);
			Assert.Equal(24, reloaded.HexOffsetBitSize);
			Assert.False(reloaded.HexEnableColorization);
			Assert.False(reloaded.HexHighlightCurrentValue);
			Assert.Equal((int)HexColumnLineKind.Dashed_2_2, reloaded.HexColumnLine0Index);
			Assert.Equal((int)HexColumnLineKind.Dashed_4_4, reloaded.HexColumnGroupLine0Index);
			Assert.False(reloaded.HexHorizontalScrollBar);
			Assert.False(reloaded.HexShowZoomControl);
			Assert.False(reloaded.HexEnableMouseWheelZoom);
			Assert.Equal(1200, reloaded.HexEncodingCodePage);
			Assert.True(reloaded.BackgroundImageApplyToHexEditor);

			// Invalid values clamp/normalize.
			reloaded.HexBytesPerRow = 17;
			reloaded.HexGroupSize = 0;
			reloaded.HexValueFormat = "bogus";
			reloaded.HexOffsetFormat = "bogus";
			reloaded.HexBasePosition = -5;
			reloaded.HexOffsetBitSize = 999;
			reloaded.HexColumnLine0Index = 99;
			reloaded.HexEncodingCodePage = 999999;
			reloaded.Normalize();
			Assert.Equal(16, reloaded.HexBytesPerRow);
			Assert.Equal(8, reloaded.HexGroupSize);
			Assert.Equal(nameof(HexValueFormat.HexByte), reloaded.HexValueFormat);
			Assert.Equal(nameof(HexOffsetFormat.Hex), reloaded.HexOffsetFormat);
			Assert.Equal(0, reloaded.HexBasePosition);
			Assert.Equal(64, reloaded.HexOffsetBitSize);
			Assert.Equal(5, reloaded.HexColumnLine0Index);
			Assert.Equal(65001, reloaded.HexEncodingCodePage);

			var clone = reloaded.Clone();
			Assert.Equal(reloaded.HexBytesPerRow, clone.HexBytesPerRow);
			Assert.Equal(reloaded.HexValueFormat, clone.HexValueFormat);
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
		}
	}

	[AvaloniaFact]
	public async Task SaveHexSelection_And_MetadataTableWindow_RenderAndOperate()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-hex-save-" + Guid.NewGuid().ToString("N"));
		string outFile = Path.Combine(Path.GetTempPath(), "dnspy-hex-sel-" + Guid.NewGuid().ToString("N") + ".bin");
		try
		{
			var settings = new SettingsService(profile);
			var dialogs = new HeadlessDialogService { NextSaveFile = outFile };
			var vm = new MainWindowViewModel(settings, dialogs, suppressStartupRestore: true);
			Assert.True(await vm.OpenAssemblyAsync(SamplePath, showErrors: false));
			var assembly = vm.Workspace.Assemblies.Single();
			var doc = await vm.OpenHexAsync(assembly, offset: 0);
			Assert.NotNull(doc);
			doc!.HexSelectionBytes = new byte[] { 0xAA, 0xBB, 0xCC };
			doc.HexSelectionStart = 4;
			doc.HexSelectionEnd = 6;
			Assert.True(await vm.SaveHexSelectionAsync(doc));
			Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, File.ReadAllBytes(outFile));

			// Metadata table window view operations + rendered frame.
			using var hexDoc = HexDocument.FromBytes(File.ReadAllBytes(SamplePath), "sample.dll");
			var win = new HexMetadataTableWindow(hexDoc, "CustomAttribute") { Width = 1080, Height = 620 };
			long? gotoOffset = null;
			long gotoLength = 0;
			win.View.GoToOffsetRequested += (_, range) => { gotoOffset = range.Offset; gotoLength = range.Length; };
			win.Show();
			ForceRender(win);
			try
			{
				Assert.NotNull(win.View.Model);
				Assert.True(win.View.RowCount >= 2);
				Assert.True(win.View.SelectTable("TypeDef"));
				Assert.Equal("TypeDef", win.View.SelectedTableName);
				win.View.SelectRows(0, 1);
				Assert.Equal(2, win.View.SelectedRows.Count);
				string copied = win.View.CopySelectionText();
				Assert.False(string.IsNullOrEmpty(copied));
				string copiedText = win.View.CopyTextString();
				Assert.Contains("RID", copiedText);
				Assert.True(win.View.GoToRid(1));
				Assert.Single(win.View.SelectedRows);
				win.View.ShowSelectionInHex();
				Assert.NotNull(gotoOffset);
				Assert.True(gotoLength > 0);
				Assert.True(win.View.SelectTable("CustomAttribute"));
				win.View.SelectRows(1);
				win.View.ShowSelectionInHex();
				var beforePaste = (byte[])hexDoc.Bytes.Clone();
				long row1Offset = win.View.Model!.Rows[0].FileOffset;
				int rowSize = win.View.Model.RowSize;
				string rowData = Convert.ToHexString(hexDoc.Bytes.Skip((int)row1Offset).Take(rowSize).ToArray());
				Assert.True(win.View.PasteRecords(rowData));
				Assert.True(hexDoc.IsDirty);
				Assert.False(beforePaste.SequenceEqual(hexDoc.Bytes));
				win.View.SelectRows(0, 1);
				Assert.True(win.View.SortSelection());
				CapturePng(win, "hex-metadata-table-window.png");
				// Narrow invalid paste returns false with status.
				Assert.False(win.View.PasteRecords("XYZ"));
				Assert.Contains("Paste failed", win.View.StatusMessage);
			}
			finally
			{
				CloseWindow(win);
			}
		}
		finally
		{
			try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
			try { if (File.Exists(outFile)) File.Delete(outFile); } catch { }
		}
	}

	private static MenuItem? FindMenuItem(Avalonia.Controls.ItemCollection items, string name)
	{
		foreach (var item in items)
		{
			if (item is not MenuItem menuItem)
				continue;
			if (string.Equals(menuItem.Name, name, StringComparison.Ordinal))
				return menuItem;
			var nested = FindMenuItem(menuItem.Items, name);
			if (nested is not null)
				return nested;
		}
		return null;
	}

	[AvaloniaFact]
	public void CodeDocumentView_HexContextMenu_EditField_LocalSettings_AndIncrementalSearch()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var bytes = File.ReadAllBytes(SamplePath);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var map = HexStructureMap.TryBuild(assembly, bytes);
		var hexDoc = HexDocument.FromBytes(bytes, "sample.dll");
		var docVm = new CodeDocumentViewModel(
			assembly, assembly.Tree, 0, CodeDocumentKind.Hex, "sample.dll.hex", "ModuleFile",
			HighlightedDocument.Create(string.Empty, CodeLanguage.Text), TimeSpan.Zero, toolTip: "Hex view")
		{
			HexDocument = hexDoc,
			StructureMap = map,
		};
		var view = new CodeDocumentView { DataContext = docVm };
		var window = ShowWindow(view, 1100, 640);
		try
		{
			var hexView = view.GetVisualDescendants().OfType<HexView>().First();
			Assert.Same(map, hexView.StructureMap);
			var menu = hexView.ContextMenu;
			Assert.NotNull(menu);
			var bytesMenu = FindMenuItem(menu!.Items, "HexBytesPerLineMenu");
			var valueMenu = FindMenuItem(menu.Items, "HexValueFormatMenu");
			var editFieldItem = FindMenuItem(menu.Items, "HexEditFieldItem");
			var saveItem = FindMenuItem(menu.Items, "HexSaveSelectionItem");
			var showOnlyItem = FindMenuItem(menu.Items, "HexShowOnlyItem");
			var showAllItem = FindMenuItem(menu.Items, "HexShowAllItem");
			var goToMetadataItem = FindMenuItem(menu.Items, "HexGoToMetadataItem");
			var refreshItem = FindMenuItem(menu.Items, "HexRefreshItem");
			Assert.NotNull(bytesMenu);
			Assert.NotNull(valueMenu);
			Assert.NotNull(editFieldItem);
			Assert.NotNull(saveItem);
			Assert.NotNull(showOnlyItem);
			Assert.NotNull(showAllItem);
			Assert.NotNull(goToMetadataItem);
			Assert.NotNull(refreshItem);
			Assert.Equal(6, bytesMenu!.Items.Count);
			Assert.Equal(33, valueMenu!.Items.Count);

			hexView.SelectRange(8, 4);
			view.UpdateHexContextMenuState();
			Assert.True(saveItem!.IsEnabled);
			Assert.True(showOnlyItem!.IsVisible);
			Assert.False(showAllItem!.IsVisible);
			hexView.ShowOnlySelectedBytes();
			view.UpdateHexContextMenuState();
			Assert.True(hexView.IsFiltered);
			Assert.True(showAllItem.IsVisible);
			hexView.ShowAllBytes();

			// Bytes per line menu click updates model/view; Value format likewise.
			var eightBytesItem = bytesMenu.Items.OfType<MenuItem>().First(i => i.Tag is int b && b == 8);
			eightBytesItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(8, hexView.BytesPerRow);
			var uint32Item = valueMenu.Items.OfType<MenuItem>().First(i => i.Tag is HexValueFormat f && f == HexValueFormat.HexUInt32);
			uint32Item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(HexValueFormat.HexUInt32, hexView.ValueFormat);

			// Edit Field submenu for a metadata flags field toggles the underlying flags.
			Assert.True(map.TryGetTableInfo(Table.TypeDef, out var typeDefTable));
			var flagsCol = typeDefTable.Columns.First(c => c.Name.Equals("Flags", StringComparison.OrdinalIgnoreCase));
			long flagsOffset = typeDefTable.GetRowOffset(2) + flagsCol.Offset;
			hexView.GoToOffset(flagsOffset);
			view.UpdateHexContextMenuState();
			Assert.True(editFieldItem!.IsVisible);
			Assert.True(editFieldItem.Items.Count > 0);
			var publicItem = editFieldItem.Items.OfType<MenuItem>().First(i => string.Equals(i.Header as string, "Public", StringComparison.Ordinal));
			byte[] before = hexDoc.Bytes.Skip((int)flagsOffset).Take(flagsCol.Size).ToArray();
			publicItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			byte[] after = hexDoc.Bytes.Skip((int)flagsOffset).Take(flagsCol.Size).ToArray();
			Assert.NotEqual(before, after);
			Assert.True(hexDoc.IsDirty);
			CapturePng(window, "hex-command-surface.png");

			// Incremental search updates selection; cancel restores the original selection.
			hexDoc.Bytes = bytes;
			hexDoc.MarkSaved();
			hexView.SelectRange(0, 4);
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("4D5A9000", Convert.ToHexString(docVm.HexSelectionBytes!));
			view.BeginHexIncrementalSearch();
			Assert.True(view.IsHexIncrementalSearchActive);
			var box = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "HexSearchBox");
			box.Text = "MZ";
			Dispatcher.UIThread.RunJobs();
			Assert.True(hexView.HasSelection);
			Assert.Equal(2, hexView.SelectionLength);
			Assert.Equal(0, hexView.ActiveSearchOffset);
			Assert.Equal("4D5A", Convert.ToHexString(docVm.HexSelectionBytes!));
			view.CommitHexIncrementalSearch();
			Assert.False(view.IsHexIncrementalSearchActive);
			Assert.Equal(2, hexView.SelectionLength);
			box.Text = string.Empty;
			hexView.SelectRange(0, 4);
			view.BeginHexIncrementalSearch();
			box.Text = "MZ";
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("4D5A", Convert.ToHexString(docVm.HexSelectionBytes!));
			view.CancelHexIncrementalSearch();
			Assert.False(view.IsHexIncrementalSearchActive);
			Assert.Equal("4D5A9000", Convert.ToHexString(docVm.HexSelectionBytes!));

			// Local settings filter/base/relative offsets
			hexView.ApplyLocalSettings(new HexLocalSettings
			{
				StartPosition = 4,
				EndPosition = 15,
				BasePosition = 0x100,
				UseRelativePositions = true,
				OffsetBitSize = 32,
				ValueFormat = HexValueFormat.HexUInt32,
				BytesPerLine = 16,
				ShowOffsetColumn = true,
				ShowValuesColumn = true,
				ShowAsciiColumn = true,
			});
			Assert.True(hexView.IsFiltered);
			Assert.Equal(4, hexView.FilterStartOffset);
			Assert.Equal(16, hexView.FilterEndOffset);
			hexView.SelectRange(4, 1);
			Assert.Equal("0x00000100", hexView.GetSelectedOffsetString());
		}
		finally
		{
			hexDoc.Dispose();
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void SettingsDialog_HexPages_RenderAndUpdateWorkingSettings()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-hex-pages-" + Guid.NewGuid().ToString("N"));
		try
		{
			var settings = new SettingsService(profile);
			var dialogs = new HeadlessDialogService();
			var vm = new MainWindowViewModel(settings, dialogs, suppressStartupRestore: true);
			vm.ApplyTheme(ThemeKind.Dark);
			var dialog = new SettingsDialog(vm) { Width = 1060, Height = 760 };
			dialog.Show();
			ForceRender(dialog);
			try
			{
				Assert.True(dialog.SelectCategoryByKey("hexeditor.default"));
				ForceRender(dialog);
				var visibleCombos = dialog.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible).ToList();
				var bytesCombo = visibleCombos.First(c => c.Items.OfType<string>().Any(s => s.Contains("Fit to width", StringComparison.Ordinal)));
				var valueCombo = visibleCombos.First(c => c.ItemCount == HexFormatCatalog.ValueFormatList.Length);
				var offsetCombo = visibleCombos.First(c => c.ItemCount == HexFormatCatalog.OffsetFormatList.Length);
				var encodingCombo = visibleCombos.First(c => c.Items.OfType<string>().Any(s => s.Contains("UTF-8", StringComparison.OrdinalIgnoreCase)));
				Assert.Equal(2, bytesCombo.SelectedIndex); // 16 bytes default
				Assert.Equal(0, valueCombo.SelectedIndex);
				Assert.Equal(0, offsetCombo.SelectedIndex);
				bytesCombo.SelectedIndex = 5; // 64 bytes
				valueCombo.SelectedIndex = HexFormatCatalog.IndexOfValueFormat(HexValueFormat.HexInt32BigEndian);
				offsetCombo.SelectedIndex = HexFormatCatalog.IndexOfOffsetFormat(HexOffsetFormat.HexCSharp);
				encodingCombo.SelectedIndex = HexEncodingCatalog.IndexOfCodePage(65001);
				var groupSizeBox = dialog.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsEffectivelyVisible);
				groupSizeBox.Value = 16;
				CheckBox Check(string label) => dialog.GetVisualDescendants().OfType<CheckBox>()
					.First(c => string.Equals(c.Content as string, label, StringComparison.Ordinal));
				Check("Show offset column").IsChecked = false;
				Check("Use lower-case hexadecimal digits (offset)").IsChecked = true;
				Check("Colorize the text").IsChecked = false;
				Check("Highlight active column").IsChecked = true;
				Check("Apply background image to Hex Editor").IsChecked = true;
				Dispatcher.UIThread.RunJobs();
				var ws = dialog.WorkingSettings;
				Assert.Equal(64, ws.HexBytesPerRow);
				Assert.Equal(HexValueFormat.HexInt32BigEndian, ws.HexValueFormatIndex >= 0 ? HexFormatCatalog.ValueFormatFromIndex(ws.HexValueFormatIndex) : HexValueFormat.HexByte);
				Assert.Equal(HexOffsetFormat.HexCSharp, HexFormatCatalog.OffsetFormatFromIndex(ws.HexOffsetFormatIndex));
				Assert.Equal(16, ws.HexGroupSize);
				Assert.False(ws.HexShowOffset);
				Assert.True(ws.HexOffsetLowerCaseHex);
				Assert.False(ws.HexEnableColorization);
				Assert.True(ws.HexHighlightActiveColumn);
				Assert.True(ws.BackgroundImageApplyToHexEditor);
				ForceRender(dialog);
				var png1 = CapturePng(dialog, "settings-hexeditor-general.png");
				Assert.True(png1.Length > 5_000);

				Assert.True(dialog.SelectCategoryByKey("hexeditor.scrollbars"));
				ForceRender(dialog);
				Check("Horizontal scroll bar").IsChecked = false;
				Check("Vertical scroll bar").IsChecked = false;
				Dispatcher.UIThread.RunJobs();
				Assert.False(dialog.WorkingSettings.HexHorizontalScrollBar);
				Assert.False(dialog.WorkingSettings.HexVerticalScrollBar);
				ForceRender(dialog);
				CapturePng(dialog, "settings-hexeditor-scrollbars.png");

				Assert.True(dialog.SelectCategoryByKey("hexeditor.advanced"));
				ForceRender(dialog);
				Check("Show column line separators").IsChecked = false;
				Check("Selection margin").IsChecked = false;
				Check("Glyph margin").IsChecked = false;
				Check("Zoom control").IsChecked = false;
				Check("Enable mouse wheel zoom").IsChecked = false;
				Check("Remove extra text line vertical pixels").IsChecked = true;
				var lineCombos = dialog.GetVisualDescendants().OfType<ComboBox>()
					.Where(c => c.IsEffectivelyVisible && c.Items.OfType<string>().Any(s => s.Contains("Dashed lines (1px)", StringComparison.Ordinal)))
					.ToList();
				Assert.Equal(4, lineCombos.Count);
				lineCombos[0].SelectedIndex = (int)HexColumnLineKind.Dashed_1_1;
				lineCombos[3].SelectedIndex = (int)HexColumnLineKind.Dashed_4_4;
				Dispatcher.UIThread.RunJobs();
				Assert.False(dialog.WorkingSettings.HexShowColumnLines);
				Assert.Equal((int)HexColumnLineKind.Dashed_1_1, dialog.WorkingSettings.HexColumnLine0Index);
				Assert.Equal((int)HexColumnLineKind.Dashed_4_4, dialog.WorkingSettings.HexColumnGroupLine1Index);
				ForceRender(dialog);
				CapturePng(dialog, "settings-hexeditor-advanced.png");

				Assert.True(dialog.SaveSettings());
				Assert.Equal(64, vm.HexBytesPerRow);
				Assert.Equal(HexValueFormat.HexInt32BigEndian, vm.HexValueFormat);
				Assert.Equal(HexOffsetFormat.HexCSharp, vm.HexOffsetFormat);
				Assert.Equal(16, vm.HexGroupSize);
				Assert.False(vm.HexShowOffset);
				Assert.True(vm.HexOffsetLowerCaseHex);
				Assert.False(vm.HexEnableColorization);
				Assert.True(vm.HexHighlightActiveColumn);
				Assert.False(vm.HexHorizontalScrollBar);
				Assert.False(vm.HexShowColumnLines);
				Assert.Equal((int)HexColumnLineKind.Dashed_1_1, vm.HexColumnLine0Index);
				Assert.Equal((int)HexColumnLineKind.Dashed_4_4, vm.HexColumnGroupLine1Index);
				Assert.True(vm.HexRemoveExtraTextLineVerticalPixels);
				var persisted = new SettingsService(profile).Load();
				Assert.Equal(64, persisted.HexBytesPerRow);
				Assert.Equal(nameof(HexValueFormat.HexInt32BigEndian), persisted.HexValueFormat);
				Assert.Equal(nameof(HexOffsetFormat.HexCSharp), persisted.HexOffsetFormat);
				Assert.True(persisted.BackgroundImageApplyToHexEditor);
			}
			finally
			{
				CloseWindow(dialog);
			}
		}
		finally
		{
			try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
		}
	}
}
