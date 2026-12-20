namespace DnSpy.Extension.Debugger;

/// <summary>
/// Splits a simple command line string into individual arguments for <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>.
/// Supports whitespace separation, single and double quotes, and backslash escapes for quotes and backslashes.
/// This is intentionally simpler than a full shell parser (no variable expansion, globbing, pipes or redirection).
/// </summary>
internal static class CommandLineSplitter
{
	public static IReadOnlyList<string> Split(string? commandLine)
	{
		var result = new List<string>();
		if (string.IsNullOrWhiteSpace(commandLine))
			return result;

		var current = new System.Text.StringBuilder();
		bool inToken = false;
		bool inSingle = false;
		bool inDouble = false;

		for (int i = 0; i < commandLine.Length; i++)
		{
			char c = commandLine[i];

			if (inSingle)
			{
				if (c == '\'')
					inSingle = false;
				else
					current.Append(c);
				continue;
			}

			if (inDouble)
			{
				if (c == '\\' && i + 1 < commandLine.Length && (commandLine[i + 1] == '"' || commandLine[i + 1] == '\\'))
				{
					current.Append(commandLine[++i]);
				}
				else if (c == '"')
				{
					inDouble = false;
				}
				else
				{
					current.Append(c);
				}
				continue;
			}

			if (char.IsWhiteSpace(c))
			{
				if (inToken)
				{
					result.Add(current.ToString());
					current.Clear();
					inToken = false;
				}
				continue;
			}

			inToken = true;
			if (c == '"')
			{
				inDouble = true;
			}
			else if (c == '\'')
			{
				inSingle = true;
			}
			else if (c == '\\' && i + 1 < commandLine.Length && (commandLine[i + 1] == '"' || commandLine[i + 1] == '\'' || commandLine[i + 1] == '\\'))
			{
				current.Append(commandLine[++i]);
			}
			else
			{
				current.Append(c);
			}
		}

		if (inToken)
			result.Add(current.ToString());
		return result;
	}
}
