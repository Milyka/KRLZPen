using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace KRLZPen.Core.Security;

public sealed record BuildIntegrityReport(
    bool IsOfficialBuild,
    bool ModifiedBuild,
    string Product,
    string Version,
    string AuthorDisplay,
    string Company,
    string Copyright,
    string RepositoryUrl,
    string BuildTimestampUtc,
    string IdentitySha256,
    string AssemblyShortHash);

/// <summary>
/// Defender-safe, deterministic author provenance and metadata integrity verifier.
/// Computes a SHA-256 fingerprint over the assembly's canonical identity attributes
/// (Product, Company, Copyright, RepositoryUrl) and compares against the official build constant
/// to flag hex-edited or metadata-stripped binaries as ModifiedBuild.
/// </summary>
public static class BuildIntegrityService
{
    public const string OfficialRepositoryUrl = "https://github.com/Milyka/KRLZPen";
    public const string OfficialAuthorHandle = "KRLZ (@Milyka)";
    public const string OfficialAuthorStamp = "KRLZ / @Milyka";

    // Deterministic SHA-256 of:
    // "KRLZ Pen|KRLZ (Milyka)|Copyright (c) 2026 KRLZ (Milyka). All rights reserved.|https://github.com/Milyka/KRLZPen"
    private const string ExpectedIdentitySha256 = "7FE4363F85CBB0E5459C8EAC53D123F533E54A2149182012655DC82F1DC01A9F";

    private static readonly Lazy<BuildIntegrityReport> CachedReport = new(() => InspectAssembly(typeof(BuildIntegrityService).Assembly));

    public static BuildIntegrityReport Current => CachedReport.Value;

    /// <summary>
    /// Precomputes the binary SHA-256 hash on a background thread at app startup so
    /// opening Settings -> About or Ctrl+Shift+Alt+K has zero UI-thread hitch.
    /// </summary>
    public static void WarmUpAsync()
    {
        _ = Task.Run(() => _ = CachedReport.Value);
    }

    public static string ComputeIdentityFingerprint(string product, string company, string copyright, string repositoryUrl)
    {
        string canonical = $"{product}|{company}|{copyright}|{repositoryUrl}";
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(digest);
    }

    public static bool VerifyIdentity(string product, string company, string copyright, string repositoryUrl)
    {
        string actual = ComputeIdentityFingerprint(product, company, copyright, repositoryUrl);
        return string.Equals(actual, ExpectedIdentitySha256, StringComparison.OrdinalIgnoreCase);
    }

    public static BuildIntegrityReport InspectAssembly(Assembly assembly)
    {
        string product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? string.Empty;
        string company = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? string.Empty;
        string copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

        string repoUrl = string.Empty;
        string buildTime = "Unknown";
        foreach (var meta in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(meta.Key, "RepositoryUrl", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(meta.Value))
                repoUrl = meta.Value.Trim();
            else if (string.Equals(meta.Key, "BuildTimestampUtc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(meta.Value))
                buildTime = meta.Value.Trim();
        }

        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "1.0.0";
        int plusIdx = version.IndexOf('+');
        if (plusIdx > 0)
            version = version[..plusIdx];

        string identityHash = ComputeIdentityFingerprint(product, company, copyright, repoUrl);
        bool isOfficial = string.Equals(identityHash, ExpectedIdentitySha256, StringComparison.OrdinalIgnoreCase);
        string binaryShortHash = ComputeRunningBinaryShortHash(assembly);

        return new BuildIntegrityReport(
            IsOfficialBuild: isOfficial,
            ModifiedBuild: !isOfficial,
            Product: string.IsNullOrWhiteSpace(product) ? "KRLZ Pen" : product,
            Version: version,
            AuthorDisplay: OfficialAuthorHandle,
            Company: company,
            Copyright: copyright,
            RepositoryUrl: string.IsNullOrWhiteSpace(repoUrl) ? OfficialRepositoryUrl : repoUrl,
            BuildTimestampUtc: buildTime,
            IdentitySha256: identityHash,
            AssemblyShortHash: binaryShortHash);
    }

    private static string ComputeRunningBinaryShortHash(Assembly assembly)
    {
        try
        {
            string? path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path) &&
                string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                path = null;
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                // Avoid calling Assembly.Location on single-file publish if ProcessPath is unavailable
                string baseDir = AppContext.BaseDirectory;
                string fallback = Path.Combine(baseDir, "KRLZPen.dll");
                path = File.Exists(fallback) ? fallback : null;
            }

            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                byte[] hash = SHA256.HashData(fs);
                return Convert.ToHexString(hash)[..16];
            }
        }
        catch
        {
            // Never throw if host restricts reading executable stream
        }

        string fallbackIdentity = assembly.ManifestModule.ModuleVersionId.ToString("N").ToUpperInvariant();
        return fallbackIdentity[..Math.Min(16, fallbackIdentity.Length)];
    }
}
