using System.Net.Http;
using System.Text.Json;
using DnSpy.Core;

namespace DnSpy.App.Services;

public sealed record UpdateInfo(
    string Version,
    string TagName,
    string ReleaseName,
    string HtmlUrl,
    string PublishedAt,
    string Body);

public sealed record UpdateCheckResult(
    bool Success,
    UpdateInfo? Info,
    bool IsNewer,
    string? Error);

/// <summary>Checks the dnSpy Next GitHub releases feed for newer versions.</summary>
public sealed class UpdateService
{
    public const string LatestReleaseUrl = ProductInfo.LatestReleaseUrl;
    private const string ReleasesApiUrl = "https://api.github.com/repos/noname-isaidnoname/dnSpy-Next/releases/latest";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"dnSpyNext/{ProductInfo.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string CurrentVersion => ProductInfo.Version;

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Http.GetAsync(ReleasesApiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(false, null, false, string.Format(Localization.T("GitHub returned {0} {1}."), (int)response.StatusCode, response.ReasonPhrase));
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = GetString(root, "tag_name");
            string name = GetString(root, "name");
            string url = GetString(root, "html_url");
            string published = GetString(root, "published_at");
            string body = GetString(root, "body");
            var version = NormalizeVersion(tag);
            if (string.IsNullOrWhiteSpace(version))
                return new UpdateCheckResult(false, null, false, Localization.T("The latest release did not include a version tag."));
            var info = new UpdateInfo(version, tag, string.IsNullOrWhiteSpace(name) ? tag : name, url, published, body);
            return new UpdateCheckResult(true, info, IsNewer(version, CurrentVersion), null);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, null, false, Localization.T("The update check timed out."));
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, null, false, ex.Message);
        }
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    public static string NormalizeVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var s = text.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..];
        var dash = s.IndexOf('-');
        if (dash > 0)
            s = s[..dash];
        return s;
    }

    public static bool IsNewer(string candidate, string current)
    {
        var a = Parse(candidate);
        var b = Parse(current);
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int av = i < a.Length ? a[i] : 0;
            int bv = i < b.Length ? b[i] : 0;
            if (av != bv)
                return av > bv;
        }
        return false;
        static int[] Parse(string version) =>
            version.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(p, out var n) ? n : 0)
                .ToArray();
    }
}
