using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SteamMhConfigTool;

public static class RealUiTemplateStore
{
    private static readonly HashSet<string> AllowedPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "store", "friends", "chat", "login", "loading", "settings", "overlay"
    };

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (long Ticks, BitmapImage Image, bool HasTransparency)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static string NormalizePageKey(string? pageKey)
    {
        string key = (pageKey ?? "").Trim().ToLowerInvariant();
        return AllowedPages.Contains(key) ? key : "main";
    }

    public static string GetTemplatesDir(string themeRootDir) =>
        Path.Combine(themeRootDir, "ui_templates");

    public static string GetTemplatePath(string themeRootDir, string pageKey) =>
        Path.Combine(GetTemplatesDir(themeRootDir), $"{NormalizePageKey(pageKey)}.png");

    public static bool HasTemplate(string themeRootDir, string pageKey) =>
        File.Exists(GetTemplatePath(themeRootDir, pageKey));

    public static int CountTemplates(string themeRootDir)
    {
        string dir = GetTemplatesDir(themeRootDir);
        if (!Directory.Exists(dir)) return 0;
        int count = 0;
        foreach (string key in AllowedPages)
        {
            if (File.Exists(Path.Combine(dir, $"{key}.png"))) count++;
        }
        return count;
    }

    public static void SaveTemplate(string themeRootDir, string pageKey, BitmapSource bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        string dir = GetTemplatesDir(themeRootDir);
        Directory.CreateDirectory(dir);
        string path = GetTemplatePath(themeRootDir, pageKey);
        string tmp = path + ".tmp";

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            enc.Save(fs);
        }
        File.Move(tmp, path, overwrite: true);

        lock (CacheLock)
        {
            Cache.Remove(path);
        }
    }

    public static void ImportImageAsTemplate(string themeRootDir, string pageKey, string sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceFile) || !File.Exists(sourceFile))
            throw new FileNotFoundException("找不到所选图片文件。", sourceFile);

        int decodeWidth = 0;
        using (var probeStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var decoder = BitmapDecoder.Create(probeStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 1920)
                decodeWidth = 1920;
        }

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        bmp.UriSource = new Uri(Path.GetFullPath(sourceFile), UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        SaveTemplate(themeRootDir, pageKey, bmp);
    }

    public static (BitmapImage? Image, bool HasTransparency) LoadTemplate(string themeRootDir, string pageKey)
    {
        string path = GetTemplatePath(themeRootDir, pageKey);
        if (!File.Exists(path)) return (null, false);

        try
        {
            long ticks = File.GetLastWriteTimeUtc(path).Ticks;
            lock (CacheLock)
            {
                if (Cache.TryGetValue(path, out var cached) && cached.Ticks == ticks)
                    return (cached.Image, cached.HasTransparency);
            }

            byte[] bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            bool hasAlpha = DetectTransparency(bmp);
            lock (CacheLock)
            {
                Cache[path] = (ticks, bmp, hasAlpha);
            }
            return (bmp, hasAlpha);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SimTemplate", $"Failed to load template {path}", ex);
            return (null, false);
        }
    }

    public static bool DeleteTemplate(string themeRootDir, string pageKey)
    {
        string path = GetTemplatePath(themeRootDir, pageKey);
        lock (CacheLock)
        {
            Cache.Remove(path);
        }
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static bool DetectTransparency(BitmapSource src)
    {
        try
        {
            int w = src.PixelWidth;
            int h = src.PixelHeight;
            if (w <= 0 || h <= 0) return false;
            BitmapSource bgra = src.Format == PixelFormats.Bgra32
                ? src
                : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);

            int sampleCols = Math.Min(24, w);
            int sampleRows = Math.Min(24, h);
            int rowStride = w * 4;
            byte[] rowBuf = new byte[rowStride];
            for (int ry = 0; ry < sampleRows; ry++)
            {
                int y = sampleRows == 1 ? 0 : (int)Math.Round(ry * (h - 1.0) / (sampleRows - 1.0));
                bgra.CopyPixels(new System.Windows.Int32Rect(0, y, w, 1), rowBuf, rowStride, 0);
                for (int cx = 0; cx < sampleCols; cx++)
                {
                    int x = sampleCols == 1 ? 0 : (int)Math.Round(cx * (w - 1.0) / (sampleCols - 1.0));
                    if (rowBuf[x * 4 + 3] < 245) return true;
                }
            }
        }
        catch { }
        return false;
    }
}
