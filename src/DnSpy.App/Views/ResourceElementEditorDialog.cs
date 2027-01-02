using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>
/// Dialog for editing .resources elements: element list, type-specific value editors (string,
/// primitives, byte array/stream hex, serialized type) plus image preview and ImageListStreamer
/// frame editing (replace/add/remove frame from image files).
/// </summary>
public sealed class ResourceElementEditorDialog : Window
{
	private readonly ResourceElementEditorViewModel _vm;
	private readonly Func<ResourceElementEditorViewModel, bool>? _apply;
	private readonly ListBox _list;
	private readonly TextBox _nameBox;
	private readonly ComboBox _typeCombo;
	private readonly TextBox _valueBox;
	private readonly TextBox _dataBox;
	private readonly TextBox _serializedTypeBox;
	private readonly ComboBox _formatCombo;
	private readonly Image _imagePreview;
	private readonly StackPanel _imageListPanel;
	private readonly ListBox _imageListFrameList;
	private readonly Image _imageListFramePreview;
	private readonly TextBlock _readOnlyText;
	private readonly TextBlock _errorText;
	private readonly Button _saveButton;
	private readonly ComboBox _addTypeCombo;
	private readonly TextBlock _resourceNameText;
	private bool _syncing;

	public ResourceElementEditorDialog(ResourceElementEditorViewModel viewModel, Func<ResourceElementEditorViewModel, bool>? apply = null)
	{
		_vm = viewModel;
		_apply = apply;
		Title = Localization.T(string.IsNullOrEmpty(_vm.ExistingResourceName) ? "Create Resource Elements" : "Edit Resource Elements");
		Width = 860;
		Height = 620;
		MinWidth = 640;
		MinHeight = 420;

		_list = new ListBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Stretch };
		_list.SelectionChanged += (_, _) => {
			if (_syncing)
				return;
			_vm.SelectedElement = _list.SelectedItem as ResourceElementRowViewModel;
			SyncEditorFromSelection();
		};

		_addTypeCombo = new ComboBox
		{
			ItemsSource = _vm.TypeNames,
			SelectedIndex = (int)Core.ResourceElementType.String,
			Width = 150,
		};
		var addButton = new Button { Content = Localization.T("Add Element") };
		addButton.Click += (_, _) => {
			var type = (Core.ResourceElementType)Math.Clamp(_addTypeCombo.SelectedIndex, 0, _vm.TypeNames.Count - 1);
			_vm.AddElement(type);
			RefreshList();
		};
		var deleteButton = new Button { Content = Localization.T("Delete") };
		deleteButton.Click += (_, _) => {
			_vm.DeleteSelected();
			RefreshList();
		};

		_nameBox = new TextBox { PlaceholderText = Localization.T("Element name") };
		_typeCombo = new ComboBox { ItemsSource = _vm.TypeNames, HorizontalAlignment = HorizontalAlignment.Stretch };
		_valueBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
		_dataBox = new TextBox
		{
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			Height = 90,
			PlaceholderText = Localization.T("Hex bytes (e.g. 89 50 4E 47...)"),
		};
		ScrollViewer.SetVerticalScrollBarVisibility(_dataBox, ScrollBarVisibility.Auto);
		ScrollViewer.SetHorizontalScrollBarVisibility(_dataBox, ScrollBarVisibility.Disabled);
		_serializedTypeBox = new TextBox { PlaceholderText = Localization.T("Assembly-qualified serialized type name") };
		_formatCombo = new ComboBox { ItemsSource = _vm.SerializationFormatNames, HorizontalAlignment = HorizontalAlignment.Stretch };
		_imagePreview = new Image { Height = 120, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
		_imageListFrameList = new ListBox { Height = 60, MinWidth = 180 };
		_imageListFrameList.SelectionChanged += (_, _) => RefreshImageListFramePreview();
		_imageListFramePreview = new Image { Height = 60, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
		var replaceFrameButton = new Button { Content = Localization.T("Replace Frame…") };
		replaceFrameButton.Click += async (_, _) => await PickImageListFrameAsync(replace: true, add: false);
		var addFrameButton = new Button { Content = Localization.T("Add Frame…") };
		addFrameButton.Click += async (_, _) => await PickImageListFrameAsync(replace: false, add: true);
		var removeFrameButton = new Button { Content = Localization.T("Remove Frame") };
		removeFrameButton.Click += (_, _) => {
			if (_vm.SelectedElement is null || _imageListFrameList.SelectedIndex < 0)
				return;
			_vm.RemoveSelectedImageListFrame(_imageListFrameList.SelectedIndex);
			RefreshImageList();
		};
		var imageListButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		imageListButtons.Children.Add(replaceFrameButton);
		imageListButtons.Children.Add(addFrameButton);
		imageListButtons.Children.Add(removeFrameButton);
		var imageListPreviewRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		imageListPreviewRow.Children.Add(_imageListFrameList);
		imageListPreviewRow.Children.Add(_imageListFramePreview);
		_imageListPanel = new StackPanel { Spacing = 4, IsVisible = false };
		_imageListPanel.Children.Add(new TextBlock { Text = Localization.T("ImageList frames") });
		_imageListPanel.Children.Add(imageListButtons);
		_imageListPanel.Children.Add(imageListPreviewRow);
		_readOnlyText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange, IsVisible = false };
		_errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };
		_resourceNameText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };

		var pickImageButton = new Button { Content = Localization.T("Pick Image File…") };
		pickImageButton.Click += async (_, _) => await PickFileAsync(imagesOnly: true);
		var pickDataButton = new Button { Content = Localization.T("Pick File…") };
		pickDataButton.Click += async (_, _) => await PickFileAsync(imagesOnly: false);

		_nameBox.TextChanged += (_, _) => UpdateSelected(r => r.Name = _nameBox.Text ?? string.Empty);
		_typeCombo.SelectionChanged += (_, _) => { if (!_syncing) UpdateSelected(r => r.TypeIndex = _typeCombo.SelectedIndex); SyncEditorFromSelection(); };
		_valueBox.TextChanged += (_, _) => UpdateSelected(r => r.ValueText = _valueBox.Text ?? string.Empty);
		_dataBox.TextChanged += (_, _) => { UpdateSelected(r => r.DataHex = _dataBox.Text ?? string.Empty); RefreshImagePreview(); RefreshImageList(); };
		_serializedTypeBox.TextChanged += (_, _) => { UpdateSelected(r => r.SerializedTypeName = _serializedTypeBox.Text ?? string.Empty); SyncEditorFromSelection(); RefreshImageList(); };
		_formatCombo.SelectionChanged += (_, _) => { if (!_syncing) UpdateSelected(r => r.FormatIndex = _formatCombo.SelectedIndex); };

		var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		addRow.Children.Add(_addTypeCombo);
		addRow.Children.Add(addButton);
		addRow.Children.Add(deleteButton);

		var left = new DockPanel { Width = 240 };
		DockPanel.SetDock(addRow, Dock.Top);
		left.Children.Add(addRow);
		left.Children.Add(_list);

		var form = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
		form.Children.Add(_resourceNameText);
		form.Children.Add(new TextBlock { Text = Localization.T("Name") });
		form.Children.Add(_nameBox);
		form.Children.Add(new TextBlock { Text = Localization.T("Type") });
		form.Children.Add(_typeCombo);
		form.Children.Add(new TextBlock { Text = Localization.T("Value / String") });
		form.Children.Add(_valueBox);
		form.Children.Add(new TextBlock { Text = Localization.T("Serialized type name") });
		form.Children.Add(_serializedTypeBox);
		form.Children.Add(new TextBlock { Text = Localization.T("Serialization format") });
		form.Children.Add(_formatCombo);
		form.Children.Add(new TextBlock { Text = Localization.T("Data (hex)") });
		form.Children.Add(_dataBox);
		var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		pickRow.Children.Add(pickImageButton);
		pickRow.Children.Add(pickDataButton);
		form.Children.Add(pickRow);
		form.Children.Add(_imagePreview);
		form.Children.Add(_imageListPanel);
		form.Children.Add(_readOnlyText);
		form.Children.Add(_errorText);

		var formScroll = new ScrollViewer
		{
			Content = form,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
		};
		var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(12) };
		content.Children.Add(left);
		Grid.SetColumn(formScroll, 1);
		content.Children.Add(formScroll);

		_saveButton = new Button { Content = Localization.T("Save"), IsDefault = true, MinWidth = 84, IsEnabled = !_vm.IsRawFallback };
		_saveButton.Click += async (_, _) => await ApplyAsync();
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 84 };
		cancelButton.Click += (_, _) => Close();
		var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 12, 10) };
		footer.Children.Add(_saveButton);
		footer.Children.Add(cancelButton);

		var root = new DockPanel();
		DockPanel.SetDock(footer, Dock.Bottom);
		root.Children.Add(footer);
		root.Children.Add(content);
		Content = root;

		if (_vm.IsRawFallback)
		{
			_readOnlyText.IsVisible = true;
			_readOnlyText.Text = string.Format(Localization.T("Raw bytes fallback: {0}"), _vm.RawFallbackReason ?? Localization.T("The resource is not a valid .resources container.")) +
				Environment.NewLine + _vm.RawFallbackHex;
		}
		RefreshList();
		Opened += (_, _) => Dispatcher.UIThread.Post(() => _list.Focus(), DispatcherPriority.Input);
	}

	public ResourceElementEditorViewModel ViewModel => _vm;
	public bool Accepted { get; private set; }

	public async Task<bool> ApplyAsync()
	{
		if (_vm.IsRawFallback)
			return false;
		if (_apply is not null)
		{
			bool applied = false;
			try
			{
				applied = await Task.Run(() => _apply(_vm));
			}
			catch (Exception ex)
			{
				_errorText.Text = ex.Message;
				return false;
			}
			if (!applied)
			{
				_errorText.Text = _vm.Error ?? Localization.T("Save failed.");
				return false;
			}
			Accepted = true;
			Close(true);
			return true;
		}
		var result = await Task.Run(_vm.Save);
		if (!result.Success)
		{
			_errorText.Text = result.Error ?? _vm.Error ?? Localization.T("Save failed.");
			return false;
		}
		Accepted = true;
		Close(true);
		return true;
	}

	private void RefreshList()
	{
		_syncing = true;
		try
		{
			_list.ItemsSource = _vm.Elements;
			_list.SelectedItem = _vm.SelectedElement;
			_resourceNameText.Text = string.Format(Localization.T("Resource: {0}"), _vm.ResourceName);
		}
		finally
		{
			_syncing = false;
		}
		SyncEditorFromSelection();
	}

	private void UpdateSelected(Action<ResourceElementRowViewModel> update)
	{
		if (_syncing || _vm.SelectedElement is null)
			return;
		update(_vm.SelectedElement);
	}

	private void SyncEditorFromSelection()
	{
		_syncing = true;
		try
		{
			var row = _vm.SelectedElement;
			bool has = row is not null;
			_nameBox.IsEnabled = has && !_vm.IsRawFallback;
			_typeCombo.IsEnabled = has && !_vm.IsRawFallback && !row!.IsReadOnlyElement;
			if (row is null)
			{
				_nameBox.Text = _valueBox.Text = _dataBox.Text = _serializedTypeBox.Text = string.Empty;
				_imagePreview.Source = null;
				_readOnlyText.IsVisible = _vm.IsRawFallback;
				_saveButton.IsEnabled = false;
				return;
			}
			_nameBox.Text = row.Name;
			_typeCombo.SelectedIndex = row.TypeIndex;
			_valueBox.Text = row.ValueText;
			_valueBox.IsVisible = !row.IsRawBytes && !row.IsSerialized && !row.IsImageListStreamer;
			_valueBox.IsReadOnly = row.IsReadOnlyElement;
			_dataBox.Text = row.DataHex;
			_dataBox.IsVisible = row.IsRawBytes || row.IsSerialized;
			_dataBox.IsReadOnly = row.IsReadOnlyElement;
			_serializedTypeBox.Text = row.SerializedTypeName;
			_serializedTypeBox.IsVisible = row.IsSerialized;
			_serializedTypeBox.IsReadOnly = row.IsReadOnlyElement;
			_formatCombo.SelectedIndex = row.FormatIndex;
			_formatCombo.IsVisible = row.IsSerialized;
			_formatCombo.IsEnabled = !row.IsReadOnlyElement;
			_readOnlyText.Text = row.ReadOnlyReason;
			_readOnlyText.IsVisible = !string.IsNullOrEmpty(row.ReadOnlyReason);
			_imageListPanel.IsVisible = row.IsImageListStreamer;
			_saveButton.IsEnabled = !_vm.IsRawFallback;
		}
		finally
		{
			_syncing = false;
		}
		RefreshImagePreview();
		RefreshImageList();
	}

	private void RefreshImageList()
	{
		_syncing = true;
		try
		{
			var row = _vm.SelectedElement;
			if (row is null || !row.IsImageListStreamer)
			{
				_imageListFrameList.ItemsSource = null;
				_imageListFramePreview.Source = null;
				return;
			}
			int selected = _imageListFrameList.SelectedIndex;
			var frames = row.ImageListFrames;
			var labels = new List<string>(frames.Count);
			for (int i = 0; i < frames.Count; i++)
				labels.Add(string.Format(Localization.T("Frame {0} ({1}×{2})"), i, frames[i].Width, frames[i].Height));
			_imageListFrameList.ItemsSource = labels;
			if (labels.Count > 0)
				_imageListFrameList.SelectedIndex = Math.Clamp(selected < 0 ? 0 : selected, 0, labels.Count - 1);
			else
				_imageListFramePreview.Source = null;
		}
		finally
		{
			_syncing = false;
		}
		RefreshImageListFramePreview();
	}

	private void RefreshImageListFramePreview()
	{
		if (_syncing)
			return;
		var index = _imageListFrameList.SelectedIndex;
		_imageListFramePreview.Source = index >= 0 ? _vm.GetSelectedImageListFramePreview(index) : null;
	}

	private async Task PickImageListFrameAsync(bool replace, bool add)
	{
		var row = _vm.SelectedElement;
		if (row is null || !row.IsImageListStreamer)
			return;
		int index = _imageListFrameList.SelectedIndex;
		if (replace && index < 0)
			return;
		var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			AllowMultiple = false,
			Title = Localization.T(replace ? "Replace ImageList Frame" : "Add ImageList Frame"),
			FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
		});
		var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
		if (string.IsNullOrWhiteSpace(path))
			return;
		if (replace)
			await _vm.ReplaceSelectedImageListFrameAsync(index, path);
		else
			await _vm.AddSelectedImageListFrameAsync(path);
		_errorText.Text = _vm.Error ?? string.Empty;
		RefreshImageList();
	}

	private void RefreshImagePreview()
	{
		try
		{
			_imagePreview.Source = _vm.SelectedElement?.ImagePreview;
		}
		catch
		{
			_imagePreview.Source = null;
		}
	}

	private async Task PickFileAsync(bool imagesOnly)
	{
		var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			AllowMultiple = false,
			Title = Localization.T(imagesOnly ? "Pick Image" : "Pick File"),
			FileTypeFilter = imagesOnly ? new[] { FilePickerFileTypes.ImageAll } : null,
		});
		var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
		if (string.IsNullOrWhiteSpace(path))
			return;
		if (_vm.SelectedElement is null)
			_vm.AddElement(imagesOnly ? Core.ResourceElementType.Stream : Core.ResourceElementType.ByteArray);
		await _vm.LoadImageFileAsync(path, asStream: true);
		RefreshList();
	}
}
