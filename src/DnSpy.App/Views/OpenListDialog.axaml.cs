using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Baseline-style saved assembly lists dialog (File ▸ Open List).</summary>
public partial class OpenListDialog : Window
{

	private readonly MainWindowViewModel? _vm;
	private readonly IFileDialogService? _dialogs;
	private SavedAssemblyList? _selectedList;
	private string _currentListName = "";
	private string? _selectedFile;
	private bool _loading;

	public OpenListDialog()
	{
		InitializeComponent();
		DataContext = this;
	}

	public OpenListDialog(MainWindowViewModel vm, IFileDialogService? dialogs = null) : this()
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		_dialogs = dialogs ?? vm.Dialogs;
		LoadFromSettings();
	}

	public ObservableCollection<SavedAssemblyList> SavedLists { get; } = new();
	public ObservableCollection<string> Files { get; } = new();

	public SavedAssemblyList? SelectedList
	{
		get => _selectedList;
		set
		{
			if (ReferenceEquals(_selectedList, value))
				return;
			_selectedList = value;
			if (!_loading && ListsList is not null && !ReferenceEquals(ListsList.SelectedItem, value))
				ListsList.SelectedItem = value;
			LoadFilesFromSelected();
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
		set => _selectedFile = value;
	}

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
			SelectedList = SavedLists[0];
		}
		finally
		{
			_loading = false;
		}
		UpdateSummary();
	}

	private void LoadFilesFromSelected()
	{
		_loading = true;
		try
		{
			Files.Clear();
			if (_selectedList is not null)
			{
				_currentListName = _selectedList.Name;
				foreach (var file in _selectedList.Files)
					Files.Add(file);
			}
			else
			{
				_currentListName = "";
			}
			if (NameBox is not null)
				NameBox.Text = _currentListName;
			SelectedFile = null;
		}
		finally
		{
			_loading = false;
		}
		UpdateSummary();
	}

	private void Persist()
	{
		if (_vm is null)
			return;
		_vm.Settings.SavedAssemblyLists = SavedLists.Select(l => new SavedAssemblyList { Name = l.Name, Files = l.Files.ToList() }).ToList();
		_vm.SaveSettings();
	}

	public void AddFiles(IEnumerable<string> paths)
	{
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
			}
		}
		Persist();
		UpdateSummary();
	}

	public void CreateNewList()
	{
		var list = new SavedAssemblyList { Name = "New List", Files = new List<string>() };
		SavedLists.Add(list);
		SelectedList = list;
		Persist();
	}

	public void RemoveSelectedList()
	{
		if (_selectedList is null)
			return;
		var index = SavedLists.IndexOf(_selectedList);
		SavedLists.Remove(_selectedList);
		SelectedList = SavedLists.Count == 0 ? null : SavedLists[Math.Min(index, SavedLists.Count - 1)];
		if (SavedLists.Count == 0)
			CreateNewList();
		Persist();
	}

	public void RemoveSelectedFile()
	{
		if (_selectedList is null || string.IsNullOrEmpty(SelectedFile))
			return;
		_selectedList.Files.Remove(SelectedFile);
		Files.Remove(SelectedFile);
		Persist();
		UpdateSummary();
	}

	public async Task<int> OpenSelectedAsync()
	{
		if (_selectedList is null || _vm is null)
			return 0;
		Persist();
		var paths = _selectedList.Files.Where(File.Exists).ToList();
		var missing = _selectedList.Files.Count - paths.Count;
		if (missing > 0 && _vm.Output is not null)
			_vm.Output.Add($"{missing} file(s) in list '{_selectedList.Name}' no longer exist.", OutputLevel.Warning);
		var opened = await _vm.OpenAssemblyPathsAsync(paths);
		if (opened > 0)
			Close();
		return opened;
	}

	private void UpdateSummary()
	{
		if (SummaryText is null)
			return;
		var missing = Files.Count(f => !File.Exists(f));
		SummaryText.Text = Files.Count == 0
			? "No files in this list."
			: $"{Files.Count} file(s)" + (missing > 0 ? $" · {missing} missing" : "");
	}

	private async void AddFiles_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		var files = await _dialogs.PickFilesAsync("Add Files to List");
		if (files is { Length: > 0 })
			AddFiles(files);
	}

	private void RemoveFile_Click(object? sender, RoutedEventArgs e) => RemoveSelectedFile();
	private void New_Click(object? sender, RoutedEventArgs e) => CreateNewList();
	private void RemoveList_Click(object? sender, RoutedEventArgs e) => RemoveSelectedList();
	private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenSelectedAsync();
	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
	private void ListsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (ListsList.SelectedItem is SavedAssemblyList list)
			SelectedList = list;
	}
}
