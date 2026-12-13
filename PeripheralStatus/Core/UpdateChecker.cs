using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace PeripheralStatus.Core;

/// <summary>
/// Asks GitHub (public API, no sign-in) for the latest release of the widget's repository and
/// says whether it is newer than this build. Sends nothing about the user or their devices:
/// one anonymous GET with a generic User-Agent.
/// </summary>
public static class UpdateChecker
{
    public const string RepoUrl = "https://github.com/fahmad26/peripheral-status-widget";
    private const string LatestApi = "https://api.github.com/repos/fahmad26/peripheral-status-widget/releases/latest";

    public sealed record Release(Version Version, string Tag, string Url);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PeripheralStatus");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>The latest release if it is newer than <paramref name="current"/> (else null).
    /// <c>checkedOk</c> is false when GitHub could not be asked (offline, rate limit: 60 anonymous
    /// requests an hour per IP address, shared with everyone behind the same address).</summary>
    public static async Task<(bool checkedOk, Release? newer)> FindNewerAsync(Version current)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestApi);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return (true, null); // no release yet
            if (!resp.IsSuccessStatusCode) return (false, null);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return (true, null);
            if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return (true, null);
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            if (!TryParse(tag, out var latest)) return (true, null);
            // Only ever open a page on this repository.
            if (url == null || !url.StartsWith(RepoUrl + "/", StringComparison.OrdinalIgnoreCase)) url = RepoUrl + "/releases/latest";
            return (true, latest > Normalize(current) ? new Release(latest, tag, url) : null);
        }
        catch
        {
            return (false, null); // offline or unexpected reply
        }
    }

    /// <summary>"v1.2", "1.2.3" → Version (missing parts = 0).</summary>
    public static bool TryParse(string tag, out Version version)
    {
        var s = tag.Trim().TrimStart('v', 'V');
        if (Version.TryParse(s.Contains('.') ? s : s + ".0", out var v)) { version = Normalize(v); return true; }
        version = new Version(0, 0);
        return false;
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
