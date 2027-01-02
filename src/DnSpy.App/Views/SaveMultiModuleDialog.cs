using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Baseline Save Multi-Module dialog with per-item Options... editor, validation errors, progress and log.</summary>
public sealed class SaveMultiModuleDialog : Window
{
	private readonly ListBox _list;
	private readonly TextBlock _currentText;
	private readonly ProgressBar _progress;
	private readonly TextBox _logBox;
	private readonly TextBlock _validationText;
	private readonly Button _optionsButton;
	private readonly Button _saveButton;
	private readonly Button _cancelSaveButton;
	private readonly Button _closeButton;
	private readonly IFileDialogService? _dialogs;
	private bool _running;

	public SaveMultiModuleDialog(IEnumerable<LoadedAssembly> assemblies,
		Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? saveAsync = null,
		IFileDialogService? dialogs = null)
		: this(new SaveMultiModuleViewModel(assemblies, saveAsync), dialogs)
	{
	}

	public SaveMultiModuleDialog(SaveMultiModuleViewModel viewModel, IFileDialogService? dialogs = null)
	{
		ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		_dialogs = dialogs;
		Title = Localization.T("Save Modules");
		Width = 660;
		Height = 520;
		MinWidth = 520;
		MinHeight = 380;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;

		_list = new ListBox { Name = "listBox", ItemsSource = ViewModel.Modules, Margin = new Thickness(8), MinHeight = 120 };
		_list.ItemTemplate = new FuncDataTemplate<SaveMultiModuleItemViewModel>((item, _) =>
		{
			var panel = new StackPanel { Spacing = 2, Margin = new Thickness(4, 2) };
			panel.Children.Add(new TextBlock { Text = item.DisplayName, FontWeight = FontWeight.SemiBold });
			panel.Children.Add(new TextBlock { Text = item.StatusText, FontSize = 11, Opacity = 0.75 });
			return panel;
		}, true);
		_list.SelectionChanged += (_, _) => UpdateState();
		_list.DoubleTapped += async (_, e) =>
		{
			if (_list.SelectedItem is SaveMultiModuleItemViewModel item)
			{
				await OpenOptionsAsync(item);
				e.Handled = true;
			}
		};

		_validationText = new TextBlock { Margin = new Thickness(10, 0, 10, 4), Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
		_currentText = new TextBlock { Text = Localization.T("Ready"), Margin = new Thickness(10, 4) };
		_progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 16, Margin = new Thickness(10, 4) };
		_progress.Bind(ProgressBar.ValueProperty, new Avalonia.Data.Binding(nameof(SaveMultiModuleViewModel.TotalProgress)));
		_logBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 140, Margin = new Thickness(10, 4) };
		_logBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(SaveMultiModuleViewModel.LogText)));

		_optionsButton = new Button { Name = "optionsButton", Content = Localization.T("Options…"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
		_optionsButton.Click += async (_, _) =>
		{
			if (_list.SelectedItem is SaveMultiModuleItemViewModel item)
				await OpenOptionsAsync(item);
		};
		_saveButton = new Button { Name = "saveButton", Content = Localization.T("Save All"), MinWidth = 84, IsDefault = true };
		_cancelSaveButton = new Button { Name = "cancelSaveButton", Content = Localization.T("Cancel"), MinWidth = 84 };
		_closeButton = new Button { Name = "closeButton", Content = Localization.T("Close"), MinWidth = 84 };
		_saveButton.Click += async (_, _) => await SaveAsync();
		_cancelSaveButton.Click += (_, _) => ViewModel.CancelSave();
		_closeButton.Click += (_, _) => Close(false);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10) };
		buttons.HorizontalAlignment = HorizontalAlignment.Right;
		buttons.Children.Add(_optionsButton);
		buttons.Children.Add(_cancelSaveButton);
		buttons.Children.Add(_saveButton);
		buttons.Children.Add(_closeButton);
		var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto") };
		var header = new TextBlock { Text = Localization.T("Files that will be saved:"), Margin = new Thickness(10, 8, 10, 2) };
		Grid.SetRow(header, 0);
		int row = 1;
		Grid.SetRow(_list, row++);
		_gridAdd(grid, _list, row - 1);
		Grid.SetRow(_validationText, row++);
		_gridAdd(grid, _validationText, row - 1);
		Grid.SetRow(_currentText, row++);
		_gridAdd(grid, _currentText, row - 1);
		Grid.SetRow(_progress, row++);
		_gridAdd(grid, _progress, row - 1);
		Grid.SetRow(_logBox, row++);
		_gridAdd(grid, _logBox, row - 1);
		Grid.SetRow(buttons, row++);
		_gridAdd(grid, buttons, row - 1);
		_gridAdd(grid, header, 0);
		Content = grid;
		ViewModel.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName is nameof(SaveMultiModuleViewModel.CurrentFileName)
				or nameof(SaveMultiModuleViewModel.IsSaving)
				or nameof(SaveMultiModuleViewModel.IsCanceling)
				or nameof(SaveMultiModuleViewModel.CanExecuteSaveError)
				or nameof(SaveMultiModuleViewModel.CanExecuteSave)
				or nameof(SaveMultiModuleViewModel.CanShowModuleErrors))
				Dispatcher.UIThread.Post(UpdateState);
		};
		UpdateState();
	}

	private static void _gridAdd(Grid grid, Control control, int row)
	{
		Grid.SetRow(control, row);
		grid.Children.Add(control);
	}

	public SaveMultiModuleViewModel ViewModel { get; }
	public bool Saved { get; private set; }

	public async Task<bool> OpenOptionsAsync(SaveMultiModuleItemViewModel item)
	{
		if (item is null || ViewModel.IsSaving || ViewModel.IsCanceling)
			return false;
		var dialog = new SaveModuleDialog(item.Assembly, item.Options, _dialogs, optionsOnly: true);
		var result = !IsVisible ? await dialog.CommitOptionsAsync() : await dialog.ShowDialog<bool>(this);
		if (!result || dialog.ResultOptions is null)
			return false;
		item.Options = dialog.ResultOptions;
		item.FileName = dialog.ResultOptions.FileName;
		item.Options.FileName = item.FileName;
		item.Options.OriginalFileName = item.OriginalFileName;
		ViewModel.OnModuleSettingsSaved();
		UpdateState();
		return true;
	}

	public async Task<bool> SaveAsync()
	{
		if (_running)
			return false;
		_running = true;
		try
		{
			UpdateState();
			var ok = await ViewModel.SaveAllAsync();
			Saved = ok;
			UpdateState();
			if (ok && IsVisible)
				Close(true);
			return ok;
		}
		finally
		{
			_running = false;
			UpdateState();
		}
	}

	public void CancelSave() => ViewModel.CancelSave();

	private void UpdateState()
	{
		var vm = ViewModel;
		_optionsButton.IsEnabled = vm.CanSave && _list.SelectedItem is SaveMultiModuleItemViewModel;
		_saveButton.IsEnabled = vm.CanExecuteSave && !_running;
		_saveButton.IsVisible = vm.IsLoaded;
		_cancelSaveButton.IsEnabled = vm.IsSaving;
		_cancelSaveButton.IsVisible = vm.IsSaving || vm.IsCanceling;
		_closeButton.IsEnabled = vm.CanClose;
		_closeButton.IsVisible = !vm.IsLoaded;
		_currentText.Text = string.IsNullOrWhiteSpace(vm.CurrentFileName) ? Localization.T("Ready") : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Writing {0}"), vm.CurrentFileName);
		_progress.Value = vm.TotalProgress;
		var err = vm.CanShowModuleErrors ? (vm.CanExecuteSaveError ?? string.Empty) + (vm.FixErrorsText ?? string.Empty) : string.Empty;
		_validationText.Text = err;
		_validationText.IsVisible = !string.IsNullOrEmpty(err);
		_list.IsEnabled = vm.IsLoaded;
	}
}
