using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.BamlDecompiler;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SettingsParityP1Tests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public TestSession(double width = 1360, double height = 860)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-p1-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow
			{
				DataContext = Vm,
				Width = width,
				Height = height,
			};
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(ProfileDirectory))
					Directory.Delete(ProfileDirectory, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		var path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static async Task<LoadedAssembly> LoadSampleAsync(MainWindowViewModel vm)
	{
		Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
		return vm.Workspace.Assemblies.Single();
	}

	private static T? FindNamed<T>(Visual root, string name) where T : Control =>
		root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

	private static CheckBox FindCheckBox(Visual root, string content) =>
		root.GetVisualDescendants().OfType<CheckBox>().First(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

	private static bool HasCheckBox(Visual root, string content) =>
		root.GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

	private static void ClickButton(Window window, string content)
	{
		var button = window.GetVisualDescendants().OfType<Button>()
			.First(b => string.Equals(b.Content as string, content, StringComparison.Ordinal));
		button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
		Dispatcher.UIThread.RunJobs();
	}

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
		while ((value & ~0x7F) != 0)
		{
			value >>= 7;
			size++;
		}
		return size;
	}

	private static void Write7Bit(BinaryWriter bw, int value)
	{
		uint v = unchecked((uint)value);
		while (v >= 0x80)
		{
			bw.Write((byte)(v | 0x80));
			v >>= 7;
		}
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

	private static byte[] BuildLegacyBaml()
	{
		const string presentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		using var ms = new MemoryStream();
		ms.Write(BuildHeader());
		FixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		SizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write("TestAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"); });
		SizedRecord(ms, 0x1b, bw => { bw.Write(presentationNs); bw.Write("System.Windows.Controls"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write("System.Windows.Controls.TextBlock"); });
		SizedRecord(ms, 0x1f, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Text"); });
		SizedRecord(ms, 0x1f, bw => { bw.Write((ushort)1); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Click"); });
		SizedRecord(ms, 0x20, bw => { bw.Write((ushort)0); bw.Write("xml-stylesheet"); });
		SizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write(presentationNs); bw.Write((ushort)0); });
		FixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		SizedRecord(ms, 0x17, bw => bw.Write("hello comment"));
		SizedRecord(ms, 0x16, bw => { bw.Write("type='text/xsl' href='a.xsl'"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x15, bw => { bw.Write((ushort)0); bw.Write("XmlAttrValue"); bw.Write((ushort)0); });
		SizedRecord(ms, 0x13, bw => { bw.Write((ushort)1); bw.Write("OnClick"); });
		SizedRecord(ms, 0x18, bw => { bw.Write("def tag value"); bw.Write((ushort)0); });
		FixedRecord(ms, 0x1a);
		SizedRecord(ms, 0x10, bw => bw.Write("Element text"));
		FixedRecord(ms, 0x39);
		FixedRecord(ms, 0x04);
		FixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	[Fact]
	public void SettingsService_PersistsNormalizesAndDeepCopiesAllParitySettings()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-p1-model-" + Guid.NewGuid().ToString("N"));
		try
		{
			var service = new SettingsService(dir);
			var defaults = service.Load();
			Assert.True(defaults.RestoreLastAssemblyOnStartup);
			Assert.True(defaults.RestoreTabsOnStartup);
			Assert.True(defaults.DecompileFullType);
			Assert.Equal("HH:mm:ss.fff", defaults.OutputTimestampFormat);
			Assert.True(defaults.CSharpDeconstruction);
			Assert.True(defaults.ILShowXmlDocumentation);
			Assert.True(defaults.ILShowInstructionBytes);
			Assert.False(defaults.ILShowOpCodeComments);
			Assert.False(defaults.ILSortMembers);
			Assert.True(defaults.ILShowLineNumbersAndFilenames);
			Assert.False(defaults.ILHexadecimalNumbers);
			Assert.True(defaults.BamlAutoDecompileResources);
			Assert.True(defaults.BamlOneAttributePerLine);
			Assert.True(defaults.BamlUseTabs);
			Assert.False(defaults.BamlDisassembleBaml);
			Assert.True(defaults.BamlEmitErrorComments);
			Assert.True(defaults.TextViewerMouseWheelZoom);
			Assert.True(defaults.TextViewerWordWrap);
			Assert.True(defaults.ReplLineNumbers);
			Assert.True(defaults.ReplHighlightCurrentLine);
			Assert.Equal(4, defaults.ReplTabSize);
			Assert.Equal("", defaults.SettingsLastPageKey);
			Assert.Equal(AppSettings.DefaultEditorFontFamily, defaults.EditorFontFamily);
			Assert.Equal(13.5, defaults.FontSize);
			Assert.True(defaults.CodeEditorWordWrap);
			Assert.False(defaults.CodeEditorConvertTabsToSpaces);
			Assert.True(defaults.CodeEditorEnableHyperlinks);

			var rich = new AppSettings
			{
				Theme = "Light",
				Language = "IL",
				RestoreLastAssemblyOnStartup = false,
				RestoreTabsOnStartup = false,
				DecompileFullType = false,
				SettingsLastPageKey = "  debugger.general  ",
				SavedAssemblies = new List<string> { SampleAssemblyPath },
				SavedTabs = new List<SavedTab>
				{
					new() { AssemblyPath = SampleAssemblyPath, NodeToken = 0x02000007, NodeFullName = "DnSpy.SampleLibrary.TaskBoard", NodeKind = "Type", DocumentKind = "CSharp", Language = "CSharp" },
				},
				FontSize = 150,
				OutputFontSize = 14.5,
				CSharpDeconstruction = false,
				ILShowXmlDocumentation = false,
				ILShowInstructionBytes = false,
				ILShowOpCodeComments = true,
				ILSortMembers = true,
				ILShowLineNumbersAndFilenames = false,
				ILHexadecimalNumbers = true,
				ILShowMetadataTokens = false,
				ILShowTokenAndRvaComments = false,
				ILShowRawRVAOffsetAndBytes = true,
				TextViewerTabSize = 32,
				TextViewerMouseWheelZoom = false,
				TextViewerWordWrap = false,
				CodeEditorTabSize = 48,
				CodeEditorIndentationSize = 12,
				CodeEditorFontSize = 150,
				OutputShowTimestamps = false,
				OutputTimestampFormat = "yyyy-MM-dd HH:mm:ss.fff",
				OutputWordWrap = false,
				BamlOneAttributePerLine = false,
				BamlUseTabs = false,
				BamlDisassembleBaml = true,
				BamlEmitErrorComments = false,
				ReplLineNumbers = false,
				ReplHighlightCurrentLine = false,
				ReplTabSize = 8,
				ReplWordWrap = true,
				DebuggerUseHexadecimal = false,
				DebuggerUseDigitSeparators = true,
				DebuggerSyntaxHighlight = false,
				DebuggerAutoOpenLocalsWindow = false,
				DebuggerFullString = true,
				DebuggerUseMemoryModules = true,
				DebuggerPropertyEvalAndFunctionCalls = false,
				DebuggerUseStringConversionFunction = false,
				DebuggerPreventManagedDebuggerDetection = false,
				DebuggerAntiIsDebuggerPresent = false,
				DebuggerAntiCheckRemoteDebuggerPresent = false,
				DebuggerAntiNtRaiseHardError = true,
				DebuggerAntiCloseHandle = false,
				DebuggerIgnoreBreakInstructions = true,
				DebuggerBreakAllProcesses = false,
				DebuggerEnableManagedDebuggingAssistants = false,
				DebuggerEnableJustMyCodeDebugging = true,
				DebuggerStepOverCodeInSystemModules = true,
				DebuggerOnlyStepIntoCodeInPrimaryModule = true,
				DebuggerShowRawStructureOfObjects = true,
				DebuggerSuppressJITOptimizationSystemModules = false,
				DebuggerSuppressJITOptimizationProgramModules = false,
				DebuggerFocusActiveProcess = false,
				DebuggerFocusDebuggerWhenProcessBreaks = false,
				DebuggerShowReturnValues = false,
				DebuggerRedirectGuiConsoleOutput = false,
				DebuggerAsyncDebugging = false,
				DebuggerStepOverPropertiesAndOperators = false,
				DebuggerIgnoreUnhandledExceptions = true,
				DebuggerHighlightChangedVariables = false,
				DebuggerSortParameters = true,
				DebuggerSortLocals = true,
				DebuggerGroupParametersAndLocalsTogether = true,
				DebuggerShowCompilerGeneratedVariables = true,
				DebuggerShowDecompilerGeneratedVariables = false,
				DebuggerShowOnlyPublicMembers = true,
				DebuggerShowRawLocals = true,
				DebuggerHideCompilerGeneratedMembers = false,
				DebuggerRespectHideMemberAttributes = false,
				DebuggerHideDeprecatedError = true,
			};
			service.Current.CopyFrom(rich);
			service.Save();
			var reloaded = new SettingsService(dir).Load();
			Assert.False(reloaded.RestoreLastAssemblyOnStartup);
			Assert.False(reloaded.RestoreTabsOnStartup);
			Assert.False(reloaded.DecompileFullType);
			Assert.Equal("debugger.general", reloaded.SettingsLastPageKey);
			Assert.Equal(SampleAssemblyPath, Assert.Single(reloaded.SavedAssemblies));
			var tab = Assert.Single(reloaded.SavedTabs);
			Assert.Equal("DnSpy.SampleLibrary.TaskBoard", tab.NodeFullName);
			Assert.Equal(0x02000007, tab.NodeToken);
			Assert.Equal(150, reloaded.FontSize);
			Assert.Equal(14.5, reloaded.OutputFontSize);
			Assert.False(reloaded.CSharpDeconstruction);
			Assert.False(reloaded.ILShowXmlDocumentation);
			Assert.False(reloaded.ILShowInstructionBytes);
			Assert.True(reloaded.ILShowOpCodeComments);
			Assert.True(reloaded.ILSortMembers);
			Assert.False(reloaded.ILShowLineNumbersAndFilenames);
			Assert.True(reloaded.ILHexadecimalNumbers);
			Assert.Equal(32, reloaded.TextViewerTabSize);
			Assert.False(reloaded.TextViewerMouseWheelZoom);
			Assert.False(reloaded.TextViewerWordWrap);
			Assert.Equal(48, reloaded.CodeEditorTabSize);
			Assert.Equal(12, reloaded.CodeEditorIndentationSize);
			Assert.Equal(150, reloaded.CodeEditorFontSize);
			Assert.Equal("yyyy-MM-dd HH:mm:ss.fff", reloaded.OutputTimestampFormat);
			Assert.False(reloaded.OutputWordWrap);
			Assert.False(reloaded.BamlOneAttributePerLine);
			Assert.False(reloaded.BamlUseTabs);
			Assert.True(reloaded.BamlDisassembleBaml);
			Assert.False(reloaded.BamlEmitErrorComments);
			Assert.False(reloaded.ReplLineNumbers);
			Assert.False(reloaded.ReplHighlightCurrentLine);
			Assert.Equal(8, reloaded.ReplTabSize);
			Assert.True(reloaded.ReplWordWrap);

			// Every baseline debugger key maps to a persisted AppSettings property.
			var keys = typeof(DebuggerSettingsKeys)
				.GetFields(BindingFlags.Public | BindingFlags.Static)
				.Where(f => f.FieldType == typeof(string))
				.Select(f => (string)f.GetValue(null)!)
				.ToArray();
			Assert.Equal(49, keys.Length);
			foreach (var key in keys)
				Assert.NotNull(typeof(AppSettings).GetProperty(key));
			Assert.False(reloaded.DebuggerUseHexadecimal);
			Assert.True(reloaded.DebuggerUseDigitSeparators);
			Assert.True(reloaded.DebuggerSortLocals);
			Assert.True(reloaded.DebuggerEnableJustMyCodeDebugging);
			Assert.False(reloaded.DebuggerHideCompilerGeneratedMembers);
			Assert.True(reloaded.DebuggerHideDeprecatedError);

			// Normalize clamps numeric ranges and repairs strings/format specifiers.
			var invalid = new AppSettings
			{
				FontSize = 999,
				OutputFontSize = 0,
				CodeEditorFontSize = 999,
				CodeEditorTabSize = 999,
				CodeEditorIndentationSize = 999,
				TextViewerTabSize = 999,
				TextViewerZoom = 999,
				ReplTabSize = 0,
				ReplFontSize = 0,
				OutputTimestampFormat = "",
				SettingsLastPageKey = "  baml.general  ",
				SavedTabs = new List<SavedTab> { null!, new SavedTab { AssemblyPath = " " }, new SavedTab { AssemblyPath = SampleAssemblyPath } },
				SavedTabGroups = new List<SavedTabGroup> { null!, new SavedTabGroup { Orientation = "Vertical", Sizes = new List<double> { 1, 2 } } },
				ToolWindows = new List<SavedToolWindowState> { null!, new SavedToolWindowState { Id = "output", Side = "Bottom", Visible = true, Size = 180 } },
			};
			invalid.Normalize();
			Assert.Equal(200, invalid.FontSize);
			Assert.Equal(1, invalid.OutputFontSize);
			Assert.Equal(200, invalid.CodeEditorFontSize);
			Assert.Equal(60, invalid.CodeEditorTabSize);
			Assert.Equal(16, invalid.CodeEditorIndentationSize);
			Assert.Equal(60, invalid.TextViewerTabSize);
			Assert.Equal(400, invalid.TextViewerZoom);
			Assert.Equal(1, invalid.ReplTabSize);
			Assert.Equal(1, invalid.ReplFontSize);
			Assert.Equal("HH:mm:ss", invalid.OutputTimestampFormat);
			Assert.Equal("baml.general", invalid.SettingsLastPageKey);
			Assert.Single(invalid.SavedTabs);
			Assert.Single(invalid.SavedTabGroups);
			Assert.Equal("Vertical", invalid.SavedTabGroups[0].Orientation);
			Assert.Single(invalid.ToolWindows);
			Assert.Equal("output", invalid.ToolWindows[0].Id);

			// CopyFrom deep-copies lists.
			var copySource = new AppSettings
			{
				SavedAssemblies = new List<string> { "a.dll" },
				SavedTabs = new List<SavedTab> { new() { AssemblyPath = "a.dll", NodeFullName = "A" } },
			};
			var copied = new AppSettings();
			copied.CopyFrom(copySource);
			copySource.SavedAssemblies.Add("b.dll");
			copySource.SavedTabs[0].NodeFullName = "Changed";
			Assert.Equal(new[] { "a.dll" }, copied.SavedAssemblies);
			Assert.Equal("A", copied.SavedTabs[0].NodeFullName);

			// Legacy profile without the new properties gets baseline defaults.
			var legacyDir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-p1-legacy-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(legacyDir);
			try
			{
				File.WriteAllText(Path.Combine(legacyDir, "settings.json"),
					"{ \"Theme\": \"Light\", \"ShowLineNumbers\": false, \"FontSize\": 15.0, \"ShowXmlDocumentation\": false }");
				var legacy = new SettingsService(legacyDir).Load();
				Assert.True(legacy.RestoreLastAssemblyOnStartup);
				Assert.True(legacy.RestoreTabsOnStartup);
				Assert.True(legacy.DecompileFullType);
				Assert.Equal("HH:mm:ss.fff", legacy.OutputTimestampFormat);
				Assert.True(legacy.ILShowInstructionBytes);
				Assert.True(legacy.ILShowLineNumbersAndFilenames);
				Assert.True(legacy.BamlOneAttributePerLine);
				Assert.True(legacy.BamlUseTabs);
				Assert.False(legacy.CodeEditorShowLineNumbers);
				Assert.Equal(15.0, legacy.FontSize);
			}
			finally
			{
				try { Directory.Delete(legacyDir, recursive: true); } catch { }
			}
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	[AvaloniaFact]
	public async Task SettingsDialog_SearchFiltersHighlightsFocusesAndRemembersLastPage()
	{
		using var session = new TestSession();
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			var saveButton = FindNamed<Button>(dialog, "SaveButton")!;
			Assert.Equal("OK", saveButton.Content as string);
			Assert.True(saveButton.IsDefault);
			var cancelButton = FindNamed<Button>(dialog, "CancelButton")!;
			Assert.Equal("Cancel", cancelButton.Content as string);
			Assert.Equal("Options", dialog.Title);
			Assert.Contains("codeeditor.tabs", dialog.PageKeys);
			Assert.Contains("textviewer.tabs", dialog.PageKeys);
			Assert.Contains("debugger.general", dialog.PageKeys);
			Assert.Contains("baml.general", dialog.PageKeys);

			// Filtering by title/keyword/description.
			dialog.SetSearchQuery("opcode");
			ForceRender(dialog);
			Assert.Contains("decompiler.il", dialog.FilteredPageKeys);
			Assert.DoesNotContain("environment.general", dialog.FilteredPageKeys);
			Assert.False(dialog.IsSearchEmptyStateVisible);
			var environmentGroup = dialog.Categories.First(c => c.Title == "Environment");
			var decompilerGroup = dialog.Categories.First(c => c.Title == "Decompiler");
			Assert.False(environmentGroup.IsVisible);
			Assert.True(decompilerGroup.IsVisible);
			Assert.Contains(dialog.Categories.SelectMany(FlattenNodes), n => n.PageKey == "decompiler.il" && n.IsSearchMatch);
			var categoryTree = FindNamed<TreeView>(dialog, "CategoryTree")!;
			var visibleTreeItems = categoryTree.GetVisualDescendants().OfType<TreeViewItem>().ToList();
			Assert.Contains(visibleTreeItems, item => !item.IsVisible);
			Assert.Contains(visibleTreeItems, item => item.IsVisible);

			// Matched pages/terms are highlighted in the tree.
			ForceRender(dialog);
			var highlights = dialog.GetVisualDescendants().OfType<SettingsHighlightTextBlock>().ToList();
			Assert.NotEmpty(highlights);
			Assert.Contains(highlights, tb => tb.FullText == "IL" && tb.IsMatched);
			dialog.SetSearchQuery("gen");
			ForceRender(dialog);
			highlights = dialog.GetVisualDescendants().OfType<SettingsHighlightTextBlock>().ToList();
			Assert.Contains(highlights, tb => tb.Inlines is { Count: > 1 } && tb.Inlines.OfType<Run>().Any(r => r.FontWeight == FontWeight.SemiBold));
			dialog.SetSearchQuery("opcode");
			ForceRender(dialog);

			// Multiple terms are ANDed.
			dialog.SetSearchQuery("tokens rvas");
			Assert.Contains("decompiler.il", dialog.FilteredPageKeys);
			Assert.Contains("decompiler.csharp", dialog.FilteredPageKeys);
			Assert.DoesNotContain("environment.general", dialog.FilteredPageKeys);

			// Empty state.
			dialog.SetSearchQuery("zzzz-no-such-option");
			ForceRender(dialog);
			Assert.True(dialog.IsSearchEmptyStateVisible);
			Assert.Empty(dialog.FilteredPageKeys);
			Assert.True(FindNamed<StackPanel>(dialog, "SearchEmptyState")!.IsVisible);

			// Clearing restores all pages/groups.
			dialog.SetSearchQuery("");
			ForceRender(dialog);
			Assert.False(dialog.IsSearchEmptyStateVisible);
			Assert.Equal(dialog.PageKeys.Count, dialog.FilteredPageKeys.Count);
			Assert.All(dialog.Categories.SelectMany(FlattenNodes), n => Assert.True(n.IsVisible));

			// Ctrl+F and Ctrl+E focus the search box.
			dialog.SetSearchQuery("debug");
			dialog.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.None, null);
			Dispatcher.UIThread.RunJobs();
			var searchBox = FindNamed<TextBox>(dialog, "SearchBox")!;
			Assert.True(searchBox.IsFocused, "Ctrl+F should focus the Options search box.");
			dialog.SelectCategoryByKey("environment.general");
			dialog.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.None, null);
			Dispatcher.UIThread.RunJobs();
			Assert.True(searchBox.IsFocused, "Ctrl+E should focus the Options search box.");
			dialog.SetSearchQuery("");

			// Legacy indices still map to the same pages.
			dialog.SelectCategory(0);
			Assert.Equal("environment.general", dialog.CurrentPageKey);
			dialog.SelectCategory(1);
			Assert.Equal("codeeditor.general", dialog.CurrentPageKey);
			dialog.SelectCategory(2);
			Assert.Equal("decompiler.csharp", dialog.CurrentPageKey);
			dialog.SelectCategory(3);
			Assert.Equal("extensions", dialog.CurrentPageKey);
			dialog.SelectCategory(4);
			Assert.Equal("about", dialog.CurrentPageKey);

			// Remember the last selected page on OK.
			Assert.True(dialog.SelectCategoryByKey("debugger.general"));
			Assert.True(dialog.SaveSettings());
			Assert.Equal("debugger.general", session.Vm.Settings.SettingsLastPageKey);

			var reopened = new SettingsDialog(session.Vm);
			reopened.Show();
			ForceRender(reopened);
			Assert.Equal("debugger.general", reopened.CurrentPageKey);
			// Remember the last selected page on Cancel too.
			Assert.True(reopened.SelectCategoryByKey("baml.general"));
			ClickButton(reopened, "Cancel");
			Assert.Equal("baml.general", session.Vm.Settings.SettingsLastPageKey);
			var third = new SettingsDialog(session.Vm);
			Assert.Equal("baml.general", third.CurrentPageKey);
			third.Close();
			Dispatcher.UIThread.RunJobs();

			// Enter activates OK (default) and Esc activates Cancel (cancel).
			var enterDialog = new SettingsDialog(session.Vm);
			enterDialog.Show();
			ForceRender(enterDialog);
			enterDialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
			Dispatcher.UIThread.RunJobs();
			Assert.False(enterDialog.IsVisible, "Enter should accept the dialog via the default OK button.");

			var escDialog = new SettingsDialog(session.Vm);
			escDialog.Show();
			ForceRender(escDialog);
			escDialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
			Dispatcher.UIThread.RunJobs();
			Assert.False(escDialog.IsVisible, "Esc should cancel the dialog via the cancel button.");
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
		await Task.CompletedTask;
	}

	private static IEnumerable<SettingsCategoryNode> FlattenNodes(SettingsCategoryNode node)
	{
		yield return node;
		foreach (var child in node.Children)
		{
			foreach (var item in FlattenNodes(child))
				yield return item;
		}
	}

	[AvaloniaFact]
	public async Task SettingsDialog_NewPagesAndControls_UpdateWorkingSettings_AndRender()
	{
		using var session = new TestSession();
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			// Environment > General baseline options.
			Assert.True(dialog.SelectCategoryByKey("environment.general"));
			ForceRender(dialog);
			var restoreAssemblies = dialog.FindControl<ScrollViewer>("PageEnvironmentGeneral")!;
			Assert.True(HasCheckBox(restoreAssemblies, "Restore assemblies on startup"));
			Assert.True(HasCheckBox(restoreAssemblies, "Restore tabs at startup"));
			Assert.True(HasCheckBox(restoreAssemblies, "Decompile a member's enclosing class instead of the class member"));
			var restoreTabsBox = FindCheckBox(restoreAssemblies, "Restore tabs at startup");
			Assert.True(restoreTabsBox.IsEnabled);
			var restoreAssembliesBox = FindNamed<CheckBox>(dialog, "RestoreAssembliesCheckBox")!;
			restoreAssembliesBox.IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.RestoreLastAssemblyOnStartup);
			Assert.False(restoreTabsBox.IsEnabled);
			restoreAssembliesBox.IsChecked = true;
			Dispatcher.UIThread.RunJobs();
			Assert.True(restoreTabsBox.IsEnabled);

			// Environment > Fonts category selector, presets 6..24 and custom 1..200 range.
			Assert.True(dialog.SelectCategoryByKey("environment.fonts"));
			ForceRender(dialog);
			var fontCategory = FindNamed<ComboBox>(dialog, "FontCategoryCombo")!;
			Assert.Equal(4, fontCategory.ItemCount);
			var fontSizeCombo = FindNamed<ComboBox>(dialog, "FontSizeCombo")!;
			var presetTexts = fontSizeCombo.Items.OfType<string>().ToList();
			Assert.Contains("6", presetTexts);
			Assert.Contains("24", presetTexts);
			Assert.Contains("16", presetTexts);
			var fontSizeBox = FindNamed<NumericUpDown>(dialog, "FontSizeBox")!;
			Assert.Equal(1m, fontSizeBox.Minimum);
			Assert.Equal(200m, fontSizeBox.Maximum);
			fontSizeBox.Value = 150;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(150, dialog.WorkingSettings.FontSize);
			fontCategory.SelectedIndex = 1;
			ForceRender(dialog);
			var outputPanel = FindNamed<StackPanel>(dialog, "OutputFontPanel")!;
			Assert.True(outputPanel.IsVisible);
			Assert.False(FindNamed<StackPanel>(dialog, "TextEditorFontPanel")!.IsVisible);
			fontCategory.SelectedIndex = 0;
			ForceRender(dialog);

			// Decompiler C# modern options.
			Assert.True(dialog.SelectCategoryByKey("decompiler.csharp"));
			ForceRender(dialog);
			var csharpPage = dialog.FindControl<ScrollViewer>("PageDecompilerCSharp")!;
			Assert.True(HasCheckBox(csharpPage, "Show tokens, RVAs and file offsets"));
			Assert.True(HasCheckBox(csharpPage, "Deconstruction syntax"));
			var deconstruction = FindCheckBox(csharpPage, "Deconstruction syntax");
			deconstruction.IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.CSharpDeconstruction);

			// Decompiler IL baseline options.
			Assert.True(dialog.SelectCategoryByKey("decompiler.il"));
			ForceRender(dialog);
			var ilPage = dialog.FindControl<ScrollViewer>("PageDecompilerIL")!;
			Assert.True(HasCheckBox(ilPage, "Show tokens, RVAs and file offsets"));
			Assert.True(HasCheckBox(ilPage, "Show XML documentation comments"));
			Assert.True(HasCheckBox(ilPage, "Show IL instruction bytes"));
			Assert.True(HasCheckBox(ilPage, "Show IL opcode comments"));
			Assert.True(HasCheckBox(ilPage, "Sort methods, fields, properties, events and types"));
			Assert.True(HasCheckBox(ilPage, "Show line numbers and filenames if available"));
			Assert.True(HasCheckBox(ilPage, "Hexadecimal numbers"));
			FindCheckBox(ilPage, "Show IL opcode comments").IsChecked = true;
			FindCheckBox(ilPage, "Show IL instruction bytes").IsChecked = false;
			FindCheckBox(ilPage, "Show line numbers and filenames if available").IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.True(dialog.WorkingSettings.ILShowOpCodeComments);
			Assert.False(dialog.WorkingSettings.ILShowInstructionBytes);
			Assert.False(dialog.WorkingSettings.ILShowLineNumbersAndFilenames);
			CapturePng(dialog, "settings-p1-decompiler-il");

			// Code Editor structure: General/Tabs/Advanced.
			Assert.True(dialog.SelectCategoryByKey("codeeditor.tabs"));
			ForceRender(dialog);
			var editorTabsPage = dialog.FindControl<ScrollViewer>("PageCodeEditorTabs")!;
			var editorTabSize = editorTabsPage.GetVisualDescendants().OfType<NumericUpDown>().First();
			Assert.Equal(1m, editorTabSize.Minimum);
			Assert.Equal(60m, editorTabSize.Maximum);
			editorTabSize.Value = 40;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(40, dialog.WorkingSettings.CodeEditorTabSize);
			CapturePng(dialog, "settings-p1-codeeditor-tabs");

			// Text Viewer structure: General/Tabs/Advanced.
			Assert.True(dialog.SelectCategoryByKey("textviewer.tabs"));
			ForceRender(dialog);
			var viewerTabsPage = dialog.FindControl<ScrollViewer>("PageTextViewerTabs")!;
			var viewerTabSize = viewerTabsPage.GetVisualDescendants().OfType<NumericUpDown>().First();
			Assert.Equal(60m, viewerTabSize.Maximum);
			viewerTabSize.Value = 32;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(32, dialog.WorkingSettings.TextViewerTabSize);
			Assert.True(dialog.SelectCategoryByKey("textviewer.advanced"));
			ForceRender(dialog);
			var viewerAdvancedPage = dialog.FindControl<ScrollViewer>("PageTextViewerAdvanced")!;
			Assert.True(HasCheckBox(viewerAdvancedPage, "Mouse wheel zoom"));
			FindCheckBox(viewerAdvancedPage, "Mouse wheel zoom").IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.TextViewerMouseWheelZoom);

			// Debugger page exposes all baseline groups/options and updates dependent enables.
			Assert.True(dialog.SelectCategoryByKey("debugger.general"));
			ForceRender(dialog);
			var debuggerPage = dialog.FindControl<ScrollViewer>("PageDebugger")!;
			var debuggerChecks = debuggerPage.GetVisualDescendants().OfType<CheckBox>().ToList();
			Assert.True(debuggerChecks.Count >= 42, $"Expected full baseline debugger page, found {debuggerChecks.Count} checkboxes.");
			foreach (var label in new[]
			{
				"IsDebuggerPresent", "CheckRemoteDebuggerPresent", "System.Diagnostics.Debugger", "NtRaiseHardError", "CloseHandle",
				"Enable property evaluation and other implicit function calls",
				"Call string-conversion function on objects in variable windows",
				"Step over properties and operators", "Ignore Debugger.Break() and break instructions",
				"Debug files loaded from process memory (don't use files on disk)",
				"Break all processes when one process breaks", "Enable async debugging",
				"Focus the debugged process", "Bring dnSpy to the foreground when the process breaks",
				"Redirect GUI console output to the Output window", "Enable Managed Debugging Assistants (MDA)",
				"Enable Just My Code", "Step over code in system modules", "Only step into code in the primary module",
				"Show raw structure of objects in variable windows", "Ignore unhandled exceptions",
				"System modules", "Program modules",
				"Hide compiler-generated members", "Respect HideMember attributes", "Hide deprecated members in variable windows",
				"Sort parameters", "Sort locals", "Group parameters and locals together",
				"Show compiler-generated variables", "Show decompiler-generated variables",
				"Show raw locals", "Show return values", "Highlight changed variables", "Show only public members",
				"Show values in hexadecimal", "Use digit separators", "Enable syntax highlighting",
				"Display full strings (do not truncate)", "Show the Locals window when the debugger starts",
				"Stop at entry by default when launching", "Log debug session output to the Output window",
			})
			{
				Assert.True(HasCheckBox(debuggerPage, label), $"Missing debugger checkbox '{label}'.");
			}
			var jmc = FindNamed<CheckBox>(dialog, "DebuggerJmcCheckBox")!;
			var stepSystem = FindNamed<CheckBox>(dialog, "DebuggerStepOverSystemCheckBox")!;
			Assert.False(stepSystem.IsEnabled);
			jmc.IsChecked = true;
			Dispatcher.UIThread.RunJobs();
			Assert.True(stepSystem.IsEnabled);
			var propEval = FindNamed<CheckBox>(dialog, "DebuggerPropertyEvalCheckBox")!;
			var stringConv = FindNamed<CheckBox>(dialog, "DebuggerStringConversionCheckBox")!;
			// Property evaluation/string-conversion toggles are adapter-dependent and disabled
			// with an explanatory note because netcoredbg has no equivalent launch option.
			Assert.False(propEval.IsEnabled);
			Assert.False(stringConv.IsEnabled);
			Assert.Contains(debuggerPage.GetVisualDescendants().OfType<TextBlock>(),
				tb => (tb.Text ?? "").Contains("not supported by netcoredbg adapter", StringComparison.OrdinalIgnoreCase));
			FindCheckBox(debuggerPage, "Show values in hexadecimal").IsChecked = false;
			FindCheckBox(debuggerPage, "Use digit separators").IsChecked = true;
			FindCheckBox(debuggerPage, "Sort locals").IsChecked = true;
			FindCheckBox(debuggerPage, "Hide compiler-generated members").IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.DebuggerUseHexadecimal);
			Assert.True(dialog.WorkingSettings.DebuggerUseDigitSeparators);
			Assert.True(dialog.WorkingSettings.DebuggerSortLocals);
			Assert.False(dialog.WorkingSettings.DebuggerHideCompilerGeneratedMembers);
			CapturePng(dialog, "settings-p1-debugger");

			// BAML options.
			Assert.True(dialog.SelectCategoryByKey("baml.general"));
			ForceRender(dialog);
			var bamlPage = dialog.FindControl<ScrollViewer>("PageBamlDecompiler")!;
			Assert.True(HasCheckBox(bamlPage, "Show one attribute per line"));
			Assert.True(HasCheckBox(bamlPage, "Use tabs"));
			Assert.True(HasCheckBox(bamlPage, "Disassemble BAML"));
			Assert.True(HasCheckBox(bamlPage, "Emit error comments in XAML"));
			FindCheckBox(bamlPage, "Show one attribute per line").IsChecked = false;
			FindCheckBox(bamlPage, "Use tabs").IsChecked = false;
			FindCheckBox(bamlPage, "Disassemble BAML").IsChecked = true;
			FindCheckBox(bamlPage, "Emit error comments in XAML").IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.BamlOneAttributePerLine);
			Assert.False(dialog.WorkingSettings.BamlUseTabs);
			Assert.True(dialog.WorkingSettings.BamlDisassembleBaml);
			Assert.False(dialog.WorkingSettings.BamlEmitErrorComments);
			CapturePng(dialog, "settings-p1-baml");

			// Save persists everything and maps to the live VM/extension options.
			Assert.True(dialog.SaveSettings());
			Assert.False(session.Vm.Settings.ILShowInstructionBytes);
			Assert.True(session.Vm.Settings.ILShowOpCodeComments);
			Assert.False(session.Vm.Settings.ILShowLineNumbersAndFilenames);
			Assert.False(session.Vm.Settings.CSharpDeconstruction);
			Assert.Equal(150, session.Vm.Settings.FontSize);
			Assert.Equal(40, session.Vm.Settings.CodeEditorTabSize);
			Assert.Equal(32, session.Vm.Settings.TextViewerTabSize);
			Assert.False(session.Vm.Settings.TextViewerMouseWheelZoom);
			Assert.Equal(150, session.Vm.EditorFontSize);
			Assert.Equal(40, session.Vm.CodeEditorTabSize);
			Assert.False(session.Vm.TextViewerMouseWheelZoom);
			var options = session.Vm.BuildDebuggerSettingsOptions();
			Assert.False(options.UseHexadecimal);
			Assert.True(options.UseDigitSeparators);
			Assert.True(options.SortLocals);
			Assert.True(options.EnableJustMyCodeDebugging);
			Assert.False(options.HideCompilerGeneratedMembers);
			var baml = Assert.IsType<BamlDecompilerExtension>(session.Vm.Extensions.Get<IBamlDecompilerExtension>());
			Assert.False(baml.Options.NewLineOnAttributes);
			Assert.False(baml.Options.UseTabs);
			Assert.True(baml.Options.DisassembleBaml);
			Assert.False(baml.Options.EmitErrorComments);
			var persisted = new SettingsService(session.ProfileDirectory).Load();
			Assert.False(persisted.ILShowInstructionBytes);
			Assert.True(persisted.ILShowOpCodeComments);
			Assert.Equal(150, persisted.FontSize);
			Assert.False(persisted.DebuggerUseHexadecimal);
			Assert.True(persisted.DebuggerSortLocals);
			Assert.False(persisted.BamlOneAttributePerLine);
			Assert.True(persisted.BamlDisassembleBaml);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public async Task ApplySettings_MapsDecompilerIlAndTokenOptions_ToDecompileOutput()
	{
		using var session = new TestSession();
		var assembly = await LoadSampleAsync(session.Vm);
		var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methodNode = taskBoard.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
		var prefs = session.Vm.Workspace.Decompiler.Preferences;
		Assert.True(prefs.ShowTokenAndRvaComments);
		Assert.True(prefs.ILShowTokenAndRvaComments);
		Assert.True(prefs.Deconstruction);
		Assert.True(prefs.ILShowInstructionBytes);
		Assert.True(prefs.ILShowLineNumbersAndFilenames);
		Assert.False(prefs.ILShowOpCodeComments);

		// Default IL output includes raw RVA + instruction bytes from the baseline default option.
		var withBytes = session.Vm.Workspace.Decompiler.Decompile(assembly, methodNode.Token, DecompilerLanguage.IL);
		Assert.True(withBytes.Success, withBytes.Error);
		Assert.Contains("/* 0x", withBytes.Text);
		Assert.Contains("// Token: 0x", withBytes.Text);
		// PDB sequence points and filenames are emitted by default (ILShowLineNumbersAndFilenames).
		Assert.Contains("// sequence point:", withBytes.Text);
		Assert.Contains("TaskBoard.cs", withBytes.Text);

		var settings = session.Vm.CreateSettingsSnapshot();
		settings.ILShowInstructionBytes = false;
		settings.ILShowRawRVAOffsetAndBytes = false;
		settings.ILShowOpCodeComments = true;
		settings.ShowTokenAndRvaComments = false;
		settings.ILShowTokenAndRvaComments = false;
		settings.CSharpDeconstruction = false;
		settings.ILShowXmlDocumentation = false;
		settings.ILSortMembers = true;
		settings.ILHexadecimalNumbers = true;
		settings.ILShowLineNumbersAndFilenames = false;
		session.Vm.ApplySettings(settings);
		Assert.False(prefs.ShowTokenAndRvaComments);
		Assert.False(prefs.ILShowTokenAndRvaComments);
		Assert.False(prefs.Deconstruction);
		Assert.False(session.Vm.Workspace.Decompiler.CreateSettings().Deconstruction);
		Assert.False(prefs.ILShowInstructionBytes);
		Assert.True(prefs.ILShowOpCodeComments);
		Assert.False(prefs.ILShowLineNumbersAndFilenames);
		Assert.False(prefs.ILShowXmlDocumentation);
		Assert.True(prefs.ILSortMembers);
		Assert.True(prefs.ILHexadecimalNumbers);

		var withoutBytes = session.Vm.Workspace.Decompiler.Decompile(assembly, methodNode.Token, DecompilerLanguage.IL);
		Assert.True(withoutBytes.Success, withoutBytes.Error);
		Assert.DoesNotContain("/* 0x", withoutBytes.Text);
		Assert.DoesNotContain("// Token: 0x", withoutBytes.Text);
		Assert.DoesNotContain("// sequence point:", withoutBytes.Text);
		Assert.NotEqual(withBytes.Text, withoutBytes.Text);
		// Opcode comments are appended to instruction lines.
		var opcodeLine = withoutBytes.Text.Split('\n').First(l => l.Contains("IL_0000:", StringComparison.Ordinal));
		Assert.Contains("// ", opcodeLine);
		Assert.Contains("IL_0000:", opcodeLine);

		// C# token comments follow the applied setting too.
		var csharpType = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var noTokens = session.Vm.Workspace.Decompiler.Decompile(assembly, csharpType.Token, DecompilerLanguage.CSharp);
		Assert.True(noTokens.Success, noTokens.Error);
		Assert.DoesNotContain("// Token: 0x", noTokens.Text);

		settings.ShowTokenAndRvaComments = true;
		settings.ILShowTokenAndRvaComments = true;
		settings.ILShowInstructionBytes = true;
		settings.ILShowOpCodeComments = false;
		settings.ILShowLineNumbersAndFilenames = true;
		settings.CSharpDeconstruction = true;
		session.Vm.ApplySettings(settings);
		var withComments = session.Vm.Workspace.Decompiler.Decompile(assembly, csharpType.Token, DecompilerLanguage.CSharp);
		Assert.Contains("// Token: 0x", withComments.Text);
		var ilAgain = session.Vm.Workspace.Decompiler.Decompile(assembly, methodNode.Token, DecompilerLanguage.IL);
		Assert.Contains("/* 0x", ilAgain.Text);
		Assert.Contains("// Token: 0x", ilAgain.Text);
		var firstInstruction = ilAgain.Text.Split('\n').First(l => l.Contains("IL_0000:", StringComparison.Ordinal));
		Assert.DoesNotContain("// ", firstInstruction);

		// DecompileFullType resolves member token navigation to the enclosing type; direct tree opening still works.
		var typeDoc = await session.Vm.OpenTokenAsync(assembly, methodNode.Token, DecompilerLanguage.CSharp);
		Assert.NotNull(typeDoc);
		Assert.Contains("TaskBoard.cs", typeDoc!.Title);
		Assert.Contains("class TaskBoard", typeDoc.Text);
		settings.DecompileFullType = false;
		session.Vm.ApplySettings(settings);
		var memberDoc = await session.Vm.OpenTokenAsync(assembly, methodNode.Token, DecompilerLanguage.CSharp);
		Assert.NotNull(memberDoc);
		Assert.Contains("Classify", memberDoc!.Title);
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public async Task ApplySettings_WiresBamlOptions_ToExtensionAndXamlOutput()
	{
		using var session = new TestSession();
		var extension = Assert.IsType<BamlDecompilerExtension>(session.Vm.Extensions.Get<IBamlDecompilerExtension>());
		Assert.True(extension.Options.NewLineOnAttributes);
		Assert.True(extension.Options.UseTabs);
		Assert.False(extension.Options.DisassembleBaml);
		Assert.True(extension.Options.EmitErrorComments);

		var settings = session.Vm.CreateSettingsSnapshot();
		settings.BamlOneAttributePerLine = false;
		settings.BamlUseTabs = false;
		settings.BamlDisassembleBaml = true;
		settings.BamlEmitErrorComments = false;
		session.Vm.ApplySettings(settings);
		Assert.False(extension.Options.NewLineOnAttributes);
		Assert.False(extension.Options.UseTabs);
		Assert.True(extension.Options.DisassembleBaml);
		Assert.False(extension.Options.EmitErrorComments);
		var built = session.Vm.BuildBamlDecompilationOptions();
		Assert.False(built.NewLineOnAttributes);
		Assert.False(built.UseTabs);
		Assert.True(built.DisassembleBaml);
		Assert.False(built.EmitErrorComments);

		var bytes = BuildLegacyBaml();
		var disassembly = extension.DecompileBytes(bytes, null);
		Assert.True(disassembly.Success, disassembly.Error);
		Assert.Contains("ElementStart", disassembly.Xaml);
		Assert.Contains("ClrEvent", disassembly.Xaml);

		settings.BamlDisassembleBaml = false;
		settings.BamlOneAttributePerLine = false;
		settings.BamlUseTabs = false;
		session.Vm.ApplySettings(settings);
		var inline = extension.DecompileBytes(bytes, null);
		Assert.True(inline.Success, inline.Error);
		Assert.DoesNotContain("\n\t", inline.Xaml!);
		var rootLine = inline.Xaml!.Split('\n').First(l => l.Contains("<TextBlock", StringComparison.Ordinal));
		Assert.Contains("Text=\"XmlAttrValue\"", rootLine);
		Assert.Contains("Click=\"OnClick\"", rootLine);

		settings.BamlOneAttributePerLine = true;
		settings.BamlUseTabs = true;
		session.Vm.ApplySettings(settings);
		var formatted = extension.DecompileBytes(bytes, null);
		Assert.True(formatted.Success, formatted.Error);
		Assert.Contains("\n\t", formatted.Xaml!);
		var multilineRoot = formatted.Xaml!.Split('\n').First(l => l.Contains("<TextBlock", StringComparison.Ordinal));
		Assert.DoesNotContain("Click=", multilineRoot);
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public async Task DebuggerSettings_RoundTripIntoBuildDebuggerSettingsOptions_AndFormatting()
	{
		using var session = new TestSession();
		Assert.Equal(DebuggerSettingsOptions.Default, session.Vm.BuildDebuggerSettingsOptions());
		Assert.Equal(DebuggerSettingsOptions.Default, session.Vm.DebuggerWindowOptions.Settings);
		Assert.False(session.Vm.DebuggerWindowOptions.StopAtEntryDefault);

		var settings = session.Vm.CreateSettingsSnapshot();
		settings.DebuggerUseHexadecimal = false;
		settings.DebuggerUseDigitSeparators = true;
		settings.DebuggerSyntaxHighlight = false;
		settings.DebuggerAutoOpenLocalsWindow = false;
		settings.DebuggerFullString = true;
		settings.DebuggerUseMemoryModules = true;
		settings.DebuggerPropertyEvalAndFunctionCalls = false;
		settings.DebuggerUseStringConversionFunction = false;
		settings.DebuggerPreventManagedDebuggerDetection = false;
		settings.DebuggerAntiIsDebuggerPresent = false;
		settings.DebuggerAntiCheckRemoteDebuggerPresent = false;
		settings.DebuggerAntiNtRaiseHardError = true;
		settings.DebuggerAntiCloseHandle = false;
		settings.DebuggerIgnoreBreakInstructions = true;
		settings.DebuggerBreakAllProcesses = false;
		settings.DebuggerEnableManagedDebuggingAssistants = false;
		settings.DebuggerEnableJustMyCodeDebugging = true;
		settings.DebuggerStepOverCodeInSystemModules = true;
		settings.DebuggerOnlyStepIntoCodeInPrimaryModule = true;
		settings.DebuggerShowRawStructureOfObjects = true;
		settings.DebuggerSuppressJITOptimizationSystemModules = false;
		settings.DebuggerSuppressJITOptimizationProgramModules = false;
		settings.DebuggerFocusActiveProcess = false;
		settings.DebuggerFocusDebuggerWhenProcessBreaks = false;
		settings.DebuggerShowReturnValues = false;
		settings.DebuggerRedirectGuiConsoleOutput = false;
		settings.DebuggerAsyncDebugging = false;
		settings.DebuggerStepOverPropertiesAndOperators = false;
		settings.DebuggerIgnoreUnhandledExceptions = true;
		settings.DebuggerHighlightChangedVariables = false;
		settings.DebuggerSortParameters = true;
		settings.DebuggerSortLocals = true;
		settings.DebuggerGroupParametersAndLocalsTogether = true;
		settings.DebuggerShowCompilerGeneratedVariables = true;
		settings.DebuggerShowDecompilerGeneratedVariables = false;
		settings.DebuggerShowOnlyPublicMembers = true;
		settings.DebuggerShowRawLocals = true;
		settings.DebuggerHideCompilerGeneratedMembers = false;
		settings.DebuggerRespectHideMemberAttributes = false;
		settings.DebuggerHideDeprecatedError = true;
		settings.DebuggerStopAtEntryDefault = true;
		session.Vm.ApplySettings(settings);

		var expected = new DebuggerSettingsOptions
		{
			UseHexadecimal = false,
			UseDigitSeparators = true,
			SyntaxHighlight = false,
			AutoOpenLocalsWindow = false,
			FullString = true,
			UseMemoryModules = true,
			PropertyEvalAndFunctionCalls = false,
			UseStringConversionFunction = false,
			PreventManagedDebuggerDetection = false,
			AntiIsDebuggerPresent = false,
			AntiCheckRemoteDebuggerPresent = false,
			AntiNtRaiseHardError = true,
			AntiCloseHandle = false,
			IgnoreBreakInstructions = true,
			BreakAllProcesses = false,
			EnableManagedDebuggingAssistants = false,
			EnableJustMyCodeDebugging = true,
			StepOverCodeInSystemModules = true,
			OnlyStepIntoCodeInPrimaryModule = true,
			ShowRawStructureOfObjects = true,
			SuppressJITOptimization_SystemModules = false,
			SuppressJITOptimization_ProgramModules = false,
			FocusActiveProcess = false,
			FocusDebuggerWhenProcessBreaks = false,
			ShowReturnValues = false,
			RedirectGuiConsoleOutput = false,
			AsyncDebugging = false,
			StepOverPropertiesAndOperators = false,
			IgnoreUnhandledExceptions = true,
			HighlightChangedVariables = false,
			SortParameters = true,
			SortLocals = true,
			GroupParametersAndLocalsTogether = true,
			ShowCompilerGeneratedVariables = true,
			ShowDecompilerGeneratedVariables = false,
			ShowOnlyPublicMembers = true,
			ShowRawLocals = true,
			HideCompilerGeneratedMembers = false,
			RespectHideMemberAttributes = false,
			HideDeprecatedError = true,
		};
		var mapped = session.Vm.BuildDebuggerSettingsOptions();
		Assert.Equal(expected, mapped);
		Assert.Equal(expected, session.Vm.DebuggerWindowOptions.Settings);
		Assert.True(session.Vm.DebuggerWindowOptions.StopAtEntryDefault);

		// Value formatting follows the mapped options.
		Assert.Equal("0x0000_0005", DebuggerValueFormatter.FormatValue("5", "int", DebuggerSettingsOptions.Default with { UseDigitSeparators = true }));
		Assert.Equal("5", DebuggerValueFormatter.FormatValue("5", "int", mapped));
		Assert.Equal("1_234_567", DebuggerValueFormatter.FormatValue("1234567", "int", mapped));
		Assert.Equal("0x00000005", DebuggerValueFormatter.FormatValue("5", "int", DebuggerSettingsOptions.Default));

		// The Debugger window view model exposes the active options model for new sessions.
		var debuggerVm = new DebuggerWindowViewModel(session.Vm, null, session.Vm.DebuggerWindowOptions);
		try
		{
			Assert.True(debuggerVm.IsSettingsBehaviorActive);
			Assert.Equal(expected, debuggerVm.Settings);
			Assert.True(debuggerVm.StopAtEntry);
		}
		finally
		{
			debuggerVm.Dispose();
		}
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public async Task ApplySettings_UpdatesTextAndCodeEditorRanges_AndFonts()
	{
		using var session = new TestSession();
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		ForceRender(session.Window);

		var defaults = new AppSettings();
		defaults.Normalize();
		Assert.True(defaults.CodeEditorWordWrap);
		Assert.False(defaults.CodeEditorConvertTabsToSpaces);
		Assert.True(defaults.CodeEditorEnableHyperlinks);
		Assert.Equal(4, defaults.CodeEditorTabSize);
		Assert.Equal(4, defaults.CodeEditorIndentationSize);
		Assert.Equal(4, defaults.TextViewerTabSize);
		Assert.True(defaults.TextViewerWordWrap);
		Assert.True(defaults.TextViewerMouseWheelZoom);
		Assert.Equal(13.5, defaults.FontSize);

		var settings = session.Vm.CreateSettingsSnapshot();
		settings.FontSize = 150;
		settings.OutputFontSize = 18.5;
		settings.CodeEditorTabSize = 40;
		settings.CodeEditorFontSize = 22;
		settings.CodeEditorFontFamily = "Liberation Mono";
		settings.CodeEditorWordWrap = false;
		settings.CodeEditorHighlightCurrentLine = false;
		settings.TextViewerWordWrap = false;
		settings.TextViewerTabSize = 32;
		settings.TextViewerMouseWheelZoom = false;
		settings.OutputTimestampFormat = "HH:mm:ss.fff";
		settings.OutputWordWrap = false;
		session.Vm.ApplySettings(settings);
		Assert.Equal(150, session.Vm.EditorFontSize);
		Assert.Equal(18.5, session.Vm.OutputFontSize);
		Assert.Equal(40, session.Vm.CodeEditorTabSize);
		Assert.Equal(22, session.Vm.CodeEditorFontSize);
		Assert.Equal("Liberation Mono", session.Vm.CodeEditorEffectiveFontFamily);
		Assert.False(session.Vm.CodeEditorWordWrap);
		Assert.Equal(32, session.Vm.TextViewerTabSize);
		Assert.False(session.Vm.TextViewerMouseWheelZoom);
		Assert.False(session.Vm.TextViewerWordWrap);
		Assert.False(doc!.WordWrap);
		ForceRender(session.Window);
		var codeView = session.Window.GetVisualDescendants().OfType<DnSpy.App.Controls.CodeView>().First();
		Assert.Equal(150, codeView.FontSize);
		// CodeView supports the baseline 1..60 tab-size range; the value is persisted in settings/VM.
		Assert.Equal(32, session.Vm.TextViewerTabSize);
		Assert.Equal(32, codeView.TabSize);
		Assert.False(codeView.WordWrap);
		session.Vm.Output.Add("range check entry", OutputLevel.Info);
		Assert.Equal("HH:mm:ss.fff", session.Vm.Output.TimestampFormat);
		Assert.Equal(TextWrapping.NoWrap, session.Vm.Output.TextWrapping);

		// Theme/font preview + cancel reverts and OK persists font settings.
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			Assert.True(dialog.SelectCategoryByKey("environment.fonts"));
			ForceRender(dialog);
			var outputPreset = FindNamed<ComboBox>(dialog, "OutputFontSizeCombo")!;
			Assert.True(outputPreset.ItemCount >= 19);
			var themeCombo = FindNamed<ComboBox>(dialog, "ThemeCombo")!;
			themeCombo.SelectedIndex = 1; // Light
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
			ClickButton(dialog, "Cancel");
			ForceRender(session.Window);
			Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);

			var saveDialog = new SettingsDialog(session.Vm);
			saveDialog.Show();
			ForceRender(saveDialog);
			try
			{
				Assert.True(saveDialog.SelectCategoryByKey("environment.fonts"));
				ForceRender(saveDialog);
				var sizeBox = FindNamed<NumericUpDown>(saveDialog, "FontSizeBox")!;
				sizeBox.Value = 24;
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(24, saveDialog.WorkingSettings.FontSize);
				Assert.True(saveDialog.SaveSettings());
				Assert.Equal(24, session.Vm.EditorFontSize);
				var persisted = new SettingsService(session.ProfileDirectory).Load();
				Assert.Equal(24, persisted.FontSize);
				Assert.Equal(40, persisted.CodeEditorTabSize);
				Assert.Equal(32, persisted.TextViewerTabSize);
				Assert.False(persisted.TextViewerWordWrap);
				Assert.False(persisted.TextViewerMouseWheelZoom);
			}
			finally
			{
				if (saveDialog.IsVisible)
					saveDialog.Close();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
		await Task.CompletedTask;
	}

	[AvaloniaFact]
	public async Task RestoreTabsOnStartup_ReopensSavedAssembliesAndTabs()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-p1-restore-" + Guid.NewGuid().ToString("N"));
		try
		{
			var seed = new SettingsService(profile);
			seed.Current.RestoreLastAssemblyOnStartup = true;
			seed.Current.RestoreTabsOnStartup = true;
			seed.Current.SavedAssemblies.Add(SampleAssemblyPath);
			seed.Current.SavedTabs.Add(new SavedTab
			{
				AssemblyPath = SampleAssemblyPath,
				NodeToken = 0,
				NodeFullName = "DnSpy.SampleLibrary.TaskBoard",
				NodeKind = "Type",
				DocumentKind = "CSharp",
				Language = "CSharp",
			});
			seed.Save();

			var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService());
			try
			{
				var deadline = Environment.TickCount64 + 15000;
				while ((vm.Workspace.Assemblies.Count == 0 || vm.Documents.Count == 0) && Environment.TickCount64 < deadline)
				{
					await Task.Delay(10);
					Dispatcher.UIThread.RunJobs();
				}
				Assert.Single(vm.Workspace.Assemblies);
				Assert.Single(vm.Documents);
				Assert.Contains("TaskBoard", vm.Documents[0].Title);
				Assert.Contains("class TaskBoard", vm.Documents[0].Text);

				// SaveSettings captures the open assemblies/tabs for the next session.
				vm.SaveSettings();
				var saved = new SettingsService(profile).Load();
				Assert.Contains(SampleAssemblyPath, saved.SavedAssemblies);
				var tab = Assert.Single(saved.SavedTabs);
				Assert.Equal("DnSpy.SampleLibrary.TaskBoard", tab.NodeFullName);
				Assert.Equal("CSharp", tab.Language);
			}
			finally
			{
				vm.Workspace.Dispose();
			}
		}
		finally
		{
			try { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); } catch { }
		}
	}

	[Fact]
	public void SettingsService_PersistsDecompilerLayoutOptionsAndDefaults()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-layout-" + Guid.NewGuid().ToString("N"));
		try
		{
			var service = new SettingsService(dir);
			var defaults = service.Load();
			Assert.False(defaults.CSharpSortMembers);
			Assert.True(defaults.CSharpSortSystemUsingStatementsFirst);
			Assert.True(defaults.CSharpAllowFieldInitializers);
			Assert.True(defaults.CSharpRemoveEmptyDefaultConstructors);
			Assert.True(defaults.CSharpTypeAddInternalModifier);
			Assert.True(defaults.CSharpMemberAddPrivateModifier);
			Assert.Equal(4, defaults.CodeEditorTabSize);
			Assert.Equal(4, defaults.TextViewerTabSize);

			defaults.CSharpSortMembers = true;
			defaults.CSharpSortSystemUsingStatementsFirst = false;
			defaults.CSharpAllowFieldInitializers = false;
			defaults.CSharpRemoveEmptyDefaultConstructors = false;
			defaults.CSharpTypeAddInternalModifier = false;
			defaults.CSharpMemberAddPrivateModifier = false;
			service.Save();
			var reloaded = new SettingsService(dir).Load();
			Assert.True(reloaded.CSharpSortMembers);
			Assert.False(reloaded.CSharpSortSystemUsingStatementsFirst);
			Assert.False(reloaded.CSharpAllowFieldInitializers);
			Assert.False(reloaded.CSharpRemoveEmptyDefaultConstructors);
			Assert.False(reloaded.CSharpTypeAddInternalModifier);
			Assert.False(reloaded.CSharpMemberAddPrivateModifier);
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	[AvaloniaFact]
	public void SettingsDialog_DecompilerLayoutOptions_ApplyToLivePreferences()
	{
		using var session = new TestSession();
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		Dispatcher.UIThread.RunJobs();
		try
		{
			Assert.True(dialog.SelectCategoryByKey("decompiler.csharp"));
			ForceRender(dialog);
			var csharpPage = dialog.FindControl<ScrollViewer>("PageDecompilerCSharp")!;
			Assert.True(HasCheckBox(csharpPage, "Sort members (methods, properties, events, fields, nested types)"));
			Assert.True(HasCheckBox(csharpPage, "Place 'System' directives first when sorting usings"));
			Assert.True(HasCheckBox(csharpPage, "Allow field initializers"));
			Assert.True(HasCheckBox(csharpPage, "Remove empty default constructors"));
			Assert.True(HasCheckBox(csharpPage, "Add 'internal' modifier to types"));
			Assert.True(HasCheckBox(csharpPage, "Add 'private' modifier to type members"));

			FindCheckBox(csharpPage, "Sort members (methods, properties, events, fields, nested types)").IsChecked = true;
			FindCheckBox(csharpPage, "Place 'System' directives first when sorting usings").IsChecked = false;
			FindCheckBox(csharpPage, "Allow field initializers").IsChecked = false;
			FindCheckBox(csharpPage, "Remove empty default constructors").IsChecked = false;
			FindCheckBox(csharpPage, "Add 'internal' modifier to types").IsChecked = false;
			FindCheckBox(csharpPage, "Add 'private' modifier to type members").IsChecked = false;
			Dispatcher.UIThread.RunJobs();

			Assert.True(dialog.SaveSettings());
			var prefs = session.Vm.Workspace.Decompiler.Preferences;
			Assert.True(session.Vm.Settings.CSharpSortMembers);
			Assert.False(session.Vm.Settings.CSharpSortSystemUsingStatementsFirst);
			Assert.False(session.Vm.Settings.CSharpAllowFieldInitializers);
			Assert.False(session.Vm.Settings.CSharpRemoveEmptyDefaultConstructors);
			Assert.False(session.Vm.Settings.CSharpTypeAddInternalModifier);
			Assert.False(session.Vm.Settings.CSharpMemberAddPrivateModifier);
			Assert.True(prefs.SortMembers);
			Assert.False(prefs.SortSystemUsingStatementsFirst);
			Assert.False(prefs.AllowFieldInitializers);
			Assert.False(prefs.RemoveEmptyDefaultConstructors);
			Assert.False(prefs.TypeAddInternalModifier);
			Assert.False(prefs.MemberAddPrivateModifier);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}
}
