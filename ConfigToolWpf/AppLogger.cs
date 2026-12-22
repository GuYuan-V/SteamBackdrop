using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace SteamMhConfigTool;

public sealed record LogExportResult(string ZipPath, int FileCount, bool IncludedLiveSteamJs, string[] IncludedEntries);

public static class AppLogger
{
    public const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object WriteLock = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static string _activeLogFileName = "app.log";

    public static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SteamBackdrop", "logs");

    public static string ActiveLogFileName => _activeLogFileName;

    public static string LogPath => Path.Combine(LogDir, _activeLogFileName);

    public static void SetActiveLogFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        string clean = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrEmpty(clean) || !clean.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return;
        lock (WriteLock)
        {
            _activeLogFileName = clean;
        }
    }

    public static void Info(string scope, string message)
        => WriteToDirectory(LogDir, "INFO", scope, message, fileName: _activeLogFileName);

    public static void Warn(string scope, string message, Exception? ex = null)
        => WriteToDirectory(LogDir, "WARN", scope, message, ex, fileName: _activeLogFileName);

    public static void Error(string scope, string message, Exception? ex = null)
        => WriteToDirectory(LogDir, "ERROR", scope, message, ex, fileName: _activeLogFileName);

    public static void WriteToDirectory(
        string dir,
        string level,
        string scope,
        string message,
        Exception? ex = null,
        long maxBytes = MaxBytes,
        string fileName = "app.log")
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string safeFile = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "app.log" : fileName.Trim());
            if (string.IsNullOrEmpty(safeFile)) safeFile = "app.log";
            string safeScope = string.IsNullOrWhiteSpace(scope) ? "App" : scope.Trim();
            string cleanMsg = (message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (cleanMsg.Length > 2000) cleanMsg = cleanMsg[..2000] + "…";

            var sb = new StringBuilder();
            sb.Append('[')
              .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
              .Append("] [")
              .Append(level)
              .Append("] [")
              .Append(safeScope)
              .Append("] ")
              .Append(cleanMsg);

            if (ex != null)
            {
                string exMsg = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(exMsg);
                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    foreach (string rawLine in ex.StackTrace.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = rawLine.Trim();
                        if (line.Length > 0) sb.AppendLine().Append("    ").Append(line);
                    }
                }
            }
            sb.AppendLine();

            string payload = sb.ToString();
            byte[] bytes = Utf8NoBom.GetBytes(payload);
            string logPath = Path.Combine(dir, safeFile);
            string prevPath = Path.Combine(dir, safeFile + ".1");

            lock (WriteLock)
            {
                Directory.CreateDirectory(dir);
                if (maxBytes > 0 && File.Exists(logPath))
                {
                    long len = new FileInfo(logPath).Length;
                    if (len + bytes.Length > maxBytes)
                    {
                        File.Move(logPath, prevPath, overwrite: true);
                    }
                }
                using var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                fs.Write(bytes, 0, bytes.Length);
            }
        }
        catch
        {
            // Logging must never crash or interrupt application workflows.
        }
    }

    public static bool ClearLogFile(string dir, string fileName, bool alsoRemoveBackup = true)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string safeFile = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "app.log" : fileName.Trim());
        if (string.IsNullOrEmpty(safeFile)) return false;
        string logPath = Path.Combine(dir, safeFile);
        string prevPath = Path.Combine(dir, safeFile + ".1");
        bool cleared = false;
        lock (WriteLock)
        {
            if (File.Exists(logPath))
            {
                using var fs = new FileStream(logPath, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite);
                cleared = true;
            }
            if (alsoRemoveBackup && File.Exists(prevPath))
            {
                File.Delete(prevPath);
                cleared = true;
            }
        }
        return cleared;
    }

    public static bool ClearSteamLog(string? steamDir)
    {
        string path = FindSteamLogPath(steamDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        lock (WriteLock)
        {
            using var fs = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite);
            string prev = Path.Combine(Path.GetDirectoryName(path)!, "steam_mh.prev.log");
            if (File.Exists(prev))
            {
                try { File.Delete(prev); } catch { }
            }
        }
        return true;
    }

    public static string FindSteamLogPath(string? steamDir)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) return "";
        try
        {
            string legacy = Path.Combine(steamDir, "steam_mh", "steam_mh.log");
            string staticLog = Path.Combine(steamDir, "steamui", "steam_mh_static", "steam_mh.log");
            bool hasLegacy = File.Exists(legacy);
            bool hasStatic = File.Exists(staticLog);
            if (hasLegacy && hasStatic)
                return File.GetLastWriteTimeUtc(staticLog) >= File.GetLastWriteTimeUtc(legacy) ? staticLog : legacy;
            if (hasStatic) return staticLog;
            if (hasLegacy) return legacy;
        }
        catch { }
        return "";
    }

    public static void OpenAppLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            if (File.Exists(LogPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{LogPath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(LogDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn("UI", "Failed to open app log folder", ex);
        }
    }

    public static bool OpenSteamLog(string? steamDir)
    {
        string path = FindSteamLogPath(steamDir);
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Warn("UI", $"Failed to open Steam log: {path}", ex);
            return false;
        }
    }

    public static void RevealFileInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            else if (Path.GetDirectoryName(filePath) is { Length: > 0 } dir && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn("UI", $"Failed to reveal file: {filePath}", ex);
        }
    }

    public static string DefaultDiagnosticZipName()
        => $"SteamBackdrop-Logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    public static async Task<LogExportResult> ExportDiagnosticZipAsync(
        string zipPath,
        string? steamDir,
        string? packageDir = null,
        string? sourceLabel = null,
        string? overrideLogDir = null,
        bool collectLiveSteamJs = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath))
            throw new ArgumentException("请指定导出日志包的路径。", nameof(zipPath));

        string fullZip = Path.GetFullPath(zipPath);
        string? parentDir = Path.GetDirectoryName(fullZip);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        string effectiveLogDir = string.IsNullOrWhiteSpace(overrideLogDir) ? LogDir : overrideLogDir;
        string? liveJsText = null;
        if (collectLiveSteamJs && !string.IsNullOrWhiteSpace(steamDir))
        {
            liveJsText = await SteamLivePreviewClient.TryCollectRuntimeLogsAsync(steamDir, ct).ConfigureAwait(false);
        }

        return await Task.Run(() =>
        {
            var included = new List<string>();
            string tempZip = fullZip + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                {
                    void TryAddFile(string srcPath, string entryName)
                    {
                        if (!File.Exists(srcPath)) return;
                        try
                        {
                            using var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                            using var dst = entry.Open();
                            src.CopyTo(dst);
                            included.Add(entryName);
                        }
                        catch (Exception ex)
                        {
                            Warn("LogExport", $"Failed to archive {srcPath}", ex);
                        }
                    }

                    foreach (string name in new[] { "installer.log", "installer.log.1", "app.log", "app.log.1" })
                        TryAddFile(Path.Combine(effectiveLogDir, name), "logs/" + name);

                    if (!string.IsNullOrWhiteSpace(steamDir))
                    {
                        string staticDir = Path.Combine(steamDir, "steamui", "steam_mh_static");
                        TryAddFile(Path.Combine(staticDir, "steam_mh.log"), "steam_static/steam_mh.log");
                        TryAddFile(Path.Combine(staticDir, "steam_mh.prev.log"), "steam_static/steam_mh.prev.log");

                        string legacyDir = Path.Combine(steamDir, "steam_mh");
                        TryAddFile(Path.Combine(legacyDir, "steam_mh.log"), "steam_legacy/steam_mh.log");
                        TryAddFile(Path.Combine(legacyDir, "steam_mh.prev.log"), "steam_legacy/steam_mh.prev.log");
                    }

                    if (!string.IsNullOrWhiteSpace(liveJsText))
                    {
                        var jsEntry = archive.CreateEntry("steam_runtime_js.log", CompressionLevel.Optimal);
                        using var jsWriter = new StreamWriter(jsEntry.Open(), Utf8NoBom);
                        jsWriter.Write(liveJsText);
                        included.Add("steam_runtime_js.log");
                    }

                    string summary = BuildDiagnosticSummary(
                        sourceLabel ?? "unknown",
                        steamDir,
                        packageDir,
                        !string.IsNullOrWhiteSpace(liveJsText),
                        included);
                    var sumEntry = archive.CreateEntry("summary.txt", CompressionLevel.Optimal);
                    using var sumWriter = new StreamWriter(sumEntry.Open(), Utf8NoBom);
                    sumWriter.Write(summary);
                    included.Add("summary.txt");
                }

                File.Move(tempZip, fullZip, overwrite: true);
                Info("LogExport", $"Exported diagnostic zip={fullZip} files={included.Count} liveJs={!string.IsNullOrWhiteSpace(liveJsText)}");
                return new LogExportResult(fullZip, included.Count, !string.IsNullOrWhiteSpace(liveJsText), included.ToArray());
            }
            catch
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                throw;
            }
        }, ct).ConfigureAwait(false);
    }

    private static string BuildDiagnosticSummary(
        string sourceLabel,
        string? steamDir,
        string? packageDir,
        bool includedLiveJs,
        List<string> includedFiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SteamBackdrop Diagnostic Summary");
        sb.AppendLine("================================");
        sb.AppendLine($"ExportTime: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        sb.AppendLine($"Source: {sourceLabel}");
        sb.AppendLine($"AppVersion: {AppUpdater.CurrentVersion().ToString(3)}");
        sb.AppendLine($"ActiveLogFile: {_activeLogFileName}");
        sb.AppendLine($"OS: {Environment.OSVersion} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"BaseDir: {AppContext.BaseDirectory}");
        sb.AppendLine();

        sb.AppendLine("[Package Directory]");
        if (string.IsNullOrWhiteSpace(packageDir))
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            sb.AppendLine($"  Path: {packageDir}");
            sb.AppendLine($"  HasLoaderVersionDll: {File.Exists(Path.Combine(packageDir, "loader", "version.dll"))}");
            sb.AppendLine($"  HasBundleJson: {File.Exists(Path.Combine(packageDir, "steamui", "steam_mh_static", "bundle.json"))}");
        }
        sb.AppendLine();

        sb.AppendLine("[Steam Directory]");
        if (string.IsNullOrWhiteSpace(steamDir))
        {
            sb.AppendLine("  (not detected / empty)");
        }
        else
        {
            sb.AppendLine($"  Path: {steamDir}");
            string steamExe = Path.Combine(steamDir, "steam.exe");
            string dllPath = Path.Combine(steamDir, "version.dll");
            string indexPath = Path.Combine(steamDir, "steamui", "index.html");
            string clPath = Path.Combine(steamDir, "steamui", "changelist.txt");
            string cefFlag = Path.Combine(steamDir, ".cef-enable-remote-debugging");
            string bundlePath = Path.Combine(steamDir, "steamui", "steam_mh_static", "bundle.json");

            sb.AppendLine($"  HasSteamExe: {File.Exists(steamExe)}");
            if (File.Exists(dllPath))
            {
                try
                {
                    var fi = new FileInfo(dllPath);
                    using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    string hash = Convert.ToHexString(SHA256.HashData(fs));
                    sb.AppendLine($"  VersionDll: exists (bytes={fi.Length}, sha256={hash[..16]})");
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"  VersionDll: exists (inspect error: {ex.Message})");
                }
            }
            else
            {
                sb.AppendLine("  VersionDll: missing");
            }

            bool hasIndex = File.Exists(indexPath);
            sb.AppendLine($"  HasIndexHtml: {hasIndex}");
            if (hasIndex)
            {
                try { sb.AppendLine($"  HasEntryTag: {ModePatchManager.HasEntry(steamDir)}"); }
                catch (Exception ex) { sb.AppendLine($"  HasEntryTag: error ({ex.Message})"); }
            }
            if (File.Exists(clPath))
            {
                try { sb.AppendLine($"  Changelist: {File.ReadAllText(clPath).Trim()}"); }
                catch { }
            }
            sb.AppendLine($"  HasCefDebugFlag: {File.Exists(cefFlag)}");

            if (File.Exists(bundlePath))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(bundlePath)) is JsonObject obj)
                    {
                        string rev = obj["rev"]?.ToString() ?? "";
                        string defPack = obj["defaultPack"]?.ToString() ?? "";
                        string enabled = obj["enabled"]?.ToString() ?? "";
                        string live = obj["liveUpdates"]?.ToString() ?? "";
                        var names = obj["packs"] is JsonArray arr
                            ? arr.Select(p => p?["name"]?.ToString() ?? "").Where(s => s.Length > 0).ToArray()
                            : Array.Empty<string>();
                        sb.AppendLine($"  Bundle: rev={rev}, defaultPack={defPack}, enabled={enabled}, liveUpdates={live}, packs=[{string.Join(", ", names)}]");
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"  Bundle: parse error ({ex.Message})");
                }
            }
            else
            {
                sb.AppendLine("  Bundle: missing");
            }
        }
        sb.AppendLine();

        sb.AppendLine("[Runtime JS Log]");
        sb.AppendLine($"  CollectedLiveSteamJs: {includedLiveJs}");
        sb.AppendLine();

        sb.AppendLine("[Included Entries]");
        foreach (string item in includedFiles)
            sb.AppendLine("  - " + item);
        sb.AppendLine("  - summary.txt");

        return sb.ToString();
    }
}
