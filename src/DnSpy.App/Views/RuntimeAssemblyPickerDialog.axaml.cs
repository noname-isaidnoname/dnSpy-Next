using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>File ▸ Open from GAC: runtime/TPA/shared-framework assembly picker with search, details pane and multi-select.</summary>
public partial class RuntimeAssemblyPickerDialog : Window
{
	private readonly List<GacAssemblyEntry> _allEntries;
	private string _searchText = "";
	private bool _showDuplicates;

	public RuntimeAssemblyPickerDialog()
	{
		Localization.EnsureResources();
		InitializeComponent();
		_allEntries = LoadRuntimeAssemblies();
		FilteredEntries = new ObservableCollection<GacAssemblyEntry>(_allEntries);
		DataContext = this;
		SearchBox.TextChanged += (_, _) => ApplyFilter(SearchBox.Text ?? "");
		ShowDuplicatesCheckBox.IsCheckedChanged += (_, _) =>
		{
			_showDuplicates = ShowDuplicatesCheckBox.IsChecked == true;
			ApplyFilter(_searchText);
		};
		AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
		Opened += (_, _) => SearchBox.Focus();
		UpdateCount();
	}

	public ObservableCollection<GacAssemblyEntry> FilteredEntries { get; }

	public event Action<IReadOnlyList<string>>? Accepted;

	public string SearchText
	{
		get => _searchText;
		set
		{
			value ??= "";
			if (string.Equals(_searchText, value, StringComparison.Ordinal))
				return;
			_searchText = value;
			if (SearchBox is not null && !string.Equals(SearchBox.Text, value, StringComparison.Ordinal))
				SearchBox.Text = value;
			ApplyFilter(value);
		}
	}

	public bool ShowDuplicates
	{
		get => _showDuplicates;
		set
		{
			if (_showDuplicates == value)
				return;
			_showDuplicates = value;
			if (ShowDuplicatesCheckBox is not null && ShowDuplicatesCheckBox.IsChecked != value)
				ShowDuplicatesCheckBox.IsChecked = value;
			ApplyFilter(_searchText);
		}
	}

	public string CountLabel => CountText?.Text ?? "";

	public IReadOnlyList<GacAssemblyEntry> VisibleEntries => FilteredEntries.ToList();

	public string SearchHelpText => Localization.T("Search filters by assembly name, version, company, file version and path. Press Ctrl+F to focus the search box.");

	public IReadOnlyList<string> SelectedPaths
	{
		get
		{
			var paths = new List<string>();
			if (AssembliesList.SelectedItems is { } selected)
			{
				foreach (var item in selected)
				{
					if (item is GacAssemblyEntry entry && !paths.Contains(entry.Path, StringComparer.OrdinalIgnoreCase))
						paths.Add(entry.Path);
				}
			}
			if (paths.Count == 0 && AssembliesList.SelectedItem is GacAssemblyEntry current)
				paths.Add(current.Path);
			return paths;
		}
	}

	public void SelectPaths(IEnumerable<string> paths)
	{
		var wanted = new HashSet<string>(paths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
		if (AssembliesList.SelectedItems is { } multi)
		{
			multi.Clear();
			foreach (var entry in FilteredEntries)
			{
				if (wanted.Contains(entry.Path))
					multi.Add(entry);
			}
		}
		else
		{
			AssembliesList.SelectedItem = FilteredEntries.FirstOrDefault(e => wanted.Contains(e.Path));
		}
		UpdateDetails();
	}

	public bool ConfirmSelection()
	{
		var paths = SelectedPaths;
		if (paths.Count == 0)
			return false;
		Accepted?.Invoke(paths);
		Close();
		return true;
	}

	public void FocusSearch()
	{
		SearchBox.Focus();
		SearchBox.SelectAll();
	}

	private void OnWindowKeyDown(object? sender, KeyEventArgs e)
	{
		if ((e.KeyModifiers & KeyModifiers.Control) != 0 && e.Key == Key.F)
		{
			FocusSearch();
			e.Handled = true;
		}
	}

	private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => SearchText = SearchBox.Text ?? "";

	private void AssembliesList_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateDetails();

	private void UpdateDetails()
	{
		if (DetailsText is null)
			return;
		var entries = new List<GacAssemblyEntry>();
		if (AssembliesList.SelectedItems is { } multi)
			entries.AddRange(multi.OfType<GacAssemblyEntry>());
		if (entries.Count == 0 && AssembliesList.SelectedItem is GacAssemblyEntry single)
			entries.Add(single);
		if (entries.Count == 0)
		{
			DetailsText.Text = Localization.T("Select an assembly to see its version, company, file version and path.");
			return;
		}
		var sb = new System.Text.StringBuilder();
		if (entries.Count > 1)
			sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} assemblies selected"), entries.Count)).AppendLine();
		var entry = entries[0];
		sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Name: {0}"), entry.Name));
		sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Version: {0}"), string.IsNullOrEmpty(entry.Version) ? Localization.T("(unknown)") : entry.Version));
		sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("File version: {0}"), string.IsNullOrEmpty(entry.FileVersion) ? Localization.T("(unknown)") : entry.FileVersion));
		sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Company: {0}"), string.IsNullOrEmpty(entry.Company) ? Localization.T("(unknown)") : entry.Company));
		sb.AppendLine(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Path: {0}"), entry.Path));
		if (entries.Count > 1)
			sb.AppendLine().Append(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("... and {0} more"), entries.Count - 1));
		DetailsText.Text = sb.ToString();
	}

	private void UpdateCount()
	{
		if (CountText is null)
			return;
		CountText.Text = _allEntries.Count == 1
			? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("1 assembly · showing {0}"), FilteredEntries.Count)
			: string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0:N0} assemblies · showing {1:N0}"), _allEntries.Count, FilteredEntries.Count);
	}

	private void ApplyFilter(string text)
	{
		_searchText = text ?? "";
		var query = _searchText.Trim();
		FilteredEntries.Clear();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in _allEntries)
		{
			if (query.Length > 0 &&
				!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
				!entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
				!entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase) &&
				!entry.Company.Contains(query, StringComparison.OrdinalIgnoreCase) &&
				!entry.FileVersion.Contains(query, StringComparison.OrdinalIgnoreCase))
				continue;
			if (!_showDuplicates)
			{
				var key = entry.Name + "|" + entry.Version;
				if (!seen.Add(key))
					continue;
			}
			FilteredEntries.Add(entry);
		}
		UpdateCount();
		UpdateDetails();
	}

	private static List<GacAssemblyEntry> LoadRuntimeAssemblies()
	{
		// Runtime/TPA/shared frameworks on all platforms plus classic .NET Framework GAC,
		// reference assemblies and FileLists on Windows.
		return GacCatalog.GetAssemblies()
			.Select(e => new GacAssemblyEntry
			{
				Name = e.Name,
				Version = e.Version,
				Path = e.Path,
				Company = e.Company,
				FileVersion = e.FileVersion,
			})
			.ToList();
	}

	private void Open_Click(object? sender, RoutedEventArgs e)
	{
		if (!ConfirmSelection())
			return;
		e.Handled = true;
	}

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

	private void AssembliesList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (AssembliesList.SelectedItems is { Count: > 0 })
			ConfirmSelection();
	}
}
