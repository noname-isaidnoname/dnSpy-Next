using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace DnSpy.App.Views;

/// <summary>File ▸ Open from GAC: Linux runtime/TPA assembly picker with search and multi-select.</summary>
public partial class RuntimeAssemblyPickerDialog : Window
{
	private readonly List<GacAssemblyEntry> _allEntries;
	private string _searchText = "";

	public RuntimeAssemblyPickerDialog()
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
		var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa && tpa.Length > 0)
		{
			foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
				paths.Add(path);
		}
		try
		{
			foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
			{
				var location = assembly.Location;
				if (!string.IsNullOrEmpty(location))
					paths.Add(location);
			}
		}
		catch
		{
			// best effort
		}
		var entries = new List<GacAssemblyEntry>();
		foreach (var path in paths)
		{
			if (!File.Exists(path))
				continue;
			var name = Path.GetFileNameWithoutExtension(path);
			var version = "";
			try
			{
				var assemblyName = AssemblyName.GetAssemblyName(path);
				if (!string.IsNullOrWhiteSpace(assemblyName.Name))
					name = assemblyName.Name!;
				if (assemblyName.Version is not null)
					version = assemblyName.Version.ToString();
			}
			catch
			{
				// keep filename-based name
			}
			entries.Add(new GacAssemblyEntry { Name = name, Version = version, Path = path });
		}
		return entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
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
