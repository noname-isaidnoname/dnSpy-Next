using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>One styled run in a String References result cell.</summary>
public sealed record StringReferenceTextRun(string Text, Avalonia.Media.IBrush? Foreground);

/// <summary>One row in the String References results panel/dialog.</summary>
public sealed class StringReferenceResultEntry
{
	public required StringReferenceInfo Info { get; init; }
	public string Query { get; init; } = "";
	public string KindLabel => Info.KindLabel;
	public string LiteralDisplay => Info.FormattedLiteral;
	public string FormattedLiteral => Info.FormattedLiteral;
	public string RawLiteral => Info.Literal;
	public string Referrer => string.IsNullOrEmpty(Info.DisplayText)
		? (string.IsNullOrEmpty(Info.TypeFullName) ? Info.MemberName : $"{Info.TypeFullName}.{Info.MemberName}")
		: Info.DisplayText;
	public string ModuleName => Info.ModuleName;
	public IReadOnlyList<StringMatchSpan> MatchSpans => Info.MatchSpans;
	public IReadOnlyList<StringReferenceTextRun> LiteralRuns => BuildRuns(LiteralDisplay, Info.MatchSpans, ThemeManager.Current.SyntaxString);
	public IReadOnlyList<StringReferenceTextRun> ReferrerRuns => BuildRuns(Referrer, Array.Empty<StringMatchSpan>(), ThemeManager.Current.SyntaxTypeName);

	private static IReadOnlyList<StringReferenceTextRun> BuildRuns(string text, IReadOnlyList<StringMatchSpan> spans, Avalonia.Media.Color baseColor)
	{
		var normal = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(baseColor);
		var match = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(ThemeManager.Current.Accent);
		if (spans.Count == 0 || string.IsNullOrEmpty(text))
			return new[] { new StringReferenceTextRun(text, normal) };
		var runs = new List<StringReferenceTextRun>();
		int pos = 0;
		foreach (var span in spans.OrderBy(s => s.Start))
		{
			int start = Math.Clamp(span.Start, 0, text.Length);
			int len = Math.Clamp(span.Length, 0, text.Length - start);
			if (start > pos) runs.Add(new StringReferenceTextRun(text[pos..start], normal));
			if (len > 0) runs.Add(new StringReferenceTextRun(text.Substring(start, len), match));
			pos = Math.Max(pos, start + len);
		}
		if (pos < text.Length) runs.Add(new StringReferenceTextRun(text[pos..], normal));
		return runs;
	}
}

/// <summary>Thin dialog host for the String Searcher bottom-dock panel view model. The panel
/// itself is hosted in MainWindow's bottom dock; keep this dialog for callers/tests that open it
/// directly.</summary>
public partial class StringReferencesDialog : Window
{
	private readonly MainWindowViewModel _vm = null!;
	private readonly LoadedAssembly _assembly = null!;
	private readonly StringSearcherPanelViewModel _panel;
	private StringReferenceResultEntry? _selectedResult;
	private ContextMenu? _contextMenu;
	private bool _suppressSync;

	public StringReferencesDialog()
	{
		InitializeComponent();
		DataContext = this;
		BuildContextMenu();
		ResultsList.ContextMenu = _contextMenu;
		_panel = null!;
	}

	public StringReferencesDialog(MainWindowViewModel vm, LoadedAssembly assembly) : this()
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_panel = new StringSearcherPanelViewModel(_vm);
		_panel.SetScope(assembly);
		Title = $"Find String References in Module — {assembly.Name}";
		HeaderText.Text = $"Find String References in Module — {assembly.Name}";
		Opened += async (_, _) =>
		{
			QueryBox.Focus();
			await RunSearchAsync();
		};
	}

	public ObservableCollection<StringReferenceResultEntry> Results { get; } = new();
	public StringSearcherPanelViewModel? PanelViewModel => _panel;
	public ContextMenu? ResultsContextMenu => _contextMenu;

	public StringReferenceResultEntry? SelectedResult
	{
		get => _selectedResult;
		set
		{
			if (ReferenceEquals(_selectedResult, value))
				return;
			_selectedResult = value;
			if (_panel is not null)
			{
				_suppressSync = true;
				try { _panel.SelectedResult = value; } finally { _suppressSync = false; }
			}
			if (ResultsList is not null && !ReferenceEquals(ResultsList.SelectedItem, value))
				ResultsList.SelectedItem = value;
			if (OpenButton is not null)
				OpenButton.IsEnabled = value is not null;
		}
	}

	public string Query { get => QueryBox.Text ?? ""; set => QueryBox.Text = value ?? ""; }
	public bool MatchCase { get => MatchCaseBox.IsChecked == true; set => MatchCaseBox.IsChecked = value; }
	public bool WholeWord { get => WholeWordBox.IsChecked == true; set => WholeWordBox.IsChecked = value; }
	public bool UseRegex { get => RegexBox.IsChecked == true; set => RegexBox.IsChecked = value; }
	public bool MatchFormattedString { get => FormattedBox.IsChecked == true; set => FormattedBox.IsChecked = value; }
	public string Summary => SummaryText.Text ?? "";

	private void SyncSelectedFromPanel()
	{
		if (_panel is null) return;
		_suppressSync = true;
		try
		{
			_selectedResult = _panel.SelectedResult;
			if (ResultsList is not null && !ReferenceEquals(ResultsList.SelectedItem, _selectedResult))
				ResultsList.SelectedItem = _selectedResult;
			if (OpenButton is not null)
				OpenButton.IsEnabled = _selectedResult is not null;
		}
		finally { _suppressSync = false; }
	}

	private void BuildContextMenu()
	{
		MenuItem Item(string header, Action action, KeyGesture? gesture = null)
		{
			var item = new MenuItem { Header = header };
			if (gesture is not null)
				item.InputGesture = gesture;
			item.Click += (_, _) => action();
			return item;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Copy Formatted", () => _ = CopyFormattedAsync(), new KeyGesture(Key.C, KeyModifiers.Control)));
		menu.Items.Add(Item("Copy Raw", () => _ = CopyRawAsync()));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Go To Reference in Code (Dbl Click)", () => _ = OpenSelectedAsync(false), new KeyGesture(Key.Enter)));
		menu.Items.Add(Item("Go To Reference in Code (New Tab)", () => _ = OpenSelectedAsync(true)));
		_contextMenu = menu;
	}

	private void SyncPanelOptions()
	{
		if (_panel is null) return;
		_panel.Query = Query;
		_panel.FilterText = Query;
		_panel.MatchCase = MatchCase;
		_panel.WholeWord = WholeWord;
		_panel.UseRegex = UseRegex;
		_panel.MatchFormattedString = MatchFormattedString;
	}

	public async Task<int> RunSearchAsync()
	{
		if (_panel is null)
			return 0;
		SyncPanelOptions();
		var count = await _panel.RunSearchAsync();
		PublishPanelResults();
		return count;
	}

	public Task<int> RefreshAsync()
	{
		if (_panel is null)
			return Task.FromResult(0);
		return RefreshCoreAsync();
	}

	private async Task<int> RefreshCoreAsync()
	{
		SyncPanelOptions();
		var count = await _panel.RefreshAsync();
		PublishPanelResults();
		return count;
	}

	private void PublishPanelResults()
	{
		var selected = _panel.SelectedResult;
		_suppressSync = true;
		try
		{
			Results.Clear();
			foreach (var entry in _panel.Results)
				Results.Add(entry);
		}
		finally { _suppressSync = false; }
		_selectedResult = selected;
		ResultsList.SelectedItem = selected;
		if (OpenButton is not null)
			OpenButton.IsEnabled = selected is not null;
		SummaryText.Text = _panel.Summary;
		if (SearchButton is not null)
			SearchButton.IsEnabled = true;
	}

	public async Task<bool> OpenSelectedAsync() => await OpenSelectedAsync(false);

	public async Task<bool> OpenSelectedAsync(bool newTab)
	{
		if (SelectedResult is null)
			return false;
		var info = SelectedResult.Info;
		var ok = await _panel.OpenReferenceAsync(info, newTab);
		if (!ok)
			_vm.StatusMessage = "The containing member for this string reference was not found.";
		return ok;
	}

	public async Task<bool> CopyFormattedAsync()
	{
		if (SelectedResult is null)
			return false;
		_suppressSync = true;
		try { _panel.SelectedResult = SelectedResult; } finally { _suppressSync = false; }
		return await _panel.CopyFormattedAsync();
	}

	public async Task<bool> CopyRawAsync()
	{
		if (SelectedResult is null)
			return false;
		_suppressSync = true;
		try { _panel.SelectedResult = SelectedResult; } finally { _suppressSync = false; }
		return await _panel.CopyRawAsync();
	}

	private async void Search_Click(object? sender, RoutedEventArgs e) => await RunSearchAsync();
	private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshAsync();
	private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenSelectedAsync();
	private void Close_Click(object? sender, RoutedEventArgs e) => Close();

	private async void QueryBox_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter)
		{
			e.Handled = true;
			await RunSearchAsync();
		}
	}

	private async void ResultsList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (await OpenSelectedAsync())
			e.Handled = true;
	}

	private async void ResultsList_KeyDown(object? sender, KeyEventArgs e)
	{
		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		if (e.Key == Key.Enter)
		{
			e.Handled = true;
			await OpenSelectedAsync(newTab: ctrl || shift);
		}
		else if (e.Key == Key.C && ctrl && !shift)
		{
			e.Handled = true;
			await CopyFormattedAsync();
		}
		else if (e.Key == Key.F5)
		{
			e.Handled = true;
			await RefreshAsync();
		}
	}
}
