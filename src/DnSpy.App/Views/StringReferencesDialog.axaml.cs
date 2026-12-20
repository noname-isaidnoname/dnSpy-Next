using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>One row in the String References results dialog.</summary>
public sealed class StringReferenceResultEntry
{
	public required StringReferenceInfo Info { get; init; }
	public string KindLabel => Info.KindLabel;
	public string LiteralDisplay => Info.FormattedLiteral;
	public string FormattedLiteral => Info.FormattedLiteral;
	public string RawLiteral => Info.Literal;
	public string Referrer => string.IsNullOrEmpty(Info.DisplayText)
		? (string.IsNullOrEmpty(Info.TypeFullName) ? Info.MemberName : $"{Info.TypeFullName}.{Info.MemberName}")
		: Info.DisplayText;
	public string ModuleName => Info.ModuleName;
}

/// <summary>Find String References in Module tool window (baseline String Searcher UI over the
/// rich Core StringReferenceSearchService API: IL/constant/attribute results and options).</summary>
public partial class StringReferencesDialog : Window
{
	private readonly MainWindowViewModel _vm = null!;
	private readonly LoadedAssembly _assembly = null!;
	private readonly AssemblySearchService _search = new();
	private StringReferenceResultEntry? _selectedResult;
	private int _searchGeneration;
	private ContextMenu? _contextMenu;

	public StringReferencesDialog()
	{
		InitializeComponent();
		DataContext = this;
		BuildContextMenu();
		ResultsList.ContextMenu = _contextMenu;
	}

	public StringReferencesDialog(MainWindowViewModel vm, LoadedAssembly assembly) : this()
	{
		_vm = vm ?? throw new ArgumentNullException(nameof(vm));
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		Title = $"Find String References in Module — {assembly.Name}";
		HeaderText.Text = $"Find String References in Module — {assembly.Name}";
		Opened += async (_, _) =>
		{
			QueryBox.Focus();
			await RunSearchAsync();
		};
	}

	public ObservableCollection<StringReferenceResultEntry> Results { get; } = new();

	/// <summary>The list context menu (tests/automation).</summary>
	public ContextMenu? ResultsContextMenu => _contextMenu;

	public StringReferenceResultEntry? SelectedResult
	{
		get => _selectedResult;
		set
		{
			if (ReferenceEquals(_selectedResult, value))
				return;
			_selectedResult = value;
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

	public async Task<int> RunSearchAsync()
	{
		var generation = ++_searchGeneration;
		var query = QueryBox.Text ?? "";
		var options = new StringReferenceSearchOptions
		{
			Query = query,
			MatchCase = MatchCaseBox.IsChecked == true,
			WholeWord = WholeWordBox.IsChecked == true,
			UseRegex = RegexBox.IsChecked == true,
			MatchFormattedString = FormattedBox.IsChecked == true,
			Kinds = StringReferenceKinds.All,
			Assembly = _assembly,
			MaxResults = 2000,
		};
		SummaryText.Text = "Searching…";
		if (SearchButton is not null)
			SearchButton.IsEnabled = false;
		StringReferenceSearchResponse response;
		try
		{
			response = await Task.Run(() => _search.SearchStringReferences(_vm.Workspace, options));
		}
		catch (Exception ex)
		{
			if (generation == _searchGeneration)
			{
				Results.Clear();
				SummaryText.Text = $"Search failed: {ex.Message}";
				SearchButton!.IsEnabled = true;
			}
			return 0;
		}
		if (generation != _searchGeneration)
			return 0;
		Results.Clear();
		foreach (var reference in response.References)
			Results.Add(new StringReferenceResultEntry { Info = reference });
		SelectedResult = Results.FirstOrDefault();
		SummaryText.Text = response.Error is not null
			? $"Error: {response.Error}"
			: $"{response.TotalCount} reference(s) in {response.Elapsed.TotalMilliseconds:0} ms" + (response.Truncated ? " (truncated)" : "");
		if (SearchButton is not null)
			SearchButton.IsEnabled = true;
		OpenButton.IsEnabled = SelectedResult is not null;
		return Results.Count;
	}

	public Task<int> RefreshAsync() => RunSearchAsync();

	public async Task<bool> OpenSelectedAsync() => await OpenSelectedAsync(false);

	public async Task<bool> OpenSelectedAsync(bool newTab)
	{
		if (SelectedResult is null)
			return false;
		var info = SelectedResult.Info;
		var node = info.ContainerToken != 0
			? AssemblyTreeLookup.FindNodeByToken(_assembly, info.ContainerToken)
			: null;
		if (node is null && info.ReferrerToken != 0)
			node = AssemblyTreeLookup.FindNodeByToken(_assembly, info.ReferrerToken);
		CodeDocumentViewModel? doc = null;
		if (node is not null)
		{
			doc = await _vm.OpenEntityAsync(_assembly, node, DecompilerLanguage.IL, forceNewTab: newTab);
		}
		else if (info.Kind == StringReferenceKind.Attribute)
		{
			// Module/assembly-level custom attributes have no member token; open the module in IL.
			try
			{
				doc = await _vm.OpenModuleAsync(_assembly, DecompilerLanguage.IL);
			}
			catch
			{
				doc = null;
			}
		}
		if (doc is null)
		{
			_vm.StatusMessage = "The containing member for this string reference was not found.";
			return false;
		}
		if (!string.IsNullOrEmpty(info.Literal))
			doc.OpenFind(info.Literal);
		_vm.StatusMessage = $"Opened {info.MemberName} for string reference {info.Literal}";
		return true;
	}

	public async Task<bool> CopyFormattedAsync()
	{
		if (SelectedResult is null)
			return false;
		await CopyTextAsync(SelectedResult.Info.FormattedLiteral);
		_vm.StatusMessage = "Copied formatted string literal.";
		return true;
	}

	public async Task<bool> CopyRawAsync()
	{
		if (SelectedResult is null)
			return false;
		await CopyTextAsync(SelectedResult.Info.Literal);
		_vm.StatusMessage = "Copied raw string literal.";
		return true;
	}

	private async Task CopyTextAsync(string text)
	{
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is not null)
			await clipboard.SetTextAsync(text ?? "");
	}

	private async void Search_Click(object? sender, RoutedEventArgs e) => await RunSearchAsync();
	private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RunSearchAsync();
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
			await RunSearchAsync();
		}
	}
}
