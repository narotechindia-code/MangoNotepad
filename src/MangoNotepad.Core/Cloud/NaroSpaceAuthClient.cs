using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Cloud;

/// <summary>
/// Real HttpClient adapter for the verified NaroSpace Identity API.
/// Never logs passwords, OTP codes, session tokens, or document contents.
/// </summary>
public sealed class NaroSpaceAuthClient : IDisposable
{
    private const string TokenVaultKey = "narospace_session_token";
    private const string UserVaultKey = "narospace_cached_user";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ICredentialVault _vault;

    public NaroSpaceSessionState Session { get; private set; } = new();

    public event EventHandler<NaroSpaceSessionState>? SessionChanged;

    public NaroSpaceAuthClient(ICredentialVault vault, HttpClient? httpClient = null)
    {
        _vault = vault;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri(NaroSpaceConfig.IdentityApiBaseUrl),
            Timeout = TimeSpan.FromSeconds(15)
        };
        if (_http.BaseAddress is null)
        {
            _http.BaseAddress = new Uri(NaroSpaceConfig.IdentityApiBaseUrl);
        }
        _http.DefaultRequestHeaders.Accept.Clear();
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("MangoNotepad-Windows/26.12.25");

        RestoreCachedSessionMetadata();
    }

    public string? GetStoredToken() => _vault.ReadSecret(TokenVaultKey);

    public async Task<NaroSpaceHealthResponse?> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await _http.GetAsync(NaroSpaceConfig.HealthPath, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return await res.Content.ReadFromJsonAsync<NaroSpaceHealthResponse>(cancellationToken: ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool Ok, string Message)> LoginWithPasswordAsync(
        string identifier,
        string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(password))
            return (false, "Email/username and password are required.");

        var payload = new
        {
            identifier = identifier.Trim(),
            password,
            deviceMeta = new
            {
                browserLanguage = System.Globalization.CultureInfo.CurrentCulture.Name,
                timeZone = TimeZoneInfo.Local.Id
            }
        };

        try
        {
            using var res = await _http.PostAsJsonAsync(NaroSpaceConfig.LoginPath, payload, ct).ConfigureAwait(false);
            var body = await res.Content.ReadFromJsonAsync<NaroSpaceAuthResponse>(cancellationToken: ct).ConfigureAwait(false);

            if (res.IsSuccessStatusCode && body?.Ok == true && !string.IsNullOrWhiteSpace(body.SessionToken) && body.User is not null)
            {
                PersistSession(body.SessionToken, body.User);
                return (true, $"Connected as {body.User.DisplayName} (@{body.User.Username}).");
            }

            if (res.StatusCode == HttpStatusCode.Locked)
                return (false, "Account temporarily locked due to failed login attempts.");

            return (false, body?.Error ?? $"Sign-in failed (HTTP {(int)res.StatusCode}).");
        }
        catch (TaskCanceledException)
        {
            return (false, "Connection timed out. MangoNotepad will continue working offline.");
        }
        catch (HttpRequestException)
        {
            return (false, "Unable to reach NaroSpace. Check your internet connection.");
        }
    }

    public async Task<NaroSpaceOtpSendResponse> SendLoginOtpAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
            return new NaroSpaceOtpSendResponse { Ok = false, Error = "Email address is required." };

        try
        {
            using var res = await _http.PostAsJsonAsync(
                NaroSpaceConfig.OtpSendPath,
                new { email = email.Trim(), purpose = "login" },
                ct).ConfigureAwait(false);

            var body = await res.Content.ReadFromJsonAsync<NaroSpaceOtpSendResponse>(cancellationToken: ct).ConfigureAwait(false);
            return body ?? new NaroSpaceOtpSendResponse { Ok = res.IsSuccessStatusCode, Error = $"HTTP {(int)res.StatusCode}" };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new NaroSpaceOtpSendResponse { Ok = false, Error = "Could not reach NaroSpace right now." };
        }
    }

    public async Task<(bool Ok, string Message)> VerifyLoginOtpAsync(string otpId, string otp, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(otpId) || string.IsNullOrWhiteSpace(otp))
            return (false, "OTP code is required.");

        try
        {
            using var res = await _http.PostAsJsonAsync(
                NaroSpaceConfig.OtpVerifyPath,
                new { otpId, otp = otp.Trim() },
                ct).ConfigureAwait(false);

            var body = await res.Content.ReadFromJsonAsync<NaroSpaceAuthResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode && body?.Ok == true && !string.IsNullOrWhiteSpace(body.SessionToken) && body.User is not null)
            {
                PersistSession(body.SessionToken, body.User);
                return (true, $"Connected as {body.User.DisplayName} (@{body.User.Username}).");
            }
            return (false, body?.Error ?? $"Verification failed (HTTP {(int)res.StatusCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Unable to reach NaroSpace right now.");
        }
    }

    public async Task<(bool Ok, bool Expired, string Message)> RefreshCurrentUserAsync(CancellationToken ct = default)
    {
        string? token = _vault.ReadSecret(TokenVaultKey);
        if (string.IsNullOrWhiteSpace(token))
        {
            Session = new NaroSpaceSessionState { IsConnected = false };
            SessionChanged?.Invoke(this, Session);
            return (false, false, "Not connected to NaroSpace.");
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, NaroSpaceConfig.MePath);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);

            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                Session.IsConnected = false;
                Session.IsExpired = true;
                Session.LastError = "Your NaroSpace session has expired. Please sign in again.";
                SessionChanged?.Invoke(this, Session);
                return (false, true, Session.LastError);
            }

            var body = await res.Content.ReadFromJsonAsync<NaroSpaceAuthResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode && body?.Ok == true && body.User is not null)
            {
                PersistSession(token, body.User);
                return (true, false, "Session verified.");
            }

            Session.LastError = body?.Error ?? $"Verification returned HTTP {(int)res.StatusCode}.";
            SessionChanged?.Invoke(this, Session);
            return (false, false, Session.LastError);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Session.LastError = "Offline — using cached account info.";
            SessionChanged?.Invoke(this, Session);
            return (false, false, Session.LastError);
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        string? token = _vault.ReadSecret(TokenVaultKey);
        if (!string.IsNullOrWhiteSpace(token))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, NaroSpaceConfig.LogoutPath);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                await _http.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch
            {
                // Always complete local disconnection even if offline.
            }
        }

        _vault.DeleteSecret(TokenVaultKey);
        _vault.DeleteSecret(UserVaultKey);
        Session = new NaroSpaceSessionState { IsConnected = false };
        SessionChanged?.Invoke(this, Session);
    }

    public void SetOAuthLinkedSession(NaroSpaceUser user, string accessToken, string fingerprint)
    {
        _vault.SaveSecret(TokenVaultKey, accessToken);
        _vault.SaveSecret(UserVaultKey, JsonSerializer.Serialize(user));
        Session = new NaroSpaceSessionState
        {
            IsConnected = true,
            User = user,
            ConnectedAt = DateTimeOffset.UtcNow,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            IsExpired = false,
            LastError = null,
            AuthMethod = "OAuth 2.0 + PKCE (S256)",
            LinkFingerprint = fingerprint
        };
        SessionChanged?.Invoke(this, Session);
    }

    private void PersistSession(string token, NaroSpaceUser user)
    {
        _vault.SaveSecret(TokenVaultKey, token);
        _vault.SaveSecret(UserVaultKey, JsonSerializer.Serialize(user));
        Session = new NaroSpaceSessionState
        {
            IsConnected = true,
            User = user,
            ConnectedAt = Session.ConnectedAt ?? DateTimeOffset.UtcNow,
            LastVerifiedAt = DateTimeOffset.UtcNow,
            IsExpired = false,
            LastError = null
        };
        SessionChanged?.Invoke(this, Session);
    }

    private void RestoreCachedSessionMetadata()
    {
        try
        {
            string? token = _vault.ReadSecret(TokenVaultKey);
            string? userJson = _vault.ReadSecret(UserVaultKey);
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(userJson))
            {
                var user = JsonSerializer.Deserialize<NaroSpaceUser>(userJson);
                if (user is not null)
                {
                    Session = new NaroSpaceSessionState
                    {
                        IsConnected = true,
                        User = user,
                        IsExpired = false
                    };
                }
            }
        }
        catch
        {
            Session = new NaroSpaceSessionState();
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
