using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>Save / Don't Save / Cancel prompt for modified documents (baseline AskSaveFile).</summary>
public sealed class UnsavedChangesDialog : Window
{
	public UnsavedChangesDialog(string title, string message)
	{
		Title = title;
		Width = 430;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;

		var icon = new Image { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Top };
		try { icon.Source = new Bitmap(AssetLoader.Open(new Uri("avares://dnSpy/Assets/Icons/StatusWarning.16.16.png"))); }
		catch { icon.IsVisible = false; }
		var heading = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13 };
		var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
		var text = new StackPanel { Spacing = 6 };
		text.Children.Add(heading);
		text.Children.Add(body);
		var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Avalonia.Thickness(16) };
		content.Children.Add(icon);
		content.Children.Add(text);

		var saveButton = new Button { Content = Localization.T("Save"), MinWidth = 84, IsDefault = true, Classes = { "accent" } };
		var dontSaveButton = new Button { Content = Localization.T("Don't Save"), MinWidth = 96 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		saveButton.Click += (_, _) => Close(UnsavedChangesAction.Save);
		dontSaveButton.Click += (_, _) => Close(UnsavedChangesAction.DontSave);
		cancelButton.Click += (_, _) => Close(UnsavedChangesAction.Cancel);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Avalonia.Thickness(16, 0, 16, 14) };
		buttons.Children.Add(dontSaveButton);
		buttons.Children.Add(saveButton);
		buttons.Children.Add(cancelButton);

		var root = new StackPanel();
		root.Children.Add(content);
		root.Children.Add(buttons);
		Content = root;
	}

	public string TitleText => Title ?? string.Empty;

	public void ChooseSave() => Close(UnsavedChangesAction.Save);
	public void ChooseDontSave() => Close(UnsavedChangesAction.DontSave);
	public void ChooseCancel() => Close(UnsavedChangesAction.Cancel);
}
