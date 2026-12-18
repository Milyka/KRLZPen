using SkiaSharp;

namespace KRLZPen.Core.Online;

public static class OnlineConfig
{
    public const string FirebaseApiKey = "AIzaSyAX53IDXntMV5onAuAKcDcA5ZbXsYpEXfs";
    public const string ProjectId = "krlz-pen";
    public const string DatabaseUrl = "https://krlz-pen-default-rtdb.europe-west1.firebasedatabase.app";
    public const string WebAppUrl = "https://krlz-pen.web.app";
    public const string FirestoreBaseUrl = "https://firestore.googleapis.com/v1/projects/krlz-pen/databases/(default)/documents";
}

public sealed class OnlineSession
{
    public string Uid { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Tag { get; set; } = "0000";
    public string Handle { get; set; } = string.Empty;
    public string IdToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; set; } = DateTimeOffset.MinValue;
}

public sealed record OnlineFriend(
    string PairId,
    string Uid,
    string DisplayName,
    string Handle);

public sealed record OnlineLobbyInvite(
    string InviteId,
    string LobbyId,
    string LobbyCode,
    string LobbyTitle,
    string HostUid,
    string HostName,
    string HostHandle);

public sealed class OnlineLobbyMeta
{
    public string HostUid { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public bool IsPrivate { get; set; } = true;
    public bool GlobalDrawLocked { get; set; }
    public string ScreenLabel { get; set; } = string.Empty;
    public float AspectRatio { get; set; } = 16f / 9f;
    public long CreatedAt { get; set; }
}

public static class OnlineIdValidator
{
    public static bool IsSafeKey(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128)
            return false;

        foreach (char c in id)
        {
            bool ok = (c >= 'A' && c <= 'Z') ||
                      (c >= 'a' && c <= 'z') ||
                      (c >= '0' && c <= '9') ||
                      c == '_' || c == '-';
            if (!ok)
                return false;
        }
        return true;
    }

    public static string Truncate(string? value, int maxLength, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        string trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}

public sealed class OnlineLobbyMember
{
    public string Uid { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Handle { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#60CDFF";
    public long JoinedAt { get; set; }
}

public sealed class OnlineKickedMember
{
    public string Uid { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long KickedAt { get; set; }
}

public sealed class OnlineStroke
{
    public string Id { get; set; } = string.Empty;
    public string AuthorUid { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string Tool { get; set; } = "pen"; // pen | highlighter | arrow | rect | ellipse
    public SKColor Color { get; set; } = new(0x60, 0xCD, 0xFF);
    public string ColorHex { get; set; } = "#60CDFF";
    public float Width { get; set; } = 4f;
    public float Opacity { get; set; } = 1f;
    public List<SKPoint> Points { get; set; } = []; // Normalized 0..1 coordinates
    public long CreatedAt { get; set; }
}

public sealed class OnlineRemoteCursor
{
    public string Uid { get; set; } = string.Empty;
    public float X { get; set; } // Normalized 0..1
    public float Y { get; set; } // Normalized 0..1
    public string Name { get; set; } = string.Empty;
    public SKColor Color { get; set; } = new(0x60, 0xCD, 0xFF);
    public long UpdatedAt { get; set; }
}

public sealed record OnlineTargetMonitor(
    int Index,
    string Label,
    SKRect LogicalBounds);
