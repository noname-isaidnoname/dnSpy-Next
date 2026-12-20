namespace DnSpy.App.Controls;

/// <summary>
/// Lightweight C# lexical scanner used by the editable code view to detect whether a caret is in
/// a comment or literal. Handles line/block comments, regular/verbatim/interpolated strings, raw
/// string literals (arbitrary quote counts with optional '$' prefixes) and character literals.
/// Interpolation holes are tracked so code inside <c>{...}</c> is treated as code.
/// </summary>
internal static class CSharpLexicalScanner
{
	public static bool IsInLiteralOrComment(string? text, int caretOffset)
	{
		if (string.IsNullOrEmpty(text))
			return false;
		int limit = Math.Clamp(caretOffset, 0, text.Length);
		return ScanTo(text!, limit).IsLiteralOrComment;
	}

	public static bool IsIdentifierAt(string? text, int offset, out int start, out int end)
	{
		start = 0;
		end = 0;
		if (string.IsNullOrEmpty(text))
			return false;
		offset = Math.Clamp(offset, 0, text!.Length);
		int pos = offset;
		if (pos >= text.Length || !IsIdentifierPart(text[pos]))
		{
			if (pos > 0 && IsIdentifierPart(text[pos - 1]))
				pos--;
			else
				return false;
		}
		start = pos;
		while (start > 0 && IsIdentifierPart(text[start - 1]))
			start--;
		if (start > 0 && text[start - 1] == '@')
			start--;
		end = pos;
		while (end < text.Length && IsIdentifierPart(text[end]))
			end++;
		return end > start;
	}

	private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

	private readonly record struct ScanState(bool IsLiteralOrComment, bool InInterpolationHole);

	private enum Mode
	{
		Code,
		LineComment,
		BlockComment,
		RegularString,
		VerbatimString,
		CharLiteral,
		RawString,
	}

	private sealed class Frame
	{
		public Mode Mode;
		public bool Escaped;
		public bool Interpolated;
		public int RawQuoteCount;
		public int RawDollarCount;
		public bool InHole;
		public int HoleBraceDepth;
	}

	private static ScanState ScanTo(string text, int limit)
	{
		var stack = new Stack<Frame>();
		stack.Push(new Frame { Mode = Mode.Code });
		int i = 0;
		while (i < limit && i < text.Length)
		{
			char c = text[i];
			var top = stack.Peek();
			switch (top.Mode)
			{
				case Mode.LineComment:
					if (c == '\n' || c == '\r')
						stack.Pop();
					i++;
					continue;

				case Mode.BlockComment:
					if (c == '*' && i + 1 < text.Length && text[i + 1] == '/')
					{
						i += 2;
						stack.Pop();
					}
					else
						i++;
					continue;

				case Mode.CharLiteral:
					if (top.Escaped)
						top.Escaped = false;
					else if (c == '\\')
						top.Escaped = true;
					else if (c == '\'' || c == '\n' || c == '\r')
						stack.Pop();
					i++;
					continue;

				case Mode.RegularString:
					if (top.Escaped)
					{
						top.Escaped = false;
						i++;
						continue;
					}
					if (c == '\\')
					{
						top.Escaped = true;
						i++;
						continue;
					}
					if (top.Interpolated && c == '{')
					{
						if (i + 1 < text.Length && text[i + 1] == '{')
						{
							i += 2;
							continue;
						}
						stack.Push(new Frame { Mode = Mode.Code, InHole = true });
						i++;
						continue;
					}
					if (c == '"')
						stack.Pop();
					else if (c == '\n' || c == '\r')
						stack.Pop();
					i++;
					continue;

				case Mode.VerbatimString:
					if (top.Interpolated && c == '{')
					{
						if (i + 1 < text.Length && text[i + 1] == '{')
						{
							i += 2;
							continue;
						}
						stack.Push(new Frame { Mode = Mode.Code, InHole = true });
						i++;
						continue;
					}
					if (c == '"')
					{
						if (i + 1 < text.Length && text[i + 1] == '"')
							i += 2;
						else
						{
							stack.Pop();
							i++;
						}
					}
					else
						i++;
					continue;

				case Mode.RawString:
					if (c == '"')
					{
						int count = 0;
						while (i + count < text.Length && text[i + count] == '"')
							count++;
						if (count >= top.RawQuoteCount)
						{
							stack.Pop();
							i += count;
						}
						else
							i += count;
						continue;
					}
					if (top.RawDollarCount > 0 && c == '{')
					{
						int count = 0;
						while (i + count < text.Length && text[i + count] == '{')
							count++;
						if (count > top.RawDollarCount)
						{
							// Escaped braces in an interpolated raw string.
							i += count;
							continue;
						}
						if (count == top.RawDollarCount)
						{
							stack.Push(new Frame { Mode = Mode.Code, InHole = true });
							i += count;
							continue;
						}
					}
					i++;
					continue;
			}

			// Code mode (including interpolation holes).
			if (top.InHole)
			{
				if (c == '{')
				{
					top.HoleBraceDepth++;
					i++;
					continue;
				}
				if (c == '}')
				{
					if (top.HoleBraceDepth == 0)
					{
						stack.Pop();
						i++;
						continue;
					}
					top.HoleBraceDepth--;
					i++;
					continue;
				}
			}

			if (c == '/' && i + 1 < text.Length)
			{
				if (text[i + 1] == '/')
				{
					stack.Push(new Frame { Mode = Mode.LineComment });
					i += 2;
					continue;
				}
				if (text[i + 1] == '*')
				{
					stack.Push(new Frame { Mode = Mode.BlockComment });
					i += 2;
					continue;
				}
			}
			if (c == '\'')
			{
				stack.Push(new Frame { Mode = Mode.CharLiteral });
				i++;
				continue;
			}

			// Raw string literal: optional '$'s immediately followed by at least three '"'.
			if (c == '$' || c == '"')
			{
				int dollars = 0;
				int j = i;
				while (j < text.Length && text[j] == '$')
				{
					dollars++;
					j++;
				}
				int quotes = 0;
				while (j < text.Length && text[j] == '"')
				{
					quotes++;
					j++;
				}
				if (quotes >= 3)
				{
					stack.Push(new Frame { Mode = Mode.RawString, RawQuoteCount = quotes, RawDollarCount = dollars });
					i = j;
					continue;
				}
			}

			// Interpolated / verbatim / regular strings with optional '@' / '$' prefixes.
			if (c == '@' || c == '$')
			{
				if (TryReadStringPrefix(text, i, out bool verbatim, out bool interpolated, out int quoteIndex))
				{
					stack.Push(new Frame
					{
						Mode = verbatim ? Mode.VerbatimString : Mode.RegularString,
						Interpolated = interpolated,
					});
					i = quoteIndex + 1;
					continue;
				}
			}
			if (c == '"')
			{
				stack.Push(new Frame { Mode = Mode.RegularString });
				i++;
				continue;
			}
			i++;
		}

		var active = stack.Peek();
		if (active.Mode == Mode.Code)
		{
			foreach (var frame in stack)
			{
				if (frame.InHole)
					return new ScanState(false, true);
			}
			return new ScanState(false, false);
		}
		return new ScanState(true, false);
	}

	private static bool TryReadStringPrefix(string text, int index, out bool verbatim, out bool interpolated, out int quoteIndex)
	{
		verbatim = false;
		interpolated = false;
		quoteIndex = -1;
		int j = index;
		while (j < text.Length && (text[j] == '@' || text[j] == '$'))
		{
			if (text[j] == '@')
				verbatim = true;
			else
				interpolated = true;
			j++;
		}
		if (j == index || j >= text.Length || text[j] != '"')
			return false;
		quoteIndex = j;
		return true;
	}
}
