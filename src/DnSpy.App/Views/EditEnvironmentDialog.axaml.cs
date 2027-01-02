using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline-style key/value environment variable editor.</summary>
public partial class EditEnvironmentDialog : Window
{
	public EditEnvironmentDialog()
		: this(new EnvironmentVariablesViewModel())
	{
	}

	private readonly EnvironmentVariablesViewModel _original;

	public EditEnvironmentDialog(EnvironmentVariablesViewModel source)
	{
		ArgumentNullException.ThrowIfNull(source);
		Localization.EnsureResources();
		ViewModel = source.Clone();
		_original = source.Clone();
		InitializeComponent();
		DataContext = ViewModel;
	}

	public EnvironmentVariablesViewModel ViewModel { get; }

	public bool AddMany(string? text)
	{
		bool ok = ViewModel.TryAddMany(text, out _);
		if (ok && AddManyBox is not null)
			AddManyBox.Text = "";
		return ok;
	}

	public void ResetToOriginal()
	{
		ViewModel.CopyFrom(_original);
	}

	private void AddMany_Click(object? sender, RoutedEventArgs e) => AddMany(AddManyBox?.Text);

	private void Reset_Click(object? sender, RoutedEventArgs e) => ResetToOriginal();

	private void EnvironmentList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (EnvironmentList?.SelectedItems is { } selected)
			ViewModel.SetSelectedItems(selected.OfType<EnvironmentVariableItemViewModel>());
	}
	public bool Accepted { get; private set; }
	public EnvironmentVariablesViewModel? Result { get; private set; }

	public bool TryAccept()
	{
		if (!ViewModel.TryGetVariables(out _, out _))
			return false;
		Accepted = true;
		Result = ViewModel.Clone();
		Close(true);
		return true;
	}

	private void Ok_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private void Cancel_Click(object? sender, RoutedEventArgs e)
	{
		Accepted = false;
		Close(false);
	}
}
