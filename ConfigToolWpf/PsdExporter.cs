using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamMhConfigTool;

public sealed record PsdLayer(string AsciiName, string UnicodeName, Bitmap Image, byte Opacity = 255, bool Visible = true);

public static class PsdExporter
{
    private const int MaxDimension = 30000;

    public static void SaveLayeredPsd(string destinationPath, IReadOnlyList<PsdLayer> layers, Bitmap mergedComposite)
    {
        if (layers == null || layers.Count == 0)
            throw new ArgumentException("At least one layer is required.", nameof(layers));
        ArgumentNullException.ThrowIfNull(mergedComposite);

        int w = mergedComposite.Width;
        int h = mergedComposite.Height;
        if (w < 1 || h < 1 || w > MaxDimension || h > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(mergedComposite), $"PSD dimensions must be 1..{MaxDimension} (got {w}x{h}).");

        foreach (var layer in layers)
        {
            if (layer.Image.Width != w || layer.Image.Height != h)
                throw new ArgumentException($"Layer '{layer.AsciiName}' size {layer.Image.Width}x{layer.Image.Height} does not match canvas {w}x{h}.");
        }

        string? dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmpPath = destinationPath + ".tmp";
        try
        {
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                // 1. Header (26 bytes) — pure 8-bit RGB document (channels = 3 so PS creates no extra Alpha 1)
                WriteAscii(fs, "8BPS");
                WriteUInt16BE(fs, 1);           // Version 1 (PSD)
                fs.Write(new byte[6], 0, 6);    // Reserved
                WriteUInt16BE(fs, 3);           // Channels = 3 (R, G, B)
                WriteUInt32BE(fs, (uint)h);     // Height
                WriteUInt32BE(fs, (uint)w);     // Width
                WriteUInt16BE(fs, 8);           // Bit depth
                WriteUInt16BE(fs, 3);           // Color mode = RGB

                // 2. Color Mode Data Section (empty for RGB)
                WriteUInt32BE(fs, 0);

                // 3. Image Resources Section (empty)
                WriteUInt32BE(fs, 0);

                // 4. Layer and Mask Information Section
                byte[] layerInfoBytes = BuildLayerInfoBytes(layers, w, h);
                uint sectionLen = checked((uint)(4 + layerInfoBytes.Length + 4));
                WriteUInt32BE(fs, sectionLen);
                WriteUInt32BE(fs, (uint)layerInfoBytes.Length);
                fs.Write(layerInfoBytes, 0, layerInfoBytes.Length);
                WriteUInt32BE(fs, 0); // Global layer mask info length = 0

                // 5. Image Data Section (merged 3-channel RGB composite, PackBits RLE)
                WriteCompositeImageData(fs, mergedComposite, w, h);
            }

            File.Move(tmpPath, destinationPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static byte[] BuildLayerInfoBytes(IReadOnlyList<PsdLayer> layers, int w, int h)
    {
        var encodedLayers = new List<byte[][]>(layers.Count);
        foreach (var layer in layers)
        {
            var (a, r, g, b) = ExtractPlanes(layer.Image, w, h, includeAlpha: true);
            encodedLayers.Add([
                EncodeLayerChannelPackBits(a!, w, h),
                EncodeLayerChannelPackBits(r, w, h),
                EncodeLayerChannelPackBits(g, w, h),
                EncodeLayerChannelPackBits(b, w, h)
            ]);
        }

        using var ms = new MemoryStream();
        WriteInt16BE(ms, checked((short)layers.Count)); // Positive count = normal bottom-to-top layers

        short[] channelIds = [-1, 0, 1, 2]; // A, R, G, B
        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            var chans = encodedLayers[i];

            WriteInt32BE(ms, 0);          // top
            WriteInt32BE(ms, 0);          // left
            WriteInt32BE(ms, h);          // bottom
            WriteInt32BE(ms, w);          // right
            WriteUInt16BE(ms, 4);         // channel count

            for (int c = 0; c < 4; c++)
            {
                WriteInt16BE(ms, channelIds[c]);
                WriteUInt32BE(ms, (uint)chans[c].Length);
            }

            WriteAscii(ms, "8BIM");       // Blend mode signature
            WriteAscii(ms, "norm");       // Normal blend mode
            ms.WriteByte(layer.Opacity);  // Opacity 0..255
            ms.WriteByte(0);              // Clipping (base)
            ms.WriteByte(layer.Visible ? (byte)0 : (byte)2); // Flags (bit 1 = hidden)
            ms.WriteByte(0);              // Filler

            byte[] extra = BuildLayerExtraData(layer.AsciiName, layer.UnicodeName);
            WriteUInt32BE(ms, (uint)extra.Length);
            ms.Write(extra, 0, extra.Length);
        }

        for (int i = 0; i < encodedLayers.Count; i++)
        {
            for (int c = 0; c < 4; c++)
                ms.Write(encodedLayers[i][c], 0, encodedLayers[i][c].Length);
        }

        if ((ms.Length & 1) != 0)
            ms.WriteByte(0);

        return ms.ToArray();
    }

    private static byte[] BuildLayerExtraData(string asciiName, string unicodeName)
    {
        using var ms = new MemoryStream();
        WriteUInt32BE(ms, 0); // Layer mask data length
        WriteUInt32BE(ms, 0); // Blending ranges length

        // Pascal string padded to a multiple of 4 bytes total
        string cleanAscii = ToSafeAsciiName(asciiName);
        byte[] asciiBytes = Encoding.ASCII.GetBytes(cleanAscii);
        if (asciiBytes.Length > 255) asciiBytes = asciiBytes[..255];
        ms.WriteByte((byte)asciiBytes.Length);
        ms.Write(asciiBytes, 0, asciiBytes.Length);
        int pascalTotal = 1 + asciiBytes.Length;
        int pascalPad = (4 - (pascalTotal & 3)) & 3;
        for (int i = 0; i < pascalPad; i++) ms.WriteByte(0);

        // 'luni' Unicode layer name tagged block (UTF-16BE, padded to multiple of 4 bytes)
        string uni = string.IsNullOrEmpty(unicodeName) ? cleanAscii : unicodeName;
        byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(uni);
        int charCount = uni.Length;
        int uniPadBytes = (charCount & 1) != 0 ? 2 : 0;
        uint luniLen = checked((uint)(4 + utf16.Length + uniPadBytes));

        WriteAscii(ms, "8BIM");
        WriteAscii(ms, "luni");
        WriteUInt32BE(ms, luniLen);
        WriteUInt32BE(ms, (uint)charCount);
        ms.Write(utf16, 0, utf16.Length);
        for (int i = 0; i < uniPadBytes; i++) ms.WriteByte(0);

        return ms.ToArray();
    }

    private static string ToSafeAsciiName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Layer";
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            if (ch >= 0x20 && ch <= 0x7E) sb.Append(ch);
            else sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "Layer";
    }

    private static (byte[]? A, byte[] R, byte[] G, byte[] B) ExtractPlanes(Bitmap bmp, int w, int h, bool includeAlpha)
    {
        int count = w * h;
        byte[]? a = includeAlpha ? new byte[count] : null;
        byte[] r = new byte[count];
        byte[] g = new byte[count];
        byte[] b = new byte[count];

        Bitmap? converted = null;
        Bitmap src = bmp;
        if (bmp.PixelFormat != PixelFormat.Format32bppArgb)
        {
            converted = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var gfx = Graphics.FromImage(converted);
            gfx.DrawImage(bmp, new Rectangle(0, 0, w, h));
            src = converted;
        }

        try
        {
            var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                byte[] buf = new byte[stride * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int dst = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int i = row + x * 4;
                        b[dst + x] = buf[i];
                        g[dst + x] = buf[i + 1];
                        r[dst + x] = buf[i + 2];
                        if (a != null) a[dst + x] = buf[i + 3];
                    }
                }
            }
            finally
            {
                src.UnlockBits(data);
            }
        }
        finally
        {
            converted?.Dispose();
        }

        return (a, r, g, b);
    }

    private static byte[] EncodeLayerChannelPackBits(byte[] plane, int w, int h)
    {
        var rows = new byte[h][];
        int dataBytes = 0;
        for (int y = 0; y < h; y++)
        {
            byte[] encoded = PackBitsEncodeRow(plane.AsSpan(y * w, w));
            rows[y] = encoded;
            dataBytes += encoded.Length;
        }

        using var ms = new MemoryStream(2 + h * 2 + dataBytes);
        WriteUInt16BE(ms, 1); // Compression = PackBits RLE
        for (int y = 0; y < h; y++)
            WriteUInt16BE(ms, checked((ushort)rows[y].Length));
        for (int y = 0; y < h; y++)
            ms.Write(rows[y], 0, rows[y].Length);
        return ms.ToArray();
    }

    private static void WriteCompositeImageData(Stream dst, Bitmap merged, int w, int h)
    {
        var (_, r, g, b) = ExtractPlanes(merged, w, h, includeAlpha: false);
        byte[][] planes = [r, g, b];
        var allRows = new List<byte[]>(3 * h);
        for (int c = 0; c < 3; c++)
        {
            byte[] plane = planes[c];
            for (int y = 0; y < h; y++)
                allRows.Add(PackBitsEncodeRow(plane.AsSpan(y * w, w)));
        }

        // Image Data section: ONE compression flag, then ALL 3*H row counts, then ALL 3*H rows
        WriteUInt16BE(dst, 1);
        for (int i = 0; i < allRows.Count; i++)
            WriteUInt16BE(dst, checked((ushort)allRows[i].Length));
        for (int i = 0; i < allRows.Count; i++)
            dst.Write(allRows[i], 0, allRows[i].Length);
    }

    internal static byte[] PackBitsEncodeRow(ReadOnlySpan<byte> row)
    {
        if (row.Length == 0) return [];
        var outBytes = new List<byte>(row.Length);
        int i = 0;
        while (i < row.Length)
        {
            // Check for a run of >= 3 identical bytes
            int run = 1;
            while (i + run < row.Length && run < 128 && row[i + run] == row[i])
                run++;

            if (run >= 3)
            {
                outBytes.Add((byte)(257 - run));
                outBytes.Add(row[i]);
                i += run;
                continue;
            }

            // Collect literals up to 128 bytes, stopping before a run of >= 3 identical bytes
            int litStart = i;
            i += run;
            while (i < row.Length && i - litStart < 128)
            {
                if (i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2])
                    break;
                i++;
            }
            int litLen = i - litStart;
            outBytes.Add((byte)(litLen - 1));
            for (int k = 0; k < litLen; k++)
                outBytes.Add(row[litStart + k]);
        }
        return [.. outBytes];
    }

    internal static byte[] PackBitsDecodeRow(ReadOnlySpan<byte> encoded, int expectedWidth)
    {
        byte[] dst = new byte[expectedWidth];
        int srcPos = 0;
        int dstPos = 0;
        while (srcPos < encoded.Length && dstPos < expectedWidth)
        {
            sbyte header = unchecked((sbyte)encoded[srcPos++]);
            if (header >= 0)
            {
                int count = header + 1;
                for (int k = 0; k < count && srcPos < encoded.Length && dstPos < expectedWidth; k++)
                    dst[dstPos++] = encoded[srcPos++];
            }
            else if (header > -128)
            {
                int count = 1 - header;
                if (srcPos >= encoded.Length) break;
                byte val = encoded[srcPos++];
                for (int k = 0; k < count && dstPos < expectedWidth; k++)
                    dst[dstPos++] = val;
            }
        }
        return dst;
    }

    private static void WriteAscii(Stream s, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }

    private static void WriteInt16BE(Stream s, short val)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteUInt16BE(Stream s, ushort val)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteInt32BE(Stream s, int val)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteUInt32BE(Stream s, uint val)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, val);
        s.Write(buf);
    }
}
