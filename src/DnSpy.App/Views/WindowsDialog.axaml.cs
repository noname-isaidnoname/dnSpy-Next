using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>One row in the Window ▸ Windows… dialog.</summary>
public sealed class WindowListEntry : ObservableObject
{
	private bool _isSelected;
	public required CodeDocumentViewModel Document { get; init; }
	public string Name => Document.TabTitle;
	public string Module => Document.Assembly.FileName;
	public string Path => Document.Assembly.Path;
	public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

/// <summary>Baseline-style Window ▸ Windows… list with Activate / Save / Close Window actions.</summary>
public partial class WindowsDialog : Window
{
	private readonly MainWindowViewModel _vm = null!;

	public WindowsDialog()
	{
		Localization.EnsureResources();
		InitializeComponent();
		DataContext = this;
	}

	public WindowsDialog(MainWindowViewModel vm) : this()
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		RefreshEntries();
		_vm.Documents.CollectionChanged += OnDocumentsChanged;
		Closed += (_, _) => _vm.Documents.CollectionChanged -= OnDocumentsChanged;
		Opened += (_, _) => WindowsList.Focus();
	}

	public ObservableCollection<WindowListEntry> Entries { get; } = new();

	private WindowListEntry? _selectedEntry;
	private bool _syncingSelectionFromList;
	public WindowListEntry? SelectedEntry
	{
		get => _selectedEntry;
		set
		{
			if (ReferenceEquals(_selectedEntry, value))
				return;
			_selectedEntry = value;
			if (!_syncingSelectionFromList)
			{
				SelectedEntries.Clear();
				if (value is not null)
					SelectedEntries.Add(value);
				UpdateButtons();
			}
		}
	}
	public List<WindowListEntry> SelectedEntries { get; private set; } = new();

	public void RefreshEntries()
	{
		var selectedDoc = SelectedEntry?.Document;
		var selectedDocs = WindowsList?.SelectedItems?.OfType<WindowListEntry>().Select(e => e.Document).ToHashSet() ?? new HashSet<CodeDocumentViewModel>();
		Entries.Clear();
		foreach (var doc in _vm.AllDocuments.OrderBy(d => d.TabTitle, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Assembly.FileName, StringComparer.OrdinalIgnoreCase))
			Entries.Add(new WindowListEntry { Document = doc });
		SelectedEntries = Entries.Where(e => selectedDocs.Contains(e.Document)).ToList();
		SelectedEntry = Entries.FirstOrDefault(e => ReferenceEquals(e.Document, selectedDoc)) ?? Entries.FirstOrDefault(e => ReferenceEquals(e.Document, _vm.ActiveDocument)) ?? Entries.FirstOrDefault();
		if (WindowsList is not null && !ReferenceEquals(WindowsList.SelectedItem, SelectedEntry))
			WindowsList.SelectedItem = SelectedEntry;
		UpdateButtons();
	}

	private void OnDocumentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshEntries();

	private void UpdateButtons()
	{
		if (ActivateButton is null || SaveButton is null || CloseWindowButton is null)
			return;
		var hasSelection = SelectedEntry is not null || SelectedEntries.Count > 0;
		ActivateButton.IsEnabled = SelectedEntry is not null || SelectedEntries.Count > 0;
		SaveButton.IsEnabled = SelectedEntry is not null || SelectedEntries.Count > 0;
		CloseWindowButton.IsEnabled = SelectedEntries.Count > 0 || SelectedEntry is not null;
	}

	public bool TryActivateSelected()
	{
		if (SelectedEntry is null)
			return false;
		_vm.ActivateDocument(SelectedEntry.Document);
		Close();
		return true;
	}

	public async Task<bool> TrySaveSelectedAsync()
	{
		if (SelectedEntry is null)
			return false;
		await _vm.SaveCodeDocumentAsync(SelectedEntry.Document);
		RefreshEntries();
		return true;
	}

	private List<CodeDocumentViewModel> GetSelectedDocuments() =>
		SelectedEntries.Count > 0
			? SelectedEntries.Select(e => e.Document).Where(d => _vm.AllDocuments.Contains(d)).Distinct().ToList()
			: SelectedEntry is not null && _vm.AllDocuments.Contains(SelectedEntry.Document)
				? new List<CodeDocumentViewModel> { SelectedEntry.Document }
				: new List<CodeDocumentViewModel>();

	/// <summary>Prompts through DocumentSaver before closing the selected windows; Cancel aborts.</summary>
	public async Task<bool> TryCloseSelectedAsync()
	{
		var docs = GetSelectedDocuments();
		if (docs.Count == 0)
			return false;
		if (!await _vm.DocumentSaver.AskUserToSaveIfModifiedAsync(docs, Array.Empty<LoadedAssembly>()))
			return false;
		foreach (var doc in docs)
			_vm.CloseDocument(doc);
		RefreshEntries();
		return true;
	}

	public bool TryCloseSelected()
	{
		var docs = GetSelectedDocuments();
		if (docs.Count == 0)
			return false;
		if (docs.Any(d => d.IsModified))
		{
			_ = TryCloseSelectedAsync();
			return true;
		}
		foreach (var doc in docs)
			_vm.CloseDocument(doc);
		RefreshEntries();
		return true;
	}

	private void WindowsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		_syncingSelectionFromList = true;
		try
		{
			SelectedEntries = WindowsList.SelectedItems?.OfType<WindowListEntry>().ToList() ?? new List<WindowListEntry>();
			_selectedEntry = WindowsList.SelectedItem as WindowListEntry ?? SelectedEntries.FirstOrDefault();
		}
		finally
		{
			_syncingSelectionFromList = false;
		}
		UpdateButtons();
	}

	private void WindowsList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (TryActivateSelected())
			e.Handled = true;
	}

	private void WindowsList_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter)
		{
			e.Handled = true;
			TryActivateSelected();
		}
	}

	private void Activate_Click(object? sender, RoutedEventArgs e) => TryActivateSelected();
	private async void Save_Click(object? sender, RoutedEventArgs e) => await TrySaveSelectedAsync();
	private async void CloseWindow_Click(object? sender, RoutedEventArgs e) => await TryCloseSelectedAsync();
	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
