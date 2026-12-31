using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>Full type signature creator/editor dialog (ported from TypeSigCreatorDlg).</summary>
public sealed class TypeSigCreatorDialog : Window
{
	public TypeSigCreatorDialog(LoadedAssembly assembly, string? current = null, TypeDef? ownerType = null, MethodDef? ownerMethod = null,
		ModuleDef? module = null, bool allowVoid = true, string title = "Create Type", bool allowNull = false)
	{
		ViewModel = new TypeSigCreatorViewModel(assembly, ownerType, ownerMethod, allowNull: allowNull, module: module, title: title);
		if (!string.IsNullOrWhiteSpace(current))
			ViewModel.TypeText = current!;
		Title = Localization.T(title);
		Width = 660;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;
		BuildUi(assembly, module ?? assembly.Module, allowVoid);
		ViewModel.PickTypeHandler = async (cur, _) =>
		{
			var dialog = new TypePickerDialog(module ?? assembly.Module, cur);
			return await dialog.ShowDialog<string?>(this);
		};
		ViewModel.PickFnPtrHandler = async vm =>
		{
			var dialog = new MethodSigCreatorDialog(assembly, null, ownerType, ownerMethod, module: module ?? assembly.Module, title: Localization.T("Create Function Pointer Signature"));
			var ok = await dialog.ShowDialog<bool?>(this) == true;
			if (ok && dialog.Result is not null)
				return ViewModel.AddFnPtr(dialog.Result);
			return false;
		};
	}

	public TypeSigCreatorViewModel ViewModel { get; }
	public string? Result { get; private set; }

	private void BuildUi(LoadedAssembly assembly, ModuleDef module, bool allowVoid)
	{
		var vm = ViewModel;
		var main = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		main.Children.Add(new TextBlock { Text = Localization.T("Type signature text (C#-style, including arrays, generics, modifiers and function pointers)"), FontSize = 11.5 });
		var textBox = new TextBox { Text = vm.TypeText, AcceptsReturn = false, MinHeight = 30, PlaceholderText = "int, System.Collections.Generic.List<string>, delegate*<int, void>" };
		textBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.TypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		main.Children.Add(textBox);
		var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, FontSize = 11.5 };
		error.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.ErrorMessage)));
		main.Children.Add(error);
		var info = new TextBlock { FontSize = 11.5, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
		info.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.TypeSigDnlibFullName)));
		main.Children.Add(new TextBlock { Text = Localization.T("dnlib full name:"), FontSize = 11, FontWeight = FontWeight.SemiBold });
		main.Children.Add(info);
		var langInfo = new TextBlock { FontSize = 11.5, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
		langInfo.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.TypeSigLanguageFullName)));
		main.Children.Add(new TextBlock { Text = Localization.T("Round-trip type text:"), FontSize = 11, FontWeight = FontWeight.SemiBold });
		main.Children.Add(langInfo);

		var leafRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		leafRow.Children.Add(new TextBlock { Text = Localization.T("Leaf type"), VerticalAlignment = VerticalAlignment.Center });
		var leafBox = new TextBox { MinHeight = 26, PlaceholderText = Localization.T("Type name for new leaf / modifier / generic type") };
		leafBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.LeafTypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(leafBox, 1);
		leafRow.Children.Add(leafBox);
		var pickLeaf = new Button { Content = Localization.T("Pick Type…"), MinWidth = 92 };
		pickLeaf.Click += async (_, _) => await vm.AddTypeDefOrRefFromPickerAsync();
		Grid.SetColumn(pickLeaf, 2);
		leafRow.Children.Add(pickLeaf);
		main.Children.Add(leafRow);

		// Structural buttons (mirrors TypeSigCreatorVM command set).
		var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
		void AddButton(string header, Action action, string? tooltip = null, bool enabled = true)
		{
			var b = new Button { Content = header, Margin = new Thickness(0, 0, 6, 6), MinHeight = 26, Padding = new Thickness(8, 2) };
			b.IsEnabled = enabled;
			b.Click += (_, _) => action();
			if (tooltip is not null)
				ToolTip.SetTip(b, tooltip);
			buttons.Children.Add(b);
		}
		AddButton(Localization.T("Clear"), vm.Clear);
		AddButton(Localization.T("Remove Last"), vm.RemoveLast);
		AddButton(Localization.T("Type…"), () => _ = vm.AddTypeDefOrRefFromPickerAsync());
		AddButton(Localization.T("Generic Var"), () => vm.AddGenericVar(), Localization.T("Wrap in a type generic parameter (!N)"), vm.CanAddGenericTypeVarAlways);
		AddButton(Localization.T("Generic MVar"), () => vm.AddGenericMVar(), Localization.T("Wrap in a method generic parameter (!!N)"), vm.CanAddGenericMethodVarAlways);
		AddButton(Localization.T("Generic Inst…"), async () =>
		{
			var pickedType = await PickTypeAsync(module, vm.LeafTypeText);
			if (string.IsNullOrWhiteSpace(pickedType))
				return;
			vm.LeafTypeText = pickedType!;
			var td = new TypeNameParserContext(module).ParseTypeDefOrRef(pickedType).ResolveTypeDef();
			if (td is null || td.GenericParameters.Count == 0)
			{
				vm.SetTypeSigText(pickedType!);
				return;
			}
			var argsText = await PromptWindow.PromptAsync(this, Localization.T("Generic arguments"), string.Format(Localization.T("Comma-separated type arguments ({0}):"), td.GenericParameters.Count), string.Join(", ", Enumerable.Repeat("System.Object", td.GenericParameters.Count)));
			if (argsText is null)
				return;
			var parts = argsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			vm.AddGenericInst(pickedType, parts);
		});
		AddButton(Localization.T("FnPtr…"), () => _ = vm.PickFnPtrHandler?.Invoke(vm.FnPtrSignature));
		AddButton(Localization.T("Ptr"), () => vm.AddPtr(), Localization.T("Wrap in a pointer (*)"));
		AddButton(Localization.T("ByRef"), () => vm.AddByRef(), Localization.T("Wrap in a byref (&)"));
		AddButton(Localization.T("SZArray"), () => vm.AddSZArray(), Localization.T("Wrap in a single-dimensional zero-based array ([])"));
		AddButton(Localization.T("Array"), () => vm.AddArray(), Localization.T("Wrap in a general array using rank/sizes/lower bounds"));
		AddButton(Localization.T("modreq…"), async () =>
		{
			var picked = await PickTypeAsync(module, vm.LeafTypeText);
			if (!string.IsNullOrWhiteSpace(picked))
				vm.AddModReq(picked);
		});
		AddButton(Localization.T("modopt…"), async () =>
		{
			var picked = await PickTypeAsync(module, vm.LeafTypeText);
			if (!string.IsNullOrWhiteSpace(picked))
				vm.AddModOpt(picked);
		});
		AddButton(Localization.T("Pinned"), () => vm.AddPinned(), Localization.T("Wrap in a pinned modifier"));
		main.Children.Add(buttons);

		var arrayGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,70,Auto,*,Auto,*"), ColumnSpacing = 6 };
		arrayGrid.Children.Add(new TextBlock { Text = Localization.T("Array rank"), VerticalAlignment = VerticalAlignment.Center });
		var rank = new TextBox { MinHeight = 26 };
		rank.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.ArrayRankText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(rank, 1);
		arrayGrid.Children.Add(rank);
		var lbLabel = new TextBlock { Text = Localization.T("Sizes"), VerticalAlignment = VerticalAlignment.Center };
		Grid.SetColumn(lbLabel, 2);
		arrayGrid.Children.Add(lbLabel);
		var sizes = new TextBox { MinHeight = 26, PlaceholderText = Localization.T("Optional comma-separated sizes") };
		sizes.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.ArraySizesText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(sizes, 3);
		arrayGrid.Children.Add(sizes);
		var lowerLabel = new TextBlock { Text = Localization.T("Lower bounds"), VerticalAlignment = VerticalAlignment.Center };
		Grid.SetColumn(lowerLabel, 4);
		arrayGrid.Children.Add(lowerLabel);
		var lower = new TextBox { MinHeight = 26, PlaceholderText = Localization.T("Optional comma-separated lower bounds") };
		lower.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.ArrayLowerBoundsText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(lower, 5);
		arrayGrid.Children.Add(lower);
		main.Children.Add(arrayGrid);

		var gvRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,80,*"), ColumnSpacing = 6 };
		gvRow.Children.Add(new TextBlock { Text = Localization.T("Generic var number"), VerticalAlignment = VerticalAlignment.Center });
		var gvBox = new TextBox { MinHeight = 26 };
		gvBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.GenericVariableNumberText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(gvBox, 1);
		gvRow.Children.Add(gvBox);
		main.Children.Add(gvRow);

		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(false);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Bind(IsEnabledProperty, new Avalonia.Data.Binding(nameof(TypeSigCreatorViewModel.IsValid)));
		ok.Click += (_, _) => TryAccept();
		footer.Children.Add(cancel);
		footer.Children.Add(ok);
		main.Children.Add(footer);
		Content = new ScrollViewer { Content = main, MaxHeight = 650 };
	}

	public bool TryAccept()
	{
		if (!ViewModel.TryCommitText())
			return false;
		Result = ViewModel.TypeSig is null ? null : TypeNameFormatter.FormatEditable(ViewModel.TypeSig);
		Close(true);
		return true;
	}

	private async Task<string?> PickTypeAsync(ModuleDef module, string? current)
	{
		var dialog = new TypePickerDialog(module, current);
		return await dialog.ShowDialog<string?>(this);
	}
}

/// <summary>Method/property signature creator dialog used for function pointers and StandAloneSig edits.</summary>
public sealed class MethodSigCreatorDialog : Window
{
	private readonly LoadedAssembly _assembly;
	private readonly ModuleDef _module;
	private readonly TypeDef? _ownerType;
	private readonly MethodDef? _ownerMethod;
	public MethodSigCreatorDialog(LoadedAssembly assembly, MethodSig? current = null, TypeDef? ownerType = null, MethodDef? ownerMethod = null,
		bool isProperty = false, ModuleDef? module = null, string title = "Create Method Signature")
	{
		_assembly = assembly;
		_module = module ?? assembly.Module;
		_ownerType = ownerType;
		_ownerMethod = ownerMethod;
		ViewModel = new MethodSigCreatorViewModel(assembly, ownerType, ownerMethod, isProperty, _module);
		ViewModel.LoadFrom(current);
		Title = Localization.T(title);
		Width = 700;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;
		BuildUi();
	}

	public MethodSigCreatorViewModel ViewModel { get; }
	public MethodSig? Result { get; private set; }

	private void BuildUi()
	{
		var vm = ViewModel;
		var main = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		var flags = new WrapPanel { Orientation = Orientation.Horizontal };
		flags.Children.Add(new TextBlock { Text = Localization.T("Calling convention"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
		var conv = new ComboBox { ItemsSource = vm.CallingConventionItems, SelectedIndex = vm.CallingConventionIndex, Width = 140, Margin = new Thickness(0, 0, 12, 0) };
		conv.Bind(ComboBox.SelectedIndexProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.CallingConventionIndex)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(conv);
		var generic = new CheckBox { Content = "Generic", IsChecked = vm.IsGeneric, Margin = new Thickness(0, 0, 8, 0) };
		generic.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.IsGeneric)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(generic);
		var genCount = new TextBox { Width = 56, MinHeight = 26, Margin = new Thickness(0, 0, 12, 0) };
		genCount.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.GenericParameterCountText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(genCount);
		var hasThis = new CheckBox { Content = "HasThis", IsChecked = vm.HasThis, Margin = new Thickness(0, 0, 8, 0) };
		hasThis.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.HasThis)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(hasThis);
		var explicitThis = new CheckBox { Content = "ExplicitThis", IsChecked = vm.ExplicitThis };
		explicitThis.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.ExplicitThis)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(explicitThis);
		main.Children.Add(flags);

		var retRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		retRow.Children.Add(new TextBlock { Text = Localization.T("Return type"), VerticalAlignment = VerticalAlignment.Center });
		var retBox = new TextBox { MinHeight = 28 };
		retBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.ReturnTypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(retBox, 1);
		retRow.Children.Add(retBox);
		var retPick = new Button { Content = "…", MinWidth = 32 };
		retPick.Click += async (_, _) => await PickTypeIntoAsync(vm.ReturnTypeText, allowVoid: true, s => vm.ReturnTypeText = s);
		Grid.SetColumn(retPick, 2);
		retRow.Children.Add(retPick);
		main.Children.Add(retRow);

		main.Children.Add(new TextBlock { Text = Localization.T("Parameters"), FontWeight = FontWeight.SemiBold, FontSize = 11.5 });
		var paramPanel = new StackPanel { Spacing = 4 };
		void RefreshParams()
		{
			paramPanel.Children.Clear();
			foreach (var row in vm.Parameters.ToList())
			{
				var item = row;
				paramPanel.Children.Add(BuildTypeRow(item, vm.Parameters, async current => await PickTypeIntoAsync(current, false, s => item.Type = s)));
			}
			var add = new Button { Content = Localization.T("Add Parameter"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddParameter(); RefreshParams(); };
			paramPanel.Children.Add(add);
		}
		RefreshParams();
		main.Children.Add(new ScrollViewer { Content = paramPanel, MaxHeight = 180, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

		main.Children.Add(new TextBlock { Text = Localization.T("Sentinel parameters (params after vararg sentinel)"), FontWeight = FontWeight.SemiBold, FontSize = 11.5 });
		var sentinelPanel = new StackPanel { Spacing = 4 };
		void RefreshSentinel()
		{
			sentinelPanel.Children.Clear();
			foreach (var row in vm.SentinelParameters.ToList())
			{
				var item = row;
				sentinelPanel.Children.Add(BuildTypeRow(item, vm.SentinelParameters, async current => await PickTypeIntoAsync(current, false, s => item.Type = s)));
			}
			var add = new Button { Content = Localization.T("Add Sentinel Parameter"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddSentinelParameter(); RefreshSentinel(); };
			sentinelPanel.Children.Add(add);
		}
		RefreshSentinel();
		main.Children.Add(new ScrollViewer { Content = sentinelPanel, MaxHeight = 120, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

		var error = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
		error.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(MethodSigCreatorViewModel.ErrorMessage)));
		main.Children.Add(error);
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(false);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Click += (_, _) => TryAccept();
		footer.Children.Add(cancel);
		footer.Children.Add(ok);
		main.Children.Add(footer);
		Content = new ScrollViewer { Content = main, MaxHeight = 650 };
	}

	private Control BuildTypeRow(SignatureTypeRowViewModel row, System.Collections.ObjectModel.ObservableCollection<SignatureTypeRowViewModel> collection, Func<string?, Task> pick)
	{
		var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 4 };
		var box = new TextBox { MinHeight = 26, Text = row.Type };
		box.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(SignatureTypeRowViewModel.Type)) { Mode = Avalonia.Data.BindingMode.TwoWay, Source = row });
		grid.Children.Add(box);
		var pickButton = new Button { Content = "…", MinWidth = 30, MinHeight = 26 };
		pickButton.Click += async (_, _) => await pick(row.Type);
		Grid.SetColumn(pickButton, 1);
		grid.Children.Add(pickButton);
		var remove = new Button { Content = "✕", MinWidth = 30, MinHeight = 26 };
		remove.Click += (_, _) => collection.Remove(row);
		Grid.SetColumn(remove, 2);
		grid.Children.Add(remove);
		return grid;
	}

	private async Task PickTypeIntoAsync(string? current, bool allowVoid, Action<string> setter)
	{
		var dialog = new TypeSigCreatorDialog(_assembly, current, _ownerType, _ownerMethod, _module, allowVoid, Localization.T("Pick Type"));
		if (await dialog.ShowDialog<bool?>(this) == true && dialog.Result is not null)
			setter(dialog.Result);
	}

	public bool TryAccept()
	{
		if (!ViewModel.TryBuildMethodSig(out var sig, out _))
			return false;
		Result = sig;
		Close(true);
		return true;
	}
}

/// <summary>MemberRef creation/editor dialog (class parent, name, field or method signature).</summary>
public sealed class MemberRefEditorDialog : Window
{
	public MemberRefEditorDialog(LoadedAssembly assembly, MemberRefEditOptions? options = null, ModuleDef? module = null)
	{
		ViewModel = new MemberRefEditorViewModel(assembly, options, module);
		Title = options?.ExistingToken is { } t && t != 0 ? string.Format(Localization.T("Edit MemberRef 0x{0}"), t.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) : Localization.T("Create MemberRef");
		Width = 720;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;
		BuildUi(assembly, module ?? assembly.Module);
	}
	public MemberRefEditorViewModel ViewModel { get; }
	public MemberRefEditOptions? Result { get; private set; }
	private void BuildUi(LoadedAssembly assembly, ModuleDef module)
	{
		var vm = ViewModel;
		var main = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		var parentRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		parentRow.Children.Add(new TextBlock { Text = Localization.T("Parent type"), VerticalAlignment = VerticalAlignment.Center });
		var parentBox = new TextBox { MinHeight = 28 };
		parentBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.ParentTypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(parentBox, 1);
		parentRow.Children.Add(parentBox);
		var parentPick = new Button { Content = "…", MinWidth = 30 };
		parentPick.Click += async (_, _) => { var d = new TypePickerDialog(module, vm.ParentTypeText); var s = await d.ShowDialog<string?>(this); if (!string.IsNullOrWhiteSpace(s)) vm.ParentTypeText = s!; };
		Grid.SetColumn(parentPick, 2);
		parentRow.Children.Add(parentPick);
		main.Children.Add(parentRow);
		var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		nameRow.Children.Add(new TextBlock { Text = Localization.T("Name"), VerticalAlignment = VerticalAlignment.Center });
		var nameBox = new TextBox { MinHeight = 28 };
		nameBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.Name)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(nameBox, 1);
		nameRow.Children.Add(nameBox);
		var isField = new CheckBox { Content = Localization.T("Field"), IsChecked = vm.IsField };
		isField.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.IsField)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(isField, 2);
		nameRow.Children.Add(isField);
		main.Children.Add(nameRow);

		var fieldRow = new StackPanel { Spacing = 4, IsVisible = vm.IsField };
		fieldRow.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.IsField)));
		fieldRow.Children.Add(new TextBlock { Text = Localization.T("Field type") });
		var fieldBox = new TextBox { MinHeight = 28 };
		fieldBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.FieldTypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		fieldRow.Children.Add(fieldBox);
		main.Children.Add(fieldRow);

		var methodPanel = new StackPanel { Spacing = 6, IsVisible = vm.IsMethod };
		methodPanel.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.IsMethod)));
		var flags = new WrapPanel { Orientation = Orientation.Horizontal };
		var conv = new ComboBox { ItemsSource = MemberRefEditorViewModel.CallingConventionNames, SelectedIndex = vm.CallingConventionIndex, Width = 130, Margin = new Thickness(0, 0, 8, 0) };
		conv.Bind(ComboBox.SelectedIndexProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.CallingConventionIndex)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(conv);
		var hasThis = new CheckBox { Content = "HasThis", IsChecked = vm.HasThis, Margin = new Thickness(0, 0, 8, 0) };
		hasThis.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.HasThis)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(hasThis);
		var explicitThis = new CheckBox { Content = "ExplicitThis", IsChecked = vm.ExplicitThis, Margin = new Thickness(0, 0, 8, 0) };
		explicitThis.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.ExplicitThis)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(explicitThis);
		var generic = new CheckBox { Content = "Generic", IsChecked = vm.IsGeneric, Margin = new Thickness(0, 0, 8, 0) };
		generic.Bind(CheckBox.IsCheckedProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.IsGeneric)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(generic);
		var genCount = new TextBox { Width = 50, MinHeight = 26, Margin = new Thickness(0, 0, 8, 0) };
		genCount.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.GenericParameterCountText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(genCount);
		var sentinel = new TextBox { Width = 120, MinHeight = 26, PlaceholderText = Localization.T("Sentinel index") };
		sentinel.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.SentinelParameterIndexText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		flags.Children.Add(sentinel);
		methodPanel.Children.Add(flags);
		var retRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		retRow.Children.Add(new TextBlock { Text = Localization.T("Return type"), VerticalAlignment = VerticalAlignment.Center });
		var retBox = new TextBox { MinHeight = 26 };
		retBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.ReturnTypeText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(retBox, 1);
		retRow.Children.Add(retBox);
		var retPick = new Button { Content = "…", MinWidth = 30 };
		retPick.Click += async (_, _) => { var d = new TypeSigCreatorDialog(assembly, vm.ReturnTypeText, module: module, title: Localization.T("Pick Return Type")); if (await d.ShowDialog<bool?>(this) == true && d.Result is not null) vm.ReturnTypeText = d.Result; };
		Grid.SetColumn(retPick, 2);
		retRow.Children.Add(retPick);
		methodPanel.Children.Add(retRow);
		methodPanel.Children.Add(new TextBlock { Text = Localization.T("Parameter types") });
		var paramPanel = new StackPanel { Spacing = 3 };
		void RefreshParams()
		{
			paramPanel.Children.Clear();
			foreach (var row in vm.Parameters.ToList())
				paramPanel.Children.Add(BuildTypeRow(row, vm.Parameters, assembly, module, this));
			var add = new Button { Content = Localization.T("Add Parameter"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddParameter(); RefreshParams(); };
			paramPanel.Children.Add(add);
		}
		RefreshParams();
		methodPanel.Children.Add(new ScrollViewer { Content = paramPanel, MaxHeight = 150, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
		methodPanel.Children.Add(new TextBlock { Text = Localization.T("Parameters after sentinel (optional)") });
		var sPanel = new StackPanel { Spacing = 3 };
		void RefreshSentinel()
		{
			sPanel.Children.Clear();
			foreach (var row in vm.ParameterTypesAfterSentinel.ToList())
				sPanel.Children.Add(BuildTypeRow(row, vm.ParameterTypesAfterSentinel, assembly, module, this));
			var add = new Button { Content = Localization.T("Add Sentinel Parameter"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddSentinelParameter(); RefreshSentinel(); };
			sPanel.Children.Add(add);
		}
		RefreshSentinel();
		methodPanel.Children.Add(new ScrollViewer { Content = sPanel, MaxHeight = 110, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
		main.Children.Add(methodPanel);

		var caPanel = new StackPanel { Spacing = 4 };
		caPanel.Children.Add(new TextBlock { Text = Localization.T("Custom attributes"), FontWeight = FontWeight.SemiBold, FontSize = 11.5 });
		var caList = new StackPanel { Spacing = 3 };
		void RefreshCas()
		{
			caList.Children.Clear();
			foreach (var row in vm.CustomAttributes.ToList())
			{
				var item = row;
				var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
				var box = new TextBox { Text = item.ConstructorType, MinHeight = 24 };
				box.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(CustomAttributeRowViewModel.ConstructorType)) { Mode = Avalonia.Data.BindingMode.TwoWay, Source = item });
				rowGrid.Children.Add(box);
				var remove = new Button { Content = "✕", MinWidth = 30, MinHeight = 24 };
				remove.Click += (_, _) => { vm.CustomAttributes.Remove(item); RefreshCas(); };
				Grid.SetColumn(remove, 1);
				rowGrid.Children.Add(remove);
				caList.Children.Add(rowGrid);
			}
			var add = new Button { Content = Localization.T("Add Custom Attribute"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddCustomAttribute(); RefreshCas(); };
			caList.Children.Add(add);
		}
		RefreshCas();
		caPanel.Children.Add(caList);
		main.Children.Add(caPanel);

		var err = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
		err.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(MemberRefEditorViewModel.ErrorMessage)));
		main.Children.Add(err);
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(false);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Click += (_, _) => TryAccept();
		footer.Children.Add(cancel);
		footer.Children.Add(ok);
		main.Children.Add(footer);
		Content = new ScrollViewer { Content = main, MaxHeight = 700 };
	}

	internal static Control BuildTypeRow(SignatureTypeRowViewModel row, System.Collections.ObjectModel.ObservableCollection<SignatureTypeRowViewModel> collection, LoadedAssembly assembly, ModuleDef module, Window owner)
	{
		var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
		var box = new TextBox { MinHeight = 26, Text = row.Type };
		box.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(SignatureTypeRowViewModel.Type)) { Mode = Avalonia.Data.BindingMode.TwoWay, Source = row });
		grid.Children.Add(box);
		var pick = new Button { Content = "…", MinWidth = 30, MinHeight = 26 };
		pick.Click += async (_, _) =>
		{
			var d = new TypeSigCreatorDialog(assembly, row.Type, module: module, title: Localization.T("Pick Parameter Type"));
			if (await d.ShowDialog<bool?>(owner) == true && d.Result is not null)
				row.Type = d.Result;
		};
		Grid.SetColumn(pick, 1);
		grid.Children.Add(pick);
		var remove = new Button { Content = "✕", MinWidth = 30, MinHeight = 26 };
		remove.Click += (_, _) => collection.Remove(row);
		Grid.SetColumn(remove, 2);
		grid.Children.Add(remove);
		return grid;
	}

	public bool TryAccept()
	{
		if (!ViewModel.TryBuildOptions(out var options, out _))
			return false;
		Result = options;
		Close(true);
		return true;
	}
}

/// <summary>MethodSpec creation/editor dialog (generic method instantiation).</summary>
public sealed class MethodSpecEditorDialog : Window
{
	public MethodSpecEditorDialog(LoadedAssembly assembly, MethodSpecEditOptions? options = null, ModuleDef? module = null)
	{
		ViewModel = new MethodSpecEditorViewModel(assembly, options, module);
		Title = options?.ExistingToken is { } t && t != 0 ? string.Format(Localization.T("Edit MethodSpec 0x{0}"), t.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) : Localization.T("Create MethodSpec");
		Width = 620;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;
		BuildUi(assembly, module ?? assembly.Module);
	}
	public MethodSpecEditorViewModel ViewModel { get; }
	public MethodSpecEditOptions? Result { get; private set; }
	private void BuildUi(LoadedAssembly assembly, ModuleDef module)
	{
		var vm = ViewModel;
		var main = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		var methodRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
		methodRow.Children.Add(new TextBlock { Text = Localization.T("Method token"), VerticalAlignment = VerticalAlignment.Center });
		var tokenBox = new TextBox { MinHeight = 28, PlaceholderText = "0x06000001" };
		tokenBox.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(MethodSpecEditorViewModel.MethodTokenText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		Grid.SetColumn(tokenBox, 1);
		methodRow.Children.Add(tokenBox);
		var pickMethod = new Button { Content = Localization.T("Pick Method…"), MinWidth = 100 };
		pickMethod.Click += async (_, _) =>
		{
			var candidates = IlMethodEditor.EnumerateTokenCandidates(assembly, IlOperandKind.Method);
			var items = candidates.Select(c => new IlPickerItem(c.Token.ToString("X8", System.Globalization.CultureInfo.InvariantCulture), c.TokenText, c.Display, c.Kind, c)).ToList();
			var picker = new IlTokenPickerDialog(Localization.T("Pick Method"), Localization.T("Select a method, MemberRef or MethodSpec token."), items, vm.MethodTokenText.Replace("0x", "", StringComparison.OrdinalIgnoreCase));
			var selected = await picker.ShowDialog<IlPickerItem?>(this);
			if (selected?.Tag is IlTokenCandidate candidate)
				vm.MethodTokenText = $"0x{candidate.Token:X8}";
		};
		Grid.SetColumn(pickMethod, 2);
		methodRow.Children.Add(pickMethod);
		main.Children.Add(methodRow);
		main.Children.Add(new TextBlock { Text = Localization.T("Generic arguments"), FontWeight = FontWeight.SemiBold, FontSize = 11.5 });
		var argsPanel = new StackPanel { Spacing = 3 };
		void Refresh()
		{
			argsPanel.Children.Clear();
			foreach (var row in vm.GenericArguments.ToList())
				argsPanel.Children.Add(MemberRefEditorDialog.BuildTypeRow(row, vm.GenericArguments, assembly, module, this));
			var add = new Button { Content = Localization.T("Add Generic Argument"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddGenericArgument(); Refresh(); };
			argsPanel.Children.Add(add);
		}
		Refresh();
		main.Children.Add(new ScrollViewer { Content = argsPanel, MaxHeight = 200, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
		var caPanel = new StackPanel { Spacing = 4 };
		caPanel.Children.Add(new TextBlock { Text = Localization.T("Custom attributes"), FontWeight = FontWeight.SemiBold, FontSize = 11.5 });
		var caList = new StackPanel { Spacing = 3 };
		void RefreshCas()
		{
			caList.Children.Clear();
			foreach (var row in vm.CustomAttributes.ToList())
			{
				var item = row;
				var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
				var box = new TextBox { Text = item.ConstructorType, MinHeight = 24 };
				box.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(CustomAttributeRowViewModel.ConstructorType)) { Mode = Avalonia.Data.BindingMode.TwoWay, Source = item });
				grid.Children.Add(box);
				var remove = new Button { Content = "✕", MinWidth = 30, MinHeight = 24 };
				remove.Click += (_, _) => { vm.CustomAttributes.Remove(item); RefreshCas(); };
				Grid.SetColumn(remove, 1);
				grid.Children.Add(remove);
				caList.Children.Add(grid);
			}
			var add = new Button { Content = Localization.T("Add Custom Attribute"), MinHeight = 24 };
			add.Click += (_, _) => { vm.AddCustomAttribute(); RefreshCas(); };
			caList.Children.Add(add);
		}
		RefreshCas();
		caPanel.Children.Add(caList);
		main.Children.Add(caPanel);
		var err = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
		err.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(MethodSpecEditorViewModel.ErrorMessage)));
		main.Children.Add(err);
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(false);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Click += (_, _) => TryAccept();
		footer.Children.Add(cancel);
		footer.Children.Add(ok);
		main.Children.Add(footer);
		Content = new ScrollViewer { Content = main, MaxHeight = 680 };
	}
	public bool TryAccept()
	{
		if (!ViewModel.TryBuildOptions(out var options, out _))
			return false;
		Result = options;
		Close(true);
		return true;
	}
}

/// <summary>TypeSpec creation/editor dialog built on the full type signature editor.</summary>
public sealed class TypeSpecEditorDialog : Window
{
	private readonly LoadedAssembly _assembly;
	private readonly ModuleDef _module;
	private readonly TypeDef? _ownerType;
	private readonly MethodDef? _ownerMethod;
	public TypeSpecEditorDialog(LoadedAssembly assembly, TypeSpecEditOptions? options = null, ModuleDef? module = null, TypeDef? ownerType = null, MethodDef? ownerMethod = null)
	{
		_assembly = assembly;
		_module = module ?? assembly.Module;
		_ownerType = ownerType;
		_ownerMethod = ownerMethod;
		options ??= new TypeSpecEditOptions();
		ViewModel = new TypeSpecEditorViewModel(assembly, options, _module, ownerType, ownerMethod);
		Title = options.ExistingToken is { } t && t != 0 ? string.Format(Localization.T("Edit TypeSpec 0x{0}"), t.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) : Localization.T("Create TypeSpec");
		Width = 680;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		DataContext = ViewModel;
		BuildUi();
	}
	public TypeSpecEditorViewModel ViewModel { get; }
	public TypeSpecEditOptions? Result { get; private set; }
	private void BuildUi()
	{
		var vm = ViewModel;
		var main = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		main.Children.Add(new TextBlock { Text = Localization.T("Type signature for the TypeSpec row"), FontSize = 11.5 });
		var box = new TextBox { MinHeight = 30, PlaceholderText = "e.g. System.Collections.Generic.List<int>, int[0:4], delegate*<int, void>, modreq(System.Runtime.CompilerServices.IsVolatile) int" };
		box.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(TypeSpecEditorViewModel.SignatureText)) { Mode = Avalonia.Data.BindingMode.TwoWay });
		main.Children.Add(box);
		var edit = new Button { Content = Localization.T("Open Signature Editor…"), MinHeight = 26, HorizontalAlignment = HorizontalAlignment.Left };
		edit.Click += async (_, _) =>
		{
			var d = new TypeSigCreatorDialog(_assembly, vm.SignatureText, _ownerType, _ownerMethod, _module, allowVoid: false, title: Localization.T("Create TypeSpec"));
			if (await d.ShowDialog<bool?>(this) == true && d.Result is not null)
				vm.SignatureText = d.Result;
		};
		main.Children.Add(edit);
		var err = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
		err.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(TypeSpecEditorViewModel.ErrorMessage)));
		main.Children.Add(err);
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(false);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Click += (_, _) => TryAccept();
		footer.Children.Add(cancel);
		footer.Children.Add(ok);
		main.Children.Add(footer);
		Content = main;
	}
	public bool TryAccept()
	{
		if (!ViewModel.TryBuildOptions(out var options, out _))
			return false;
		Result = options;
		Close(true);
		return true;
	}
}

/// <summary>Simple modal text prompt helper used by signature editor dialogs.</summary>
public sealed class PromptWindow : Window
{
	private readonly TextBox _box;
	public PromptWindow(string title, string prompt, string initial = "")
	{
		Title = Localization.T(title);
		Width = 460;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		_box = new TextBox { Text = initial ?? "", MinHeight = 28 };
		var panel = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
		panel.Children.Add(new TextBlock { Text = Localization.T(prompt), TextWrapping = TextWrapping.Wrap });
		panel.Children.Add(_box);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		cancel.Click += (_, _) => Close(null);
		var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		ok.Click += (_, _) => Close(_box.Text ?? "");
		buttons.Children.Add(cancel);
		buttons.Children.Add(ok);
		panel.Children.Add(buttons);
		Content = panel;
		Opened += (_, _) => _box.Focus();
	}
	public string? Result { get; private set; }
	public static async Task<string?> PromptAsync(Window owner, string title, string prompt, string initial = "")
	{
		var win = new PromptWindow(title, prompt, initial);
		return await win.ShowDialog<string?>(owner);
	}
}

/// <summary>Shared entry points for signature dialogs used by metadata and IL editors.</summary>
public static class SignatureEditorDialogs
{
	public static async Task<string?> PickTypeSigAsync(Window owner, LoadedAssembly assembly, string? current,
		TypeDef? ownerType = null, MethodDef? ownerMethod = null, ModuleDef? module = null, bool allowVoid = true,
		string title = "Create Type", bool allowNull = false)
	{
		var dialog = new TypeSigCreatorDialog(assembly, current, ownerType, ownerMethod, module, allowVoid, title, allowNull);
		return await dialog.ShowDialog<bool?>(owner) == true ? dialog.Result : null;
	}

	public static async Task<string?> PickTypeDefOrRefAsync(Window owner, LoadedAssembly assembly, string? current,
		TypeDef? ownerType = null, MethodDef? ownerMethod = null, ModuleDef? module = null, string title = "Create Type")
	{
		var result = await PickTypeSigAsync(owner, assembly, current, ownerType, ownerMethod, module, allowVoid: false, title);
		if (string.IsNullOrWhiteSpace(result))
			return null;
		try
		{
			var sig = new TypeNameParserContext(module ?? assembly.Module, ownerType, ownerMethod).ParseTypeSig(result!, allowVoid: false);
			var tdr = sig.RemovePinnedAndModifiers() is TypeDefOrRefSig tds ? tds.TypeDefOrRef : new TypeSpecUser(sig);
			return TypeNameFormatter.FormatTypeDefOrRef(tdr);
		}
		catch
		{
			return result;
		}
	}

	public static async Task<MethodSig?> PickMethodSigAsync(Window owner, LoadedAssembly assembly, MethodSig? current,
		TypeDef? ownerType = null, MethodDef? ownerMethod = null, bool isProperty = false,
		ModuleDef? module = null, string title = "Create Method Signature")
	{
		var dialog = new MethodSigCreatorDialog(assembly, current, ownerType, ownerMethod, isProperty, module, title);
		return await dialog.ShowDialog<bool?>(owner) == true ? dialog.Result : null;
	}

	public static async Task<MemberRefEditOptions?> EditMemberRefAsync(Window owner, LoadedAssembly assembly,
		MemberRefEditOptions? options = null, ModuleDef? module = null)
	{
		var dialog = new MemberRefEditorDialog(assembly, options, module);
		return await dialog.ShowDialog<bool?>(owner) == true ? dialog.Result : null;
	}

	public static async Task<MethodSpecEditOptions?> EditMethodSpecAsync(Window owner, LoadedAssembly assembly,
		MethodSpecEditOptions? options = null, ModuleDef? module = null)
	{
		var dialog = new MethodSpecEditorDialog(assembly, options, module);
		return await dialog.ShowDialog<bool?>(owner) == true ? dialog.Result : null;
	}

	public static async Task<TypeSpecEditOptions?> EditTypeSpecAsync(Window owner, LoadedAssembly assembly,
		TypeSpecEditOptions? options = null, ModuleDef? module = null, TypeDef? ownerType = null, MethodDef? ownerMethod = null)
	{
		var dialog = new TypeSpecEditorDialog(assembly, options, module, ownerType, ownerMethod);
		return await dialog.ShowDialog<bool?>(owner) == true ? dialog.Result : null;
	}
}
