using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KRLZPen.Core.Diagnostics;

namespace KRLZPen.Core.Online;

/// <summary>
/// Manages Firebase Authentication, Windows DPAPI-encrypted session persistence (with entropy + memory zeroing),
/// hardened 127.0.0.1 POST browser login handoff (PNA header, body cap, Firebase token verification),
/// and Firestore Friends/Invites queries.
/// </summary>
public sealed class OnlineAuthService : IDisposable
{
    private const int MaxCallbackBodyBytes = 32 * 1024;
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("KRLZPen.Session.v1.2::CurrentUser");
    private static readonly object SessionFileLock = new();

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private CancellationTokenSource? _browserLoginCts;
    private volatile bool _userCancelledBrowserLogin;

    public OnlineSession? CurrentSession { get; private set; }
    public bool IsSignedIn => CurrentSession is not null && !string.IsNullOrEmpty(CurrentSession.Uid);
    public bool IsAwaitingBrowserLogin
    {
        get
        {
            var cts = _browserLoginCts;
            if (cts is null) return false;
            try { return !cts.IsCancellationRequested; }
            catch (ObjectDisposedException) { return false; }
        }
    }

    public event Action? SessionChanged;

    private static string SessionFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KRLZPen",
        "account.dat");

    public async Task TryRestoreSessionAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(SessionFilePath))
                return;

            byte[] encrypted = await File.ReadAllBytesAsync(SessionFilePath, ct);
            byte[]? plain = DpapiUnprotect(encrypted, useEntropy: true) ?? DpapiUnprotect(encrypted, useEntropy: false);
            if (plain is null || plain.Length == 0)
                return;

            OnlineSession? session;
            try
            {
                session = JsonSerializer.Deserialize<OnlineSession>(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }

            if (session is null || string.IsNullOrWhiteSpace(session.RefreshToken))
                return;

            CurrentSession = session;
            string? token = await GetValidIdTokenAsync(forceRefresh: false, ct: ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(token))
            {
                if (ReferenceEquals(CurrentSession, session))
                    CurrentSession = null;
                return;
            }

            await RefreshUserProfileFromFirestoreAsync(ct).ConfigureAwait(false);
            SessionChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.TryRestoreSessionAsync", ex);
        }
    }

    public async Task<(bool Ok, string? Error)> SignInWithEmailAsync(string email, string password)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                email = email.Trim(),
                password,
                returnSecureToken = true
            });

            using var resp = await _http.PostAsync(
                $"https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key={OnlineConfig.FirebaseApiKey}",
                new StringContent(payload, Encoding.UTF8, "application/json"));

            string body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                string code = ExtractFirebaseError(body);
                return (false, code);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string uid = root.GetProperty("localId").GetString() ?? "";
            string idToken = root.GetProperty("idToken").GetString() ?? "";
            string refreshToken = root.GetProperty("refreshToken").GetString() ?? "";
            int expiresIn = int.TryParse(root.GetProperty("expiresIn").GetString(), out int sec) ? sec : 3500;
            string respEmail = root.TryGetProperty("email", out var em) ? (em.GetString() ?? email.Trim()) : email.Trim();

            string localPart = respEmail.Split('@')[0].Trim();
            if (string.IsNullOrEmpty(localPart)) localPart = "User";
            if (localPart.Length > 40) localPart = localPart[..40];

            CurrentSession = new OnlineSession
            {
                Uid = uid,
                Email = respEmail,
                DisplayName = localPart,
                Handle = localPart,
                IdToken = idToken,
                RefreshToken = refreshToken,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 120))
            };

            await RefreshUserProfileFromFirestoreAsync();
            SaveSessionEncrypted(CurrentSession);
            SessionChanged?.Invoke();
            return (true, null);
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SignInWithEmailAsync", ex);
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// Opens https://krlz-pen.web.app/?desktop_port=PORT&amp;state=STATE in the system browser
    /// and receives the signed-in Firebase tokens over a local 127.0.0.1 POST callback
    /// (zero tokens ever touch URLs, browser history, or OS command-line logs).
    /// Verifies the received idToken directly against Firebase accounts:lookup before trusting it.
    /// </summary>
    public async Task<(bool Ok, string? Error)> SignInViaBrowserAsync()
    {
        CancelBrowserSignIn();
        _userCancelledBrowserLogin = false;
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _browserLoginCts = cts;
        SessionChanged?.Invoke();

        string state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        HttpListener? listener = null;
        int port = 0;

        // Retry loop prevents TOCTOU race between FindFreeLoopbackPort and listener.Start()
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var candidate = new HttpListener();
            port = FindFreeLoopbackPort();
            candidate.Prefixes.Add($"http://127.0.0.1:{port}/callback/");
            try
            {
                candidate.Start();
                listener = candidate;
                break;
            }
            catch (HttpListenerException)
            {
                candidate.Close();
            }
        }

        if (listener is null)
        {
            if (ReferenceEquals(_browserLoginCts, cts))
                _browserLoginCts = null;
            cts.Dispose();
            SessionChanged?.Invoke();
            return (false, "Could not bind local callback port.");
        }

        try
        {
            using (listener)
            {
                string loginUrl = $"{OnlineConfig.WebAppUrl}/?desktop_port={port}&state={Uri.EscapeDataString(state)}";
                Process.Start(new ProcessStartInfo(loginUrl) { UseShellExecute = true });

                using var reg = cts.Token.Register(() =>
                {
                    try { listener.Stop(); } catch { }
                });

                while (!cts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = await listener.GetContextAsync();
                    }
                    catch when (cts.IsCancellationRequested)
                    {
                        return (false, _userCancelledBrowserLogin ? "Cancelled" : "Timeout");
                    }

                    try
                    {
                        string? origin = ctx.Request.Headers["Origin"];
                        bool allowedOrigin = string.Equals(origin, OnlineConfig.WebAppUrl, StringComparison.OrdinalIgnoreCase);
#if DEBUG
                        allowedOrigin = allowedOrigin || string.Equals(origin, "http://localhost:5173", StringComparison.OrdinalIgnoreCase);
#endif

                        if (allowedOrigin && origin is not null)
                        {
                            ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
                            ctx.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
                            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
                            // Required by Chromium Private Network Access (PNA) for HTTPS -> 127.0.0.1 preflight
                            ctx.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
                        }

                        if (string.Equals(ctx.Request.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                        {
                            ctx.Response.StatusCode = allowedOrigin ? 204 : 403;
                            ctx.Response.Close();
                            continue;
                        }

                        if (!allowedOrigin || !string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                        {
                            ctx.Response.StatusCode = 403;
                            ctx.Response.Close();
                            continue;
                        }

                        string? json = await ReadBoundedBodyAsync(ctx.Request.InputStream, MaxCallbackBodyBytes, cts.Token);
                        if (json is null)
                        {
                            ctx.Response.StatusCode = 413;
                            ctx.Response.Close();
                            continue;
                        }

                        using var doc = JsonDocument.Parse(json);
                        var root = doc.RootElement;

                        string gotState = root.TryGetProperty("state", out var st) ? (st.GetString() ?? "") : "";
                        byte[] expectedBytes = Encoding.UTF8.GetBytes(state);
                        byte[] gotBytes = Encoding.UTF8.GetBytes(gotState);
                        if (expectedBytes.Length != gotBytes.Length ||
                            !CryptographicOperations.FixedTimeEquals(gotBytes, expectedBytes))
                        {
                            ctx.Response.StatusCode = 403;
                            ctx.Response.Close();
                            continue;
                        }

                        string uid = root.TryGetProperty("uid", out var uProp) ? (uProp.GetString() ?? "") : "";
                        string idToken = root.TryGetProperty("idToken", out var itProp) ? (itProp.GetString() ?? "") : "";
                        string refreshToken = root.TryGetProperty("refreshToken", out var rtProp) ? (rtProp.GetString() ?? "") : "";
                        string displayName = root.TryGetProperty("displayName", out var dn) ? (dn.GetString() ?? "User") : "User";
                        string tag = root.TryGetProperty("tag", out var tg) ? (tg.GetString() ?? "0000") : "0000";
                        string handle = root.TryGetProperty("handle", out var h) ? (h.GetString() ?? $"{displayName}#{tag}") : $"{displayName}#{tag}";
                        string email = root.TryGetProperty("email", out var em) ? (em.GetString() ?? "") : "";

                        if (!OnlineIdValidator.IsSafeKey(uid) || string.IsNullOrEmpty(idToken) || string.IsNullOrEmpty(refreshToken))
                        {
                            ctx.Response.StatusCode = 400;
                            ctx.Response.Close();
                            continue;
                        }

                        // Cryptographically verify idToken via Firebase accounts:lookup and ensure UID matches
                        var verified = await VerifyIdTokenAsync(idToken, cts.Token);
                        if (verified is null || !string.Equals(verified.Value.Uid, uid, StringComparison.Ordinal))
                        {
                            ctx.Response.StatusCode = 401;
                            ctx.Response.Close();
                            continue;
                        }

                        var candidateSession = new OnlineSession
                        {
                            Uid = verified.Value.Uid,
                            Email = string.IsNullOrEmpty(verified.Value.Email) ? email : verified.Value.Email,
                            DisplayName = OnlineIdValidator.Truncate(displayName, 48, "User"),
                            Tag = OnlineIdValidator.Truncate(tag, 8, "0000"),
                            Handle = OnlineIdValidator.Truncate(handle, 60, $"{displayName}#{tag}"),
                            IdToken = idToken,
                            RefreshToken = refreshToken,
                            ExpiresAtUtc = TryExtractJwtExpiryUtc(idToken) ?? DateTimeOffset.UtcNow.AddMinutes(5)
                        };

                        CurrentSession = candidateSession;

                        // Immediately exchange refreshToken so we verify it is valid and obtain an exact 1-hour expiry window
                        string? refreshedToken = await GetValidIdTokenAsync(forceRefresh: true, ct: cts.Token);
                        if (string.IsNullOrEmpty(refreshedToken) || CurrentSession is null)
                        {
                            CurrentSession = null;
                            ctx.Response.StatusCode = 401;
                            ctx.Response.Close();
                            continue;
                        }

                        await RefreshUserProfileFromFirestoreAsync(cts.Token);
                        SaveSessionEncrypted(CurrentSession);

                        byte[] okBytes = Encoding.UTF8.GetBytes("{\"ok\":true}");
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(okBytes, cts.Token);
                        ctx.Response.Close();

                        return (true, null);
                    }
                    catch (OperationCanceledException)
                    {
                        return (false, _userCancelledBrowserLogin ? "Cancelled" : "Timeout");
                    }
                    catch (Exception reqEx)
                    {
                        CrashLogger.LogException("OnlineAuthService.SignInViaBrowserAsync.Request", reqEx);
                        try
                        {
                            ctx.Response.StatusCode = 400;
                            ctx.Response.Close();
                        }
                        catch { }
                    }
                }

                return (false, _userCancelledBrowserLogin ? "Cancelled" : "Timeout");
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SignInViaBrowserAsync", ex);
            return (false, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_browserLoginCts, cts))
                _browserLoginCts = null;
            cts.Dispose();
            SessionChanged?.Invoke();
        }
    }

    private async Task<(string Uid, string Email)?> VerifyIdTokenAsync(string idToken, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { idToken });
            using var resp = await _http.PostAsync(
                $"https://identitytoolkit.googleapis.com/v1/accounts:lookup?key={OnlineConfig.FirebaseApiKey}",
                new StringContent(payload, Encoding.UTF8, "application/json"),
                ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("users", out var users) || users.GetArrayLength() == 0)
                return null;

            var first = users[0];
            string uid = first.TryGetProperty("localId", out var lid) ? (lid.GetString() ?? "") : "";
            string email = first.TryGetProperty("email", out var em) ? (em.GetString() ?? "") : "";
            return string.IsNullOrEmpty(uid) ? null : (uid, email);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ReadBoundedBodyAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[4096];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) return null;
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public void CancelBrowserSignIn()
    {
        var cts = Interlocked.Exchange(ref _browserLoginCts, null);
        if (cts is null)
            return;
        _userCancelledBrowserLogin = true;
        try { cts.Cancel(); } catch { }
        SessionChanged?.Invoke();
    }

    public void SignOut()
    {
        CancelBrowserSignIn();
        CurrentSession = null;
        try
        {
            if (File.Exists(SessionFilePath))
                File.Delete(SessionFilePath);
        }
        catch
        {
            // Ignore cleanup failure
        }
        SessionChanged?.Invoke();
    }

    public async Task<string?> GetValidIdTokenAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        var session = CurrentSession;
        if (session is null)
            return null;

        if (!forceRefresh &&
            !string.IsNullOrEmpty(session.IdToken) &&
            DateTimeOffset.UtcNow < session.ExpiresAtUtc)
        {
            return session.IdToken;
        }

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            session = CurrentSession;
            if (session is null)
                return null;

            if (!forceRefresh &&
                !string.IsNullOrEmpty(session.IdToken) &&
                DateTimeOffset.UtcNow < session.ExpiresAtUtc)
            {
                return session.IdToken;
            }

            if (string.IsNullOrEmpty(session.RefreshToken))
                return null;

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = session.RefreshToken
            });

            using var resp = await _http.PostAsync(
                $"https://securetoken.googleapis.com/v1/token?key={OnlineConfig.FirebaseApiKey}",
                content,
                ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                string errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.BadRequest &&
                    (errBody.Contains("INVALID_REFRESH_TOKEN", StringComparison.OrdinalIgnoreCase) ||
                     errBody.Contains("USER_DISABLED", StringComparison.OrdinalIgnoreCase) ||
                     errBody.Contains("TOKEN_EXPIRED", StringComparison.OrdinalIgnoreCase) ||
                     errBody.Contains("USER_NOT_FOUND", StringComparison.OrdinalIgnoreCase)))
                {
                    if (ReferenceEquals(CurrentSession, session))
                    {
                        CurrentSession = null;
                        try { if (File.Exists(SessionFilePath)) File.Delete(SessionFilePath); } catch { }
                        SessionChanged?.Invoke();
                    }
                }
                return null;
            }

            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            session.IdToken = root.GetProperty("id_token").GetString() ?? "";
            if (root.TryGetProperty("refresh_token", out var rt) && !string.IsNullOrEmpty(rt.GetString()))
                session.RefreshToken = rt.GetString()!;
            int expiresIn = int.TryParse(root.GetProperty("expires_in").GetString(), out int sec) ? sec : 3500;
            session.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 120));

            SaveSessionEncrypted(session);
            return session.IdToken;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.GetValidIdTokenAsync", ex);
            return null;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<HttpResponseMessage?> SendAuthorizedAsync(
        Func<string, HttpRequestMessage> requestFactory,
        CancellationToken ct = default)
    {
        string? token = await GetValidIdTokenAsync(false, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(token))
            return null;

        using var req1 = requestFactory(token);
        var resp = await _http.SendAsync(req1, ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.Unauthorized)
            return resp;

        resp.Dispose();
        string? refreshed = await GetValidIdTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(refreshed))
            return null;

        using var req2 = requestFactory(refreshed);
        return await _http.SendAsync(req2, ct).ConfigureAwait(false);
    }

    public async Task RefreshUserProfileFromFirestoreAsync(CancellationToken ct = default)
    {
        var session = CurrentSession;
        if (session is null || !OnlineIdValidator.IsSafeKey(session.Uid))
            return;

        try
        {
            using var resp = await SendAuthorizedAsync(token =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, $"{OnlineConfig.FirestoreBaseUrl}/users/{Uri.EscapeDataString(session.Uid)}");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                return req;
            }, ct);
            if (resp is null || !resp.IsSuccessStatusCode)
                return;

            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                return;

            string name = OnlineIdValidator.Truncate(ReadFsString(fields, "displayName"), 48);
            string tag = OnlineIdValidator.Truncate(ReadFsString(fields, "tag"), 8);
            string handle = OnlineIdValidator.Truncate(ReadFsString(fields, "handle"), 60);
            if (!string.IsNullOrEmpty(name)) session.DisplayName = name;
            if (!string.IsNullOrEmpty(tag)) session.Tag = tag;
            if (!string.IsNullOrEmpty(handle)) session.Handle = handle;
            SaveSessionEncrypted(session);
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.RefreshUserProfileFromFirestoreAsync", ex);
        }
    }

    public async Task<List<OnlineFriend>> FetchFriendsAsync()
    {
        var result = new List<OnlineFriend>();
        var session = CurrentSession;
        if (session is null)
            return result;

        try
        {
            string payloadJson = JsonSerializer.Serialize(new
            {
                structuredQuery = new
                {
                    from = new[] { new { collectionId = "friendships" } },
                    where = new
                    {
                        fieldFilter = new
                        {
                            field = new { fieldPath = "users" },
                            op = "ARRAY_CONTAINS",
                            value = new { stringValue = session.Uid }
                        }
                    }
                }
            });

            using var resp = await SendAuthorizedAsync(token =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:runQuery");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                return req;
            });
            if (resp is null || !resp.IsSuccessStatusCode)
                return result;

            string body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (!row.TryGetProperty("document", out var d) || !d.TryGetProperty("fields", out var f))
                    continue;

                string docName = d.GetProperty("name").GetString() ?? "";
                string pairId = docName.Split('/').LastOrDefault() ?? "";
                string uidA = ReadFsString(f, "uidA");
                string uidB = ReadFsString(f, "uidB");
                bool otherIsA = uidA != session.Uid;
                string otherUid = otherIsA ? uidA : uidB;
                string otherName = OnlineIdValidator.Truncate(otherIsA ? ReadFsString(f, "nameA") : ReadFsString(f, "nameB"), 48, "Friend");
                string otherHandle = OnlineIdValidator.Truncate(otherIsA ? ReadFsString(f, "handleA") : ReadFsString(f, "handleB"), 60);
                if (OnlineIdValidator.IsSafeKey(otherUid))
                    result.Add(new OnlineFriend(pairId, otherUid, otherName, otherHandle));
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.FetchFriendsAsync", ex);
        }

        return result;
    }

    public async Task<List<OnlineLobbyInvite>> FetchLobbyInvitesAsync()
    {
        var result = new List<OnlineLobbyInvite>();
        var session = CurrentSession;
        if (session is null)
            return result;

        try
        {
            string payloadJson = JsonSerializer.Serialize(new
            {
                structuredQuery = new
                {
                    from = new[] { new { collectionId = "lobbyInvites" } },
                    where = new
                    {
                        fieldFilter = new
                        {
                            field = new { fieldPath = "toUid" },
                            op = "EQUAL",
                            value = new { stringValue = session.Uid }
                        }
                    }
                }
            });

            using var resp = await SendAuthorizedAsync(token =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:runQuery");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                return req;
            });
            if (resp is null || !resp.IsSuccessStatusCode)
                return result;

            string body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (!row.TryGetProperty("document", out var d) || !d.TryGetProperty("fields", out var f))
                    continue;

                string docName = d.GetProperty("name").GetString() ?? "";
                string inviteId = docName.Split('/').LastOrDefault() ?? "";
                string lobbyCode = ReadFsString(f, "lobbyCode");
                if (!OnlineIdValidator.IsSafeKey(inviteId) || !OnlineIdValidator.IsSafeKey(lobbyCode))
                    continue;

                result.Add(new OnlineLobbyInvite(
                    inviteId,
                    ReadFsString(f, "lobbyId"),
                    lobbyCode,
                    OnlineIdValidator.Truncate(ReadFsString(f, "lobbyTitle"), 60, lobbyCode),
                    ReadFsString(f, "hostUid"),
                    OnlineIdValidator.Truncate(ReadFsString(f, "hostName"), 48, "Host"),
                    OnlineIdValidator.Truncate(ReadFsString(f, "hostHandle"), 60)));
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.FetchLobbyInvitesAsync", ex);
        }

        return result;
    }

    public async Task<bool> SendFirestoreLobbyInviteAsync(string friendUid, string lobbyCode, string lobbyTitle)
    {
        var session = CurrentSession;
        if (session is null || !OnlineIdValidator.IsSafeKey(friendUid) || !OnlineIdValidator.IsSafeKey(lobbyCode))
            return false;

        try
        {
            string inviteId = $"{lobbyCode}_{friendUid}";
            if (!OnlineIdValidator.IsSafeKey(inviteId))
                return false;

            string docPath = $"projects/{OnlineConfig.ProjectId}/databases/(default)/documents/lobbyInvites/{Uri.EscapeDataString(inviteId)}";
            string payloadJson = JsonSerializer.Serialize(new
            {
                writes = new object[]
                {
                    new
                    {
                        update = new
                        {
                            name = docPath,
                            fields = new Dictionary<string, object>
                            {
                                ["lobbyId"] = new { stringValue = lobbyCode },
                                ["lobbyCode"] = new { stringValue = lobbyCode },
                                ["lobbyTitle"] = new { stringValue = lobbyTitle.Length > 60 ? lobbyTitle[..60] : lobbyTitle },
                                ["hostUid"] = new { stringValue = session.Uid },
                                ["hostName"] = new { stringValue = session.DisplayName },
                                ["hostHandle"] = new { stringValue = session.Handle },
                                ["toUid"] = new { stringValue = friendUid }
                            }
                        },
                        updateTransforms = new object[]
                        {
                            new
                            {
                                fieldPath = "createdAt",
                                setToServerValue = "REQUEST_TIME"
                            }
                        }
                    }
                }
            });

            using var resp = await SendAuthorizedAsync(token =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:commit");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                return req;
            });
            return resp is not null && resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SendFirestoreLobbyInviteAsync", ex);
            return false;
        }
    }

    public async Task DismissLobbyInviteAsync(string inviteId)
    {
        if (!OnlineIdValidator.IsSafeKey(inviteId))
            return;

        try
        {
            using var _ = await SendAuthorizedAsync(token =>
            {
                var req = new HttpRequestMessage(
                    HttpMethod.Delete,
                    $"{OnlineConfig.FirestoreBaseUrl}/lobbyInvites/{Uri.EscapeDataString(inviteId)}");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                return req;
            });
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static string ReadFsString(JsonElement fields, string key)
    {
        if (fields.TryGetProperty(key, out var prop) && prop.TryGetProperty("stringValue", out var sv))
            return sv.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static string ExtractFirebaseError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                return msg.GetString() ?? "AUTH_ERROR";
        }
        catch { }
        return "AUTH_ERROR";
    }

    private static int FindFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static DateTimeOffset? TryExtractJwtExpiryUtc(string jwt)
    {
        try
        {
            string[] parts = jwt.Split('.');
            if (parts.Length < 2) return null;
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            int pad = (4 - (payload.Length % 4)) % 4;
            if (pad > 0) payload = payload.PadRight(payload.Length + pad, '=');
            byte[] bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.TryGetProperty("exp", out var expProp) && expProp.TryGetInt64(out long expUnix))
            {
                return DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, expUnix - 120));
            }
        }
        catch { }
        return null;
    }

    private static void SaveSessionEncrypted(OnlineSession session)
    {
        byte[]? plain = null;
        try
        {
            lock (SessionFileLock)
            {
                string? dir = Path.GetDirectoryName(SessionFilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                plain = JsonSerializer.SerializeToUtf8Bytes(session);
                byte[]? cipher = DpapiProtect(plain);
                if (cipher is not null)
                {
                    string tmp = $"{SessionFilePath}.{Guid.NewGuid():N}.tmp";
                    File.WriteAllBytes(tmp, cipher);
                    File.Move(tmp, SessionFilePath, overwrite: true);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SaveSessionEncrypted", ex);
        }
        finally
        {
            if (plain is not null)
                CryptographicOperations.ZeroMemory(plain);
        }
    }

    // Native Windows DPAPI (CurrentUser scope + application entropy + explicit native memory wiping)
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static void ZeroNativeMemory(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero || length <= 0) return;
        unsafe
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(ptr.ToPointer(), length));
        }
    }

    private static byte[]? DpapiProtect(byte[] data)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        var entBlob = new DATA_BLOB { cbData = DpapiEntropy.Length, pbData = Marshal.AllocHGlobal(DpapiEntropy.Length) };
        try
        {
            Marshal.Copy(data, 0, inBlob.pbData, data.Length);
            Marshal.Copy(DpapiEntropy, 0, entBlob.pbData, DpapiEntropy.Length);
            if (!CryptProtectData(ref inBlob, "KRLZPenAccount", ref entBlob, IntPtr.Zero, IntPtr.Zero, 0x01 /* CRYPTPROTECT_UI_FORBIDDEN */, out var outBlob))
                return null;
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            ZeroNativeMemory(inBlob.pbData, inBlob.cbData);
            Marshal.FreeHGlobal(inBlob.pbData);
            Marshal.FreeHGlobal(entBlob.pbData);
        }
    }

    private static byte[]? DpapiUnprotect(byte[] data, bool useEntropy)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        IntPtr entPtr = IntPtr.Zero;
        try
        {
            Marshal.Copy(data, 0, inBlob.pbData, data.Length);
            bool ok;
            DATA_BLOB outBlob;
            if (useEntropy)
            {
                entPtr = Marshal.AllocHGlobal(DpapiEntropy.Length);
                Marshal.Copy(DpapiEntropy, 0, entPtr, DpapiEntropy.Length);
                var entBlob = new DATA_BLOB { cbData = DpapiEntropy.Length, pbData = entPtr };
                ok = CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0x01, out outBlob);
            }
            else
            {
                ok = CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01, out outBlob);
            }

            if (!ok)
                return null;

            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero)
                {
                    ZeroNativeMemory(outBlob.pbData, outBlob.cbData);
                    LocalFree(outBlob.pbData);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
            if (entPtr != IntPtr.Zero) Marshal.FreeHGlobal(entPtr);
        }
    }

    public void Dispose()
    {
        CancelBrowserSignIn();
        _http.Dispose();
        _refreshLock.Dispose();
    }
}
