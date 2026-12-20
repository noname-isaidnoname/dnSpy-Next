// Adapted from dnSpy AsmEditor (Copyright (C) 2014-2019 de4dot@gmail.com, GPLv3); rewritten for Avalonia/.NET 11.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>Type picker and type-signature builder dialog.</summary>
public partial class TypePickerDialog : Window
{
	public TypePickerDialog()
	{
		InitializeComponent();
	}

	public TypePickerDialog(ModuleDef module, string? current = null, bool allowVoid = true)
		: this()
	{
		ViewModel = new TypePickerViewModel(module, current, allowVoid);
		DataContext = ViewModel;
		Opened += (_, _) =>
		{
			SearchBox.Focus();
			SearchBox.SelectAll();
		};
	}

	public TypePickerViewModel ViewModel { get; } = null!;

	private void Ok_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel?.CanPick == true)
			Close(ViewModel.PreviewText);
	}

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

	private void List_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ViewModel?.CanPick == true)
			Close(ViewModel.PreviewText);
	}
}
