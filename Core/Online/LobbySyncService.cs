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
    private static readonly string[] MemberColors =
    [
        "#60CDFF", "#FF6B8B", "#3DDC84", "#FFC400", "#A78BFA", "#FB923C", "#2DD4BF"
    ];

    private static readonly TimeSpan SseKeepAliveTimeout = TimeSpan.FromSeconds(55);

    private readonly OnlineAuthService _auth;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _sseHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly object _stateLock = new();

    private CancellationTokenSource? _sseCts;
    private CancellationTokenSource? _signalCts;
    private JsonObject _stateJson = new();
    private List<OnlineTargetMonitor>? _cachedMonitors;
    private IntPtr _cachedOverlayHwnd;
    private bool _displayHooked;

    public string? ActiveLobbyCode { get; private set; }
    public bool IsConnected => !string.IsNullOrEmpty(ActiveLobbyCode);
    public bool IsHost => Meta is not null && _auth.CurrentSession is not null && Meta.HostUid == _auth.CurrentSession.Uid;
    public bool IsGuest => IsConnected && !IsHost;
    public bool SyncLocalStrokesToLobby { get; set; } = true;
    public int TargetMonitorIndex { get; set; } // 0 = Primary monitor by default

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
        if (session is null || string.IsNullOrEmpty(token))
            return (false, "Not signed in.");

        await DisconnectAsync(deleteIfHost: false);

        string code = GenerateLobbyCode();
        string cleanTitle = string.IsNullOrWhiteSpace(title)
            ? $"{session.DisplayName}'s Screen"
            : title.Trim();
        if (cleanTitle.Length > 60) cleanTitle = cleanTitle[..60];

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var metaPayload = new
        {
            hostUid = session.Uid,
            hostName = session.DisplayName,
            title = cleanTitle,
            code,
            isPrivate,
            globalDrawLocked = false,
            screenLabel = "Desktop Overlay",
            createdAt = nowMs
        };

        var memberPayload = new
        {
            uid = session.Uid,
            displayName = session.DisplayName,
            handle = session.Handle,
            color = "#60CDFF",
            joinedAt = nowMs
        };

        var (okMeta, metaErr) = await RtdbPutWithErrorAsync($"lobbies/{code}/state/meta", metaPayload, token);
        if (!okMeta)
            return (false, $"Failed to create lobby ({metaErr}).");

        await RtdbPutAsync($"lobbies/{code}/state/members/{session.Uid}", memberPayload, token);

        lock (_stateLock)
        {
            ActiveLobbyCode = code;
            Meta = new OnlineLobbyMeta
            {
                HostUid = session.Uid,
                HostName = session.DisplayName,
                Title = cleanTitle,
                Code = code,
                IsPrivate = isPrivate,
                GlobalDrawLocked = false,
                ScreenLabel = "Desktop Overlay",
                CreatedAt = nowMs
            };
            Members =
            [
                new OnlineLobbyMember
                {
                    Uid = session.Uid,
                    DisplayName = session.DisplayName,
                    Handle = session.Handle,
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
        LobbyStateChanged?.Invoke();
        return (true, null);
    }

    public async Task<(bool Ok, string? Reason)> JoinLobbyAsync(string rawCode)
    {
        var session = _auth.CurrentSession;
        string? token = await _auth.GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token))
            return (false, "not_signed_in");

        string code = new string(rawCode.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (code.Length < 6 || code.Length > 12)
            return (false, "not_found");

        await DisconnectAsync(deleteIfHost: false);

        // Check kicked first
        var kickedNode = await RtdbGetAsync($"lobbies/{code}/kicked/{session.Uid}", token);
        if (kickedNode is not null)
            return (false, "kicked");

        var metaNode = await RtdbGetAsync($"lobbies/{code}/state/meta", token);
        if (metaNode is not JsonObject metaObj)
            return (false, "private_or_not_found");

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string colorHex = PickColorForUid(session.Uid);
        var memberPayload = new
        {
            uid = session.Uid,
            displayName = session.DisplayName,
            handle = session.Handle,
            color = colorHex,
            joinedAt = nowMs
        };

        bool joined = await RtdbPutAsync($"lobbies/{code}/state/members/{session.Uid}", memberPayload, token);
        if (!joined)
            return (false, "private_no_invite");

        lock (_stateLock)
        {
            ActiveLobbyCode = code;
            Meta = new OnlineLobbyMeta
            {
                HostUid = ReadStr(metaObj, "hostUid"),
                HostName = ReadStr(metaObj, "hostName"),
                Title = ReadStr(metaObj, "title"),
                Code = ReadStr(metaObj, "code", code),
                IsPrivate = ReadBool(metaObj, "isPrivate", true),
                GlobalDrawLocked = ReadBool(metaObj, "globalDrawLocked", false),
                ScreenLabel = ReadStr(metaObj, "screenLabel"),
                CreatedAt = ReadLong(metaObj, "createdAt")
            };
            Members =
            [
                new OnlineLobbyMember
                {
                    Uid = session.Uid,
                    DisplayName = session.DisplayName,
                    Handle = session.Handle,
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
        LobbyStateChanged?.Invoke();
        return (true, null);
    }

    public async Task DisconnectAsync(bool deleteIfHost)
    {
        string? code = ActiveLobbyCode;
        bool wasHost = IsHost;
        var session = _auth.CurrentSession;

        StopListening();
        StopGuestSignalListener();

        if (!string.IsNullOrEmpty(code) && session is not null)
        {
            string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
            if (!string.IsNullOrEmpty(token))
            {
                if (wasHost && deleteIfHost)
                {
                    await RtdbDeleteAsync($"lobbies/{code}", token).ConfigureAwait(false);
                }
                else
                {
                    await Task.WhenAll(
                        RtdbDeleteAsync($"lobbies/{code}/state/members/{session.Uid}", token),
                        RtdbDeleteAsync($"lobbies/{code}/state/cursors/{session.Uid}", token),
                        RtdbDeleteAsync($"lobbies/{code}/signals/{session.Uid}", token)).ConfigureAwait(false);
                }
            }
        }

        lock (_stateLock)
        {
            ActiveLobbyCode = null;
            _stateJson = new JsonObject();
            Meta = null;
            Members = [];
            MutedMap = new Dictionary<string, bool>();
            KickedMembers = [];
            RemoteStrokes = [];
            RemoteCursors = [];
        }

        LobbyStateChanged?.Invoke();
    }

    public async Task SetPrivacyAsync(bool isPrivate)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code)) return;
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;
        await RtdbPatchAsync($"lobbies/{code}/state/meta", new { isPrivate }, token).ConfigureAwait(false);
    }

    public async Task SetGlobalDrawLockedAsync(bool locked)
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code)) return;
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;
        await RtdbPatchAsync($"lobbies/{code}/state/meta", new { globalDrawLocked = locked }, token).ConfigureAwait(false);
    }

    public async Task SetMemberMutedAsync(string targetUid, bool muted)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        if (muted)
            await RtdbPutAsync($"lobbies/{ActiveLobbyCode}/state/muted/{targetUid}", true, token);
        else
            await RtdbDeleteAsync($"lobbies/{ActiveLobbyCode}/state/muted/{targetUid}", token);
    }

    public async Task KickMemberAsync(OnlineLobbyMember member)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;

        string code = ActiveLobbyCode;
        await RtdbPutAsync($"lobbies/{code}/kicked/{member.Uid}", new
        {
            uid = member.Uid,
            displayName = member.DisplayName,
            handle = member.Handle,
            kickedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, token);
        await Task.WhenAll(
            RtdbDeleteAsync($"lobbies/{code}/state/members/{member.Uid}", token),
            RtdbDeleteAsync($"lobbies/{code}/invited/{member.Uid}", token),
            RtdbDeleteAsync($"lobbies/{code}/state/cursors/{member.Uid}", token),
            RtdbDeleteAsync($"lobbies/{code}/signals/{member.Uid}", token),
            RtdbDeleteAsync($"lobbies/{code}/state/muted/{member.Uid}", token));

        await RefreshKickedListForHostAsync();
    }

    public async Task RefreshKickedListForHostAsync()
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;

        var node = await RtdbGetAsync($"lobbies/{ActiveLobbyCode}/kicked", token);
        var kicked = new List<OnlineKickedMember>();
        if (node is JsonObject kObj)
        {
            foreach (var kv in kObj)
            {
                if (kv.Value is not JsonObject ko) continue;
                kicked.Add(new OnlineKickedMember
                {
                    Uid = ReadStr(ko, "uid", kv.Key),
                    DisplayName = ReadStr(ko, "displayName", kv.Key),
                    KickedAt = ReadLong(ko, "kickedAt")
                });
            }
        }
        kicked.Sort((a, b) => b.KickedAt.CompareTo(a.KickedAt));
        lock (_stateLock)
        {
            KickedMembers = kicked;
        }
        LobbyStateChanged?.Invoke();
    }

    public async Task<bool> InviteUserByUidAsync(string targetUid, bool sendFirestoreBanner = true)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode) || Meta is null || _auth.CurrentSession is null)
            return false;

        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token))
            return false;

        string code = ActiveLobbyCode;
        await RtdbDeleteAsync($"lobbies/{code}/kicked/{targetUid}", token);
        bool okRtdb = await RtdbPutAsync($"lobbies/{code}/invited/{targetUid}", new
        {
            invitedBy = _auth.CurrentSession.Uid,
            invitedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, token);

        await RefreshKickedListForHostAsync();

        if (sendFirestoreBanner)
            _ = await _auth.SendFirestoreLobbyInviteAsync(targetUid, code, Meta.Title);

        return okRtdb;
    }

    public Task<bool> InviteFriendAsync(OnlineFriend friend) =>
        InviteUserByUidAsync(friend.Uid, sendFirestoreBanner: true);

    public async Task ClearStrokesByAuthorAsync(string authorUid)
    {
        string? code = ActiveLobbyCode;
        if (string.IsNullOrEmpty(code)) return;
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;

        var ids = RemoteStrokes.Where(s => s.AuthorUid == authorUid).Select(s => s.Id).ToList();
        await _strokeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var id in ids)
                _deletedStrokeIds.Add(id);
        }
        finally
        {
            _strokeWriteLock.Release();
        }
        await Task.WhenAll(ids.Select(id => RtdbDeleteAsync($"lobbies/{code}/state/strokes/{id}", token))).ConfigureAwait(false);
    }

    public async Task DeleteStrokeAsync(string strokeId)
    {
        string? code = ActiveLobbyCode;
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(strokeId)) return;
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;

        await _strokeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _deletedStrokeIds.Add(strokeId);
            await RtdbDeleteAsync($"lobbies/{code}/state/strokes/{strokeId}", token).ConfigureAwait(false);
        }
        finally
        {
            _strokeWriteLock.Release();
        }
    }

    public async Task UndoLastMyStrokeAsync()
    {
        if (string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null) return;
        string myUid = _auth.CurrentSession.Uid;
        var last = RemoteStrokes.LastOrDefault(s => s.AuthorUid == myUid);
        if (last is not null)
            await DeleteStrokeAsync(last.Id);
    }

    private static readonly Dictionary<string, string> ServerTimestamp = new() { [".sv"] = "timestamp" };
    private readonly SemaphoreSlim _strokeWriteLock = new(1, 1);
    private readonly HashSet<string> _deletedStrokeIds = [];

    public async Task ClearAllStrokesAsync()
    {
        string? code = ActiveLobbyCode;
        if (!IsHost || string.IsNullOrEmpty(code)) return;
        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return;
        await RtdbDeleteAsync($"lobbies/{code}/state/strokes", token).ConfigureAwait(false);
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
        if ((!SyncLocalStrokesToLobby && !bypassSyncFlag) || string.IsNullOrEmpty(code) || session is null)
            return;
        if (normPoints.Count < 2 || !CanCurrentUserDraw)
            return;

        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token))
            return;

        // Serialize stroke writes so out-of-order HTTP PUTs never overwrite a completed stroke or resurrect an undone stroke
        await _strokeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_deletedStrokeIds.Contains(strokeId) || !string.Equals(ActiveLobbyCode, code, StringComparison.Ordinal))
                return;

            // Thin to <= 850 points to stay safely under RTDB 1000-point rule
            var pts = ThinPoints(normPoints, 850);
            string hex = $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
            float clampedW = Math.Clamp(width, 1f, 64f);
            float clampedOpacity = Math.Clamp(opacity, 0.05f, 1f);
            string authorName = Members.FirstOrDefault(m => m.Uid == session.Uid)?.DisplayName ?? session.DisplayName;

            var payload = new
            {
                id = strokeId,
                authorUid = session.Uid,
                authorName,
                tool,
                color = hex,
                width = clampedW,
                opacity = clampedOpacity,
                points = pts.Select(p => new
                {
                    x = Math.Clamp(p.X, 0f, 1f),
                    y = Math.Clamp(p.Y, 0f, 1f)
                }).ToArray(),
                createdAt = ServerTimestamp
            };

            await RtdbPutAsync($"lobbies/{code}/state/strokes/{strokeId}", payload, token).ConfigureAwait(false);
        }
        finally
        {
            _strokeWriteLock.Release();
        }
    }

    public async Task PublishCursorAsync(float normX, float normY)
    {
        string? code = ActiveLobbyCode;
        var session = _auth.CurrentSession;
        if (string.IsNullOrEmpty(code) || session is null)
            return;

        string? token = await _auth.GetValidIdTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token))
            return;

        var myMember = Members.FirstOrDefault(m => m.Uid == session.Uid);
        string colorHex = myMember?.ColorHex ?? PickColorForUid(session.Uid);
        string displayName = myMember?.DisplayName ?? session.DisplayName;
        var payload = new
        {
            uid = session.Uid,
            x = Math.Clamp(normX, 0f, 1f),
            y = Math.Clamp(normY, 0f, 1f),
            name = displayName,
            color = colorHex,
            updatedAt = ServerTimestamp
        };

        await RtdbPutAsync($"lobbies/{code}/state/cursors/{session.Uid}", payload, token).ConfigureAwait(false);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // WebRTC Guest Signaling Bridge (used by GuestLobbyWindow's WebView2 player)
    // ──────────────────────────────────────────────────────────────────────────

    public void StartGuestSignalListener()
    {
        StopGuestSignalListener();
        if (string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null || IsHost)
            return;

        string code = ActiveLobbyCode;
        string uid = _auth.CurrentSession.Uid;
        _signalCts = new CancellationTokenSource();
        var ct = _signalCts.Token;
        _ = Task.Run(() => RunGuestSignalSseLoopAsync(code, uid, ct), ct);
    }

    public void StopGuestSignalListener()
    {
        if (_signalCts is null) return;
        try { _signalCts.Cancel(); } catch { }
        _signalCts.Dispose();
        _signalCts = null;
    }

    public async Task SendGuestAnswerAsync(string sdp)
    {
        if (string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        await RtdbPutAsync(
            $"lobbies/{ActiveLobbyCode}/signals/{_auth.CurrentSession.Uid}/answer",
            new { type = "answer", sdp },
            token);
    }

    public async Task SendGuestIceAsync(string candidateJson)
    {
        if (string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        try
        {
            using var content = new StringContent(candidateJson, Encoding.UTF8, "application/json");
            using var _ = await _http.PostAsync(
                $"{OnlineConfig.DatabaseUrl}/lobbies/{ActiveLobbyCode}/signals/{_auth.CurrentSession.Uid}/guestIce.json?auth={Uri.EscapeDataString(token)}",
                content);
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LobbySyncService.SendGuestIceAsync", ex);
        }
    }

    private async Task RunGuestSignalSseLoopAsync(string code, string guestUid, CancellationToken ct)
    {
        string? lastOfferSdp = null;
        var seenHostIceKeys = new HashSet<string>(StringComparer.Ordinal);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                string? token = await _auth.GetValidIdTokenAsync(false, ct);
                if (string.IsNullOrEmpty(token))
                {
                    await Task.Delay(2500, ct);
                    continue;
                }

                string url = $"{OnlineConfig.DatabaseUrl}/lobbies/{Uri.EscapeDataString(code)}/signals/{Uri.EscapeDataString(guestUid)}.json?auth={Uri.EscapeDataString(token)}";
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
                        if (dataBuf.Length > 0) dataBuf.Append('\n');
                        dataBuf.Append(line[5..].TrimStart());
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("LobbySyncService.RunGuestSignalSseLoopAsync", ex);
                try { await Task.Delay(2000, ct); } catch { return; }
            }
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
        _sseCts = new CancellationTokenSource();
        var ct = _sseCts.Token;
        _ = Task.Run(() => RunSseLoopAsync(code, ct), ct);
    }

    private void StopListening()
    {
        if (_sseCts is null) return;
        try { _sseCts.Cancel(); } catch { }
        _sseCts.Dispose();
        _sseCts = null;
    }

    private async Task RunSseLoopAsync(string code, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                string? token = await _auth.GetValidIdTokenAsync(false, ct);
                if (string.IsNullOrEmpty(token))
                {
                    await Task.Delay(2500, ct);
                    continue;
                }

                string url = $"{OnlineConfig.DatabaseUrl}/lobbies/{Uri.EscapeDataString(code)}/state.json?auth={Uri.EscapeDataString(token)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("text/event-stream");

                using var resp = await _sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    string? freshToken = await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                    string checkToken = freshToken ?? token;

                    // Check if guest was kicked
                    if (!IsHost && _auth.CurrentSession is not null)
                    {
                        var kicked = await RtdbGetAsync($"lobbies/{code}/kicked/{_auth.CurrentSession.Uid}", checkToken).ConfigureAwait(false);
                        if (kicked is not null)
                        {
                            _ = DisconnectAsync(deleteIfHost: false);
                            LobbyEndedWithNotice?.Invoke("kicked");
                            return;
                        }
                    }

                    // Check if the lobby was closed (meta deleted) — prevents infinite 2-second token refresh loop!
                    var metaCheck = await RtdbGetWithStatusAsync($"lobbies/{code}/state/meta", checkToken).ConfigureAwait(false);
                    if (metaCheck.StatusCode == HttpStatusCode.OK && metaCheck.Node is null)
                    {
                        _ = DisconnectAsync(deleteIfHost: false);
                        LobbyEndedWithNotice?.Invoke("closed");
                        return;
                    }

                    if (string.IsNullOrEmpty(freshToken))
                    {
                        _ = DisconnectAsync(deleteIfHost: false);
                        LobbyEndedWithNotice?.Invoke("closed");
                        return;
                    }

                    // If even after a fresh token refresh we are still denied on state/meta, the lobby is gone or access revoked
                    if (metaCheck.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        _ = DisconnectAsync(deleteIfHost: false);
                        LobbyEndedWithNotice?.Invoke("closed");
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
                                ApplySseEvent(eventName, data);
                            }
                            else if (eventName == "auth_revoked")
                            {
                                await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                                break;
                            }
                            else if (eventName == "cancel")
                            {
                                // Permission revoked mid-stream (usually kicked or host closed the lobby!)
                                string? freshToken = await _auth.GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                                string checkToken = freshToken ?? token;
                                if (!IsHost && _auth.CurrentSession is not null)
                                {
                                    var kicked = await RtdbGetAsync($"lobbies/{code}/kicked/{_auth.CurrentSession.Uid}", checkToken).ConfigureAwait(false);
                                    if (kicked is not null)
                                    {
                                        _ = DisconnectAsync(deleteIfHost: false);
                                        LobbyEndedWithNotice?.Invoke("kicked");
                                        return;
                                    }
                                }

                                var metaCheck = await RtdbGetWithStatusAsync($"lobbies/{code}/state/meta", checkToken).ConfigureAwait(false);
                                if ((metaCheck.StatusCode == HttpStatusCode.OK && metaCheck.Node is null) ||
                                    metaCheck.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                                {
                                    _ = DisconnectAsync(deleteIfHost: false);
                                    LobbyEndedWithNotice?.Invoke("closed");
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
                        if (dataBuf.Length > 0) dataBuf.Append('\n');
                        dataBuf.Append(line[5..].TrimStart());
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("LobbySyncService.RunSseLoopAsync", ex);
                try { await Task.Delay(2000, ct); } catch { return; }
            }
        }
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, TimeSpan timeout, CancellationToken outerCt)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await reader.ReadLineAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            // Keep-alive missed: force clean SSE reconnect
            return null;
        }
    }

    private void ApplySseEvent(string eventName, string jsonData)
    {
        bool lobbyClosed = false;

        lock (_stateLock)
        {
            try
            {
                if (JsonNode.Parse(jsonData) is not JsonObject evt) return;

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
                        ApplyPatchObject(_stateJson, patchObj);
                    }
                }
                else
                {
                    ApplyNodeAtPath(_stateJson, path, payload, isPatch: eventName == "patch");
                }

                RebuildProjectedState();

                if (Meta is null)
                    lobbyClosed = true;
            }
            catch (Exception ex)
            {
                CrashLogger.LogException("LobbySyncService.ApplySseEvent", ex);
            }
        }

        if (lobbyClosed)
        {
            _ = DisconnectAsync(deleteIfHost: false);
            LobbyEndedWithNotice?.Invoke("closed");
            return;
        }

        LobbyStateChanged?.Invoke();
    }

    private static void ApplyPatchObject(JsonObject target, JsonObject patchObj)
    {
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
        if (segments.Length == 0)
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
            ApplyPatchObject(existing, patchObj);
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
            Meta = new OnlineLobbyMeta
            {
                HostUid = ReadStr(mObj, "hostUid"),
                HostName = ReadStr(mObj, "hostName"),
                Title = ReadStr(mObj, "title"),
                Code = ReadStr(mObj, "code"),
                IsPrivate = ReadBool(mObj, "isPrivate", true),
                GlobalDrawLocked = ReadBool(mObj, "globalDrawLocked", false),
                ScreenLabel = ReadStr(mObj, "screenLabel"),
                CreatedAt = ReadLong(mObj, "createdAt")
            };
        }
        else
        {
            Meta = null;
        }

        // Members
        var members = new List<OnlineLobbyMember>();
        if (_stateJson["members"] is JsonObject memObj)
        {
            foreach (var kv in memObj)
            {
                if (kv.Value is not JsonObject mo) continue;
                members.Add(new OnlineLobbyMember
                {
                    Uid = ReadStr(mo, "uid", kv.Key),
                    DisplayName = ReadStr(mo, "displayName"),
                    Handle = ReadStr(mo, "handle"),
                    ColorHex = ReadStr(mo, "color", "#60CDFF"),
                    JoinedAt = ReadLong(mo, "joinedAt")
                });
            }
        }
        members.Sort((a, b) => a.JoinedAt.CompareTo(b.JoinedAt));
        Members = members;

        // Muted
        var muted = new Dictionary<string, bool>();
        if (_stateJson["muted"] is JsonObject mutObj)
        {
            foreach (var kv in mutObj)
            {
                if (kv.Value is JsonValue jv && jv.TryGetValue<bool>(out bool isMuted) && isMuted)
                    muted[kv.Key] = true;
            }
        }
        MutedMap = muted;

        // Strokes
        var strokes = new List<OnlineStroke>();
        if (_stateJson["strokes"] is JsonObject sObj)
        {
            foreach (var kv in sObj)
            {
                if (kv.Value is not JsonObject so) continue;
                var pts = new List<SKPoint>();
                if (so["points"] is JsonArray arr)
                {
                    foreach (var pNode in arr)
                    {
                        if (pNode is not JsonObject po) continue;
                        pts.Add(new SKPoint(ReadFloat(po, "x"), ReadFloat(po, "y")));
                    }
                }
                else if (so["points"] is JsonObject pMap)
                {
                    foreach (var pkv in pMap.OrderBy(p => int.TryParse(p.Key, out int idx) ? idx : 0))
                    {
                        if (pkv.Value is not JsonObject po) continue;
                        pts.Add(new SKPoint(ReadFloat(po, "x"), ReadFloat(po, "y")));
                    }
                }

                if (pts.Count < 2) continue;
                string colHex = ReadStr(so, "color", "#60CDFF");
                string toolName = ReadStr(so, "tool", "pen");
                float defaultOpacity = toolName == "highlighter" ? 0.36f : 1f;
                strokes.Add(new OnlineStroke
                {
                    Id = ReadStr(so, "id", kv.Key),
                    AuthorUid = ReadStr(so, "authorUid"),
                    AuthorName = ReadStr(so, "authorName"),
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

        // Cursors
        var cursors = new List<OnlineRemoteCursor>();
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 12000;
        string? myUid = _auth.CurrentSession?.Uid;
        if (_stateJson["cursors"] is JsonObject cObj)
        {
            foreach (var kv in cObj)
            {
                if (kv.Key == myUid || kv.Value is not JsonObject co) continue;
                long updatedAt = ReadLong(co, "updatedAt");
                if (updatedAt < cutoff) continue;
                cursors.Add(new OnlineRemoteCursor
                {
                    Uid = ReadStr(co, "uid", kv.Key),
                    X = Math.Clamp(ReadFloat(co, "x"), 0f, 1f),
                    Y = Math.Clamp(ReadFloat(co, "y"), 0f, 1f),
                    Name = ReadStr(co, "name"),
                    Color = ParseHexColor(ReadStr(co, "color", "#60CDFF")),
                    UpdatedAt = updatedAt
                });
            }
        }
        RemoteCursors = cursors;
    }

    private async Task<JsonNode?> RtdbGetAsync(string path, string token)
    {
        var (_, node) = await RtdbGetWithStatusAsync(path, token).ConfigureAwait(false);
        return node;
    }

    private async Task<(HttpStatusCode StatusCode, JsonNode? Node)> RtdbGetWithStatusAsync(string path, string token)
    {
        try
        {
            using var resp = await _http.GetAsync($"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}").ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (resp.StatusCode, null);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body) || body == "null") return (resp.StatusCode, null);
            return (resp.StatusCode, JsonNode.Parse(body));
        }
        catch { return (HttpStatusCode.ServiceUnavailable, null); }
    }

    private async Task<bool> RtdbPutAsync(string path, object payload, string token)
    {
        var (ok, _) = await RtdbPutWithErrorAsync(path, payload, token).ConfigureAwait(false);
        return ok;
    }

    private async Task<(bool Ok, string? Error)> RtdbPutWithErrorAsync(string path, object payload, string token)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PutAsync($"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}", content).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
                return (true, null);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (false, $"{(int)resp.StatusCode} {body}");
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LobbySyncService.RtdbPutWithErrorAsync", ex);
            return (false, ex.Message);
        }
    }

    private async Task<bool> RtdbPatchAsync(string path, object payload, string token)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task RtdbDeleteAsync(string path, string token)
    {
        try
        {
            using var _ = await _http.DeleteAsync($"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}");
        }
        catch { }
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
        try { return (float)(o[key]?.GetValue<double>() ?? fallback); } catch { return fallback; }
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
    }
}
