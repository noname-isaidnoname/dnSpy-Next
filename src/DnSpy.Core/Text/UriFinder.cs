using System.Text.RegularExpressions;

namespace DnSpy.Core.Text;

/// <summary>A URI found on a line of text (0-based start/length).</summary>
public readonly record struct UriSpan(int Start, int Length, string Text);

/// <summary>
/// Finds http/https/ftp URIs in text (ported from dnSpy's UriFinder, GPLv3). Trailing
/// sentence punctuation is trimmed and closing brackets/quotes are excluded when the URI is wrapped.
/// </summary>
public struct UriFinder
{
	private readonly string _line;
	private int _lineIndex;

	public UriFinder(string line)
	{
		_line = line ?? throw new ArgumentNullException(nameof(line));
		_lineIndex = 0;
	}

	public UriSpan? GetNext()
	{
		for (;;)
		{
			if (_lineIndex >= _line.Length)
				return null;
			var match = UriRegex.Match(_line, _lineIndex);
			if (!match.Success)
			{
				_lineIndex = _line.Length;
				return null;
			}
			int index = match.Index;
			int length = match.Length;
			// Ignore periods at the end, could be end of sentence.
			while (length > 0)
			{
				char c = _line[index + length - 1];
				if (c == '.' || c == ';')
					length--;
				else
					break;
			}
			// Allow URIs inside brackets without including the closing bracket, e.g.
			// "If not, see <http://www.gnu.org/licenses/>."
			if (index > 0 && length > 1)
			{
				char closing = GetClosingBracket(_line[index - 1]);
				int closingIndex = GetIndexOf(closing, index, length);
				if (closingIndex > index)
					length = closingIndex - index;
			}
			if (length <= 0)
			{
				_lineIndex++;
				continue;
			}
			var result = new UriSpan(index, length, _line.Substring(index, length));
			_lineIndex = index + length;
			return result;
		}
	}

	private int GetIndexOf(char c, int index, int length)
	{
		if (c == '\0')
			return -1;
		for (int i = index + length - 1; i >= index; i--)
		{
			if (_line[i] == c)
				return i;
		}
		return -1;
	}

	private static char GetClosingBracket(char c) => c switch
	{
		'(' => ')',
		'<' => '>',
		'{' => '}',
		'[' => ']',
		'"' => '"',
		_ => '\0',
	};

	/// <summary>Returns all URIs in a line.</summary>
	public static List<UriSpan> FindAll(string? line)
	{
		var result = new List<UriSpan>();
		if (string.IsNullOrEmpty(line))
			return result;
		var finder = new UriFinder(line);
		while (finder.GetNext() is { } span)
			result.Add(span);
		return result;
	}

	// Slightly modified from https://gist.github.com/dperini/729294 (baseline dnSpy regex).
	private static readonly Regex UriRegex = new(
		"(?:(?:https?|ftp)://)" +
		"(?:\\S+(?::\\S*)?@)?" +
		"(?:" +
			"(?:\\d{1,3}(?:\\.\\d{1,3}){3})" +
		"|" +
			"(?:(?:[a-z\\u00a1-\\uffff0-9]-*)*[a-z\\u00a1-\\uffff0-9]+)" +
			"(?:\\.(?:[a-z\\u00a1-\\uffff0-9]-*)*[a-z\\u00a1-\\uffff0-9]+)*" +
			"(?:\\.(?:[a-z\\u00a1-\\uffff]{2,}))" +
			"\\.?" +
		")" +
		"(?::\\d{2,5})?" +
		"(?:[/?#][^\\s}>\\]\"]*)?",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
