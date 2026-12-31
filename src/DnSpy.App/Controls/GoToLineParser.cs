using System.Globalization;
using System.Text.RegularExpressions;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>Result of parsing a "Go to line" input such as <c>40</c>, <c>40,5</c> or <c>,5</c>.</summary>
public readonly record struct GoToLineParseResult(bool Success, int Line, int? Column, string Error)
{
	public static GoToLineParseResult Invalid(string error) => new(false, 0, null, error);
}

/// <summary>
/// Baseline dnSpy-style line/column parser. Line and column numbers are 1-based; a leading comma
/// addresses a column on the current line.
/// </summary>
public static class GoToLineParser
{
	private static readonly Regex RowAndOptionalColumn = new(@"^\s*(\d+)\s*(?:,\s*(\d+))?\s*$", RegexOptions.CultureInvariant);
	private static readonly Regex ColumnOnly = new(@"^\s*,\s*(\d+)\s*$", RegexOptions.CultureInvariant);

	public static string EmptyInputMessage => Localization.T("Enter a line number");

	public static string InvalidLineMessage(string input) => string.Format(Localization.T("Invalid line: {0}"), input);

	public static GoToLineParseResult Parse(string? text, int currentLine, int lineCount)
	{
		string input = text ?? string.Empty;
		if (string.IsNullOrWhiteSpace(input))
			return GoToLineParseResult.Invalid(EmptyInputMessage);
		if (lineCount <= 0)
			return GoToLineParseResult.Invalid(InvalidLineMessage(input.Trim()));

		string trimmed = input.Trim();
		var rowMatch = RowAndOptionalColumn.Match(input);
		if (rowMatch.Success) {
			if (!TryParsePositive(rowMatch.Groups[1].Value, out int line) || line > lineCount)
				return GoToLineParseResult.Invalid(InvalidLineMessage(trimmed));
			int? column = null;
			if (rowMatch.Groups[2].Success) {
				if (!TryParsePositive(rowMatch.Groups[2].Value, out int col))
					return GoToLineParseResult.Invalid(InvalidLineMessage(trimmed));
				column = col;
			}
			return new GoToLineParseResult(true, line, column, string.Empty);
		}

		var colMatch = ColumnOnly.Match(input);
		if (colMatch.Success) {
			int line = Math.Clamp(currentLine, 1, lineCount);
			if (!TryParsePositive(colMatch.Groups[1].Value, out int col))
				return GoToLineParseResult.Invalid(InvalidLineMessage(trimmed));
			return new GoToLineParseResult(true, line, col, string.Empty);
		}

		return GoToLineParseResult.Invalid(InvalidLineMessage(trimmed));
	}

	private static bool TryParsePositive(string text, out int value)
	{
		if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
			return false;
		return value > 0;
	}
}
