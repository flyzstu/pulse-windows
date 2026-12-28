using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulse.Core.Updates;

public sealed record ReleaseAsset(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("browser_download_url")] string DownloadUrl,
    [property: JsonPropertyName("size")] long Size);

public sealed record GitHubRelease(
    [property: JsonPropertyName("tag_name")] string TagName,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    [property: JsonPropertyName("body")] string Body = "",
    [property: JsonPropertyName("assets")] List<ReleaseAsset>? Assets = null);

public sealed record UpdateCheckResult(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? MsiDownloadUrl,
    string? MsiFileName,
    string? ChecksumsDownloadUrl);

public static class UpdateChecker
{
    public const string DefaultLatestReleaseApiUrl =
        "https://api.github.com/repos/flyzstu/pulse-windows/releases/latest";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static Version? ParseSemVer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx > 0)
        {
            cleaned = cleaned[..dashIdx];
        }

        return Version.TryParse(cleaned, out var v) ? NormalizeVersion(v) : null;
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        var cur = ParseSemVer(currentVersion);
        var lat = ParseSemVer(latestTag);
        return cur is not null && lat is not null && lat > cur;
    }

    public static UpdateCheckResult EvaluateRelease(
        string currentVersion,
        GitHubRelease release,
        bool isStandaloneBuild)
    {
        var hasUpdate = IsNewerVersion(currentVersion, release.TagName);
        var assets = release.Assets ?? new List<ReleaseAsset>();

        var preferredName = isStandaloneBuild
            ? "PulseWindows-win-x64-standalone.msi"
            : "PulseWindows-win-x64-lite.msi";

        var msiAsset = assets.FirstOrDefault(a =>
                           string.Equals(a.Name, preferredName, StringComparison.OrdinalIgnoreCase))
                       ?? assets.FirstOrDefault(a =>
                           a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase));

        var checksumsAsset = assets.FirstOrDefault(a =>
            string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

        return new UpdateCheckResult(
            HasUpdate: hasUpdate,
            CurrentVersion: currentVersion,
            LatestVersion: release.TagName,
            ReleaseUrl: release.HtmlUrl,
            MsiDownloadUrl: msiAsset?.DownloadUrl,
            MsiFileName: msiAsset?.Name,
            ChecksumsDownloadUrl: checksumsAsset?.DownloadUrl);
    }

    public static string? ParseExpectedSha256(string sha256SumsContent, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sha256SumsContent) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        foreach (var rawLine in sha256SumsContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length < 66) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && string.Equals(parts[^1].TrimStart('*'), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(
        HttpClient http,
        string currentVersion,
        bool isStandaloneBuild,
        string? apiUrl = null,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl ?? DefaultLatestReleaseApiUrl);
        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        req.Headers.TryAddWithoutValidation("User-Agent", $"PulseWindows/{currentVersion}");

        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync(ct);
        var release = JsonSerializer.Deserialize<GitHubRelease>(json, JsonOptions)
                      ?? throw new InvalidOperationException("GitHub Release 响应为空");

        return EvaluateRelease(currentVersion, release, isStandaloneBuild);
    }

    private static Version NormalizeVersion(Version v) =>
        new(
            Math.Max(0, v.Major),
            Math.Max(0, v.Minor),
            Math.Max(0, v.Build),
            Math.Max(0, v.Revision));
}
