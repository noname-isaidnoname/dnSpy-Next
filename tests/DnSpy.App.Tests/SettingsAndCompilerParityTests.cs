using System.Reflection;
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
using AvaloniaEdit;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SettingsAndCompilerParityTests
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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-parity-" + Guid.NewGuid().ToString("N"));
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

	private static async Task WaitReadyAsync(EditCodeWindow window, int timeoutMs = 30000)
	{
		var completed = await Task.WhenAny(window.InitializationTask, Task.Delay(timeoutMs));
		Assert.True(ReferenceEquals(completed, window.InitializationTask), "EditCodeWindow initialization timed out.");
		await window.InitializationTask;
		ForceRender(window);
	}

	private static T? FindNamed<T>(Visual root, string name) where T : Control =>
		root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

	private static CheckBox FindCheckBox(Visual root, string content) =>
		root.GetVisualDescendants().OfType<CheckBox>().First(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

	private static void ClickButton(Window window, string content)
	{
		var button = window.GetVisualDescendants().OfType<Button>()
			.First(b => string.Equals(b.Content as string, content, StringComparison.Ordinal));
		button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
		Dispatcher.UIThread.RunJobs();
	}

	private static IEnumerable<TreeNodeViewModel> EnumerateNodes(TreeNodeViewModel node)
	{
		yield return node;
		foreach (var child in node.Children)
		{
			foreach (var descendant in EnumerateNodes(child))
				yield return descendant;
		}
	}

	private static AppSettings CreateRichSettings() => new()
	{
		Theme = "Light",
		Language = "IL",
		MaxRecentFiles = 7,
		RestoreLastAssemblyOnStartup = true,
		EditorFontFamily = "Liberation Mono, monospace",
		FontSize = 16,
		OutputFontFamily = "Fira Code, monospace",
		OutputFontSize = 15,
		ShowXmlDocumentation = false,
		UseDebugSymbols = false,
		CSharpDecompileMemberBodies = false,
		CSharpUsingDeclarations = false,
		CSharpFoldBraces = true,
		CSharpExpandMemberDefinitions = true,
		CSharpNullableReferenceTypes = false,
		CSharpFileScopedNamespaces = false,
		ILShowMetadataTokens = false,
		ILShowMetadataTokensInBase10 = true,
		ILShowRawRVAOffsetAndBytes = true,
		ILExpandMemberDefinitions = true,
		ILDecodeCustomAttributeBlobs = false,
		AutoCompileEnabled = false,
		AutoCompileDelayMilliseconds = 123,
		CSharpCompilerLanguageVersion = "CSharp12",
		CSharpCompilerPreprocessorSymbols = "TRACE;APP_SYMBOL",
		CSharpCompilerOptimize = false,
		CSharpCompilerCheckOverflow = true,
		CSharpCompilerAllowUnsafe = false,
		CSharpCompilerNullableContext = "Warnings",
		CodeEditorShowLineNumbers = false,
		CodeEditorWordWrap = true,
		CodeEditorHighlightCurrentLine = false,
		CodeEditorTabSize = 8,
		CodeEditorIndentationSize = 6,
		CodeEditorConvertTabsToSpaces = false,
		CodeEditorAllowScrollBelowDocument = false,
		CodeEditorShowSpaces = true,
		CodeEditorShowTabs = true,
		CodeEditorShowEndOfLine = true,
		CodeEditorEnableHyperlinks = true,
		CodeEditorFontFamily = "DejaVu Sans Mono",
		CodeEditorFontSize = 18,
		TextViewerShowLineNumbers = false,
		TextViewerHighlightCurrentLine = false,
		TextViewerBraceMatching = false,
		TextViewerTabSize = 8,
		TextViewerZoom = 125,
		OutputShowTimestamps = false,
		OutputTimestampFormat = "yyyy",
		OutputWordWrap = false,
		ExplorerShowMetadataTokens = false,
		DebuggerStopAtEntryDefault = true,
		DebuggerLogSessionOutput = false,
		BamlAutoDecompileResources = false,
		ReplFontFamily = "Fira Code, monospace",
		ReplFontSize = 17,
		ReplWordWrap = true,
	};

	[Fact]
	public void SettingsService_PersistsAllNewSettings_AndNormalizesAndMigrates()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-service-" + Guid.NewGuid().ToString("N"));
		try
		{
			var service = new SettingsService(dir);
			var defaults = service.Load();
			Assert.Equal(AppSettings.DefaultEditorFontFamily, defaults.EditorFontFamily);
			Assert.True(defaults.AutoCompileEnabled);
			Assert.Equal(750, defaults.AutoCompileDelayMilliseconds);
			Assert.True(defaults.ShowXmlDocumentation);
			Assert.True(defaults.CSharpAsyncAwait);
			Assert.True(defaults.ILShowMetadataTokens);
			Assert.True(defaults.OutputShowTimestamps);
			Assert.True(defaults.ExplorerShowMetadataTokens);
			Assert.True(defaults.BamlAutoDecompileResources);

			var rich = CreateRichSettings();
			rich.CopyFrom(rich);
			service.Current.CopyFrom(rich);
			service.Save();

			var reloaded = new SettingsService(dir).Load();
			Assert.Equal("Light", reloaded.Theme);
			Assert.Equal("IL", reloaded.Language);
			Assert.Equal(7, reloaded.MaxRecentFiles);
			Assert.True(reloaded.RestoreLastAssemblyOnStartup);
			Assert.Equal("Liberation Mono, monospace", reloaded.EditorFontFamily);
			Assert.Equal(16, reloaded.FontSize);
			Assert.Equal("Fira Code, monospace", reloaded.OutputFontFamily);
			Assert.Equal(15, reloaded.OutputFontSize);
			Assert.False(reloaded.ShowXmlDocumentation);
			Assert.False(reloaded.UseDebugSymbols);
			Assert.False(reloaded.CSharpDecompileMemberBodies);
			Assert.False(reloaded.CSharpUsingDeclarations);
			Assert.True(reloaded.CSharpFoldBraces);
			Assert.True(reloaded.CSharpExpandMemberDefinitions);
			Assert.False(reloaded.CSharpNullableReferenceTypes);
			Assert.False(reloaded.CSharpFileScopedNamespaces);
			Assert.False(reloaded.ILShowMetadataTokens);
			Assert.True(reloaded.ILShowMetadataTokensInBase10);
			Assert.True(reloaded.ILShowRawRVAOffsetAndBytes);
			Assert.True(reloaded.ILExpandMemberDefinitions);
			Assert.False(reloaded.ILDecodeCustomAttributeBlobs);
			Assert.False(reloaded.AutoCompileEnabled);
			Assert.Equal(123, reloaded.AutoCompileDelayMilliseconds);
			Assert.Equal("CSharp12", reloaded.CSharpCompilerLanguageVersion);
			Assert.Equal("TRACE;APP_SYMBOL", reloaded.CSharpCompilerPreprocessorSymbols);
			Assert.False(reloaded.CSharpCompilerOptimize);
			Assert.True(reloaded.CSharpCompilerCheckOverflow);
			Assert.False(reloaded.CSharpCompilerAllowUnsafe);
			Assert.Equal("Warnings", reloaded.CSharpCompilerNullableContext);
			Assert.False(reloaded.CodeEditorShowLineNumbers);
			Assert.True(reloaded.CodeEditorWordWrap);
			Assert.False(reloaded.CodeEditorHighlightCurrentLine);
			Assert.Equal(8, reloaded.CodeEditorTabSize);
			Assert.Equal(6, reloaded.CodeEditorIndentationSize);
			Assert.False(reloaded.CodeEditorConvertTabsToSpaces);
			Assert.False(reloaded.CodeEditorAllowScrollBelowDocument);
			Assert.True(reloaded.CodeEditorShowSpaces);
			Assert.True(reloaded.CodeEditorShowTabs);
			Assert.True(reloaded.CodeEditorShowEndOfLine);
			Assert.True(reloaded.CodeEditorEnableHyperlinks);
			Assert.Equal("DejaVu Sans Mono", reloaded.CodeEditorFontFamily);
			Assert.Equal(18, reloaded.CodeEditorFontSize);
			Assert.False(reloaded.TextViewerShowLineNumbers);
			Assert.False(reloaded.TextViewerHighlightCurrentLine);
			Assert.False(reloaded.TextViewerBraceMatching);
			Assert.Equal(8, reloaded.TextViewerTabSize);
			Assert.Equal(125, reloaded.TextViewerZoom);
			Assert.False(reloaded.OutputShowTimestamps);
			Assert.Equal("yyyy", reloaded.OutputTimestampFormat);
			Assert.False(reloaded.OutputWordWrap);
			Assert.False(reloaded.ExplorerShowMetadataTokens);
			Assert.True(reloaded.DebuggerStopAtEntryDefault);
			Assert.False(reloaded.DebuggerLogSessionOutput);
			Assert.False(reloaded.BamlAutoDecompileResources);
			Assert.Equal("Fira Code, monospace", reloaded.ReplFontFamily);
			Assert.Equal(17, reloaded.ReplFontSize);
			Assert.True(reloaded.ReplWordWrap);

			// Normalize repairs out-of-range values.
			rich.AutoCompileDelayMilliseconds = 1;
			rich.CodeEditorTabSize = 0;
			rich.CodeEditorIndentationSize = 99;
			rich.TextViewerTabSize = 0;
			rich.TextViewerZoom = 999;
			rich.MaxRecentFiles = 999;
			rich.CSharpCompilerLanguageVersion = "NotALanguage";
			rich.CSharpCompilerNullableContext = "Nope";
			rich.OutputTimestampFormat = "";
			rich.Language = "Vb";
			rich.Normalize();
			Assert.Equal(50, rich.AutoCompileDelayMilliseconds);
			Assert.Equal(1, rich.CodeEditorTabSize);
			Assert.Equal(16, rich.CodeEditorIndentationSize);
			Assert.Equal(1, rich.TextViewerTabSize);
			Assert.Equal(400, rich.TextViewerZoom);
			Assert.Equal(30, rich.MaxRecentFiles);
			Assert.Equal("Latest", rich.CSharpCompilerLanguageVersion);
			Assert.Equal("Enable", rich.CSharpCompilerNullableContext);
			Assert.Equal("HH:mm:ss", rich.OutputTimestampFormat);
			Assert.Equal("VisualBasic", rich.Language);

			// Legacy profile with only ShowLineNumbers/FontSize migrates to both editor surfaces.
			var legacyDir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-legacy-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(legacyDir);
			try
			{
				File.WriteAllText(Path.Combine(legacyDir, "settings.json"),
					"{ \"Theme\": \"Light\", \"ShowLineNumbers\": false, \"FontSize\": 15.0, \"ShowXmlDocumentation\": false }");
				var legacy = new SettingsService(legacyDir).Load();
				Assert.False(legacy.CodeEditorShowLineNumbers);
				Assert.False(legacy.TextViewerShowLineNumbers);
				Assert.Equal(15.0, legacy.FontSize);
				Assert.False(legacy.ShowXmlDocumentation);
				Assert.Equal("Light", legacy.Theme);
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
	public void SettingsDialog_RendersAllPagesPngs_AndPreservesLegacyIndices()
	{
		using var session = new TestSession();
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			Assert.True(dialog.Width >= 900);
			Assert.True(dialog.Height >= 650);
			Assert.True(dialog.PageKeys.Count >= 17);

			// Legacy automation indices 0..4 stay compatible.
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

			foreach (var key in dialog.PageKeys)
			{
				Assert.True(dialog.SelectCategoryByKey(key));
				ForceRender(dialog);
				var bytes = CapturePng(dialog, "settings-" + key.Replace('.', '-'));
				Assert.Equal(0x89, bytes[0]);
			}

			// Light theme page renders with the same layout and readable contrast.
			dialog.SelectCategoryByKey("environment.general");
			var themeCombo = FindNamed<ComboBox>(dialog, "ThemeCombo")!;
			Assert.NotNull(themeCombo);
			themeCombo.SelectedIndex = 1;
			ForceRender(dialog);
			Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
			CapturePng(dialog, "settings-light-environment-general");
			dialog.SelectCategoryByKey("environment.fonts");
			CapturePng(dialog, "settings-light-environment-fonts");
			themeCombo.SelectedIndex = 0;
			ForceRender(dialog);
			Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);
		}
		finally
		{
			dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void SettingsDialog_ControlsUpdateWorkingSettings_SavePersists_CancelRestoresTheme()
	{
		using var session = new TestSession();
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			dialog.SelectCategoryByKey("environment.fonts");
			ForceRender(dialog);
			var fontBox = FindNamed<TextBox>(dialog, "EditorFontFamilyBox")!;
			fontBox.Text = "Liberation Mono, monospace";
			var fontCombo = FindNamed<ComboBox>(dialog, "FontSizeCombo")!;
			fontCombo.SelectedIndex = Array.IndexOf([9d, 10, 11, 12, 12.5, 13, 13.5, 14, 15, 16, 18, 20, 22, 24], 16d);
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("Liberation Mono, monospace", dialog.WorkingSettings.EditorFontFamily);
			Assert.Equal(16, dialog.WorkingSettings.FontSize);

			dialog.SelectCategoryByKey("compiler.csharp");
			ForceRender(dialog);
			var allowUnsafe = FindCheckBox(dialog, "Allow unsafe code");
			allowUnsafe.IsChecked = false;
			var symbols = dialog.GetVisualDescendants().OfType<TextBox>()
				.First(t => t.Text == dialog.WorkingSettings.CSharpCompilerPreprocessorSymbols && t.Name != "EditorFontFamilyBox");
			symbols.Text = "TRACE;DIALOG_SYMBOL";
			var languageCombo = FindNamed<ComboBox>(dialog, "CompilerLanguageCombo")!;
			languageCombo.SelectedIndex = 5; // C# 12
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.CSharpCompilerAllowUnsafe);
			Assert.Equal("TRACE;DIALOG_SYMBOL", dialog.WorkingSettings.CSharpCompilerPreprocessorSymbols);
			Assert.Equal("CSharp12", dialog.WorkingSettings.CSharpCompilerLanguageVersion);

			dialog.SelectCategoryByKey("compiler.autocompile");
			ForceRender(dialog);
			FindCheckBox(dialog, "Automatically compile after editing").IsChecked = false;
			var delayBox = dialog.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsEffectivelyVisible);
			delayBox.Value = 250;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.AutoCompileEnabled);
			Assert.Equal(250, dialog.WorkingSettings.AutoCompileDelayMilliseconds);

			dialog.SelectCategoryByKey("environment.general");
			ForceRender(dialog);
			var themeCombo = FindNamed<ComboBox>(dialog, "ThemeCombo")!;
			themeCombo.SelectedIndex = 1;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);

			Assert.True(dialog.SaveSettings());
			ForceRender(session.Window);
			Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
			Assert.Equal(16, session.Vm.EditorFontSize);
			Assert.Equal("Liberation Mono, monospace", session.Vm.EditorFontFamily);
			Assert.False(session.Vm.CreateCSharpCompileOptions().AllowUnsafe);
			Assert.Equal("CSharp12", session.Vm.CreateCSharpCompileOptions().LanguageVersion);
			Assert.Equal("TRACE;DIALOG_SYMBOL", session.Vm.CreateCSharpCompileOptions().PreprocessorSymbols);
			Assert.False(session.Vm.AutoCompileEnabled);
			Assert.Equal(250, session.Vm.AutoCompileDelayMilliseconds);

			var persisted = new SettingsService(session.ProfileDirectory).Load();
			Assert.Equal(16, persisted.FontSize);
			Assert.Equal("Liberation Mono, monospace", persisted.EditorFontFamily);
			Assert.False(persisted.CSharpCompilerAllowUnsafe);
			Assert.Equal("CSharp12", persisted.CSharpCompilerLanguageVersion);
			Assert.False(persisted.AutoCompileEnabled);
			Assert.Equal(250, persisted.AutoCompileDelayMilliseconds);
			Assert.Equal("Light", persisted.Theme);

			// Cancel reverts a previewed theme and does not save changes.
			var cancelDialog = new SettingsDialog(session.Vm);
			cancelDialog.Show();
			ForceRender(cancelDialog);
			try
			{
				var cancelTheme = FindNamed<ComboBox>(cancelDialog, "ThemeCombo")!;
				cancelTheme.SelectedIndex = 0;
				Dispatcher.UIThread.RunJobs();
				Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);
				ClickButton(cancelDialog, "Cancel");
				ForceRender(session.Window);
				Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
				Assert.Equal(16, session.Vm.EditorFontSize);
			}
			finally
			{
				if (cancelDialog.IsVisible)
					cancelDialog.Close();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
			session.Vm.ApplyTheme(ThemeKind.Dark);
		}
	}

	[AvaloniaFact]
	public async Task ApplySettings_UpdatesViewerOutputExplorerReplAndEditCodeEditorLive()
	{
		using var session = new TestSession();
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		ForceRender(session.Window);

		var settings = CreateRichSettings();
		settings.Theme = "Dark";
		settings.RestoreLastAssemblyOnStartup = false;
		settings.ExplorerShowMetadataTokens = true;
		session.Vm.ApplySettings(settings);
		ForceRender(session.Window);

		var codeView = session.Window.GetVisualDescendants().OfType<CodeView>().First();
		Assert.Equal(16, codeView.FontSize);
		Assert.Equal("Liberation Mono, monospace", codeView.EditorFontFamily);
		Assert.False(codeView.ShowLineNumbers);
		Assert.False(codeView.HighlightCurrentLine);
		Assert.False(codeView.BraceMatchingEnabled);
		Assert.Equal(8, codeView.TabSize);
		Assert.Equal(125, codeView.ZoomLevel);
		CapturePng(session.Window, "settings-applied-viewer");

		// Output window settings apply to existing and new entries.
		session.Vm.Output.Add("output parity entry", OutputLevel.Info);
		var outputEntry = session.Vm.Output.Entries.Last();
		Assert.False(outputEntry.ShowTimestamp);
		Assert.Equal(DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), outputEntry.TimeText);
		Assert.Equal("Fira Code, monospace", session.Vm.OutputFontFamily);
		Assert.Equal(15, session.Vm.OutputFontSize);
		Assert.Equal(TextWrapping.NoWrap, session.Vm.Output.TextWrapping);
		Assert.Equal("Fira Code, monospace", session.Vm.ReplFontFamily);
		Assert.Equal(17, session.Vm.ReplFontSize);
		Assert.Equal(TextWrapping.Wrap, session.Vm.ReplTextWrapping);
		var replPanel = session.Window.GetVisualDescendants().OfType<ReplPanelView>().First();
		var replEditor = replPanel.Editor;
		Assert.Equal(17, replEditor.FontSize);
		Assert.True(replEditor.WordWrap);
		Assert.Contains("Fira Code", replEditor.EditorFontFamily);

		// Explorer metadata token suffix hides live without changing the tree view model label.
		session.Vm.Explorer.ExpandAll();
		ForceRender(session.Window);
		var explorerTree = session.Window.GetVisualDescendants().OfType<TreeView>().First();
		var tokenLabelsVisible = explorerTree.GetVisualDescendants().OfType<TextBlock>()
			.Count(t => t.Text is not null && t.Text.Contains(" @") && t.Text.Length - t.Text.LastIndexOf(" @", StringComparison.Ordinal) == 10);
		Assert.True(tokenLabelsVisible > 0);
		Assert.Contains(EnumerateNodes(session.Vm.Explorer.Roots[0]),
			n => n.DisplayName.Contains(" @") && n.DisplayName.Length - n.DisplayName.LastIndexOf(" @", StringComparison.Ordinal) == 10);
		settings.ExplorerShowMetadataTokens = true;
		session.Vm.ApplySettings(settings);
		ForceRender(session.Window);
		Assert.Contains(EnumerateNodes(session.Vm.Explorer.Roots[0]),
			n => n.DisplayName.Contains(" @") && n.DisplayName.Length - n.DisplayName.LastIndexOf(" @", StringComparison.Ordinal) == 10);
		settings.ExplorerShowMetadataTokens = false;
		session.Vm.ApplySettings(settings);
		ForceRender(session.Window);
		tokenLabelsVisible = explorerTree.GetVisualDescendants().OfType<TextBlock>()
			.Count(t => t.Text is not null && t.Text.Contains(" @") && t.Text.Length - t.Text.LastIndexOf(" @", StringComparison.Ordinal) == 10);
		Assert.Equal(0, tokenLabelsVisible);

		// Debugger default stop-at-entry setting is wired when the debugger window is created.
		var debuggerOpened = false;
		session.Vm.OpenDebuggerCommand.Execute(null);
		ForceRender(session.Window);
		if (session.Window.ActiveDebuggerWindow is { } debuggerWindow)
		{
			debuggerOpened = true;
			Assert.True(debuggerWindow.ViewModel.StopAtEntry);
			debuggerWindow.CloseWindow();
			ForceRender(session.Window);
		}
		Assert.True(debuggerOpened);

		// Edit Code window gets the code editor settings (including override font/size).
		var editWindow = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
		editWindow.Show(session.Window);
		await WaitReadyAsync(editWindow);
		try
		{
			var editable = editWindow.GetVisualDescendants().OfType<EditableCodeView>().First();
			var textEditor = editable.GetVisualDescendants().OfType<TextEditor>().First();
			Assert.Equal(18, editable.FontSize);
			Assert.Equal("DejaVu Sans Mono", editable.EditorFontFamily);
			Assert.False(editable.ShowLineNumbers);
			Assert.True(editable.WordWrap);
			Assert.False(editable.HighlightCurrentLine);
			Assert.Equal(8, editable.TabSize);
			Assert.Equal(6, editable.IndentationSize);
			Assert.False(editable.ConvertTabsToSpaces);
			Assert.False(editable.AllowScrollBelowDocument);
			Assert.True(editable.ShowSpaces);
			Assert.True(editable.ShowTabs);
			Assert.True(editable.ShowEndOfLine);
			Assert.True(editable.EnableHyperlinks);
			Assert.True(textEditor.WordWrap);
			Assert.False(textEditor.ShowLineNumbers);
			Assert.Equal(6, textEditor.Options.IndentationSize);
			Assert.True(textEditor.Options.ShowSpaces);
			Assert.True(textEditor.Options.ShowTabs);
			Assert.True(textEditor.Options.ShowEndOfLine);
			Assert.True(textEditor.Options.EnableHyperlinks);
			CapturePng(editWindow, "settings-applied-edit-code");

			// Clearing the override falls back to the Environment > Fonts editor font.
			var second = CreateRichSettings();
			second.Theme = "Dark";
			second.CodeEditorFontFamily = "";
			second.CodeEditorFontSize = 0;
			session.Vm.ApplySettings(second);
			ForceRender(editWindow);
			Assert.Equal(16, editable.FontSize);
			Assert.Equal("Liberation Mono, monospace", editable.EditorFontFamily);
		}
		finally
		{
			editWindow.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}

		// View menu commands/toggles update live CodeView properties through bindings.
		session.Vm.ToggleHighlightCurrentLineCommand.Execute(null);
		Assert.True(session.Vm.TextViewerHighlightCurrentLine);
		ForceRender(session.Window);
		Assert.True(codeView.HighlightCurrentLine);
		session.Vm.ToggleBraceMatchingCommand.Execute(null);
		Assert.True(session.Vm.TextViewerBraceMatching);
		ForceRender(session.Window);
		Assert.True(codeView.BraceMatchingEnabled);
		var zoomBefore = session.Vm.TextViewerZoom;
		session.Vm.ZoomInCommand.Execute(null);
		ForceRender(session.Window);
		Assert.True(session.Vm.TextViewerZoom > zoomBefore);
		Assert.Equal(session.Vm.TextViewerZoom, codeView.ZoomLevel);
		session.Vm.ResetZoomCommand.Execute(null);
		ForceRender(session.Window);
		Assert.Equal(100, session.Vm.TextViewerZoom);
		Assert.Equal(100, codeView.ZoomLevel);
	}

	[AvaloniaFact]
	public async Task EditCodeDiagnostics_FilterText_AndF8Navigation()
	{
		using var session = new TestSession();
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

		var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
		window.Show(session.Window);
		await WaitReadyAsync(window);
		try
		{
			window.CodeText =
				"public sealed class TaskBoard\n" +
				"{\n" +
				"\tint x = \"bad\";\n" +
				"\tint y = unknownIdentifier;\n" +
				"\tint z = anotherUnknown;\n" +
				"}\n";
			Assert.False(await window.CompileAsync());
			ForceRender(window);
			Assert.True(window.ViewModel.AllDiagnostics.Count >= 3);

			var filterBox = FindNamed<TextBox>(window, "DiagnosticsFilterBox")!;
			Assert.NotNull(filterBox);
			filterBox.Text = "CS0103";
			ForceRender(window);
			Assert.Equal("CS0103", window.ViewModel.DiagnosticFilterText);
			Assert.NotEmpty(window.ViewModel.Diagnostics);
			Assert.All(window.ViewModel.Diagnostics, d => Assert.Contains("CS0103", d.Id));
			Assert.True(window.ViewModel.Diagnostics.Count < window.ViewModel.AllDiagnostics.Count);

			// Combined severity + text filtering.
			window.ViewModel.SetFilter(DiagnosticFilter.Warnings);
			ForceRender(window);
			Assert.Empty(window.ViewModel.Diagnostics);
			Assert.True(window.ViewModel.IsEmptyVisible);
			Assert.Equal("No diagnostics match the selected filter.", window.ViewModel.EmptyStateText);
			window.ViewModel.SetFilter(DiagnosticFilter.All);
			ForceRender(window);

			filterBox.Text = "no-such-diagnostic-text";
			ForceRender(window);
			Assert.Empty(window.ViewModel.Diagnostics);
			Assert.True(window.ViewModel.IsEmptyVisible);
			filterBox.Text = "";
			ForceRender(window);
			Assert.NotEmpty(window.ViewModel.Diagnostics);
			CapturePng(window, "edit-code-diagnostics-filter");

			// F8 / Shift+F8 selects rows and jumps in the editor.
			Assert.True(window.GoToNextDiagnostic());
			var first = window.ViewModel.SelectedDiagnostic;
			Assert.NotNull(first);
			var caret1 = window.GetVisualDescendants().OfType<EditableCodeView>().First().GetCaretPosition();
			Assert.Equal(first!.Line, caret1.Line);
			if (first.Column > 0)
				Assert.Equal(first.Column, caret1.Column);

			Assert.True(window.GoToNextDiagnostic());
			var second = window.ViewModel.SelectedDiagnostic;
			Assert.NotNull(second);
			Assert.NotSame(first, second);
			var caret2 = window.GetVisualDescendants().OfType<EditableCodeView>().First().GetCaretPosition();
			Assert.Equal(second!.Line, caret2.Line);

			Assert.True(window.GoToPreviousDiagnostic());
			Assert.Same(first, window.ViewModel.SelectedDiagnostic);

			// Key handling: F8 / Shift+F8.
			window.KeyPress(Key.F8, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Same(second, window.ViewModel.SelectedDiagnostic);
			window.KeyPress(Key.F8, RawInputModifiers.Shift, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Same(first, window.ViewModel.SelectedDiagnostic);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task EditCodeAutoCompile_DebouncesUpdatesDiagnostics_WithoutApplyingOrClosing()
	{
		using var session = new TestSession();
		var settings = new AppSettings
		{
			AutoCompileEnabled = true,
			AutoCompileDelayMilliseconds = 60,
			CSharpCompilerOptimize = false,
		};
		session.Vm.ApplySettings(settings);
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

		var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
		window.Show(session.Window);
		await WaitReadyAsync(window);
		try
		{
			var editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
			editor.GoToLine(1);
			editor.InsertTextAtCaret("broken ");
			await window.ViewModel.WaitForAutoCompileAsync(5000);
			ForceRender(window);
			Assert.True(window.IsVisible);
			Assert.False(window.ViewModel.IsCompiling);
			Assert.NotEmpty(window.ViewModel.AllDiagnostics);
			Assert.Contains(window.ViewModel.AllDiagnostics, d => d.IsError);
			Assert.Contains("Auto compile", window.ViewModel.StatusText);
			Assert.False(assembly.HasInMemoryEdits);
			CapturePng(window, "edit-code-auto-compile-errors");

			// Explicit compile still works after auto compile; invalid code keeps the window open.
			Assert.False(await window.CompileAsync());
			Assert.True(window.IsVisible);

			// Disabling auto compile stops the debounced background compile.
			settings.AutoCompileEnabled = false;
			session.Vm.ApplySettings(settings);
			window.CodeText = window.ViewModel.OriginalCode;
			ForceRender(window);
			editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
			editor.GoToLine(1);
			editor.InsertTextAtCaret("// still valid\n");
			await window.ViewModel.WaitForAutoCompileAsync(2000);
			ForceRender(window);
			Assert.False(window.ViewModel.IsAutoCompiling);
			Assert.Empty(window.ViewModel.AllDiagnostics);
			Assert.False(assembly.HasInMemoryEdits);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task AddTypeDialog_ValidatesAndAddsClassInterfaceStructEnumEndToEnd()
	{
		using var session = new TestSession();
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		session.Vm.Explorer.SelectNode(typeNode);

		// Dialog validation and screenshot.
		Assert.True(session.Vm.AddClassCSharpCommand.CanExecute(null));
		session.Vm.AddClassCSharpCommand.Execute(null);
		ForceRender(session.Window);
		var dialog = session.Window.ActiveAddTypeDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.Equal("DnSpy.SampleLibrary", dialog!.ViewModel.Namespace);
			Assert.True(dialog.ViewModel.HasError);
			Assert.False(dialog.ViewModel.CanConfirm);
			Assert.False(session.Window.ConfirmAddType());
			Assert.True(dialog.IsVisible);
			CapturePng(dialog, "add-type-dialog-empty");

			dialog.ViewModel.Name = "123 bad";
			Assert.True(dialog.ViewModel.HasError);
			Assert.Contains("identifier", dialog.ViewModel.ValidationError!, StringComparison.OrdinalIgnoreCase);
			dialog.ViewModel.Name = "ExtraWidget";
			dialog.ViewModel.BaseType = "in valid";
			Assert.True(dialog.ViewModel.HasError);
			dialog.ViewModel.BaseType = "object";
			Assert.True(dialog.ViewModel.CanConfirm);
			dialog.ViewModel.KindIndex = 1;
			Assert.True(dialog.ViewModel.HasBaseType);
			dialog.ViewModel.KindIndex = 2;
			Assert.False(dialog.ViewModel.HasBaseType);
			dialog.ViewModel.KindIndex = 0;
			dialog.ViewModel.IsSealed = true;
			dialog.ViewModel.IsPartial = true;
			ForceRender(dialog);
			CapturePng(dialog, "add-type-dialog-filled");

			Assert.True(session.Window.ConfirmAddType());
			ForceRender(session.Window);
			Assert.Null(session.Window.ActiveAddTypeDialog);
			var editWindow = session.Window.ActiveEditCodeWindow;
			Assert.NotNull(editWindow);
			await WaitReadyAsync(editWindow!);
			try
			{
				Assert.StartsWith($"Add Class - DnSpy.SampleLibrary ({typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.GetName().Version})", editWindow!.Title);
				Assert.Contains("public sealed partial class ExtraWidget : object", editWindow.CodeText);
				Assert.Contains("namespace DnSpy.SampleLibrary", editWindow.CodeText);
				Assert.True(await editWindow.CompileAsync());
				ForceRender(session.Window);
				Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.ExtraWidget"));
			}
			finally
			{
				if (editWindow!.IsVisible)
					editWindow.CloseWindow();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}

		// Additional kinds driven through the real dialog and merge engine.
		var cases = new (string Kind, int KindIndex, string Name, int AccessibilityIndex, string Expected)[]
		{
			("interface", 2, "IExtraInterface", 0, "public interface IExtraInterface"),
			("struct", 1, "ExtraStruct", 1, "internal struct ExtraStruct"),
			("enum", 3, "ExtraEnum", 1, "internal enum ExtraEnum"),
		};
		foreach (var item in cases)
		{
			session.Vm.AddClassCSharpCommand.Execute(null);
			ForceRender(session.Window);
			var addDialog = session.Window.ActiveAddTypeDialog;
			Assert.NotNull(addDialog);
			addDialog!.ViewModel.Name = item.Name;
			addDialog.ViewModel.Namespace = "DnSpy.SampleLibrary";
			addDialog.ViewModel.KindIndex = item.KindIndex;
			addDialog.ViewModel.AccessibilityIndex = item.AccessibilityIndex;
			Assert.True(addDialog.ViewModel.CanConfirm, item.Kind + ": " + addDialog.ViewModel.ValidationError);
			Assert.True(session.Window.ConfirmAddType());
			ForceRender(session.Window);
			var window = session.Window.ActiveEditCodeWindow;
			Assert.NotNull(window);
			await WaitReadyAsync(window!);
			Assert.Contains(item.Expected, window!.CodeText);
			Assert.True(await window.CompileAsync(), item.Kind + ": " + string.Join(" | ", window.ViewModel.AllDiagnostics.Select(d => d.CopyLine)));
			ForceRender(session.Window);
			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary." + item.Name));
		}
		Assert.True(assembly.HasInMemoryEdits);
		CapturePng(session.Window, "add-type-dialog-types-added");
	}

	[AvaloniaFact]
	public async Task EditCode_CompilerOptionsFromSettings_AndCompileShortcuts()
	{
		using var session = new TestSession();
		var settings = new AppSettings
		{
			CSharpCompilerPreprocessorSymbols = "APP_SYMBOL",
			CSharpCompilerLanguageVersion = "CSharp12",
			CSharpCompilerOptimize = false,
			CSharpCompilerAllowUnsafe = false,
			CSharpCompilerCheckOverflow = true,
			CSharpCompilerNullableContext = "Disable",
		};
		session.Vm.ApplySettings(settings);
		var assembly = await LoadSampleAsync(session.Vm);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

		// Add a new type whose existence depends on the preprocessor symbol from Settings.
		session.Vm.AddClassCSharpCommand.Execute(null);
		ForceRender(session.Window);
		var dialog = session.Window.ActiveAddTypeDialog!;
		dialog.ViewModel.Name = "SymbolDrivenType";
		dialog.ViewModel.Namespace = "DnSpy.SampleLibrary";
		Assert.True(session.Window.ConfirmAddType());
		ForceRender(session.Window);
		var window = session.Window.ActiveEditCodeWindow!;
		await WaitReadyAsync(window);
		try
		{
			window.CodeText =
				"namespace DnSpy.SampleLibrary\n" +
				"{\n" +
				"#if APP_SYMBOL\n" +
				"    public class SymbolDrivenType\n" +
				"    {\n" +
				"    }\n" +
				"#endif\n" +
				"}\n";
			var options = window.ViewModel.CompileOptions;
			Assert.Equal("APP_SYMBOL", options.PreprocessorSymbols);
			Assert.Equal("CSharp12", options.LanguageVersion);
			Assert.False(options.AllowUnsafe);
			Assert.True(options.CheckOverflow);
			Assert.Equal(CSharpNullableContext.Disable, options.NullableContext);
			Assert.True(await window.CompileAsync());
			ForceRender(session.Window);
			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.SymbolDrivenType"));
		}
		finally
		{
			if (window.IsVisible)
				window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}

		// Baseline compile shortcuts (plus the existing Ctrl+Enter/F5) work in Edit Code.
		var shortcuts = new (Key Key, RawInputModifiers Modifiers, string Label)[]
		{
			(Key.F6, RawInputModifiers.None, "F6"),
			(Key.F7, RawInputModifiers.None, "F7"),
			(Key.B, RawInputModifiers.Control | RawInputModifiers.Shift, "Ctrl+Shift+B"),
			(Key.F7, RawInputModifiers.Control | RawInputModifiers.Alt, "Ctrl+Alt+F7"),
			(Key.F8, RawInputModifiers.Alt, "Alt+F8"),
			(Key.Enter, RawInputModifiers.Control, "Ctrl+Enter"),
			(Key.F5, RawInputModifiers.None, "F5"),
		};
		foreach (var shortcut in shortcuts)
		{
			var typeNode2 = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
			var edit = new EditCodeWindow(session.Vm, assembly, typeNode2.Token);
			edit.Show(session.Window);
			await WaitReadyAsync(edit);
			edit.CodeText = edit.CodeText + "\n// shortcut edit " + shortcut.Label + "\n";
			edit.KeyPress(shortcut.Key, shortcut.Modifiers, PhysicalKey.None, null);
			var deadline = Environment.TickCount64 + 20000;
			while (edit.IsVisible && Environment.TickCount64 < deadline)
			{
				await Task.Delay(10);
				ForceRender(session.Window);
			}
			Assert.False(edit.IsVisible, $"Shortcut {shortcut.Label} did not compile and close the Edit Code window.");
			if (edit.IsVisible)
				edit.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task RestoreLastAssemblyOnStartup_OpensRecentAssembly()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-restore-startup-" + Guid.NewGuid().ToString("N"));
		try
		{
			var seed = new SettingsService(profile);
			seed.Current.RestoreLastAssemblyOnStartup = true;
			seed.Current.RecentFiles.Add(SampleAssemblyPath);
			seed.Save();

			var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService());
			try
			{
				var deadline = Environment.TickCount64 + 10000;
				while (vm.Workspace.Assemblies.Count == 0 && Environment.TickCount64 < deadline)
				{
					await Task.Delay(10);
					Dispatcher.UIThread.RunJobs();
				}
				Assert.Single(vm.Workspace.Assemblies);
				Assert.Equal(Path.GetFileName(SampleAssemblyPath), Path.GetFileName(vm.Workspace.Assemblies[0].Path));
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

	[AvaloniaFact]
	public async Task BamlAutoDecompileSetting_ControlsResourceDecompilationAttempt()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-baml-setting-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		var dll = Path.Combine(dir, "BamlSettingSample.dll");
		File.Copy(SampleAssemblyPath, dll, overwrite: true);
		try
		{
			// Embed a minimal BAML header (valid magic, no records) so the BAML decompiler is
			// invoked but fails and falls back to the raw resource preview.
			byte[] header;
			using (var ms = new MemoryStream())
			using (var bw = new BinaryWriter(ms, System.Text.Encoding.Unicode, leaveOpen: true))
			{
				bw.Write((uint)12);
				bw.Write(System.Text.Encoding.Unicode.GetBytes("MSBAML"));
				for (int i = 0; i < 3; i++)
				{
					bw.Write((ushort)0);
					bw.Write((ushort)0x60);
				}
				bw.Flush();
				header = ms.ToArray();
			}
			var module = dnlib.DotNet.ModuleDefMD.Load(dll);
			module.Resources.Add(new dnlib.DotNet.EmbeddedResource("views/test.baml", header));
			File.Delete(dll);
			module.Write(dll);
			module.Dispose();

			using var session = new TestSession();
			var settings = new AppSettings { BamlAutoDecompileResources = false };
			session.Vm.ApplySettings(settings);
			Assert.True(await session.Vm.OpenAssemblyAsync(dll, showErrors: false));
			var assembly = session.Vm.Workspace.Assemblies.Single();
			var node = assembly.EnumerateAllNodes().First(n =>
				n.Kind == AssemblyNodeKind.Resource &&
				(n.Name == "views/test.baml" || n.Name == "test.baml" || (n.FullName ?? "").EndsWith("views/test.baml", StringComparison.Ordinal)));
			await session.Vm.OpenNodeAsync(node);
			ForceRender(session.Window);
			Assert.Equal(CodeDocumentKind.Resource, session.Vm.ActiveDocument!.Kind);
			Assert.DoesNotContain(session.Vm.Output.Entries, e => e.Message.Contains("BAML decompile failed for", StringComparison.Ordinal));

			session.Vm.CloseAllDocumentsCommand.Execute(null);
			settings.BamlAutoDecompileResources = true;
			session.Vm.ApplySettings(settings);
			await session.Vm.OpenNodeAsync(node);
			ForceRender(session.Window);
			Assert.Equal(CodeDocumentKind.Resource, session.Vm.ActiveDocument!.Kind);
			Assert.Contains(session.Vm.Output.Entries, e => e.Message.Contains("BAML decompile failed for", StringComparison.Ordinal));
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
		}
	}
}
