using System.Globalization;
using System.Text.RegularExpressions;

namespace DnSpy.Core;

/// <summary>
/// Helpers shared by the native Visual Basic decompiler. Visual Basic source is produced
/// directly from the decompiled syntax tree by <see cref="VisualBasicAstPrinter"/>; there is no
/// C#-to-VB text conversion fallback.
/// </summary>
public static class VisualBasicDecompiler
{
    private static readonly Regex TokenCommentRegex = new(@"Token:\s*0x([0-9A-Fa-f]{8})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Maps each ''' Token: 0x...' declaration comment to the 1-based line of the following
    /// declaration/content line. Multiple accessor tokens in one comment all map to that line.
    /// </summary>
    public static IReadOnlyDictionary<int, int> ParseTokenLines(string visualBasicText)
    {
        var map = new Dictionary<int, int>();
        if (string.IsNullOrEmpty(visualBasicText))
            return map;
        var lines = visualBasicText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (!trimmed.StartsWith("'", StringComparison.Ordinal))
                continue;
            var match = TokenCommentRegex.Match(trimmed);
            if (!match.Success)
                continue;
            var tokensOnLine = new List<int>();
            foreach (Match m in TokenCommentRegex.Matches(trimmed))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var token))
                    tokensOnLine.Add(token);
            }
            if (tokensOnLine.Count == 0)
                continue;
            // Point at the next declaration/content line after the contiguous comment block.
            var declarationIndex = i + 1;
            while (declarationIndex < lines.Length)
            {
                var next = lines[declarationIndex].TrimStart();
                if (next.Length == 0 || next.StartsWith("'", StringComparison.Ordinal))
                {
                    declarationIndex++;
                    continue;
                }
                break;
            }
            if (declarationIndex >= lines.Length)
                declarationIndex = i;
            var lineNumber = declarationIndex + 1;
            foreach (var token in tokensOnLine)
                map.TryAdd(token, lineNumber);
        }
        return map;
    }
}
