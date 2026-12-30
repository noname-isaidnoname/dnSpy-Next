using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Threading;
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
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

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
	private DispatcherTimer? _semanticTimer;
	private IReadOnlyList<HighlightedSpan>[]? _semanticSpans;
	private int _semanticGeneration;
	private string? _pendingSemanticText;

	public bool SemanticHighlightingEnabled { get; set; } = true;
	public bool IsSemanticHighlightPending => _semanticTimer?.IsEnabled == true;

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

	public void SelectCurrentWord()
	{
		var doc = _editor.Document;
		if (doc is null)
			return;
		string text = doc.Text;
		int pos = Math.Clamp(_editor.CaretOffset, 0, text.Length);
		static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
		if (pos < text.Length && !IsWordChar(text[pos]) && pos > 0 && IsWordChar(text[pos - 1]))
			pos--;
		if (pos >= text.Length || !IsWordChar(text[pos]))
			return;
		int start = pos;
		while (start > 0 && IsWordChar(text[start - 1])) start--;
		int end = pos;
		while (end < text.Length && IsWordChar(text[end])) end++;
		_editor.Select(start, end - start);
		_editor.CaretOffset = end;
	}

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
		ScheduleSemanticHighlight();
	}

	private void ScheduleSemanticHighlight()
	{
		if (!SemanticHighlightingEnabled)
		{
			_semanticSpans = null;
			return;
		}
		var text = _editor.Document?.Text ?? string.Empty;
		_pendingSemanticText = text;
		_semanticGeneration++;
		var generation = _semanticGeneration;
		if (_semanticTimer is null)
		{
			_semanticTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
			_semanticTimer.Tick += async (_, _) =>
			{
				_semanticTimer!.Stop();
				var pending = _pendingSemanticText ?? "";
				var gen = _semanticGeneration;
				IReadOnlyList<HighlightedSpan>[]? spans = null;
				try
				{
					spans = await Task.Run(() => ClassifySemantic(pending)).ConfigureAwait(true);
				}
				catch
				{
					spans = null;
				}
				if (gen != _semanticGeneration)
					return;
				_semanticSpans = spans;
				_editor.TextArea?.TextView?.Redraw();
			};
		}
		_semanticTimer.Stop();
		_semanticTimer.Start();
		_ = generation;
	}

	private static IReadOnlyList<HighlightedSpan>[] ClassifySemantic(string text)
	{
		var lineStarts = new List<int> { 0 };
		for (int i = 0; i < text.Length; i++)
			if (text[i] == '\n') lineStarts.Add(i + 1);
		var lineCount = lineStarts.Count;
		var spans = new List<HighlightedSpan>[lineCount];
		for (int i = 0; i < lineCount; i++)
			spans[i] = new List<HighlightedSpan>();
		int LineOf(int pos)
		{
			int lo = 0, hi = lineStarts.Count - 1;
			while (lo < hi)
			{
				int mid = (lo + hi + 1) / 2;
				if (lineStarts[mid] <= pos) lo = mid;
				else hi = mid - 1;
			}
			return lo;
		}
		void AddSpan(int start, int length, CodeTokenKind kind)
		{
			if (length <= 0)
				return;
			int pos = start;
			int end = start + length;
			while (pos < end)
			{
				int line = LineOf(pos);
				int lineStart = lineStarts[line];
				int lineEnd = line + 1 < lineStarts.Count ? lineStarts[line + 1] : text.Length;
				int segmentEnd = Math.Min(end, lineEnd);
				int col = pos - lineStart;
				int len = segmentEnd - pos;
				if (len > 0)
				{
					// lines include the trailing newline in lineStarts; strip CR/LF from column mask
					var lineText = segmentEnd > lineStart ? text.Substring(lineStart, Math.Min(lineEnd - lineStart, text.Length - lineStart)) : "";
					var trimmedLen = lineText.Length;
					if (trimmedLen > 0 && lineText[^1] == '\n') trimmedLen--;
					if (trimmedLen > 0 && trimmedLen - 1 >= 0 && lineText[trimmedLen - 1] == '\r' && trimmedLen > col) trimmedLen--;
					if (col < trimmedLen)
						spans[line].Add(new HighlightedSpan(kind, col, Math.Min(len, trimmedLen - col)));
				}
				pos = segmentEnd;
			}
		}
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script));
			var root = tree.GetRoot();
			foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
			{
				var tk = trivia.Kind();
				if (tk is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia)
					AddSpan(trivia.SpanStart, trivia.Span.Length, CodeTokenKind.Comment);
				else if (tk is SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia || tk == SyntaxKind.None)
					continue;
				else if (trivia.IsDirective)
					AddSpan(trivia.SpanStart, trivia.Span.Length, CodeTokenKind.Preprocessor);
			}
			foreach (var token in root.DescendantTokens())
			{
				if (token.IsKind(SyntaxKind.EndOfFileToken))
					continue;
				CodeTokenKind? kind = null;
				switch (token.Kind())
				{
					case SyntaxKind.StringLiteralToken:
					case SyntaxKind.CharacterLiteralToken when false:
					case SyntaxKind.InterpolatedStringTextToken:
					case SyntaxKind.SingleLineRawStringLiteralToken:
					case SyntaxKind.MultiLineRawStringLiteralToken:
					case SyntaxKind.Utf8StringLiteralToken:
						kind = CodeTokenKind.String;
						break;
					case SyntaxKind.CharacterLiteralToken:
						kind = CodeTokenKind.Character;
						break;
					case SyntaxKind.NumericLiteralToken:
						kind = CodeTokenKind.Number;
						break;
					case SyntaxKind.IdentifierToken:
					{
						var parent = token.Parent;
						if (parent is InvocationExpressionSyntax inv && inv.Expression.Span == token.Span)
							kind = CodeTokenKind.MethodName;
						else if (parent is VariableDeclaratorSyntax vd && vd.Identifier.Span == token.Span)
							kind = CodeTokenKind.Local;
						else if (parent is ParameterSyntax ps && ps.Identifier.Span == token.Span)
							kind = CodeTokenKind.Local;
						else if (parent is TypeSyntax)
							kind = CodeTokenKind.TypeName;
						else if (parent is ObjectCreationExpressionSyntax oc && oc.Type.Span == token.Span)
							kind = CodeTokenKind.TypeName;
						else if (parent is MemberAccessExpressionSyntax ma && ma.Name.Span == token.Span)
							kind = CodeTokenKind.PropertyName;
						else if (token.ValueText.Length > 0 && char.IsUpper(token.ValueText[0]))
							kind = CodeTokenKind.TypeName;
						else
							kind = CodeTokenKind.Plain;
						break;
					}
					default:
						if (token.IsKeyword())
							kind = CodeTokenKind.Keyword;
						else if (SyntaxFacts.IsAnyUnaryExpression(token.Kind()) || SyntaxFacts.IsBinaryExpression(token.Kind()) || token.IsKind(SyntaxKind.EqualsToken))
							kind = CodeTokenKind.Operator;
						else if (token.Span.Length == 1 && !char.IsLetterOrDigit(token.ValueText.Length > 0 ? token.ValueText[0] : ' '))
							kind = CodeTokenKind.Punctuation;
						break;
				}
				if (kind is { } k && k != CodeTokenKind.Plain)
					AddSpan(token.SpanStart, token.Span.Length, k);
			}
		}
		catch
		{
			// lexical fallback remains in use when semantic classification fails
			return null!;
		}
		return spans.Select(l => (IReadOnlyList<HighlightedSpan>)l.OrderBy(s => s.Start).ToArray()).ToArray();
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
			IReadOnlyList<HighlightedSpan>? spans = null;
			var semantic = _owner._semanticSpans;
			if (semantic is not null && index >= 0 && index < semantic.Length)
				spans = semantic[index];
			if (spans is null || spans.Count == 0)
			{
				var highlighted = _owner._highlighted;
				if (index < 0 || index >= highlighted.HighlightedLines.Count)
					return;
				var highlightedLine = highlighted.HighlightedLines[index];
				if (highlightedLine is null || highlightedLine.Text.Length != lineLength)
					return;
				spans = highlightedLine.Spans;
				if (spans is null || spans.Count == 0)
					return;
			}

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
