using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Non-modal baseline Save Multi-Module dialog showing dirty assemblies, progress and log.</summary>
public sealed class SaveMultiModuleDialog : Window
{
	private readonly ListBox _list;
	private readonly TextBlock _currentText;
	private readonly ProgressBar _progress;
	private readonly TextBox _logBox;
	private readonly Button _saveButton;
	private readonly Button _cancelSaveButton;
	private readonly Button _closeButton;
	private bool _running;

	public SaveMultiModuleDialog(IEnumerable<LoadedAssembly> assemblies,
		Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? saveAsync = null)
		: this(new SaveMultiModuleViewModel(assemblies, saveAsync))
	{
	}

	public SaveMultiModuleDialog(SaveMultiModuleViewModel viewModel)
	{
		ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		Title = "Save Modules";
		Width = 660;
		Height = 480;
		MinWidth = 520;
		MinHeight = 360;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;

		_list = new ListBox { ItemsSource = ViewModel.Modules, Margin = new Thickness(8) };
		_list.ItemTemplate = new FuncDataTemplate<SaveMultiModuleItemViewModel>((item, _) =>
		{
			var panel = new StackPanel { Spacing = 2, Margin = new Thickness(4, 2) };
			panel.Children.Add(new TextBlock { Text = item.DisplayName, FontWeight = FontWeight.SemiBold });
			panel.Children.Add(new TextBlock { Text = item.StatusText, FontSize = 11, Opacity = 0.75 });
			return panel;
		}, true);
		_currentText = new TextBlock { Text = "Ready", Margin = new Thickness(10, 4) };
		_progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 16, Margin = new Thickness(10, 4) };
		_progress.Bind(ProgressBar.ValueProperty, new Avalonia.Data.Binding(nameof(SaveMultiModuleViewModel.TotalProgress)));
		_logBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 140, Margin = new Thickness(10, 4) };
		_logBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(SaveMultiModuleViewModel.LogText)));
		_saveButton = new Button { Content = "Save", MinWidth = 84 };
		_cancelSaveButton = new Button { Content = "Cancel Save", MinWidth = 96 };
		_closeButton = new Button { Content = "Close", MinWidth = 84 };
		_saveButton.Click += async (_, _) => await SaveAsync();
		_cancelSaveButton.Click += (_, _) => ViewModel.CancelSave();
		_closeButton.Click += (_, _) => Close();
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
		buttons.Children.Add(_cancelSaveButton);
		buttons.Children.Add(_saveButton);
		buttons.Children.Add(_closeButton);
		var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto,Auto") };
		Grid.SetRow(_list, 0);
		Grid.SetRow(_currentText, 1);
		Grid.SetRow(_progress, 2);
		Grid.SetRow(_logBox, 3);
		Grid.SetRow(buttons, 4);
		grid.Children.Add(_list);
		grid.Children.Add(_currentText);
		grid.Children.Add(_progress);
		grid.Children.Add(_logBox);
		grid.Children.Add(buttons);
		Content = grid;
		ViewModel.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName is nameof(SaveMultiModuleViewModel.CurrentFileName) or nameof(SaveMultiModuleViewModel.IsSaving) or nameof(SaveMultiModuleViewModel.IsCanceling))
				Dispatcher.UIThread.Post(UpdateState);
		};
		UpdateState();
	}

	public SaveMultiModuleViewModel ViewModel { get; }
	public bool Saved { get; private set; }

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
		_saveButton.IsEnabled = vm.CanSave && !_running;
		_cancelSaveButton.IsEnabled = vm.IsSaving;
		_closeButton.IsEnabled = vm.CanClose;
		_currentText.Text = string.IsNullOrWhiteSpace(vm.CurrentFileName) ? "Ready" : "Writing " + vm.CurrentFileName;
		_progress.Value = vm.TotalProgress;
	}
}
