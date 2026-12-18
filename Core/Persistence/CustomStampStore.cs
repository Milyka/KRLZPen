using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KRLZPen.Core.Diagnostics;
using SkiaSharp;

namespace KRLZPen.Core.Persistence;

public sealed class CustomStampDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public bool IsPixelArt { get; set; }
    public bool TintWithBrushColor { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long CreatedAtUtcMs { get; set; }
}

/// <summary>
/// Manages user-created custom shapes & stamps (pixel-art grid creations and imported images)
/// stored cleanly in %LocalAppData%\KRLZPen\custom-stamps\ with PNG sprites + index.json.
/// </summary>
public static class CustomStampStore
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly Dictionary<string, SKBitmap> BitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SKImage> ImageCache = new(StringComparer.OrdinalIgnoreCase);
    private static List<CustomStampDefinition>? _cachedList;

    public static event Action? StampsChanged;

    public static string StoreDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KRLZPen",
        "custom-stamps");

    private static string IndexPath => Path.Combine(StoreDirectory, "index.json");

    public static IReadOnlyList<CustomStampDefinition> GetAll()
    {
        lock (Sync)
        {
            if (_cachedList is not null)
                return _cachedList.ToList();

            var list = new List<CustomStampDefinition>();
            try
            {
                if (File.Exists(IndexPath))
                {
                    string json = File.ReadAllText(IndexPath);
                    var loaded = JsonSerializer.Deserialize<List<CustomStampDefinition>>(json, JsonOpts);
                    if (loaded is not null)
                    {
                        foreach (var item in loaded)
                        {
                            if (IsValidFileName(item.FileName) && File.Exists(GetSpritePath(item.FileName)))
                                list.Add(item);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("CustomStampStore.GetAll", ex);
            }

            _cachedList = list;
            return list.ToList();
        }
    }

    public static CustomStampDefinition? GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return GetAll().FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public static SKBitmap? LoadBitmap(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        lock (Sync)
        {
            if (BitmapCache.TryGetValue(id, out var cached) && cached.Handle != IntPtr.Zero && !cached.IsNull)
                return cached;

            var def = GetAll().FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (def is null || !IsValidFileName(def.FileName))
                return null;

            string path = GetSpritePath(def.FileName);
            if (!File.Exists(path))
                return null;

            try
            {
                using var fs = File.OpenRead(path);
                var bmp = SKBitmap.Decode(fs);
                if (bmp is not null)
                {
                    bmp.SetImmutable();
                    BitmapCache[id] = bmp;
                    return bmp;
                }
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("CustomStampStore.LoadBitmap", ex);
            }
            return null;
        }
    }

    /// <summary>
    /// Returns a cached immutable SKImage for zero-allocation 60+ FPS canvas rendering.
    /// </summary>
    public static SKImage? LoadImage(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        lock (Sync)
        {
            if (ImageCache.TryGetValue(id, out var cachedImg) && cachedImg.Handle != IntPtr.Zero)
                return cachedImg;
        }

        var bmp = LoadBitmap(id);
        if (bmp is null)
            return null;

        lock (Sync)
        {
            if (ImageCache.TryGetValue(id, out var cachedImg) && cachedImg.Handle != IntPtr.Zero)
                return cachedImg;

            var img = SKImage.FromBitmap(bmp);
            if (img is not null)
                ImageCache[id] = img;
            return img;
        }
    }

    public static BitmapSource? LoadThumbnailWpf(string id)
    {
        var bmp = LoadBitmap(id);
        if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0)
            return null;

        try
        {
            using var bgra = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(bgra))
            {
                c.Clear(SKColors.Transparent);
                c.DrawBitmap(bmp, 0, 0);
            }

            int stride = bgra.RowBytes;
            var src = BitmapSource.Create(
                bgra.Width,
                bgra.Height,
                96,
                96,
                PixelFormats.Pbgra32,
                null,
                bgra.GetPixels(),
                stride * bgra.Height,
                stride);
            src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
    }

    public static bool HasVisiblePixels(SKBitmap? bitmap, byte alphaThreshold = 15)
    {
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return false;

        if (bitmap.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888)
        {
            ReadOnlySpan<byte> bytes = bitmap.GetPixelSpan();
            for (int i = 3; i < bytes.Length; i += 4)
            {
                if (bytes[i] >= alphaThreshold)
                    return true;
            }
            return false;
        }

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Alpha >= alphaThreshold)
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Saves a newly created or edited pixel-art / imported image stamp to disk atomically.
    /// Rejects completely transparent/invisible sprites.
    /// </summary>
    public static CustomStampDefinition? SaveStamp(
        SKBitmap sprite,
        string name,
        bool isPixelArt,
        bool tintWithBrushColor,
        string? existingId = null)
    {
        if (sprite is null || sprite.Width <= 0 || sprite.Height <= 0 || !HasVisiblePixels(sprite))
            return null;

        try
        {
            Directory.CreateDirectory(StoreDirectory);
            string id = !string.IsNullOrWhiteSpace(existingId) && IsValidFileName($"{existingId}.png")
                ? existingId.Trim()
                : $"cs_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}_{Guid.NewGuid().ToString("N")[..6]}";

            string fileName = $"{id}.png";
            string spritePath = GetSpritePath(fileName);
            string tmpSprite = $"{spritePath}.{Guid.NewGuid():N}.tmp";

            byte[] pngBytes;
            using (var img = SKImage.FromBitmap(sprite))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            {
                if (data is null) return null;
                pngBytes = data.ToArray();
            }

            string cleanName = string.IsNullOrWhiteSpace(name) ? "Custom Shape" : name.Trim();
            if (cleanName.Length > 36) cleanName = cleanName[..36];

            var def = new CustomStampDefinition
            {
                Id = id,
                Name = cleanName,
                FileName = fileName,
                IsPixelArt = isPixelArt,
                TintWithBrushColor = tintWithBrushColor,
                Width = sprite.Width,
                Height = sprite.Height,
                CreatedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            lock (Sync)
            {
                File.WriteAllBytes(tmpSprite, pngBytes);
                File.Move(tmpSprite, spritePath, overwrite: true);

                var list = _cachedList ?? GetAll().ToList();
                list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, def);
                _cachedList = list;

                // Remove old entry from cache without disposing underneath any active render pass
                BitmapCache.Remove(id);
                ImageCache.Remove(id);

                SaveIndexLocked(list);
            }

            StampsChanged?.Invoke();
            return def;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("CustomStampStore.SaveStamp", ex);
            return null;
        }
    }

    /// <summary>
    /// Imports a user-selected image (PNG/JPG/WebP/BMP/ICO) using SKCodec pre-scaling + direct Span pixel scans
    /// (preventing multi-second UI freezes and 400 MB allocations on 4K/8K images), trims empty margins,
    /// and optionally converts to a white alpha-mask silhouette for brush tinting.
    /// </summary>
    public static SKBitmap? PrepareImportedImage(string filePath, bool trimTransparentMargins, bool convertToSilhouetteMask, int maxDim = 384)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            using var fs = File.OpenRead(filePath);
            using var codec = SKCodec.Create(fs);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return null;

            // Pre-downscale gigantic source images (e.g., 4K/8K photos) to <= 1024px during decode!
            int origMax = Math.Max(codec.Info.Width, codec.Info.Height);
            int workingCap = Math.Max(maxDim * 2, 1024);
            SKSizeI decodeSize = codec.Info.Size;
            if (origMax > workingCap)
            {
                float preScale = (float)workingCap / origMax;
                decodeSize = codec.GetScaledDimensions(preScale);
            }

            var decodeInfo = new SKImageInfo(
                Math.Max(1, decodeSize.Width),
                Math.Max(1, decodeSize.Height),
                SKColorType.Bgra8888,
                SKAlphaType.Premul);

            using var norm = new SKBitmap(decodeInfo);
            var result = codec.GetPixels(decodeInfo, norm.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                // Fallback to standard decode + canvas draw if codec doesn't support direct scaling
                fs.Position = 0;
                using var raw = SKBitmap.Decode(fs);
                if (raw is null || raw.Width <= 0 || raw.Height <= 0)
                    return null;
                using var c = new SKCanvas(norm);
                c.Clear(SKColors.Transparent);
                c.DrawBitmap(raw, new SKRect(0, 0, decodeInfo.Width, decodeInfo.Height));
            }

            SKRectI crop = new(0, 0, norm.Width, norm.Height);
            if (trimTransparentMargins)
            {
                int minX = norm.Width, minY = norm.Height, maxX = -1, maxY = -1;
                ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(norm.GetPixelSpan());
                int w = norm.Width;
                int h = norm.Height;
                for (int y = 0; y < h; y++)
                {
                    int rowStart = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        byte alpha = (byte)(pixels[rowStart + x] >> 24);
                        if (alpha > 10)
                        {
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                if (maxX >= minX && maxY >= minY)
                    crop = new SKRectI(minX, minY, maxX + 1, maxY + 1);
            }

            int srcW = Math.Max(1, crop.Width);
            int srcH = Math.Max(1, crop.Height);
            float scale = Math.Min(1f, (float)maxDim / Math.Max(srcW, srcH));
            int dstW = Math.Max(4, (int)MathF.Round(srcW * scale));
            int dstH = Math.Max(4, (int)MathF.Round(srcH * scale));

            var output = new SKBitmap(new SKImageInfo(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var cOut = new SKCanvas(output))
            using (var srcImg = SKImage.FromBitmap(norm))
            {
                cOut.Clear(SKColors.Transparent);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                cOut.DrawImage(srcImg, new SKRect(crop.Left, crop.Top, crop.Right, crop.Bottom), new SKRect(0, 0, dstW, dstH), sampling);
            }

            if (convertToSilhouetteMask)
            {
                Span<byte> outBytes = output.GetPixelSpan();
                bool hasTransparentPixels = false;
                for (int i = 3; i < outBytes.Length; i += 4)
                {
                    if (outBytes[i] < 220)
                    {
                        hasTransparentPixels = true;
                        break;
                    }
                }

                for (int i = 0; i + 3 < outBytes.Length; i += 4)
                {
                    byte b = outBytes[i];
                    byte g = outBytes[i + 1];
                    byte r = outBytes[i + 2];
                    byte a = outBytes[i + 3];

                    if (a > 10)
                    {
                        byte maskA;
                        if (hasTransparentPixels)
                        {
                            maskA = a;
                        }
                        else
                        {
                            float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
                            maskA = lum > 0.92f ? (byte)0 : (byte)255;
                        }
                        // Premultiplied white (R=G=B=maskA, A=maskA)
                        outBytes[i] = maskA;
                        outBytes[i + 1] = maskA;
                        outBytes[i + 2] = maskA;
                        outBytes[i + 3] = maskA;
                    }
                    else
                    {
                        outBytes[i] = 0;
                        outBytes[i + 1] = 0;
                        outBytes[i + 2] = 0;
                        outBytes[i + 3] = 0;
                    }
                }
            }

            if (!HasVisiblePixels(output))
            {
                output.Dispose();
                return null;
            }

            return output;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("CustomStampStore.PrepareImportedImage", ex);
            return null;
        }
    }

    public static bool DeleteStamp(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        lock (Sync)
        {
            var list = _cachedList ?? GetAll().ToList();
            var match = list.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return false;

            list.Remove(match);
            _cachedList = list;

            try
            {
                string path = GetSpritePath(match.FileName);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }

            SaveIndexLocked(list);
        }

        StampsChanged?.Invoke();
        return true;
    }

    private static void SaveIndexLocked(List<CustomStampDefinition> list)
    {
        try
        {
            Directory.CreateDirectory(StoreDirectory);
            string tmp = $"{IndexPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, JsonOpts));
            File.Move(tmp, IndexPath, overwrite: true);
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("CustomStampStore.SaveIndexLocked", ex);
        }
    }

    private static bool IsValidFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..")) return false;
        return fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetSpritePath(string fileName) => Path.Combine(StoreDirectory, fileName);
}
