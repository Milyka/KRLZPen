using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using KRLZPen.Core.Diagnostics;
using Microsoft.Win32;
using SkiaSharp;

namespace KRLZPen.Core.Online;

/// <summary>
/// Real-time Firebase Realtime Database SSE client for KRLZ Pen collaborative screen lobbies.
/// Streams friends' strokes, live cursors, members, privacy, mute, and kick updates straight
/// into OverlayWindow or GuestLobbyWindow, plus WebRTC guest signaling for live host video.
/// </summary>
public sealed class LobbySyncService : IDisposable
{
    private const int MaxSsePayloadChars = 4 * 1024 * 1024;
    private const int MaxPatchPathDepth = 8;
    private const int MaxRemoteStrokes = 500;
    private const int MaxPointsPerStroke = 1000;

    private static readonly string[] MemberColors =
    [
        "#60CDFF", "#FF6B8B", "#3DDC84", "#FFC400", "#A78BFA", "#FB923C", "#2DD4BF"
    ];

    private static readonly HashSet<string> AllowedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "pen", "highlighter", "arrow", "rect", "ellipse"
    };

    private static readonly TimeSpan SseKeepAliveTimeout = TimeSpan.FromSeconds(55);
    private static readonly Dictionary<string, string> ServerTimestamp = new() { [".sv"] = "timestamp" };

    private readonly OnlineAuthService _auth;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _sseHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _strokeWriteLock = new(1, 1);
    private readonly HashSet<string> _deletedStrokeIds = new(StringComparer.Ordinal);
    private readonly List<string> _authoredStrokeOrder = [];
    private readonly Dictionary<string, PendingStrokeWrite> _coalescedStrokeWrites = new(StringComparer.Ordinal);

    private CancellationTokenSource? _sseCts;
    private CancellationTokenSource? _signalCts;
    private JsonObject _stateJson = new();
    private List<OnlineTargetMonitor>? _cachedMonitors;
    private IntPtr _cachedOverlayHwnd;
    private bool _displayHooked;
    private int _targetMonitorIndex;
    private int _cursorPutInFlight;
    private (float X, float Y, bool HasPending) _pendingCursor;

    private sealed record PendingStrokeWrite(
        string Code,
        string Tool,
        SKColor Color,
        float Width,
        IReadOnlyList<SKPoint> Points,
        float Opacity);

    public string? ActiveLobbyCode { get; private set; }
    public bool IsConnected => !string.IsNullOrEmpty(ActiveLobbyCode);
    public bool IsHost => Meta is not null && _auth.CurrentSession is not null && Meta.HostUid == _auth.CurrentSession.Uid;
    public bool IsGuest => IsConnected && !IsHost;
    public bool SyncLocalStrokesToLobby { get; set; } = true;

    public int TargetMonitorIndex
    {
        get => _targetMonitorIndex;
        set
        {
            if (_targetMonitorIndex == value) return;
            _targetMonitorIndex = Math.Max(0, value);
            float aspect = GetCachedMonitorAspect(_targetMonitorIndex);
            _ = UpdateHostMonitorAspectAsync(aspect);
            LobbyStateChanged?.Invoke();
        }
    }

    public OnlineLobbyMeta? Meta { get; private set; }
    public IReadOnlyList<OnlineLobbyMember> Members { get; private set; } = [];
    public IReadOnlyDictionary<string, bool> MutedMap { get; private set; } = new Dictionary<string, bool>();
    public IReadOnlyList<OnlineKickedMember> KickedMembers { get; private set; } = [];
    public IReadOnlyList<OnlineStroke> RemoteStrokes { get; private set; } = [];
    public IReadOnlyList<OnlineRemoteCursor> RemoteCursors { get; private set; } = [];

    public bool CanCurrentUserDraw
    {
        get
        {
            if (!IsConnected || _auth.CurrentSession is null) return false;
            if (IsHost) return true;
            if (Meta?.GlobalDrawLocked == true) return false;
            return !MutedMap.TryGetValue(_auth.CurrentSession.Uid, out bool muted) || !muted;
        }
    }

    public event Action? LobbyStateChanged;
    public event Action<string>? LobbyEndedWithNotice;

    // WebRTC Guest Signaling events (fed directly to GuestLobbyWindow's WebView2 video player)
    public event Action<string, string>? SignalOfferReceived; // (type, sdp)
    public event Action<string>? SignalHostIceReceived;       // raw JSON candidate object
    public event Action? SignalCleared;

    public LobbySyncService(OnlineAuthService auth)
    {
        _auth = auth;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayHooked = true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        lock (_stateLock)
        {
            _cachedMonitors = null;
        }
    }

    private float GetCachedMonitorAspect(int index)
    {
        lock (_stateLock)
        {
            if (_cachedMonitors is { Count: > 0 })
            {
                int idx = Math.Clamp(index, 0, _cachedMonitors.Count - 1);
                var b = _cachedMonitors[idx].LogicalBounds;
                if (b.Width > 10f && b.Height > 10f)
                    return Math.Clamp(b.Width / b.Height, 0.3f, 5.0f);
            }
        }
        return GetPhysicalMonitorAspect(index);
    }

    private static float GetPhysicalMonitorAspect(int index)
    {
        var rawRects = new List<(RECT Rect, bool IsPrimary)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
                rawRects.Add((mi.rcMonitor, (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);

        if (rawRects.Count == 0)
            return 16f / 9f;

        rawRects.Sort((a, b) => b.IsPrimary.CompareTo(a.IsPrimary));
        int idx = Math.Clamp(index, 0, rawRects.Count - 1);
        var r = rawRects[idx].Rect;
        float w = r.Right - r.Left;
        float h = r.Bottom - r.Top;
        return (w > 10f && h > 10f) ? Math.Clamp(w / h, 0.3f, 5.0f) : (16f / 9f);
    }

    private async Task UpdateHostMonitorAspectAsync(float aspect)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code))
            return;
        float cleanAspect = float.IsFinite(aspect) ? Math.Clamp(aspect, 0.3f, 5.0f) : (16f / 9f);
        lock (_stateLock)
        {
            if (Meta is not null)
                Meta.AspectRatio = cleanAspect;
        }
        await RtdbPatchAuthedAsync($"lobbies/{code}/state/meta", new { aspectRatio = cleanAspect }).ConfigureAwait(false);
    }

    public static string GenerateLobbyCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> bytes = stackalloc byte[6];
        RandomNumberGenerator.Fill(bytes);
        Span<char> chars = stackalloc char[6];
        for (int i = 0; i < 6; i++)
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        return new string(chars);
    }

    public async Task<(bool Ok, string? Error)> CreateLobbyAsync(string title, bool isPrivate)
    {
        var session = _auth.CurrentSession;
        string? token = await _auth.GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token) || !OnlineIdValidator.IsSafeKey(session.Uid))
            return (false, "Not signed in.");

        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsConnected)
                await DisconnectCoreAsync(deleteIfHost: IsHost).ConfigureAwait(false);

            string code = GenerateLobbyCode();
            string cleanTitle = string.IsNullOrWhiteSpace(title)
                ? $"{session.DisplayName}'s Screen"
                : title.Trim();
            cleanTitle = OnlineIdValidator.Truncate(cleanTitle, 60, "Screen Lobby");

            float aspect = GetCachedMonitorAspect(_targetMonitorIndex);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var metaPayload = new
            {
                hostUid = session.Uid,
                hostName = OnlineIdValidator.Truncate(session.DisplayName, 48, "Host"),
                title = cleanTitle,
                code,
                isPrivate,
                globalDrawLocked = false,
                screenLabel = "Desktop Overlay",
                aspectRatio = aspect,
                createdAt = nowMs
            };

            var memberPayload = new
            {
                uid = session.Uid,
                displayName = OnlineIdValidator.Truncate(session.DisplayName, 48, "Host"),
                handle = OnlineIdValidator.Truncate(session.Handle, 60),
                color = "#60CDFF",
                joinedAt = nowMs
            };

            var (okMeta, metaErr) = await RtdbPutAuthedWithErrorAsync($"lobbies/{code}/state/meta", metaPayload);
            if (!okMeta)
                return (false, $"Failed to create lobby ({metaErr}).");

            await RtdbPutAuthedAsync($"lobbies/{code}/state/members/{session.Uid}", memberPayload);

            lock (_stateLock)
            {
                ResetPerLobbyCachesLocked();
                ActiveLobbyCode = code;
                Meta = new OnlineLobbyMeta
                {
                    HostUid = session.Uid,
                    HostName = OnlineIdValidator.Truncate(session.DisplayName, 48, "Host"),
                    Title = cleanTitle,
                    Code = code,
                    IsPrivate = isPrivate,
                    GlobalDrawLocked = false,
                    ScreenLabel = "Desktop Overlay",
                    AspectRatio = aspect,
                    CreatedAt = nowMs
                };
                Members =
                [
                    new OnlineLobbyMember
                    {
                        Uid = session.Uid,
                        DisplayName = OnlineIdValidator.Truncate(session.DisplayName, 48, "Host"),
                        Handle = OnlineIdValidator.Truncate(session.Handle, 60),
                        ColorHex = "#60CDFF",
                        JoinedAt = nowMs
                    }
                ];
                MutedMap = new Dictionary<string, bool>();
                KickedMembers = [];
                RemoteStrokes = [];
                RemoteCursors = [];
            }

            StartListening(code);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        LobbyStateChanged?.Invoke();
        return (true, null);
    }

    public async Task<(bool Ok, string? Reason)> JoinLobbyAsync(string rawCode)
    {
        var session = _auth.CurrentSession;
        string? token = await _auth.GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token) || !OnlineIdValidator.IsSafeKey(session.Uid))
            return (false, "not_signed_in");

        string code = new string(rawCode.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (code.Length < 6 || code.Length > 12 || !OnlineIdValidator.IsSafeKey(code))
            return (false, "not_found");

        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsConnected)
                await DisconnectCoreAsync(deleteIfHost: IsHost).ConfigureAwait(false);

            // Check kicked first
            var kickedNode = await RtdbGetAuthedAsync($"lobbies/{code}/kicked/{session.Uid}");
            if (kickedNode is not null)
                return (false, "kicked");

            var metaNode = await RtdbGetAuthedAsync($"lobbies/{code}/state/meta");
            if (metaNode is not JsonObject metaObj)
                return (false, "private_or_not_found");

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string colorHex = PickColorForUid(session.Uid);
            var memberPayload = new
            {
                uid = session.Uid,
                displayName = OnlineIdValidator.Truncate(session.DisplayName, 48, "User"),
                handle = OnlineIdValidator.Truncate(session.Handle, 60),
                color = colorHex,
                joinedAt = nowMs
            };

            bool joined = await RtdbPutAuthedAsync($"lobbies/{code}/state/members/{session.Uid}", memberPayload);
            if (!joined)
                return (false, "private_no_invite");

            lock (_stateLock)
            {
                ResetPerLobbyCachesLocked();
                ActiveLobbyCode = code;
                float rawAspect = ReadFloat(metaObj, "aspectRatio", 16f / 9f);
                Meta = new OnlineLobbyMeta
                {
                    HostUid = OnlineIdValidator.Truncate(ReadStr(metaObj, "hostUid"), 128),
                    HostName = OnlineIdValidator.Truncate(ReadStr(metaObj, "hostName"), 48, "Host"),
                    Title = OnlineIdValidator.Truncate(ReadStr(metaObj, "title"), 60, code),
                    Code = code,
                    IsPrivate = ReadBool(metaObj, "isPrivate", true),
                    GlobalDrawLocked = ReadBool(metaObj, "globalDrawLocked", false),
                    ScreenLabel = OnlineIdValidator.Truncate(ReadStr(metaObj, "screenLabel"), 48),
                    AspectRatio = Math.Clamp(rawAspect, 0.3f, 5.0f),
                    CreatedAt = ReadLong(metaObj, "createdAt")
                };
                Members =
                [
                    new OnlineLobbyMember
                    {
                        Uid = session.Uid,
                        DisplayName = OnlineIdValidator.Truncate(session.DisplayName, 48, "User"),
                        Handle = OnlineIdValidator.Truncate(session.Handle, 60),
                        ColorHex = colorHex,
                        JoinedAt = nowMs
                    }
                ];
                MutedMap = new Dictionary<string, bool>();
                KickedMembers = [];
                RemoteStrokes = [];
                RemoteCursors = [];
            }

            StartListening(code);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        LobbyStateChanged?.Invoke();
        return (true, null);
    }

    public async Task DisconnectAsync(bool deleteIfHost)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectCoreAsync(deleteIfHost).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
        LobbyStateChanged?.Invoke();
    }

    private async Task DisconnectCoreAsync(bool deleteIfHost)
    {
        string? code;
        bool wasHost;
        OnlineSession? session = _auth.CurrentSession;

        StopListening();
        StopGuestSignalListener();

        lock (_stateLock)
        {
            code = ActiveLobbyCode;
            wasHost = Meta is not null && session is not null && Meta.HostUid == session.Uid;

            ActiveLobbyCode = null;
            _stateJson = new JsonObject();
            Meta = null;
            Members = [];
            MutedMap = new Dictionary<string, bool>();
            KickedMembers = [];
            RemoteStrokes = [];
            RemoteCursors = [];
            ResetPerLobbyCachesLocked();
        }

        if (!string.IsNullOrEmpty(code) && OnlineIdValidator.IsSafeKey(code) && session is not null && OnlineIdValidator.IsSafeKey(session.Uid))
        {
            if (wasHost && deleteIfHost)
            {
                await RtdbDeleteAuthedAsync($"lobbies/{code}").ConfigureAwait(false);
            }
            else
            {
                await Task.WhenAll(
                    RtdbDeleteAuthedAsync($"lobbies/{code}/state/members/{session.Uid}"),
                    RtdbDeleteAuthedAsync($"lobbies/{code}/state/cursors/{session.Uid}"),
                    RtdbDeleteAuthedAsync($"lobbies/{code}/signals/{session.Uid}")).ConfigureAwait(false);
            }
        }
    }

    private void ResetPerLobbyCachesLocked()
    {
        _deletedStrokeIds.Clear();
        _authoredStrokeOrder.Clear();
        _coalescedStrokeWrites.Clear();
        _pendingCursor = default;
    }

    public async Task SetPrivacyAsync(bool isPrivate)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code)) return;
        await RtdbPatchAuthedAsync($"lobbies/{code}/state/meta", new { isPrivate }).ConfigureAwait(false);
    }

    public async Task SetGlobalDrawLockedAsync(bool locked)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code)) return;
        await RtdbPatchAuthedAsync($"lobbies/{code}/state/meta", new { globalDrawLocked = locked }).ConfigureAwait(false);
    }

    public async Task SetMemberMutedAsync(string targetUid, bool muted)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) || !OnlineIdValidator.IsSafeKey(targetUid))
            return;

        if (muted)
            await RtdbPutAuthedAsync($"lobbies/{code}/state/muted/{targetUid}", true);
        else
            await RtdbDeleteAuthedAsync($"lobbies/{code}/state/muted/{targetUid}");
    }

    public async Task KickMemberAsync(OnlineLobbyMember member)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) || !OnlineIdValidator.IsSafeKey(member.Uid))
            return;

        await RtdbPutAuthedAsync($"lobbies/{code}/kicked/{member.Uid}", new
        {
            uid = member.Uid,
            displayName = OnlineIdValidator.Truncate(member.DisplayName, 48, "Guest"),
            handle = OnlineIdValidator.Truncate(member.Handle, 60),
            kickedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        await Task.WhenAll(
            RtdbDeleteAuthedAsync($"lobbies/{code}/state/members/{member.Uid}"),
            RtdbDeleteAuthedAsync($"lobbies/{code}/invited/{member.Uid}"),
            RtdbDeleteAuthedAsync($"lobbies/{code}/state/cursors/{member.Uid}"),
            RtdbDeleteAuthedAsync($"lobbies/{code}/signals/{member.Uid}"),
            RtdbDeleteAuthedAsync($"lobbies/{code}/state/muted/{member.Uid}"));

        await RefreshKickedListForHostAsync();
    }

    public async Task RefreshKickedListForHostAsync()
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code))
            return;

        var node = await RtdbGetAuthedAsync($"lobbies/{code}/kicked");
        var kicked = new List<OnlineKickedMember>();
        if (node is JsonObject kObj)
        {
            foreach (var kv in kObj)
            {
                if (!OnlineIdValidator.IsSafeKey(kv.Key) || kv.Value is not JsonObject ko)
                    continue;
                kicked.Add(new OnlineKickedMember
                {
                    Uid = kv.Key,
                    DisplayName = OnlineIdValidator.Truncate(ReadStr(ko, "displayName", kv.Key), 48, kv.Key),
                    KickedAt = ReadLong(ko, "kickedAt")
                });
            }
        }
        kicked.Sort((a, b) => b.KickedAt.CompareTo(a.KickedAt));
        lock (_stateLock)
        {
            if (string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
                KickedMembers = kicked;
        }
        LobbyStateChanged?.Invoke();
    }

    public async Task<bool> InviteUserByUidAsync(string targetUid, bool sendFirestoreBanner = true)
    {
        string? code = ActiveLobbyCode;
        var meta = Meta;
        var session = _auth.CurrentSession;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) ||
            !OnlineIdValidator.IsSafeKey(targetUid) || meta is null || session is null)
        {
            return false;
        }

        await RtdbDeleteAuthedAsync($"lobbies/{code}/kicked/{targetUid}");
        bool okRtdb = await RtdbPutAuthedAsync($"lobbies/{code}/invited/{targetUid}", new
        {
            invitedBy = session.Uid,
            invitedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });

        await RefreshKickedListForHostAsync();

        if (sendFirestoreBanner)
            _ = await _auth.SendFirestoreLobbyInviteAsync(targetUid, code, meta.Title);

        return okRtdb;
    }

    public Task<bool> InviteFriendAsync(OnlineFriend friend) =>
        InviteUserByUidAsync(friend.Uid, sendFirestoreBanner: true);

    public async Task ClearStrokesByAuthorAsync(string authorUid)
    {
        string? code = ActiveLobbyCode;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) || !OnlineIdValidator.IsSafeKey(authorUid))
            return;

        var ids = RemoteStrokes
            .Where(s => s.AuthorUid == authorUid && OnlineIdValidator.IsSafeKey(s.Id))
            .Select(s => s.Id)
            .ToList();

        lock (_stateLock)
        {
            foreach (var id in ids)
            {
                _deletedStrokeIds.Add(id);
                _coalescedStrokeWrites.Remove(id);
                _authoredStrokeOrder.Remove(id);
            }
        }

        await Task.WhenAll(ids.Select(id => RtdbDeleteAuthedAsync($"lobbies/{code}/state/strokes/{id}"))).ConfigureAwait(false);
    }

    public async Task DeleteStrokeAsync(string strokeId)
    {
        string? code = ActiveLobbyCode;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) || !OnlineIdValidator.IsSafeKey(strokeId))
            return;

        lock (_stateLock)
        {
            _deletedStrokeIds.Add(strokeId);
            _coalescedStrokeWrites.Remove(strokeId);
            _authoredStrokeOrder.Remove(strokeId);
        }

        await _strokeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await RtdbDeleteAuthedAsync($"lobbies/{code}/state/strokes/{strokeId}").ConfigureAwait(false);
        }
        finally
        {
            _strokeWriteLock.Release();
        }
    }

    public async Task UndoLastMyStrokeAsync()
    {
        if (string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null)
            return;

        string myUid = _auth.CurrentSession.Uid;
        string? targetId = null;

        lock (_stateLock)
        {
            for (int i = _authoredStrokeOrder.Count - 1; i >= 0; i--)
            {
                string cand = _authoredStrokeOrder[i];
                if (!_deletedStrokeIds.Contains(cand))
                {
                    targetId = cand;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(targetId))
        {
            var last = RemoteStrokes.LastOrDefault(s => s.AuthorUid == myUid && OnlineIdValidator.IsSafeKey(s.Id));
            targetId = last?.Id;
        }

        if (!string.IsNullOrEmpty(targetId))
            await DeleteStrokeAsync(targetId);
    }

    public async Task ClearAllStrokesAsync()
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code))
            return;

        lock (_stateLock)
        {
            _coalescedStrokeWrites.Clear();
            _authoredStrokeOrder.Clear();
        }
        await RtdbDeleteAuthedAsync($"lobbies/{code}/state/strokes").ConfigureAwait(false);
    }

    public static string GenerateStrokeId() =>
        $"d_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}_{RandomNumberGenerator.GetInt32(1000, 9999)}";

    public Task PublishStrokeAsync(string tool, SKColor color, float width, IReadOnlyList<SKPoint> normPoints, float opacity = 1f) =>
        PublishLiveStrokeAsync(GenerateStrokeId(), tool, color, width, normPoints, opacity);

    public async Task PublishLiveStrokeAsync(
        string strokeId,
        string tool,
        SKColor color,
        float width,
        IReadOnlyList<SKPoint> normPoints,
        float opacity = 1f,
        bool bypassSyncFlag = false)
    {
        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if ((!SyncLocalStrokesToLobby && !bypassSyncFlag) ||
            string.IsNullOrEmpty(code) ||
            !OnlineIdValidator.IsSafeKey(code) ||
            !OnlineIdValidator.IsSafeKey(strokeId) ||
            session is null)
        {
            return;
        }
        if (normPoints.Count < 2 || !CanCurrentUserDraw)
            return;

        string safeTool = AllowedTools.Contains(tool) ? tool.ToLowerInvariant() : "pen";
        var snapshotPoints = normPoints is List<SKPoint> ? normPoints.ToArray() : normPoints;

        lock (_stateLock)
        {
            if (_deletedStrokeIds.Contains(strokeId))
                return;
            if (!_authoredStrokeOrder.Contains(strokeId))
                _authoredStrokeOrder.Add(strokeId);

            // Coalesce superseded live snapshots for this strokeId while an earlier PUT is in flight
            _coalescedStrokeWrites[strokeId] = new PendingStrokeWrite(code, safeTool, color, width, snapshotPoints, opacity);
        }

        await _strokeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            PendingStrokeWrite? pending;
            lock (_stateLock)
            {
                if (_deletedStrokeIds.Contains(strokeId) ||
                    !_coalescedStrokeWrites.Remove(strokeId, out pending) ||
                    !string.Equals(ActiveLobbyCode, pending.Code, StringComparison.Ordinal))
                {
                    return;
                }
            }

            if (!CanCurrentUserDraw)
                return;

            // Thin to <= 850 points to stay safely under RTDB 1000-point rule
            var pts = ThinPoints(pending.Points, 850);
            string hex = $"#{pending.Color.Red:X2}{pending.Color.Green:X2}{pending.Color.Blue:X2}";
            float clampedW = float.IsFinite(pending.Width) ? Math.Clamp(pending.Width, 1f, 64f) : 4f;
            float clampedOpacity = float.IsFinite(pending.Opacity) ? Math.Clamp(pending.Opacity, 0.05f, 1f) : 1f;
            string authorName = OnlineIdValidator.Truncate(
                Members.FirstOrDefault(m => m.Uid == session.Uid)?.DisplayName ?? session.DisplayName,
                48,
                "User");

            var payload = new
            {
                id = strokeId,
                authorUid = session.Uid,
                authorName,
                tool = pending.Tool,
                color = hex,
                width = clampedW,
                opacity = clampedOpacity,
                points = pts.Select(p => new
                {
                    x = float.IsFinite(p.X) ? Math.Clamp(p.X, 0f, 1f) : 0f,
                    y = float.IsFinite(p.Y) ? Math.Clamp(p.Y, 0f, 1f) : 0f
                }).ToArray(),
                createdAt = ServerTimestamp
            };

            await RtdbPutAuthedAsync($"lobbies/{pending.Code}/state/strokes/{strokeId}", payload).ConfigureAwait(false);
        }
        finally
        {
            _strokeWriteLock.Release();
        }
    }

    public async Task PublishCursorAsync(float normX, float normY)
    {
        if (!float.IsFinite(normX) || !float.IsFinite(normY))
            return;

        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) || session is null || !OnlineIdValidator.IsSafeKey(session.Uid))
            return;

        lock (_stateLock)
        {
            _pendingCursor = (Math.Clamp(normX, 0f, 1f), Math.Clamp(normY, 0f, 1f), true);
        }

        // Single-flight guard prevents out-of-order cursor HTTPS PUT floods on high-latency links
        if (Interlocked.CompareExchange(ref _cursorPutInFlight, 1, 0) != 0)
            return;

        try
        {
            while (true)
            {
                float cx, cy;
                lock (_stateLock)
                {
                    if (!_pendingCursor.HasPending)
                        break;
                    cx = _pendingCursor.X;
                    cy = _pendingCursor.Y;
                    _pendingCursor = (cx, cy, false);
                }

                code = ActiveLobbyCode;
                session = _auth.CurrentSession;
                if (string.IsNullOrEmpty(code) || session is null)
                    break;

                var myMember = Members.FirstOrDefault(m => m.Uid == session.Uid);
                string colorHex = myMember?.ColorHex ?? PickColorForUid(session.Uid);
                string displayName = OnlineIdValidator.Truncate(myMember?.DisplayName ?? session.DisplayName, 48, "User");
                var payload = new
                {
                    uid = session.Uid,
                    x = cx,
                    y = cy,
                    name = displayName,
                    color = colorHex,
                    updatedAt = ServerTimestamp
                };

                await RtdbPutAuthedAsync($"lobbies/{code}/state/cursors/{session.Uid}", payload).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _cursorPutInFlight, 0);
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // WebRTC Guest Signaling Bridge (used by GuestLobbyWindow's WebView2 player)
    // ──────────────────────────────────────────────────────────────────────────

    public void StartGuestSignalListener()
    {
        StopGuestSignalListener();
        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) ||
            session is null || !OnlineIdValidator.IsSafeKey(session.Uid) || IsHost)
        {
            return;
        }

        string uid = session.Uid;
        var cts = new CancellationTokenSource();
        _signalCts = cts;
        _ = Task.Run(() => RunGuestSignalSseLoopAsync(code, uid, cts));
    }

    public void StopGuestSignalListener()
    {
        var cts = Interlocked.Exchange(ref _signalCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
    }

    public async Task SendGuestAnswerAsync(string sdp)
    {
        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) ||
            session is null || !OnlineIdValidator.IsSafeKey(session.Uid))
        {
            return;
        }

        // Clear any prior renegotiation ICE candidates before posting the fresh SDP answer
        await RtdbDeleteAuthedAsync($"lobbies/{code}/signals/{session.Uid}/guestIce").ConfigureAwait(false);
        await RtdbPutAuthedAsync(
            $"lobbies/{code}/signals/{session.Uid}/answer",
            new { type = "answer", sdp }).ConfigureAwait(false);
    }

    public async Task SendGuestIceAsync(string candidateJson)
    {
        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if (string.IsNullOrEmpty(code) || !OnlineIdValidator.IsSafeKey(code) ||
            session is null || !OnlineIdValidator.IsSafeKey(session.Uid))
        {
            return;
        }

        try
        {
            string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(token)) return;

            string? url = BuildSafeRtdbUrl($"lobbies/{code}/signals/{session.Uid}/guestIce", token);
            if (url is null) return;

            using var content = new StringContent(candidateJson, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(url, content).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                string? fresh = await _auth.GetValidIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fresh))
                {
                    string? retryUrl = BuildSafeRtdbUrl($"lobbies/{code}/signals/{session.Uid}/guestIce", fresh);
                    if (retryUrl is not null)
                    {
                        using var retryContent = new StringContent(candidateJson, Encoding.UTF8, "application/json");
                        using var _ = await _http.PostAsync(retryUrl, retryContent).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LobbySyncService.SendGuestIceAsync", ex);
        }
    }

    private async Task RunGuestSignalSseLoopAsync(string code, string guestUid, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        string? lastOfferSdp = null;
        var seenHostIceKeys = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string? token = await _auth.GetValidIdTokenAsync(false, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(token))
                    {
                        if (!_auth.IsSignedIn || !string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
                            return;
                        await Task.Delay(2500, ct).ConfigureAwait(false);
                        continue;
                    }

                    string? url = BuildSafeRtdbUrl($"lobbies/{code}/signals/{guestUid}", token);
                    if (url is null)
                        return;

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Accept.ParseAdd("text/event-stream");

                    using var resp = await _sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        if (!string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
                            return;
                        string? refreshed = await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(refreshed))
                            return;
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (!resp.IsSuccessStatusCode)
                    {
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    string? eventName = null;
                    var dataBuf = new StringBuilder();

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await ReadLineWithTimeoutAsync(reader, SseKeepAliveTimeout, ct).ConfigureAwait(false);
                        if (line is null)
                            break;

                        if (line.Length == 0)
                        {
                            if (dataBuf.Length > 0)
                            {
                                string payloadStr = dataBuf.ToString();
                                dataBuf.Clear();

                                if (eventName is "put" or "patch")
                                {
                                    ProcessSignalEvent(payloadStr, isPatch: eventName == "patch", ref lastOfferSdp, seenHostIceKeys);
                                }
                                else if (eventName is "auth_revoked" or "cancel")
                                {
                                    if (eventName == "cancel" && !string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
                                        return;
                                    await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                                    break;
                                }
                            }
                            eventName = null;
                            continue;
                        }

                        if (line.StartsWith("event:", StringComparison.Ordinal))
                            eventName = line[6..].Trim();
                        else if (line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            if (dataBuf.Length + line.Length > MaxSsePayloadChars)
                            {
                                dataBuf.Clear();
                                break;
                            }
                            if (dataBuf.Length > 0) dataBuf.Append('\n');
                            dataBuf.Append(line[5..].TrimStart());
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    CrashLogger.LogException("LobbySyncService.RunGuestSignalSseLoopAsync", ex);
                    try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch { return; }
                }
            }
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void ProcessSignalEvent(string jsonData, bool isPatch, ref string? lastOfferSdp, HashSet<string> seenHostIceKeys)
    {
        try
        {
            if (JsonNode.Parse(jsonData) is not JsonObject evt) return;

            string path = evt["path"]?.GetValue<string>() ?? "/";
            JsonNode? data = evt["data"];

            if (path == "/")
            {
                if (data is null)
                {
                    lastOfferSdp = null;
                    seenHostIceKeys.Clear();
                    SignalCleared?.Invoke();
                    return;
                }
                if (data is JsonObject rootObj)
                {
                    if (rootObj["offer"] is JsonObject offerObj)
                    {
                        string sdp = ReadStr(offerObj, "sdp");
                        string type = ReadStr(offerObj, "type", "offer");
                        if (!string.IsNullOrEmpty(sdp) && sdp != lastOfferSdp)
                        {
                            lastOfferSdp = sdp;
                            seenHostIceKeys.Clear();
                            SignalOfferReceived?.Invoke(type, sdp);
                        }
                    }
                    else if (!isPatch && lastOfferSdp is not null)
                    {
                        lastOfferSdp = null;
                        seenHostIceKeys.Clear();
                        SignalCleared?.Invoke();
                    }

                    if (rootObj["hostIce"] is JsonObject iceMap)
                    {
                        foreach (var kv in iceMap)
                        {
                            if (kv.Value is JsonObject candObj && seenHostIceKeys.Add(kv.Key))
                                SignalHostIceReceived?.Invoke(candObj.ToJsonString());
                        }
                    }
                }
            }
            else if (path == "/offer")
            {
                if (data is null)
                {
                    lastOfferSdp = null;
                    seenHostIceKeys.Clear();
                    SignalCleared?.Invoke();
                }
                else if (data is JsonObject offerObj)
                {
                    string sdp = ReadStr(offerObj, "sdp");
                    string type = ReadStr(offerObj, "type", "offer");
                    if (!string.IsNullOrEmpty(sdp) && sdp != lastOfferSdp)
                    {
                        lastOfferSdp = sdp;
                        seenHostIceKeys.Clear();
                        SignalOfferReceived?.Invoke(type, sdp);
                    }
                }
            }
            else if (path == "/hostIce" && data is JsonObject hostIceMap)
            {
                foreach (var kv in hostIceMap)
                {
                    if (kv.Value is JsonObject candObj && seenHostIceKeys.Add(kv.Key))
                        SignalHostIceReceived?.Invoke(candObj.ToJsonString());
                }
            }
            else if (path.StartsWith("/hostIce/", StringComparison.Ordinal) && data is JsonObject singleCand)
            {
                string key = path["/hostIce/".Length..];
                if (seenHostIceKeys.Add(key))
                    SignalHostIceReceived?.Invoke(singleCand.ToJsonString());
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LobbySyncService.ProcessSignalEvent", ex);
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Main Lobby State SSE Stream (`lobbies/{code}/state.json`)
    // ──────────────────────────────────────────────────────────────────────────

    private void StartListening(string code)
    {
        StopListening();
        ActiveLobbyCode = code;
        var cts = new CancellationTokenSource();
        _sseCts = cts;
        _ = Task.Run(() => RunSseLoopAsync(code, cts));
    }

    private void StopListening()
    {
        var cts = Interlocked.Exchange(ref _sseCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
    }

    private async Task NotifyRemoteTerminationAsync(string code, string notice)
    {
        if (!string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
            return;

        await DisconnectAsync(deleteIfHost: false).ConfigureAwait(false);
        LobbyEndedWithNotice?.Invoke(notice);
    }

    private async Task RunSseLoopAsync(string code, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string? token = await _auth.GetValidIdTokenAsync(false, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(token))
                    {
                        if (!_auth.IsSignedIn)
                        {
                            await NotifyRemoteTerminationAsync(code, "closed").ConfigureAwait(false);
                            return;
                        }
                        await Task.Delay(2500, ct).ConfigureAwait(false);
                        continue;
                    }

                    string? url = BuildSafeRtdbUrl($"lobbies/{code}/state", token);
                    if (url is null)
                        return;

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Accept.ParseAdd("text/event-stream");

                    using var resp = await _sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        string? freshToken = await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                        string checkToken = freshToken ?? token;

                        // Check if guest was kicked
                        if (!IsHost && _auth.CurrentSession is not null && OnlineIdValidator.IsSafeKey(_auth.CurrentSession.Uid))
                        {
                            var (_, kicked) = await RtdbGetWithStatusAsync($"lobbies/{code}/kicked/{_auth.CurrentSession.Uid}", checkToken).ConfigureAwait(false);
                            if (kicked is not null)
                            {
                                await NotifyRemoteTerminationAsync(code, "kicked").ConfigureAwait(false);
                                return;
                            }
                        }

                        // Check if the lobby was closed (meta deleted)
                        var metaCheck = await RtdbGetWithStatusAsync($"lobbies/{code}/state/meta", checkToken).ConfigureAwait(false);
                        if ((metaCheck.StatusCode == HttpStatusCode.OK && metaCheck.Node is null) ||
                            string.IsNullOrEmpty(freshToken) ||
                            metaCheck.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                        {
                            await NotifyRemoteTerminationAsync(code, "closed").ConfigureAwait(false);
                            return;
                        }

                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    string? eventName = null;
                    var dataBuf = new StringBuilder();

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await ReadLineWithTimeoutAsync(reader, SseKeepAliveTimeout, ct).ConfigureAwait(false);
                        if (line is null)
                            break;

                        if (line.Length == 0)
                        {
                            if (dataBuf.Length > 0)
                            {
                                string data = dataBuf.ToString();
                                dataBuf.Clear();

                                if (eventName is "put" or "patch")
                                {
                                    bool closed = ApplySseEvent(eventName, data);
                                    if (closed)
                                    {
                                        await NotifyRemoteTerminationAsync(code, "closed").ConfigureAwait(false);
                                        return;
                                    }
                                }
                                else if (eventName == "auth_revoked")
                                {
                                    await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                                    break;
                                }
                                else if (eventName == "cancel")
                                {
                                    string? freshToken = await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                                    string checkToken = freshToken ?? token;
                                    if (!IsHost && _auth.CurrentSession is not null && OnlineIdValidator.IsSafeKey(_auth.CurrentSession.Uid))
                                    {
                                        var (_, kicked) = await RtdbGetWithStatusAsync($"lobbies/{code}/kicked/{_auth.CurrentSession.Uid}", checkToken).ConfigureAwait(false);
                                        if (kicked is not null)
                                        {
                                            await NotifyRemoteTerminationAsync(code, "kicked").ConfigureAwait(false);
                                            return;
                                        }
                                    }

                                    var metaCheck = await RtdbGetWithStatusAsync($"lobbies/{code}/state/meta", checkToken).ConfigureAwait(false);
                                    if ((metaCheck.StatusCode == HttpStatusCode.OK && metaCheck.Node is null) ||
                                        metaCheck.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                                    {
                                        await NotifyRemoteTerminationAsync(code, "closed").ConfigureAwait(false);
                                        return;
                                    }
                                    break;
                                }
                            }
                            eventName = null;
                            continue;
                        }

                        if (line.StartsWith("event:", StringComparison.Ordinal))
                        {
                            eventName = line[6..].Trim();
                        }
                        else if (line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            if (dataBuf.Length + line.Length > MaxSsePayloadChars)
                            {
                                dataBuf.Clear();
                                break;
                            }
                            if (dataBuf.Length > 0) dataBuf.Append('\n');
                            dataBuf.Append(line[5..].TrimStart());
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    CrashLogger.LogException("LobbySyncService.RunSseLoopAsync", ex);
                    try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch { return; }
                }
            }
        }
        finally
        {
            cts.Dispose();
        }
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, TimeSpan timeout, CancellationToken outerCt)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            timeoutCts.CancelAfter(timeout);
            return await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            // Keep-alive missed: force clean SSE reconnect
            return null;
        }
        catch (ObjectDisposedException)
        {
            throw new OperationCanceledException(outerCt);
        }
    }

    private bool ApplySseEvent(string eventName, string jsonData)
    {
        bool lobbyClosed = false;

        lock (_stateLock)
        {
            if (string.IsNullOrEmpty(ActiveLobbyCode))
                return false;

            try
            {
                if (JsonNode.Parse(jsonData) is not JsonObject evt)
                    return false;

                string path = evt["path"]?.GetValue<string>() ?? "/";
                JsonNode? payload = evt["data"];

                if (path == "/")
                {
                    if (eventName == "put")
                    {
                        _stateJson = payload is JsonObject obj
                            ? (JsonObject)obj.DeepClone()
                            : new JsonObject();
                    }
                    else if (eventName == "patch" && payload is JsonObject patchObj)
                    {
                        ApplyPatchObject(_stateJson, patchObj, depth: 0);
                    }
                    RebuildProjectedState();
                }
                else
                {
                    ApplyNodeAtPath(_stateJson, path, payload, isPatch: eventName == "patch");
                    if ((path == "/cursors" || path.StartsWith("/cursors/", StringComparison.Ordinal)) && Meta is not null)
                    {
                        RebuildCursorsLocked();
                    }
                    else
                    {
                        RebuildProjectedState();
                    }
                }

                if (Meta is null)
                    lobbyClosed = true;
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("LobbySyncService.ApplySseEvent", ex);
            }
        }

        if (lobbyClosed)
            return true;

        LobbyStateChanged?.Invoke();
        return false;
    }

    private static void ApplyPatchObject(JsonObject target, JsonObject patchObj, int depth)
    {
        if (depth > MaxPatchPathDepth)
            return;

        foreach (var kv in patchObj)
        {
            if (kv.Key.Contains('/'))
            {
                ApplyNodeAtPath(target, "/" + kv.Key, kv.Value, isPatch: false);
            }
            else if (kv.Value is null)
            {
                target.Remove(kv.Key);
            }
            else
            {
                target[kv.Key] = kv.Value.DeepClone();
            }
        }
    }

    private static void ApplyNodeAtPath(JsonObject root, string path, JsonNode? value, bool isPatch)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Length > MaxPatchPathDepth)
            return;

        JsonObject cur = root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string seg = segments[i];
            if (cur[seg] is not JsonObject next)
            {
                if (value is null) return;
                next = new JsonObject();
                cur[seg] = next;
            }
            cur = next;
        }

        string leaf = segments[^1];
        if (isPatch && value is JsonObject patchObj)
        {
            if (cur[leaf] is not JsonObject existing)
            {
                existing = new JsonObject();
                cur[leaf] = existing;
            }
            ApplyPatchObject(existing, patchObj, segments.Length);
        }
        else if (value is null)
        {
            cur.Remove(leaf);
        }
        else
        {
            cur[leaf] = value.DeepClone();
        }
    }

    private void RebuildProjectedState()
    {
        // Meta
        if (_stateJson["meta"] is JsonObject mObj)
        {
            float rawAspect = ReadFloat(mObj, "aspectRatio", Meta?.AspectRatio ?? (16f / 9f));
            Meta = new OnlineLobbyMeta
            {
                HostUid = OnlineIdValidator.Truncate(ReadStr(mObj, "hostUid"), 128),
                HostName = OnlineIdValidator.Truncate(ReadStr(mObj, "hostName"), 48, "Host"),
                Title = OnlineIdValidator.Truncate(ReadStr(mObj, "title"), 60, ActiveLobbyCode ?? "Lobby"),
                Code = OnlineIdValidator.Truncate(ReadStr(mObj, "code", ActiveLobbyCode ?? ""), 16),
                IsPrivate = ReadBool(mObj, "isPrivate", true),
                GlobalDrawLocked = ReadBool(mObj, "globalDrawLocked", false),
                ScreenLabel = OnlineIdValidator.Truncate(ReadStr(mObj, "screenLabel"), 48),
                AspectRatio = Math.Clamp(rawAspect, 0.3f, 5.0f),
                CreatedAt = ReadLong(mObj, "createdAt")
            };
        }
        else
        {
            Meta = null;
        }

        // Members — strictly bind Uid to RTDB dictionary key kv.Key!
        var members = new List<OnlineLobbyMember>();
        if (_stateJson["members"] is JsonObject memObj)
        {
            foreach (var kv in memObj)
            {
                if (!OnlineIdValidator.IsSafeKey(kv.Key) || kv.Value is not JsonObject mo)
                    continue;
                members.Add(new OnlineLobbyMember
                {
                    Uid = kv.Key,
                    DisplayName = OnlineIdValidator.Truncate(ReadStr(mo, "displayName", "User"), 48, "User"),
                    Handle = OnlineIdValidator.Truncate(ReadStr(mo, "handle"), 60),
                    ColorHex = OnlineIdValidator.Truncate(ReadStr(mo, "color", "#60CDFF"), 12, "#60CDFF"),
                    JoinedAt = ReadLong(mo, "joinedAt")
                });
            }
        }
        members.Sort((a, b) => a.JoinedAt.CompareTo(b.JoinedAt));
        Members = members;

        // Muted
        var muted = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (_stateJson["muted"] is JsonObject mutObj)
        {
            foreach (var kv in mutObj)
            {
                if (!OnlineIdValidator.IsSafeKey(kv.Key))
                    continue;
                if (kv.Value is JsonValue jv && jv.TryGetValue<bool>(out bool isMuted) && isMuted)
                    muted[kv.Key] = true;
            }
        }
        MutedMap = muted;

        // Strokes — strictly bind Id to kv.Key, validate AuthorUid, clamp points to [0, 1], and enforce caps
        var strokes = new List<OnlineStroke>();
        if (_stateJson["strokes"] is JsonObject sObj)
        {
            foreach (var kv in sObj)
            {
                if (strokes.Count >= MaxRemoteStrokes)
                    break;
                if (!OnlineIdValidator.IsSafeKey(kv.Key) || kv.Value is not JsonObject so)
                    continue;

                var pts = new List<SKPoint>();
                if (so["points"] is JsonArray arr)
                {
                    foreach (var pNode in arr)
                    {
                        if (pts.Count >= MaxPointsPerStroke) break;
                        if (pNode is not JsonObject po) continue;
                        float px = Math.Clamp(ReadFloat(po, "x"), 0f, 1f);
                        float py = Math.Clamp(ReadFloat(po, "y"), 0f, 1f);
                        pts.Add(new SKPoint(px, py));
                    }
                }
                else if (so["points"] is JsonObject pMap)
                {
                    foreach (var pkv in pMap.OrderBy(p => int.TryParse(p.Key, out int idx) ? idx : 0))
                    {
                        if (pts.Count >= MaxPointsPerStroke) break;
                        if (pkv.Value is not JsonObject po) continue;
                        float px = Math.Clamp(ReadFloat(po, "x"), 0f, 1f);
                        float py = Math.Clamp(ReadFloat(po, "y"), 0f, 1f);
                        pts.Add(new SKPoint(px, py));
                    }
                }

                if (pts.Count < 2) continue;
                string rawAuthorUid = ReadStr(so, "authorUid");
                string safeAuthorUid = OnlineIdValidator.IsSafeKey(rawAuthorUid) ? rawAuthorUid : string.Empty;
                string colHex = OnlineIdValidator.Truncate(ReadStr(so, "color", "#60CDFF"), 12, "#60CDFF");
                string rawTool = ReadStr(so, "tool", "pen");
                string toolName = AllowedTools.Contains(rawTool) ? rawTool.ToLowerInvariant() : "pen";
                float defaultOpacity = toolName == "highlighter" ? 0.36f : 1f;

                strokes.Add(new OnlineStroke
                {
                    Id = kv.Key,
                    AuthorUid = safeAuthorUid,
                    AuthorName = OnlineIdValidator.Truncate(ReadStr(so, "authorName"), 48, "Guest"),
                    Tool = toolName,
                    ColorHex = colHex,
                    Color = ParseHexColor(colHex),
                    Width = Math.Clamp(ReadFloat(so, "width", 4f), 1f, 64f),
                    Opacity = Math.Clamp(ReadFloat(so, "opacity", defaultOpacity), 0.05f, 1f),
                    Points = pts,
                    CreatedAt = ReadLong(so, "createdAt")
                });
            }
        }
        strokes.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
        RemoteStrokes = strokes;

        RebuildCursorsLocked();
    }

    private void RebuildCursorsLocked()
    {
        var cursors = new List<OnlineRemoteCursor>();
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 12000;
        string? myUid = _auth.CurrentSession?.Uid;
        if (_stateJson["cursors"] is JsonObject cObj)
        {
            foreach (var kv in cObj)
            {
                if (kv.Key == myUid || !OnlineIdValidator.IsSafeKey(kv.Key) || kv.Value is not JsonObject co)
                    continue;
                long updatedAt = ReadLong(co, "updatedAt");
                if (updatedAt < cutoff) continue;
                cursors.Add(new OnlineRemoteCursor
                {
                    Uid = kv.Key,
                    X = Math.Clamp(ReadFloat(co, "x"), 0f, 1f),
                    Y = Math.Clamp(ReadFloat(co, "y"), 0f, 1f),
                    Name = OnlineIdValidator.Truncate(ReadStr(co, "name"), 48, "Guest"),
                    Color = ParseHexColor(OnlineIdValidator.Truncate(ReadStr(co, "color", "#60CDFF"), 12, "#60CDFF")),
                    UpdatedAt = updatedAt
                });
            }
        }
        RemoteCursors = cursors;
    }

    private static string? BuildSafeRtdbUrl(string relativePath, string token)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(token))
            return null;

        string[] segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Length > 8)
            return null;

        var sb = new StringBuilder(OnlineConfig.DatabaseUrl.Length + relativePath.Length + 64);
        sb.Append(OnlineConfig.DatabaseUrl);
        foreach (string seg in segments)
        {
            if (!OnlineIdValidator.IsSafeKey(seg))
                return null;
            sb.Append('/');
            sb.Append(Uri.EscapeDataString(seg));
        }
        sb.Append(".json?auth=");
        sb.Append(Uri.EscapeDataString(token));
        return sb.ToString();
    }

    private async Task<JsonNode?> RtdbGetAuthedAsync(string path)
    {
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return null;

        var (status, node) = await RtdbGetWithStatusAsync(path, token).ConfigureAwait(false);
        if (status == HttpStatusCode.Unauthorized)
        {
            string? fresh = await _auth.GetValidIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(fresh))
                (_, node) = await RtdbGetWithStatusAsync(path, fresh).ConfigureAwait(false);
        }
        return node;
    }

    private async Task<(HttpStatusCode StatusCode, JsonNode? Node)> RtdbGetWithStatusAsync(string path, string token)
    {
        try
        {
            string? url = BuildSafeRtdbUrl(path, token);
            if (url is null) return (HttpStatusCode.BadRequest, null);

            using var resp = await _http.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (resp.StatusCode, null);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body) || body == "null") return (resp.StatusCode, null);
            return (resp.StatusCode, JsonNode.Parse(body));
        }
        catch { return (HttpStatusCode.ServiceUnavailable, null); }
    }

    private async Task<bool> RtdbPutAuthedAsync(string path, object payload)
    {
        var (ok, _) = await RtdbPutAuthedWithErrorAsync(path, payload).ConfigureAwait(false);
        return ok;
    }

    private async Task<(bool Ok, string? Error)> RtdbPutAuthedWithErrorAsync(string path, object payload)
    {
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token))
            return (false, "Not signed in.");

        var res = await RtdbPutWithErrorAsync(path, payload, token).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            string? fresh = await _auth.GetValidIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(fresh))
                res = await RtdbPutWithErrorAsync(path, payload, fresh).ConfigureAwait(false);
        }
        return (res.Ok, res.Error);
    }

    private async Task<(bool Ok, HttpStatusCode StatusCode, string? Error)> RtdbPutWithErrorAsync(string path, object payload, string token)
    {
        try
        {
            string? url = BuildSafeRtdbUrl(path, token);
            if (url is null) return (false, HttpStatusCode.BadRequest, "Invalid path.");

            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PutAsync(url, content).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
                return (true, resp.StatusCode, null);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (false, resp.StatusCode, $"{(int)resp.StatusCode} {body}");
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LobbySyncService.RtdbPutWithErrorAsync", ex);
            return (false, HttpStatusCode.ServiceUnavailable, ex.Message);
        }
    }

    private async Task<bool> RtdbPatchAuthedAsync(string path, object payload)
    {
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return false;

        var status = await RtdbPatchAsync(path, payload, token).ConfigureAwait(false);
        if (status == HttpStatusCode.Unauthorized)
        {
            string? fresh = await _auth.GetValidIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(fresh))
                status = await RtdbPatchAsync(path, payload, fresh).ConfigureAwait(false);
        }
        return (int)status >= 200 && (int)status < 300;
    }

    private async Task<HttpStatusCode> RtdbPatchAsync(string path, object payload, string token)
    {
        try
        {
            string? url = BuildSafeRtdbUrl(path, token);
            if (url is null) return HttpStatusCode.BadRequest;

            using var req = new HttpRequestMessage(HttpMethod.Patch, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.StatusCode;
        }
        catch { return HttpStatusCode.ServiceUnavailable; }
    }

    private async Task RtdbDeleteAuthedAsync(string path)
    {
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;

        var status = await RtdbDeleteAsync(path, token).ConfigureAwait(false);
        if (status == HttpStatusCode.Unauthorized)
        {
            string? fresh = await _auth.GetValidIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(fresh))
                await RtdbDeleteAsync(path, fresh).ConfigureAwait(false);
        }
    }

    private async Task<HttpStatusCode> RtdbDeleteAsync(string path, string token)
    {
        try
        {
            string? url = BuildSafeRtdbUrl(path, token);
            if (url is null) return HttpStatusCode.BadRequest;

            using var resp = await _http.DeleteAsync(url).ConfigureAwait(false);
            return resp.StatusCode;
        }
        catch { return HttpStatusCode.ServiceUnavailable; }
    }

    private static List<SKPoint> ThinPoints(IReadOnlyList<SKPoint> pts, int maxPoints)
    {
        if (pts.Count <= maxPoints) return [.. pts];
        var res = new List<SKPoint>(maxPoints);
        float step = (float)(pts.Count - 1) / (maxPoints - 1);
        for (int i = 0; i < maxPoints; i++)
            res.Add(pts[(int)Math.Round(i * step)]);
        return res;
    }

    private static string PickColorForUid(string uid)
    {
        int hash = 0;
        foreach (char ch in uid)
            hash = unchecked(hash * 31 + ch);
        return MemberColors[Math.Abs(hash) % MemberColors.Length];
    }

    public static SKColor ParseHexColor(string hex)
    {
        if (SKColor.TryParse(hex, out var col))
            return col;
        return new SKColor(0x60, 0xCD, 0xFF);
    }

    private static string ReadStr(JsonObject o, string key, string fallback = "")
    {
        try { return o[key]?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    private static bool ReadBool(JsonObject o, string key, bool fallback = false)
    {
        try { return o[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    private static long ReadLong(JsonObject o, string key)
    {
        try { return o[key]?.GetValue<long>() ?? 0L; } catch { return 0L; }
    }

    private static float ReadFloat(JsonObject o, string key, float fallback = 0f)
    {
        try
        {
            var node = o[key];
            if (node is null) return fallback;
            double d = node.GetValue<double>();
            if (!double.IsFinite(d)) return fallback;
            float f = (float)d;
            return float.IsFinite(f) ? f : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    // Monitor enumeration for mapping friend drawings (0..1) onto the exact chosen monitor
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public static List<OnlineTargetMonitor> EnumerateTargetMonitors(Window overlayWindow)
    {
        var list = new List<OnlineTargetMonitor>();
        var rawRects = new List<(RECT Rect, bool IsPrimary)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
                rawRects.Add((mi.rcMonitor, (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);

        // Sort Primary monitor first
        rawRects.Sort((a, b) => b.IsPrimary.CompareTo(a.IsPrimary));

        // Convert physical screen coordinates into overlayWindow's own WPF DIP space via PointFromScreen
        // so negative multi-monitor coordinates and mixed-DPI scaling stay aligned!
        for (int i = 0; i < rawRects.Count; i++)
        {
            var r = rawRects[i].Rect;
            int pxW = r.Right - r.Left;
            int pxH = r.Bottom - r.Top;

            SKRect bounds;
            try
            {
                var tl = overlayWindow.PointFromScreen(new Point(r.Left, r.Top));
                var br = overlayWindow.PointFromScreen(new Point(r.Right, r.Bottom));
                bounds = new SKRect((float)tl.X, (float)tl.Y, (float)br.X, (float)br.Y);
            }
            catch
            {
                var source = PresentationSource.FromVisual(overlayWindow);
                double dipScaleX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
                double dipScaleY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
                float lx = (float)(r.Left * dipScaleX - overlayWindow.Left);
                float ly = (float)(r.Top * dipScaleY - overlayWindow.Top);
                bounds = new SKRect(lx, ly, lx + (float)(pxW * dipScaleX), ly + (float)(pxH * dipScaleY));
            }

            string tag = rawRects[i].IsPrimary ? $"Monitor {i + 1} · Primary ({pxW}×{pxH})" : $"Monitor {i + 1} ({pxW}×{pxH})";
            list.Add(new OnlineTargetMonitor(i, tag, bounds));
        }

        if (list.Count == 0)
        {
            list.Add(new OnlineTargetMonitor(
                0,
                "Primary Screen",
                new SKRect(0, 0, (float)Math.Max(100, overlayWindow.ActualWidth), (float)Math.Max(100, overlayWindow.ActualHeight))));
        }

        return list;
    }

    public void InvalidateMonitorCache()
    {
        lock (_stateLock)
        {
            _cachedMonitors = null;
        }
    }

    public SKRect ResolveTargetBounds(Window overlayWindow)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(overlayWindow).Handle;
        List<OnlineTargetMonitor>? monitors;
        lock (_stateLock)
        {
            if (_cachedMonitors is null || _cachedOverlayHwnd != hwnd)
            {
                _cachedMonitors = EnumerateTargetMonitors(overlayWindow);
                _cachedOverlayHwnd = hwnd;
            }
            monitors = _cachedMonitors;
        }

        int idx = Math.Clamp(TargetMonitorIndex, 0, monitors.Count - 1);
        return monitors[idx].LogicalBounds;
    }

    public void Dispose()
    {
        if (_displayHooked)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displayHooked = false;
        }
        StopListening();
        StopGuestSignalListener();
        _http.Dispose();
        _sseHttp.Dispose();
        _strokeWriteLock.Dispose();
        _lifecycleLock.Dispose();
    }
}
