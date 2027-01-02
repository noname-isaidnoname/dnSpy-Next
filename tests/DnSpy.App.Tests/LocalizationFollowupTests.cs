using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LocalizationFollowupTests
{
	private static string HeaderText(object? header) => (header?.ToString() ?? "").Replace("_", "");

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-loc-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1280, Height = 800 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
		}
	}

	[AvaloniaFact]
	public void CultureSwitch_TranslatesMainWindowMenusAndSettingsDialogPages()
	{
		var previous = CultureService.CurrentCode;
		try
		{
			CultureService.Apply("en");
			using var session = new Session();
			ForceRender(session.Window);
			var menu = session.Window.GetVisualDescendants().OfType<Menu>().First();
			var headers = menu.Items.OfType<MenuItem>().Select(i => (i.Header?.ToString() ?? "<null>")).ToList();
			var fileMenu = menu.Items.OfType<MenuItem>().FirstOrDefault(i => HeaderText(i.Header) == "File")
				?? throw new Xunit.Sdk.XunitException("headers=" + string.Join("|", headers) + " keys=" + CultureService.KeyCount);
			Assert.Equal("_File", fileMenu.Header?.ToString());

			CultureService.Apply("de");
			Dispatcher.UIThread.RunJobs();
			ForceRender(session.Window);
			Assert.Equal("_Datei", fileMenu.Header?.ToString());
			Assert.Equal(CultureService.GetString("Menu_Edit"), menu.Items.OfType<MenuItem>().First(i => HeaderText(i.Header) == "Bearbeiten").Header?.ToString());
			Assert.Equal("_Hilfe", menu.Items.OfType<MenuItem>().First(i => HeaderText(i.Header) == "Hilfe").Header?.ToString());

			var dialog = new SettingsDialog(session.Vm);
			dialog.Show();
			ForceRender(dialog);
			try
			{
				Assert.Equal(CultureService.GetString("OptionsTitle"), dialog.Title);
				Assert.True(dialog.SelectCategoryByKey("environment.general"));
				ForceRender(dialog);
				var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
				Assert.Contains(CultureService.GetString("GeneralSettings"), texts);
				Assert.Equal("Allgemein", CultureService.GetString("GeneralSettings"));
				// Category tree title is localized too.
				Assert.Contains("Umgebung", dialog.Categories.Select(c => c.Title));
				// Localized page labels are no longer the English source strings.
				Assert.Contains("Allgemein", texts);
			}
			finally
			{
				dialog.Close();
				Dispatcher.UIThread.RunJobs();
			}

			// Switch back to English: surfaces return to the en catalog values.
			CultureService.Apply("en");
			Dispatcher.UIThread.RunJobs();
			ForceRender(session.Window);
			Assert.Equal("_File", fileMenu.Header?.ToString());
			var enDialog = new SettingsDialog(session.Vm);
			enDialog.Show();
			ForceRender(enDialog);
			try
			{
				Assert.Equal("Options", enDialog.Title);
				Assert.True(enDialog.SelectCategoryByKey("environment.general"));
				ForceRender(enDialog);
				Assert.Contains(enDialog.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "") == "General");
			}
			finally
			{
				enDialog.Close();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			CultureService.Apply(previous);
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void OwnedAxaml_HasNoHardcodedLocalizableAttributes()
	{
		var root = FindRepoRoot();
		Assert.NotNull(root);
		var files = new[]
		{
			"src/DnSpy.App/Views/MainWindow.axaml",
			"src/DnSpy.App/Views/SettingsDialog.axaml",
			"src/DnSpy.App/Views/WindowsDialog.axaml",
			"src/DnSpy.App/Views/AboutDialog.axaml",
			"src/DnSpy.App/Views/OpenListDialog.axaml",
			"src/DnSpy.App/Views/RuntimeAssemblyPickerDialog.axaml",
			"src/DnSpy.App/Views/FontPickerDialog.axaml",
			"src/DnSpy.App/Views/WelcomeView.axaml",
			"src/DnSpy.App/Views/BookmarksPanelView.axaml",
			"src/DnSpy.App/Views/ReplPanelView.axaml",
			"src/DnSpy.App/Views/CodeDocumentView.axaml",
		};
		foreach (var file in files)
		{
			var path = Path.Combine(root!, file);
			Assert.True(File.Exists(path), path);
			var text = File.ReadAllText(path);
			text = System.Text.RegularExpressions.Regex.Replace(text, "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
			foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,
				"\\b(?:Text|Header|Content|Watermark|PlaceholderText|ToolTip\\.Tip)=\"([^\"]*)\""))
			{
				var value = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
				if (value.StartsWith('{'))
					continue;
				Assert.Fail($"{file} still has a hardcoded label attribute: {m.Value}");
			}
		}
	}

	private static string? FindRepoRoot()
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
		{
			if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx")))
				return dir.FullName;
		}
		return null;
	}

	[AvaloniaFact]
	public void BookmarkDisplayOptions_FormatAllMetadataParts()
	{
		var entry = new BookmarkEntry
		{
			DocumentTitle = "TaskBoard.cs",
			Line = 12,
			Column = 1,
			MemberKind = "Method",
			MemberName = "BuildReportAsync",
			DeclaringType = "TaskBoard",
			Namespace = "DnSpy.SampleLibrary",
			ReturnType = "System.Threading.Tasks.Task`1<System.String>",
			ParameterTypes = new List<string> { "System.Int32", "System.Threading.CancellationToken" },
			ParameterNames = new List<string> { "count", "ct" },
		};

		// Defaults: intrinsic keywords, declaring type, parameter types+names, return type; no namespace.
		Assert.Equal("TaskBoard.BuildReportAsync(int count, CancellationToken ct) : Task<string>", entry.FormattedSignature);
		Assert.Contains("TaskBoard.BuildReportAsync", entry.LocationText);
		Assert.Contains("TaskBoard.BuildReportAsync", entry.ToolTipText);

		entry.ShowParameterTypes = false;
		Assert.Equal("TaskBoard.BuildReportAsync(count, ct) : Task<string>", entry.FormattedSignature);
		entry.ShowParameterNames = false;
		Assert.Equal("TaskBoard.BuildReportAsync() : Task<string>", entry.FormattedSignature);
		entry.ShowParameterTypes = true;
		Assert.Equal("TaskBoard.BuildReportAsync(int, CancellationToken) : Task<string>", entry.FormattedSignature);
		entry.ShowParameterNames = true;
		Assert.Equal("TaskBoard.BuildReportAsync(int count, CancellationToken ct) : Task<string>", entry.FormattedSignature);

		entry.ShowDeclaringTypes = false;
		Assert.Equal("BuildReportAsync(int count, CancellationToken ct) : Task<string>", entry.FormattedSignature);
		entry.ShowDeclaringTypes = true;

		entry.ShowReturnTypes = false;
		Assert.Equal("TaskBoard.BuildReportAsync(int count, CancellationToken ct)", entry.FormattedSignature);
		entry.ShowReturnTypes = true;

		entry.ShowNamespaces = true;
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard.BuildReportAsync(int count, System.Threading.CancellationToken ct) : System.Threading.Tasks.Task<string>", entry.FormattedSignature);
		entry.ShowNamespaces = false;

		entry.ShowIntrinsicTypeKeywords = false;
		Assert.Equal("TaskBoard.BuildReportAsync(Int32 count, CancellationToken ct) : Task<String>", entry.FormattedSignature);
		entry.ShowIntrinsicTypeKeywords = true;

		// Token and module name display toggles.
		entry.Token = 0x06000001;
		entry.ModuleName = "SampleLibrary.dll";
		Assert.Contains("@0x06000001", entry.LocationText);
		entry.ShowTokens = false;
		Assert.DoesNotContain("@0x06000001", entry.LocationText);
		entry.ShowTokens = true;
		Assert.DoesNotContain("Module: SampleLibrary.dll", entry.ToolTipText);
		entry.ShowModuleNames = true;
		Assert.Contains("Module: SampleLibrary.dll", entry.ToolTipText);
		entry.ShowModuleNames = false;

		// Persisted fields round-trip through the serializer/settings model.
		var saved = new SavedBookmark
		{
			AssemblyPath = "/tmp/a.dll",
			DocumentTitle = entry.DocumentTitle,
			MemberKind = entry.MemberKind,
			MemberName = entry.MemberName,
			DeclaringType = entry.DeclaringType,
			Namespace = entry.Namespace,
			ReturnType = entry.ReturnType,
			ParameterTypes = entry.ParameterTypes.ToList(),
			ParameterNames = entry.ParameterNames.ToList(),
		};
		var json = BookmarksSerializer.Serialize(new[] { saved }, xml: false);
		var restored = BookmarksSerializer.Deserialize(json, xml: false).Single();
		Assert.Equal("TaskBoard", restored.DeclaringType);
		Assert.Equal("DnSpy.SampleLibrary", restored.Namespace);
		Assert.Equal("System.Threading.Tasks.Task`1<System.String>", restored.ReturnType);
		Assert.Equal(new[] { "System.Int32", "System.Threading.CancellationToken" }, restored.ParameterTypes);
		Assert.Equal(new[] { "count", "ct" }, restored.ParameterNames);
		var xml = BookmarksSerializer.Serialize(new[] { saved }, xml: true);
		var restoredXml = BookmarksSerializer.Deserialize(xml, xml: true).Single();
		Assert.Equal("BuildReportAsync", restoredXml.MemberName);
		Assert.Equal(new[] { "count", "ct" }, restoredXml.ParameterNames);
	}

	[AvaloniaFact]
	public void DisassemblerSettings_PreviewAndPageAreLiveAndPersisted()
	{
		var previous = CultureService.CurrentCode;
		try
		{
			CultureService.Apply("en");
			var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-disasm-" + Guid.NewGuid().ToString("N"));
			try
			{
				var settings = new SettingsService(profile);
				var load = settings.Load();
				Assert.Equal("Masm", load.DisassemblerSyntax);
				Assert.True(load.DisassemblerShowInstructionAddress);
				var vm = new MainWindowViewModel(settings, new HeadlessDialogService());
				try
				{
					var dialog = new SettingsDialog(vm);
					dialog.Show();
					ForceRender(dialog);
					try
					{
						Assert.True(dialog.SelectCategoryByKey("disassembler.general"));
						ForceRender(dialog);
						var preview = dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
							.FirstOrDefault(t => t.Name == "DisassemblerPreviewText")
							?? dialog.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(t => (t.Text ?? "").Contains("mov", StringComparison.Ordinal));
						Assert.NotNull(preview);
						Assert.Contains("mov eax, dword ptr [rbp-8]", preview!.Text);
						Assert.Contains("loc_1000:", preview.Text);
						Assert.Contains("// ldloc.0", preview.Text);

						// Switch syntax to GAS: live preview and working settings update.
						var combo = dialog.GetVisualDescendants().OfType<ComboBox>()
							.FirstOrDefault(c => c.Items.OfType<string>().Any(s => s.Contains("Masm", StringComparison.Ordinal)));
						Assert.NotNull(combo);
						combo!.SelectedIndex = 2;
						Dispatcher.UIThread.RunJobs();
						Assert.Equal("Gas", dialog.WorkingSettings.DisassemblerSyntax);
						Assert.Contains("movl -8(%rbp), %eax", preview.Text);

						// Toggle address/bytes/IL/labels and assert preview changes.
						var labels = dialog.GetVisualDescendants().OfType<CheckBox>()
							.FirstOrDefault(c => (c.Content as string) == "Add labels");
						Assert.NotNull(labels);
						labels!.IsChecked = false;
						Dispatcher.UIThread.RunJobs();
						Assert.False(dialog.WorkingSettings.DisassemblerAddLabels);
						Assert.DoesNotContain("loc_1000:", preview.Text);

						Assert.True(dialog.SaveSettings());
						var store = DisassemblerSettingsStore.Current;
						Assert.Equal(DisassemblySyntaxStyle.Gas, store.SyntaxStyle);
						Assert.False(store.AddLabels);
					}
					finally
					{
						if (dialog.IsVisible) dialog.Close();
						Dispatcher.UIThread.RunJobs();
					}
					var reloaded = new SettingsService(profile).Load();
					Assert.Equal("Gas", reloaded.DisassemblerSyntax);
					Assert.False(reloaded.DisassemblerAddLabels);
				}
				finally
				{
					vm.Workspace.Dispose();
				}
			}
			finally
			{
				try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
			}
		}
		finally
		{
			CultureService.Apply(previous);
			Dispatcher.UIThread.RunJobs();
		}
	}

	[Fact]
	public void AvailableCultures_AlwaysIncludesExplicitEnglish()
	{
		var cultures = CultureService.AvailableCultures;
		Assert.Contains(cultures, c => c.Code == "");
		Assert.Equal(1, cultures.Count(c => string.Equals(c.Code, "en", StringComparison.OrdinalIgnoreCase)));
		Assert.Contains(cultures, c => string.Equals(c.Code, "de", StringComparison.OrdinalIgnoreCase));
		Assert.Equal("English", cultures.Single(c => string.Equals(c.Code, "en", StringComparison.OrdinalIgnoreCase)).DisplayName);
	}

	[AvaloniaFact]
	public void EmptyCulture_ResolvesOperatingSystemLocaleCatalog()
	{
		var previous = CultureService.CurrentCode;
		try
		{
			Assert.True(CultureService.Apply("de"));
			var german = CultureService.GetString("Menu_Edit");
			Assert.True(CultureService.Apply("en"));
			var english = CultureService.GetString("Menu_Edit");
			Assert.NotEqual(german, english);

			Assert.True(CultureService.Apply("", new CultureInfo("de-DE")));
			Assert.Equal("", CultureService.CurrentCode);
			Assert.Equal("de", CultureService.ResolvedCatalogCode);
			Assert.Equal(german, CultureService.GetString("Menu_Edit"));
			Assert.Equal("fr", CultureService.ResolveCatalogCode("fr-CA"));

			Assert.True(CultureService.Apply("", new CultureInfo("en-US")));
			Assert.Equal("", CultureService.CurrentCode);
			Assert.Equal("en", CultureService.ResolvedCatalogCode);
			Assert.Equal(english, CultureService.GetString("Menu_Edit"));
		}
		finally
		{
			if (string.IsNullOrEmpty(previous))
				CultureService.Apply("", CultureInfo.InstalledUICulture);
			else
				CultureService.Apply(previous);
		}
	}

	[AvaloniaFact]
	public void CultureChange_RefreshesCachedToolWindowTitlesAndDynamicShellStrings()
	{
		var previous = CultureService.CurrentCode;
		try
		{
			CultureService.Apply("en");
			using var session = new Session();
			ForceRender(session.Window);
			var output = session.Vm.ToolWindows.First(t => t.Id == MainWindowViewModel.ToolWindowIds.Output);
			Assert.Equal("Output", output.Title);
			var englishDockHeader = session.Vm.DockHeaderTitle;
			var englishTooltip = session.Vm.FullScreenButtonToolTip;

			CultureService.Apply("de");
			Dispatcher.UIThread.RunJobs();
			ForceRender(session.Window);
			Assert.Equal("Ausgabe", output.Title);
			Assert.Contains(session.Window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Ausgabe");
			Assert.NotEqual(englishDockHeader, session.Vm.DockHeaderTitle);
			Assert.Equal("Vollbildmodus (Umschalt+Alt+Eingabe)", session.Vm.FullScreenButtonToolTip);
			Assert.NotEqual(englishTooltip, session.Vm.FullScreenButtonToolTip);
		}
		finally
		{
			if (string.IsNullOrEmpty(previous))
				CultureService.Apply("", CultureInfo.InstalledUICulture);
			else
				CultureService.Apply(previous);
			Dispatcher.UIThread.RunJobs();
		}
	}
}
