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
/// Manages Firebase Authentication, Windows DPAPI-encrypted session persistence,
/// secure 127.0.0.1 POST browser login handoff, and Firestore Friends/Invites queries.
/// </summary>
public sealed class OnlineAuthService : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private CancellationTokenSource? _browserLoginCts;

    public OnlineSession? CurrentSession { get; private set; }
    public bool IsSignedIn => CurrentSession is not null && !string.IsNullOrEmpty(CurrentSession.Uid);
    public bool IsAwaitingBrowserLogin => _browserLoginCts is not null && !_browserLoginCts.IsCancellationRequested;

    public event Action? SessionChanged;

    private static string SessionFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KRLZPen",
        "account.dat");

    public async Task TryRestoreSessionAsync()
    {
        try
        {
            if (!File.Exists(SessionFilePath))
                return;

            byte[] encrypted = await File.ReadAllBytesAsync(SessionFilePath);
            byte[]? plain = DpapiUnprotect(encrypted);
            if (plain is null || plain.Length == 0)
                return;

            var session = JsonSerializer.Deserialize<OnlineSession>(plain);
            if (session is null || string.IsNullOrWhiteSpace(session.RefreshToken))
                return;

            CurrentSession = session;
            string? token = await GetValidIdTokenAsync();
            if (string.IsNullOrEmpty(token))
            {
                CurrentSession = null;
                return;
            }

            await RefreshUserProfileFromFirestoreAsync();
            SessionChanged?.Invoke();
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.TryRestoreSessionAsync", ex);
            CurrentSession = null;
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

            CurrentSession = new OnlineSession
            {
                Uid = uid,
                Email = respEmail,
                DisplayName = respEmail.Split('@')[0],
                Handle = respEmail.Split('@')[0],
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
    /// </summary>
    public async Task<(bool Ok, string? Error)> SignInViaBrowserAsync()
    {
        CancelBrowserSignIn();
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _browserLoginCts = cts;
        SessionChanged?.Invoke();

        int port = FindFreeLoopbackPort();
        string state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/callback/");

        try
        {
            listener.Start();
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
                    return (false, "Cancelled");
                }

                string? origin = ctx.Request.Headers["Origin"];
                bool allowedOrigin = string.Equals(origin, OnlineConfig.WebAppUrl, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(origin, "http://localhost:5173", StringComparison.OrdinalIgnoreCase);

                if (allowedOrigin && origin is not null)
                {
                    ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
                    ctx.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
                    ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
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

                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string json = await reader.ReadToEndAsync(cts.Token);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string gotState = root.TryGetProperty("state", out var st) ? (st.GetString() ?? "") : "";
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(gotState), Encoding.UTF8.GetBytes(state)))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.Close();
                    continue;
                }

                string uid = root.GetProperty("uid").GetString() ?? "";
                string idToken = root.GetProperty("idToken").GetString() ?? "";
                string refreshToken = root.GetProperty("refreshToken").GetString() ?? "";
                string displayName = root.TryGetProperty("displayName", out var dn) ? (dn.GetString() ?? "User") : "User";
                string tag = root.TryGetProperty("tag", out var tg) ? (tg.GetString() ?? "0000") : "0000";
                string handle = root.TryGetProperty("handle", out var h) ? (h.GetString() ?? $"{displayName}#{tag}") : $"{displayName}#{tag}";
                string email = root.TryGetProperty("email", out var em) ? (em.GetString() ?? "") : "";

                if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(idToken) || string.IsNullOrEmpty(refreshToken))
                {
                    ctx.Response.StatusCode = 400;
                    ctx.Response.Close();
                    continue;
                }

                CurrentSession = new OnlineSession
                {
                    Uid = uid,
                    Email = email,
                    DisplayName = displayName,
                    Tag = tag,
                    Handle = handle,
                    IdToken = idToken,
                    RefreshToken = refreshToken,
                    ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(55)
                };

                SaveSessionEncrypted(CurrentSession);

                byte[] okBytes = Encoding.UTF8.GetBytes("{\"ok\":true}");
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(okBytes);
                ctx.Response.Close();

                SessionChanged?.Invoke();
                return (true, null);
            }

            return (false, "Timeout");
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

    public void CancelBrowserSignIn()
    {
        if (_browserLoginCts is null)
            return;
        try { _browserLoginCts.Cancel(); } catch { }
        _browserLoginCts = null;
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

    public async Task<string?> GetValidIdTokenAsync(bool forceRefresh = false)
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

        await _refreshLock.WaitAsync();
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
                content);

            if (!resp.IsSuccessStatusCode)
                return null;

            string body = await resp.Content.ReadAsStringAsync();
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

    public async Task RefreshUserProfileFromFirestoreAsync()
    {
        var session = CurrentSession;
        string? token = await GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token))
            return;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{OnlineConfig.FirestoreBaseUrl}/users/{Uri.EscapeDataString(session.Uid)}");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return;

            string body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                return;

            string name = ReadFsString(fields, "displayName");
            string tag = ReadFsString(fields, "tag");
            string handle = ReadFsString(fields, "handle");
            if (!string.IsNullOrEmpty(name)) session.DisplayName = name;
            if (!string.IsNullOrEmpty(tag)) session.Tag = tag;
            if (!string.IsNullOrEmpty(handle)) session.Handle = handle;
            SaveSessionEncrypted(session);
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
        string? token = await GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token))
            return result;

        try
        {
            var queryPayload = new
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
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:runQuery");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(queryPayload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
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
                string otherName = otherIsA ? ReadFsString(f, "nameA") : ReadFsString(f, "nameB");
                string otherHandle = otherIsA ? ReadFsString(f, "handleA") : ReadFsString(f, "handleB");
                if (!string.IsNullOrEmpty(otherUid))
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
        string? token = await GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token))
            return result;

        try
        {
            var queryPayload = new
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
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:runQuery");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(queryPayload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return result;

            string body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (!row.TryGetProperty("document", out var d) || !d.TryGetProperty("fields", out var f))
                    continue;

                string docName = d.GetProperty("name").GetString() ?? "";
                string inviteId = docName.Split('/').LastOrDefault() ?? "";
                result.Add(new OnlineLobbyInvite(
                    inviteId,
                    ReadFsString(f, "lobbyId"),
                    ReadFsString(f, "lobbyCode"),
                    ReadFsString(f, "lobbyTitle"),
                    ReadFsString(f, "hostUid"),
                    ReadFsString(f, "hostName"),
                    ReadFsString(f, "hostHandle")));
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
        string? token = await GetValidIdTokenAsync();
        if (session is null || string.IsNullOrEmpty(token))
            return false;

        try
        {
            string inviteId = $"{lobbyCode}_{friendUid}";
            string docPath = $"projects/{OnlineConfig.ProjectId}/databases/(default)/documents/lobbyInvites/{inviteId}";

            // Use Firestore commit API with REQUEST_TIME server transform so `createdAt == request.time` passes rules!
            var commitPayload = new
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
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{OnlineConfig.FirestoreBaseUrl}:commit");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(commitPayload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SendFirestoreLobbyInviteAsync", ex);
            return false;
        }
    }

    public async Task DismissLobbyInviteAsync(string inviteId)
    {
        string? token = await GetValidIdTokenAsync();
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(inviteId))
            return;

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Delete,
                $"{OnlineConfig.FirestoreBaseUrl}/lobbyInvites/{Uri.EscapeDataString(inviteId)}");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var _ = await _http.SendAsync(req);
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

    private static void SaveSessionEncrypted(OnlineSession session)
    {
        try
        {
            string? dir = Path.GetDirectoryName(SessionFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(session);
            byte[]? cipher = DpapiProtect(plain);
            if (cipher is not null)
                File.WriteAllBytes(SessionFilePath, cipher);
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlineAuthService.SaveSessionEncrypted", ex);
        }
    }

    // Native Windows DPAPI (CurrentUser scope) — zero extra NuGet packages required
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
        IntPtr pOptionalEntropy,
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[]? DpapiProtect(byte[] data)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, inBlob.pbData, data.Length);
            if (!CryptProtectData(ref inBlob, "KRLZPenAccount", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01 /* CRYPTPROTECT_UI_FORBIDDEN */, out var outBlob))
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
            Marshal.FreeHGlobal(inBlob.pbData);
        }
    }

    private static byte[]? DpapiUnprotect(byte[] data)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, inBlob.pbData, data.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01, out var outBlob))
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
            Marshal.FreeHGlobal(inBlob.pbData);
        }
    }

    public void Dispose()
    {
        CancelBrowserSignIn();
        _http.Dispose();
        _refreshLock.Dispose();
    }
}
