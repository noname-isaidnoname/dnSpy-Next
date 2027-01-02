using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Rich About dialog: version/build info, loaded extensions and CREDITS.md contents.</summary>
public partial class AboutDialog : Window
{
	private MainWindowViewModel? _main;

	public AboutDialog()
	{
		Localization.EnsureResources();
		InitializeComponent();
		RefreshVersionText();
		CultureService.Changed += OnCultureChanged;
		Closed += (_, _) => CultureService.Changed -= OnCultureChanged;
	}

	private void OnCultureChanged(object? sender, EventArgs e)
	{
		if (Dispatcher.UIThread.CheckAccess())
			RefreshVersionText();
		else
			Dispatcher.UIThread.Post(RefreshVersionText);
	}

	private void RefreshVersionText()
	{
		var label = string.Format(Localization.KeyText("Recreated_0531", "dnSpy Next {0}"), ProductInfo.Version);
		VersionHeaderText.Text = label;
		VersionInfoText.Text = label;
	}

	public AboutDialog(MainWindowViewModel main) : this()
	{
		ArgumentNullException.ThrowIfNull(main);
		_main = main;
		RuntimeText.Text = string.Format(Localization.T(".NET {0} · {1}"), Environment.Version, System.Runtime.InteropServices.RuntimeInformation.OSDescription);
		DecompilerText.Text = DecompilerService.Version;
		ProfileText.Text = main.SettingsService.ProfileDirectory;
		BuildLoadedFiles(main);
		CreditsTextBlock.Text = LoadCredits();
	}

	public string CreditsText => CreditsTextBlock.Text ?? "";

	private void BuildLoadedFiles(MainWindowViewModel main)
	{
		LoadedFilesPanel.Children.Add(FileCard(ProductInfo.Name, ProductInfo.Version, Localization.T("Cross-platform .NET assembly explorer, decompiler and debugger."),
			"dnSpy Next", typeof(AboutDialog).Assembly.Location));
		foreach (var extension in main.Extensions.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
		{
			var description = extension.Description ?? "";
			if (description.Length > 128)
				description = description[..127] + "…";
			string path = "";
			try
			{
				var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
					string.Equals(a.GetName().Name, extension.AssemblyName, StringComparison.OrdinalIgnoreCase));
				path = assembly?.Location ?? "";
				if (string.IsNullOrEmpty(path) && !string.IsNullOrWhiteSpace(extension.AssemblyName))
				{
					var candidate = Path.Combine(AppContext.BaseDirectory, extension.AssemblyName + ".dll");
					if (File.Exists(candidate))
						path = candidate;
				}
			}
			catch { }
			var details = string.IsNullOrWhiteSpace(path) ? extension.AssemblyName : $"{extension.AssemblyName} · {path}";
			LoadedFilesPanel.Children.Add(FileCard(extension.Name, extension.Version, description, extension.Id, details));
		}
	}

	public string BuildInfoText()
	{
		var sb = new System.Text.StringBuilder();
		sb.AppendLine($"dnSpy Next {ProductInfo.Version}");
		sb.AppendLine(RuntimeText.Text ?? "");
		sb.AppendLine(DecompilerText.Text ?? "");
		sb.AppendLine(string.Format(Localization.T("Profile: {0}"), ProfileText.Text ?? ""));
		foreach (var child in LoadedFilesPanel.Children)
		{
			if (child is StackPanel panel)
			{
				foreach (var tb in panel.Children.OfType<TextBlock>())
					sb.AppendLine(tb.Text);
			}
		}
		sb.AppendLine();
		sb.AppendLine(ProductInfo.RepositoryUrl);
		return sb.ToString();
	}

	private async void CheckUpdates_Click(object? sender, RoutedEventArgs e)
	{
		if (_main is null)
			return;
		UpdateStatusText.Text = Localization.T("Checking for updates…");
		CheckUpdatesButton.IsEnabled = false;
		try
		{
			var result = await new UpdateService().CheckForUpdatesAsync();
			if (!result.Success)
			{
				UpdateStatusText.Text = string.Format(Localization.T("Update check failed: {0}"), result.Error);
				return;
			}
			var info = result.Info!;
			if (!result.IsNewer)
			{
				UpdateStatusText.Text = string.Format(Localization.T("Running the latest version (v{0})."), UpdateService.CurrentVersion);
				return;
			}
			UpdateStatusText.Text = string.Format(Localization.T("New version v{0} available."), info.Version);
			await _main.Dialogs.ShowMessageAsync(Localization.T("Update Available"),
				string.Format(Localization.T("A newer version v{0} is available.\n{1}"), info.Version, info.HtmlUrl));
		}
		finally
		{
			CheckUpdatesButton.IsEnabled = true;
		}
	}

	private async void CopyInfo_Click(object? sender, RoutedEventArgs e)
	{
		var text = BuildInfoText();
		UpdateStatusText.Text = Localization.T("Copied version and extension info.");
		try
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				await clipboard.SetTextAsync(text);
		}
		catch
		{
			// clipboard is best effort
		}
	}

	private static Control FileCard(string name, string version, string description, string? id = null, string? details = null)
	{
		var panel = new StackPanel { Spacing = 1 };
		panel.Children.Add(new TextBlock
		{
			Text = $"{name} ({version})" + (string.IsNullOrWhiteSpace(id) ? "" : $"  [{id}]"),
			FontWeight = FontWeight.SemiBold,
			FontSize = 12.5,
		});
		if (!string.IsNullOrWhiteSpace(details))
		{
			var detailsBlock = new TextBlock
			{
				Text = details,
				FontFamily = new FontFamily("DejaVu Sans Mono, monospace"),
				FontSize = 10.5,
				Foreground = new ImmutableSolidColorBrush(ThemeManager.Current.TextMuted),
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
			ToolTip.SetTip(detailsBlock, details);
			panel.Children.Add(detailsBlock);
		}
		panel.Children.Add(new TextBlock
		{
			Text = description,
			FontSize = 11.5,
			Foreground = new ImmutableSolidColorBrush(ThemeManager.Current.TextSecondary),
			TextWrapping = TextWrapping.Wrap,
		});
		return panel;
	}

	private static string LoadCredits()
	{
		try
		{
			foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
			{
				var dir = start;
				for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
				{
					var candidate = Path.Combine(dir, "CREDITS.md");
					if (File.Exists(candidate))
						return File.ReadAllText(candidate);
					var parent = Path.GetDirectoryName(dir);
					if (string.Equals(parent, dir, StringComparison.Ordinal))
						break;
					dir = parent;
				}
			}
		}
		catch
		{
			// fall through to embedded credits
		}
		Localization.EnsureResources();
		return Localization.T("dnSpy Next is an independent cross-platform rebuild inspired by dnSpy / dnSpyEx (GPLv3).") + "\n" +
		       "ICSharpCode.Decompiler 11.3 (MIT) · dnlib 4.5.0 (MIT) · Avalonia 12.2.2 (MIT) · AvaloniaEdit 12.0.0 (MIT)\n" +
		       "Roslyn 5.13.0 (MIT) · Microsoft.NETCore.ILAsm 11.0.1 (MIT) · netcoredbg 3.2.0 (MIT)\n" +
		       "Microsoft.Diagnostics.NETCore.Client (MIT) · xUnit.net (Apache-2.0) · Inter font (SIL OFL 1.1)";
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
