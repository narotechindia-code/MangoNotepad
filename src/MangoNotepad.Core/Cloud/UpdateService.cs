using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace MangoNotepad.Core.Cloud;

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string? DownloadUrl,
    string? AssetName,
    long AssetSizeBytes,
    string? ReleaseNotes,
    string? ReleasePageUrl,
    string? ErrorMessage = null);

/// <summary>
/// Dynamic in-app updater following the Narotech Studio Naroupdater standard.
/// Checks GitHub Releases API for the latest published Windows Setup EXE.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string CurrentVersion = "26.12.25";
    public const string RepoOwner = "narotechindia-code";
    public const string RepoName = "MangoNotepad";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public UpdateService(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("MangoNotepad-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.Clear();
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await _http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, null, null, 0, null, ReleasesPageUrl,
                    $"Could not check updates (HTTP {(int)res.StatusCode}).");
            }

            var release = await res.Content.ReadFromJsonAsync<GitHubReleaseDto>(cancellationToken: ct).ConfigureAwait(false);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, null, null, 0, null, ReleasesPageUrl,
                    "No published release found.");
            }

            string latestClean = release.TagName.TrimStart('v', 'V');
            bool newer = IsNewerVersion(latestClean, CurrentVersion);

            var asset = release.Assets?.FirstOrDefault(a =>
                a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) &&
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

            return new UpdateCheckResult(
                UpdateAvailable: newer && asset is not null,
                CurrentVersion: CurrentVersion,
                LatestVersion: latestClean,
                DownloadUrl: asset?.BrowserDownloadUrl,
                AssetName: asset?.Name,
                AssetSizeBytes: asset?.Size ?? 0,
                ReleaseNotes: release.Body,
                ReleasePageUrl: release.HtmlUrl ?? ReleasesPageUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, null, null, 0, null, ReleasesPageUrl,
                "Unable to check for updates right now. Please check your internet connection.");
        }
    }

    public async Task<(bool Ok, string Message)> DownloadAndLaunchInstallerAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
            return (false, "No installer download URL available.");

        string safeName = Path.GetFileName(update.AssetName);
        string outPath = Path.Combine(Path.GetTempPath(), safeName);

        try
        {
            using var res = await _http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();

            long total = res.Content.Headers.ContentLength ?? update.AssetSizeBytes;
            await using (var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (total > 0) progress?.Report((double)received / total);
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = outPath,
                UseShellExecute = true
            });
            return (true, $"Launching {safeName}…");
        }
        catch (Exception ex)
        {
            return (false, $"Update download failed: {ex.Message}");
        }
    }

    /// <summary>Strips leading v/V, splits on [.+\-], compares numeric segments left-to-right.</summary>
    public static bool IsNewerVersion(string candidate, string current)
    {
        int[] a = ParseSegments(candidate);
        int[] b = ParseSegments(current);
        int len = Math.Max(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            int av = i < a.Length ? a[i] : 0;
            int bv = i < b.Length ? b[i] : 0;
            if (av > bv) return true;
            if (av < bv) return false;
        }
        return false;
    }

    private static int[] ParseSegments(string version)
    {
        string clean = version.Trim().TrimStart('v', 'V');
        return clean.Split(['.', '+', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out int n) ? n : 0)
            .ToArray();
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;
    }
}
