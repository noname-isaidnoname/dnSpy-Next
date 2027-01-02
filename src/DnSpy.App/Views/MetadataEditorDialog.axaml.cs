using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>
/// Unified metadata editor dialog (type / method / field / property / event / assembly / module /
/// resource / namespace / duplicate). Shown non-modally by <see cref="MainWindow"/> and driven
/// through its public <see cref="ViewModel"/> and <see cref="SaveAsync"/> so headless tests and
/// automation can use it.
/// </summary>
public partial class MetadataEditorDialog : Window
{
	private readonly MainWindowViewModel? _main;
	private readonly LoadedAssembly? _assembly;
	private bool _saving;

	public MetadataEditorDialog()
	{
		InitializeComponent();
	}

	public MetadataEditorDialog(MainWindowViewModel main, LoadedAssembly assembly, MetadataEditorViewModel viewModel) : this()
	{
		_main = main;
		_assembly = assembly;
		ViewModel = viewModel;
		DataContext = viewModel;
		viewModel.PickConstructorHandler = async row =>
		{
			var choice = await PickConstructorAsync(row);
			if (choice is not null)
				await ApplyConstructorChoiceAsync(row, choice);
		};
		ApplyLayoutForMode(viewModel);
		Title = $"{viewModel.Title} — {assembly.DisplayName}";
		Opened += (_, _) =>
		{
			Control? focus = null;
			if (viewModel.IsTypeSection)
				focus = this.FindControl<TextBox>("TypeNameBox");
			else if (viewModel.IsMethodSection)
				focus = this.FindControl<TextBox>("MethodNameBox");
			else if (viewModel.IsFieldSection)
				focus = this.FindControl<TextBox>("FieldNameBox");
			else if (viewModel.IsPropertySection)
				focus = this.FindControl<TextBox>("PropertyNameBox");
			else if (viewModel.IsEventSection)
				focus = this.FindControl<TextBox>("EventNameBox");
			else if (viewModel.IsAssemblySection)
				focus = this.FindControl<TextBox>("AssemblyNameBox");
			else if (viewModel.IsDuplicateSection)
				focus = this.FindControl<TextBox>("DuplicateNameBox");
			else if (viewModel.IsNamespaceSection)
				focus = this.FindControl<TextBox>("NamespaceNameBox");
			focus?.Focus();
		};
	}

	private void ApplyLayoutForMode(MetadataEditorViewModel vm)
	{
		if (vm.IsDuplicateSection)
		{
			Width = 450;
			Height = 170;
			MinWidth = 300;
			MinHeight = 140;
			CanResize = false;
		}
		else if (vm.IsNamespaceSection)
		{
			Width = 400;
			Height = 160;
			MinWidth = 320;
			MinHeight = 140;
			CanResize = false;
		}
	}

	public MetadataEditorViewModel ViewModel { get; } = null!;

	/// <summary>Validates and applies the edit through the main view model. Closes on success.</summary>
	public async Task<bool> SaveAsync()
	{
		if (_saving || ViewModel is null || _main is null || _assembly is null)
			return false;
		_saving = true;
		try
		{
			ViewModel.SetError(null);
			// Trigger live validation of the latest field values before applying.
			if (ViewModel.HasError)
				return false;
			var result = await _main.ApplyMetadataDialogAsync(_assembly, ViewModel);
			if (!result.Success)
			{
				ViewModel.SetError(result.Error ?? Localization.T("Metadata edit failed."));
				return false;
			}
			Close(true);
			return true;
		}
		catch (Exception ex)
		{
			ViewModel.SetError(ex.Message);
			return false;
		}
		finally
		{
			_saving = false;
		}
	}

	private async void Ok_Click(object? sender, RoutedEventArgs e) => await SaveAsync();

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

	private void Restore_Click(object? sender, RoutedEventArgs e) => ViewModel?.Restore();

	private void AddParameter_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddParameter();

	private void RemoveParameter_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: ParameterRowViewModel row })
			ViewModel.RemoveParameter(row);
	}

	private void MoveParameterUp_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: ParameterRowViewModel row })
		{
			ViewModel.MoveParameterUp(row);
			ViewModel.RevalidateNow();
		}
	}

	private void MoveParameterDown_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: ParameterRowViewModel row })
		{
			ViewModel.MoveParameterDown(row);
			ViewModel.RevalidateNow();
		}
	}

	private async void BrowseParameterType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || _assembly is null || sender is not Control { DataContext: ParameterRowViewModel row })
			return;
		var owner = ViewModel.GetSignatureOwnerContext();
		var result = await SignatureEditorDialogs.PickTypeSigAsync(this, _assembly, row.Type, owner.OwnerType, owner.OwnerMethod,
			ViewModel.ActiveModule, allowVoid: false, title: Localization.T("Pick Parameter Type"));
		if (!string.IsNullOrWhiteSpace(result))
		{
			row.Type = result!;
			ViewModel.RevalidateNow();
		}
	}

	private async void PickParameterAttributeConstructor_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeRowViewModel row })
			return;
		var choice = await PickConstructorAsync(row);
		if (choice is not null)
		{
			await ApplyConstructorChoiceAsync(row, choice);
			ViewModel.RevalidateNow();
		}
	}

	private async void PickGenericParamAttributeConstructor_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeRowViewModel row })
			return;
		var choice = await PickConstructorAsync(row);
		if (choice is not null)
		{
			await ApplyConstructorChoiceAsync(row, choice);
			ViewModel.RevalidateNow();
		}
	}

	private async void PickArgumentType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || _assembly is null || sender is not Control { DataContext: CustomAttributeArgumentRowViewModel arg })
			return;
		var result = await SignatureEditorDialogs.PickTypeSigAsync(this, _assembly, arg.Type, module: ViewModel.ActiveModule, allowVoid: false, title: Localization.T("Pick Argument Type"));
		if (!string.IsNullOrWhiteSpace(result))
		{
			arg.Type = result!;
			(arg.Owner as CustomAttributeRowViewModel)?.RefreshDisplayText();
			ViewModel.RevalidateNow();
		}
	}

	private async void PickNamedArgumentType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || _assembly is null || sender is not Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg })
			return;
		var result = await SignatureEditorDialogs.PickTypeSigAsync(this, _assembly, arg.Type, module: ViewModel.ActiveModule, allowVoid: false, title: Localization.T("Pick Named Argument Type"));
		if (!string.IsNullOrWhiteSpace(result))
		{
			arg.Type = result!;
			(arg.Owner as CustomAttributeRowViewModel)?.RefreshDisplayText();
			ViewModel.RevalidateNow();
		}
	}

	private async void PickNamedArgumentEnum_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg })
			return;
		await PickEnumValueCoreAsync(arg.Type, name => { arg.Value = name; (arg.Owner as CustomAttributeRowViewModel)?.RefreshDisplayText(); });
	}

	private void AddParameterAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca })
		{
			ca.AddNamedArgument();
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void RemoveParameterAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel ca)
		{
			ca.RemoveNamedArgument(arg);
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void AddGenericParamAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca })
		{
			ca.AddNamedArgument();
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void RemoveGenericParamAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel ca)
		{
			ca.RemoveNamedArgument(arg);
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void MoveGenericParamUp_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: GenericParamRowViewModel row })
		{
			ViewModel.MoveGenericParamUp(row);
			ViewModel.RevalidateNow();
		}
	}

	private void MoveGenericParamDown_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: GenericParamRowViewModel row })
		{
			ViewModel.MoveGenericParamDown(row);
			ViewModel.RevalidateNow();
		}
	}

	private async void BrowseGenericParamKind_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || _assembly is null || sender is not Control { DataContext: GenericParamRowViewModel row })
			return;
		var owner = ViewModel.GetSignatureOwnerContext();
		var result = await SignatureEditorDialogs.PickTypeDefOrRefAsync(this, _assembly, row.KindText, owner.OwnerType, owner.OwnerMethod,
			ViewModel.ActiveModule, Localization.T("Pick Generic Parameter Kind"));
		if (!string.IsNullOrWhiteSpace(result))
		{
			row.KindText = result!;
			ViewModel.RevalidateNow();
		}
	}

	private void AddParameterAttribute_Click(object? sender, RoutedEventArgs e)
	{
		var row = (sender as Control)?.DataContext as ParameterRowViewModel ?? FindParent<ParameterRowViewModel>(sender);
		if (row is not null)
			row.CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });
		ViewModel?.RevalidateNow();
	}

	private void RemoveParameterAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca } && FindParent<ParameterRowViewModel>(sender) is { } row)
			row.CustomAttributes.Remove(ca);
		ViewModel?.RevalidateNow();
	}

	private void AddParameterAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca })
		{
			ca.AddArgument();
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void RemoveParameterAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel ca)
		{
			ca.RemoveArgument(arg);
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void AddGenericParamAttribute_Click(object? sender, RoutedEventArgs e)
	{
		var row = (sender as Control)?.DataContext as GenericParamRowViewModel ?? FindParent<GenericParamRowViewModel>(sender);
		if (row is not null)
			row.CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });
		ViewModel?.RevalidateNow();
	}

	private void RemoveGenericParamAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca } && FindParent<GenericParamRowViewModel>(sender) is { } row)
			row.CustomAttributes.Remove(ca);
		ViewModel?.RevalidateNow();
	}

	private void AddGenericParamAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeRowViewModel ca })
		{
			ca.AddArgument();
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private void RemoveGenericParamAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: CustomAttributeArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel ca)
		{
			ca.RemoveArgument(arg);
			ca.RefreshDisplayText();
			ViewModel?.RevalidateNow();
		}
	}

	private async void PickEnumValue_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeArgumentRowViewModel arg })
			return;
		await PickEnumValueCoreAsync(arg.Type, name => { arg.Value = name; (arg.Owner as CustomAttributeRowViewModel)?.RefreshDisplayText(); });
	}

	private async Task PickEnumValueCoreAsync(string? currentType, Action<string> setValue)
	{
		if (ViewModel is null || _assembly is null)
			return;
		var typeName = (currentType ?? "").Trim();
		if (typeName.Length == 0)
			return;
		var td = FindEnumType(typeName);
		if (td is null || !td.IsEnum)
		{
			ViewModel.SetError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Type '{0}' is not an enum."), typeName));
			return;
		}
		var entries = new List<(string Name, string Display)>();
		foreach (var f in td.Fields.Where(f => f.IsLiteral))
			entries.Add((f.Name?.String ?? "", $"{f.Name} = {ConstantValueParser.FormatConstant(f.Constant?.Value)}"));
		if (entries.Count == 0)
		{
			ViewModel.SetError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Enum '{0}' has no members."), typeName));
			return;
		}
		var list = new ListBox
		{
			ItemsSource = entries.Select(e => e.Display).ToList(),
			Height = 220,
			Margin = new Thickness(8),
		};
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
		buttons.Children.Add(cancel);
		buttons.Children.Add(ok);
		var stack = new StackPanel();
		stack.Children.Add(list);
		stack.Children.Add(buttons);
		var win = new Window
		{
			Title = Localization.T("Pick Enum Value"),
			Width = 340,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = stack,
		};
		ok.Click += (_, _) => win.Close(true);
		cancel.Click += (_, _) => win.Close(false);
		list.DoubleTapped += (_, _) => win.Close(true);
		var accepted = await win.ShowDialog<bool?>(this);
		if (accepted != true)
			return;
		var idx = list.SelectedIndex;
		if (idx >= 0 && idx < entries.Count)
		{
			setValue(entries[idx].Name);
			ViewModel.RevalidateNow();
		}
	}

	private TypeDef? FindEnumType(string typeName)
	{
		if (_assembly is null)
			return null;
		TypeDef? Find(ModuleDef module)
		{
			var normalized = typeName.Trim();
			return module.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, normalized, StringComparison.Ordinal))
				?? module.GetTypes().FirstOrDefault(t => string.Equals(t.Name?.String, normalized, StringComparison.Ordinal));
		}
		var found = Find(ViewModel?.ActiveModule ?? _assembly.Module);
		if (found is not null)
			return found;
		foreach (var loadedModule in _assembly.Modules)
		{
			found = Find(loadedModule);
			if (found is not null)
				return found;
		}
		if (_main is not null)
		{
			foreach (var asm in _main.Workspace.Assemblies)
			{
				foreach (var loadedModule in asm.Modules)
				{
					found = Find(loadedModule);
					if (found is not null)
						return found;
				}
			}
		}
		return null;
	}

	private async void PickCustomAttributeConstructor_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeRowViewModel row })
			return;
		var choice = await PickConstructorAsync(row);
		if (choice is not null)
			await ApplyConstructorChoiceAsync(row, choice);
	}

	private sealed record ConstructorChoice(string TypeFullName, string[] ParameterTypes, string Display)
	{
		public override string ToString() => Display;
	}

	private async Task<ConstructorChoice?> PickConstructorAsync(CustomAttributeRowViewModel row)
	{
		// Reuse the TypePickerDialog to choose the attribute type first, then choose one of its
		// public instance constructors. Loaded workspace assemblies are searched.
		var assembly = _assembly;
		if (assembly is null)
			return null;
		var module = ViewModel?.ActiveModule ?? assembly.Module;
		var current = (row.ConstructorType ?? "").Trim();
		if (_main is not null)
		{
			var picker = new TypePickerDialog(module, current);
			var pickedType = await picker.ShowDialog<string?>(this);
			if (string.IsNullOrWhiteSpace(pickedType))
				return null;
			current = pickedType!.Trim();
		}
		var choices = FindConstructorChoices(module, current);
		if (choices.Count == 0)
			return null;
		if (choices.Count == 1)
			return choices[0];
		// Prefer a constructor matching the current row argument count if possible.
		var match = choices.FirstOrDefault(c => c.ParameterTypes.Length == row.ConstructorArguments.Count) ?? choices[0];
		return match;
	}

	private List<ConstructorChoice> FindConstructorChoices(ModuleDef module, string typeName)
	{
		var list = new List<ConstructorChoice>();
		var ctx = new TypeNameParserContext(module);
		TypeDef? attrType = null;
		try
		{
			attrType = module.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal));
			if (attrType is null && _assembly is not null)
			{
				foreach (var loadedModule in _assembly.Modules)
				{
					attrType = loadedModule.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal));
					if (attrType is not null)
						break;
				}
			}
			if (attrType is null && _main is not null)
			{
				foreach (var asm in _main.Workspace.Assemblies)
				{
					foreach (var loadedModule in asm.Modules)
					{
						attrType = loadedModule.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal));
						if (attrType is not null)
							break;
					}
					if (attrType is not null)
						break;
				}
			}
		}
		catch { }
		if (attrType is not null)
		{
			foreach (var m in attrType.Methods.Where(m => m.Name == ".ctor" && m.MethodSig is not null))
			{
				var ps = m.MethodSig!.Params.Select(p => TypeNameFormatter.FormatEditable(p)).ToArray();
				list.Add(new ConstructorChoice(TypeNameFormatter.FormatTypeDefOrRef(attrType), ps,
					$"{TypeNameFormatter.FormatTypeDefOrRef(attrType)}({string.Join(", ", ps)})"));
			}
			return list;
		}
		// Fall back to a single choice with no known parameter signature.
		if (!string.IsNullOrWhiteSpace(typeName))
			list.Add(new ConstructorChoice(typeName, Array.Empty<string>(), typeName + "()"));
		return list;
	}

	private async Task ApplyConstructorChoiceAsync(CustomAttributeRowViewModel row, ConstructorChoice choice)
	{
		ViewModel?.ApplyCustomAttributeConstructor(row, choice.TypeFullName, choice.ParameterTypes);
		await Task.CompletedTask;
	}

	private static string DefaultAttributeValue(string type)
	{
		var t = (type ?? "").Trim();
		if (t is "bool" or "System.Boolean") return "false";
		if (t is "char" or "System.Char") return "0";
		if (t is "string" or "System.String") return "";
		if (t is "sbyte" or "System.SByte" or "byte" or "System.Byte" or "short" or "System.Int16" or "ushort" or "System.UInt16" or
			"int" or "System.Int32" or "uint" or "System.UInt32" or "long" or "System.Int64" or "ulong" or "System.UInt64" or
			"float" or "System.Single" or "double" or "System.Double")
			return "0";
		if (t.EndsWith("[]", StringComparison.Ordinal)) return "[]";
		if (t.Contains("System.Type", StringComparison.Ordinal)) return "System.Object";
		return "0";
	}

	private void AddGenericParam_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddGenericParam();

	private void RemoveGenericParam_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: GenericParamRowViewModel row })
			ViewModel.RemoveGenericParam(row);
	}

	// ---------------------------------------------------------------------
	// Interfaces
	// ---------------------------------------------------------------------

	private void AddInterface_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddInterface();

	private void RemoveInterface_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: InterfaceRowViewModel row })
			ViewModel.RemoveInterface(row);
	}

	private async void BrowseInterfaceType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || _assembly is null || sender is not Control { DataContext: InterfaceRowViewModel row })
			return;
		var owner = ViewModel.GetSignatureOwnerContext();
		var result = await SignatureEditorDialogs.PickTypeDefOrRefAsync(this, _assembly, row.TypeName, owner.OwnerType, owner.OwnerMethod,
			ViewModel.ActiveModule, Localization.T("Pick Interface Type"));
		if (!string.IsNullOrWhiteSpace(result))
		{
			row.TypeName = result!;
			ViewModel.RevalidateNow();
		}
	}

	private void AddInterfaceAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: InterfaceRowViewModel row })
			ViewModel.AddInterfaceCustomAttribute(row);
	}

	private void RemoveInterfaceAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeRowViewModel ca })
			return;
		if (FindParent<InterfaceRowViewModel>(sender) is { } row)
			ViewModel.RemoveInterfaceCustomAttribute(row, ca);
	}

	private static T? FindParent<T>(object? sender) where T : class
	{
		if (sender is Avalonia.Visual visual)
		{
			foreach (var ancestor in Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(visual))
				if (ancestor.DataContext is T match)
					return match;
		}
		return null;
	}

	private async void PickResourceAssembly_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null)
			return;
		var items = new List<ResourceAssemblyChoice>();
		if (_main is not null)
		{
			foreach (var asm in _main.Workspace.Assemblies)
			{
				if (asm.Assembly is null)
					continue;
				items.Add(new ResourceAssemblyChoice(asm, null, asm.FullAssemblyName));
			}
		}
		try
		{
			foreach (var asmRef in (ViewModel.ActiveModule ?? _assembly?.Module)?.GetAssemblyRefs() ?? Enumerable.Empty<AssemblyRef>())
			{
				if (string.IsNullOrWhiteSpace(asmRef.Name?.String))
					continue;
				if (items.Any(i => i.Assembly is { Assembly: { } a } && string.Equals(a.Name?.String, asmRef.Name?.String, StringComparison.OrdinalIgnoreCase)))
					continue;
				items.Add(new ResourceAssemblyChoice(null, asmRef, asmRef.FullName));
			}
		}
		catch
		{
		}
		if (items.Count == 0)
		{
			ViewModel.SetError(Localization.T("No loaded assemblies or assembly references are available to pick from."));
			return;
		}
		var list = new ListBox
		{
			ItemsSource = items.Select(i => i.Display).ToList(),
			Height = 240,
			Margin = new Thickness(8),
		};
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
		buttons.Children.Add(cancel);
		buttons.Children.Add(ok);
		var stack = new StackPanel();
		stack.Children.Add(list);
		stack.Children.Add(buttons);
		var win = new Window
		{
			Title = Localization.T("Pick Assembly"),
			Width = 520,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = stack,
		};
		ok.Click += (_, _) => win.Close(true);
		cancel.Click += (_, _) => win.Close(false);
		list.DoubleTapped += (_, _) => win.Close(true);
		var accepted = await win.ShowDialog<bool?>(this);
		if (accepted != true || list.SelectedIndex < 0 || list.SelectedIndex >= items.Count)
			return;
		var chosen = items[list.SelectedIndex];
		if (chosen.Assembly is not null)
		{
			ViewModel.SelectResourceAssembly(chosen.Assembly);
		}
		else if (chosen.Reference is { } asmRef)
		{
			ViewModel.ResourceAssemblyName = asmRef.Name?.String ?? "";
			ViewModel.ResourceAssemblyVersionText = asmRef.Version?.ToString() ?? "0.0.0.0";
			ViewModel.ResourceAssemblyCulture = asmRef.Culture?.String ?? "";
			var token = asmRef.PublicKeyOrToken is PublicKeyToken pkt ? pkt.Data
				: asmRef.PublicKeyOrToken is PublicKey pk ? pk.Token.Data
				: Array.Empty<byte>();
			ViewModel.ResourceAssemblyTokenHex = token is { Length: > 0 } ? MetadataOptionParsing.FormatHex(token) : "";
		}
		ViewModel.RevalidateNow();
	}

	private sealed record ResourceAssemblyChoice(LoadedAssembly? Assembly, AssemblyRef? Reference, string Display);

	// ---------------------------------------------------------------------
	// Custom attributes
	// ---------------------------------------------------------------------

	private void AddCustomAttribute_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddCustomAttribute();

	private void RemoveCustomAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: CustomAttributeRowViewModel row })
			ViewModel.RemoveCustomAttribute(row);
	}

	private void AddCustomAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: CustomAttributeRowViewModel row })
			ViewModel.AddCustomAttributeArgument(row);
	}

	private void RemoveCustomAttributeArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeArgumentRowViewModel arg })
			return;
		if (arg.Owner is CustomAttributeRowViewModel row)
			ViewModel.RemoveCustomAttributeArgument(row, arg);
	}

	private void AddCustomAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: CustomAttributeRowViewModel row })
			ViewModel.AddCustomAttributeNamedArgument(row);
	}

	private void RemoveCustomAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg })
			return;
		if (arg.Owner is CustomAttributeRowViewModel row)
			ViewModel.RemoveCustomAttributeNamedArgument(row, arg);
	}

	// ---------------------------------------------------------------------
	// Security declarations
	// ---------------------------------------------------------------------

	private void AddDeclSecurity_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddDeclSecurity();

	private void RemoveDeclSecurity_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: DeclSecurityRowViewModel row })
			ViewModel.RemoveDeclSecurity(row);
	}

	private void AddSecurityAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: DeclSecurityRowViewModel row })
			ViewModel.AddSecurityAttribute(row);
	}

	private void RemoveSecurityAttribute_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: SecurityAttributeRowViewModel attr })
			return;
		if (FindParent<DeclSecurityRowViewModel>(sender) is { } row)
			ViewModel.RemoveSecurityAttribute(row, attr);
	}

	private void AddSecurityNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: SecurityAttributeRowViewModel attr })
			ViewModel.AddSecurityNamedArgument(attr);
	}

	private void RemoveSecurityNamedArgument_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg })
			return;
		if (arg.Owner is SecurityAttributeRowViewModel attr)
			ViewModel.RemoveSecurityNamedArgument(attr, arg);
	}

	// ---------------------------------------------------------------------
	// Property / event methods
	// ---------------------------------------------------------------------

	private void ClearPropertyGetter_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			ViewModel.GetterMethodToken = null;
	}

	private void ClearPropertySetter_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			ViewModel.SetterMethodToken = null;
	}

	private void ClearEventAdd_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			ViewModel.AddMethodToken = null;
	}

	private void ClearEventRemove_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			ViewModel.RemoveMethodToken = null;
	}

	private void ClearEventFire_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null)
			ViewModel.FireMethodToken = null;
	}

	private void AddPropertyGetter_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddPropertyAdditionalGetter();
	private void AddPropertySetter_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddPropertyAdditionalSetter();
	private void AddOtherMethod_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null)
			return;
		if (ViewModel.IsEventSection)
			ViewModel.AddEventOtherMethod();
		else
			ViewModel.AddPropertyOtherMethod();
	}
	private void RemovePropertyGetter_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: MethodSelectionRowViewModel row })
			ViewModel.RemovePropertyAdditionalGetter(row);
	}
	private void RemovePropertySetter_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: MethodSelectionRowViewModel row })
			ViewModel.RemovePropertyAdditionalSetter(row);
	}
	private void RemovePropertyOtherMethod_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: MethodSelectionRowViewModel row })
			ViewModel.RemovePropertyOtherMethod(row);
	}
	private void RemoveEventOtherMethod_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: MethodSelectionRowViewModel row })
			ViewModel.RemoveEventOtherMethod(row);
	}
	private void AddMethodOverride_Click(object? sender, RoutedEventArgs e) => ViewModel?.AddMethodOverride();
	private void RemoveMethodOverride_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is not null && sender is Control { DataContext: MethodOverrideRowViewModel row })
			ViewModel.RemoveMethodOverride(row);
	}

	private async void BrowsePublicKeyFile_Click(object? sender, RoutedEventArgs e)
	{
		if (_main is null || ViewModel is null)
			return;
		var files = await _main.Dialogs.PickFilesAsync(Localization.T("Open Public Key File"));
		if (files is null || files.Length == 0)
			return;
		try
		{
			var bytes = await File.ReadAllBytesAsync(files[0]);
			ViewModel.PublicKeyText = Convert.ToHexString(bytes).ToLowerInvariant();
			ViewModel.AssemblyPublicKeyFlag = bytes.Length > 0;
		}
		catch (Exception ex)
		{
			await _main.Dialogs.ShowMessageAsync(Localization.T("Open Public Key File"), ex.Message, isError: true);
		}
	}

	// ---------------------------------------------------------------------
	// Type picker
	// ---------------------------------------------------------------------

	private void BrowseType_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel is null || sender is not Button { Tag: string tag })
			return;
		var current = tag switch
		{
			"Base" => ViewModel.BaseTypeText,
			"Return" => ViewModel.ReturnTypeText,
			"Field" => ViewModel.FieldTypeText,
			"Property" => ViewModel.PropertyTypeText,
			"Event" => ViewModel.EventTypeText,
			_ => "",
		};
		_ = ApplyPickedTypeAsync(tag, current);
	}

	private async Task ApplyPickedTypeAsync(string tag, string current)
	{
		if (_assembly is null || ViewModel is null)
			return;
		var owner = ViewModel.GetSignatureOwnerContext();
		string? result;
		if (tag == "Base" || tag == "Event")
		{
			result = await SignatureEditorDialogs.PickTypeDefOrRefAsync(this, _assembly, current, owner.OwnerType, owner.OwnerMethod,
				ViewModel.ActiveModule, tag == "Base" ? Localization.T("Pick Base Type") : Localization.T("Pick Event Handler Type"));
		}
		else
		{
			var title = tag switch
			{
				"Return" => Localization.T("Pick Return Type"),
				"Field" => Localization.T("Pick Field Type"),
				"Property" => Localization.T("Pick Property Type"),
				_ => Localization.T("Pick Type"),
			};
			result = await SignatureEditorDialogs.PickTypeSigAsync(this, _assembly, current, owner.OwnerType, owner.OwnerMethod,
				ViewModel.ActiveModule, allowVoid: tag == "Return", title: title);
		}
		if (string.IsNullOrWhiteSpace(result) || ViewModel is null)
			return;
		switch (tag)
		{
		case "Base": ViewModel.BaseTypeText = result; break;
		case "Return": ViewModel.ReturnTypeText = result; break;
		case "Field": ViewModel.FieldTypeText = result; break;
		case "Property": ViewModel.PropertyTypeText = result; break;
		case "Event": ViewModel.EventTypeText = result; break;
		}
		ViewModel.RevalidateNow();
	}
}
