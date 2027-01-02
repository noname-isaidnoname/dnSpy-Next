using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>Options dialog for Add New NetModule to Assembly (ported from NetModuleOptionsDlg).</summary>
public sealed class NetModuleOptionsDialog : Window
{
	private readonly MainWindowViewModel _vm;
	private readonly LoadedAssembly _assembly;
	private readonly TextBox _nameBox;
	private readonly TextBox _mvidBox;
	private readonly ComboBox _clrVersionBox;
	private readonly TextBlock _errorText;
	private readonly Button _okButton;
	private bool _creating;
	private static readonly string[] ClrVersions = ["1.0", "1.1", "2.0 - 3.5", "4.0 - 4.8"];
	private static readonly ClrVersion[] ClrVersionItems = [ClrVersion.CLR10, ClrVersion.CLR11, ClrVersion.CLR20, ClrVersion.CLR40];

	public NetModuleOptionsDialog(MainWindowViewModel vm, LoadedAssembly assembly)
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		Title = Localization.T("Add New NetModule to Assembly");
		Width = 440;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		_nameBox = new TextBox { Text = "MyNetModule.netmodule", MinHeight = 28 };
		_mvidBox = new TextBox { Text = Guid.NewGuid().ToString(), MinHeight = 28 };
		_clrVersionBox = new ComboBox { ItemsSource = ClrVersions, SelectedIndex = GetDefaultClrVersionIndex(), HorizontalAlignment = HorizontalAlignment.Stretch };
		var newMvid = new Button { Content = Localization.T("New MVID"), MinHeight = 28, MinWidth = 84 };
		newMvid.Click += (_, _) => { _mvidBox.Text = Guid.NewGuid().ToString(); UpdateValidation(); };
		_errorText = new TextBlock { Foreground = Brushes.OrangeRed, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
		_okButton = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
		var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
		_okButton.Click += async (_, _) => await CreateAsync();
		cancel.Click += (_, _) => Close(false);
		_nameBox.TextChanged += (_, _) => UpdateValidation();
		_mvidBox.TextChanged += (_, _) => UpdateValidation();
		_clrVersionBox.SelectionChanged += (_, _) => UpdateValidation();

		var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), ColumnSpacing = 10, RowSpacing = 8, Margin = new Thickness(16) };
		grid.Children.Add(new TextBlock { Text = Localization.T("Name"), VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_nameBox, 1);
		grid.Children.Add(_nameBox);
		var mvidRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
		mvidRow.Children.Add(_mvidBox);
		Grid.SetColumn(newMvid, 1);
		mvidRow.Children.Add(newMvid);
		Grid.SetRow(mvidRow, 1);
		Grid.SetColumn(mvidRow, 1);
		grid.Children.Add(mvidRow);
		Grid.SetRow(_errorText, 2);
		Grid.SetColumnSpan(_errorText, 2);
		grid.Children.Add(_errorText);
		var mvidLabel = new TextBlock { Text = Localization.T("MVID"), VerticalAlignment = VerticalAlignment.Center };
		Grid.SetRow(mvidLabel, 1);
		grid.Children.Add(mvidLabel);
		var clrLabel = new TextBlock { Text = Localization.T("CLR version"), VerticalAlignment = VerticalAlignment.Center };
		Grid.SetRow(clrLabel, 3);
		grid.Children.Add(clrLabel);
		Grid.SetRow(_clrVersionBox, 3);
		Grid.SetColumn(_clrVersionBox, 1);
		grid.Children.Add(_clrVersionBox);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
		buttons.Children.Add(cancel);
		buttons.Children.Add(_okButton);
		Grid.SetRow(buttons, 4);
		Grid.SetColumnSpan(buttons, 2);
		grid.Children.Add(buttons);
		Content = grid;
		Opened += (_, _) => { _nameBox.Focus(); _nameBox.SelectAll(); };
		UpdateValidation();
	}

	private int GetDefaultClrVersionIndex()
	{
		var module = _assembly.Module;
		var clr = module.Cor20HeaderRuntimeVersion is { } cor && module.TablesHeaderVersion is { } tables
			? DnSpy.Core.ClrVersionValues.Find(cor, tables, module.RuntimeVersion)?.ClrVersion ?? ClrVersion.DefaultVersion
			: ClrVersion.DefaultVersion;
		var index = Array.IndexOf(ClrVersionItems, clr);
		return index < 0 ? 3 : index;
	}

	public string NameText { get => _nameBox.Text ?? ""; set { _nameBox.Text = value ?? ""; UpdateValidation(); } }
	public string MvidText { get => _mvidBox.Text ?? ""; set { _mvidBox.Text = value ?? ""; UpdateValidation(); } }
	public int ClrVersionIndex
	{
		get => Math.Clamp(_clrVersionBox.SelectedIndex, 0, ClrVersionItems.Length - 1);
		set { _clrVersionBox.SelectedIndex = Math.Clamp(value, 0, ClrVersionItems.Length - 1); UpdateValidation(); }
	}
	public ClrVersion ClrVersion => ClrVersionItems[ClrVersionIndex];
	public Guid Mvid => Guid.TryParse((MvidText ?? "").Trim(), out var g) ? g : Guid.Empty;
	public string? ValidationError { get; private set; }
	public bool CanCreate => _okButton.IsEnabled;
	public MetadataEditResult? Result { get; private set; }
	public bool Created => Result?.Success == true;

	private bool Validate(out string? error)
	{
		error = null;
		var name = (NameText ?? "").Trim();
		if (name.Length == 0)
			error = Localization.T("NetModule name cannot be empty.");
		else if (name is "." or ".." || name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
			error = string.Format(Localization.T("NetModule name '{0}' contains invalid characters."), name);
		else if (!Guid.TryParse((MvidText ?? "").Trim(), out _))
			error = Localization.T("Mvid must be a valid GUID.");
		else if (_assembly.Modules.Any(m => !ReferenceEquals(m, _assembly.Module) &&
			string.Equals(m.Name?.String, name, StringComparison.OrdinalIgnoreCase)))
			error = string.Format(Localization.T("A netmodule named '{0}' already exists in this assembly."), name);
		return error is null;
	}

	private void UpdateValidation()
	{
		var ok = Validate(out var error);
		ValidationError = error;
		_errorText.Text = error ?? "";
		_errorText.IsVisible = error is not null;
		_okButton.IsEnabled = ok && !_creating;
	}

	public async Task<bool> CreateAsync()
	{
		if (_creating)
			return false;
		UpdateValidation();
		if (!Validate(out _))
			return false;
		_creating = true;
		_okButton.IsEnabled = false;
		try
		{
			var options = new CreateNetModuleOptions
			{
				Name = NameText.Trim(),
				Mvid = Mvid,
				ClrVersion = ClrVersion,
			};
			var result = await _vm.AddNewNetModuleToAssemblyAsync(_assembly, options);
			Result = result;
			if (!result.Success)
			{
				ValidationError = result.Error;
				_errorText.Text = result.Error ?? Localization.T("Failed to add netmodule.");
				_errorText.IsVisible = true;
				return false;
			}
			if (IsVisible)
				Close(true);
			return true;
		}
		finally
		{
			_creating = false;
			UpdateValidation();
		}
	}
}
