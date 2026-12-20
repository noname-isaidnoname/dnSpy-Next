using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Rich About dialog: version/build info, loaded extensions and CREDITS.md contents.</summary>
public partial class AboutDialog : Window
{
	public AboutDialog()
	{
		InitializeComponent();
	}

	public AboutDialog(MainWindowViewModel main) : this()
	{
		ArgumentNullException.ThrowIfNull(main);
		RuntimeText.Text = $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
		DecompilerText.Text = DecompilerService.Version;
		ProfileText.Text = main.SettingsService.ProfileDirectory;
		BuildLoadedFiles(main);
		CreditsTextBlock.Text = LoadCredits();
	}

	public string CreditsText => CreditsTextBlock.Text ?? "";

	private void BuildLoadedFiles(MainWindowViewModel main)
	{
		LoadedFilesPanel.Children.Add(FileCard("dnSpy Next", "1.0.0", "Native cross-platform .NET assembly explorer, decompiler and debugger."));
		foreach (var extension in main.Extensions.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
		{
			var description = extension.Description ?? "";
			if (description.Length > 128)
				description = description[..127] + "…";
			LoadedFilesPanel.Children.Add(FileCard(extension.Name, extension.Version, description));
		}
	}

	private static Control FileCard(string name, string version, string description)
	{
		var panel = new StackPanel { Spacing = 1 };
		panel.Children.Add(new TextBlock
		{
			Text = $"{name} ({version})",
			FontWeight = FontWeight.SemiBold,
			FontSize = 12.5,
		});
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
		return "dnSpy Next is an independent native rebuild inspired by dnSpy / dnSpyEx (GPLv3).\n" +
		       "ICSharpCode.Decompiler 11.3 (MIT) · dnlib 4.5.0 (MIT) · Avalonia 12.2.2 (MIT) · AvaloniaEdit 12.0.0 (MIT)\n" +
		       "Roslyn 5.13.0 (MIT) · Microsoft.NETCore.ILAsm 11.0.1 (MIT) · netcoredbg 3.2.0 (MIT)\n" +
		       "Microsoft.Diagnostics.NETCore.Client (MIT) · xUnit.net (Apache-2.0) · Inter font (SIL OFL 1.1)";
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
