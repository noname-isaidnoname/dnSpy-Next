using Xunit;

namespace DnSpy.Extensions.Tests;

/// <summary>
/// Locates a dnSpyEx baseline build for parity tests. The path comes from the
/// DNSPY_BASELINE_DIR environment variable or the gitignored repository .env file
/// (see .env.example); baseline tests are skipped when it is unset or invalid.
/// </summary>
internal static class BaselineTestPaths
{
	private const string VariableName = "DNSPY_BASELINE_DIR";
	private static readonly Lazy<IReadOnlyDictionary<string, string>> DotEnv = new(LoadDotEnv);
	private static readonly Lazy<string?> RepoRoot = new(FindRepoRoot);

	public static string? FindBaselineDir(params string[] requiredFiles)
	{
		var value = Environment.GetEnvironmentVariable(VariableName);
		if (string.IsNullOrWhiteSpace(value) && DotEnv.Value.TryGetValue(VariableName, out var fromFile))
			value = fromFile;
		if (string.IsNullOrWhiteSpace(value))
			return null;

		var path = ExpandValue(value.Trim(), RepoRoot.Value);
		string fullPath;
		try {
			fullPath = Path.GetFullPath(path);
		}
		catch {
			return null;
		}
		if (!Directory.Exists(fullPath))
			return null;
		return requiredFiles.All(file => File.Exists(Path.Combine(fullPath, file))) ? fullPath : null;
	}

	public static string RequireBaselineDir(params string[] requiredFiles) =>
		FindBaselineDir(requiredFiles) ??
		throw new InvalidOperationException(
			$"Baseline dnSpy publish directory is not configured. Copy .env.example to .env and set {VariableName} to a dnSpyEx publish directory containing {string.Join(", ", requiredFiles)}.");

	private static string ExpandValue(string value, string? repoRoot)
	{
		if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
			value = value[1..^1];
		if (value.StartsWith("~/", StringComparison.Ordinal))
			value = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), value[2..]);
		if (!Path.IsPathRooted(value) && repoRoot is not null)
			value = Path.Combine(repoRoot, value);
		return value;
	}

	private static string? FindRepoRoot()
	{
		foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
			var dir = new DirectoryInfo(start);
			while (dir is not null) {
				if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx")))
					return dir.FullName;
				dir = dir.Parent;
			}
		}
		return null;
	}

	private static IReadOnlyDictionary<string, string> LoadDotEnv()
	{
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		var root = RepoRoot.Value;
		if (root is null)
			return values;
		var envPath = Path.Combine(root, ".env");
		if (!File.Exists(envPath))
			return values;
		foreach (var rawLine in File.ReadLines(envPath)) {
			var line = rawLine.Trim();
			if (line.Length == 0 || line.StartsWith('#'))
				continue;
			if (line.StartsWith("export ", StringComparison.Ordinal))
				line = line["export ".Length..].TrimStart();
			var separator = line.IndexOf('=');
			if (separator <= 0)
				continue;
			var key = line[..separator].Trim();
			var value = line[(separator + 1)..].Trim();
			if (value.Length > 0 && value[0] != '"' && value[0] != '\'') {
				var hash = value.IndexOf('#');
				if (hash >= 0)
					value = value[..hash].TrimEnd();
			}
			if (key.Length > 0)
				values[key] = value;
		}
		return values;
	}
}

/// <summary>A Fact that is skipped unless DNSPY_BASELINE_DIR points at a valid dnSpyEx build.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class BaselineFactAttribute : FactAttribute
{
	public BaselineFactAttribute(params string[] requiredFiles)
	{
		if (BaselineTestPaths.FindBaselineDir(requiredFiles) is null)
			Skip = "Baseline dnSpyEx build not found; copy .env.example to .env and set DNSPY_BASELINE_DIR.";
	}
}
