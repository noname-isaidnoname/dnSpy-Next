using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>One runtime/TPA assembly shown by <see cref="AddGacReferenceDialog"/>.</summary>
public sealed class GacAssemblyEntry
{
	public string Name { get; init; } = "";
	public string Version { get; init; } = "";
	public string Path { get; init; } = "";
	public string Company { get; init; } = "";
	public string FileVersion { get; init; } = "";
	public string DisplayName => string.IsNullOrEmpty(Version) ? Name : $"{Name} ({Version})";
}

/// <summary>
/// Runtime/TPA/shared-framework equivalent of the baseline Add Assembly Reference (GAC) dialog: lists runtime / TPA
/// assemblies with a substring filter and lets the user add one or more as extra references.
/// </summary>
public partial class AddGacReferenceDialog : Window
{
	private readonly List<GacAssemblyEntry> _allEntries;
	private string _searchText = "";

	public AddGacReferenceDialog()
	{
		InitializeComponent();
		_allEntries = LoadRuntimeAssemblies();
		FilteredEntries = new ObservableCollection<GacAssemblyEntry>(_allEntries);
		DataContext = this;
		SearchBox.TextChanged += (_, _) => ApplyFilter(SearchBox.Text ?? "");
		Opened += (_, _) => SearchBox.Focus();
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

	public IReadOnlyList<GacAssemblyEntry> VisibleEntries => FilteredEntries.ToList();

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
		if (AssembliesList.SelectedItems is { } selected)
			selected.Clear();
		else
			AssembliesList.SelectedItem = null;
		if (AssembliesList.SelectedItems is { } multi)
		{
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
	}

	public void SelectAllVisible()
	{
		if (AssembliesList.SelectedItems is { } selected)
		{
			selected.Clear();
			foreach (var entry in FilteredEntries)
				selected.Add(entry);
		}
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

	private void ApplyFilter(string text)
	{
		_searchText = text ?? "";
		var query = _searchText.Trim();
		FilteredEntries.Clear();
		foreach (var entry in _allEntries)
		{
			if (query.Length == 0 ||
				entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
				entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
			{
				FilteredEntries.Add(entry);
			}
		}
	}

	private static List<GacAssemblyEntry> LoadRuntimeAssemblies()
	{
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

	private void Ok_Click(object? sender, RoutedEventArgs e)
	{
		if (!ConfirmSelection())
			return;
		e.Handled = true;
	}

	private void Cancel_Click(object? sender, RoutedEventArgs e)
	{
		Close();
	}

	private void AssembliesList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (AssembliesList.SelectedItems is { Count: > 0 })
			ConfirmSelection();
	}
}
