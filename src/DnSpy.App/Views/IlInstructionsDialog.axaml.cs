using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>
/// Avalonia IL Instructions dialog (per-method CIL editor) with Instructions, Locals, Exception
/// Handlers and Validation tabs. Shown non-modally; drive it through <see cref="ViewModel"/> and
/// <see cref="ApplyAsync"/> in tests/automation. The lead wires <see cref="OnAppliedAsync"/> or
/// <see cref="AppliedCallback"/> to refresh the explorer/documents and push undo history.
/// </summary>
public partial class IlInstructionsDialog : Window
{
	private readonly MainWindowViewModel? _main;
	private bool _applying;

	public IlInstructionsDialog()
	{
		InitializeComponent();
	}

	public IlInstructionsDialog(LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null)
		: this()
	{
		ViewModel = new IlInstructionsViewModel(assembly, methodToken, editor);
		DataContext = ViewModel;
		Title = $"Edit IL Instructions — {ViewModel.MethodSignature} @{ViewModel.MethodTokenText} — {assembly.DisplayName}";
		WirePickers();
		ViewModel.PropertyChanged += OnViewModelPropertyChanged;
	}

	public IlInstructionsDialog(MainWindowViewModel? main, LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null)
		: this(assembly, methodToken, editor)
	{
		_main = main;
	}

	public IlInstructionsViewModel ViewModel { get; } = null!;

	/// <summary>Optional async refresh hook awaited after a successful apply (before closing).</summary>
	public Func<IlEditResult, Task>? OnAppliedAsync { get; set; }

	/// <summary>Optional synchronous refresh hook called after a successful apply.</summary>
	public Action<IlEditResult>? AppliedCallback { get; set; }

	/// <summary>Raised after the edit has been applied to the live assembly.</summary>
	public event EventHandler<IlEditResult>? Applied;

	/// <summary>Result of the most recent <see cref="ApplyAsync"/> / ViewModel.Apply call.</summary>
	public IlEditResult? LastApplyResult => ViewModel?.LastApplyResult;

	/// <summary>True when the node refers to a method definition that can be opened in the dialog.</summary>
	public static bool TryGetMethodToken(AssemblyTreeNode? node, out int methodToken) =>
		IlMethodEditor.TryGetMethodToken(node, out methodToken);

	/// <summary>Factory helper: creates the dialog for a selected method tree node.</summary>
	public static IlInstructionsDialog? CreateForNode(LoadedAssembly assembly, AssemblyTreeNode? node, IlMethodEditor? editor = null) =>
		TryGetMethodToken(node, out var token) ? new IlInstructionsDialog(assembly, token, editor) : null;

	/// <summary>Factory helper: creates the dialog for a selected method tree node (with main VM reference).</summary>
	public static IlInstructionsDialog? CreateForNode(MainWindowViewModel? main, LoadedAssembly assembly, AssemblyTreeNode? node, IlMethodEditor? editor = null) =>
		TryGetMethodToken(node, out var token) ? new IlInstructionsDialog(main, assembly, token, editor) : null;

	/// <summary>Applies the edited body. Returns true and closes on success; leaves the dialog open and
	/// displays validation/apply errors on failure. The live assembly is never mutated on failure.</summary>
	public async Task<bool> ApplyAsync()
	{
		if (_applying || ViewModel is null)
			return false;
		_applying = true;
		if (OkButton is not null)
			OkButton.IsEnabled = false;
		try
		{
			var result = ViewModel.Apply();
			if (!result.Success)
			{
				ViewModel.SelectedTabIndex = 3;
				return false;
			}
			try
			{
				if (OnAppliedAsync is not null)
					await OnAppliedAsync(result);
				AppliedCallback?.Invoke(result);
				Applied?.Invoke(this, result);
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				ViewModel.SetApplyError($"IL body was applied but refreshing the workspace failed: {ex.Message}");
				return false;
			}
			Close(true);
			return true;
		}
		finally
		{
			_applying = false;
			if (OkButton is not null)
				OkButton.IsEnabled = ViewModel.CanApply;
		}
	}

	private void WirePickers()
	{
		ViewModel.TokenPicker = async (kind, candidates, current) =>
		{
			var items = candidates.Select(c => new IlPickerItem(
				c.Token.ToString("X8", CultureInfo.InvariantCulture),
				c.TokenText,
				c.Display,
				c.Kind));
			var currentText = current is { } t ? t.ToString("X8", CultureInfo.InvariantCulture) : null;
			var dialog = new IlTokenPickerDialog(
				"Choose Metadata Token",
				$"Select a {kind} operand token. Filter by 0xXXXXXXXX, kind or member name.",
				items, currentText);
			var selected = await dialog.ShowDialog<IlPickerItem?>(this);
			if (selected is not null && uint.TryParse(selected.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var token))
				return token;
			return null;
		};

		ViewModel.UserStringPicker = async (candidates, current) =>
		{
			var items = candidates.Select(c => new IlPickerItem(
				c.Value,
				string.IsNullOrEmpty(c.TokenText) ? "0x70000000" : c.TokenText,
				IlFormatter.QuoteString(c.Value),
				"UserString"));
			var dialog = new IlTokenPickerDialog(
				"Choose User String",
				"Select a #US heap user string or filter by its text.",
				items, current);
			var selected = await dialog.ShowDialog<IlPickerItem?>(this);
			return selected?.Value;
		};

		ViewModel.SwitchTargetPicker = async (choices, currentIndices) =>
		{
			var dialog = new IlSwitchTargetsDialog(choices, currentIndices);
			var result = await dialog.ShowDialog<int[]?>(this);
			return result;
		};
	}

	private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(IlInstructionsViewModel.SelectedInstruction))
		{
			if (ViewModel.SelectedInstruction is { } row && InstructionsList is not null)
			{
				try
				{
					InstructionsList.ScrollIntoView(row);
				}
				catch
				{
					// The list may not be attached yet (e.g. while switching tabs).
					Dispatcher.UIThread.Post(() =>
					{
						try { InstructionsList?.ScrollIntoView(row); } catch { }
					});
				}
			}
		}
	}

	private async void Ok_Click(object? sender, RoutedEventArgs e) => await ApplyAsync();

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

	private async void CopyILBytes_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null)
			return;
		var indices = ViewModel.SelectedInstruction is { } sel ? new[] { sel.Index } : null;
		var result = IlMethodEditor.GetILBytes(ViewModel.Assembly, ViewModel.MethodToken, indices);
		if (!result.Success)
		{
			ViewModel.SetStatusMessage(result.Error ?? "Could not copy IL bytes.");
			return;
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is not null)
			await clipboard.SetTextAsync(result.Hex);
		var what = indices is null ? "method body" : $"instruction #{indices[0]}";
		ViewModel.SetStatusMessage($"Copied {result.Bytes.Length} byte(s) of {what} as hex{(result.HadUnknownBytes ? " (some bytes unknown)" : "")}.");
	}

	private void ValidationList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ValidationList?.SelectedItem is IlValidationIssueRowViewModel issue && issue.GoToCommand.CanExecute(null))
			issue.GoToCommand.Execute(null);
	}
}
