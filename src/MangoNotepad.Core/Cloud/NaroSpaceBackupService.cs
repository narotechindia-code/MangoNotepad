using MangoNotepad.Core.Models;
using MangoNotepad.Core.Storage;

namespace MangoNotepad.Core.Cloud;

/// <summary>
/// Abstraction for a remote cloud backup provider once NaroSpace deploys
/// documented document-storage endpoints (e.g. /api/v1/backup/*).
/// </summary>
public interface IBackupStorageProvider
{
    bool IsAvailable { get; }
    string ProviderName { get; }
    Task<BackupOperationResult> UploadAsync(
        MangoDatabase database,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
    Task<BackupOperationResult> RestoreAsync(
        string restoreDirectory,
        MangoDatabase database,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
}

/// <summary>
/// Honest backup coordinator:
///   - Never invents endpoints or fakes successful cloud uploads.
///   - Checks real NaroSpace authentication &amp; network health.
///   - Provides working verified local backup snapshots (.mnbak) to any folder.
/// </summary>
public sealed class NaroSpaceBackupService
{
    private readonly MangoDatabase _database;
    private readonly NaroSpaceAuthClient _authClient;
    private readonly AppPaths _paths;
    private readonly IBackupStorageProvider? _remoteProvider;

    public BackupSyncStatus CurrentStatus { get; private set; } = BackupSyncStatus.Idle;
    public DateTimeOffset? LastBackupAt { get; private set; }
    public string StatusMessage { get; private set; } = "Local storage active";

    public bool IsCloudBackupEndpointAvailable =>
        NaroSpaceConfig.CloudBackupEndpointAvailable && (_remoteProvider?.IsAvailable ?? false);

    public event EventHandler<BackupOperationResult>? StatusUpdated;

    public NaroSpaceBackupService(
        MangoDatabase database,
        NaroSpaceAuthClient authClient,
        AppPaths paths,
        IBackupStorageProvider? remoteProvider = null)
    {
        _database = database;
        _authClient = authClient;
        _paths = paths;
        _remoteProvider = remoteProvider;

        var last = _database.GetRecentBackupRecords(1).FirstOrDefault();
        if (last is not null && last.Status == BackupSyncStatus.Synced)
        {
            LastBackupAt = last.Timestamp;
            CurrentStatus = BackupSyncStatus.Synced;
            StatusMessage = $"Last backup {last.Timestamp.ToLocalTime():g}";
        }
    }

    public async Task<BackupOperationResult> RunCloudBackupAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!_authClient.Session.IsConnected)
        {
            return Publish(new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.AuthExpired,
                Message = "Connect your NaroSpace account first before running cloud backup."
            });
        }

        // Verify network + session against live NaroSpace Identity API
        var (ok, expired, msg) = await _authClient.RefreshCurrentUserAsync(ct).ConfigureAwait(false);
        if (expired)
        {
            return Publish(new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.AuthExpired,
                Message = msg
            });
        }
        if (!ok)
        {
            return Publish(new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.Offline,
                Message = "Offline — local documents remain completely safe. Cloud backup will retry when online."
            });
        }

        if (!IsCloudBackupEndpointAvailable || _remoteProvider is null)
        {
            // Honest capability check — never fabricate a cloud upload response.
            return Publish(new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.LocalOnlyApiUnavailable,
                Message = NaroSpaceConfig.MissingBackupCapabilitySummary
            });
        }

        CurrentStatus = BackupSyncStatus.Uploading;
        StatusMessage = "Uploading backup to NaroSpace...";

        // Retry with exponential backoff (up to 3 attempts) for transient network errors
        Exception? lastEx = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var result = await _remoteProvider.UploadAsync(_database, progress, ct).ConfigureAwait(false);
                return Publish(result);
            }
            catch (OperationCanceledException)
            {
                return Publish(new BackupOperationResult
                {
                    Success = false,
                    Status = BackupSyncStatus.Idle,
                    Message = "Backup cancelled."
                });
            }
            catch (Exception ex)
            {
                lastEx = ex;
                if (attempt < 3)
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct).ConfigureAwait(false);
            }
        }

        return Publish(new BackupOperationResult
        {
            Success = false,
            Status = BackupSyncStatus.Failed,
            Message = $"Cloud backup failed after 3 attempts: {lastEx?.Message}"
        });
    }

    public async Task<BackupOperationResult> CreateLocalSnapshotAsync(
        string? destinationFolder = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        CurrentStatus = BackupSyncStatus.Uploading;
        StatusMessage = "Creating local backup snapshot...";
        string folder = string.IsNullOrWhiteSpace(destinationFolder) ? _paths.BackupsFolder : destinationFolder;
        string fileName = $"MangoNotepad-Backup-{DateTime.Now:yyyyMMdd-HHmmss}{BackupArchiveService.ArchiveExtension}";
        string archivePath = Path.Combine(folder, fileName);

        var result = await BackupArchiveService.CreateArchiveAsync(archivePath, _database, progress, ct).ConfigureAwait(false);
        return Publish(result);
    }

    public async Task<BackupOperationResult> RestoreLocalSnapshotAsync(
        string archivePath,
        string restoreDirectory,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        CurrentStatus = BackupSyncStatus.Downloading;
        StatusMessage = "Restoring backup snapshot...";
        var result = await BackupArchiveService.RestoreArchiveAsync(archivePath, restoreDirectory, _database, progress, ct).ConfigureAwait(false);
        return Publish(result);
    }

    private BackupOperationResult Publish(BackupOperationResult result)
    {
        CurrentStatus = result.Status;
        StatusMessage = result.Message;
        if (result.Success)
            LastBackupAt = result.Timestamp;
        StatusUpdated?.Invoke(this, result);
        return result;
    }
}
