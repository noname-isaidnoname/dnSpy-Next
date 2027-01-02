using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

public enum OutputLevel
{
	Info,
	Success,
	Warning,
	Error,
}

public sealed class OutputEntry : ObservableObject
{
	private bool _showTimestamp = true;
	private string _timestampFormat = AppSettings.DefaultOutputTimestampFormat;
	private bool _highlightCurrentLine = true;
	private bool _isCurrent;
	private int _tabSize = 4;
	private bool _convertTabsToSpaces;
	private bool _lineSeparators = true;
	private bool _compressed;
	private bool _minimumLineSpacing;
	private bool _selectionMargin = true;
	private bool _glyphMargin = true;

	public DateTime Timestamp { get; init; } = DateTime.Now;
	public OutputLevel Level { get; init; }
	public string Message { get; init; } = "";
	/// <summary>Output pane/source this entry belongs to (baseline Show output from selector).</summary>
	public string Source { get; init; } = OutputPanelViewModel.DefaultSource;
	public int LineNumber { get; init; }

	public bool ShowTimestamp
	{
		get => _showTimestamp;
		set => SetProperty(ref _showTimestamp, value);
	}

	public bool HighlightCurrentLine
	{
		get => _highlightCurrentLine;
		set
		{
			if (SetProperty(ref _highlightCurrentLine, value))
				OnPropertyChanged(nameof(RowBackground));
		}
	}

	public bool IsCurrent
	{
		get => _isCurrent;
		set
		{
			if (SetProperty(ref _isCurrent, value))
				OnPropertyChanged(nameof(RowBackground));
		}
	}

	/// <summary>Current-row brush when highlight-current-line is enabled, otherwise transparent.</summary>
	public IBrush RowBackground => _isCurrent && _highlightCurrentLine
		? new ImmutableSolidColorBrush(ThemeManager.Current.CurrentLineBackground)
		: Brushes.Transparent;

	public string TimestampFormat
	{
		get => _timestampFormat;
		set
		{
			if (SetProperty(ref _timestampFormat, string.IsNullOrWhiteSpace(value) ? AppSettings.DefaultOutputTimestampFormat : value))
				OnPropertyChanged(nameof(TimeText));
		}
	}

	public string TimeText
	{
		get
		{
			try
			{
				return Timestamp.ToString(TimestampFormat, CultureInfo.InvariantCulture);
			}
			catch
			{
				return Timestamp.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
			}
		}
	}

	public int TabSize
	{
		get => _tabSize;
		set
		{
			if (SetProperty(ref _tabSize, Math.Clamp(value, 1, 60)))
				OnPropertyChanged(nameof(DisplayMessage));
		}
	}

	public bool ConvertTabsToSpaces
	{
		get => _convertTabsToSpaces;
		set
		{
			if (SetProperty(ref _convertTabsToSpaces, value))
				OnPropertyChanged(nameof(DisplayMessage));
		}
	}

	/// <summary>Message text with tabs expanded according to the Output Tabs options.</summary>
	public string DisplayMessage
	{
		get
		{
			if (string.IsNullOrEmpty(Message) || !_convertTabsToSpaces || !Message.Contains('\t', StringComparison.Ordinal))
				return Message;
			var sb = new StringBuilder(Message.Length + 8);
			int column = 0;
			foreach (char c in Message)
			{
				if (c == '\t')
				{
					int spaces = _tabSize - (column % _tabSize);
					if (spaces <= 0)
						spaces = _tabSize;
					sb.Append(' ', spaces);
					column += spaces;
				}
				else
				{
					sb.Append(c);
					column++;
				}
			}
			return sb.ToString();
		}
	}

	public bool LineSeparators
	{
		get => _lineSeparators;
		set
		{
			if (SetProperty(ref _lineSeparators, value))
			{
				OnPropertyChanged(nameof(RowBorderThickness));
				OnPropertyChanged(nameof(RowBorderBrush));
			}
		}
	}

	public bool Compressed
	{
		get => _compressed;
		set
		{
			if (SetProperty(ref _compressed, value))
				OnPropertyChanged(nameof(RowPadding));
		}
	}

	public bool MinimumLineSpacing
	{
		get => _minimumLineSpacing;
		set
		{
			if (SetProperty(ref _minimumLineSpacing, value))
				OnPropertyChanged(nameof(RowPadding));
		}
	}

	public bool SelectionMargin
	{
		get => _selectionMargin;
		set
		{
			if (SetProperty(ref _selectionMargin, value))
				OnPropertyChanged(nameof(RowPadding));
		}
	}

	public bool GlyphMargin
	{
		get => _glyphMargin;
		set
		{
			if (SetProperty(ref _glyphMargin, value))
				OnPropertyChanged(nameof(RowPadding));
		}
	}

	public Thickness RowPadding
	{
		get
		{
			double horizontal = _selectionMargin ? 8 : 2;
			double vertical = _compressed || _minimumLineSpacing ? 0 : 2;
			return new Thickness(horizontal, vertical, 8, vertical);
		}
	}

	public Thickness RowBorderThickness => _lineSeparators ? new Thickness(0, 0, 0, 1) : new Thickness(0);

	public IBrush RowBorderBrush => _lineSeparators
		? new ImmutableSolidColorBrush(ThemeManager.Current.BorderLight)
		: Brushes.Transparent;

	public string IconHint => Level switch
	{
		OutputLevel.Error => "StatusError",
		OutputLevel.Warning => "StatusWarning",
		OutputLevel.Success => "StatusInformation",
		_ => "StatusInformation",
	};
	public Bitmap? Icon => IconProvider.Get(IconHint);
	public string LevelLabel => Level.ToString();
}

public sealed class OutputPanelViewModel : ObservableObject
{
	public const string DefaultSource = "Application";

	private bool _showTimestamps = true;
	private string _timestampFormat = AppSettings.DefaultOutputTimestampFormat;
	private bool _wordWrap = true;
	private bool _showLineNumbers = true;
	private string _selectedSource = DefaultSource;
	private string _filterText = "";
	private bool _highlightCurrentLine = true;
	private bool _showVirtualSpace;
	private int _tabSize = 4;
	private int _indentationSize = 4;
	private bool _convertTabsToSpaces;
	private bool _horizontalScrollBar = true;
	private bool _verticalScrollBar = true;
	private bool _highlightReferences = true;
	private bool _highlightRelatedKeywords = true;
	private bool _braceMatching = true;
	private bool _lineSeparators = true;
	private bool _showBlockStructure = true;
	private int _blockStructureLineKind = 3;
	private bool _compressEmptyOrWhitespaceLines;
	private bool _compressNonLetterLines;
	private bool _minimumLineSpacing;
	private bool _selectionMargin = true;
	private bool _glyphMargin = true;
	private bool _mouseWheelZoom = true;
	private bool _showZoomControl = true;
	private bool _wordWrapVisualGlyphs = true;
	private bool _displayUrlsAsHyperlinks = true;
	private bool _cutOrCopyBlankLineIfNoSelection = true;
	private bool _forceClearTypeIfNeeded;
	private double _zoom = 100;
	private bool _clearing;
	private OutputEntry? _currentEntry;
	private readonly Dictionary<string, int> _sourceLineNumbers = new(StringComparer.Ordinal);
	private readonly ObservableCollection<OutputEntry> _filteredEntries = new();

	public ObservableCollection<OutputEntry> Entries { get; } = new();
	/// <summary>Entries of the selected source (bound by the Output view).</summary>
	public ObservableCollection<OutputEntry> FilteredEntries => _filteredEntries;
	/// <summary>Real output sources present in this session; Application is always available.</summary>
	public ObservableCollection<string> Sources { get; } = new() { DefaultSource };

	public bool HasEntries => Entries.Count > 0;
	public int EntryCount => Entries.Count;
	public string CountText => Entries.Count == 1 ? Localization.T("1 entry") : string.Format(Localization.T("{0:N0} entries"), Entries.Count);

	public event EventHandler? OptionsChanged;

	public bool ShowTimestamps
	{
		get => _showTimestamps;
		set
		{
			if (!SetProperty(ref _showTimestamps, value))
				return;
			foreach (var entry in Entries)
				entry.ShowTimestamp = value;
			OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public string TimestampFormat
	{
		get => _timestampFormat;
		set
		{
			var format = string.IsNullOrWhiteSpace(value) ? AppSettings.DefaultOutputTimestampFormat : value;
			if (!SetProperty(ref _timestampFormat, format))
				return;
			foreach (var entry in Entries)
				entry.TimestampFormat = format;
			OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public bool WordWrap
	{
		get => _wordWrap;
		set
		{
			if (SetProperty(ref _wordWrap, value))
			{
				OnPropertyChanged(nameof(TextWrapping));
				OnPropertyChanged(nameof(HorizontalScrollBarVisibility));
				OptionsChanged?.Invoke(this, EventArgs.Empty);
			}
		}
	}

	/// <summary>Disables horizontal scrolling while wrapping or when the horizontal scroll bar is disabled.</summary>
	public ScrollBarVisibility HorizontalScrollBarVisibility =>
		_wordWrap || !_horizontalScrollBar ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;

	public ScrollBarVisibility VerticalScrollBarVisibility =>
		_verticalScrollBar ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;

	public int TabSize
	{
		get => _tabSize;
		set
		{
			if (!SetProperty(ref _tabSize, Math.Clamp(value, 1, 60)))
				return;
			foreach (var entry in Entries)
				entry.TabSize = value;
			OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public int IndentationSize
	{
		get => _indentationSize;
		set
		{
			if (SetProperty(ref _indentationSize, Math.Clamp(value, 1, 16)))
				OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public bool ConvertTabsToSpaces
	{
		get => _convertTabsToSpaces;
		set
		{
			if (!SetProperty(ref _convertTabsToSpaces, value))
				return;
			foreach (var entry in Entries)
				entry.ConvertTabsToSpaces = value;
			OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public bool HorizontalScrollBar
	{
		get => _horizontalScrollBar;
		set
		{
			if (SetProperty(ref _horizontalScrollBar, value))
				OnPropertyChanged(nameof(HorizontalScrollBarVisibility));
		}
	}

	public bool VerticalScrollBar
	{
		get => _verticalScrollBar;
		set
		{
			if (SetProperty(ref _verticalScrollBar, value))
				OnPropertyChanged(nameof(VerticalScrollBarVisibility));
		}
	}

	public bool HighlightReferences { get => _highlightReferences; set { if (SetProperty(ref _highlightReferences, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool HighlightRelatedKeywords { get => _highlightRelatedKeywords; set { if (SetProperty(ref _highlightRelatedKeywords, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool BraceMatching { get => _braceMatching; set { if (SetProperty(ref _braceMatching, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool ShowBlockStructure
	{
		get => _showBlockStructure;
		set { if (SetProperty(ref _showBlockStructure, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public int BlockStructureLineKind { get => _blockStructureLineKind; set { if (SetProperty(ref _blockStructureLineKind, Math.Clamp(value, 0, 4))) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool CompressEmptyOrWhitespaceLines
	{
		get => _compressEmptyOrWhitespaceLines;
		set { if (SetProperty(ref _compressEmptyOrWhitespaceLines, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public bool CompressNonLetterLines
	{
		get => _compressNonLetterLines;
		set { if (SetProperty(ref _compressNonLetterLines, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public bool MinimumLineSpacing
	{
		get => _minimumLineSpacing;
		set { if (SetProperty(ref _minimumLineSpacing, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public bool SelectionMargin
	{
		get => _selectionMargin;
		set { if (SetProperty(ref _selectionMargin, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public bool GlyphMargin { get => _glyphMargin; set { if (SetProperty(ref _glyphMargin, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } } }
	public bool LineSeparators
	{
		get => _lineSeparators;
		set { if (SetProperty(ref _lineSeparators, value)) { UpdateEntryRowStyle(); OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	}
	public bool MouseWheelZoom { get => _mouseWheelZoom; set { if (SetProperty(ref _mouseWheelZoom, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool ShowZoomControl { get => _showZoomControl; set { if (SetProperty(ref _showZoomControl, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool WordWrapVisualGlyphs { get => _wordWrapVisualGlyphs; set { if (SetProperty(ref _wordWrapVisualGlyphs, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool DisplayUrlsAsHyperlinks { get => _displayUrlsAsHyperlinks; set { if (SetProperty(ref _displayUrlsAsHyperlinks, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool CutOrCopyBlankLineIfNoSelection { get => _cutOrCopyBlankLineIfNoSelection; set { if (SetProperty(ref _cutOrCopyBlankLineIfNoSelection, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public bool ForceClearTypeIfNeeded { get => _forceClearTypeIfNeeded; set { if (SetProperty(ref _forceClearTypeIfNeeded, value)) OptionsChanged?.Invoke(this, EventArgs.Empty); } }
	public double Zoom
	{
		get => _zoom;
		set
		{
			var clamped = double.IsFinite(value) ? Math.Clamp(value, 20, 400) : 100;
			if (SetProperty(ref _zoom, clamped))
			{
				OnPropertyChanged(nameof(EffectiveFontScale));
				OptionsChanged?.Invoke(this, EventArgs.Empty);
			}
		}
	}
	public double EffectiveFontScale => _zoom / 100.0;

	public bool ShowLineNumbers
	{
		get => _showLineNumbers;
		set
		{
			if (SetProperty(ref _showLineNumbers, value))
				OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	/// <summary>Client-side substring filter applied to the currently selected source.</summary>
	public string FilterText
	{
		get => _filterText;
		set
		{
			if (SetProperty(ref _filterText, value ?? ""))
				RefreshFilter();
		}
	}

	public bool HighlightCurrentLine
	{
		get => _highlightCurrentLine;
		set
		{
			if (!SetProperty(ref _highlightCurrentLine, value))
				return;
			foreach (var entry in Entries)
				entry.HighlightCurrentLine = value;
			OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	/// <summary>Row rendered with the theme's current-line background when HighlightCurrentLine is enabled.</summary>
	public OutputEntry? CurrentEntry
	{
		get => _currentEntry;
		set
		{
			if (ReferenceEquals(_currentEntry, value))
				return;
			if (_currentEntry is not null)
				_currentEntry.IsCurrent = false;
			_currentEntry = value;
			if (_currentEntry is not null)
				_currentEntry.IsCurrent = true;
			OnPropertyChanged(nameof(CurrentEntry));
			OnPropertyChanged(nameof(CurrentEntryMessage));
		}
	}

	/// <summary>Plain message of <see cref="CurrentEntry"/> (used by reference/related-keyword highlighting).</summary>
	public string CurrentEntryMessage => _currentEntry?.Message ?? "";

	public bool ShowVirtualSpace
	{
		get => _showVirtualSpace;
		set
		{
			if (SetProperty(ref _showVirtualSpace, value))
				OptionsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public TextWrapping TextWrapping => _wordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

	public string SelectedSource
	{
		get => _selectedSource;
		set
		{
			if (_clearing)
				return;
			var source = string.IsNullOrWhiteSpace(value) ? DefaultSource : value.Trim();
			if (!Sources.Contains(source))
				Sources.Add(source);
			if (!SetProperty(ref _selectedSource, source))
				return;
			RefreshFilter();
		}
	}

	public void ApplyOptions(bool showTimestamps, string timestampFormat, bool wordWrap, bool showLineNumbers = true,
		bool highlightCurrentLine = true, bool showVirtualSpace = false, string? filterText = null)
	{
		ShowTimestamps = showTimestamps;
		TimestampFormat = timestampFormat;
		WordWrap = wordWrap;
		ShowLineNumbers = showLineNumbers;
		HighlightCurrentLine = highlightCurrentLine;
		ShowVirtualSpace = showVirtualSpace;
		if (filterText is not null)
			FilterText = filterText;
		RefreshFilter();
	}

	/// <summary>Applies every persisted Output Window option.</summary>
	public void ApplyOptions(AppSettings s)
	{
		if (s is null)
			return;
		ShowTimestamps = s.OutputShowTimestamps;
		TimestampFormat = s.OutputTimestampFormat;
		WordWrap = s.OutputWordWrap;
		ShowLineNumbers = s.OutputShowLineNumbers;
		HighlightCurrentLine = s.OutputHighlightCurrentLine;
		ShowVirtualSpace = s.OutputShowVirtualSpace;
		FilterText = s.OutputFilterText;
		TabSize = s.OutputTabSize;
		IndentationSize = s.OutputIndentationSize;
		ConvertTabsToSpaces = s.OutputConvertTabsToSpaces;
		HorizontalScrollBar = s.OutputHorizontalScrollBar;
		VerticalScrollBar = s.OutputVerticalScrollBar;
		HighlightReferences = s.OutputHighlightReferences;
		HighlightRelatedKeywords = s.OutputHighlightRelatedKeywords;
		BraceMatching = s.OutputBraceMatching;
		LineSeparators = s.OutputLineSeparators;
		ShowBlockStructure = s.OutputShowBlockStructure;
		BlockStructureLineKind = s.OutputBlockStructureLineKind;
		CompressEmptyOrWhitespaceLines = s.OutputCompressEmptyOrWhitespaceLines;
		CompressNonLetterLines = s.OutputCompressNonLetterLines;
		MinimumLineSpacing = s.OutputMinimumLineSpacing;
		SelectionMargin = s.OutputSelectionMargin;
		GlyphMargin = s.OutputGlyphMargin;
		MouseWheelZoom = s.OutputMouseWheelZoom;
		ShowZoomControl = s.OutputShowZoomControl;
		WordWrapVisualGlyphs = s.OutputWordWrapVisualGlyphs;
		DisplayUrlsAsHyperlinks = s.OutputDisplayUrlsAsHyperlinks;
		CutOrCopyBlankLineIfNoSelection = s.OutputCutOrCopyBlankLineIfNoSelection;
		ForceClearTypeIfNeeded = s.OutputForceClearTypeIfNeeded;
		Zoom = s.OutputZoom;
		RefreshFilter();
	}

	public void Add(string message, OutputLevel level = OutputLevel.Info) => Add(message, level, DefaultSource);

	public void Add(string message, OutputLevel level, string source)
	{
		if (string.IsNullOrWhiteSpace(source))
			source = DefaultSource;
		source = source.Trim();
		if (!Sources.Contains(source))
			Sources.Add(source);
		var now = DateTime.Now;
		_sourceLineNumbers.TryGetValue(source, out var sourceLineNumber);
		foreach (var line in (message ?? "").Replace("\r\n", "\n").Split('\n'))
		{
			var entry = new OutputEntry
			{
				Message = line,
				Level = level,
				Source = source,
				Timestamp = now,
				LineNumber = ++sourceLineNumber,
				ShowTimestamp = _showTimestamps,
				TimestampFormat = _timestampFormat,
				HighlightCurrentLine = _highlightCurrentLine,
				TabSize = _tabSize,
				ConvertTabsToSpaces = _convertTabsToSpaces,
			};
			ApplyRowStyleToEntry(entry);
			Entries.Add(entry);
			if (string.Equals(source, _selectedSource, StringComparison.Ordinal) && MatchesFilter(entry))
			{
				_filteredEntries.Add(entry);
				if (_currentEntry is null)
					CurrentEntry = entry;
			}
		}
		_sourceLineNumbers[source] = sourceLineNumber;
		OnPropertyChanged(nameof(HasEntries));
		OnPropertyChanged(nameof(EntryCount));
		OnPropertyChanged(nameof(CountText));
	}

	public void Clear()
	{
		_clearing = true;
		try
		{
			CurrentEntry = null;
			Entries.Clear();
			_filteredEntries.Clear();
			_sourceLineNumbers.Clear();
			Sources.Clear();
			Sources.Add(DefaultSource);
			if (!string.Equals(_selectedSource, DefaultSource, StringComparison.Ordinal))
			{
				_selectedSource = DefaultSource;
				OnPropertyChanged(nameof(SelectedSource));
			}
		}
		finally
		{
			_clearing = false;
		}
		OnPropertyChanged(nameof(HasEntries));
		OnPropertyChanged(nameof(EntryCount));
		OnPropertyChanged(nameof(CountText));
	}

	private void ApplyRowStyleToEntry(OutputEntry entry)
	{
		if (entry is null)
			return;
		bool isBlank = string.IsNullOrWhiteSpace(entry.Message);
		bool nonLetter = entry.Message is { Length: > 0 } && !entry.Message.Any(char.IsLetterOrDigit);
		entry.LineSeparators = _lineSeparators;
		entry.Compressed = (_compressEmptyOrWhitespaceLines && isBlank) || (_compressNonLetterLines && nonLetter);
		entry.MinimumLineSpacing = _minimumLineSpacing;
		entry.SelectionMargin = _selectionMargin;
		entry.GlyphMargin = _glyphMargin;
	}

	private void UpdateEntryRowStyle()
	{
		foreach (var entry in Entries)
			ApplyRowStyleToEntry(entry);
	}

	private bool MatchesFilter(OutputEntry entry)
	{
		if (string.IsNullOrEmpty(_filterText))
			return true;
		var filter = _filterText.Trim();
		if (filter.Length == 0)
			return true;
		return (entry.Message?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
			entry.LevelLabel.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
			entry.TimeText.Contains(filter, StringComparison.OrdinalIgnoreCase);
	}

	private void RefreshFilter()
	{
		_filteredEntries.Clear();
		foreach (var entry in Entries)
		{
			if (string.Equals(entry.Source, _selectedSource, StringComparison.Ordinal) && MatchesFilter(entry))
				_filteredEntries.Add(entry);
		}
		if (_currentEntry is not null && !_filteredEntries.Contains(_currentEntry))
			CurrentEntry = _filteredEntries.LastOrDefault();
	}

	/// <summary>Plain-text lines for the selected source (or a specific entry), honoring timestamps.</summary>
	public string FormatEntries(IEnumerable<OutputEntry> entries, bool includeTimestamps = true)
	{
		var sb = new StringBuilder();
		foreach (var entry in entries)
		{
			if (includeTimestamps && entry.ShowTimestamp)
				sb.Append(entry.TimeText).Append(' ');
			sb.Append(entry.Message).Append('\n');
		}
		return sb.ToString();
	}

	/// <summary>Collects the lines of the currently selected output source for saving/copying.</summary>
	public string GetSelectedSourceText(bool includeTimestamps = true) =>
		FormatEntries(_filteredEntries, includeTimestamps);

	/// <summary>Collects every entry across all sources.</summary>
	public string GetAllText(bool includeTimestamps = true) =>
		FormatEntries(Entries, includeTimestamps);
}

/// <summary>
/// Formats an Assembly Explorer tree node label, optionally hiding the " @TOKEN" suffix according
/// to the Assembly Explorer settings page. The tree view model itself keeps the full label so
/// automation/tests and tooltips keep reporting tokens.
/// </summary>
public sealed class ExplorerDisplayNameConverter : IMultiValueConverter
{
	public static readonly ExplorerDisplayNameConverter Instance = new();

	public static string Format(string? displayName, bool showTokens)
	{
		var name = displayName ?? "";
		if (showTokens)
			return name;
		var tokenIndex = name.LastIndexOf(" @", StringComparison.Ordinal);
		if (tokenIndex > 0 && name.Length - tokenIndex == 10)
			return name[..tokenIndex];
		return name;
	}

	public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
	{
		var name = values.Count > 0 ? values[0] as string : null;
		var showTokens = values.Count < 2 || values[1] is not bool flag || flag;
		return Format(name, showTokens);
	}

	public object?[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
		throw new NotSupportedException();
}

public sealed class SearchResultItemViewModel : ObservableObject
{
	private bool _syntaxHighlight = true;
	private IBrush _titleBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(ThemeManager.Current.TextPrimary);

	public SearchResultItemViewModel(AdvancedSearchResult result, MainWindowViewModel main)
	{
		Hit = result;
		Result = result.ToLegacyResult();
		IconHint = IconHintFor(result.Kind);
		Icon = IconProvider.Get(IconHint);
		OpenCommand = new RelayCommand(() => _ = main.OpenSearchResultAsync(this));
		OpenInNewTabCommand = new RelayCommand(() => _ = main.OpenSearchResultAsync(this, newTab: true));
		CopyMDTokenCommand = new RelayCommand(() => _ = main.CopySearchResultTextAsync(this, $"0x{Hit.Token:X8}"), () => Hit.Token != 0);
		CopyFullNameCommand = new RelayCommand(() => _ = main.CopySearchResultFullNameAsync(this));
		AnalyzeCommand = new RelayCommand(() => _ = main.AnalyzeSearchResultAsync(this), () => Hit.Token != 0);
		SearchMsdnCommand = new RelayCommand(() => _ = main.SearchMsdnForSearchResultAsync(this));
		ApplyBrush();
	}

	public SearchResultItemViewModel(SearchResult result, MainWindowViewModel main)
		: this(new AdvancedSearchResult(
			result.Assembly,
			MapLegacyKind(result.Kind),
			result.Token,
			result.Title,
			result.Subtitle,
			result.Detail,
			StringToken: result.StringToken), main)
	{
	}

	public AdvancedSearchResult Hit { get; }
	public SearchResult Result { get; }
	public string Title => Hit.Title;
	public string Subtitle => Hit.Subtitle;
	public string Detail => Hit.Detail ?? "";
	public string KindLabel => Hit.KindLabel;
	public string IconHint { get; }
	public Bitmap? Icon { get; }
	public bool HasToken => Hit.Token != 0;
	public string TokenText => Hit.Token != 0 ? $"0x{Hit.Token:X8}" : "";
	public ICommand OpenCommand { get; }
	public ICommand OpenInNewTabCommand { get; }
	public ICommand CopyMDTokenCommand { get; }
	public ICommand CopyFullNameCommand { get; }
	public ICommand AnalyzeCommand { get; }
	public ICommand SearchMsdnCommand { get; }

	public bool SyntaxHighlight
	{
		get => _syntaxHighlight;
		set
		{
			if (SetProperty(ref _syntaxHighlight, value))
				ApplyBrush();
		}
	}

	public IBrush TitleBrush
	{
		get => _titleBrush;
		private set => SetProperty(ref _titleBrush, value);
	}

	private void ApplyBrush()
	{
		var palette = ThemeManager.Current;
		var color = !_syntaxHighlight
			? palette.TextPrimary
			: Hit.Kind switch
			{
				AdvancedSearchResultKind.Type => palette.SyntaxTypeName,
				AdvancedSearchResultKind.Method or AdvancedSearchResultKind.Parameter or AdvancedSearchResultKind.Local => palette.SyntaxMethodName,
				AdvancedSearchResultKind.Property => palette.SyntaxInstanceProperty,
				AdvancedSearchResultKind.Event => palette.SyntaxInstanceEvent,
				AdvancedSearchResultKind.Field => palette.SyntaxInstanceField,
				AdvancedSearchResultKind.String => palette.SyntaxString,
				AdvancedSearchResultKind.Literal => palette.SyntaxNumber,
				AdvancedSearchResultKind.Namespace => palette.SyntaxNamespace,
				AdvancedSearchResultKind.Resource => palette.SyntaxString,
				AdvancedSearchResultKind.Assembly or AdvancedSearchResultKind.AssemblyReference => palette.SyntaxAssembly,
				AdvancedSearchResultKind.Module or AdvancedSearchResultKind.ModuleReference => palette.SyntaxModule,
				_ => palette.TextPrimary,
			};
		TitleBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color);
	}

	private static AdvancedSearchResultKind MapLegacyKind(SearchResultKind kind) => kind switch
	{
		SearchResultKind.Method => AdvancedSearchResultKind.Method,
		SearchResultKind.Property => AdvancedSearchResultKind.Property,
		SearchResultKind.Event => AdvancedSearchResultKind.Event,
		SearchResultKind.Field => AdvancedSearchResultKind.Field,
		SearchResultKind.String => AdvancedSearchResultKind.String,
		_ => AdvancedSearchResultKind.Type,
	};

	private static string IconHintFor(AdvancedSearchResultKind kind) => kind switch
	{
		AdvancedSearchResultKind.Type => "ClassPublic",
		AdvancedSearchResultKind.Method or AdvancedSearchResultKind.Parameter or AdvancedSearchResultKind.Local => "MethodPublic",
		AdvancedSearchResultKind.Property => "Property",
		AdvancedSearchResultKind.Event => "EventPublic",
		AdvancedSearchResultKind.Field => "FieldPublic",
		AdvancedSearchResultKind.Resource => "TextFile",
		AdvancedSearchResultKind.String or AdvancedSearchResultKind.Literal => "TextFile",
		AdvancedSearchResultKind.Assembly => "Assembly",
		AdvancedSearchResultKind.Module => "ModuleFile",
		AdvancedSearchResultKind.Namespace => "Namespace",
		AdvancedSearchResultKind.AssemblyReference or AdvancedSearchResultKind.ModuleReference => "Reference",
		_ => "Search",
	};
}

public sealed class SearchGroupViewModel
{
	public string Title { get; init; } = "";
	public AdvancedSearchResultKind? ResultKind { get; init; }
	public ObservableCollection<SearchResultItemViewModel> Items { get; } = new();
	public int Count => Items.Count;
	public string Header => $"{Title} ({Items.Count})";
}

public enum SearchScope
{
	AllAssemblies,
	CurrentAssembly,
	SameFolder,
	SelectedType,
}

public sealed class SearchPanelViewModel : ObservableObject
{
	public const int DefaultMaxResults = 10000;

	private readonly MainWindowViewModel _main;
	private string _query = "";
	private bool _matchCase;
	private bool _useRegex;
	private bool _wholeWord;
	private bool _matchAnyTerm;
	private bool _decompileResources = true;
	private bool _searchFrameworkAssemblies = true;
	private bool _searchCompilerGeneratedMembers = true;
	private bool _liveSearchEnabled = true;
	private bool _syntaxHighlight = true;
	private bool _loadingSettings;
	private bool _isOptionsExpanded;
	private int _kindIndex;
	private int _scopeIndex;
	private bool _isSearching;
	private bool _hasSearched;
	private string _status = Localization.T("Search loaded assemblies by type, member or string literal.");
	private string _elapsedText = "";
	private bool _truncated;
	private int _resultCount;
	private SearchResultItemViewModel? _selectedItem;
	private CancellationTokenSource? _liveSearchCts;
	private TimeSpan _liveSearchDelay = TimeSpan.FromMilliseconds(500);
	private readonly HashSet<LoadedAssembly> _subscribedAssemblies = new();
	private string _scopeSignature = "";
	private bool _scopeSignatureInitialized;

	public SearchPanelViewModel(MainWindowViewModel main)
	{
		_main = main;
		SearchCommand = new AsyncRelayCommand(() => _main.RunSearchAsync(), _ => !IsSearching && !string.IsNullOrWhiteSpace(Query));
		ClearCommand = new RelayCommand(Clear, () => HasSearched || HasResults);
		LoadFromSettings(_main.Settings);
		_main.Workspace.AssemblyLoaded += OnWorkspaceAssemblyLoaded;
		_main.Workspace.AssemblyUnloaded += OnWorkspaceAssemblyUnloaded;
		_main.Explorer.SelectionChanged += OnExplorerSelectionChanged;
		foreach (var assembly in _main.Workspace.Assemblies)
			SubscribeAssembly(assembly);
		RefreshScopeSignature();
	}

	/// <summary>Loads persisted search panel options without triggering a live search or save.</summary>
	public void LoadFromSettings(AppSettings settings)
	{
		if (settings is null)
			return;
		bool hadActiveSearch = HasSearched && !string.IsNullOrWhiteSpace(_query);
		_loadingSettings = true;
		try
		{
			_matchCase = settings.SearchMatchCase;
			_useRegex = settings.SearchUseRegex;
			_wholeWord = settings.SearchWholeWord;
			_matchAnyTerm = settings.SearchMatchAnyTerm;
			_decompileResources = settings.SearchDecompiledData;
			_searchFrameworkAssemblies = settings.SearchFrameworkAssemblies;
			_searchCompilerGeneratedMembers = settings.SearchCompilerGeneratedMembers;
			_kindIndex = Math.Clamp(settings.SearchType, 0, 25);
			_scopeIndex = Math.Clamp(settings.SearchLocation, 0, 3);
			_syntaxHighlight = settings.SearchSyntaxHighlight;
		}
		finally
		{
			_loadingSettings = false;
		}
		OnPropertyChanged(nameof(MatchCase));
		OnPropertyChanged(nameof(UseRegex));
		OnPropertyChanged(nameof(WholeWord));
		OnPropertyChanged(nameof(MatchAnyTerm));
		OnPropertyChanged(nameof(DecompileResources));
		OnPropertyChanged(nameof(SearchFrameworkAssemblies));
		OnPropertyChanged(nameof(SearchCompilerGeneratedMembers));
		OnPropertyChanged(nameof(KindIndex));
		OnPropertyChanged(nameof(SelectedKind));
		OnPropertyChanged(nameof(SelectedTarget));
		OnPropertyChanged(nameof(ScopeIndex));
		OnPropertyChanged(nameof(SelectedScope));
		OnPropertyChanged(nameof(SyntaxHighlight));
		RefreshScopeSignature();
		if (hadActiveSearch)
			RestartForOptionChange();
	}

	private void PersistSettings()
	{
		if (_loadingSettings)
			return;
		try
		{
			var settings = _main.Settings;
			settings.SearchMatchCase = _matchCase;
			settings.SearchUseRegex = _useRegex;
			settings.SearchWholeWord = _wholeWord;
			settings.SearchMatchAnyTerm = _matchAnyTerm;
			settings.SearchDecompiledData = _decompileResources;
			settings.SearchFrameworkAssemblies = _searchFrameworkAssemblies;
			settings.SearchCompilerGeneratedMembers = _searchCompilerGeneratedMembers;
			settings.SearchType = _kindIndex;
			settings.SearchLocation = _scopeIndex;
			settings.SearchSyntaxHighlight = _syntaxHighlight;
			_main.SaveSettings();
		}
		catch
		{
			// best effort persistence
		}
	}

	public bool SyntaxHighlight
	{
		get => _syntaxHighlight;
		set
		{
			if (!SetProperty(ref _syntaxHighlight, value))
				return;
			foreach (var group in Groups)
			{
				foreach (var item in group.Items)
					item.SyntaxHighlight = value;
			}
			PersistSettings();
		}
	}

	public string Query
	{
		get => _query;
		set
		{
			if (SetProperty(ref _query, value ?? ""))
			{
				SearchCommand.RaiseCanExecuteChanged();
				OnPropertyChanged(nameof(CanSearch));
				if (string.IsNullOrWhiteSpace(_query))
				{
					CancelPendingLiveSearch();
					_main.InvalidatePendingSearch();
					ClearResultsOnly();
				}
				else
				{
					ScheduleLiveSearch();
				}
			}
		}
	}

	public bool MatchCase
	{
		get => _matchCase;
		set
		{
			if (SetProperty(ref _matchCase, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool UseRegex
	{
		get => _useRegex;
		set
		{
			if (SetProperty(ref _useRegex, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool WholeWord
	{
		get => _wholeWord;
		set
		{
			if (SetProperty(ref _wholeWord, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	/// <summary>Baseline MatchAnySearchTerm: true matches any whitespace-separated term (OR),
	/// false requires every term to match (AND, the default).</summary>
	public bool MatchAnyTerm
	{
		get => _matchAnyTerm;
		set
		{
			if (SetProperty(ref _matchAnyTerm, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool DecompileResources
	{
		get => _decompileResources;
		set
		{
			if (SetProperty(ref _decompileResources, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool SearchFrameworkAssemblies
	{
		get => _searchFrameworkAssemblies;
		set
		{
			if (SetProperty(ref _searchFrameworkAssemblies, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool SearchCompilerGeneratedMembers
	{
		get => _searchCompilerGeneratedMembers;
		set
		{
			if (SetProperty(ref _searchCompilerGeneratedMembers, value)) {
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	public bool LiveSearchEnabled
	{
		get => _liveSearchEnabled;
		set
		{
			if (SetProperty(ref _liveSearchEnabled, value))
			{
				if (!value)
					CancelPendingLiveSearch();
				else
					ScheduleLiveSearch();
			}
		}
	}

	public bool IsOptionsExpanded
	{
		get => _isOptionsExpanded;
		set => SetProperty(ref _isOptionsExpanded, value);
	}

	public TimeSpan LiveSearchDelay
	{
		get => _liveSearchDelay;
		set => _liveSearchDelay = value < TimeSpan.Zero ? TimeSpan.Zero : value;
	}

	/// <summary>0 = All, 1 = Types, 2 = Members, 3 = Strings, then baseline-specific kinds.</summary>
	public int KindIndex
	{
		get => _kindIndex;
		set
		{
			if (SetProperty(ref _kindIndex, Math.Max(0, value)))
			{
				OnPropertyChanged(nameof(SelectedKind));
				OnPropertyChanged(nameof(SelectedTarget));
				PersistSettings();
				ScheduleLiveSearch();
			}
		}
	}

	/// <summary>0 = All files, 1 = Selected files/current assembly, 2 = Same folder, 3 = Selected type.</summary>
	public int ScopeIndex
	{
		get => _scopeIndex;
		set
		{
			if (SetProperty(ref _scopeIndex, Math.Clamp(value, 0, 3)))
			{
				OnPropertyChanged(nameof(SelectedScope));
				PersistSettings();
				RefreshScopeSignature();
				RestartForOptionChange();
			}
		}
	}

	public bool IsSearching
	{
		get => _isSearching;
		set
		{
			if (SetProperty(ref _isSearching, value))
			{
				SearchCommand.RaiseCanExecuteChanged();
				OnPropertyChanged(nameof(CanSearch));
			}
		}
	}

	public bool CanSearch => !IsSearching && !string.IsNullOrWhiteSpace(Query);
	public bool HasSearched { get => _hasSearched; private set => SetProperty(ref _hasSearched, value); }
	public string Status { get => _status; private set => SetProperty(ref _status, value); }
	public string ElapsedText { get => _elapsedText; private set => SetProperty(ref _elapsedText, value); }
	public bool Truncated { get => _truncated; private set => SetProperty(ref _truncated, value); }
	public int ResultCount { get => _resultCount; private set { if (SetProperty(ref _resultCount, value)) OnPropertyChanged(nameof(ResultCountText)); } }
	public string ResultCountText => string.Format(Localization.T("{0:N0} results"), ResultCount);
	public int MaxResults { get; set; } = DefaultMaxResults;
	public ObservableCollection<SearchGroupViewModel> Groups { get; } = new();
	public bool HasResults => Groups.Count > 0;
	public AsyncRelayCommand SearchCommand { get; }
	public RelayCommand ClearCommand { get; }

	public SearchResultItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (!SetProperty(ref _selectedItem, value))
				return;
			OnPropertyChanged(nameof(HasSelectedItem));
		}
	}

	public bool HasSelectedItem => _selectedItem is not null;

	public SearchKind SelectedKind => KindIndex switch
	{
		1 => SearchKind.Types,
		2 => SearchKind.Members,
		3 => SearchKind.Strings,
		_ => SearchKind.All,
	};

	public SearchTargetKind SelectedTarget => KindIndex switch
	{
		1 => SearchTargetKind.Types,
		2 => SearchTargetKind.Members,
		3 => SearchTargetKind.Strings,
		4 => SearchTargetKind.Assembly,
		5 => SearchTargetKind.Module,
		6 => SearchTargetKind.Namespace,
		7 => SearchTargetKind.Class,
		8 => SearchTargetKind.Interface,
		9 => SearchTargetKind.Struct,
		10 => SearchTargetKind.Enum,
		11 => SearchTargetKind.Delegate,
		12 => SearchTargetKind.GenericType,
		13 => SearchTargetKind.NonGenericType,
		14 => SearchTargetKind.Field,
		15 => SearchTargetKind.Method,
		16 => SearchTargetKind.Property,
		17 => SearchTargetKind.Event,
		18 => SearchTargetKind.Parameter,
		19 => SearchTargetKind.Member,
		20 => SearchTargetKind.Resource,
		21 => SearchTargetKind.Literal,
		22 => SearchTargetKind.AssemblyRef,
		23 => SearchTargetKind.ModuleRef,
		24 => SearchTargetKind.Local,
		25 => SearchTargetKind.ParameterOrLocal,
		_ => SearchTargetKind.Any,
	};

	public SearchScope SelectedScope => ScopeIndex switch
	{
		1 => SearchScope.CurrentAssembly,
		2 => SearchScope.SameFolder,
		3 => SearchScope.SelectedType,
		_ => SearchScope.AllAssemblies,
	};

	private void ScheduleLiveSearch()
	{
		CancelPendingLiveSearch();
		if (!LiveSearchEnabled || string.IsNullOrWhiteSpace(Query) || IsSearching)
			return;
		var cts = new CancellationTokenSource();
		_liveSearchCts = cts;
		_ = RunLiveSearchAsync(cts);
	}

	private void RestartForOptionChange()
	{
		if (_loadingSettings)
			return;
		CancelPendingLiveSearch();
		if (string.IsNullOrWhiteSpace(Query))
		{
			if (Groups.Count > 0 || HasSearched || IsSearching)
			{
				_main.InvalidatePendingSearch();
				ClearResultsOnly();
			}
			return;
		}
		_ = _main.RunSearchAsync(activatePanel: false);
	}

	/// <summary>Restarts an active search after the assembly model, workspace or scoped selection changed.</summary>
	internal void RestartForWorkspaceChange()
	{
		if (_loadingSettings)
			return;
		RefreshScopeSignature();
		RestartForOptionChange();
	}

	/// <summary>Baseline SearchService.OnClose: hiding/removing the Search tool window clears it.</summary>
	internal void OnToolWindowHidden() => Clear();

	internal void ResetForWorkspaceClear()
	{
		CancelPendingLiveSearch();
		_main.InvalidatePendingSearch();
		bool hadQuery = _query.Length > 0;
		_query = "";
		if (hadQuery)
		{
			OnPropertyChanged(nameof(Query));
			SearchCommand.RaiseCanExecuteChanged();
			OnPropertyChanged(nameof(CanSearch));
		}
		ClearResultsOnly();
		RefreshScopeSignature();
	}

	private void SubscribeAssembly(LoadedAssembly assembly)
	{
		if (_subscribedAssemblies.Add(assembly))
			assembly.TreeChanged += OnAssemblyTreeChanged;
	}

	private void UnsubscribeAssembly(LoadedAssembly assembly)
	{
		if (_subscribedAssemblies.Remove(assembly))
			assembly.TreeChanged -= OnAssemblyTreeChanged;
	}

	private static void RunOnUi(Action action)
	{
		if (Dispatcher.UIThread.CheckAccess())
			action();
		else
			Dispatcher.UIThread.Post(action);
	}

	private void OnAssemblyTreeChanged(object? sender, EventArgs e) => RunOnUi(RestartForWorkspaceChange);

	private void OnWorkspaceAssemblyLoaded(object? sender, LoadedAssembly assembly)
	{
		RunOnUi(() =>
		{
			SubscribeAssembly(assembly);
			if (!_main.IsAssemblyAutoLoaded(assembly))
				RestartForWorkspaceChange();
			else
				RefreshScopeSignature();
		});
	}

	private void OnWorkspaceAssemblyUnloaded(object? sender, LoadedAssembly assembly)
	{
		RunOnUi(() =>
		{
			UnsubscribeAssembly(assembly);
			RestartForWorkspaceChange();
		});
	}

	private void OnExplorerSelectionChanged(object? sender, TreeNodeViewModel? node)
	{
		var signature = ComputeScopeSignature();
		if (!_scopeSignatureInitialized)
		{
			_scopeSignature = signature;
			_scopeSignatureInitialized = true;
			return;
		}
		if (string.Equals(_scopeSignature, signature, StringComparison.Ordinal))
			return;
		_scopeSignature = signature;
		if (SelectedScope != SearchScope.AllAssemblies)
			RestartForOptionChange();
	}

	private void RefreshScopeSignature()
	{
		_scopeSignature = ComputeScopeSignature();
		_scopeSignatureInitialized = true;
	}

	private string ComputeScopeSignature()
	{
		switch (SelectedScope)
		{
			case SearchScope.CurrentAssembly:
			{
				var assembly = ResolveScopeAssembly();
				return assembly is null ? "none" : assembly.Id + "|" + assembly.Path;
			}
			case SearchScope.SameFolder:
			{
				var assembly = ResolveScopeAssembly();
				if (assembly is null || string.IsNullOrWhiteSpace(assembly.Path) || !File.Exists(assembly.Path))
					return "none";
				return Path.GetDirectoryName(assembly.Path) ?? "";
			}
			case SearchScope.SelectedType:
			{
				var node = FindSelectedTypeNode();
				return node is null ? "none" : node.Assembly.Id + "|" + node.Token;
			}
			default:
				return "all";
		}
	}

	private LoadedAssembly? ResolveScopeAssembly()
	{
		if (_main.Explorer.SelectedNode is { IsPlaceholder: false } selected)
			return selected.Node.Assembly;
		return _main.CurrentAssembly;
	}

	private AssemblyTreeNode? FindSelectedTypeNode()
	{
		AssemblyTreeNode? start = _main.Explorer.SelectedNode is { IsPlaceholder: false } selected ? selected.Node : null;
		start ??= _main.ActiveDocument?.Node;
		if (start is null && _main.ActiveDocument is { EntityToken: not 0 } doc)
			start = AssemblyTreeLookup.FindNodeByToken(doc.Assembly, doc.EntityToken);
		for (var node = start; node is not null; node = node.Parent)
		{
			if (node.Kind == AssemblyNodeKind.Type)
				return node;
		}
		return null;
	}

	private async Task RunLiveSearchAsync(CancellationTokenSource cts)
	{
		try
		{
			await Task.Delay(LiveSearchDelay, cts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			return;
		}
		if (cts.IsCancellationRequested)
			return;
		Dispatcher.UIThread.Post(() =>
		{
			if (cts.IsCancellationRequested || !ReferenceEquals(_liveSearchCts, cts))
				return;
			if (!LiveSearchEnabled || string.IsNullOrWhiteSpace(Query) || IsSearching)
				return;
			_ = _main.RunSearchAsync();
		});
	}

	public void CancelPendingLiveSearch()
	{
		var cts = _liveSearchCts;
		_liveSearchCts = null;
		if (cts is null)
			return;
		try { cts.Cancel(); } catch { }
		cts.Dispose();
	}

	public void SetSearching()
	{
		CancelPendingLiveSearch();
		IsSearching = true;
		Groups.Clear();
		SelectedItem = null;
		Truncated = false;
		ResultCount = 0;
		HasSearched = false;
		Status = string.Format(Localization.T("Searching for \"{0}\"…"), Query);
		ElapsedText = "";
		NotifyResultsChanged();
	}

	public void SetResults(AdvancedSearchResponse response, SearchTargetKind target)
	{
		IsSearching = false;
		HasSearched = true;
		Groups.Clear();
		SelectedItem = null;
		Truncated = response.Truncated;
		ElapsedText = $"{response.Elapsed.TotalMilliseconds:0} ms";

		if (response.Error is not null)
		{
			ResultCount = 0;
			Status = string.Format(Localization.T("Search error: {0}"), response.Error);
			NotifyResultsChanged();
			return;
		}

		var order = new[]
		{
			AdvancedSearchResultKind.Type,
			AdvancedSearchResultKind.Method,
			AdvancedSearchResultKind.Property,
			AdvancedSearchResultKind.Event,
			AdvancedSearchResultKind.Field,
			AdvancedSearchResultKind.String,
			AdvancedSearchResultKind.Literal,
			AdvancedSearchResultKind.Parameter,
			AdvancedSearchResultKind.Local,
			AdvancedSearchResultKind.Resource,
			AdvancedSearchResultKind.Assembly,
			AdvancedSearchResultKind.Module,
			AdvancedSearchResultKind.Namespace,
			AdvancedSearchResultKind.AssemblyReference,
			AdvancedSearchResultKind.ModuleReference,
		};
		int total = 0;
		foreach (var resultKind in order)
		{
			var items = response.Results.Where(r => r.Kind == resultKind).ToList();
			if (items.Count == 0)
				continue;
			var group = new SearchGroupViewModel { Title = GroupTitle(resultKind), ResultKind = resultKind };
			foreach (var item in items)
				group.Items.Add(new SearchResultItemViewModel(item, _main) { SyntaxHighlight = _syntaxHighlight });
			total += group.Count;
			Groups.Add(group);
		}
		ResultCount = total;

		if (response.Truncated)
		{
			var limit = response.Limit > 0 ? response.Limit : MaxResults;
			Status = string.Format(Localization.T("Too many results: result limit reached at {0:N0} matches (showing {1:N0}). Refine the search."), limit, total);
		}
		else
		{
			Status = total == 0
				? string.Format(Localization.T("No matches for \"{0}\""), Query)
				: total == 1
					? string.Format(Localization.T("1 match for \"{0}\""), Query)
					: string.Format(Localization.T("{0:N0} matches for \"{1}\""), total, Query);
		}
		NotifyResultsChanged();
	}

	/// <summary>Legacy overload kept for callers/tests using the old SearchResponse shape.</summary>
	public void SetResults(SearchResponse response, SearchKind kind)
	{
		var results = new List<AdvancedSearchResult>(response.Results.Count);
		foreach (var item in response.Results)
		{
			if (kind != SearchKind.All && !MatchesLegacyFilter(kind, item.Kind))
				continue;
			results.Add(new AdvancedSearchResult(item.Assembly, LegacyKind(item.Kind), item.Token, item.Title, item.Subtitle, item.Detail, item.StringToken));
		}
		SetResults(new AdvancedSearchResponse(results, response.TotalCount, response.Elapsed, response.Error, response.Truncated, MaxResults), SelectedTarget);
	}

	public void SetError(string message)
	{
		IsSearching = false;
		HasSearched = true;
		Groups.Clear();
		SelectedItem = null;
		Truncated = false;
		ElapsedText = "";
		ResultCount = 0;
		Status = message;
		NotifyResultsChanged();
	}

	private void ClearResultsOnly()
	{
		Groups.Clear();
		HasSearched = false;
		IsSearching = false;
		Truncated = false;
		ElapsedText = "";
		ResultCount = 0;
		SelectedItem = null;
		Status = Localization.T("Search loaded assemblies by type, member or string literal.");
		NotifyResultsChanged();
	}

	public void Clear()
	{
		CancelPendingLiveSearch();
		_main.InvalidatePendingSearch();
		bool hadQuery = _query.Length > 0;
		_query = "";
		if (hadQuery)
		{
			OnPropertyChanged(nameof(Query));
			SearchCommand.RaiseCanExecuteChanged();
			OnPropertyChanged(nameof(CanSearch));
		}
		ClearResultsOnly();
	}

	private void NotifyResultsChanged()
	{
		OnPropertyChanged(nameof(HasResults));
		OnPropertyChanged(nameof(HasSearched));
		OnPropertyChanged(nameof(ResultCount));
		ClearCommand.RaiseCanExecuteChanged();
	}

	private static bool MatchesLegacyFilter(SearchKind kind, SearchResultKind resultKind) => kind switch
	{
		SearchKind.Types => resultKind == SearchResultKind.Type,
		SearchKind.Members => resultKind is SearchResultKind.Method or SearchResultKind.Property or SearchResultKind.Event or SearchResultKind.Field,
		SearchKind.Strings => resultKind == SearchResultKind.String,
		_ => true,
	};

	private static AdvancedSearchResultKind LegacyKind(SearchResultKind kind) => kind switch
	{
		SearchResultKind.Method => AdvancedSearchResultKind.Method,
		SearchResultKind.Property => AdvancedSearchResultKind.Property,
		SearchResultKind.Event => AdvancedSearchResultKind.Event,
		SearchResultKind.Field => AdvancedSearchResultKind.Field,
		SearchResultKind.String => AdvancedSearchResultKind.String,
		_ => AdvancedSearchResultKind.Type,
	};

	private static string GroupTitle(AdvancedSearchResultKind kind) => kind switch
	{
		AdvancedSearchResultKind.Type => Localization.T("Types"),
		AdvancedSearchResultKind.Method => Localization.T("Methods"),
		AdvancedSearchResultKind.Property => Localization.T("Properties"),
		AdvancedSearchResultKind.Event => Localization.T("Events"),
		AdvancedSearchResultKind.Field => Localization.T("Fields"),
		AdvancedSearchResultKind.String => Localization.T("String literals"),
		AdvancedSearchResultKind.Literal => Localization.T("Literals"),
		AdvancedSearchResultKind.Parameter => Localization.T("Parameters"),
		AdvancedSearchResultKind.Local => Localization.T("Locals"),
		AdvancedSearchResultKind.Resource => Localization.T("Resources"),
		AdvancedSearchResultKind.Assembly => Localization.T("Assemblies"),
		AdvancedSearchResultKind.Module => Localization.T("Modules"),
		AdvancedSearchResultKind.Namespace => Localization.T("Namespaces"),
		AdvancedSearchResultKind.AssemblyReference => Localization.T("Assembly references"),
		AdvancedSearchResultKind.ModuleReference => Localization.T("Module references"),
		_ => Localization.T("Results"),
	};
}

public sealed class AnalysisItemViewModel : ObservableObject
{
	private readonly MainWindowViewModel _main;
	private bool _showTokens = true;
	private bool _syntaxHighlight = true;
	private IBrush _titleBrush = new ImmutableSolidColorBrush(ThemeManager.Current.TextPrimary);
	private bool _isExpanded;
	private bool _childrenLoaded;
	private bool _isLoadingChildren;
	private CancellationTokenSource? _childrenCts;

	public AnalysisItemViewModel(AnalysisItem item, MainWindowViewModel main)
	{
		Item = item;
		_main = main;
		IconHint = IconProvider.AnalysisItemIconHint(item.Kind);
		Icon = IconProvider.Get(IconHint);
		NavigateCommand = new RelayCommand(() => _ = main.OpenAnalysisItemAsync(Item), () => CanNavigate);
		OpenCommand = new RelayCommand(() => _ = main.OpenAnalysisItemAsync(Item), () => CanNavigate);
		OpenInNewTabCommand = new RelayCommand(() => _ = main.OpenAnalysisItemAsync(Item, newTab: true), () => CanNavigate);
		GoToReferenceInCodeCommand = new RelayCommand(() => _ = main.GoToAnalysisReferenceAsync(Item), () => CanNavigate);
		GoToReferenceInCodeNewTabCommand = new RelayCommand(() => _ = main.GoToAnalysisReferenceAsync(Item, newTab: true), () => CanNavigate);
		AnalyzeCommand = new RelayCommand(() => _ = main.AnalyzeAnalysisItemAsync(this), () => CanNavigate);
		CopyCommand = new RelayCommand(() => _ = main.CopyAnalysisItemAsTextAsync(this));
		CopyMDTokenCommand = new RelayCommand(() => _ = main.CopyAnalysisItemTokenAsync(this), () => Item.Token != 0);
		CopyFullNameCommand = new RelayCommand(() => _ = main.CopyAnalysisItemFullNameAsync(this));
		SearchMsdnCommand = new RelayCommand(() => _ = main.SearchMsdnForAnalysisItemAsync(this));
		ToggleExpandCommand = new AsyncRelayCommand(ToggleExpandAsync, () => IsExpandable && !IsLoadingChildren);
		ApplyAppearance();
	}

	public AnalysisItem Item { get; }
	public string Title => Item.Title;
	public string Subtitle => Item.Subtitle;
	public string IconHint { get; }
	public Bitmap? Icon { get; }
	public bool CanNavigate => Item.IsLocal && Item.Token != 0;
	public int ILOffset => Item.ILOffset;
	public int ReferenceToken => Item.ReferenceToken;
	public int? SourceLine => Item.SourceLine;
	public string? SourcePath => Item.SourcePath;
	public ICommand NavigateCommand { get; }
	public ICommand OpenCommand { get; }
	public ICommand OpenInNewTabCommand { get; }
	public ICommand GoToReferenceInCodeCommand { get; }
	public ICommand GoToReferenceInCodeNewTabCommand { get; }
	public ICommand AnalyzeCommand { get; }
	public ICommand CopyCommand { get; }
	public ICommand CopyMDTokenCommand { get; }
	public ICommand CopyFullNameCommand { get; }
	public ICommand SearchMsdnCommand { get; }
	public AsyncRelayCommand ToggleExpandCommand { get; }
	public AnalysisGroupViewModel? Group { get; internal set; }
	public AnalysisRootViewModel? Root { get; internal set; }
	public AnalysisItemViewModel? ParentItem { get; internal set; }
	public ObservableCollection<AnalysisGroupViewModel> ChildGroups { get; } = new();
	public bool IsExpandable => CanNavigate;
	public bool HasChildGroups => ChildGroups.Count > 0;
	public bool IsLoadingChildren
	{
		get => _isLoadingChildren;
		private set
		{
			if (SetProperty(ref _isLoadingChildren, value))
			{
				OnPropertyChanged(nameof(ExpandGlyph));
				ToggleExpandCommand.RaiseCanExecuteChanged();
			}
		}
	}
	public bool IsExpanded
	{
		get => _isExpanded;
		set
		{
			if (!SetProperty(ref _isExpanded, value))
				return;
			OnPropertyChanged(nameof(ExpandGlyph));
			if (!value)
			{
				try { _childrenCts?.Cancel(); } catch { }
				IsLoadingChildren = false;
			}
		}
	}
	public string ExpandGlyph => IsLoadingChildren ? "…" : (IsExpandable ? (IsExpanded ? "▾" : "▸") : "");
	public string ExpansionKey => $"{Root?.Key}|{Group?.Category}|{Item.Token:X8}|{Item.Title}";

	public async Task ToggleExpandAsync()
	{
		if (!IsExpandable)
			return;
		if (IsExpanded)
		{
			IsExpanded = false;
			return;
		}
		IsExpanded = true;
		await LoadChildrenAsync();
	}

	public async Task LoadChildrenAsync()
	{
		if (!IsExpandable || _childrenLoaded || IsLoadingChildren)
			return;
		_childrenCts?.Cancel();
		var cts = new CancellationTokenSource();
		_childrenCts = cts;
		IsLoadingChildren = true;
		try
		{
			var report = await _main.AnalyzeReportForItemAsync(Item, cts.Token).ConfigureAwait(true);
			if (cts.IsCancellationRequested || !IsExpanded)
				return;
			ChildGroups.Clear();
			if (report is not null && Root is not null)
			{
				foreach (var group in _main.Analyzer.CreateGroups(report, Root, this))
					ChildGroups.Add(group);
				_childrenLoaded = true;
			}
			OnPropertyChanged(nameof(HasChildGroups));
		}
		catch (OperationCanceledException)
		{
		}
		catch
		{
			// Child expansion failures are non-fatal; collapse the node.
			IsExpanded = false;
		}
		finally
		{
			if (ReferenceEquals(_childrenCts, cts))
			{
				_childrenCts = null;
				IsLoadingChildren = false;
			}
			cts.Dispose();
		}
	}

	public bool ShowTokens
	{
		get => _showTokens;
		internal set
		{
			if (SetProperty(ref _showTokens, value))
				OnPropertyChanged(nameof(DisplaySubtitle));
		}
	}

	public bool SyntaxHighlight
	{
		get => _syntaxHighlight;
		internal set
		{
			if (SetProperty(ref _syntaxHighlight, value))
				ApplyBrush();
		}
	}

	public string TokenText => Item.Token != 0 ? $"@{Item.Token:X8}" : "";
	public string DisplaySubtitle => _showTokens && Item.Token != 0 ? $"{Subtitle} {TokenText}" : Subtitle;

	public IBrush TitleBrush
	{
		get => _titleBrush;
		private set => SetProperty(ref _titleBrush, value);
	}

	internal void ApplyAppearance()
	{
		ApplyBrush();
		OnPropertyChanged(nameof(DisplaySubtitle));
	}

	private void ApplyBrush()
	{
		var palette = ThemeManager.Current;
		var color = !_syntaxHighlight
			? palette.TextPrimary
			: Item.Kind switch
			{
				AnalysisItemKind.Caller or AnalysisItemKind.Callee or AnalysisItemKind.Accessor => palette.SyntaxMethodName,
				AnalysisItemKind.FieldAccess => palette.SyntaxLocal,
				AnalysisItemKind.TypeReference or AnalysisItemKind.BaseType or AnalysisItemKind.Interface or
					AnalysisItemKind.DerivedType or AnalysisItemKind.InstantiatedType or AnalysisItemKind.Instantiation => palette.SyntaxTypeName,
				AnalysisItemKind.Member => palette.SyntaxKeyword,
				_ => palette.TextPrimary,
			};
		TitleBrush = new ImmutableSolidColorBrush(color);
	}
}

public sealed class AnalysisGroupViewModel : ObservableObject
{
	private bool _isExpanded = true;

	public string Title { get; init; } = "";
	public AnalysisCategory? Category { get; init; }
	public string KindLabel { get; init; } = "";
	public string IconHint { get; init; } = "";
	public bool CanAnalyzeFurther { get; init; }
	public ObservableCollection<AnalysisItemViewModel> Items { get; } = new();
	public AnalysisRootViewModel? Root { get; internal set; }
	public bool IsEmpty => Items.Count == 0;
	public string Header => Title.Contains('(') ? Title : $"{Title} ({Items.Count})";
	public string ExpansionKey => $"{Root?.Key}|{Title}";

	public bool IsExpanded
	{
		get => _isExpanded;
		set
		{
			if (!SetProperty(ref _isExpanded, value))
				return;
			OnPropertyChanged(nameof(ExpandGlyph));
		}
	}

	public string ExpandGlyph => _isExpanded ? "▾" : "▸";
}

public sealed class AnalysisRootViewModel : ObservableObject
{
	private bool _isActive;
	private bool _isExpanded = true;

	public AnalysisRootViewModel()
	{
		CopyMDTokenCommand = new RelayCommand(() => _ = Owner?.CopyAnalysisRootTokenAsync(this), () => Token != 0);
		CopyFullNameCommand = new RelayCommand(() => _ = (Owner?.CopyAnalysisRootFullNameAsync(this) ?? Task.CompletedTask));
		SearchMsdnCommand = new RelayCommand(() => _ = (Owner?.SearchMsdnForAnalysisRootAsync(this) ?? Task.CompletedTask));
	}

	internal MainWindowViewModel? Owner { get; set; }
	public ICommand CopyMDTokenCommand { get; }
	public ICommand CopyFullNameCommand { get; }
	public ICommand SearchMsdnCommand { get; }

	public string Key { get; init; } = "";
	public string AssemblyId { get; internal set; } = "";
	public int Token { get; internal set; }
	public AssemblyNodeKind NodeKind { get; internal set; }
	public string TargetTitle { get; internal set; } = "";
	public string Summary { get; internal set; } = "";
	public string ElapsedText { get; internal set; } = "";
	public ObservableCollection<AnalysisGroupViewModel> Groups { get; } = new();
	public int GroupCount => Groups.Count;
	public int ItemCount => Groups.Sum(g => g.Items.Count);
	public string Header => string.Format(Localization.T("{0} — {1} group(s), {2} item(s)"), TargetTitle, GroupCount, ItemCount);

	public bool IsActive
	{
		get => _isActive;
		internal set => SetProperty(ref _isActive, value);
	}

	public bool IsExpanded
	{
		get => _isExpanded;
		set
		{
			if (!SetProperty(ref _isExpanded, value))
				return;
			OnPropertyChanged(nameof(ExpandGlyph));
		}
	}

	public string ExpandGlyph => _isExpanded ? "▾" : "▸";
}

public sealed class AnalyzerPanelViewModel : ObservableObject
{
	private readonly MainWindowViewModel _main;
	private readonly ObservableCollection<AnalysisGroupViewModel> _emptyGroups = new();
	private bool _isAnalyzing;
	private string _targetKindHint = "Analyzer";
	private string _analyzingTitle = Localization.T("Nothing analyzed yet");
	private string _analyzingSummary = Localization.T("Select a type or member in Assembly Explorer, then choose Analyze (or press Ctrl+Shift+R).");
	private string _errorSummary = "";
	private AnalysisRootViewModel? _activeRoot;
	private AnalysisItemViewModel? _selectedItem;
	private AnalysisGroupViewModel? _selectedGroup;
	private AnalysisRootViewModel? _selectedRoot;
	private bool _showTokens = true;
	private bool _syntaxHighlight = true;
	private bool _singleClickExpands = true;
	private bool _suppressSettingsSave;
	private readonly Dictionary<string, bool> _expandedItemKeys = new(StringComparer.Ordinal);
	private readonly Dictionary<string, bool> _expandedGroupKeys = new(StringComparer.Ordinal);
	private readonly HashSet<LoadedAssembly> _subscribedAssemblies = new();

	public AnalyzerPanelViewModel(MainWindowViewModel main)
	{
		_main = main;
		ClearCommand = new RelayCommand(Clear, () => HasResult);
		RemoveActiveRootCommand = new RelayCommand(() => { if (ActiveRoot is { } root) RemoveRoot(root); }, () => ActiveRoot is not null);
		CopySelectedCommand = new RelayCommand(() => _ = _main.CopyAnalysisItemAsTextAsync(SelectedItem), () => SelectedItem is not null || SelectedGroup is not null || SelectedRoot is not null);
		ThemeManager.Changed += (_, _) => RefreshAppearance();
		_main.Workspace.AssemblyLoaded += OnWorkspaceAssemblyLoaded;
		_main.Workspace.AssemblyUnloaded += OnWorkspaceAssemblyUnloaded;
		foreach (var assembly in _main.Workspace.Assemblies)
			SubscribeAssembly(assembly);
		ApplySettingsFromModel();
	}

	internal bool SuppressSettingsSave
	{
		get => _suppressSettingsSave;
		set => _suppressSettingsSave = value;
	}

	public void ApplySettingsFromModel()
	{
		var s = _main.Settings;
		_suppressSettingsSave = true;
		try
		{
			ShowTokens = s.AnalyzerShowTokens;
			SyntaxHighlight = s.AnalyzerSyntaxHighlight;
			SingleClickExpands = s.AnalyzerSingleClickExpands;
		}
		finally
		{
			_suppressSettingsSave = false;
		}
	}

	public void ApplySettings(bool showTokens, bool syntaxHighlight, bool singleClickExpands)
	{
		_suppressSettingsSave = true;
		try
		{
			ShowTokens = showTokens;
			SyntaxHighlight = syntaxHighlight;
			SingleClickExpands = singleClickExpands;
		}
		finally
		{
			_suppressSettingsSave = false;
		}
	}

	private void PersistSettings()
	{
		if (_suppressSettingsSave)
			return;
		var s = _main.Settings;
		s.AnalyzerShowTokens = _showTokens;
		s.AnalyzerSyntaxHighlight = _syntaxHighlight;
		s.AnalyzerSingleClickExpands = _singleClickExpands;
		_main.SaveSettings();
	}

	public ObservableCollection<AnalysisRootViewModel> Roots { get; } = new();
	public ObservableCollection<AnalysisGroupViewModel> Groups => ActiveRoot?.Groups ?? _emptyGroups;

	public AnalysisRootViewModel? ActiveRoot
	{
		get => _activeRoot;
		private set
		{
			if (ReferenceEquals(_activeRoot, value))
				return;
			if (_activeRoot is not null)
				_activeRoot.IsActive = false;
			_activeRoot = value;
			if (_activeRoot is not null)
				_activeRoot.IsActive = true;
			OnPropertyChanged(nameof(ActiveRoot));
			NotifyActiveRootChanged();
		}
	}

	public string TargetTitle => IsAnalyzing ? _analyzingTitle : ActiveRoot?.TargetTitle ?? Localization.T("Nothing analyzed yet");
	public string Summary => IsAnalyzing ? _analyzingSummary : (!string.IsNullOrEmpty(_errorSummary) ? _errorSummary : ActiveRoot?.Summary ?? Localization.T("Select a type or member in Assembly Explorer, then choose Analyze (or press Ctrl+Shift+R)."));
	public bool IsAnalyzing { get => _isAnalyzing; private set { if (SetProperty(ref _isAnalyzing, value)) NotifyActiveRootChanged(); } }
	public bool HasResult => Roots.Count > 0;
	public bool HasGroups => ActiveRoot?.Groups.Count > 0;
	public string ElapsedText => IsAnalyzing ? "" : ActiveRoot?.ElapsedText ?? "";
	public RelayCommand ClearCommand { get; }
	public RelayCommand RemoveActiveRootCommand { get; }
	public RelayCommand CopySelectedCommand { get; }
	public string TargetKindHint { get => _targetKindHint; private set => SetProperty(ref _targetKindHint, value); }

	public AnalysisItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				if (value?.Group is not null)
					_selectedGroup = value.Group;
				RaiseSelectionCommands();
			}
		}
	}

	public AnalysisGroupViewModel? SelectedGroup
	{
		get => _selectedGroup;
		set
		{
			if (SetProperty(ref _selectedGroup, value))
			{
				if (value is not null && _selectedItem is not null && !value.Items.Contains(_selectedItem))
					_selectedItem = null;
				RaiseSelectionCommands();
			}
		}
	}

	public AnalysisRootViewModel? SelectedRoot
	{
		get => _selectedRoot;
		set
		{
			if (SetProperty(ref _selectedRoot, value))
			{
				if (value is not null)
					ActiveRoot = value;
				RaiseSelectionCommands();
			}
		}
	}

	public bool ShowTokens
	{
		get => _showTokens;
		set
		{
			if (!SetProperty(ref _showTokens, value))
				return;
			RefreshAppearance();
			PersistSettings();
		}
	}

	public bool SyntaxHighlight
	{
		get => _syntaxHighlight;
		set
		{
			if (!SetProperty(ref _syntaxHighlight, value))
				return;
			RefreshAppearance();
			PersistSettings();
		}
	}

	public bool SingleClickExpands
	{
		get => _singleClickExpands;
		set
		{
			if (SetProperty(ref _singleClickExpands, value))
				PersistSettings();
		}
	}

	public void SetAnalyzing(string targetTitle)
	{
		_analyzingTitle = targetTitle;
		_analyzingSummary = Localization.T("Analyzing IL metadata and call graph…");
		_errorSummary = "";
		IsAnalyzing = true;
		OnPropertyChanged(nameof(TargetTitle));
		OnPropertyChanged(nameof(Summary));
		OnPropertyChanged(nameof(ElapsedText));
	}

	public void SetResult(AnalysisResult result)
	{
		var sections = new List<AnalysisSection>();
		foreach (var group in result.Groups)
		{
			var items = group.Items.ToList();
			sections.Add(new AnalysisSection(AnalysisCategory.Other, group.Title, Localization.T("item"), "Reference", items.Any(AnalysisPresentation.CanAnalyzeFurther), items));
		}
		var report = new AnalysisReport(result.TargetTitle, result.Summary, sections, result.Elapsed);
		AddReport(report);
	}

	public AnalysisRootViewModel AddReport(AnalysisReport report, string? key = null, AssemblyTreeNode? node = null)
	{
		IsAnalyzing = false;
		_errorSummary = "";
		var rootKey = string.IsNullOrWhiteSpace(key) ? report.TargetTitle : key;
		var root = Roots.FirstOrDefault(r => string.Equals(r.Key, rootKey, StringComparison.Ordinal))
			?? (node is not null
				? Roots.FirstOrDefault(r => r.AssemblyId == node.Assembly.Id && r.Token == node.Token && r.NodeKind == node.Kind)
				: null);
		if (root is null)
		{
			root = new AnalysisRootViewModel { Key = rootKey, Owner = _main };
			Roots.Add(root);
		}
		else
		{
			foreach (var oldGroup in root.Groups)
			{
				_expandedGroupKeys[oldGroup.ExpansionKey] = oldGroup.IsExpanded;
				foreach (var oldItem in oldGroup.Items)
					_expandedItemKeys[oldItem.ExpansionKey] = oldItem.IsExpanded;
			}
			root.Groups.Clear();
		}
		if (node is not null)
		{
			root.AssemblyId = node.Assembly.Id;
			root.Token = node.Token;
			root.NodeKind = node.Kind;
		}
		else if (!string.IsNullOrEmpty(rootKey))
		{
			var parts = rootKey.Split('|');
			if (parts.Length >= 2) root.AssemblyId = parts[0];
		}
		root.TargetTitle = report.TargetTitle;
		root.Summary = report.Summary;
		root.ElapsedText = $"{report.Elapsed.TotalMilliseconds:0} ms";
		root.IsExpanded = true;
		foreach (var group in CreateGroups(report, root, null))
		{
			root.Groups.Add(group);
			foreach (var itemVm in group.Items)
			{
				if (_expandedItemKeys.TryGetValue(itemVm.ExpansionKey, out var expanded) && expanded)
				{
					itemVm.IsExpanded = true;
					_ = itemVm.LoadChildrenAsync();
				}
			}
		}
		ActiveRoot = root;
		SelectedRoot = root;
		SelectedGroup = null;
		SelectedItem = null;
		NotifyActiveRootChanged();
		OnPropertyChanged(nameof(HasResult));
		OnPropertyChanged(nameof(ActiveRoot));
		RaiseSelectionCommands();
		return root;
	}

	internal List<AnalysisGroupViewModel> CreateGroups(AnalysisReport report, AnalysisRootViewModel root, AnalysisItemViewModel? parent)
	{
		var result = new List<AnalysisGroupViewModel>();
		foreach (var section in report.Sections)
		{
			var title = section.Title is "Base Type" or "Interfaces"
				? Localization.T(section.Title)
				: $"{section.Title} ({section.Items.Count})";
			var group = new AnalysisGroupViewModel
			{
				Title = title,
				Category = section.Category,
				KindLabel = section.KindLabel,
				IconHint = section.IconHint,
				CanAnalyzeFurther = section.CanAnalyzeFurther,
				Root = root,
			};
			var groupKey = parent is null
				? $"{root.Key}|{title}"
				: $"{root.Key}|{parent.ExpansionKey}|{section.Category}";
			if (_expandedGroupKeys.TryGetValue(groupKey, out var expandedGroup))
				group.IsExpanded = expandedGroup;
			group.PropertyChanged += (_, e) =>
			{
				if (e.PropertyName == nameof(AnalysisGroupViewModel.IsExpanded))
					_expandedGroupKeys[groupKey] = group.IsExpanded;
			};
			foreach (var item in section.Items)
			{
				var itemVm = new AnalysisItemViewModel(item, _main)
				{
					Group = group,
					Root = root,
					ParentItem = parent,
					ShowTokens = _showTokens,
					SyntaxHighlight = _syntaxHighlight,
				};
				itemVm.PropertyChanged += (_, e) =>
				{
					if (e.PropertyName == nameof(AnalysisItemViewModel.IsExpanded))
						_expandedItemKeys[itemVm.ExpansionKey] = itemVm.IsExpanded;
				};
				group.Items.Add(itemVm);
			}
			result.Add(group);
		}
		return result;
	}

	private void SubscribeAssembly(LoadedAssembly assembly)
	{
		if (_subscribedAssemblies.Add(assembly))
			assembly.TreeChanged += OnAssemblyTreeChanged;
	}

	private void OnWorkspaceAssemblyLoaded(object? sender, LoadedAssembly assembly)
	{
		SubscribeAssembly(assembly);
		Dispatcher.UIThread.Post(RefreshStartedRoots);
	}

	private void OnWorkspaceAssemblyUnloaded(object? sender, LoadedAssembly assembly)
	{
		assembly.TreeChanged -= OnAssemblyTreeChanged;
		_subscribedAssemblies.Remove(assembly);
		Dispatcher.UIThread.Post(() =>
		{
			foreach (var root in Roots.Where(r => r.AssemblyId == assembly.Id).ToList())
				RemoveRoot(root);
		});
	}

	private void OnAssemblyTreeChanged(object? sender, EventArgs e)
	{
		if (sender is not LoadedAssembly assembly)
			return;
		Dispatcher.UIThread.Post(() =>
		{
			foreach (var root in Roots.Where(r => r.AssemblyId == assembly.Id).ToList())
				_ = _main.RerunAnalysisRootAsync(root);
		});
	}

	/// <summary>Re-runs every analyzed root (for example after decompiler settings change).</summary>
	public void RefreshStartedRoots()
	{
		foreach (var root in Roots.ToList())
			_ = _main.RerunAnalysisRootAsync(root);
	}

	public void ClearExpandedState()
	{
		_expandedItemKeys.Clear();
		_expandedGroupKeys.Clear();
	}

	public void SetError(string message)
	{
		IsAnalyzing = false;
		_errorSummary = message;
		OnPropertyChanged(nameof(Summary));
		OnPropertyChanged(nameof(ElapsedText));
	}

	public void SelectItem(AnalysisItemViewModel? item)
	{
		SelectedItem = item;
		if (item is not null)
		{
			if (item.Root is not null)
			{
				ActiveRoot = item.Root;
				SelectedRoot = item.Root;
			}
			SelectedGroup = item.Group;
		}
	}

	public void SelectGroup(AnalysisGroupViewModel? group)
	{
		SelectedItem = null;
		SelectedGroup = group;
		if (group?.Root is not null)
		{
			SelectedRoot = group.Root;
			ActiveRoot = group.Root;
		}
	}

	public void SelectRoot(AnalysisRootViewModel? root)
	{
		SelectedItem = null;
		SelectedGroup = null;
		SelectedRoot = root;
		if (root is not null)
			ActiveRoot = root;
	}

	public void RemoveRoot(AnalysisRootViewModel root)
	{
		if (!Roots.Remove(root))
			return;
		foreach (var group in root.Groups)
		{
			foreach (var item in group.Items)
				item.Root = null;
		}
		if (ReferenceEquals(_selectedRoot, root))
			SelectedRoot = Roots.LastOrDefault();
		if (ReferenceEquals(_activeRoot, root))
			ActiveRoot = Roots.LastOrDefault();
		if (ReferenceEquals(_activeRoot, null))
			ActiveRoot = null;
		NotifyActiveRootChanged();
		OnPropertyChanged(nameof(HasResult));
		RaiseSelectionCommands();
	}

	public void Clear()
	{
		Roots.Clear();
		ActiveRoot = null;
		SelectedRoot = null;
		SelectedGroup = null;
		SelectedItem = null;
		IsAnalyzing = false;
		_errorSummary = "";
		_analyzingTitle = Localization.T("Nothing analyzed yet");
		OnPropertyChanged(nameof(TargetTitle));
		OnPropertyChanged(nameof(Summary));
		OnPropertyChanged(nameof(ElapsedText));
		OnPropertyChanged(nameof(HasResult));
		OnPropertyChanged(nameof(HasGroups));
		RaiseSelectionCommands();
	}

	public string BuildCopyText()
	{
		var sb = new StringBuilder();
		if (SelectedItem is { } item)
		{
			sb.Append("\t\t").Append(item.Title).Append('\t').Append(item.DisplaySubtitle);
			return sb.ToString();
		}
		if (SelectedGroup is { } group)
		{
			sb.Append(group.Header);
			foreach (var groupItem in group.Items)
				sb.Append('\n').Append('\t').Append(groupItem.Title).Append('\t').Append(groupItem.DisplaySubtitle);
			return sb.ToString();
		}
		if (SelectedRoot is { } selectedRoot)
		{
			AppendRoot(sb, selectedRoot);
			return sb.ToString();
		}
		for (int i = 0; i < Roots.Count; i++)
		{
			if (i > 0)
				sb.Append('\n');
			AppendRoot(sb, Roots[i]);
		}
		return sb.ToString();
	}

	private static void AppendRoot(StringBuilder sb, AnalysisRootViewModel root)
	{
		sb.Append(root.TargetTitle);
		foreach (var group in root.Groups)
		{
			sb.Append('\n').Append('\t').Append(group.Header);
			foreach (var item in group.Items)
				sb.Append('\n').Append("\t\t").Append(item.Title).Append('\t').Append(item.DisplaySubtitle);
		}
	}

	private void RefreshAppearance()
	{
		foreach (var root in Roots)
		{
			foreach (var group in root.Groups)
			{
				foreach (var item in group.Items)
				{
					item.ShowTokens = _showTokens;
					item.SyntaxHighlight = _syntaxHighlight;
					item.ApplyAppearance();
				}
			}
		}
	}

	private void NotifyActiveRootChanged()
	{
		OnPropertyChanged(nameof(TargetTitle));
		OnPropertyChanged(nameof(Summary));
		OnPropertyChanged(nameof(ElapsedText));
		OnPropertyChanged(nameof(Groups));
		OnPropertyChanged(nameof(HasGroups));
		OnPropertyChanged(nameof(HasResult));
		RemoveActiveRootCommand?.RaiseCanExecuteChanged();
		ClearCommand?.RaiseCanExecuteChanged();
	}

	private void RaiseSelectionCommands()
	{
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(SelectedGroup));
		OnPropertyChanged(nameof(SelectedRoot));
		CopySelectedCommand?.RaiseCanExecuteChanged();
	}
}
