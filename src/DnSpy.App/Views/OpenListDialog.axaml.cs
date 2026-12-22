using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline-style saved assembly lists dialog (File ▸ Open List) with built-in default/framework lists, filtering and multi-select remove.</summary>
public partial class OpenListDialog : Window
{
	private readonly MainWindowViewModel? _vm;
	private readonly IFileDialogService? _dialogs;
	private SavedAssemblyList? _selectedList;
	private SavedAssemblyList? _selectedBuiltIn;
	private string _currentListName = "";
	private string? _selectedFile;
	private bool _loading;
	private string _filterText = "";
	private bool _syncOnClose = true;

	public OpenListDialog()
	{
		Localization.EnsureResources();
		InitializeComponent();
		DataContext = this;
		Closed += (_, _) =>
		{
			if (_syncOnClose)
				SyncWorkspaceToSelectedList();
			PersistSelectionName();
		};
	}

	public OpenListDialog(MainWindowViewModel vm, IFileDialogService? dialogs = null) : this()
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		_dialogs = dialogs ?? vm.Dialogs;
		LoadFromSettings();
	}

	public ObservableCollection<SavedAssemblyList> SavedLists { get; } = new();
	public ObservableCollection<SavedAssemblyList> BuiltInLists { get; } = new();
	public ObservableCollection<string> Files { get; } = new();
	public ObservableCollection<string> FilteredFiles { get; } = new();

	public SavedAssemblyList? SelectedList
	{
		get => _selectedList;
		set
		{
			if (ReferenceEquals(_selectedList, value))
				return;
			if (!_loading)
				SyncWorkspaceToSelectedList();
			_selectedList = value;
			if (!_loading && ListsList is not null && !ReferenceEquals(ListsList.SelectedItem, value))
				ListsList.SelectedItem = value;
			if (!_loading && value is not null)
			{
				_selectedBuiltIn = null;
				if (BuiltInListCombo is not null)
					BuiltInListCombo.SelectedIndex = -1;
			}
			LoadFilesFromSelected();
			PersistSelectionName();
		}
	}

	public SavedAssemblyList? SelectedBuiltInList
	{
		get => _selectedBuiltIn;
		set
		{
			if (ReferenceEquals(_selectedBuiltIn, value))
				return;
			_selectedBuiltIn = value;
			if (value is not null)
				LoadBuiltInFiles(value);
			UpdateSummary();
		}
	}

	public string CurrentListName
	{
		get => _currentListName;
		set
		{
			value ??= "";
			if (string.Equals(_currentListName, value, StringComparison.Ordinal))
				return;
			_currentListName = value;
			if (_selectedList is not null && !_loading)
			{
				_selectedList.Name = value;
				Persist();
			}
		}
	}

	public string? SelectedFile
	{
		get => _selectedFile;
		set
		{
			if (string.Equals(_selectedFile, value, StringComparison.Ordinal))
				return;
			_selectedFile = value;
		}
	}

	public IReadOnlyList<string> SelectedFiles
	{
		get
		{
			var result = new List<string>();
			if (FilesList?.SelectedItems is { } selected)
			{
				foreach (var item in selected)
					if (item is string path && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
						result.Add(path);
			}
			if (result.Count == 0 && !string.IsNullOrEmpty(SelectedFile))
				result.Add(SelectedFile!);
			return result;
		}
	}

	public string FilterText
	{
		get => _filterText;
		set
		{
			value ??= "";
			if (string.Equals(_filterText, value, StringComparison.Ordinal))
				return;
			_filterText = value;
			if (FilterBox is not null && !string.Equals(FilterBox.Text, value, StringComparison.Ordinal))
				FilterBox.Text = value;
			RefreshFilteredFiles();
		}
	}

	public bool IsSelectedListProtected => _selectedBuiltIn is not null;

	public bool IsSelectedListSaved => _selectedBuiltIn is null && _selectedList is not null;

	private void LoadFromSettings()
	{
		_loading = true;
		try
		{
			SavedLists.Clear();
			var source = _vm?.Settings.SavedAssemblyLists ?? new List<SavedAssemblyList>();
			foreach (var list in source)
				SavedLists.Add(new SavedAssemblyList { Name = list.Name, Files = list.Files.ToList() });
			if (SavedLists.Count == 0)
				SavedLists.Add(new SavedAssemblyList { Name = "New List", Files = new List<string>() });
			BuiltInLists.Clear();
			foreach (var builtIn in BuildBuiltInLists())
				BuiltInLists.Add(builtIn);
			if (BuiltInListCombo is not null)
				BuiltInListCombo.ItemsSource = BuiltInLists;
			var preferredName = _vm?.Settings.OpenListSelectedName;
			var preferred = !string.IsNullOrWhiteSpace(preferredName)
				? SavedLists.FirstOrDefault(l => string.Equals(l.Name, preferredName, StringComparison.OrdinalIgnoreCase))
				: null;
			SelectedList = preferred ?? SavedLists[0];
		}
		finally
		{
			_loading = false;
		}
		UpdateSummary();
	}

	private static IEnumerable<SavedAssemblyList> BuildBuiltInLists()
	{
		var lists = new List<SavedAssemblyList>();
		var defaultFiles = new List<string>();
		try
		{
			if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
			{
				foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
					if (File.Exists(path))
						defaultFiles.Add(path);
			}
			var core = typeof(object).Assembly.Location;
			if (!string.IsNullOrEmpty(core) && File.Exists(core) && !defaultFiles.Contains(core, StringComparer.OrdinalIgnoreCase))
				defaultFiles.Insert(0, core);
		}
		catch { }
		defaultFiles = defaultFiles.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
		lists.Add(new SavedAssemblyList { Name = "Default (Core / Runtime)", Files = defaultFiles });

		try
		{
			var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
			var versionDir = !string.IsNullOrEmpty(runtimeDir) ? Path.GetDirectoryName(runtimeDir) : null;
			var frameworkDir = !string.IsNullOrEmpty(versionDir) ? Path.GetDirectoryName(versionDir) : null;
			var sharedRoot = !string.IsNullOrEmpty(frameworkDir) ? Path.GetDirectoryName(frameworkDir) : null;
			var roots = new List<string>();
			if (!string.IsNullOrEmpty(sharedRoot) && Directory.Exists(sharedRoot))
				roots.Add(sharedRoot);
			var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
			if (!string.IsNullOrWhiteSpace(dotnetRoot))
			{
				var shared = Path.Combine(dotnetRoot, "shared");
				if (Directory.Exists(shared) && !roots.Contains(shared, StringComparer.OrdinalIgnoreCase))
					roots.Add(shared);
			}
			foreach (var root in roots)
			{
				foreach (var framework in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
				{
					foreach (var version in Directory.EnumerateDirectories(framework).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
					{
						var files = Directory.EnumerateFiles(version, "*.dll", SearchOption.TopDirectoryOnly)
							.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
						if (files.Count == 0)
							continue;
						var fwName = Path.GetFileName(framework);
						var verName = Path.GetFileName(version);
						lists.Add(new SavedAssemblyList { Name = $"{fwName} {verName}", Files = files });
					}
				}
			}
		}
		catch { }
		return lists;
	}

	private void LoadFilesFromSelected()
	{
		_loading = true;
		try
		{
			Files.Clear();
			if (_selectedList is not null && _selectedBuiltIn is null)
			{
				_currentListName = _selectedList.Name;
				foreach (var file in _selectedList.Files)
					Files.Add(file);
			}
			else if (_selectedBuiltIn is not null)
			{
				_currentListName = _selectedBuiltIn.Name;
				foreach (var file in _selectedBuiltIn.Files)
					Files.Add(file);
			}
			else
			{
				_currentListName = "";
			}
			if (NameBox is not null)
			{
				NameBox.Text = _currentListName;
				NameBox.IsEnabled = _selectedBuiltIn is null;
			}
			SelectedFile = null;
			RefreshFilteredFiles();
		}
		finally
		{
			_loading = false;
		}
		UpdateSummary();
	}

	private void LoadBuiltInFiles(SavedAssemblyList builtIn)
	{
		_loading = true;
		try
		{
			if (ListsList is not null)
				ListsList.SelectedItem = null;
			Files.Clear();
			foreach (var file in builtIn.Files)
				Files.Add(file);
			_currentListName = builtIn.Name;
			if (NameBox is not null)
			{
				NameBox.Text = _currentListName;
				NameBox.IsEnabled = false;
			}
			SelectedFile = null;
			RefreshFilteredFiles();
		}
		finally
		{
			_loading = false;
		}
		UpdateSummary();
	}

	private void RefreshFilteredFiles()
	{
		if (FilteredFiles is null || FilesList is null)
			return;
		var query = (_filterText ?? "").Trim();
		FilteredFiles.Clear();
		foreach (var file in Files)
		{
			if (query.Length == 0 ||
				Path.GetFileName(file).Contains(query, StringComparison.OrdinalIgnoreCase) ||
				file.Contains(query, StringComparison.OrdinalIgnoreCase))
				FilteredFiles.Add(file);
		}
		UpdateSummary();
	}

	private void Persist()
	{
		if (_vm is null)
			return;
		_vm.Settings.SavedAssemblyLists = SavedLists.Select(l => new SavedAssemblyList { Name = l.Name, Files = l.Files.ToList() }).ToList();
		_vm.Settings.OpenListSelectedName = _selectedList?.Name ?? "";
		_vm.SaveSettings();
	}

	private void PersistSelectionName()
	{
		if (_vm is null)
			return;
		_vm.Settings.OpenListSelectedName = _selectedBuiltIn is not null ? "" : _selectedList?.Name ?? "";
		_vm.SaveSettings();
	}

	private void SyncWorkspaceToSelectedList()
	{
		if (_vm is null || _selectedList is null || _selectedBuiltIn is not null)
			return;
		var workspacePaths = _vm.Workspace.Assemblies.Select(a => a.Path)
			.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (workspacePaths.Count == 0)
			return;
		bool changed = false;
		foreach (var path in workspacePaths)
		{
			if (!_selectedList.Files.Contains(path, StringComparer.OrdinalIgnoreCase))
			{
				_selectedList.Files.Add(path);
				if (!Files.Contains(path, StringComparer.OrdinalIgnoreCase))
					Files.Add(path);
				changed = true;
			}
		}
		if (changed)
		{
			Persist();
			RefreshFilteredFiles();
		}
	}

	public void AddFiles(IEnumerable<string> paths)
	{
		if (_selectedBuiltIn is not null)
			return;
		if (_selectedList is null)
			CreateNewList();
		if (_selectedList is null)
			return;
		foreach (var raw in paths)
		{
			if (string.IsNullOrWhiteSpace(raw))
				continue;
			var path = raw.Trim();
			if (!_selectedList.Files.Contains(path, StringComparer.OrdinalIgnoreCase))
			{
				_selectedList.Files.Add(path);
				Files.Add(path);
				FilteredFiles.Add(path);
			}
		}
		Persist();
		UpdateSummary();
	}

	public void CreateNewList(string? name = null)
	{
		var list = new SavedAssemblyList { Name = string.IsNullOrWhiteSpace(name) ? "New List" : name.Trim(), Files = new List<string>() };
		SavedLists.Add(list);
		SelectedList = list;
		Persist();
	}

	public async Task<SavedAssemblyList?> CreateNewListWithPromptAsync()
	{
		if (_dialogs is null)
		{
			CreateNewList();
			return _selectedList;
		}
		var name = await _dialogs.PromptAsync("New Assembly List", "List name:", "New List", "List name");
		if (string.IsNullOrWhiteSpace(name))
			return null;
		CreateNewList(name);
		return _selectedList;
	}

	public void RemoveSelectedList()
	{
		if (_selectedList is null || _selectedBuiltIn is not null)
			return;
		var index = SavedLists.IndexOf(_selectedList);
		SavedLists.Remove(_selectedList);
		_selectedList = null;
		SelectedList = SavedLists.Count == 0 ? null : SavedLists[Math.Min(index, SavedLists.Count - 1)];
		if (SavedLists.Count == 0)
			CreateNewList();
		Persist();
	}

	public void RemoveSelectedFile()
	{
		if (_selectedList is null || _selectedBuiltIn is not null)
			return;
		var targets = SelectedFiles.ToList();
		if (targets.Count == 0 && !string.IsNullOrEmpty(SelectedFile))
			targets.Add(SelectedFile!);
		if (targets.Count == 0)
			return;
		foreach (var file in targets)
		{
			_selectedList.Files.Remove(file);
			Files.Remove(file);
			FilteredFiles.Remove(file);
		}
		Persist();
		UpdateSummary();
	}

	public async Task<int> OpenSelectedAsync()
	{
		if (_vm is null)
			return 0;
		var sourceList = _selectedBuiltIn ?? _selectedList;
		if (sourceList is null)
			return 0;
		if (_selectedBuiltIn is null)
		{
			SyncWorkspaceToSelectedList();
			Persist();
		}
		var paths = sourceList.Files.Where(File.Exists).ToList();
		var missing = sourceList.Files.Count - paths.Count;
		if (missing > 0 && _vm.Output is not null)
			_vm.Output.Add($"{missing} file(s) in list '{sourceList.Name}' no longer exist.", OutputLevel.Warning);
		if (paths.Count == 0)
			return 0;
		// Loading a list replaces the current workspace.
		_syncOnClose = false;
		try
		{
			_vm.CloseAllDocuments();
			_vm.CloseAllAssembliesCommand.Execute(null);
			var opened = await _vm.OpenAssemblyPathsAsync(paths);
			if (opened > 0)
			{
				Close();
				return opened;
			}
			return opened;
		}
		finally
		{
			_syncOnClose = true;
		}
	}

	private void UpdateSummary()
	{
		if (SummaryText is null)
			return;
		var missing = Files.Count(f => !File.Exists(f));
		SummaryText.Text = Files.Count == 0
			? Localization.T("No files in this list.")
			: $"{Files.Count} file(s) shown: {FilteredFiles.Count}" + (missing > 0 ? $" · {missing} missing" : "");
		if (ProtectionText is not null)
			ProtectionText.Text = _selectedBuiltIn is not null ? Localization.T("Read-only built-in list") : Localization.T("Saved list");
	}

	private async void AddFiles_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null || _selectedBuiltIn is not null)
			return;
		var files = await _dialogs.PickFilesAsync("Add Files to List");
		if (files is { Length: > 0 })
			AddFiles(files);
	}

	private void RemoveFile_Click(object? sender, RoutedEventArgs e) => RemoveSelectedFile();

	private async void New_Click(object? sender, RoutedEventArgs e)
	{
		await CreateNewListWithPromptAsync();
	}

	private void RemoveList_Click(object? sender, RoutedEventArgs e) => RemoveSelectedList();

	private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenSelectedAsync();

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();

	private void ListsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (ListsList.SelectedItem is SavedAssemblyList list)
		{
			if (_selectedBuiltIn is not null)
			{
				_selectedBuiltIn = null;
				if (BuiltInListCombo is not null)
					BuiltInListCombo.SelectedIndex = -1;
			}
			SelectedList = list;
		}
	}

	private void BuiltInList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (BuiltInListCombo.SelectedItem is SavedAssemblyList builtIn)
		{
			_selectedBuiltIn = builtIn;
			LoadBuiltInFiles(builtIn);
		}
	}

	private void FilesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (FilesList.SelectedItem is string path)
			SelectedFile = path;
	}

	private void FilterBox_TextChanged(object? sender, TextChangedEventArgs e) => FilterText = FilterBox.Text ?? "";
}
