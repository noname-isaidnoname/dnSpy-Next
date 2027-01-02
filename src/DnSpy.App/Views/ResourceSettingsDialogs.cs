using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Generic resource element settings dialog (baseline ResourceElementDlg).</summary>
public sealed class ResourceElementSettingsDialog : Window
{
	private readonly ResourceElementSettingsViewModel _vm;
	private readonly Func<ResourceElementSettingsViewModel, ResourceElementOptions?> _apply;
	private readonly TextBlock _error;

	public ResourceElementSettingsDialog(ResourceElementSettingsViewModel vm, Func<ResourceElementSettingsViewModel, ResourceElementOptions?> apply)
	{
		_vm = vm;
		_apply = apply;
		Title = Localization.T("Edit Resource");
		Width = 500;
		Height = 360;
		MinWidth = 420;
		MinHeight = 280;
		DataContext = _vm;

		var nameBox = new TextBox { Text = _vm.Name, PlaceholderText = Localization.T("Element name") };
		nameBox.TextChanged += (_, _) => _vm.Name = nameBox.Text ?? string.Empty;
		var typeCombo = new ComboBox { ItemsSource = _vm.TypeNames, SelectedIndex = _vm.TypeIndex, IsEnabled = _vm.CanChangeType, HorizontalAlignment = HorizontalAlignment.Stretch };
		typeCombo.SelectionChanged += (_, _) => { if (_vm.CanChangeType) _vm.TypeIndex = typeCombo.SelectedIndex; };
		var valueBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = _vm.ValueText, MinHeight = 80 };
		valueBox.TextChanged += (_, _) => _vm.ValueText = valueBox.Text ?? string.Empty;
		var dataBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = _vm.DataHex, Height = 100, PlaceholderText = Localization.T("Hex bytes") };
		dataBox.TextChanged += (_, _) => _vm.DataHex = dataBox.Text ?? string.Empty;
		var serializedTypeBox = new TextBox { Text = _vm.SerializedTypeName, PlaceholderText = Localization.T("Assembly-qualified type name") };
		serializedTypeBox.TextChanged += (_, _) => _vm.SerializedTypeName = serializedTypeBox.Text ?? string.Empty;
		var formatCombo = new ComboBox { ItemsSource = _vm.SerializationFormatNames, SelectedIndex = _vm.FormatIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
		formatCombo.SelectionChanged += (_, _) => _vm.FormatIndex = formatCombo.SelectedIndex;

		var panel = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
		panel.Children.Add(new TextBlock { Text = Localization.T("Name") });
		panel.Children.Add(nameBox);
		panel.Children.Add(new TextBlock { Text = Localization.T("Type") });
		panel.Children.Add(typeCombo);
		var valueLabel = new TextBlock { Text = Localization.T("Value") };
		var dataLabel = new TextBlock { Text = Localization.T("Data (hex)") };
		var serializedLabel = new TextBlock { Text = Localization.T("Serialized type name") };
		var formatLabel = new TextBlock { Text = Localization.T("Serialization format") };
		panel.Children.Add(valueLabel);
		panel.Children.Add(valueBox);
		panel.Children.Add(serializedLabel);
		panel.Children.Add(serializedTypeBox);
		panel.Children.Add(formatLabel);
		panel.Children.Add(formatCombo);
		panel.Children.Add(dataLabel);
		panel.Children.Add(dataBox);
		_error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
		panel.Children.Add(_error);

		void Sync()
		{
			valueBox.IsVisible = _vm.IsString || _vm.IsPrimitive;
			valueLabel.IsVisible = valueBox.IsVisible;
			serializedTypeBox.IsVisible = _vm.IsSerialized;
			serializedLabel.IsVisible = _vm.IsSerialized;
			formatCombo.IsVisible = _vm.IsSerialized;
			formatLabel.IsVisible = _vm.IsSerialized;
			dataBox.IsVisible = _vm.IsRawBytes || _vm.IsSerialized;
			dataLabel.IsVisible = dataBox.IsVisible;
		}
		Sync();

		var resetButton = new Button { Name = "ResetButton", Content = Localization.T("Reset") };
		var okButton = new Button { Content = Localization.T("OK"), IsDefault = true, MinWidth = 84 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 84 };
		resetButton.Click += (_, _) =>
		{
			_vm.Reset();
			nameBox.Text = _vm.Name;
			typeCombo.SelectedIndex = _vm.TypeIndex;
			valueBox.Text = _vm.ValueText;
			dataBox.Text = _vm.DataHex;
			serializedTypeBox.Text = _vm.SerializedTypeName;
			formatCombo.SelectedIndex = _vm.FormatIndex;
			_error.Text = string.Empty;
			Sync();
		};
		okButton.Click += (_, _) =>
		{
			var opts = _apply(_vm);
			if (opts is null)
			{
				_error.Text = _vm.ValidationError ?? Localization.T("Invalid resource data.");
				return;
			}
			Close(true);
		};
		cancelButton.Click += (_, _) => Close(false);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(resetButton);
		buttons.Children.Add(okButton);
		buttons.Children.Add(cancelButton);
		panel.Children.Add(buttons);
		Content = new ScrollViewer { Content = panel };
	}

	public ResourceElementSettingsViewModel ViewModel => _vm;
}

/// <summary>Image resource element settings dialog (baseline ImageResourceElementDlg).</summary>
public sealed class ImageResourceElementSettingsDialog : Window
{
	private readonly ImageResourceElementSettingsViewModel _vm;
	private readonly Func<ImageResourceElementSettingsViewModel, ResourceElementOptions?> _apply;
	private readonly TextBlock _error;
	private readonly Image _preview;
	private readonly TextBlock _info;

	public ImageResourceElementSettingsDialog(ImageResourceElementSettingsViewModel vm, Func<ImageResourceElementSettingsViewModel, ResourceElementOptions?> apply)
	{
		_vm = vm;
		_apply = apply;
		Title = Localization.T("Edit Resource");
		Width = 500;
		Height = 360;
		MinWidth = 420;
		MinHeight = 280;
		DataContext = _vm;

		var nameBox = new TextBox { Text = _vm.Name, PlaceholderText = Localization.T("Element name") };
		nameBox.TextChanged += (_, _) => _vm.Name = nameBox.Text ?? string.Empty;
		_info = new TextBlock { Text = _vm.DataString };
		_error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
		_preview = new Image { Height = 160, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Source = _vm.Preview };
		var pickButton = new Button { Content = Localization.T("Pick Image File…") };
		pickButton.Click += async (_, _) =>
		{
			var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
			{
				AllowMultiple = false,
				Title = Localization.T("Pick Image"),
				FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
			});
			var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
			if (string.IsNullOrWhiteSpace(path))
				return;
			try { _vm.SetImageBytes(await File.ReadAllBytesAsync(path)); }
			catch (Exception ex) { _error.Text = ex.Message; }
			Refresh();
		};
		var panel = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
		panel.Children.Add(new TextBlock { Text = Localization.T("Name") });
		panel.Children.Add(nameBox);
		panel.Children.Add(_info);
		panel.Children.Add(pickButton);
		panel.Children.Add(_preview);
		panel.Children.Add(_error);

		void Refresh()
		{
			_info.Text = _vm.DataString;
			_preview.Source = _vm.Preview;
			_error.Text = _vm.DisplayError ?? string.Empty;
		}
		var resetButton = new Button { Name = "ResetButton", Content = Localization.T("Reset") };
		var okButton = new Button { Content = Localization.T("OK"), IsDefault = true, MinWidth = 84 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 84 };
		okButton.Click += (_, _) =>
		{
			var opts = _apply(_vm);
			if (opts is null)
			{
				_error.Text = _vm.DisplayError ?? Localization.T("New data must be an image.");
				return;
			}
			Close(true);
		};
		cancelButton.Click += (_, _) => Close(false);
		resetButton.Click += (_, _) =>
		{
			_vm.Reset();
			nameBox.Text = _vm.Name;
			Refresh();
		};
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(resetButton);
		buttons.Children.Add(okButton);
		buttons.Children.Add(cancelButton);
		panel.Children.Add(buttons);
		Content = panel;
	}

	public ImageResourceElementSettingsViewModel ViewModel => _vm;
}

/// <summary>ImageListStreamer creation/edit dialog (baseline ImageListDlg).</summary>
public sealed class ImageListDialog : Window
{
	private readonly ImageListSettingsViewModel _vm;
	private readonly Func<ImageListSettingsViewModel, ResourceElementOptions?> _apply;
	private readonly TextBox _nameBox;
	private readonly ComboBox _colorDepthCombo;
	private readonly TextBox _transparentBox;
	private readonly TextBox _widthBox;
	private readonly TextBox _heightBox;
	private readonly ListBox _list;
	private readonly TextBlock _error;

	public ImageListDialog(ImageListSettingsViewModel vm, Func<ImageListSettingsViewModel, ResourceElementOptions?> apply, string? title = null)
	{
		_vm = vm;
		_apply = apply;
		Title = title is null ? Localization.T("Create System.Windows.Forms.ImageListStreamer Resource") : Localization.T(title);
		Width = 380;
		Height = 430;
		MinWidth = 320;
		MinHeight = 300;
		DataContext = _vm;

		_nameBox = new TextBox { Name = "nameTextBox", Text = _vm.Name };
		_nameBox.TextChanged += (_, _) => _vm.Name = _nameBox.Text ?? string.Empty;
		_colorDepthCombo = new ComboBox { Name = "colorDepthComboBox", ItemsSource = _vm.ColorDepthItems, SelectedIndex = _vm.ColorDepthIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
		_colorDepthCombo.SelectionChanged += (_, _) => { _vm.ColorDepthIndex = _colorDepthCombo.SelectedIndex; RefreshError(); };
		_transparentBox = new TextBox { Name = "transpColorTextBox", Text = _vm.TransparentColorText };
		_transparentBox.TextChanged += (_, _) => { _vm.TransparentColorText = _transparentBox.Text ?? string.Empty; RefreshError(); };
		_widthBox = new TextBox { Name = "withTextBox", Text = _vm.WidthText, Width = 70 };
		_widthBox.TextChanged += (_, _) => { _vm.WidthText = _widthBox.Text ?? string.Empty; RefreshError(); };
		_heightBox = new TextBox { Name = "heightTextBox", Text = _vm.HeightText, Width = 70 };
		_heightBox.TextChanged += (_, _) => { _vm.HeightText = _heightBox.Text ?? string.Empty; RefreshError(); };

		var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		sizeRow.Children.Add(_widthBox);
		sizeRow.Children.Add(new TextBlock { Text = "x", VerticalAlignment = VerticalAlignment.Center });
		sizeRow.Children.Add(_heightBox);

		_error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
		_list = new ListBox { ItemsSource = _vm.Images, MinHeight = 140 };
		_list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ImageListSourceItemViewModel>((item, _) =>
		{
			var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			row.Children.Add(new Image { Source = item.Preview, Width = 32, Height = 32, Stretch = Stretch.Uniform });
			row.Children.Add(new TextBlock { Text = item.Info, VerticalAlignment = VerticalAlignment.Center });
			return row;
		}, true);

		var addButton = new Button { Content = Localization.T("Add Image…") };
		addButton.Click += async (_, _) =>
		{
			var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
			{
				AllowMultiple = true,
				Title = Localization.T("Add ImageList Images"),
				FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
			});
			foreach (var file in files)
			{
				var path = file.TryGetLocalPath();
				if (string.IsNullOrWhiteSpace(path))
					continue;
				try { _vm.AddImageFile(path); }
				catch (Exception ex) { _error.Text = ex.Message; }
			}
			Refresh();
		};
		var removeButton = new Button { Content = Localization.T("Remove") };
		removeButton.Click += (_, _) =>
		{
			if (_list.SelectedIndex >= 0)
				_vm.RemoveImageAt(_list.SelectedIndex);
			Refresh();
		};
		var upButton = new Button { Content = Localization.T("Move Up") };
		upButton.Click += (_, _) => { if (_list.SelectedIndex >= 0) { _vm.MoveImage(_list.SelectedIndex, -1); Refresh(); } };
		var downButton = new Button { Content = Localization.T("Move Down") };
		downButton.Click += (_, _) => { if (_list.SelectedIndex >= 0) { _vm.MoveImage(_list.SelectedIndex, 1); Refresh(); } };
		var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		listButtons.Children.Add(addButton);
		listButtons.Children.Add(removeButton);
		listButtons.Children.Add(upButton);
		listButtons.Children.Add(downButton);

		var form = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("Auto,*"),
			RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
			ColumnSpacing = 6,
			RowSpacing = 5,
		};
		void AddField(int row, string label, Control control)
		{
			var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
			Grid.SetRow(text, row); Grid.SetColumn(text, 0);
			Grid.SetRow(control, row); Grid.SetColumn(control, 1);
			form.Children.Add(text);
			form.Children.Add(control);
		}
		AddField(0, Localization.T("Name"), _nameBox);
		AddField(1, Localization.T("Color depth"), _colorDepthCombo);
		AddField(2, Localization.T("Transparent color"), _transparentBox);
		AddField(3, Localization.T("Size"), sizeRow);

		var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"), Margin = new Thickness(12) };
		Grid.SetRow(form, 0); root.Children.Add(form);
		Grid.SetRow(listButtons, 1); root.Children.Add(listButtons);
		Grid.SetRow(_list, 2); root.Children.Add(_list);
		Grid.SetRow(_error, 3); root.Children.Add(_error);

		var resetButton = new Button { Content = Localization.T("Reset") };
		var okButton = new Button { Content = Localization.T("OK"), IsDefault = true, MinWidth = 84 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 84 };
		okButton.Click += (_, _) =>
		{
			var opts = _apply(_vm);
			if (opts is null)
			{
				_error.Text = _vm.Error ?? Localization.T("Invalid image list.");
				return;
			}
			Close(true);
		};
		cancelButton.Click += (_, _) => Close(false);
		resetButton.Click += (_, _) =>
		{
			_vm.Reset();
			_nameBox.Text = _vm.Name;
			_colorDepthCombo.SelectedIndex = _vm.ColorDepthIndex;
			_transparentBox.Text = _vm.TransparentColorText;
			_widthBox.Text = _vm.WidthText;
			_heightBox.Text = _vm.HeightText;
			Refresh();
		};
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(resetButton);
		buttons.Children.Add(okButton);
		buttons.Children.Add(cancelButton);
		Grid.SetRow(buttons, 4); root.Children.Add(buttons);
		Content = root;

		void Refresh()
		{
			_list.ItemsSource = null;
			_list.ItemsSource = _vm.Images;
			RefreshError();
		}
		RefreshError();
	}

	public ImageListSettingsViewModel ViewModel => _vm;

	public void RefreshError() => _error.Text = _vm.Error ?? string.Empty;

	public void RefreshAll()
	{
		_nameBox.Text = _vm.Name;
		_colorDepthCombo.SelectedIndex = _vm.ColorDepthIndex;
		_transparentBox.Text = _vm.TransparentColorText;
		_widthBox.Text = _vm.WidthText;
		_heightBox.Text = _vm.HeightText;
		RefreshError();
	}
}
