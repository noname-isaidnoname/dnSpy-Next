using Avalonia;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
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

	public IlInstructionsDialog(LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null, int lineOffset = 0)
		: this()
	{
		ViewModel = new IlInstructionsViewModel(assembly, methodToken, editor);
		DataContext = ViewModel;
		ViewModel.ClipboardWriter = async text =>
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				await clipboard.SetTextAsync(text);
		};
		Title = $"Edit IL Instructions — {ViewModel.MethodSignature} @{ViewModel.MethodTokenText} — {assembly.DisplayName}";
		WirePickers();
		if (lineOffset > 0)
			ViewModel.SelectInstructionForLineOffset(lineOffset);
		ViewModel.PropertyChanged += OnViewModelPropertyChanged;
	}

	public IlInstructionsDialog(MainWindowViewModel? main, LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null, int lineOffset = 0)
		: this(assembly, methodToken, editor, lineOffset)
	{
		_main = main;
		if (main is not null)
			ViewModel.Workspace = main.Workspace;
	}

	public IlInstructionsDialog(AssemblyWorkspace workspace, LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null, int lineOffset = 0)
		: this(assembly, methodToken, editor, lineOffset)
	{
		ViewModel.Workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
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
		ViewModel.TokenCandidatePicker = async (kind, candidates, current) =>
		{
			var items = candidates.Select(c => new IlPickerItem(
				c.Token.ToString("X8", CultureInfo.InvariantCulture),
				c.TokenText,
				c.Display,
				c.Kind,
				c)).ToList();
			var currentText = current is { } t ? t.ToString("X8", CultureInfo.InvariantCulture) : null;
			var title = ViewModel.Workspace is null ? "Choose Metadata Token" : "Choose Metadata Token (Workspace)";
			var subtitle = ViewModel.Workspace is null
				? $"Select a {kind} operand token. Filter by 0xXXXXXXXX, kind or member name."
				: $"Select a {kind} operand token from any loaded assembly; cross-module tokens are imported automatically.";
			var dialog = new IlTokenPickerDialog(title, subtitle, items, currentText);
			var selected = await dialog.ShowDialog<IlPickerItem?>(this);
			return selected?.Tag as IlTokenCandidate;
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

	private async void EditSignature_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.SelectedInstruction is not { } row)
			return;
		var memberRef = ViewModel.SelectedMemberRef;
		var methodSpec = ViewModel.SelectedMethodSpec;
		if (memberRef is null && methodSpec is null)
		{
			ViewModel.SetStatusMessage("Select an instruction whose operand is a MemberRef or MethodSpec.");
			return;
		}
		var result = memberRef is not null
			? await EditMemberRefAsync(memberRef)
			: await EditMethodSpecAsync(methodSpec!);
		if (result is not null)
			ViewModel.ApplySignatureEditResult(row, result);
	}

	private async Task<IlTokenImportResult?> EditMemberRefAsync(MemberRef mr)
	{
		var parent = new TextBox { Text = mr.Class is ITypeDefOrRef tdr ? TypeNameFormatter.FormatTypeDefOrRef(tdr) : "", MinHeight = 28 };
		var name = new TextBox { Text = mr.Name?.String ?? "", MinHeight = 28 };
		var isField = new CheckBox { Content = "Field", IsChecked = mr.FieldSig is not null };
		var fieldType = new TextBox { Text = mr.FieldSig is not null ? TypeNameFormatter.FormatEditable(mr.FieldSig.Type) : "System.Object", MinHeight = 28 };
		var returnType = new TextBox { Text = mr.MethodSig is not null ? TypeNameFormatter.FormatEditable(mr.MethodSig.RetType) : "System.Void", MinHeight = 28 };
		var paramTypes = new TextBox { Text = mr.MethodSig is not null ? string.Join(", ", mr.MethodSig.Params.Select(TypeNameFormatter.FormatEditable)) : "", MinHeight = 28 };
		var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
		void AddField(string label, Control control)
		{
			stack.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Opacity = 0.8 });
			stack.Children.Add(control);
		}
		AddField("Parent type", parent);
		AddField("Name", name);
		stack.Children.Add(isField);
		AddField("Field type", fieldType);
		AddField("Method return type", returnType);
		AddField("Method parameter types (comma separated)", paramTypes);
		var ok = new Button { Content = "OK", MinWidth = 84, IsDefault = true };
		var cancel = new Button { Content = "Cancel", MinWidth = 84, IsCancel = true };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(cancel);
		buttons.Children.Add(ok);
		stack.Children.Add(buttons);
		var win = new Window
		{
			Title = "Edit MemberRef Signature",
			Width = 500,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = stack,
		};
		ok.Click += (_, _) => win.Close(true);
		cancel.Click += (_, _) => win.Close(false);
		var accepted = await win.ShowDialog<bool?>(this);
		if (accepted != true)
			return null;
		var options = new MemberRefEditOptions
		{
			ExistingToken = mr.MDToken.Raw,
			ParentType = parent.Text ?? "",
			Name = name.Text ?? "",
			IsField = isField.IsChecked == true,
			FieldType = fieldType.Text ?? "System.Object",
			ReturnType = returnType.Text ?? "System.Void",
			ParameterTypes = (paramTypes.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToList(),
		};
		// Ensure the row exists in the live module after other edits.
		return IlMethodEditor.EditMemberRef(ViewModel!.Assembly, options);
	}

	private async Task<IlTokenImportResult?> EditMethodSpecAsync(MethodSpec ms)
	{
		var methodToken = new TextBox { Text = ms.Method is IMDTokenProvider p ? $"0x{p.MDToken.Raw:X8}" : "", MinHeight = 28 };
		var args = new TextBox { Text = ms.Instantiation is GenericInstMethodSig gis ? string.Join(", ", gis.GenericArguments.Select(TypeNameFormatter.FormatEditable)) : "", MinHeight = 28 };
		var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
		stack.Children.Add(new TextBlock { Text = "Method token (e.g. 0x06000001 or 0x0A000001)", FontSize = 11.5, Opacity = 0.8 });
		stack.Children.Add(methodToken);
		stack.Children.Add(new TextBlock { Text = "Generic arguments (comma separated)", FontSize = 11.5, Opacity = 0.8 });
		stack.Children.Add(args);
		var ok = new Button { Content = "OK", MinWidth = 84, IsDefault = true };
		var cancel = new Button { Content = "Cancel", MinWidth = 84, IsCancel = true };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(cancel);
		buttons.Children.Add(ok);
		stack.Children.Add(buttons);
		var win = new Window
		{
			Title = "Edit MethodSpec Signature",
			Width = 440,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = stack,
		};
		ok.Click += (_, _) => win.Close(true);
		cancel.Click += (_, _) => win.Close(false);
		var accepted = await win.ShowDialog<bool?>(this);
		if (accepted != true)
			return null;
		var tokenText = (methodToken.Text ?? "").Trim();
		uint methodTok = 0;
		if (tokenText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			uint.TryParse(tokenText[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out methodTok);
		else
			uint.TryParse(tokenText, out methodTok);
		var options = new MethodSpecEditOptions
		{
			ExistingToken = ms.MDToken.Raw,
			MethodToken = methodTok,
			GenericArguments = (args.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(a => a.Length > 0).ToList(),
		};
		return IlMethodEditor.EditMethodSpec(ViewModel!.Assembly, options);
	}

	private void SimplifyAll_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.SimplifyAllCommand.CanExecute(null) == true)
			ViewModel.SimplifyAllCommand.Execute(null);
	}

	private void OptimizeAll_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.OptimizeAllCommand.CanExecute(null) == true)
			ViewModel.OptimizeAllCommand.Execute(null);
	}

	private async void CopyMetadataTokens_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			await ViewModel.CopyMetadataTokensAsync();
	}

	private async void CopyRvas_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			await ViewModel.CopyRvasAsync();
	}

	private async void CopyFileOffsets_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			await ViewModel.CopyFileOffsetsAsync();
	}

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
