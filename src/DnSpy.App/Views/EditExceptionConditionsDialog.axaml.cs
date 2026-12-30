using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>Baseline Edit Conditions dialog for per-exception module name conditions.</summary>
public partial class EditExceptionConditionsDialog : Window
{
	public EditExceptionConditionsDialog()
		: this(null)
	{
	}

	public EditExceptionConditionsDialog(IEnumerable<DebuggerExceptionCondition>? conditions)
	{
		Localization.EnsureResources();
		ViewModel = new EditExceptionConditionsViewModel(conditions);
		InitializeComponent();
		DataContext = ViewModel;
	}

	public EditExceptionConditionsViewModel ViewModel { get; }
	public bool Accepted { get; private set; }
	public IReadOnlyList<DebuggerExceptionCondition>? ResultConditions { get; private set; }

	public bool TryAccept()
	{
		if (!ViewModel.CanAccept)
			return false;
		ResultConditions = ViewModel.GetConditions();
		Accepted = true;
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
