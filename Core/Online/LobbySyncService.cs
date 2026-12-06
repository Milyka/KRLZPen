using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using KRLZPen.Core.Diagnostics;
using SkiaSharp;

namespace KRLZPen.Core.Online;

/// <summary>
/// Real-time Firebase Realtime Database SSE client for KRLZ Pen collaborative screen lobbies.
/// Streams friends' strokes, live cursors, members, privacy, mute, and kick updates straight
/// into OverlayWindow with zero extra third-party NuGet dependencies.
/// </summary>
public sealed class LobbySyncService : IDisposable
{
    private static readonly string[] MemberColors =
    [
        "#60CDFF", "#FF6B8B", "#3DDC84", "#FFC400", "#A78BFA", "#FB923C", "#2DD4BF"
    ];

    private readonly OnlineAuthService _auth;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _sseHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly object _stateLock = new();

    private CancellationTokenSource? _sseCts;
    private JsonObject _lobbyJson = new();

    public string? ActiveLobbyCode { get; private set; }
    public bool IsConnected => !string.IsNullOrEmpty(ActiveLobbyCode);
    public bool IsHost => Meta is not null && _auth.CurrentSession is not null && Meta.HostUid == _auth.CurrentSession.Uid;
    public bool SyncLocalStrokesToLobby { get; set; } = true;
    public int TargetMonitorIndex { get; set; } // 0 = Primary monitor by default

    public OnlineLobbyMeta? Meta { get; private set; }
    public IReadOnlyList<OnlineLobbyMember> Members { get; private set; } = [];
    public IReadOnlyDictionary<string, bool> MutedMap { get; private set; } = new Dictionary<string, bool>();
    public IReadOnlyList<OnlineKickedMember> KickedMembers { get; private set; } = [];
    public IReadOnlyList<OnlineStroke> RemoteStrokes { get; private set; } = [];
    public IReadOnlyList<OnlineRemoteCursor> RemoteCursors { get; private set; } = [];

    public event Action? LobbyStateChanged;
    public event Action<string>? LobbyEndedWithNotice;

    public LobbySyncService(OnlineAuthService auth)
    {
        _auth = auth;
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

        var (okMeta, metaErr) = await RtdbPutWithErrorAsync($"lobbies/{code}/meta", metaPayload, token);
        if (!okMeta)
            return (false, $"Failed to create lobby ({metaErr}).");

        await RtdbPutAsync($"lobbies/{code}/members/{session.Uid}", memberPayload, token);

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

        var metaNode = await RtdbGetAsync($"lobbies/{code}/meta", token);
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

        bool joined = await RtdbPutAsync($"lobbies/{code}/members/{session.Uid}", memberPayload, token);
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

        if (!string.IsNullOrEmpty(code) && session is not null)
        {
            string? token = await _auth.GetValidIdTokenAsync();
            if (!string.IsNullOrEmpty(token))
            {
                if (wasHost && deleteIfHost)
                {
                    await RtdbDeleteAsync($"lobbies/{code}", token);
                }
                else
                {
                    await RtdbDeleteAsync($"lobbies/{code}/members/{session.Uid}", token);
                    await RtdbDeleteAsync($"lobbies/{code}/cursors/{session.Uid}", token);
                    await RtdbDeleteAsync($"lobbies/{code}/signals/{session.Uid}", token);
                }
            }
        }

        lock (_stateLock)
        {
            ActiveLobbyCode = null;
            _lobbyJson = new JsonObject();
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
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        await RtdbPatchAsync($"lobbies/{ActiveLobbyCode}/meta", new { isPrivate }, token);
    }

    public async Task SetGlobalDrawLockedAsync(bool locked)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        await RtdbPatchAsync($"lobbies/{ActiveLobbyCode}/meta", new { globalDrawLocked = locked }, token);
    }

    public async Task SetMemberMutedAsync(string targetUid, bool muted)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        if (muted)
            await RtdbPutAsync($"lobbies/{ActiveLobbyCode}/muted/{targetUid}", true, token);
        else
            await RtdbDeleteAsync($"lobbies/{ActiveLobbyCode}/muted/{targetUid}", token);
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
        await RtdbDeleteAsync($"lobbies/{code}/members/{member.Uid}", token);
        await RtdbDeleteAsync($"lobbies/{code}/invited/{member.Uid}", token);
        await RtdbDeleteAsync($"lobbies/{code}/cursors/{member.Uid}", token);
        await RtdbDeleteAsync($"lobbies/{code}/signals/{member.Uid}", token);
        await RtdbDeleteAsync($"lobbies/{code}/muted/{member.Uid}", token);
    }

    public async Task<bool> InviteFriendAsync(OnlineFriend friend)
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode) || Meta is null || _auth.CurrentSession is null)
            return false;

        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token))
            return false;

        string code = ActiveLobbyCode;
        // Clear any prior kick and write RTDB invite
        await RtdbDeleteAsync($"lobbies/{code}/kicked/{friend.Uid}", token);
        await RtdbPutAsync($"lobbies/{code}/invited/{friend.Uid}", new
        {
            invitedBy = _auth.CurrentSession.Uid,
            invitedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, token);

        // Push Firestore live invite notification so friend sees banner immediately
        return await _auth.SendFirestoreLobbyInviteAsync(friend.Uid, code, Meta.Title);
    }

    public async Task ClearStrokesByAuthorAsync(string authorUid)
    {
        if (string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;

        string code = ActiveLobbyCode;
        var ids = RemoteStrokes.Where(s => s.AuthorUid == authorUid).Select(s => s.Id).ToList();
        foreach (string id in ids)
            await RtdbDeleteAsync($"lobbies/{code}/strokes/{id}", token);
    }

    public async Task ClearAllStrokesAsync()
    {
        if (!IsHost || string.IsNullOrEmpty(ActiveLobbyCode)) return;
        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token)) return;
        await RtdbDeleteAsync($"lobbies/{ActiveLobbyCode}/strokes", token);
    }

    public async Task PublishStrokeAsync(string tool, SKColor color, float width, IReadOnlyList<SKPoint> normPoints)
    {
        if (!SyncLocalStrokesToLobby || string.IsNullOrEmpty(ActiveLobbyCode) || _auth.CurrentSession is null)
            return;
        if (normPoints.Count < 2)
            return;

        string? token = await _auth.GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token))
            return;

        // Thin to <= 850 points to stay safely under RTDB 1000-point rule
        var pts = ThinPoints(normPoints, 850);
        string id = $"d_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}_{RandomNumberGenerator.GetInt32(1000, 9999)}";
        string hex = $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
        float clampedW = Math.Clamp(width, 1f, 40f);

        var payload = new
        {
            id,
            authorUid = _auth.CurrentSession.Uid,
            authorName = _auth.CurrentSession.DisplayName,
            tool,
            color = hex,
            width = clampedW,
            points = pts.Select(p => new
            {
                x = Math.Clamp(p.X, 0f, 1f),
                y = Math.Clamp(p.Y, 0f, 1f)
            }).ToArray(),
            createdAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        await RtdbPutAsync($"lobbies/{ActiveLobbyCode}/strokes/{id}", payload, token);
    }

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
                string? token = await _auth.GetValidIdTokenAsync();
                if (string.IsNullOrEmpty(token))
                {
                    await Task.Delay(2500, ct);
                    continue;
                }

                string url = $"{OnlineConfig.DatabaseUrl}/lobbies/{Uri.EscapeDataString(code)}.json?auth={Uri.EscapeDataString(token)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("text/event-stream");

                using var resp = await _sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    await Task.Delay(2000, ct);
                    continue;
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                string? eventName = null;
                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (line is null)
                        break;

                    if (line.StartsWith("event:", StringComparison.Ordinal))
                    {
                        eventName = line[6..].Trim();
                    }
                    else if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        string data = line[5..].Trim();
                        if (eventName is "put" or "patch")
                        {
                            ApplySseEvent(eventName, data);
                        }
                        else if (eventName == "auth_revoked")
                        {
                            await _auth.GetValidIdTokenAsync(forceRefresh: true);
                            break;
                        }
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

    private void ApplySseEvent(string eventName, string jsonData)
    {
        bool lobbyClosed = false;
        bool wasKicked = false;

        lock (_stateLock)
        {
            try
            {
                var evt = JsonNode.Parse(jsonData)?.AsObject();
                if (evt is null) return;

                string path = evt["path"]?.GetValue<string>() ?? "/";
                JsonNode? payload = evt["data"];

                if (path == "/")
                {
                    if (eventName == "put")
                    {
                        _lobbyJson = payload?.AsObject() is JsonObject obj
                            ? (JsonObject)obj.DeepClone()
                            : new JsonObject();
                    }
                    else if (eventName == "patch" && payload is JsonObject patchObj)
                    {
                        foreach (var kv in patchObj)
                            _lobbyJson[kv.Key] = kv.Value?.DeepClone();
                    }
                }
                else
                {
                    ApplyNodeAtPath(_lobbyJson, path, payload, isPatch: eventName == "patch");
                }

                RebuildProjectedState();

                if (Meta is null)
                {
                    lobbyClosed = true;
                }
                else if (!IsHost && _auth.CurrentSession is not null &&
                         KickedMembers.Any(k => k.Uid == _auth.CurrentSession.Uid))
                {
                    wasKicked = true;
                }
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

        if (wasKicked)
        {
            _ = DisconnectAsync(deleteIfHost: false);
            LobbyEndedWithNotice?.Invoke("kicked");
            return;
        }

        LobbyStateChanged?.Invoke();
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
            foreach (var kv in patchObj)
            {
                if (kv.Value is null) existing.Remove(kv.Key);
                else existing[kv.Key] = kv.Value.DeepClone();
            }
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
        if (_lobbyJson["meta"] is JsonObject mObj)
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
        if (_lobbyJson["members"] is JsonObject memObj)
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
        if (_lobbyJson["muted"] is JsonObject mutObj)
        {
            foreach (var kv in mutObj)
            {
                if (kv.Value?.GetValue<bool>() == true)
                    muted[kv.Key] = true;
            }
        }
        MutedMap = muted;

        // Kicked
        var kicked = new List<OnlineKickedMember>();
        if (_lobbyJson["kicked"] is JsonObject kObj)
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
        KickedMembers = kicked;

        // Strokes
        var strokes = new List<OnlineStroke>();
        if (_lobbyJson["strokes"] is JsonObject sObj)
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
                strokes.Add(new OnlineStroke
                {
                    Id = ReadStr(so, "id", kv.Key),
                    AuthorUid = ReadStr(so, "authorUid"),
                    AuthorName = ReadStr(so, "authorName"),
                    Tool = ReadStr(so, "tool", "pen"),
                    ColorHex = colHex,
                    Color = ParseHexColor(colHex),
                    Width = Math.Clamp(ReadFloat(so, "width", 4f), 1f, 40f),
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
        if (_lobbyJson["cursors"] is JsonObject cObj)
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
        try
        {
            using var resp = await _http.GetAsync($"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}");
            if (!resp.IsSuccessStatusCode) return null;
            string body = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(body) || body == "null") return null;
            return JsonNode.Parse(body);
        }
        catch { return null; }
    }

    private async Task<bool> RtdbPutAsync(string path, object payload, string token)
    {
        var (ok, _) = await RtdbPutWithErrorAsync(path, payload, token);
        return ok;
    }

    private async Task<(bool Ok, string? Error)> RtdbPutWithErrorAsync(string path, object payload, string token)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PutAsync($"{OnlineConfig.DatabaseUrl}/{path}.json?auth={Uri.EscapeDataString(token)}", content);
            if (resp.IsSuccessStatusCode)
                return (true, null);
            string body = await resp.Content.ReadAsStringAsync();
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

        double overlayLeft = overlayWindow.Left;
        double overlayTop = overlayWindow.Top;
        var source = PresentationSource.FromVisual(overlayWindow);
        double dipScaleX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double dipScaleY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        for (int i = 0; i < rawRects.Count; i++)
        {
            var r = rawRects[i].Rect;
            int pxW = r.Right - r.Left;
            int pxH = r.Bottom - r.Top;
            float lx = (float)(r.Left * dipScaleX - overlayLeft);
            float ly = (float)(r.Top * dipScaleY - overlayTop);
            float lw = (float)(pxW * dipScaleX);
            float lh = (float)(pxH * dipScaleY);

            string tag = rawRects[i].IsPrimary ? $"Monitor {i + 1} · Primary ({pxW}×{pxH})" : $"Monitor {i + 1} ({pxW}×{pxH})";
            list.Add(new OnlineTargetMonitor(i, tag, new SKRect(lx, ly, lx + lw, ly + lh)));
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

    public SKRect ResolveTargetBounds(Window overlayWindow)
    {
        var monitors = EnumerateTargetMonitors(overlayWindow);
        int idx = Math.Clamp(TargetMonitorIndex, 0, monitors.Count - 1);
        return monitors[idx].LogicalBounds;
    }

    public void Dispose()
    {
        StopListening();
        _http.Dispose();
        _sseHttp.Dispose();
    }
}
