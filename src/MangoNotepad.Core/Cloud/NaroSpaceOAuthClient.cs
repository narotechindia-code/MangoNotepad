using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Cloud;

/// <summary>
/// Standards-compliant OAuth 2.0 Authorization Code + PKCE (S256) loopback client
/// for NaroSpace (https://space.narotech.in / narospace-oauth-server.narotechindia.workers.dev).
///
/// Security guarantees:
///   - CSPRNG 256-bit code_verifier + SHA-256 (S256) code_challenge
///   - CSPRNG state parameter validated with CryptographicOperations.FixedTimeEquals (CSRF protection)
///   - CSPRNG nonce parameter
///   - Strictly loopback listener (127.0.0.1 only), shut down immediately after callback
///   - Tokens encrypted at rest via ICredentialVault (Windows PasswordVault / DPAPI CurrentUser)
///   - SHA-256 session integrity fingerprint stored alongside linked account metadata
///   - Refresh-token rotation + server-side token revocation on disconnect
///   - Never logs secrets, codes, verifiers, or access tokens
/// </summary>
public sealed class NaroSpaceOAuthClient : IDisposable
{
    private const string AccessTokenKey = "narospace_oauth_access_token";
    private const string RefreshTokenKey = "narospace_oauth_refresh_token";
    private const string FingerprintKey = "narospace_oauth_fingerprint";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ICredentialVault _vault;
    private CancellationTokenSource? _activeLoginCts;

    public string ClientId { get; set; } = NaroSpaceConfig.DefaultOAuthClientId;

    public NaroSpaceOAuthClient(ICredentialVault vault, HttpClient? httpClient = null)
    {
        _vault = vault;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri(NaroSpaceConfig.OAuthServerBaseUrl),
            Timeout = TimeSpan.FromSeconds(20)
        };
        if (_http.BaseAddress is null)
            _http.BaseAddress = new Uri(NaroSpaceConfig.OAuthServerBaseUrl);
        _http.DefaultRequestHeaders.Accept.Clear();
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("MangoNotepad-Windows/26.12.25");
    }

    public static (string Verifier, string Challenge) GeneratePkcePair()
    {
        byte[] verifierBytes = RandomNumberGenerator.GetBytes(32);
        string verifier = Base64UrlEncode(verifierBytes);
        byte[] challengeBytes = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        string challenge = Base64UrlEncode(challengeBytes);
        return (verifier, challenge);
    }

    public static string GenerateRandomUrlSafeToken(int byteCount = 24) =>
        Base64UrlEncode(RandomNumberGenerator.GetBytes(byteCount));

    public static string ComputeTokenFingerprint(string accessToken, string userSub)
    {
        byte[] data = Encoding.UTF8.GetBytes($"MangoNotepad.Link.v1:{userSub}:{accessToken}");
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public string BuildAuthorizeUrl(string codeChallenge, string state, string nonce, string? clientIdOverride = null)
    {
        string cid = string.IsNullOrWhiteSpace(clientIdOverride) ? ClientId : clientIdOverride.Trim();
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = cid,
            ["redirect_uri"] = NaroSpaceConfig.LoopbackRedirectUri,
            ["scope"] = NaroSpaceConfig.DefaultOAuthScope,
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        };
        string qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{NaroSpaceConfig.OAuthServerBaseUrl}{NaroSpaceConfig.AuthorizePath}?{qs}";
    }

    public void CancelPendingSignIn()
    {
        try { _activeLoginCts?.Cancel(); } catch { }
    }

    public async Task<(bool Ok, NaroSpaceUser? User, string Message)> SignInWithBrowserAsync(
        string? clientIdOverride = null,
        CancellationToken externalCt = default)
    {
        CancelPendingSignIn();
        _activeLoginCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _activeLoginCts.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = _activeLoginCts.Token;

        string activeClientId = string.IsNullOrWhiteSpace(clientIdOverride) ? ClientId : clientIdOverride.Trim();
        var (verifier, challenge) = GeneratePkcePair();
        string state = GenerateRandomUrlSafeToken(24);
        string nonce = GenerateRandomUrlSafeToken(16);
        string authUrl = BuildAuthorizeUrl(challenge, state, nonce, activeClientId);

        using var listener = new HttpListener();
        string prefix = $"{NaroSpaceConfig.LoopbackRedirectUri}/";
        try
        {
            listener.Prefixes.Add(prefix);
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            return (false, null, $"Could not start local sign-in callback on port {NaroSpaceConfig.LoopbackCallbackPort}: {ex.Message}");
        }

        try
        {
            // Launch the user's default system browser (zero embedded webviews)
            Process.Start(new ProcessStartInfo
            {
                FileName = authUrl,
                UseShellExecute = true
            });

            var contextTask = listener.GetContextAsync();
            using var reg = ct.Register(() => { try { listener.Stop(); } catch { } });

            HttpListenerContext ctx;
            try
            {
                ctx = await contextTask.ConfigureAwait(false);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return (false, null, "Browser sign-in was cancelled or timed out.");
            }

            string? errorParam = ctx.Request.QueryString["error"];
            string? codeParam = ctx.Request.QueryString["code"];
            string? returnedState = ctx.Request.QueryString["state"];

            // Constant-time CSRF state check
            bool stateValid = !string.IsNullOrEmpty(returnedState) &&
                CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(state),
                    Encoding.UTF8.GetBytes(returnedState));

            if (!string.IsNullOrEmpty(errorParam))
            {
                await WriteCallbackHtmlAsync(ctx.Response, success: false,
                    "Sign-in cancelled",
                    $"NaroSpace returned: {WebUtility.HtmlEncode(errorParam)}. You can close this browser tab.").ConfigureAwait(false);
                return (false, null, $"Sign-in was denied or cancelled ({errorParam}).");
            }

            if (!stateValid || string.IsNullOrWhiteSpace(codeParam))
            {
                await WriteCallbackHtmlAsync(ctx.Response, success: false,
                    "Security verification failed",
                    "The OAuth state signature did not match. Please retry sign-in from MangoNotepad.").ConfigureAwait(false);
                return (false, null, "OAuth CSRF state verification failed. Sign-in aborted for your security.");
            }

            // Exchange authorization code + PKCE S256 verifier for tokens
            var (tokenOk, tokenErr, tokens) = await ExchangeAuthorizationCodeAsync(
                codeParam, activeClientId, NaroSpaceConfig.LoopbackRedirectUri, verifier, ct).ConfigureAwait(false);

            if (!tokenOk || tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken))
            {
                await WriteCallbackHtmlAsync(ctx.Response, success: false,
                    "Could not complete sign-in",
                    WebUtility.HtmlEncode(tokenErr ?? "Token exchange failed.")).ConfigureAwait(false);
                return (false, null, tokenErr ?? "Token exchange failed.");
            }

            // Retrieve verified pairwise user profile
            var user = await FetchUserInfoAsync(tokens.AccessToken, ct).ConfigureAwait(false);
            if (user is null)
            {
                await WriteCallbackHtmlAsync(ctx.Response, success: false,
                    "Could not read profile",
                    "Sign-in succeeded, but reading your NaroSpace user profile failed.").ConfigureAwait(false);
                return (false, null, "Could not fetch NaroSpace user profile.");
            }

            // Store tokens & SHA-256 link fingerprint securely
            _vault.SaveSecret(AccessTokenKey, tokens.AccessToken);
            if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
                _vault.SaveSecret(RefreshTokenKey, tokens.RefreshToken);
            _vault.SaveSecret(FingerprintKey, ComputeTokenFingerprint(tokens.AccessToken, user.Uid));

            await WriteCallbackHtmlAsync(ctx.Response, success: true,
                "Signed in to MangoNotepad",
                $"Linked securely to <strong>@{WebUtility.HtmlEncode(user.Username)}</strong> with OAuth 2.0 + PKCE (SHA-256). You can close this tab and return to MangoNotepad.").ConfigureAwait(false);

            return (true, user, $"Securely linked as {user.DisplayName} (@{user.Username}) via OAuth 2.0 + PKCE (SHA-256).");
        }
        catch (HttpListenerException) when (ct.IsCancellationRequested)
        {
            return (false, null, "Browser sign-in timed out or was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, null, $"Browser sign-in failed: {ex.Message}");
        }
        finally
        {
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
            _activeLoginCts?.Dispose();
            _activeLoginCts = null;
        }
    }

    public async Task<(bool Ok, string? Error, OAuthTokenResponse? Tokens)> ExchangeAuthorizationCodeAsync(
        string code,
        string clientId,
        string redirectUri,
        string codeVerifier,
        CancellationToken ct = default)
    {
        try
        {
            using var res = await _http.PostAsJsonAsync(NaroSpaceConfig.TokenPath, new
            {
                grant_type = "authorization_code",
                code,
                client_id = clientId,
                redirect_uri = redirectUri,
                code_verifier = codeVerifier
            }, ct).ConfigureAwait(false);

            var data = await res.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode && data is not null && !string.IsNullOrWhiteSpace(data.AccessToken))
                return (true, null, data);

            return (false, data?.ErrorDescription ?? data?.Error ?? $"HTTP {(int)res.StatusCode}", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Unable to reach NaroSpace OAuth token endpoint.", null);
        }
    }

    public async Task<bool> RefreshAccessTokenAsync(string? clientIdOverride = null, CancellationToken ct = default)
    {
        string? refresh = _vault.ReadSecret(RefreshTokenKey);
        if (string.IsNullOrWhiteSpace(refresh)) return false;

        string cid = string.IsNullOrWhiteSpace(clientIdOverride) ? ClientId : clientIdOverride.Trim();
        try
        {
            using var res = await _http.PostAsJsonAsync(NaroSpaceConfig.TokenPath, new
            {
                grant_type = "refresh_token",
                refresh_token = refresh,
                client_id = cid
            }, ct).ConfigureAwait(false);

            var data = await res.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode || data is null || string.IsNullOrWhiteSpace(data.AccessToken))
                return false;

            _vault.SaveSecret(AccessTokenKey, data.AccessToken);
            if (!string.IsNullOrWhiteSpace(data.RefreshToken))
                _vault.SaveSecret(RefreshTokenKey, data.RefreshToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<NaroSpaceUser?> FetchUserInfoAsync(string accessToken, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, NaroSpaceConfig.UserInfoPath);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            var info = await res.Content.ReadFromJsonAsync<OAuthUserInfoResponse>(cancellationToken: ct).ConfigureAwait(false);
            if (info is null || string.IsNullOrWhiteSpace(info.Sub)) return null;

            return new NaroSpaceUser
            {
                Uid = info.Sub,
                Username = info.PreferredUsername ?? info.Sub,
                DisplayName = info.Name ?? info.PreferredUsername ?? info.Sub,
                Email = info.Email ?? string.Empty,
                EmailVerified = info.EmailVerified,
                AvatarDataUrl = info.Picture
            };
        }
        catch
        {
            return null;
        }
    }

    public string? GetStoredAccessToken() => _vault.ReadSecret(AccessTokenKey);
    public string? GetStoredFingerprint() => _vault.ReadSecret(FingerprintKey);

    public async Task RevokeAndClearAsync(CancellationToken ct = default)
    {
        foreach (string key in new[] { AccessTokenKey, RefreshTokenKey })
        {
            string? token = _vault.ReadSecret(key);
            if (!string.IsNullOrWhiteSpace(token))
            {
                try
                {
                    await _http.PostAsJsonAsync(NaroSpaceConfig.RevokePath, new { token }, ct).ConfigureAwait(false);
                }
                catch { }
            }
            _vault.DeleteSecret(key);
        }
        _vault.DeleteSecret(FingerprintKey);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static async Task WriteCallbackHtmlAsync(HttpListenerResponse response, bool success, string title, string body)
    {
        string accent = success ? "#FF6A00" : "#C42B1C";
        string html = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <title>{{WebUtility.HtmlEncode(title)}} — MangoNotepad</title>
              <style>
                body { font-family: 'Segoe UI Variable', 'Segoe UI', system-ui, sans-serif; background: #141414; color: #F5F5F5; display: flex; align-items: center; justify-content: center; height: 100vh; margin: 0; }
                .card { background: #1F1F1F; border: 1px solid #333; border-radius: 12px; padding: 32px 36px; max-width: 440px; text-align: center; }
                .dot { width: 12px; height: 12px; border-radius: 99px; background: {{accent}}; display: inline-block; margin-bottom: 14px; }
                h1 { font-size: 20px; margin: 0 0 10px; font-weight: 600; }
                p { font-size: 13.5px; line-height: 1.5; color: #CFCFCF; margin: 0; }
              </style>
            </head>
            <body>
              <div class="card">
                <div class="dot"></div>
                <h1>{{WebUtility.HtmlEncode(title)}}</h1>
                <p>{{body}}</p>
              </div>
            </body>
            </html>
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(html);
        response.StatusCode = success ? 200 : 400;
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    public void Dispose()
    {
        CancelPendingSignIn();
        if (_ownsHttp)
            _http.Dispose();
    }
}

public sealed class OAuthTokenResponse
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; set; }

    [JsonPropertyName("token_type")]
    public string? TokenType { get; set; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }

    [JsonPropertyName("scope")]
    public string? Scope { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("error_description")]
    public string? ErrorDescription { get; set; }
}

public sealed class OAuthUserInfoResponse
{
    [JsonPropertyName("sub")]
    public string Sub { get; set; } = string.Empty;

    [JsonPropertyName("app_id")]
    public string? AppId { get; set; }

    [JsonPropertyName("preferred_username")]
    public string? PreferredUsername { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("email_verified")]
    public bool EmailVerified { get; set; }

    [JsonPropertyName("picture")]
    public string? Picture { get; set; }
}
