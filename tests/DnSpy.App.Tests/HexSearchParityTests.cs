using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class HexSearchParityTests
{
	[Fact]
	public void HexSearchDataKinds_ParsePatternsWildcardsStringsEndiannessAndNumbers()
	{
		Assert.Equal(13, HexSearchCatalog.DataKinds.Length);
		Assert.Equal(HexDataKind.Bytes, HexSearchCatalog.FromIndex(0));
		Assert.Equal(HexDataKind.Double, HexSearchCatalog.FromIndex(12));

		// Bytes with nibble wildcards and whitespace.
		Assert.True(HexSearchDataParser.TryParseSearchString("4? 5?", HexDataKind.Bytes, false, false, out var wildcard, out var error), error);
		Assert.NotNull(wildcard);
		Assert.Equal(2, wildcard!.ByteCount);
		Assert.True(wildcard.Matches(new byte[] { 0x4A, 0x5B }));
		Assert.True(wildcard.Matches(new byte[] { 0x4F, 0x50 }));
		Assert.False(wildcard.Matches(new byte[] { 0x3A, 0x5B }));
		Assert.False(wildcard.Matches(new byte[] { 0x4A, 0x6B }));
		Assert.True(HexSearchDataParser.TryParseSearchString("?", HexDataKind.Bytes, false, false, out var anyNibble, out _));
		Assert.True(anyNibble!.Matches(new byte[] { 0x00 }));
		Assert.True(anyNibble.Matches(new byte[] { 0xFF }));
		Assert.False(HexSearchDataParser.TryParseSearchString("GG", HexDataKind.Bytes, false, false, out _, out _));
		Assert.False(HexSearchDataParser.TryParseSearchString("  ", HexDataKind.Bytes, false, false, out _, out _));

		// UTF-8 case sensitivity.
		var utf8 = Encoding.UTF8.GetBytes("HeLLo");
		Assert.True(HexSearchDataParser.TryParseSearchString("hello", HexDataKind.Utf8String, false, false, out var utf8Insensitive, out _));
		Assert.True(utf8Insensitive!.Matches(utf8));
		Assert.True(HexSearchDataParser.TryParseSearchString("HELLO", HexDataKind.Utf8String, false, false, out var utf8Upper, out _));
		Assert.True(utf8Upper!.Matches(utf8));
		Assert.True(HexSearchDataParser.TryParseSearchString("HeLLo", HexDataKind.Utf8String, true, false, out var utf8Exact, out _));
		Assert.True(utf8Exact!.Matches(utf8));
		Assert.True(HexSearchDataParser.TryParseSearchString("hello", HexDataKind.Utf8String, true, false, out var utf8Case, out _));
		Assert.False(utf8Case!.Matches(utf8));

		// UTF-16 little/big endian and case-insensitive matching.
		var utf16Le = Encoding.Unicode.GetBytes("Hello");
		var utf16Be = Encoding.BigEndianUnicode.GetBytes("Hello");
		Assert.True(HexSearchDataParser.TryParseSearchString("hello", HexDataKind.Utf16String, false, false, out var leMatcher, out _));
		Assert.True(leMatcher!.Matches(utf16Le));
		Assert.False(leMatcher.Matches(utf16Be));
		Assert.True(HexSearchDataParser.TryParseSearchString("hello", HexDataKind.Utf16String, false, true, out var beMatcher, out _));
		Assert.True(beMatcher!.Matches(utf16Be));
		Assert.False(beMatcher.Matches(utf16Le));

		// Numeric data kinds with endianness.
		Assert.True(HexSearchDataParser.TryParseSearchString("0x1234", HexDataKind.UInt16, false, false, out var u16Le, out _));
		Assert.True(u16Le!.Matches(new byte[] { 0x34, 0x12 }));
		Assert.False(u16Le.Matches(new byte[] { 0x12, 0x34 }));
		Assert.True(HexSearchDataParser.TryParseSearchString("0x1234", HexDataKind.UInt16, false, true, out var u16Be, out _));
		Assert.True(u16Be!.Matches(new byte[] { 0x12, 0x34 }));
		Assert.True(HexSearchDataParser.TryParseSearchString("-2", HexDataKind.Int32, false, false, out var i32, out _));
		Assert.True(i32!.Matches(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }));
		Assert.True(HexSearchDataParser.TryParseSearchString("-1", HexDataKind.SByte, false, false, out var i8, out _));
		Assert.True(i8!.Matches(new byte[] { 0xFF }));
		Assert.True(HexSearchDataParser.TryParseSearchString("1.0", HexDataKind.Single, false, false, out var single, out _));
		Assert.True(single!.Matches(BitConverter.GetBytes(1.0f)));
		Assert.True(HexSearchDataParser.TryParseSearchString("1.0", HexDataKind.Single, false, true, out var singleBe, out _));
		Assert.True(singleBe!.Matches(new byte[] { 0x3F, 0x80, 0x00, 0x00 }));
		Assert.True(HexSearchDataParser.TryParseSearchString("1.0", HexDataKind.Double, false, false, out var dbl, out _));
		Assert.True(dbl!.Matches(BitConverter.GetBytes(1.0)));
		Assert.True(HexSearchDataParser.TryParseSearchString("255", HexDataKind.Byte, false, false, out var byte255, out _));
		Assert.True(byte255!.Matches(new byte[] { 0xFF }));
		Assert.True(HexSearchDataParser.TryParseSearchString("0x12345678", HexDataKind.UInt32, false, false, out var u32Le, out _));
		Assert.True(u32Le!.Matches(new byte[] { 0x78, 0x56, 0x34, 0x12 }));
		Assert.True(HexSearchDataParser.TryParseSearchString("0x12345678", HexDataKind.UInt32, false, true, out var u32Be, out _));
		Assert.True(u32Be!.Matches(new byte[] { 0x12, 0x34, 0x56, 0x78 }));
		Assert.True(HexSearchDataParser.TryParseSearchString("-1", HexDataKind.Int64, false, false, out var i64, out _));
		Assert.True(i64!.Matches(Enumerable.Repeat((byte)0xFF, 8).ToArray()));
		Assert.True(HexSearchDataParser.TryParseSearchString("0x0102030405060708", HexDataKind.UInt64, false, true, out var u64Be, out _));
		Assert.True(u64Be!.Matches(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
		Assert.False(HexSearchDataParser.TryParseSearchString("300", HexDataKind.Byte, false, false, out _, out _));
		Assert.False(HexSearchDataParser.TryParseSearchString("-1", HexDataKind.UInt32, false, false, out _, out _));

		// Replace parsing.
		Assert.True(HexSearchDataParser.TryParseReplaceData("AA bb", HexDataKind.Bytes, false, out var replaceBytes, out _));
		Assert.Equal(new byte[] { 0xAA, 0xBB }, replaceBytes);
		Assert.False(HexSearchDataParser.TryParseReplaceData("A? BB", HexDataKind.Bytes, false, out _, out _));
		Assert.True(HexSearchDataParser.TryParseReplaceData("Hi", HexDataKind.Utf16String, true, out var replaceUtf16, out _));
		Assert.Equal(new byte[] { 0x00, (byte)'H', 0x00, (byte)'i' }, replaceUtf16);
		Assert.True(HexSearchDataParser.TryParseReplaceData("0x0102", HexDataKind.UInt16, true, out var replaceU16, out _));
		Assert.Equal(new byte[] { 0x01, 0x02 }, replaceU16);
		Assert.Equal(new byte[] { 0xAA, 0x00, 0x00 }, HexSearchDataParser.AdaptReplaceData(new byte[] { 0xAA }, 3));
	}

	[Fact]
	public void HexSearchSettings_NormalizePersistAndClone()
	{
		string dir = Path.Combine(Path.GetTempPath(), "dnspy-hex-search-settings-" + Guid.NewGuid().ToString("N"));
		try
		{
			var settings = new SettingsService(dir);
			settings.Load();
			var s = settings.Current;
			s.HexSearchString = "4? 5?";
			s.HexReplaceString = "00 11";
			s.HexSearchMatchCase = true;
			s.HexSearchBigEndian = true;
			s.HexSearchDataKind = nameof(HexDataKind.Utf16String);
			settings.Save();
			var reloaded = new SettingsService(dir).Load();
			Assert.Equal("4? 5?", reloaded.HexSearchString);
			Assert.Equal("00 11", reloaded.HexReplaceString);
			Assert.True(reloaded.HexSearchMatchCase);
			Assert.True(reloaded.HexSearchBigEndian);
			Assert.Equal(nameof(HexDataKind.Utf16String), reloaded.HexSearchDataKind);
			var clone = reloaded.Clone();
			Assert.Equal(reloaded.HexSearchString, clone.HexSearchString);
			Assert.Equal(reloaded.HexSearchDataKind, clone.HexSearchDataKind);
			reloaded.HexSearchDataKind = "bogus-kind";
			reloaded.Normalize();
			Assert.Equal(nameof(HexDataKind.Bytes), reloaded.HexSearchDataKind);
			reloaded.HexSearchString = null!;
			reloaded.HexReplaceString = null!;
			reloaded.Normalize();
			Assert.Equal("", reloaded.HexSearchString);
			Assert.Equal("", reloaded.HexReplaceString);
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
		}
	}

	[AvaloniaFact]
	public void HexView_SearchReplace_SupportsAllDataKindsAndNonOverlappingReplaceAll()
	{
		byte[] utf8 = Encoding.UTF8.GetBytes("HeLLo");
		byte[] utf16Le = Encoding.Unicode.GetBytes("Hi");
		byte[] utf16Be = Encoding.BigEndianUnicode.GetBytes("Hi");
		var bytes = new List<byte>();
		bytes.AddRange(new byte[] { 0x4A, 0x5B, 0x00, 0x00 }); // 0: wildcard target 4? 5?
		bytes.AddRange(new byte[] { 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA }); // 4: overlapping AA AA targets
		bytes.AddRange(utf8); // 12
		bytes.AddRange(utf16Le); // 17
		bytes.AddRange(utf16Be); // 21
		bytes.AddRange(new byte[] { 0x34, 0x12, 0x12, 0x34, 0x78, 0x56, 0xBC, 0x9A }); // 25: numbers
		bytes.AddRange(new byte[] { 0x4A, 0x5B }); // 33: second wildcard target
		var searchDoc = HexDocument.FromBytes(bytes.ToArray(), "search.bin");
		var view = new HexView { Document = searchDoc };
		try {

		// Bytes wildcard search.
		Assert.Equal(0, view.FindNext(HexDataKind.Bytes, "4? 5?", false, false, forward: true));
		Assert.Equal(2, view.SearchMatchCount);
		Assert.Equal(33, view.FindNext(HexDataKind.Bytes, "4? 5?", false, false, forward: true));
		Assert.Equal(0, view.FindNext(HexDataKind.Bytes, "4? 5?", false, false, forward: false));

		// UTF-8 case-insensitive and case-sensitive.
		Assert.Equal(12, view.FindNext(HexDataKind.Utf8String, "hello", false, false, forward: true));
		Assert.Equal(-1, view.FindNext(HexDataKind.Utf8String, "hello", true, false, forward: true));
		Assert.Equal(12, view.FindNext(HexDataKind.Utf8String, "HeLLo", true, false, forward: true));

		// UTF-16 LE/BE.
		Assert.Equal(17, view.FindNext(HexDataKind.Utf16String, "hi", false, false, forward: true));
		Assert.Equal(21, view.FindNext(HexDataKind.Utf16String, "hi", false, true, forward: true));

		// Numeric little/big endian.
		Assert.Equal(25, view.FindNext(HexDataKind.UInt16, "0x1234", false, false, forward: true));
		Assert.Equal(27, view.FindNext(HexDataKind.UInt16, "0x1234", false, true, forward: true));
		Assert.Equal(29, view.FindNext(HexDataKind.Int16, "0x5678", false, false, forward: true));

		// Replace next adapts replace length to the match length.
		Assert.True(view.TrySetSearch(HexDataKind.Bytes, "4A 5B", false, false, out var error), error);
		view.SelectRange(0, 2);
		long replacedOffset = view.ReplaceNext(HexDataKind.Bytes, "4A 5B", "CC", false, false, out bool replaced, out error);
		Assert.Null(error);
		Assert.True(replaced);
		Assert.Equal(0, replacedOffset);
		Assert.Equal(new byte[] { 0xCC, 0x00 }, view.Document!.Bytes.Take(2).ToArray());
		Assert.True(view.HasSelection);
		Assert.Equal(33, view.ActiveSearchOffset);

		// Replace all is non-overlapping and preserves byte lengths.
		int count = view.ReplaceAll(HexDataKind.Bytes, "AA AA", "11 22", false, false, out error);
		Assert.Null(error);
		Assert.Equal(4, count);
		Assert.Equal(new byte[] { 0x11, 0x22, 0x11, 0x22, 0x11, 0x22, 0x11, 0x22 }, view.Document.Bytes.Skip(4).Take(8).ToArray());

		// Find next selected uses the selected bytes / text.
		var doc2 = HexDocument.FromBytes(Encoding.UTF8.GetBytes("alpha beta alpha"), "selected.bin");
		var view2 = new HexView { Document = doc2 };
		try
		{
			Assert.True(view2.TrySetSearch(HexDataKind.Utf8String, "alpha", false, false, out _));
			view2.SelectRange(0, 5);
			Assert.Equal(11, view2.FindNextSelected(forward: true));
			Assert.Equal(0, view2.FindNextSelected(forward: false));
		}
		finally
		{
			doc2.Dispose();
		}
		}
		finally { searchDoc.Dispose(); }
	}

	[AvaloniaFact]
	public async Task HexSearchUi_UsesDataKindsOptionsReplaceAndPersistsSettings()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-hex-search-ui-" + Guid.NewGuid().ToString("N"));
		string sample = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
		try
		{
			ThemeManager.Apply(ThemeKind.Dark);
			var settings = new SettingsService(profile);
			settings.Load();
			var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
			var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
			window.Show();
			try
			{
				Assert.True(await vm.OpenAssemblyAsync(sample, showErrors: false));
				var assembly = vm.Workspace.Assemblies.Single();
				var doc = await vm.OpenHexAsync(assembly);
				Assert.NotNull(doc);
				Dispatcher.UIThread.RunJobs();
				var view = window.GetVisualDescendants().OfType<CodeDocumentView>().First(v => ReferenceEquals(v.DataContext, doc));
				var searchBox = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "HexSearchBox");
				var replaceBox = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "HexReplaceBox");
				var kindCombo = view.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "HexDataKindCombo");
				var matchCase = view.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "HexMatchCaseCheck");
				var bigEndian = view.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "HexBigEndianCheck");
				Assert.Equal(13, kindCombo.ItemCount);
				Assert.Equal(0, kindCombo.SelectedIndex);

				// MZ header as hex bytes with wildcard.
				searchBox.Text = "4D 5?";
				kindCombo.SelectedIndex = HexSearchCatalog.IndexOf(HexDataKind.Bytes);
				Dispatcher.UIThread.RunJobs();
				view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "HexSearchNextButton")
					.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
				Dispatcher.UIThread.RunJobs();
				Assert.True(doc!.HexDocument!.Length > 2);
				Assert.Equal(0x4D, doc.HexDocument.ReadByte(0));
				Assert.Equal(0x5A, doc.HexDocument.ReadByte(1));
				// Search selected the first wildcard match (offset 0, length 2).
				var hexView = view.GetVisualDescendants().OfType<HexView>().First(h => ReferenceEquals(h.Document, doc.HexDocument));
				Assert.True(hexView.HasSelection);
				Assert.Equal(0, hexView.SelectionStartOffset);
				Assert.Equal(2, hexView.SelectionLength);
				Assert.Equal(1, hexView.ActiveSearchMatchNumber);

				// Invalid hex pattern produces an error and does not throw.
				searchBox.Text = "ZZ";
				view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "HexSearchNextButton")
					.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(Localization.T("Invalid value"), vm.HexSearchStatus);

				// Replace row toggle and replace all for a byte pattern.
				var toggle = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "HexToggleReplaceButton");
				toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
				Dispatcher.UIThread.RunJobs();
				Assert.True(vm.HexSearchReplaceMode);
				byte[] original = (byte[])doc.HexDocument.Bytes.Clone();
				searchBox.Text = "4D 5A";
				replaceBox.Text = "5A 4D";
				view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "HexReplaceAllButton")
					.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(0x5A, doc.HexDocument.ReadByte(0));
				Assert.Equal(0x4D, doc.HexDocument.ReadByte(1));
				Assert.NotEqual(original, doc.HexDocument.Bytes);

				// UTF-8 case sensitivity and big endian persisted through ViewModel options.
				kindCombo.SelectedIndex = HexSearchCatalog.IndexOf(HexDataKind.Utf8String);
				matchCase.IsChecked = true;
				bigEndian.IsChecked = true;
				searchBox.Text = "UTF8 Test";
				replaceBox.Text = "Replace Value";
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(HexDataKind.Utf8String, vm.HexSearchDataKind);
				Assert.True(vm.HexSearchMatchCase);
				Assert.True(vm.HexSearchBigEndian);
				Assert.Equal("UTF8 Test", vm.HexSearchString);
				Assert.Equal("Replace Value", vm.HexReplaceString);
				vm.SaveSettings();
				var reloaded = new SettingsService(profile).Load();
				Assert.Equal("UTF8 Test", reloaded.HexSearchString);
				Assert.Equal("Replace Value", reloaded.HexReplaceString);
				Assert.True(reloaded.HexSearchMatchCase);
				Assert.True(reloaded.HexSearchBigEndian);
				Assert.Equal(HexDataKind.Utf8String.ToString(), reloaded.HexSearchDataKind);
			}
			finally
			{
				try { window.Close(); } catch { }
				Dispatcher.UIThread.RunJobs();
				try { vm.Workspace.Dispose(); } catch { }
			}
		}
		finally
		{
			try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
		}
	}
}
