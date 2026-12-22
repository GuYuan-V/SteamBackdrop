using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace SteamMhConfigTool;

public sealed class ViewportScrim
{
    public string name { get; set; } = "遮罩 1";
    public string shape { get; set; } = "rect";     // "rect" | "ellipse"
    public string anchor { get; set; } = "percent"; // "percent" | "left" | "right" | "top" | "bottom" | "center"
    public double x { get; set; } = 0.08;           // 0..1 relative to reference viewport
    public double y { get; set; } = 0.14;
    public double w { get; set; } = 0.42;
    public double h { get; set; } = 0.56;
    public int refW { get; set; } = 1280;
    public int refH { get; set; } = 720;
    public string colorHex { get; set; } = "#080d14";
    public int opacity { get; set; } = 55;
    public int cornerRadiusPx { get; set; } = 18;
    public int featherPx { get; set; } = 36;
    public int backdropBlurPx { get; set; } = 0;

    public ViewportScrim Clone(string? newName = null) => new()
    {
        name = newName ?? name,
        shape = shape,
        anchor = anchor,
        x = x,
        y = y,
        w = w,
        h = h,
        refW = refW,
        refH = refH,
        colorHex = colorHex,
        opacity = opacity,
        cornerRadiusPx = cornerRadiusPx,
        featherPx = featherPx,
        backdropBlurPx = backdropBlurPx
    };

    public ImageScrimRegion ToImageRegion(System.Windows.Rect viewportNorm) => new()
    {
        name = name,
        shape = shape,
        x = viewportNorm.X + x * viewportNorm.Width,
        y = viewportNorm.Y + y * viewportNorm.Height,
        w = w * viewportNorm.Width,
        h = h * viewportNorm.Height,
        colorHex = colorHex,
        opacity = opacity,
        cornerRadiusPx = cornerRadiusPx,
        featherPx = featherPx,
        backdropBlurPx = backdropBlurPx
    };
}

public sealed class ImageScrimRegion
{
    public string name { get; set; } = "遮罩 1";
    public string shape { get; set; } = "rect"; // "rect" | "ellipse"
    public double x { get; set; } = 0.08;
    public double y { get; set; } = 0.14;
    public double w { get; set; } = 0.42;
    public double h { get; set; } = 0.56;
    public string colorHex { get; set; } = "#080d14";
    public int opacity { get; set; } = 55;
    public int cornerRadiusPx { get; set; } = 18;
    public int featherPx { get; set; } = 36;
    public int backdropBlurPx { get; set; } = 0;

    public ImageScrimRegion Clone(string? newName = null) => new()
    {
        name = newName ?? name,
        shape = shape,
        x = x,
        y = y,
        w = w,
        h = h,
        colorHex = colorHex,
        opacity = opacity,
        cornerRadiusPx = cornerRadiusPx,
        featherPx = featherPx,
        backdropBlurPx = backdropBlurPx
    };
}

public sealed class ImageEditRecipe
{
    public string sourceFile { get; set; } = "";
    public double cropX { get; set; } = 0;
    public double cropY { get; set; } = 0;
    public double cropW { get; set; } = 1;
    public double cropH { get; set; } = 1;
    public int rotationDeg { get; set; } = 0; // 0 | 90 | 180 | 270
    public bool flipH { get; set; }
    public bool flipV { get; set; }
    public int brightness { get; set; } = 0;   // -50..50
    public int contrast { get; set; } = 0;     // -50..50
    public int saturation { get; set; } = 0;   // -100..100
    public int globalBlurPx { get; set; } = 0; // 0..25
    public int vignette { get; set; } = 0;     // 0..100
    public double imageScale { get; set; } = 1.0;   // 0.5..2.5
    public double imageOffsetX { get; set; } = 0.0; // -1.0..1.0
    public double imageOffsetY { get; set; } = 0.0; // -1.0..1.0
    public List<ImageScrimRegion> regions { get; set; } = new();

    public ImageEditRecipe Clone() => new()
    {
        sourceFile = sourceFile,
        cropX = cropX,
        cropY = cropY,
        cropW = cropW,
        cropH = cropH,
        rotationDeg = rotationDeg,
        flipH = flipH,
        flipV = flipV,
        brightness = brightness,
        contrast = contrast,
        saturation = saturation,
        globalBlurPx = globalBlurPx,
        vignette = vignette,
        imageScale = imageScale,
        imageOffsetX = imageOffsetX,
        imageOffsetY = imageOffsetY,
        regions = regions.Select(r => r.Clone()).ToList()
    };
}

public static class ImageEditorEngine
{
    public static Bitmap LoadBitmapCopy(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var raw = Image.FromStream(fs);
        var copy = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(copy);
        g.DrawImage(raw, new Rectangle(0, 0, raw.Width, raw.Height));
        return copy;
    }

    public static Bitmap Render(Bitmap source, ImageEditRecipe recipe, int maxDimension = 0, bool applyCrop = true, bool includeRegions = true)
    {
        // Step 1: Rotate & flip into a working copy
        Bitmap transformed = ApplyTransform(source, recipe.rotationDeg, recipe.flipH, recipe.flipV);
        int fullCroppedW = Math.Max(1, (int)Math.Round(transformed.Width * Math.Clamp(recipe.cropW, 0.02, 1.0)));

        Bitmap working;
        try
        {
            if (applyCrop)
            {
                double cx = Math.Clamp(recipe.cropX, 0.0, 0.98);
                double cy = Math.Clamp(recipe.cropY, 0.0, 0.98);
                double cw = Math.Clamp(recipe.cropW, 0.02, 1.0 - cx);
                double ch = Math.Clamp(recipe.cropH, 0.02, 1.0 - cy);
                int rx = Math.Clamp((int)Math.Round(cx * transformed.Width), 0, transformed.Width - 1);
                int ry = Math.Clamp((int)Math.Round(cy * transformed.Height), 0, transformed.Height - 1);
                int rw = Math.Clamp((int)Math.Round(cw * transformed.Width), 1, transformed.Width - rx);
                int rh = Math.Clamp((int)Math.Round(ch * transformed.Height), 1, transformed.Height - ry);

                var (outW, outH) = FitWithin(rw, rh, maxDimension);
                working = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
                double imgScale = recipe.imageScale <= 0.01 ? 1.0 : Math.Clamp(recipe.imageScale, 0.25, 4.0);
                double offX = Math.Clamp(recipe.imageOffsetX, -1.5, 1.5);
                double offY = Math.Clamp(recipe.imageOffsetY, -1.5, 1.5);
                using (var g = Graphics.FromImage(working))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    if (Math.Abs(imgScale - 1.0) < 0.0001 && Math.Abs(offX) < 0.0001 && Math.Abs(offY) < 0.0001)
                    {
                        g.DrawImage(transformed, new Rectangle(0, 0, outW, outH), new Rectangle(rx, ry, rw, rh), GraphicsUnit.Pixel);
                    }
                    else
                    {
                        g.Clear(Color.FromArgb(255, 8, 13, 20));
                        float dw = (float)(outW * imgScale);
                        float dh = (float)(outH * imgScale);
                        float dx = (float)((outW - dw) * 0.5 + offX * outW);
                        float dy = (float)((outH - dh) * 0.5 + offY * outH);
                        g.DrawImage(transformed, new RectangleF(dx, dy, dw, dh), new RectangleF(rx, ry, rw, rh), GraphicsUnit.Pixel);
                    }
                }
                fullCroppedW = rw;
            }
            else
            {
                var (outW, outH) = FitWithin(transformed.Width, transformed.Height, maxDimension);
                working = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(working))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(transformed, new Rectangle(0, 0, outW, outH));
                }
            }
        }
        finally
        {
            transformed.Dispose();
        }

        // Scale pixel-based parameters relative to a 1280px reference width so preview matches full-res output.
        double pxScale = Math.Max(0.25, working.Width / 1280.0);
        if (applyCrop && maxDimension <= 0)
            pxScale = Math.Max(0.25, fullCroppedW / 1280.0);

        if (recipe.brightness != 0 || recipe.contrast != 0 || recipe.saturation != 0)
            ApplyColorAdjustments(working, recipe.brightness, recipe.contrast, recipe.saturation);

        if (recipe.globalBlurPx > 0)
        {
            int rad = Math.Max(1, (int)Math.Round(recipe.globalBlurPx * pxScale));
            BlurBitmapRgb(working, rad);
        }

        if (recipe.vignette > 0)
            ApplyVignette(working, recipe.vignette);

        if (applyCrop && includeRegions && recipe.regions.Count > 0)
        {
            foreach (var region in recipe.regions)
                CompositeScrimRegion(working, region, pxScale);
        }

        return working;
    }

    public static (int Width, int Height) GetOutputDimensions(int srcW, int srcH, ImageEditRecipe recipe)
    {
        bool swap = ((recipe.rotationDeg % 360) + 360) % 360 is 90 or 270;
        int tw = swap ? srcH : srcW;
        int th = swap ? srcW : srcH;
        double cx = Math.Clamp(recipe.cropX, 0.0, 0.98);
        double cy = Math.Clamp(recipe.cropY, 0.0, 0.98);
        double cw = Math.Clamp(recipe.cropW, 0.02, 1.0 - cx);
        double ch = Math.Clamp(recipe.cropH, 0.02, 1.0 - cy);
        return (Math.Max(1, (int)Math.Round(tw * cw)), Math.Max(1, (int)Math.Round(th * ch)));
    }

    public static (string EffectiveSourcePath, ImageEditRecipe Recipe) LoadForEdit(string imagePath, string backgroundsDir)
    {
        string sidecar = Path.ChangeExtension(imagePath, null) + ".edit.json";
        if (File.Exists(sidecar))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<ImageEditRecipe>(File.ReadAllText(sidecar),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded != null && !string.IsNullOrWhiteSpace(loaded.sourceFile))
                {
                    string safeName = Path.GetFileName(loaded.sourceFile);
                    string origPath = Path.Combine(backgroundsDir, safeName);
                    if (File.Exists(origPath))
                    {
                        loaded.sourceFile = safeName;
                        loaded.regions ??= new();
                        return (origPath, loaded);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ImageEditor", $"Failed to read sidecar {sidecar}", ex);
            }
        }
        return (imagePath, new ImageEditRecipe { sourceFile = Path.GetFileName(imagePath) });
    }

    public static string SaveEditedImage(string sourceImagePath, string backgroundsDir, string pageTag, ImageEditRecipe recipe)
    {
        Directory.CreateDirectory(backgroundsDir);
        string safeTag = string.IsNullOrWhiteSpace(pageTag) ? "bg" : pageTag.ToLowerInvariant();
        string stamp = Guid.NewGuid().ToString("N")[..8];
        string fileName = $"{safeTag}-ed-{stamp}.png";
        string outPath = Path.Combine(backgroundsDir, fileName);
        string sidecarPath = Path.ChangeExtension(outPath, null) + ".edit.json";

        using var src = LoadBitmapCopy(sourceImagePath);
        using var rendered = Render(src, recipe, maxDimension: 0, applyCrop: true);
        string tempPng = outPath + ".tmp";
        rendered.Save(tempPng, ImageFormat.Png);
        File.Move(tempPng, outPath, overwrite: true);

        var savedRecipe = recipe.Clone();
        savedRecipe.sourceFile = Path.GetFileName(sourceImagePath);
        string json = JsonSerializer.Serialize(savedRecipe, new JsonSerializerOptions { WriteIndented = true });
        EffectFiles.AtomicWrite(sidecarPath, json);
        return fileName;
    }

    public static System.Windows.Rect ComputeSteamCoverViewportRect(int outW, int outH, int guideW, int guideH, string? bgPosition)
    {
        if (outW <= 0 || outH <= 0 || guideW <= 0 || guideH <= 0)
            return System.Windows.Rect.Empty;

        double vpW = guideW;
        double vpH = guideH;
        double coverScale = Math.Max(vpW / outW, vpH / outH);
        double rw = outW * coverScale;
        double rh = outH * coverScale;

        double posX = 0.5, posY = 0.5;
        string[] parts = (bgPosition ?? "center center")
            .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 1)
        {
            posX = parts[0].ToLowerInvariant() switch
            {
                "left" => 0.0,
                "right" => 1.0,
                _ => 0.5
            };
        }
        if (parts.Length >= 2)
        {
            posY = parts[1].ToLowerInvariant() switch
            {
                "top" => 0.0,
                "bottom" => 1.0,
                _ => 0.5
            };
        }

        double vx = (rw - vpW) * posX / rw;
        double vy = (rh - vpH) * posY / rh;
        double vw = vpW / rw;
        double vh = vpH / rh;
        return new System.Windows.Rect(vx, vy, vw, vh);
    }

    public static Bitmap BitmapSourceToGdiBitmap(BitmapSource source)
    {
        var bgra = source.Format == System.Windows.Media.PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int w = Math.Max(1, bgra.PixelWidth);
        int h = Math.Max(1, bgra.PixelHeight);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] buf = new byte[stride * h];
            bgra.CopyPixels(buf, stride, 0);
            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    public static Bitmap RenderScrimsLayer(Bitmap baseWallpaper, ImageEditRecipe recipe)
    {
        int tw = baseWallpaper.Width;
        int th = baseWallpaper.Height;
        var scrimBmp = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        double pxScale = Math.Max(0.25, tw / 1280.0);

        foreach (var r in recipe.regions)
        {
            if (r.opacity <= 0 && r.backdropBlurPx <= 0) continue;
            var (roiRect, mask, blurRad) = BuildRegionMask(r, tw, th, pxScale);
            if (roiRect.Width <= 0 || roiRect.Height <= 0 || mask.Length == 0) continue;

            byte[]? blurredRgb = null;
            if (blurRad > 0)
            {
                using var sub = new Bitmap(roiRect.Width, roiRect.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(sub))
                    g.DrawImage(baseWallpaper, new Rectangle(0, 0, roiRect.Width, roiRect.Height), roiRect, GraphicsUnit.Pixel);
                BlurBitmapRgb(sub, blurRad);
                var sData = sub.LockBits(new Rectangle(0, 0, roiRect.Width, roiRect.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    blurredRgb = new byte[Math.Abs(sData.Stride) * roiRect.Height];
                    Marshal.Copy(sData.Scan0, blurredRgb, 0, blurredRgb.Length);
                }
                finally
                {
                    sub.UnlockBits(sData);
                }
            }

            Color tint = ParseHexColor(r.colorHex, Color.FromArgb(8, 13, 20));
            double scrimAlphaScale = Math.Clamp(r.opacity, 0, 100) / 100.0;

            var tData = scrimBmp.LockBits(roiRect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(tData.Stride);
                byte[] sbuf = new byte[stride * roiRect.Height];
                Marshal.Copy(tData.Scan0, sbuf, 0, sbuf.Length);

                int roiW = roiRect.Width;
                int roiH = roiRect.Height;
                int blurStride = blurredRgb != null ? roiW * 4 : 0;

                for (int y = 0; y < roiH; y++)
                {
                    int row = y * stride;
                    int mRow = y * roiW;
                    int bRow = y * blurStride;
                    for (int x = 0; x < roiW; x++)
                    {
                        byte m = mask[mRow + x];
                        if (m == 0) continue;
                        double mf = m / 255.0;

                        double srcB, srcG, srcR, sa;
                        if (blurredRgb != null)
                        {
                            int bi = bRow + x * 4;
                            srcB = blurredRgb[bi] * (1.0 - scrimAlphaScale) + tint.B * scrimAlphaScale;
                            srcG = blurredRgb[bi + 1] * (1.0 - scrimAlphaScale) + tint.G * scrimAlphaScale;
                            srcR = blurredRgb[bi + 2] * (1.0 - scrimAlphaScale) + tint.R * scrimAlphaScale;
                            sa = mf;
                        }
                        else
                        {
                            srcB = tint.B;
                            srcG = tint.G;
                            srcR = tint.R;
                            sa = mf * scrimAlphaScale;
                        }
                        if (sa <= 0) continue;

                        int si = row + x * 4;
                        double dstA = sbuf[si + 3] / 255.0;
                        double outA = sa + dstA * (1.0 - sa);
                        if (outA <= 0) continue;
                        double invSa = 1.0 - sa;
                        sbuf[si] = ClampByte((srcB * sa + sbuf[si] * dstA * invSa) / outA);
                        sbuf[si + 1] = ClampByte((srcG * sa + sbuf[si + 1] * dstA * invSa) / outA);
                        sbuf[si + 2] = ClampByte((srcR * sa + sbuf[si + 2] * dstA * invSa) / outA);
                        sbuf[si + 3] = ClampByte(outA * 255.0);
                    }
                }
                Marshal.Copy(sbuf, 0, tData.Scan0, sbuf.Length);
            }
            finally
            {
                scrimBmp.UnlockBits(tData);
            }
        }

        return scrimBmp;
    }

    public static Bitmap RenderAlignedGuideLayer(int outW, int outH, Bitmap guideBitmap, string? bgPosition)
    {
        var canvas = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        var vp = ComputeSteamCoverViewportRect(outW, outH, guideBitmap.Width, guideBitmap.Height, bgPosition);
        if (vp.IsEmpty) return canvas;

        using var g = Graphics.FromImage(canvas);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(guideBitmap, new RectangleF(
            (float)(vp.X * outW),
            (float)(vp.Y * outH),
            (float)(vp.Width * outW),
            (float)(vp.Height * outH)));
        return canvas;
    }

    public static Bitmap CompositeOverlay(Bitmap baseEdited, Bitmap? alignedGuide, double guideOpacity)
    {
        var outBmp = new Bitmap(baseEdited.Width, baseEdited.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(outBmp);
        g.DrawImage(baseEdited, new Rectangle(0, 0, outBmp.Width, outBmp.Height));
        if (alignedGuide != null)
        {
            float alpha = (float)Math.Clamp(guideOpacity, 0.0, 1.0);
            if (alpha > 0.001f)
            {
                using var attrs = new ImageAttributes();
                var cm = new ColorMatrix { Matrix33 = alpha };
                attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(alignedGuide,
                    new Rectangle(0, 0, outBmp.Width, outBmp.Height),
                    0, 0, alignedGuide.Width, alignedGuide.Height,
                    GraphicsUnit.Pixel, attrs);
            }
        }
        return outBmp;
    }

    public static void SaveLayeredPsd(string? sourceImagePath, string destinationPath, ImageEditRecipe recipe,
        Bitmap? guideBitmap, string? bgPosition, double guideOpacity,
        IReadOnlyList<ViewportScrim>? viewportScrims = null)
    {
        bool hasRaster = !string.IsNullOrEmpty(sourceImagePath) && File.Exists(sourceImagePath) &&
            Path.GetExtension(sourceImagePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif";

        Bitmap baseBmp;
        if (hasRaster)
        {
            using var src = LoadBitmapCopy(sourceImagePath!);
            baseBmp = Render(src, recipe, maxDimension: 0, applyCrop: true, includeRegions: false);
        }
        else
        {
            int dw = guideBitmap != null ? guideBitmap.Width : 1280;
            int dh = guideBitmap != null ? guideBitmap.Height : 720;
            baseBmp = new Bitmap(dw, dh, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(baseBmp);
            g.Clear(Color.FromArgb(255, 13, 21, 32));
        }

        using (baseBmp)
        {
            var vpNorm = guideBitmap != null
                ? ComputeSteamCoverViewportRect(baseBmp.Width, baseBmp.Height, guideBitmap.Width, guideBitmap.Height, bgPosition)
                : new System.Windows.Rect(0, 0, 1, 1);

            var exportRecipe = recipe.Clone();
            if (viewportScrims != null && viewportScrims.Count > 0)
                exportRecipe.regions = viewportScrims.Select(s => s.ToImageRegion(vpNorm)).ToList();

            using var scrimBmp = exportRecipe.regions.Count > 0 ? RenderScrimsLayer(baseBmp, exportRecipe) : null;
            using var alignedGuideBmp = guideBitmap != null
                ? RenderAlignedGuideLayer(baseBmp.Width, baseBmp.Height, guideBitmap, bgPosition)
                : null;

            using var editedFull = new Bitmap(baseBmp.Width, baseBmp.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(editedFull))
            {
                g.DrawImage(baseBmp, new Rectangle(0, 0, baseBmp.Width, baseBmp.Height));
                if (scrimBmp != null)
                    g.DrawImage(scrimBmp, new Rectangle(0, 0, baseBmp.Width, baseBmp.Height));
            }
            using var mergedBmp = CompositeOverlay(editedFull, alignedGuideBmp, guideOpacity);

            var layers = new List<PsdLayer>(3)
            {
                new("Wallpaper", "壁纸底图", baseBmp, 255, true)
            };
            if (scrimBmp != null)
                layers.Add(new("Scrims", "局部压暗遮罩", scrimBmp, 255, true));
            if (alignedGuideBmp != null)
                layers.Add(new("Steam_UI_Guide", "Steam 界面参考", alignedGuideBmp, ClampByte(Math.Clamp(guideOpacity, 0.0, 1.0) * 255.0), true));

            PsdExporter.SaveLayeredPsd(destinationPath, layers, mergedBmp);
        }
    }

    public static void SaveOverlayPng(string? sourceImagePath, string destinationPath, ImageEditRecipe recipe,
        Bitmap guideBitmap, string? bgPosition, double guideOpacity,
        IReadOnlyList<ViewportScrim>? viewportScrims = null)
    {
        bool hasRaster = !string.IsNullOrEmpty(sourceImagePath) && File.Exists(sourceImagePath) &&
            Path.GetExtension(sourceImagePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif";

        Bitmap baseBmp;
        if (hasRaster)
        {
            using var src = LoadBitmapCopy(sourceImagePath!);
            baseBmp = Render(src, recipe, maxDimension: 0, applyCrop: true, includeRegions: false);
        }
        else
        {
            baseBmp = new Bitmap(guideBitmap.Width, guideBitmap.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(baseBmp);
            g.Clear(Color.FromArgb(255, 13, 21, 32));
        }

        using (baseBmp)
        {
            var vpNorm = ComputeSteamCoverViewportRect(baseBmp.Width, baseBmp.Height, guideBitmap.Width, guideBitmap.Height, bgPosition);
            var exportRecipe = recipe.Clone();
            if (viewportScrims != null && viewportScrims.Count > 0)
                exportRecipe.regions = viewportScrims.Select(s => s.ToImageRegion(vpNorm)).ToList();

            using var scrimBmp = exportRecipe.regions.Count > 0 ? RenderScrimsLayer(baseBmp, exportRecipe) : null;
            using var editedFull = new Bitmap(baseBmp.Width, baseBmp.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(editedFull))
            {
                g.DrawImage(baseBmp, new Rectangle(0, 0, baseBmp.Width, baseBmp.Height));
                if (scrimBmp != null)
                    g.DrawImage(scrimBmp, new Rectangle(0, 0, baseBmp.Width, baseBmp.Height));
            }
            using var alignedGuideBmp = RenderAlignedGuideLayer(editedFull.Width, editedFull.Height, guideBitmap, bgPosition);
            using var mergedBmp = CompositeOverlay(editedFull, alignedGuideBmp, guideOpacity);
            SavePngAtomic(mergedBmp, destinationPath);
        }
    }

    public static void SaveAlignedGuidePng(int outW, int outH, string destinationPath, Bitmap guideBitmap, string? bgPosition)
    {
        using var alignedGuideBmp = RenderAlignedGuideLayer(Math.Max(1, outW), Math.Max(1, outH), guideBitmap, bgPosition);
        SavePngAtomic(alignedGuideBmp, destinationPath);
    }

    private static void SavePngAtomic(Bitmap bmp, string destinationPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = destinationPath + ".tmp";
        try
        {
            bmp.Save(tmp, ImageFormat.Png);
            File.Move(tmp, destinationPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static void SaveToCustomPath(string sourceImagePath, string destinationPath, ImageEditRecipe recipe)
    {
        using var src = LoadBitmapCopy(sourceImagePath);
        using var rendered = Render(src, recipe, maxDimension: 0, applyCrop: true);
        string ext = Path.GetExtension(destinationPath).ToLowerInvariant();
        var fmt = ext is ".jpg" or ".jpeg" ? ImageFormat.Jpeg
            : ext == ".bmp" ? ImageFormat.Bmp
            : ImageFormat.Png;
        rendered.Save(destinationPath, fmt);
    }

    public static BitmapImage BitmapToBitmapImage(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        var outBmp = new BitmapImage();
        outBmp.BeginInit();
        outBmp.CacheOption = BitmapCacheOption.OnLoad;
        outBmp.StreamSource = ms;
        outBmp.EndInit();
        outBmp.Freeze();
        return outBmp;
    }

    public static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float r = Math.Min(Math.Max(0f, radius), Math.Min(bounds.Width, bounds.Height) * 0.5f);
        if (r < 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }
        float d = r * 2f;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color ParseHexColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return ColorTranslator.FromHtml(hex.Trim());
        }
        catch { }
        return fallback;
    }

    private static (int W, int H) FitWithin(int w, int h, int maxDim)
    {
        if (maxDim <= 0 || (w <= maxDim && h <= maxDim)) return (Math.Max(1, w), Math.Max(1, h));
        double scale = Math.Min(maxDim / (double)w, maxDim / (double)h);
        return (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    private static Bitmap ApplyTransform(Bitmap source, int rotationDeg, bool flipH, bool flipV)
    {
        int norm = ((rotationDeg % 360) + 360) % 360;
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
            g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));

        RotateFlipType rft = norm switch
        {
            90 => RotateFlipType.Rotate90FlipNone,
            180 => RotateFlipType.Rotate180FlipNone,
            270 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        if (rft != RotateFlipType.RotateNoneFlipNone) copy.RotateFlip(rft);
        if (flipH && flipV) copy.RotateFlip(RotateFlipType.RotateNoneFlipXY);
        else if (flipH) copy.RotateFlip(RotateFlipType.RotateNoneFlipX);
        else if (flipV) copy.RotateFlip(RotateFlipType.RotateNoneFlipY);
        return copy;
    }

    private static void ApplyColorAdjustments(Bitmap bmp, int brightness, int contrast, int saturation)
    {
        double bOffset = Math.Clamp(brightness, -50, 50) * 2.55;
        double cFactor = 1.0 + Math.Clamp(contrast, -50, 50) / 55.0;
        if (cFactor < 0.1) cFactor = 0.1;
        double satFactor = 1.0 + Math.Clamp(saturation, -100, 100) / 100.0;

        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int total = Math.Abs(data.Stride) * data.Height;
            byte[] buf = new byte[total];
            Marshal.Copy(data.Scan0, buf, 0, total);
            for (int y = 0; y < data.Height; y++)
            {
                int row = y * data.Stride;
                for (int x = 0; x < data.Width; x++)
                {
                    int i = row + x * 4;
                    double b = buf[i];
                    double g = buf[i + 1];
                    double r = buf[i + 2];

                    if (saturation != 0)
                    {
                        double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                        r = lum + (r - lum) * satFactor;
                        g = lum + (g - lum) * satFactor;
                        b = lum + (b - lum) * satFactor;
                    }
                    if (contrast != 0)
                    {
                        r = (r - 128.0) * cFactor + 128.0;
                        g = (g - 128.0) * cFactor + 128.0;
                        b = (b - 128.0) * cFactor + 128.0;
                    }
                    if (brightness != 0)
                    {
                        r += bOffset;
                        g += bOffset;
                        b += bOffset;
                    }
                    buf[i] = ClampByte(b);
                    buf[i + 1] = ClampByte(g);
                    buf[i + 2] = ClampByte(r);
                }
            }
            Marshal.Copy(buf, 0, data.Scan0, total);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static void ApplyVignette(Bitmap bmp, int vignettePct)
    {
        double strength = Math.Clamp(vignettePct, 0, 100) / 100.0 * 0.85;
        double cx = bmp.Width * 0.5;
        double cy = bmp.Height * 0.5;
        double invRx = cx > 0 ? 1.0 / cx : 1.0;
        double invRy = cy > 0 ? 1.0 / cy : 1.0;

        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int total = Math.Abs(data.Stride) * data.Height;
            byte[] buf = new byte[total];
            Marshal.Copy(data.Scan0, buf, 0, total);
            for (int y = 0; y < data.Height; y++)
            {
                double dy = (y - cy) * invRy;
                double dy2 = dy * dy;
                int row = y * data.Stride;
                for (int x = 0; x < data.Width; x++)
                {
                    double dx = (x - cx) * invRx;
                    double d = Math.Sqrt(dx * dx + dy2) / 1.41421356; // 0 center -> 1 corner
                    double t = Math.Clamp((d - 0.25) / 0.75, 0.0, 1.0);
                    double factor = 1.0 - t * t * strength;
                    int i = row + x * 4;
                    buf[i] = ClampByte(buf[i] * factor);
                    buf[i + 1] = ClampByte(buf[i + 1] * factor);
                    buf[i + 2] = ClampByte(buf[i + 2] * factor);
                }
            }
            Marshal.Copy(buf, 0, data.Scan0, total);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static (Rectangle RoiRect, byte[] Mask, int BlurRad) BuildRegionMask(ImageScrimRegion r, int tw, int th, double pxScale)
    {
        float rx = (float)(Math.Clamp(r.x, -0.5, 1.5) * tw);
        float ry = (float)(Math.Clamp(r.y, -0.5, 1.5) * th);
        float rw = Math.Max(2f, (float)(Math.Clamp(r.w, 0.01, 2.0) * tw));
        float rh = Math.Max(2f, (float)(Math.Clamp(r.h, 0.01, 2.0) * th));

        int feather = r.featherPx <= 0 ? 0 : Math.Max(1, (int)Math.Round(r.featherPx * pxScale));
        int blurRad = r.backdropBlurPx <= 0 ? 0 : Math.Max(1, (int)Math.Round(r.backdropBlurPx * pxScale));
        float corner = (float)Math.Max(0, r.cornerRadiusPx * pxScale);

        int pad = feather * 2 + 4;
        int roiX = Math.Clamp((int)Math.Floor(rx) - pad, 0, tw - 1);
        int roiY = Math.Clamp((int)Math.Floor(ry) - pad, 0, th - 1);
        int roiR = Math.Clamp((int)Math.Ceiling(rx + rw) + pad, roiX + 1, tw);
        int roiB = Math.Clamp((int)Math.Ceiling(ry + rh) + pad, roiY + 1, th);
        int roiW = roiR - roiX;
        int roiH = roiB - roiY;
        if (roiW <= 0 || roiH <= 0) return (Rectangle.Empty, [], 0);

        byte[] mask = new byte[roiW * roiH];
        using (var maskBmp = new Bitmap(roiW, roiH, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(maskBmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var localRect = new RectangleF(rx - roiX, ry - roiY, rw, rh);
                using var brush = new SolidBrush(Color.White);
                if (string.Equals(r.shape, "ellipse", StringComparison.OrdinalIgnoreCase))
                {
                    g.FillEllipse(brush, localRect);
                }
                else
                {
                    using var path = CreateRoundedRectPath(localRect, corner);
                    g.FillPath(brush, path);
                }
            }
            var mData = maskBmp.LockBits(new Rectangle(0, 0, roiW, roiH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] mbuf = new byte[Math.Abs(mData.Stride) * roiH];
                Marshal.Copy(mData.Scan0, mbuf, 0, mbuf.Length);
                for (int y = 0; y < roiH; y++)
                {
                    int row = y * mData.Stride;
                    int dstRow = y * roiW;
                    for (int x = 0; x < roiW; x++)
                        mask[dstRow + x] = mbuf[row + x * 4 + 3];
                }
            }
            finally
            {
                maskBmp.UnlockBits(mData);
            }
        }

        if (feather > 0)
            BoxBlurChannel3Pass(mask, roiW, roiH, feather);

        return (new Rectangle(roiX, roiY, roiW, roiH), mask, blurRad);
    }

    private static void CompositeScrimRegion(Bitmap target, ImageScrimRegion r, double pxScale)
    {
        if (r.opacity <= 0 && r.backdropBlurPx <= 0) return;

        var (roiRect, mask, blurRad) = BuildRegionMask(r, target.Width, target.Height, pxScale);
        int roiW = roiRect.Width;
        int roiH = roiRect.Height;
        if (roiW <= 0 || roiH <= 0 || mask.Length == 0) return;

        // Lock target ROI once for both optional backdrop blur and color scrim compositing
        byte[]? blurredRgb = null;
        if (blurRad > 0)
        {
            using var sub = new Bitmap(roiW, roiH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(sub))
                g.DrawImage(target, new Rectangle(0, 0, roiW, roiH), roiRect, GraphicsUnit.Pixel);
            BlurBitmapRgb(sub, blurRad);
            var sData = sub.LockBits(new Rectangle(0, 0, roiW, roiH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                blurredRgb = new byte[Math.Abs(sData.Stride) * roiH];
                Marshal.Copy(sData.Scan0, blurredRgb, 0, blurredRgb.Length);
            }
            finally
            {
                sub.UnlockBits(sData);
            }
        }

        Color tint = ParseHexColor(r.colorHex, Color.FromArgb(8, 13, 20));
        double scrimAlphaScale = Math.Clamp(r.opacity, 0, 100) / 100.0;

        var tData = target.LockBits(roiRect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(tData.Stride);
            byte[] tbuf = new byte[stride * roiH];
            Marshal.Copy(tData.Scan0, tbuf, 0, tbuf.Length);

            int blurStride = blurredRgb != null ? roiW * 4 : 0;
            for (int y = 0; y < roiH; y++)
            {
                int row = y * stride;
                int mRow = y * roiW;
                int bRow = y * blurStride;
                for (int x = 0; x < roiW; x++)
                {
                    byte m = mask[mRow + x];
                    if (m == 0) continue;
                    double mf = m / 255.0;
                    int i = row + x * 4;
                    double dstB = tbuf[i];
                    double dstG = tbuf[i + 1];
                    double dstR = tbuf[i + 2];

                    if (blurredRgb != null)
                    {
                        int bi = bRow + x * 4;
                        dstB = dstB * (1.0 - mf) + blurredRgb[bi] * mf;
                        dstG = dstG * (1.0 - mf) + blurredRgb[bi + 1] * mf;
                        dstR = dstR * (1.0 - mf) + blurredRgb[bi + 2] * mf;
                    }

                    double sa = mf * scrimAlphaScale;
                    if (sa > 0)
                    {
                        dstB = dstB * (1.0 - sa) + tint.B * sa;
                        dstG = dstG * (1.0 - sa) + tint.G * sa;
                        dstR = dstR * (1.0 - sa) + tint.R * sa;
                    }

                    tbuf[i] = ClampByte(dstB);
                    tbuf[i + 1] = ClampByte(dstG);
                    tbuf[i + 2] = ClampByte(dstR);
                }
            }
            Marshal.Copy(tbuf, 0, tData.Scan0, tbuf.Length);
        }
        finally
        {
            target.UnlockBits(tData);
        }
    }

    private static void BlurBitmapRgb(Bitmap bmp, int radius)
    {
        if (radius <= 0 || bmp.Width <= 1 || bmp.Height <= 1) return;
        int w = bmp.Width;
        int h = bmp.Height;
        int count = w * h;
        byte[] bCh = new byte[count];
        byte[] gCh = new byte[count];
        byte[] rCh = new byte[count];

        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] buf = new byte[stride * h];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int idx = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    bCh[idx + x] = buf[i];
                    gCh[idx + x] = buf[i + 1];
                    rCh[idx + x] = buf[i + 2];
                }
            }

            BoxBlurChannel3Pass(bCh, w, h, radius);
            BoxBlurChannel3Pass(gCh, w, h, radius);
            BoxBlurChannel3Pass(rCh, w, h, radius);

            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int idx = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    buf[i] = bCh[idx + x];
                    buf[i + 1] = gCh[idx + x];
                    buf[i + 2] = rCh[idx + x];
                }
            }
            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static void BoxBlurChannel3Pass(byte[] src, int w, int h, int radius)
    {
        if (radius <= 0 || w <= 1 || h <= 1) return;
        int r = Math.Min(radius, Math.Min(w, h));
        int box = Math.Max(1, (int)Math.Round(r * 0.65));
        byte[] tmp = new byte[src.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurH(src, tmp, w, h, box);
            BoxBlurV(tmp, src, w, h, box);
        }
    }

    private static void BoxBlurH(byte[] src, byte[] dst, int w, int h, int r)
    {
        int diam = r * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int sum = src[row] * (r + 1);
            for (int i = 1; i <= r; i++)
                sum += src[row + Math.Min(i, w - 1)];

            for (int x = 0; x < w; x++)
            {
                dst[row + x] = (byte)(sum / diam);
                int addIdx = Math.Min(x + r + 1, w - 1);
                int subIdx = Math.Max(x - r, 0);
                sum += src[row + addIdx] - src[row + subIdx];
            }
        }
    }

    private static void BoxBlurV(byte[] src, byte[] dst, int w, int h, int r)
    {
        int diam = r * 2 + 1;
        for (int x = 0; x < w; x++)
        {
            int sum = src[x] * (r + 1);
            for (int i = 1; i <= r; i++)
                sum += src[Math.Min(i, h - 1) * w + x];

            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = (byte)(sum / diam);
                int addIdx = Math.Min(y + r + 1, h - 1) * w + x;
                int subIdx = Math.Max(y - r, 0) * w + x;
                sum += src[addIdx] - src[subIdx];
            }
        }
    }

    private static byte ClampByte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)Math.Round(v);
}
