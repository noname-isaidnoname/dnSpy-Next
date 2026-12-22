using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using DnSpy.App.Controls;

namespace DnSpy.App.Controls;

/// <summary>Event args for editable glyph margin hover changes.</summary>
public sealed class EditableGlyphHoverEventArgs : EventArgs
{
	public EditableGlyphHoverEventArgs(CodeGlyphMarker? marker, Point position)
	{
		Marker = marker;
		Position = position;
	}

	public CodeGlyphMarker? Marker { get; }
	public Point Position { get; }
}

/// <summary>
/// AvaloniaEdit left margin rendering the shared <see cref="CodeGlyphMarker"/> model used by the
/// read-only <see cref="CodeView"/> (breakpoints, tracepoints, warning/error markers, bookmarks and
/// the current-statement arrow).
/// </summary>
public sealed class EditableGlyphMargin : AbstractMargin
{
	private const double MarginWidth = 20;
	private IReadOnlyList<CodeGlyphMarker> _markers = Array.Empty<CodeGlyphMarker>();
	private int? _currentStatementLine;
	private readonly List<(int Line, double Top, double Bottom, CodeGlyphMarker Marker)> _hit = new();
	private CodeGlyphMarker? _hoveredMarker;
	private CodeGlyphMarker? _pressedMarker;

	public event EventHandler<CodeGlyphClickEventArgs>? GlyphClicked;
	public event EventHandler<CodeGlyphClickEventArgs>? GlyphDoubleClicked;
	public event EventHandler<EditableGlyphHoverEventArgs>? HoverChanged;

	public IReadOnlyList<CodeGlyphMarker> Markers
	{
		get => _markers;
		set
		{
			_markers = value ?? Array.Empty<CodeGlyphMarker>();
			InvalidateVisual();
		}
	}

	public int? CurrentStatementLine
	{
		get => _currentStatementLine;
		set
		{
			if (_currentStatementLine == value)
				return;
			_currentStatementLine = value;
			InvalidateVisual();
		}
	}

	public EditableGlyphMargin()
	{
		AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
		AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
		AddHandler(PointerExitedEvent, OnPointerExited, RoutingStrategies.Tunnel);
	}

	protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
	{
		if (oldTextView is not null)
		{
			oldTextView.ScrollOffsetChanged -= OnTextViewChangedInvalidate;
			oldTextView.VisualLinesChanged -= OnTextViewChangedInvalidate;
		}
		if (newTextView is not null)
		{
			newTextView.ScrollOffsetChanged += OnTextViewChangedInvalidate;
			newTextView.VisualLinesChanged += OnTextViewChangedInvalidate;
		}
		base.OnTextViewChanged(oldTextView, newTextView);
		InvalidateVisual();
	}

	private void OnTextViewChangedInvalidate(object? sender, EventArgs e) => InvalidateVisual();

	protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

	private static IBrush BrushFor(CodeGlyphKind kind) => kind switch
	{
		CodeGlyphKind.BreakpointEnabled or CodeGlyphKind.AdvancedBreakpointEnabled => new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x14, 0x00)),
		CodeGlyphKind.TracepointEnabled or CodeGlyphKind.AdvancedTracepointEnabled => new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x14, 0x00)),
		CodeGlyphKind.BreakpointDisabled or CodeGlyphKind.AdvancedBreakpointDisabled => new ImmutableSolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
		CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled => new ImmutableSolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
		CodeGlyphKind.BreakpointWarning or CodeGlyphKind.AdvancedBreakpointWarning or CodeGlyphKind.TracepointWarning => new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x00)),
		CodeGlyphKind.BreakpointError or CodeGlyphKind.AdvancedBreakpointError or CodeGlyphKind.TracepointError => new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x40, 0x40)),
		CodeGlyphKind.BookmarkEnabled => new ImmutableSolidColorBrush(Color.FromRgb(0x33, 0x99, 0xFF)),
		CodeGlyphKind.BookmarkDisabled => new ImmutableSolidColorBrush(Color.FromRgb(0x70, 0x80, 0x9A)),
		_ => Brushes.Red,
	};

	private static bool IsTracepoint(CodeGlyphKind kind) => kind is
		CodeGlyphKind.TracepointEnabled or CodeGlyphKind.AdvancedTracepointEnabled or
		CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled or
		CodeGlyphKind.TracepointWarning or CodeGlyphKind.TracepointError;

	private static bool IsDisabled(CodeGlyphKind kind) => kind is
		CodeGlyphKind.BreakpointDisabled or CodeGlyphKind.AdvancedBreakpointDisabled or
		CodeGlyphKind.TracepointDisabled or CodeGlyphKind.AdvancedTracepointDisabled or
		CodeGlyphKind.BookmarkDisabled;

	public override void Render(DrawingContext context)
	{
		base.Render(context);
		_hit.Clear();
		var textView = TextView;
		if (textView is null)
			return;
		try
		{
			if (!textView.VisualLinesValid)
				return;
			double scrollY = textView.ScrollOffset.Y;
			double lineHeight = textView.DefaultLineHeight > 0 ? textView.DefaultLineHeight : 18;
			var lineTops = new Dictionary<int, (double Top, double Height)>();
			foreach (var visualLine in textView.VisualLines)
			{
				int lineNumber = visualLine.FirstDocumentLine.LineNumber;
				double top = visualLine.VisualTop - scrollY;
				lineTops[lineNumber] = (top, lineHeight);
			}
			if (_currentStatementLine is int current && lineTops.TryGetValue(current, out var currentPos))
			{
				var arrowBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00));
				var geometry = new StreamGeometry();
				using (var gctx = geometry.Open())
				{
					double y = currentPos.Top + currentPos.Height / 2;
					double x = 3;
					double size = 5;
					gctx.BeginFigure(new Point(x, y - size), true);
					gctx.LineTo(new Point(x + size + 3, y));
					gctx.LineTo(new Point(x, y + size));
					gctx.EndFigure(true);
				}
				context.DrawGeometry(arrowBrush, null, geometry);
			}
			foreach (var marker in _markers)
			{
				if (!lineTops.TryGetValue(marker.Line, out var pos))
					continue;
				double centerY = pos.Top + pos.Height / 2;
				double centerX = MarginWidth / 2;
				double radius = Math.Min(5.5, Math.Max(3, pos.Height / 4));
				var brush = BrushFor(marker.Kind);
				if (IsTracepoint(marker.Kind))
				{
					var geometry = new StreamGeometry();
					using (var gctx = geometry.Open())
					{
						gctx.BeginFigure(new Point(centerX, centerY - radius), true);
						gctx.LineTo(new Point(centerX + radius, centerY + radius));
						gctx.LineTo(new Point(centerX - radius, centerY + radius));
						gctx.EndFigure(true);
					}
					if (IsDisabled(marker.Kind))
						context.DrawGeometry(null, new Pen(brush, 1.5), geometry);
					else
						context.DrawGeometry(brush, null, geometry);
				}
				else if (marker.Kind is CodeGlyphKind.BookmarkEnabled or CodeGlyphKind.BookmarkDisabled)
				{
					var rect = new Rect(centerX - 2.5, pos.Top + 2, 5, Math.Max(6, pos.Height - 4));
					context.DrawRectangle(brush, null, rect);
				}
				else
				{
					if (IsDisabled(marker.Kind))
						context.DrawEllipse(null, new Pen(brush, 1.5), new Point(centerX, centerY), radius - 1, radius - 1);
					else
						context.DrawEllipse(brush, null, new Point(centerX, centerY), radius - 1, radius - 1);
				}
				_hit.Add((marker.Line, pos.Top, pos.Top + pos.Height, marker));
			}
		}
		catch
		{
			// Visual lines may be invalid while measuring; the next invalidation redraws.
		}
	}

	private bool TryHit(Point point, out CodeGlyphMarker? marker, out int line)
	{
		foreach (var entry in _hit)
		{
			if (point.Y >= entry.Top && point.Y < entry.Bottom)
			{
				marker = entry.Marker;
				line = entry.Line;
				return true;
			}
		}
		// If OnRender has not run yet, compute from visual lines on demand.
		var textView = TextView;
		if (textView is not null)
		{
			try
			{
				if (!textView.VisualLinesValid)
					textView.EnsureVisualLines();
				double scrollY = textView.ScrollOffset.Y;
				double lineHeight = textView.DefaultLineHeight > 0 ? textView.DefaultLineHeight : 18;
				foreach (var visualLine in textView.VisualLines)
				{
					double top = visualLine.VisualTop - scrollY;
					if (point.Y >= top && point.Y < top + lineHeight)
					{
						int lineNumber = visualLine.FirstDocumentLine.LineNumber;
						marker = _markers.FirstOrDefault(m => m.Line == lineNumber);
						line = lineNumber;
						return marker is not null;
					}
				}
			}
			catch
			{
			}
		}
		marker = null;
		line = 0;
		return false;
	}

	private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (!TryHit(e.GetPosition(this), out var marker, out int line))
		{
			// Empty margin click still toggles a breakpoint on the line under the pointer.
			var textView = TextView;
			if (textView is not null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
			{
				try
				{
					if (!textView.VisualLinesValid)
						textView.EnsureVisualLines();
					double scrollY = textView.ScrollOffset.Y;
					double lineHeight = textView.DefaultLineHeight > 0 ? textView.DefaultLineHeight : 18;
					double y = e.GetPosition(this).Y;
					foreach (var visualLine in textView.VisualLines)
					{
						double top = visualLine.VisualTop - scrollY;
						if (y >= top && y < top + lineHeight)
						{
							line = visualLine.FirstDocumentLine.LineNumber;
							break;
						}
					}
				}
				catch
				{
				}
			}
			if (line <= 0)
				return;
		}
		var args = new CodeGlyphClickEventArgs(line, 0, e.ClickCount >= 2, false, marker);
		_pressedMarker = marker;
		if (e.ClickCount >= 2)
			GlyphDoubleClicked?.Invoke(this, args);
		else
			GlyphClicked?.Invoke(this, args);
		e.Handled = true;
	}

	private void OnPointerMoved(object? sender, PointerEventArgs e)
	{
		if (TryHit(e.GetPosition(this), out var marker, out _))
		{
			if (!ReferenceEquals(_hoveredMarker, marker))
			{
				_hoveredMarker = marker;
				HoverChanged?.Invoke(this, new EditableGlyphHoverEventArgs(marker, e.GetPosition(this)));
			}
		}
		else if (_hoveredMarker is not null)
		{
			_hoveredMarker = null;
			HoverChanged?.Invoke(this, new EditableGlyphHoverEventArgs(null, e.GetPosition(this)));
		}
	}

	private void OnPointerExited(object? sender, PointerEventArgs e)
	{
		if (_hoveredMarker is not null)
		{
			_hoveredMarker = null;
			HoverChanged?.Invoke(this, new EditableGlyphHoverEventArgs(null, e.GetPosition(this)));
		}
	}
}
