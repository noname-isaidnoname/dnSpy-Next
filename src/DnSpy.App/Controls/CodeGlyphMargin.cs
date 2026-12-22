namespace DnSpy.App.Controls;

/// <summary>Visual kind of a marker rendered in the <see cref="CodeView"/> glyph margin.</summary>
public enum CodeGlyphKind
{
	/// <summary>Enabled source breakpoint (red circle; advanced variant when it has options).</summary>
	BreakpointEnabled,
	/// <summary>Enabled breakpoint with condition/hit count/filter/log options.</summary>
	AdvancedBreakpointEnabled,
	/// <summary>Disabled source breakpoint (grey/hollow circle).</summary>
	BreakpointDisabled,
	/// <summary>Disabled breakpoint with options.</summary>
	AdvancedBreakpointDisabled,
	/// <summary>Enabled tracepoint (red arrow/diamond).</summary>
	TracepointEnabled,
	/// <summary>Enabled tracepoint with condition/hit count/filter options.</summary>
	AdvancedTracepointEnabled,
	/// <summary>Disabled tracepoint.</summary>
	TracepointDisabled,
	/// <summary>Disabled tracepoint with options.</summary>
	AdvancedTracepointDisabled,
	/// <summary>Breakpoint could not be bound / warning state.</summary>
	BreakpointWarning,
	/// <summary>Breakpoint warning with options.</summary>
	AdvancedBreakpointWarning,
	/// <summary>Breakpoint binding error.</summary>
	BreakpointError,
	/// <summary>Breakpoint error with options.</summary>
	AdvancedBreakpointError,
	/// <summary>Tracepoint warning/error.</summary>
	TracepointWarning,
	/// <summary>Tracepoint error.</summary>
	TracepointError,
	/// <summary>Enabled user bookmark (distinct ribbon marker).</summary>
	BookmarkEnabled,
	/// <summary>Disabled user bookmark.</summary>
	BookmarkDisabled,
}

/// <summary>One glyph margin marker on a 1-based logical document line.</summary>
/// <param name="Line">1-based logical document line.</param>
/// <param name="Kind">Marker image kind.</param>
/// <param name="ToolTip">Tooltip text shown when hovering the marker.</param>
/// <param name="Tag">Optional payload (for example a breakpoint snapshot).</param>
public sealed record CodeGlyphMarker(int Line, CodeGlyphKind Kind, string ToolTip, object? Tag = null);

/// <summary>Event args for glyph margin click/double-click notifications.</summary>
public sealed class CodeGlyphClickEventArgs : EventArgs
{
	public CodeGlyphClickEventArgs(int line, int column, bool isDoubleClick, bool isRightButton, CodeGlyphMarker? marker)
	{
		Line = line;
		Column = column;
		IsDoubleClick = isDoubleClick;
		IsRightButton = isRightButton;
		Marker = marker;
	}

	/// <summary>1-based logical document line under the pointer.</summary>
	public int Line { get; }
	/// <summary>0-based logical column (always 0 for glyph margin hits).</summary>
	public int Column { get; }
	public bool IsDoubleClick { get; }
	public bool IsRightButton { get; }
	public CodeGlyphMarker? Marker { get; }
}

/// <summary>Single-line tooltip text marked with a glyph line for hot paths.</summary>
public sealed record CodeGlyphHoverInfo(int Line, CodeGlyphMarker Marker);


/// <summary>Action requested from the glyph hover popup buttons.</summary>
public enum CodeGlyphAction
{
	Delete,
	Enable,
	Disable,
	EditSettings,
	Tracepoint,
}

/// <summary>Event args for glyph hover popup button actions.</summary>
public sealed class CodeGlyphActionEventArgs : EventArgs
{
	public CodeGlyphActionEventArgs(int line, CodeGlyphMarker? marker, CodeGlyphAction action)
	{
		Line = line;
		Marker = marker;
		Action = action;
	}

	public int Line { get; }
	public CodeGlyphMarker? Marker { get; }
	public CodeGlyphAction Action { get; }
}
