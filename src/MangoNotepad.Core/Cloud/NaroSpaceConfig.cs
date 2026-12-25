namespace MangoNotepad.Core.Cloud;

/// <summary>
/// Verified NaroSpace production API endpoints discovered directly from:
///   X:\NaroSaasSpace\NaroSpace\workers\identity-api
///   X:\NaroSaasSpace\NaroSpace\workers\oauth-server
///   X:\NaroSaasSpace\NaroSpace\apps\web\src\pages\AuthPage.tsx
///   X:\NaroSaasSpace\NaroSpace\apps\web\src\pages\ConsentPage.tsx
///
/// Zero secrets are stored here. OAuth 2.0 uses Authorization Code + PKCE (S256).
/// </summary>
public static class NaroSpaceConfig
{
    public const string IdentityApiBaseUrl = "https://narospace-identity-api.narotechindia.workers.dev";
    public const string OAuthServerBaseUrl = "https://narospace-oauth-server.narotechindia.workers.dev";
    public const string PublicPortalUrl = "https://space.narotech.in";

    // Verified OAuth 2.0 / OIDC routes
    public const string OidcDiscoveryPath = "/.well-known/openid-configuration";
    public const string AuthorizePath = "/oauth/authorize";
    public const string TokenPath = "/oauth/token";
    public const string UserInfoPath = "/oauth/userinfo";
    public const string RevokePath = "/oauth/revoke";

    // Public PKCE desktop client identifier & fixed loopback callback URI
    // Registered in NaroSpace Admin Panel (app_id: mangonotepad-d031, status: active).
    public const string DefaultOAuthClientId = "ns_client_faf80f7984ca94f4ec5c0308";
    public const int LoopbackCallbackPort = 43821;
    public const string LoopbackRedirectUri = "http://127.0.0.1:43821/callback";
    public const string DefaultOAuthScope = "openid profile email";

    // Verified Identity API routes
    public const string HealthPath = "/api/v1/health";
    public const string LoginPath = "/api/v1/auth/login";
    public const string OtpSendPath = "/api/v1/auth/otp/send";
    public const string OtpVerifyPath = "/api/v1/auth/otp/verify";
    public const string MePath = "/api/v1/auth/me";
    public const string LogoutPath = "/api/v1/auth/logout";

    /// <summary>
    /// Flag reflecting verified server capability. Set to true once NaroSpace
    /// deploys a documented document-backup endpoint (e.g. /api/v1/backup/*).
    /// </summary>
    public const bool CloudBackupEndpointAvailable = false;

    public const string MissingBackupCapabilitySummary =
        "Your NaroSpace account connection uses the verified live NaroSpace Identity/OAuth APIs. " +
        "The server does not yet expose a document backup REST endpoint (/api/v1/backup/*), " +
        "so cloud uploads pause automatically when Auto-sync runs until that endpoint is deployed. " +
        "Local Backup Snapshots (.mnbak) work offline right now.";
}
