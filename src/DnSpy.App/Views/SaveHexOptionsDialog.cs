using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline SaveHexOptionsDlg (filename + browse + Save/Cancel).</summary>
public sealed class SaveHexOptionsDialog : Window
{
	private readonly SaveHexOptionsViewModel _vm;
	private readonly TextBox _fileNameBox;
	private readonly TextBlock _errorText;

	public SaveHexOptionsDialog(SaveHexOptionsViewModel vm)
	{
		_vm = vm;
		Title = Localization.T("Save Hex");
		Width = 520;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = _vm;

		_fileNameBox = new TextBox { Text = _vm.FileName, HorizontalAlignment = HorizontalAlignment.Stretch };
		_fileNameBox.TextChanged += (_, _) => _vm.FileName = _fileNameBox.Text ?? string.Empty;
		var browse = new Button { Content = Localization.T("Browse…"), MinWidth = 84 };
		browse.Click += async (_, _) =>
		{
			try { await _vm.PickFileNameAsync(); }
			catch (Exception ex) { _vm.SetError(ex.Message); }
			_fileNameBox.Text = _vm.FileName;
			UpdateError();
		};
		var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
		row.Children.Add(_fileNameBox);
		Grid.SetColumn(browse, 1);
		row.Children.Add(browse);
		_errorText = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };

		var saveButton = new Button { Content = Localization.T("Save"), IsDefault = true, MinWidth = 84 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 84 };
		saveButton.Click += async (_, _) => await SaveAsync();
		cancelButton.Click += (_, _) => Close(false);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(saveButton);
		buttons.Children.Add(cancelButton);

		var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
		panel.Children.Add(new TextBlock { Text = Localization.T("File name") });
		panel.Children.Add(row);
		panel.Children.Add(_errorText);
		panel.Children.Add(buttons);
		Content = panel;
		UpdateError();
	}

	public SaveHexOptionsViewModel ViewModel => _vm;
	public bool Saved { get; private set; }

	public Task<bool> SaveAsync()
	{
		if (_vm.HasError)
		{
			UpdateError();
			return Task.FromResult(false);
		}
		if (string.IsNullOrWhiteSpace(_vm.FileName))
		{
			_vm.SetError(Localization.T("Missing filename"));
			UpdateError();
			return Task.FromResult(false);
		}
		Saved = true;
		Close(true);
		return Task.FromResult(true);
	}

	private void UpdateError()
	{
		var text = _vm.DisplayError;
		_errorText.Text = text ?? string.Empty;
		_errorText.IsVisible = !string.IsNullOrEmpty(text);
	}
}
