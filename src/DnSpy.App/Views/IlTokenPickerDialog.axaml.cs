using DnSpy.App.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace DnSpy.App.Views;

public sealed record IlPickerItem(string Value, string TokenText, string Display, string Kind, object? Tag = null)
{
	public override string ToString() => $"{TokenText}  {Display}";
}

/// <summary>Searchable token / user-string picker used by the IL Instructions dialog.</summary>
public partial class IlTokenPickerDialog : Window, INotifyPropertyChanged
{
	private readonly IReadOnlyList<IlPickerItem> _allItems;
	private string _filterText = "";
	private IlPickerItem? _selectedItem;

	public IlTokenPickerDialog()
	{
		InitializeComponent();
		_allItems = Array.Empty<IlPickerItem>();
		FilteredItems = new ObservableCollection<IlPickerItem>();
		DataContext = this;
	}

	public IlTokenPickerDialog(string title, string subtitle, IEnumerable<IlPickerItem> items, string? currentValue = null)
		: this()
	{
		Title = title;
		HeadingText.Text = title;
		SubtitleText.Text = subtitle;
		_allItems = items.ToList();
		FilteredItems = new ObservableCollection<IlPickerItem>();
		DataContext = this;
		OnPropertyChanged(nameof(FilteredItems));
		ApplyFilter();
		if (!string.IsNullOrEmpty(currentValue))
			SelectedItem = FilteredItems.FirstOrDefault(i => string.Equals(i.Value, currentValue, StringComparison.Ordinal)) ??
				_allItems.FirstOrDefault(i => string.Equals(i.Value, currentValue, StringComparison.Ordinal));
		Opened += (_, _) =>
		{
			Dispatcher.UIThread.Post(() =>
			{
				FilterBox.Focus();
				FilterBox.SelectAll();
			}, DispatcherPriority.Input);
		};
	}

	public new event PropertyChangedEventHandler? PropertyChanged;

	public ObservableCollection<IlPickerItem> FilteredItems { get; private set; }

	public string FilterText
	{
		get => _filterText;
		set
		{
			var text = value ?? "";
			if (_filterText == text)
				return;
			_filterText = text;
			OnPropertyChanged();
			ApplyFilter();
		}
	}

	public IlPickerItem? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (ReferenceEquals(_selectedItem, value))
				return;
			_selectedItem = value;
			OnPropertyChanged();
			UpdateStatus();
		}
	}

	public string? ResultValue { get; private set; }

	private void ApplyFilter()
	{
		var query = (_filterText ?? "").Trim();
		IEnumerable<IlPickerItem> items = _allItems;
		if (query.Length > 0)
		{
			items = items.Where(i =>
				i.TokenText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				i.Display.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				i.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				i.Value.Contains(query, StringComparison.OrdinalIgnoreCase));
		}
		FilteredItems.Clear();
		foreach (var item in items)
			FilteredItems.Add(item);
		if (_selectedItem is not null && !FilteredItems.Contains(_selectedItem))
			_selectedItem = FilteredItems.FirstOrDefault();
		else if (_selectedItem is null && FilteredItems.Count == 1)
			_selectedItem = FilteredItems[0];
		OnPropertyChanged(nameof(SelectedItem));
		UpdateStatus();
	}

	private void UpdateStatus()
	{
		if (StatusText is null)
			return;
		StatusText.Text = FilteredItems.Count == 0
			? Localization.T("No matching entries.")
			: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} item(s)"), FilteredItems.Count) + (SelectedItem is null ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T(" — selected {0}"), SelectedItem.TokenText));
		if (OkButton is not null)
			OkButton.IsEnabled = SelectedItem is not null;
	}

	public void Accept()
	{
		if (SelectedItem is null)
			return;
		ResultValue = SelectedItem.Value;
		Close(SelectedItem);
	}

	private void ItemsList_DoubleTapped(object? sender, TappedEventArgs e) => Accept();

	private void Ok_Click(object? sender, RoutedEventArgs e) => Accept();

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

	private void OnPropertyChanged([CallerMemberName] string? name = null) =>
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
