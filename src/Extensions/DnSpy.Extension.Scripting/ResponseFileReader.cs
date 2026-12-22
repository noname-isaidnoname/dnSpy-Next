using System.Text;

namespace DnSpy.Extension.Scripting;

/// <summary>Reads C#/VB Interactive response files (ported from baseline ResponseFileReader).</summary>
public static class ResponseFileReader
{
    public static IEnumerable<(string command, string arguments)> Read(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename) || !File.Exists(filename))
            yield break;
        foreach (var tmp in File.ReadAllLines(filename))
        {
            var line = tmp.TrimStart();
            if (string.IsNullOrEmpty(line))
                continue;
            if (line.StartsWith("#", StringComparison.Ordinal))
                continue;
            var cmd = line;
            string arg1;
            int index = cmd.IndexOf(':');
            if (index < 0)
                arg1 = string.Empty;
            else
            {
                arg1 = cmd[(index + 1)..];
                cmd = cmd[..index];
            }
            if (cmd.Length == 0)
                continue;
            if (cmd[0] != '/' && cmd[0] != '-')
                continue;
            cmd = cmd[1..];
            yield return (cmd.Trim(), arg1.Trim());
        }
    }
}

/// <summary>Parses multi-path response file arguments (ported from baseline RespFileUtils).</summary>
public static class RespFileUtils
{
    public static IEnumerable<string> GetReferencePaths(string s) =>
        (s ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(a => RemoveQuotes(a.Trim()));

    public static IEnumerable<string> GetReferences(string s)
    {
        if (string.IsNullOrEmpty(s))
            yield break;
        if (s[0] == '"')
        {
            yield return RemoveQuotes(s);
            yield break;
        }
        foreach (var x in s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            yield return x.Trim();
    }

    public static string RemoveQuotes(string s)
    {
        if (string.IsNullOrEmpty(s))
            return s;
        s = s.Trim();
        if (s.Length == 0 || s[0] != '"')
            return s;
        s = s[1..];
        if (s.Length > 0 && s[^1] == '"')
            s = s[..^1];
        return s;
    }

    /// <summary>Expands environment variables and resolves a script path against search directories.</summary>
    public static string? ResolvePath(string path, IEnumerable<string>? searchDirectories = null, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(RemoveQuotes(path));
            if (Path.IsPathRooted(expanded))
                return Path.GetFullPath(expanded);
            if (!string.IsNullOrWhiteSpace(baseDirectory))
            {
                var candidate = Path.GetFullPath(Path.Combine(baseDirectory, expanded));
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return candidate;
            }
            if (searchDirectories is not null)
            {
                foreach (var dir in searchDirectories)
                {
                    if (string.IsNullOrWhiteSpace(dir))
                        continue;
                    try
                    {
                        var candidate = Path.GetFullPath(Path.Combine(dir, expanded));
                        if (File.Exists(candidate) || Directory.Exists(candidate))
                            return candidate;
                    }
                    catch { }
                }
            }
            if (!string.IsNullOrWhiteSpace(baseDirectory))
                return Path.GetFullPath(Path.Combine(baseDirectory, expanded));
            return Path.GetFullPath(expanded);
        }
        catch
        {
            return null;
        }
    }
}
