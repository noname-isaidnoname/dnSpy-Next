using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline-style Attach to Process dialog with 7 columns, column syntax filter, refresh, help/info and 32-bit message.</summary>
public partial class AttachToProcessDialog : Window
{
	public AttachToProcessDialog()
		: this(new AttachToProcessDialogViewModel(() => Array.Empty<DnSpy.Extensions.ProcessSummary>()))
	{
	}

	public AttachToProcessDialog(AttachToProcessDialogViewModel viewModel)
	{
		ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		InitializeComponent();
		DataContext = ViewModel;
		ViewModel.SearchHelpRequested += OnSearchHelpRequested;
		ViewModel.InfoLinkRequested += OnInfoLinkRequested;
		Opened += (_, _) =>
		{
			if (FilterBox is not null)
				FilterBox.Focus();
		};
		Closed += (_, _) =>
		{
			ViewModel.SearchHelpRequested -= OnSearchHelpRequested;
			ViewModel.InfoLinkRequested -= OnInfoLinkRequested;
		};
	}

	public AttachToProcessDialogViewModel ViewModel { get; }
	public bool Accepted { get; private set; }
	public int ResultProcessId { get; private set; }

	/// <summary>Accepts the current selection and closes the dialog. Exposed for headless tests.</summary>
	public bool TryAccept()
	{
		if (!ViewModel.TryAccept(out int processId))
			return false;
		ResultProcessId = processId;
		Accepted = true;
		Close(true);
		return true;
	}

	public async Task ShowSearchHelpAsync()
	{
		try
		{
			var dialog = new MessageDialog("Search Help", ViewModel.GetSearchHelpText());
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Help failures are non-fatal.
		}
	}

	private async void OnSearchHelpRequested(object? sender, EventArgs e) => await ShowSearchHelpAsync();

	private async void OnInfoLinkRequested(object? sender, EventArgs e)
	{
		try
		{
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ViewModel.InfoLinkUrl) { UseShellExecute = true });
			return;
		}
		catch
		{
			// Opening the browser is best effort; fall back to showing the link below.
		}
		try
		{
			var dialog = new MessageDialog("Making an Image Easier to Debug",
				ViewModel.InfoLinkToolTip + "\n\n" + ViewModel.InfoLinkUrl);
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Info display failures are non-fatal.
		}
	}

	private void ProcessesList_DoubleTapped(object? sender, TappedEventArgs e) => TryAccept();

	private void Attach_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private void Cancel_Click(object? sender, RoutedEventArgs e)
	{
		Accepted = false;
		Close(false);
	}
}
