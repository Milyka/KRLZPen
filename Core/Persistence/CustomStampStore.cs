using System.IO;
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

    /// <summary>
    /// Saves a newly created or edited pixel-art / imported image stamp to disk atomically.
    /// </summary>
    public static CustomStampDefinition? SaveStamp(
        SKBitmap sprite,
        string name,
        bool isPixelArt,
        bool tintWithBrushColor,
        string? existingId = null)
    {
        if (sprite is null || sprite.Width <= 0 || sprite.Height <= 0)
            return null;

        try
        {
            Directory.CreateDirectory(StoreDirectory);
            string id = !string.IsNullOrWhiteSpace(existingId) && IsValidFileName($"{existingId}.png")
                ? existingId.Trim()
                : $"cs_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}_{Guid.NewGuid().ToString("N")[..6]}";

            string fileName = $"{id}.png";
            string spritePath = GetSpritePath(fileName);
            string tmpSprite = spritePath + ".tmp";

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
    /// Imports a user-selected image (PNG/JPG/WebP/BMP/ICO), resizes to max 384px, optionally trims
    /// empty transparent margins and optionally converts it to a white alpha-mask silhouette for tinting.
    /// </summary>
    public static SKBitmap? PrepareImportedImage(string filePath, bool trimTransparentMargins, bool convertToSilhouetteMask, int maxDim = 384)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            using var raw = SKBitmap.Decode(filePath);
            if (raw is null || raw.Width <= 0 || raw.Height <= 0)
                return null;

            // Normalize to Bgra8888 Premul
            using var norm = new SKBitmap(new SKImageInfo(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(norm))
            {
                c.Clear(SKColors.Transparent);
                c.DrawBitmap(raw, 0, 0);
            }

            SKRectI crop = new(0, 0, norm.Width, norm.Height);
            if (trimTransparentMargins)
            {
                int minX = norm.Width, minY = norm.Height, maxX = -1, maxY = -1;
                for (int y = 0; y < norm.Height; y++)
                {
                    for (int x = 0; x < norm.Width; x++)
                    {
                        if (norm.GetPixel(x, y).Alpha > 10)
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
                // Detect if the image already uses alpha transparency (e.g., white icon on transparent PNG).
                // Only strip white background by luminance when the source image is fully opaque (e.g. JPEG/BMP).
                bool hasTransparentPixels = false;
                for (int y = 0; y < output.Height && !hasTransparentPixels; y++)
                {
                    for (int x = 0; x < output.Width; x++)
                    {
                        if (output.GetPixel(x, y).Alpha < 220)
                        {
                            hasTransparentPixels = true;
                            break;
                        }
                    }
                }

                for (int y = 0; y < output.Height; y++)
                {
                    for (int x = 0; x < output.Width; x++)
                    {
                        var px = output.GetPixel(x, y);
                        if (px.Alpha > 10)
                        {
                            byte maskA;
                            if (hasTransparentPixels)
                            {
                                maskA = px.Alpha;
                            }
                            else
                            {
                                float lum = (0.299f * px.Red + 0.587f * px.Green + 0.114f * px.Blue) / 255f;
                                maskA = lum > 0.92f ? (byte)0 : (byte)255;
                            }
                            output.SetPixel(x, y, new SKColor(255, 255, 255, maskA));
                        }
                        else
                        {
                            output.SetPixel(x, y, SKColors.Transparent);
                        }
                    }
                }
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

            // Keep cached SKBitmap intact for already-placed canvas items in the current session,
            // while removing the stamp definition & disk file so it no longer appears in the picker.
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
            string tmp = IndexPath + ".tmp";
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
