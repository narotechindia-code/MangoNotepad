using System.IO.Compression;
using System.Text.Json;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Storage;

/// <summary>
/// Creates and restores verified local backup snapshot archives (.mnbak)
/// containing documents, metadata, and SHA-256 checksums.
/// </summary>
public static class BackupArchiveService
{
    public const string ArchiveExtension = ".mnbak";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public sealed class BackupManifest
    {
        public string Format { get; set; } = "MangoNotepad.Backup";
        public int SchemaVersion { get; set; } = 1;
        public string AppVersion { get; set; } = "26.12.25";
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
        public List<BackupManifestEntry> Entries { get; set; } = [];
    }

    public sealed class BackupManifestEntry
    {
        public string DocumentId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? OriginalPath { get; set; }
        public DocumentMode Mode { get; set; }
        public TextEncodingKind Encoding { get; set; }
        public LineEndingKind LineEnding { get; set; }
        public string ArchiveEntryName { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
    }

    public static async Task<BackupOperationResult> CreateArchiveAsync(
        string outputArchivePath,
        MangoDatabase database,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var docs = database.GetRecentDocuments(limit: 500);
        var manifest = new BackupManifest();
        int processed = 0;
        int skipped = 0;
        int failed = 0;

        string? dir = Path.GetDirectoryName(outputArchivePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{outputArchivePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                for (int i = 0; i < docs.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var doc = docs[i];
                    byte[]? payloadBytes = null;

                    if (!string.IsNullOrEmpty(doc.FilePath) && File.Exists(doc.FilePath))
                    {
                        try
                        {
                            payloadBytes = await File.ReadAllBytesAsync(doc.FilePath, ct).ConfigureAwait(false);
                        }
                        catch
                        {
                            failed++;
                            continue;
                        }
                    }
                    else
                    {
                        var recovery = database.GetRecoverySnapshot(doc.Id);
                        if (recovery is not null)
                        {
                            payloadBytes = System.Text.Encoding.UTF8.GetBytes(recovery.ContentPayload);
                        }
                    }

                    if (payloadBytes is null)
                    {
                        skipped++;
                        continue;
                    }

                    string ext = doc.Mode == DocumentMode.Enhanced ? ".mnote" : ".txt";
                    string entryName = $"documents/{doc.Id}{ext}";
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    await using (var es = entry.Open())
                    {
                        await es.WriteAsync(payloadBytes, ct).ConfigureAwait(false);
                    }

                    string sha = MnoteSerializer.ComputeSha256Hex(payloadBytes);
                    manifest.Entries.Add(new BackupManifestEntry
                    {
                        DocumentId = doc.Id,
                        Title = doc.Title,
                        OriginalPath = doc.FilePath,
                        Mode = doc.Mode,
                        Encoding = doc.Encoding,
                        LineEnding = doc.LineEnding,
                        ArchiveEntryName = entryName,
                        Sha256 = sha,
                        SizeBytes = payloadBytes.LongLength
                    });

                    database.RecordBackup(new BackupRecord
                    {
                        DocumentId = doc.Id,
                        ContentSha256 = sha,
                        Target = "local-snapshot",
                        ArchivePath = outputArchivePath,
                        Status = BackupSyncStatus.Synced,
                        Timestamp = DateTimeOffset.UtcNow
                    });

                    processed++;
                    progress?.Report((double)(i + 1) / Math.Max(1, docs.Count));
                }

                var manifestEntry = zip.CreateEntry("backup-manifest.json", CompressionLevel.Optimal);
                await using (var ms = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(ms, manifest, JsonOptions, ct).ConfigureAwait(false);
                }
            }

            if (File.Exists(outputArchivePath))
                File.Replace(tempPath, outputArchivePath, null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, outputArchivePath);

            return new BackupOperationResult
            {
                Success = true,
                Status = BackupSyncStatus.Synced,
                ArchivePath = outputArchivePath,
                DocumentsProcessed = processed,
                DocumentsSkippedUnchanged = skipped,
                DocumentsFailed = failed,
                Message = $"Local backup snapshot created ({processed} document(s) archived)."
            };
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public static async Task<BackupOperationResult> RestoreArchiveAsync(
        string archivePath,
        string restoreDirectory,
        MangoDatabase database,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(archivePath))
        {
            return new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.Failed,
                Message = "Backup archive not found."
            };
        }

        Directory.CreateDirectory(restoreDirectory);
        int restored = 0;
        int failed = 0;

        using var zip = ZipFile.OpenRead(archivePath);
        var manifestEntry = zip.GetEntry("backup-manifest.json");
        if (manifestEntry is null)
        {
            return new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.Failed,
                Message = "Invalid backup archive (missing backup-manifest.json)."
            };
        }

        BackupManifest? manifest;
        await using (var ms = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(ms, JsonOptions, ct).ConfigureAwait(false);
        }

        if (manifest is null)
        {
            return new BackupOperationResult
            {
                Success = false,
                Status = BackupSyncStatus.Failed,
                Message = "Could not read backup manifest."
            };
        }

        for (int i = 0; i < manifest.Entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = manifest.Entries[i];
            var entry = zip.GetEntry(item.ArchiveEntryName);
            if (entry is null)
            {
                failed++;
                continue;
            }

            byte[] bytes;
            await using (var es = entry.Open())
            using (var buffer = new MemoryStream())
            {
                await es.CopyToAsync(buffer, ct).ConfigureAwait(false);
                bytes = buffer.ToArray();
            }

            string sha = MnoteSerializer.ComputeSha256Hex(bytes);
            if (!string.IsNullOrEmpty(item.Sha256) && !string.Equals(sha, item.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                continue;
            }

            string safeName = SanitizeFileName(item.Title);
            string ext = item.Mode == DocumentMode.Enhanced ? ".mnote" : ".txt";
            string targetPath = Path.Combine(restoreDirectory, $"{safeName}{ext}");
            if (File.Exists(targetPath))
            {
                targetPath = Path.Combine(restoreDirectory, $"{safeName}-{item.DocumentId[..6]}{ext}");
            }

            await FileRepository.WriteAllBytesAtomicAsync(targetPath, bytes, ct).ConfigureAwait(false);
            database.UpsertDocument(new DocumentRecord
            {
                Id = item.DocumentId,
                Title = item.Title,
                FilePath = targetPath,
                Mode = item.Mode,
                Encoding = item.Encoding,
                LineEnding = item.LineEnding,
                ContentSha256 = sha,
                SizeBytes = bytes.LongLength,
                LastModifiedAt = DateTimeOffset.UtcNow,
                LastOpenedAt = DateTimeOffset.UtcNow
            });

            restored++;
            progress?.Report((double)(i + 1) / Math.Max(1, manifest.Entries.Count));
        }

        return new BackupOperationResult
        {
            Success = failed == 0 || restored > 0,
            Status = failed == 0 ? BackupSyncStatus.Synced : BackupSyncStatus.Failed,
            ArchivePath = archivePath,
            DocumentsProcessed = restored,
            DocumentsFailed = failed,
            Message = $"Restored {restored} document(s) to {restoreDirectory}" + (failed > 0 ? $" ({failed} failed integrity check)." : ".")
        };
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string cleaned = new(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Untitled" : cleaned.Trim();
    }
}
