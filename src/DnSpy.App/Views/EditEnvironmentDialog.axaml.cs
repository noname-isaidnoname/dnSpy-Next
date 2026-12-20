using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline-style key/value environment variable editor.</summary>
public partial class EditEnvironmentDialog : Window
{
	public EditEnvironmentDialog()
		: this(new EnvironmentVariablesViewModel())
	{
	}

	public EditEnvironmentDialog(EnvironmentVariablesViewModel source)
	{
		ArgumentNullException.ThrowIfNull(source);
		ViewModel = source.Clone();
		InitializeComponent();
		DataContext = ViewModel;
	}

	public EnvironmentVariablesViewModel ViewModel { get; }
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
