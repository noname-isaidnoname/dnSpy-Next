using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>File ▸ Open from GAC: Linux runtime/TPA/shared-framework assembly picker with search, details pane and multi-select.</summary>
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

	public string SearchHelpText => "Search filters by assembly name, version, company, file version and path. Press Ctrl+F to focus the search box.";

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
			sb.AppendLine($"{entries.Count} assemblies selected").AppendLine();
		var entry = entries[0];
		sb.AppendLine($"Name: {entry.Name}");
		sb.AppendLine($"Version: {(string.IsNullOrEmpty(entry.Version) ? "(unknown)" : entry.Version)}");
		sb.AppendLine($"File version: {(string.IsNullOrEmpty(entry.FileVersion) ? "(unknown)" : entry.FileVersion)}");
		sb.AppendLine($"Company: {(string.IsNullOrEmpty(entry.Company) ? "(unknown)" : entry.Company)}");
		sb.AppendLine($"Path: {entry.Path}");
		if (entries.Count > 1)
			sb.AppendLine().Append($"... and {entries.Count - 1} more");
		DetailsText.Text = sb.ToString();
	}

	private void UpdateCount()
	{
		if (CountText is null)
			return;
		CountText.Text = _allEntries.Count == 1
			? $"1 assembly · showing {FilteredEntries.Count}"
			: $"{_allEntries.Count:N0} assemblies · showing {FilteredEntries.Count:N0}";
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
		// Scan dotnet shared framework directories (Microsoft.NETCore.App, ASP.NETCore.App, WindowsDesktop.App).
		try
		{
			var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
			if (!string.IsNullOrEmpty(runtimeDir))
			{
				var versionDir = Path.GetDirectoryName(runtimeDir);
				var frameworkDir = Path.GetDirectoryName(versionDir);
				var sharedRoot = Path.GetDirectoryName(frameworkDir);
				if (!string.IsNullOrEmpty(sharedRoot) && Directory.Exists(sharedRoot))
				{
					foreach (var framework in Directory.EnumerateDirectories(sharedRoot))
					foreach (var version in Directory.EnumerateDirectories(framework))
					foreach (var dll in Directory.EnumerateFiles(version, "*.dll", SearchOption.TopDirectoryOnly))
						paths.Add(dll);
				}
			}
			var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
			if (!string.IsNullOrWhiteSpace(dotnetRoot))
			{
				var shared = Path.Combine(dotnetRoot, "shared");
				if (Directory.Exists(shared))
				{
					foreach (var framework in Directory.EnumerateDirectories(shared))
					foreach (var version in Directory.EnumerateDirectories(framework))
					foreach (var dll in Directory.EnumerateFiles(version, "*.dll", SearchOption.TopDirectoryOnly))
						paths.Add(dll);
				}
			}
		}
		catch
		{
			// shared framework scan is best effort
		}
		var entries = new List<GacAssemblyEntry>();
		foreach (var path in paths)
		{
			if (!File.Exists(path))
				continue;
			var name = Path.GetFileNameWithoutExtension(path);
			var version = "";
			var company = "";
			var fileVersion = "";
			try
			{
				var assemblyName = AssemblyName.GetAssemblyName(path);
				if (!string.IsNullOrWhiteSpace(assemblyName.Name))
					name = assemblyName.Name!;
				if (assemblyName.Version is not null)
					version = assemblyName.Version.ToString();
				company = assemblyName.GetPublicKeyToken() is { Length: > 0 } ? "Public key token " + Convert.ToHexString(assemblyName.GetPublicKeyToken()!).ToLowerInvariant() : "";
				fileVersion = FileVersionInfo.GetVersionInfo(path).FileVersion ?? "";
			}
			catch
			{
				// keep filename-based name
			}
			entries.Add(new GacAssemblyEntry { Name = name, Version = version, Path = path, Company = company, FileVersion = fileVersion });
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
