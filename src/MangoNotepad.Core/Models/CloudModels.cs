using System.Text.Json.Serialization;

namespace MangoNotepad.Core.Models;

// Verified DTOs matching X:\NaroSaasSpace\NaroSpace\workers\identity-api\src\routes\auth.ts

public sealed class NaroSpaceHealthResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("service")]
    public string? Service { get; set; }

    [JsonPropertyName("developer")]
    public string? Developer { get; set; }

    [JsonPropertyName("database")]
    public string? Database { get; set; }

    [JsonPropertyName("timestamp")]
    public string? Timestamp { get; set; }
}

public sealed class NaroSpaceUser
{
    [JsonPropertyName("uid")]
    public string Uid { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("bio")]
    public string? Bio { get; set; }

    [JsonPropertyName("avatarDataUrl")]
    public string? AvatarDataUrl { get; set; }

    [JsonPropertyName("emailVerified")]
    public bool EmailVerified { get; set; }

    [JsonPropertyName("accountStatus")]
    public string? AccountStatus { get; set; }
}

public sealed class NaroSpaceAuthResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("sessionToken")]
    public string? SessionToken { get; set; }

    [JsonPropertyName("user")]
    public NaroSpaceUser? User { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

public sealed class NaroSpaceOtpSendResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("otpId")]
    public string? OtpId { get; set; }

    [JsonPropertyName("emailDelivered")]
    public bool EmailDelivered { get; set; }

    [JsonPropertyName("deliveryError")]
    public string? DeliveryError { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class NaroSpaceSessionState
{
    public bool IsConnected { get; set; }
    public NaroSpaceUser? User { get; set; }
    public DateTimeOffset? ConnectedAt { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
    public bool IsExpired { get; set; }
    public string? LastError { get; set; }
    public string AuthMethod { get; set; } = "Identity API";
    public string? LinkFingerprint { get; set; }
}

public enum BackupSyncStatus
{
    Idle = 0,
    Queued = 1,
    Uploading = 2,
    Downloading = 3,
    Synced = 4,
    LocalOnlyApiUnavailable = 5,
    Offline = 6,
    AuthExpired = 7,
    Conflict = 8,
    Failed = 9
}

public sealed class BackupRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DocumentId { get; set; } = string.Empty;
    public string ContentSha256 { get; set; } = string.Empty;
    public string Target { get; set; } = "local-snapshot"; // "local-snapshot" or "narospace-cloud"
    public string? RemoteVersion { get; set; }
    public string? ArchivePath { get; set; }
    public BackupSyncStatus Status { get; set; } = BackupSyncStatus.Idle;
    public string? ErrorMessage { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackupOperationResult
{
    public bool Success { get; set; }
    public BackupSyncStatus Status { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? ArchivePath { get; set; }
    public int DocumentsProcessed { get; set; }
    public int DocumentsSkippedUnchanged { get; set; }
    public int DocumentsFailed { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}
