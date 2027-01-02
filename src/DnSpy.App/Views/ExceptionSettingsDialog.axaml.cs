using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style Exception Settings window: per-type break-when-thrown checkboxes backed by DAP
/// filterOptions, categories, conditions column/dialog, Add (type names or COM/HRESULT codes),
/// Remove, Enable/Disable visible, Toggle Matching, Restore Defaults and search.
/// </summary>
public partial class ExceptionSettingsDialog : Window
{
	public ExceptionSettingsDialog()
		: this(new ExceptionSettingsViewModel())
	{
	}

	public ExceptionSettingsDialog(ExceptionSettingsViewModel viewModel)
	{
		ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		Localization.EnsureResources();
		InitializeComponent();
		DataContext = ViewModel;
		ViewModel.EditConditionsRequested += OnEditConditionsRequested;
		Closed += (_, _) => ViewModel.EditConditionsRequested -= OnEditConditionsRequested;
	}

	public ExceptionSettingsViewModel ViewModel { get; }

	private async void OnEditConditionsRequested(object? sender, ExceptionSettingItemViewModel item) =>
		await ShowEditConditionsDialogAsync(item);

	private void AddNameBox_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key != Key.Enter)
			return;
		e.Handled = true;
		ViewModel.AddExceptionInCategory(ViewModel.AddNameText, ViewModel.SelectedAddCategory);
	}

	private void EnableVisible_Click(object? sender, RoutedEventArgs e) => ViewModel.SetAllVisible(true);

	private void DisableVisible_Click(object? sender, RoutedEventArgs e) => ViewModel.SetAllVisible(false);

	private async void SearchHelp_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			var dialog = new MessageDialog(Localization.T("Search Help"), ViewModel.SearchHelpText);
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Help display failures are non-fatal.
		}
	}

	private async void ExceptionsList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ViewModel.SelectedItem is { } item)
		{
			e.Handled = true;
			await ShowEditConditionsDialogAsync(item);
		}
	}

	/// <summary>Shows the baseline Edit Conditions dialog for an item and applies the result. Exposed for tests.</summary>
	public async Task<bool> ShowEditConditionsDialogAsync(ExceptionSettingItemViewModel item)
	{
		try
		{
			var dialog = new EditExceptionConditionsDialog(item.Conditions);
			bool accepted = await dialog.ShowDialog<bool>(this);
			if (accepted && dialog.ResultConditions is not null)
			{
				ViewModel.SetConditions(item, dialog.ResultConditions);
				return true;
			}
		}
		catch
		{
			// Condition dialog failures leave conditions unchanged.
		}
		return false;
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
