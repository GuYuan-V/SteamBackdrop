using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

public sealed record ReleaseInfo(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string Notes,
    string InstallerName,
    string InstallerUrl,
    string? Sha256Url,
    long InstallerSize);

public sealed record UpdateCheckResult(Version CurrentVersion, ReleaseInfo? Latest, bool HasUpdate);

public static class AppUpdater
{
    public const string LatestReleasePageUrl = "https://github.com/GuYuan-V/SteamBackdrop/releases/latest";
    private const string LatestApiUrl = "https://api.github.com/repos/GuYuan-V/SteamBackdrop/releases/latest";
    private const string DownloadBaseUrl = "https://github.com/GuYuan-V/SteamBackdrop/releases/download/";

    private static readonly Regex Sha256TokenRegex = new(@"\b[0-9a-fA-F]{64}\b", RegexOptions.Compiled);
    private static readonly Regex TagRedirectRegex = new(@"/releases/tag/([^/?#]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SteamBackdrop/{CurrentVersion().ToString(3)}");
        return client;
    }

    public static Version CurrentVersion()
    {
        var v = typeof(AppUpdater).Assembly.GetName().Version;
        if (v == null) return new Version(0, 0, 0);
        return new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int cut = s.IndexOfAny(['-', '+']);
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var parsed)) return null;
        return new Version(Math.Max(0, parsed.Major), Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
    }

    public static ReleaseInfo ParseReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
        var version = ParseVersion(tag)
            ?? throw new InvalidDataException($"无法解析最新版本号：{tag}");
        string htmlUrl = root.TryGetProperty("html_url", out var urlEl) && !string.IsNullOrWhiteSpace(urlEl.GetString())
            ? urlEl.GetString()!
            : LatestReleasePageUrl;
        string notes = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

        string installerName = "";
        string installerUrl = "";
        long installerSize = 0;
        string? sha256Url = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string dlUrl = asset.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                long size = asset.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var s) ? s : 0;
                if (name.StartsWith("SteamBackdrop-", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith("-Setup-x64.exe", StringComparison.OrdinalIgnoreCase))
                {
                    installerName = name;
                    installerUrl = dlUrl;
                    installerSize = size;
                }
            }
            if (!string.IsNullOrEmpty(installerName))
            {
                string expectedSha = installerName + ".sha256";
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    if (string.Equals(name, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(installerUrl))
            throw new InvalidDataException($"最新版本 {tag} 尚未包含 Windows 安装包（Setup-x64.exe）。");

        return new ReleaseInfo(version, tag, htmlUrl, notes, installerName, installerUrl, sha256Url, installerSize);
    }

    public static async Task<UpdateCheckResult> CheckAsync(Version? current = null, CancellationToken ct = default)
    {
        var cur = current ?? CurrentVersion();
        ReleaseInfo latest;

        AppLogger.Info("Updater", $"CheckAsync start current={cur.ToString(3)}");
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            AppLogger.Warn("Updater", $"GitHub API status={(int)resp.StatusCode}, using redirect fallback");
            latest = await CheckViaRedirectFallbackAsync(ct).ConfigureAwait(false);
        }
        else
        {
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            latest = ParseReleaseJson(json);
        }

        var result = new UpdateCheckResult(cur, latest, latest.Version > cur);
        AppLogger.Info("Updater", $"CheckAsync done latest={latest.Version.ToString(3)} hasUpdate={result.HasUpdate}");
        return result;
    }

    private static async Task<ReleaseInfo> CheckViaRedirectFallbackAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleasePageUrl);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        string finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";
        var m = TagRedirectRegex.Match(finalUri);
        if (!m.Success)
            throw new InvalidDataException("无法从 GitHub Releases 页面识别最新版本号。");
        string tag = Uri.UnescapeDataString(m.Groups[1].Value);
        var version = ParseVersion(tag)
            ?? throw new InvalidDataException($"无法解析最新版本号：{tag}");
        string verStr = version.ToString(3);
        string installerName = $"SteamBackdrop-{verStr}-Setup-x64.exe";
        string dlPrefix = $"{DownloadBaseUrl}{Uri.EscapeDataString(tag)}/";
        return new ReleaseInfo(
            version,
            tag,
            finalUri,
            "",
            installerName,
            dlPrefix + installerName,
            dlPrefix + installerName + ".sha256",
            0);
    }

    public static void VerifySha256(string filePath, string sha256Text)
    {
        var m = Sha256TokenRegex.Match(sha256Text ?? "");
        if (!m.Success)
            throw new InvalidDataException("SHA-256 校验文件内容无效。");
        string expected = m.Value.ToLowerInvariant();
        using var stream = File.OpenRead(filePath);
        string actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidDataException($"安装包 SHA-256 校验失败（期望 {expected[..12]}…，实际 {actual[..12]}…）。");
    }

    public static async Task<string> DownloadAndVerifyAsync(
        ReleaseInfo release,
        string downloadDir,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(downloadDir);
        string finalPath = Path.Combine(downloadDir, release.InstallerName);
        string partPath = finalPath + ".part";
        AppLogger.Info("Updater", $"Download start tag={release.TagName} file={release.InstallerName} dir={downloadDir}");

        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"SteamBackdrop/{CurrentVersion().ToString(3)}");
            using (var resp = await client.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? release.InstallerSize;
                await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long received = 0;
                    int read;
                    while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        received += read;
                        if (total > 0)
                            progress?.Report(Math.Clamp(received * 100.0 / total, 0, 100));
                    }
                }
            }

            File.Move(partPath, finalPath, overwrite: true);

            if (!string.IsNullOrWhiteSpace(release.Sha256Url))
            {
                try
                {
                    string shaText = await client.GetStringAsync(release.Sha256Url, ct).ConfigureAwait(false);
                    VerifySha256(finalPath, shaText);
                }
                catch (InvalidDataException)
                {
                    try { File.Delete(finalPath); } catch { }
                    throw;
                }
            }
        }

        progress?.Report(100);
        AppLogger.Info("Updater", $"Download verified ok path={finalPath}");
        return finalPath;
    }
}
