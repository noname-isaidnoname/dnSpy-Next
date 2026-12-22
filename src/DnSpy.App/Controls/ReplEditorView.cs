using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DnSpy.App.Services;
using DnSpy.Core.Text;

namespace DnSpy.App.Controls;

/// <summary>
/// C# Interactive input editor backed by AvaloniaEdit with Roslyn-ish syntax highlighting via
/// <see cref="HighlightedDocument"/>, line numbers, wrapping, current-line highlight and tab size.
/// </summary>
public sealed class ReplEditorView : UserControl
{
	private const string DefaultFontFamily = "DejaVu Sans Mono, monospace";

	public static readonly StyledProperty<string?> TextProperty =
		AvaloniaProperty.Register<ReplEditorView, string?>(nameof(Text), string.Empty, defaultBindingMode: BindingMode.TwoWay);

	public static new readonly StyledProperty<double> FontSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, double>(nameof(FontSize), 12.5, coerce: (_, v) => double.IsFinite(v) && v >= 4 ? v : 12.5);

	public static readonly StyledProperty<string> EditorFontFamilyProperty =
		AvaloniaProperty.Register<ReplEditorView, string>(nameof(EditorFontFamily), DefaultFontFamily);

	public static readonly StyledProperty<bool> ShowLineNumbersProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ShowLineNumbers), true);

	public static readonly StyledProperty<bool> WordWrapProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(WordWrap), true);

	public static readonly StyledProperty<bool> HighlightCurrentLineProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(HighlightCurrentLine), true);

	public static readonly StyledProperty<int> TabSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, int>(nameof(TabSize), 4, coerce: (_, v) => Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<int> IndentationSizeProperty =
		AvaloniaProperty.Register<ReplEditorView, int>(nameof(IndentationSize), 0, coerce: (_, v) => v <= 0 ? 0 : Math.Clamp(v, 1, 60));

	public static readonly StyledProperty<bool> ConvertTabsToSpacesProperty =
		AvaloniaProperty.Register<ReplEditorView, bool>(nameof(ConvertTabsToSpaces), false);

	private readonly TextEditor _editor;
	private readonly ReplColorizer _colorizer;
	private HighlightedDocument _highlighted;
	private IBrush[] _tokenBrushes = Array.Empty<IBrush>();
	private IBrush _plainBrush = new ImmutableSolidColorBrush(Colors.White);
	private bool _initialized;
	private bool _syncingFromProperty;
	private bool _syncingFromEditor;

	public ReplEditorView()
	{
		var themeUri = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml");
		Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/"))
		{
			Source = themeUri,
		});

		_highlighted = HighlightedDocument.Create(string.Empty, CodeLanguage.CSharp);
		_colorizer = new ReplColorizer(this);
		_editor = new TextEditor
		{
			FontFamily = ParseFontFamily(EditorFontFamily),
			FontSize = FontSize,
			WordWrap = WordWrap,
			ShowLineNumbers = ShowLineNumbers,
			IsReadOnly = false,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Padding = new Thickness(6, 4, 6, 4),
			Options = new TextEditorOptions
			{
				IndentationSize = IndentationSize > 0 ? IndentationSize : TabSize,
				ConvertTabsToSpaces = ConvertTabsToSpaces,
				AllowScrollBelowDocument = true,
				EnableHyperlinks = false,
				HighlightCurrentLine = HighlightCurrentLine,
				ShowSpaces = false,
				ShowTabs = false,
				ShowEndOfLine = false,
			},
		};
		_editor.TextArea.TextView.LineTransformers.Add(_colorizer);
		_editor.Document.TextChanged += OnDocumentTextChanged;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		Content = _editor;
		ApplyTheme();
		_initialized = true;
	}

	/// <summary>The underlying AvaloniaEdit context menu (parent views can supply REPL commands).</summary>
	public ContextMenu? EditorContextMenu
	{
		get => _editor.ContextMenu;
		set => _editor.ContextMenu = value;
	}

	/// <summary>The underlying AvaloniaEdit control (used by tests/automation).</summary>
	public TextEditor InnerEditor => _editor;

	public string? Text
	{
		get => GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	public new double FontSize
	{
		get => GetValue(FontSizeProperty);
		set => SetValue(FontSizeProperty, value);
	}

	public string EditorFontFamily
	{
		get => GetValue(EditorFontFamilyProperty);
		set => SetValue(EditorFontFamilyProperty, value);
	}

	public bool ShowLineNumbers
	{
		get => GetValue(ShowLineNumbersProperty);
		set => SetValue(ShowLineNumbersProperty, value);
	}

	public bool WordWrap
	{
		get => GetValue(WordWrapProperty);
		set => SetValue(WordWrapProperty, value);
	}

	public bool HighlightCurrentLine
	{
		get => GetValue(HighlightCurrentLineProperty);
		set => SetValue(HighlightCurrentLineProperty, value);
	}

	public int TabSize
	{
		get => GetValue(TabSizeProperty);
		set => SetValue(TabSizeProperty, value);
	}

	public int IndentationSize
	{
		get => GetValue(IndentationSizeProperty);
		set => SetValue(IndentationSizeProperty, value);
	}

	public bool ConvertTabsToSpaces
	{
		get => GetValue(ConvertTabsToSpacesProperty);
		set => SetValue(ConvertTabsToSpacesProperty, value);
	}

	public bool IsReadOnly
	{
		get => _editor.IsReadOnly;
		set => _editor.IsReadOnly = value;
	}

	public event EventHandler? TextModified;

	public void FocusEditor() => _editor.TextArea.Focus();

	public void SelectAll() => _editor.SelectAll();

	public string GetSelectionText() => _editor.SelectedText ?? "";

	public void Copy() => _editor.Copy();

	public void Cut() => _editor.Cut();

	public void Paste() => _editor.Paste();

	public void ClearText()
	{
		if (!string.IsNullOrEmpty(_editor.Text))
			_editor.Document.Text = string.Empty;
		_editor.CaretOffset = 0;
	}

	public void InsertText(string text)
	{
		if (string.IsNullOrEmpty(text))
			return;
		var doc = _editor.Document;
		int offset = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
		int selectionLength = _editor.SelectionLength;
		doc.Replace(offset, selectionLength, text);
		_editor.CaretOffset = offset + text.Length;
	}

	public void SetCaretToEnd()
	{
		_editor.CaretOffset = _editor.Document?.TextLength ?? 0;
		_editor.ScrollToEnd();
	}

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
		{
			// Enter/Ctrl+Enter are routed by the owning REPL panel; leaving the editor's newline
			// insertion out of the way avoids a duplicate newline before the submit handler runs.
			if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers == KeyModifiers.None)
				e.Handled = true;
		}
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (!_initialized)
			return;
		if (change.Property == TextProperty)
		{
			if (!_syncingFromEditor)
				ApplyPropertyText(change.GetNewValue<string?>());
		}
		else if (change.Property == FontSizeProperty)
		{
			_editor.FontSize = change.GetNewValue<double>();
		}
		else if (change.Property == EditorFontFamilyProperty)
		{
			_editor.FontFamily = ParseFontFamily(change.GetNewValue<string>());
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == ShowLineNumbersProperty)
		{
			_editor.ShowLineNumbers = change.GetNewValue<bool>();
		}
		else if (change.Property == WordWrapProperty)
		{
			_editor.WordWrap = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == HighlightCurrentLineProperty)
		{
			if (_editor.Options is { } options)
				options.HighlightCurrentLine = change.GetNewValue<bool>();
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == TabSizeProperty)
		{
			if (_editor.Options is { } options && IndentationSize <= 0)
				options.IndentationSize = Math.Clamp(change.GetNewValue<int>(), 1, 60);
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == IndentationSizeProperty)
		{
			if (_editor.Options is { } options)
				options.IndentationSize = Math.Clamp(change.GetNewValue<int>() > 0 ? change.GetNewValue<int>() : TabSize, 1, 60);
			_editor.TextArea?.TextView?.Redraw();
		}
		else if (change.Property == ConvertTabsToSpacesProperty)
		{
			if (_editor.Options is { } options)
				options.ConvertTabsToSpaces = change.GetNewValue<bool>();
		}
	}

	private static FontFamily ParseFontFamily(string? value)
	{
		var text = string.IsNullOrWhiteSpace(value) ? DefaultFontFamily : value.Trim();
		try
		{
			return new FontFamily(text);
		}
		catch
		{
			return new FontFamily(DefaultFontFamily);
		}
	}

	private void ApplyPropertyText(string? value)
	{
		string newText = value ?? string.Empty;
		if (string.Equals(_editor.Text, newText, StringComparison.Ordinal))
			return;
		_syncingFromProperty = true;
		try
		{
			var doc = _editor.Document;
			int caret = Math.Clamp(_editor.CaretOffset, 0, doc.TextLength);
			doc.BeginUpdate();
			try
			{
				doc.Replace(0, doc.TextLength, newText);
			}
			finally
			{
				doc.EndUpdate();
			}
			_editor.CaretOffset = Math.Clamp(caret, 0, doc.TextLength);
		}
		finally
		{
			_syncingFromProperty = false;
		}
		RebuildHighlight();
	}

	private void OnDocumentTextChanged(object? sender, EventArgs e)
	{
		if (!_initialized || _syncingFromProperty)
			return;
		string text = _editor.Text ?? string.Empty;
		if (!string.Equals(Text, text, StringComparison.Ordinal))
		{
			_syncingFromEditor = true;
			try
			{
				SetCurrentValue(TextProperty, text);
			}
			finally
			{
				_syncingFromEditor = false;
			}
		}
		RebuildHighlight();
		TextModified?.Invoke(this, EventArgs.Empty);
	}

	private void RebuildHighlight()
	{
		_highlighted = HighlightedDocument.Create(_editor.Document?.Text ?? string.Empty, CodeLanguage.CSharp);
		_editor.TextArea?.TextView?.Redraw();
	}

	private void ApplyTheme()
	{
		var palette = ThemeManager.Current;
		var count = Enum.GetValues<CodeTokenKind>().Length;
		var brushes = new IBrush[count];
		for (int i = 0; i < count; i++)
			brushes[i] = new ImmutableSolidColorBrush(palette.ColorFor((CodeTokenKind)i));
		_tokenBrushes = brushes;
		_plainBrush = new ImmutableSolidColorBrush(palette.SyntaxPlain);
		_editor.TextArea?.TextView?.Redraw();
	}

	private void OnThemeManagerChanged(object? sender, EventArgs e) => ApplyTheme();

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ThemeManager.Changed -= OnThemeManagerChanged;
		ThemeManager.Changed += OnThemeManagerChanged;
		ApplyTheme();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		ThemeManager.Changed -= OnThemeManagerChanged;
		base.OnDetachedFromVisualTree(e);
	}

	private sealed class ReplColorizer : DocumentColorizingTransformer
	{
		private readonly ReplEditorView _owner;

		public ReplColorizer(ReplEditorView owner) => _owner = owner;

		protected override void ColorizeLine(DocumentLine line)
		{
			int lineLength = line.Length;
			if (lineLength <= 0)
				return;
			int index = line.LineNumber - 1;
			var highlighted = _owner._highlighted;
			if (index < 0 || index >= highlighted.HighlightedLines.Count)
				return;
			var highlightedLine = highlighted.HighlightedLines[index];
			if (highlightedLine is null || highlightedLine.Text.Length != lineLength)
				return;
			var spans = highlightedLine.Spans;
			if (spans is null || spans.Count == 0)
				return;

			int lineStart = line.Offset;
			int walked = 0;
			for (int i = 0; i < spans.Count; i++)
			{
				var span = spans[i];
				int start = Math.Clamp(span.Start, 0, lineLength);
				int end = Math.Clamp(span.Start + span.Length, start, lineLength);
				if (end <= start)
					continue;
				if (start > walked)
					ApplyPlain(lineStart + walked, lineStart + start);
				var brush = BrushFor(span.Kind);
				ChangeLinePart(lineStart + start, lineStart + end, element => element.TextRunProperties.SetForegroundBrush(brush));
				walked = end;
			}
			if (walked < lineLength)
				ApplyPlain(lineStart + walked, lineStart + lineLength);
		}

		private void ApplyPlain(int startOffset, int endOffset)
		{
			if (endOffset <= startOffset)
				return;
			var brush = _owner._plainBrush;
			ChangeLinePart(startOffset, endOffset, element => element.TextRunProperties.SetForegroundBrush(brush));
		}

		private IBrush BrushFor(CodeTokenKind kind)
		{
			int index = (int)kind;
			if (index >= 0 && index < _owner._tokenBrushes.Length && _owner._tokenBrushes[index] is { } brush)
				return brush;
			return _owner._plainBrush;
		}
	}
}
