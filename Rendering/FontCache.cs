using System.Collections.Concurrent;
using System.Windows.Media;
using SkiaSharp;

namespace KRLZPen.Rendering;

/// <summary>
/// Thread-safe case-insensitive cache for SKTypeface instances plus dynamic enumeration of installed Windows system fonts.
/// </summary>
public static class FontCache
{
    private sealed class FontKeyComparer : IEqualityComparer<(string Family, bool Bold, bool Italic)>
    {
        public static readonly FontKeyComparer Instance = new();

        public bool Equals((string Family, bool Bold, bool Italic) x, (string Family, bool Bold, bool Italic) y) =>
            x.Bold == y.Bold &&
            x.Italic == y.Italic &&
            string.Equals(x.Family, y.Family, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Family, bool Bold, bool Italic) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Family), obj.Bold, obj.Italic);
    }

    private static readonly ConcurrentDictionary<(string Family, bool Bold, bool Italic), SKTypeface> Cache =
        new(FontKeyComparer.Instance);
    private static readonly Lazy<IReadOnlyList<string>> InstalledFamilies = new(LoadInstalledFamilies);

    public static IReadOnlyList<string> InstalledSystemFonts => InstalledFamilies.Value;

    private static IReadOnlyList<string> LoadInstalledFamilies()
    {
        try
        {
            return Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return ["Segoe UI", "Calibri", "Bahnschrift", "Consolas", "Georgia", "Times New Roman", "Impact"];
        }
    }

    public static SKTypeface GetTypeface(string familyName, bool bold, bool italic)
    {
        string keyFamily = string.IsNullOrWhiteSpace(familyName) ? "Segoe UI" : familyName.Trim();
        return Cache.GetOrAdd((keyFamily, bold, italic), static key =>
        {
            var weight = key.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
            var slant = key.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
            var tf = SKTypeface.FromFamilyName(key.Family, weight, SKFontStyleWidth.Normal, slant);
            if (tf is null || (!string.Equals(tf.FamilyName, key.Family, StringComparison.OrdinalIgnoreCase) &&
                               key.Family.Equals("Cascadia Code", StringComparison.OrdinalIgnoreCase)))
            {
                tf?.Dispose();
                tf = SKTypeface.FromFamilyName("Consolas", weight, SKFontStyleWidth.Normal, slant);
            }
            return tf ?? SKTypeface.Default;
        });
    }

    public static SKFont CreateFont(string familyName, float size, bool bold, bool italic)
    {
        var tf = GetTypeface(familyName, bold, italic);
        float safeSize = float.IsFinite(size) ? Math.Clamp(size, 6f, 200f) : 14f;
        return new SKFont(tf, safeSize)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias
        };
    }
}
