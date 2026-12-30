using Avalonia;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DnSpy.App.Services;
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
		LocalizeContextMenus();
	}

	protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		CultureService.Changed += OnCultureChanged;
		LocalizeContextMenus();
	}

	protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
	{
		CultureService.Changed -= OnCultureChanged;
		base.OnDetachedFromVisualTree(e);
	}

	private void OnCultureChanged(object? sender, EventArgs e) => LocalizeContextMenus();

	private void LocalizeContextMenus()
	{
		if (InstructionsList?.ContextMenu is { } menu)
			LocalizeContextMenuItems(menu.Items);
	}

	private static void LocalizeContextMenuItems(Avalonia.Controls.ItemCollection items)
	{
		foreach (var item in items.OfType<MenuItem>())
		{
			if (item.Tag is string spec && spec.Length > 0)
			{
				var parts = spec.Split('|');
				item.Header = Localization.KeyText(parts[0], parts[0]);
				if (parts.Length > 1)
					ToolTip.SetTip(item, Localization.KeyText(parts[1], parts[1]));
			}
			if (item.Items.Count > 0)
				LocalizeContextMenuItems(item.Items);
		}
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
		Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Edit IL Instructions — {0} @{1} — {2}"), ViewModel.MethodSignature, ViewModel.MethodTokenText, assembly.DisplayName);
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
				ViewModel.SetApplyError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("IL body was applied but refreshing the workspace failed: {0}"), ex.Message));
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
			var title = ViewModel.Workspace is null ? Localization.T("Choose Metadata Token") : Localization.T("Choose Metadata Token (Workspace)");
			var subtitle = ViewModel.Workspace is null
				? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Select a {0} operand token. Filter by 0xXXXXXXXX, kind or member name."), kind)
				: string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Select a {0} operand token from any loaded assembly; cross-module tokens are imported automatically."), kind);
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
				Localization.T("Choose User String"),
				Localization.T("Select a #US heap user string or filter by its text."),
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
		await EditOrCreateSignatureForRowAsync(row);
	}

	private async void NewOperandForSelected_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.SelectedInstruction is not { } row)
			return;
		await NewOperandForRowAsync(row);
	}

	private async Task EditOrCreateSignatureForRowAsync(IlInstructionRowViewModel row)
	{
		var assembly = ViewModel!.Assembly;
		var kind = row.Model.OperandKind;
		object? resolved = null;
		if (row.Model.MetadataToken != 0)
		{
			try { resolved = assembly.Module.ResolveToken((int)row.Model.MetadataToken); }
			catch { resolved = null; }
		}
		if (resolved is MemberRef mr)
		{
			var options = CreateMemberRefOptions(mr);
			var edited = await SignatureEditorDialogs.EditMemberRefAsync(this, assembly, options, ViewModel.Assembly.Module);
			if (edited is null)
				return;
			var result = IlMethodEditor.EditMemberRef(assembly, edited);
			ViewModel.ApplySignatureEditResult(row, result);
			return;
		}
		if (resolved is MethodSpec ms)
		{
			var options = CreateMethodSpecOptions(ms);
			var edited = await SignatureEditorDialogs.EditMethodSpecAsync(this, assembly, options, ViewModel.Assembly.Module);
			if (edited is null)
				return;
			var result = IlMethodEditor.EditMethodSpec(assembly, edited);
			ViewModel.ApplySignatureEditResult(row, result);
			return;
		}
		if (resolved is StandAloneSig sas && (sas.MethodSig ?? sas.Signature as MethodSig) is { } sig)
		{
			var edited = await SignatureEditorDialogs.PickMethodSigAsync(this, assembly, sig, isProperty: false, module: ViewModel.Assembly.Module, title: Localization.T("Edit StandAloneSig Signature"));
			if (edited is null)
				return;
			var result = IlMethodEditor.EditStandAloneMethodSig(assembly, new MethodSigEditOptions
			{
				ExistingToken = sas.MDToken.Raw,
				ReturnType = TypeNameFormatter.FormatEditable(edited.RetType),
				ParameterTypes = edited.Params.Select(TypeNameFormatter.FormatEditable).ToList(),
				ParameterTypesAfterSentinel = edited.ParamsAfterSentinel?.Select(TypeNameFormatter.FormatEditable).ToList() ?? new(),
				CallingConvention = edited.CallingConvention & CallingConvention.Mask,
				HasThis = edited.HasThis,
				ExplicitThis = (edited.CallingConvention & CallingConvention.ExplicitThis) != 0,
				GenericFlag = (edited.CallingConvention & CallingConvention.Generic) != 0 || edited.GenParamCount > 0,
				GenericParameterCount = edited.GenParamCount,
			});
			ViewModel.ApplySignatureEditResult(row, result);
			return;
		}
		if (resolved is TypeSpec ts)
		{
			var edited = await SignatureEditorDialogs.EditTypeSpecAsync(this, assembly, new TypeSpecEditOptions
			{
				ExistingToken = ts.MDToken.Raw,
				Signature = TypeNameFormatter.FormatEditable(ts.TypeSig),
			}, ViewModel.Assembly.Module);
			if (edited is null)
				return;
			var result = IlMethodEditor.EditTypeSpec(assembly, edited);
			ViewModel.ApplySignatureEditResult(row, result);
			return;
		}
		if (kind == IlOperandKind.MethodSig)
		{
			await CreateMethodSigOperandAsync(row);
			return;
		}
		if (kind is IlOperandKind.Field or IlOperandKind.Method or IlOperandKind.Token or IlOperandKind.Type)
		{
			await NewOperandForRowAsync(row);
			return;
		}
		ViewModel.SetStatusMessage(Localization.T("Select an instruction whose operand is a token, MemberRef, MethodSpec, TypeSpec or StandAloneSig."));
	}

	private async void NewOperand_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.SelectedInstruction is not { } selected)
			return;
		var row = sender is Control { DataContext: IlInstructionRowViewModel direct } ? direct : selected;
		await NewOperandForRowAsync(row);
	}

	private async Task NewOperandForRowAsync(IlInstructionRowViewModel row)
	{
		if (ViewModel is null)
			return;
		var kind = row.Model.OperandKind;
		var choices = new List<(string Key, string Label)>();
		switch (kind)
		{
		case IlOperandKind.Field:
			choices.Add(("fieldref", Localization.T("New Field MemberRef…")));
			choices.Add(("pick", Localization.T("Pick Existing Field Token…")));
			break;
		case IlOperandKind.Method:
			choices.Add(("methodref", Localization.T("New Method MemberRef…")));
			choices.Add(("methodspec", Localization.T("New MethodSpec…")));
			choices.Add(("pick", Localization.T("Pick Existing Method Token…")));
			break;
		case IlOperandKind.Token:
			choices.Add(("typespec", Localization.T("New TypeSpec…")));
			choices.Add(("typeref", Localization.T("Pick TypeDef / TypeRef…")));
			choices.Add(("fieldref", Localization.T("New Field MemberRef…")));
			choices.Add(("methodref", Localization.T("New Method MemberRef…")));
			choices.Add(("methodspec", Localization.T("New MethodSpec…")));
			choices.Add(("pick", Localization.T("Pick Existing Token…")));
			break;
		case IlOperandKind.Type:
			choices.Add(("typespec", Localization.T("New TypeSpec…")));
			choices.Add(("typeref", Localization.T("Pick TypeDef / TypeRef…")));
			break;
		case IlOperandKind.MethodSig:
			choices.Add(("methodsig", Localization.T("New Method Signature (StandAloneSig)…")));
			break;
		default:
			ViewModel.SetStatusMessage(Localization.T("This operand does not use a metadata token."));
			return;
		}
		string key;
		if (choices.Count == 1)
			key = choices[0].Key;
		else
		{
			var picked = await PickChoiceAsync(Localization.T("New Operand"), Localization.T("Choose how to create or pick the operand:"), choices);
			if (picked is null)
				return;
			key = picked;
		}
		switch (key)
		{
		case "pick":
		case "typeref":
			await ViewModel.EditTokenOperandAsync(row);
			return;
		case "typespec":
			await CreateTypeSpecOperandAsync(row);
			return;
		case "fieldref":
			await CreateMemberRefOperandAsync(row, isField: true);
			return;
		case "methodref":
			await CreateMemberRefOperandAsync(row, isField: false);
			return;
		case "methodspec":
			await CreateMethodSpecOperandAsync(row);
			return;
		case "methodsig":
			await CreateMethodSigOperandAsync(row);
			return;
		}
	}

	private async Task<string?> PickChoiceAsync(string title, string prompt, IReadOnlyList<(string Key, string Label)> choices)
	{
		var panel = new StackPanel { Margin = new Thickness(14), Spacing = 6 };
		panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
		var win = new Window
		{
			Title = title,
			Width = 420,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ShowInTaskbar = false,
			Content = panel,
		};
		string? result = null;
		foreach (var (key, label) in choices)
		{
			var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 30 };
			button.Click += (_, _) => { result = key; win.Close(key); };
			panel.Children.Add(button);
		}
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
		cancel.Click += (_, _) => win.Close(null);
		panel.Children.Add(cancel);
		await win.ShowDialog<string?>(this);
		return result;
	}

	private async Task CreateTypeSpecOperandAsync(IlInstructionRowViewModel row)
	{
		if (ViewModel is null)
			return;
		var (ownerType, ownerMethod) = GetCurrentOwnerContext();
		var options = await SignatureEditorDialogs.EditTypeSpecAsync(this, ViewModel.Assembly, null, ViewModel.Assembly.Module, ownerType, ownerMethod);
		if (options is null)
			return;
		var result = IlMethodEditor.EditTypeSpec(ViewModel.Assembly, options);
		ViewModel.ApplyCreatedTokenResult(row, result, "TypeSpec");
	}

	private async Task CreateMemberRefOperandAsync(IlInstructionRowViewModel row, bool isField)
	{
		if (ViewModel is null)
			return;
		var (ownerType, _) = GetCurrentOwnerContext();
		var initial = new MemberRefEditOptions
		{
			ParentType = ownerType is not null ? TypeNameFormatter.FormatTypeDefOrRef(ownerType) : "System.Object",
			Name = isField ? "Field" : "Method",
			IsField = isField,
		};
		var options = await SignatureEditorDialogs.EditMemberRefAsync(this, ViewModel.Assembly, initial, ViewModel.Assembly.Module);
		if (options is null)
			return;
		var result = IlMethodEditor.EditMemberRef(ViewModel.Assembly, options);
		ViewModel.ApplyCreatedTokenResult(row, result, isField ? Localization.T("field MemberRef") : Localization.T("method MemberRef"));
	}

	private async Task CreateMethodSpecOperandAsync(IlInstructionRowViewModel row)
	{
		if (ViewModel is null)
			return;
		var initial = new MethodSpecEditOptions();
		if (row.Model.MetadataToken != 0)
		{
			try
			{
				var resolved = ViewModel.Assembly.Module.ResolveToken((int)row.Model.MetadataToken);
				if (resolved is MethodDef md)
					initial.MethodToken = md.MDToken.Raw;
				else if (resolved is MemberRef mr)
					initial.MethodToken = mr.MDToken.Raw;
			}
			catch
			{
			}
		}
		var options = await SignatureEditorDialogs.EditMethodSpecAsync(this, ViewModel.Assembly, initial, ViewModel.Assembly.Module);
		if (options is null)
			return;
		var result = IlMethodEditor.EditMethodSpec(ViewModel.Assembly, options);
		ViewModel.ApplyCreatedTokenResult(row, result, "MethodSpec");
	}

	private async Task CreateMethodSigOperandAsync(IlInstructionRowViewModel row)
	{
		if (ViewModel is null)
			return;
		MethodSig? current = null;
		uint? existingToken = null;
		if (row.Model.MetadataToken != 0)
		{
			try
			{
				if (ViewModel.Assembly.Module.ResolveToken((int)row.Model.MetadataToken) is StandAloneSig sas)
				{
					existingToken = sas.MDToken.Raw;
					current = sas.MethodSig ?? sas.Signature as MethodSig;
				}
			}
			catch
			{
			}
		}
		var sig = await SignatureEditorDialogs.PickMethodSigAsync(this, ViewModel.Assembly, current, isProperty: false, module: ViewModel.Assembly.Module, title: Localization.T("Create Method Signature"));
		if (sig is null)
			return;
		var options = new MethodSigEditOptions
		{
			ExistingToken = existingToken,
			ReturnType = TypeNameFormatter.FormatEditable(sig.RetType),
			ParameterTypes = sig.Params.Select(TypeNameFormatter.FormatEditable).ToList(),
			ParameterTypesAfterSentinel = sig.ParamsAfterSentinel?.Select(TypeNameFormatter.FormatEditable).ToList() ?? new(),
			CallingConvention = sig.CallingConvention & CallingConvention.Mask,
			HasThis = sig.HasThis,
			ExplicitThis = (sig.CallingConvention & CallingConvention.ExplicitThis) != 0,
			GenericFlag = (sig.CallingConvention & CallingConvention.Generic) != 0 || sig.GenParamCount > 0,
			GenericParameterCount = sig.GenParamCount,
		};
		var result = IlMethodEditor.EditStandAloneMethodSig(ViewModel.Assembly, options);
		ViewModel.ApplyCreatedTokenResult(row, result, "StandAloneSig");
	}

	private (TypeDef? OwnerType, MethodDef? OwnerMethod) GetCurrentOwnerContext()
	{
		if (ViewModel is null)
			return (null, null);
		try
		{
			var method = ViewModel.Assembly.Module.ResolveToken(ViewModel.MethodToken) as MethodDef;
			return (method?.DeclaringType, method);
		}
		catch
		{
			return (null, null);
		}
	}

	private static MemberRefEditOptions CreateMemberRefOptions(MemberRef mr)
	{
		var options = new MemberRefEditOptions
		{
			ExistingToken = mr.MDToken.Raw,
			ParentType = mr.Class is ITypeDefOrRef tdr ? TypeNameFormatter.FormatTypeDefOrRef(tdr) : "",
			Name = mr.Name?.String ?? "",
			IsField = mr.FieldSig is not null,
			FieldType = mr.FieldSig is not null ? TypeNameFormatter.FormatEditable(mr.FieldSig.Type) : "System.Object",
			ReturnType = mr.MethodSig is not null ? TypeNameFormatter.FormatEditable(mr.MethodSig.RetType) : "System.Void",
		};
		if (mr.MethodSig is { } msig)
		{
			options.ParameterTypes = msig.Params.Select(TypeNameFormatter.FormatEditable).ToList();
			options.ParameterTypesAfterSentinel = msig.ParamsAfterSentinel?.Select(TypeNameFormatter.FormatEditable).ToList() ?? new();
			options.CallingConvention = msig.CallingConvention & CallingConvention.Mask;
			options.HasThis = (msig.CallingConvention & CallingConvention.HasThis) != 0;
			options.ExplicitThis = (msig.CallingConvention & CallingConvention.ExplicitThis) != 0;
			options.GenericFlag = (msig.CallingConvention & CallingConvention.Generic) != 0 || msig.GenParamCount > 0;
			options.GenericParameterCount = msig.GenParamCount;
			if (msig.ParamsAfterSentinel is not null)
				options.SentinelParameterIndex = msig.Params.Count;
		}
		return options;
	}

	private static MethodSpecEditOptions CreateMethodSpecOptions(MethodSpec ms)
	{
		var options = new MethodSpecEditOptions
		{
			ExistingToken = ms.MDToken.Raw,
			MethodToken = ms.Method is IMDTokenProvider p ? p.MDToken.Raw : 0,
		};
		if (ms.Instantiation is GenericInstMethodSig gis)
			options.GenericArguments = gis.GenericArguments.Select(TypeNameFormatter.FormatEditable).ToList();
		return options;
	}

	private async void InstructionsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (ViewModel is null || InstructionsList is null)
			return;
		var rows = InstructionsList.SelectedItems?.OfType<IlInstructionRowViewModel>().ToList() ?? new List<IlInstructionRowViewModel>();
		ViewModel.SetSelectedInstructions(rows);
	}

	private void RunCommand(RelayCommand? command)
	{
		if (command?.CanExecute(null) == true)
			command.Execute(null);
	}

	private void InsertBefore_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.AddInstructionBeforeCommand);
	private void InsertAfter_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.AddInstructionCommand);
	private void RemoveInstructions_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.RemoveInstructionCommand);
	private void MoveUp_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.MoveUpCommand);
	private void MoveDown_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.MoveDownCommand);
	private void Nop_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.ReplaceWithNopCommand);
	private void MultiNop_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.ReplaceWithMultipleNopsCommand);
	private void InvertBranch_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.InvertBranchCommand);
	private void ToPopBr_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.ConvertBranchToUnconditionalCommand);
	private void RemoveAddPops_Click(object? sender, RoutedEventArgs e) => RunCommand(ViewModel?.RemoveInstructionAndAddPopsCommand);

	private async void BrowseLocalType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.SelectedLocal is not { } local)
			return;
		var current = (local.TypeText ?? "").Trim();
		var isPinned = local.IsPinned;
		if (current.StartsWith("pinned ", StringComparison.Ordinal))
		{
			isPinned = true;
			current = current["pinned ".Length..].TrimStart();
		}
		TypeDef? ownerType = null;
		MethodDef? ownerMethod = null;
		try
		{
			ownerMethod = ViewModel.Assembly.Module.ResolveToken(ViewModel.MethodToken) as MethodDef;
			ownerType = ownerMethod?.DeclaringType;
		}
		catch
		{
		}
		var result = await SignatureEditorDialogs.PickTypeSigAsync(this, ViewModel.Assembly, current, ownerType, ownerMethod,
			ViewModel.Assembly.Module, allowVoid: false, title: Localization.T("Pick Local Type"));
		if (string.IsNullOrWhiteSpace(result))
			return;
		local.TypeText = result!;
		if (result!.StartsWith("pinned ", StringComparison.Ordinal))
		{
			local.TypeText = result["pinned ".Length..].TrimStart();
			local.IsPinned = true;
		}
		else if (isPinned && !result.Contains("pinned ", StringComparison.Ordinal))
		{
			// Preserve the separate Pinned checkbox unless the signature editor explicitly wrapped it.
			local.IsPinned = isPinned;
		}
		ViewModel.RefreshFromModel();
		ViewModel.Revalidate();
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
		var selected = ViewModel.SelectedInstructions.Count > 0
			? ViewModel.SelectedInstructions.Select(r => r.Index).ToArray()
			: (ViewModel.SelectedInstruction is { } sel ? new[] { sel.Index } : null);
		int[]? indices = selected;
		var result = IlMethodEditor.GetILBytes(ViewModel.Assembly, ViewModel.MethodToken, indices);
		if (!result.Success)
		{
			ViewModel.SetStatusMessage(result.Error ?? Localization.T("Could not copy IL bytes."));
			return;
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is not null)
			await clipboard.SetTextAsync(result.Hex);
		var what = indices is null ? Localization.T("method body") : indices.Length == 1 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("instruction #{0}"), indices[0]) : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} instructions"), indices.Length);
		ViewModel.SetStatusMessage(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Copied {0} byte(s) of {1} as hex{2}."), result.Bytes.Length, what, result.HadUnknownBytes ? Localization.T(" (some bytes unknown)") : ""));
	}

	private void ValidationList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ValidationList?.SelectedItem is IlValidationIssueRowViewModel issue && issue.GoToCommand.CanExecute(null))
			issue.GoToCommand.Execute(null);
	}
}
