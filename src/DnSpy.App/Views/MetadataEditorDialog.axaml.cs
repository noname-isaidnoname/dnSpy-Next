using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;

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
				ViewModel.SetError(result.Error ?? "Metadata edit failed.");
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
		if (ViewModel is null || sender is not Control { DataContext: InterfaceRowViewModel row })
			return;
		var result = await PickTypeAsync(row.TypeName);
		if (!string.IsNullOrWhiteSpace(result))
			row.TypeName = result;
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
		var files = await _main.Dialogs.PickFilesAsync("Open Public Key File");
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
			await _main.Dialogs.ShowMessageAsync("Open Public Key File", ex.Message, isError: true);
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
		var result = await PickTypeAsync(current);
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
	}

	private async Task<string?> PickTypeAsync(string? current)
	{
		if (_assembly is null)
			return null;
		var dialog = new TypePickerDialog(_assembly.Module, current);
		if (dialog.ViewModel is null)
			return null;
		var result = await dialog.ShowDialog<string?>(this);
		return result;
	}
}
