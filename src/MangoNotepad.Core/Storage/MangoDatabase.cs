using MangoNotepad.Core.Models;
using Microsoft.Data.Sqlite;

namespace MangoNotepad.Core.Storage;

public sealed class MangoDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private bool _initialized;

    public string DatabasePath { get; }

    public MangoDatabase(string databasePath)
    {
        DatabasePath = databasePath;
        string? dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public void Initialize()
    {
        lock (_gate)
        {
            if (_initialized) return;
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA foreign_keys = ON;

                CREATE TABLE IF NOT EXISTS schema_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS documents (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    file_path TEXT,
                    mode INTEGER NOT NULL DEFAULT 0,
                    encoding INTEGER NOT NULL DEFAULT 0,
                    line_ending INTEGER NOT NULL DEFAULT 0,
                    content_sha256 TEXT NOT NULL DEFAULT '',
                    size_bytes INTEGER NOT NULL DEFAULT 0,
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    is_deleted INTEGER NOT NULL DEFAULT 0,
                    preview_text TEXT,
                    created_at TEXT NOT NULL,
                    last_modified_at TEXT NOT NULL,
                    last_opened_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_documents_path ON documents(file_path);
                CREATE INDEX IF NOT EXISTS idx_documents_recent ON documents(is_deleted, last_opened_at DESC);
                CREATE INDEX IF NOT EXISTS idx_documents_pinned ON documents(is_deleted, is_pinned DESC, last_modified_at DESC);

                CREATE TABLE IF NOT EXISTS tab_sessions (
                    tab_id TEXT PRIMARY KEY,
                    window_id TEXT NOT NULL,
                    document_id TEXT NOT NULL,
                    title TEXT NOT NULL,
                    file_path TEXT,
                    mode INTEGER NOT NULL DEFAULT 0,
                    encoding INTEGER NOT NULL DEFAULT 0,
                    line_ending INTEGER NOT NULL DEFAULT 0,
                    tab_order INTEGER NOT NULL DEFAULT 0,
                    is_active INTEGER NOT NULL DEFAULT 0,
                    is_dirty INTEGER NOT NULL DEFAULT 0,
                    caret_index INTEGER NOT NULL DEFAULT 0,
                    selection_length INTEGER NOT NULL DEFAULT 0,
                    scroll_offset REAL NOT NULL DEFAULT 0,
                    zoom_percent INTEGER NOT NULL DEFAULT 100,
                    word_wrap INTEGER NOT NULL DEFAULT 1,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS closed_tabs (
                    id TEXT PRIMARY KEY,
                    document_id TEXT NOT NULL,
                    title TEXT NOT NULL,
                    file_path TEXT,
                    mode INTEGER NOT NULL DEFAULT 0,
                    recovery_content TEXT,
                    encoding INTEGER NOT NULL DEFAULT 0,
                    line_ending INTEGER NOT NULL DEFAULT 0,
                    caret_index INTEGER NOT NULL DEFAULT 0,
                    closed_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS recovery_snapshots (
                    document_id TEXT PRIMARY KEY,
                    file_path TEXT,
                    title TEXT NOT NULL,
                    mode INTEGER NOT NULL DEFAULT 0,
                    encoding INTEGER NOT NULL DEFAULT 0,
                    line_ending INTEGER NOT NULL DEFAULT 0,
                    content_payload TEXT NOT NULL,
                    content_sha256 TEXT NOT NULL DEFAULT '',
                    is_dirty INTEGER NOT NULL DEFAULT 0,
                    saved_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS image_assets (
                    asset_id TEXT PRIMARY KEY,
                    sha256 TEXT NOT NULL,
                    mime_type TEXT NOT NULL,
                    size_bytes INTEGER NOT NULL,
                    local_path TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS backup_records (
                    id TEXT PRIMARY KEY,
                    document_id TEXT NOT NULL,
                    content_sha256 TEXT NOT NULL,
                    target TEXT NOT NULL,
                    remote_version TEXT,
                    archive_path TEXT,
                    status INTEGER NOT NULL,
                    error_message TEXT,
                    timestamp TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_backup_doc ON backup_records(document_id, timestamp DESC);

                INSERT OR REPLACE INTO schema_meta(key, value) VALUES ('schema_version', '1');
                """;
            cmd.ExecuteNonQuery();
            _initialized = true;
        }
    }

    public bool CheckIntegrity(out string message)
    {
        lock (_gate)
        {
            try
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA integrity_check;";
                var result = cmd.ExecuteScalar()?.ToString() ?? "unknown";
                message = result;
                return string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }
    }

    public void UpsertDocument(DocumentRecord doc)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO documents (
                    id, title, file_path, mode, encoding, line_ending, content_sha256,
                    size_bytes, is_pinned, is_deleted, preview_text, created_at, last_modified_at, last_opened_at
                ) VALUES (
                    $id, $title, $path, $mode, $enc, $le, $sha,
                    $size, $pin, $del, $preview, $created, $mod, $opened
                )
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    file_path = excluded.file_path,
                    mode = excluded.mode,
                    encoding = excluded.encoding,
                    line_ending = excluded.line_ending,
                    content_sha256 = excluded.content_sha256,
                    size_bytes = excluded.size_bytes,
                    is_pinned = excluded.is_pinned,
                    is_deleted = excluded.is_deleted,
                    preview_text = excluded.preview_text,
                    last_modified_at = excluded.last_modified_at,
                    last_opened_at = excluded.last_opened_at;
                """;
            cmd.Parameters.AddWithValue("$id", doc.Id);
            cmd.Parameters.AddWithValue("$title", doc.Title);
            cmd.Parameters.AddWithValue("$path", (object?)doc.FilePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mode", (int)doc.Mode);
            cmd.Parameters.AddWithValue("$enc", (int)doc.Encoding);
            cmd.Parameters.AddWithValue("$le", (int)doc.LineEnding);
            cmd.Parameters.AddWithValue("$sha", doc.ContentSha256);
            cmd.Parameters.AddWithValue("$size", doc.SizeBytes);
            cmd.Parameters.AddWithValue("$pin", doc.IsPinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$del", doc.IsDeleted ? 1 : 0);
            cmd.Parameters.AddWithValue("$preview", (object?)TruncatePreview(doc.PreviewText) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", doc.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$mod", doc.LastModifiedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$opened", doc.LastOpenedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public DocumentRecord? FindDocumentByPath(string filePath)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM documents WHERE LOWER(file_path) = LOWER($path) AND is_deleted = 0 LIMIT 1;";
            cmd.Parameters.AddWithValue("$path", filePath);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadDocument(r) : null;
        }
    }

    public List<DocumentRecord> GetRecentDocuments(int limit = 25)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM documents WHERE is_deleted = 0 ORDER BY is_pinned DESC, last_opened_at DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$lim", limit);
            return ReadDocuments(cmd);
        }
    }

    public List<DocumentRecord> GetPinnedDocuments()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM documents WHERE is_deleted = 0 AND is_pinned = 1 ORDER BY last_modified_at DESC;";
            return ReadDocuments(cmd);
        }
    }

    public List<DocumentRecord> SearchDocuments(string query, int limit = 50)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            string like = $"%{query.Trim()}%";
            cmd.CommandText = """
                SELECT * FROM documents
                WHERE is_deleted = 0 AND (title LIKE $q OR COALESCE(file_path, '') LIKE $q OR COALESCE(preview_text, '') LIKE $q)
                ORDER BY is_pinned DESC, last_modified_at DESC
                LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$q", like);
            cmd.Parameters.AddWithValue("$lim", limit);
            return ReadDocuments(cmd);
        }
    }

    public void SetPinned(string documentId, bool pinned)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE documents SET is_pinned = $pin WHERE id = $id;";
            cmd.Parameters.AddWithValue("$pin", pinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", documentId);
            cmd.ExecuteNonQuery();
        }
    }

    public void SoftDeleteDocument(string documentId)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE documents SET is_deleted = 1 WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", documentId);
            cmd.ExecuteNonQuery();
        }
    }

    public void RestoreDeletedDocument(string documentId)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE documents SET is_deleted = 0, last_opened_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", documentId);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveTabSession(string windowId, IEnumerable<TabSessionEntry> tabs)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM tab_sessions WHERE window_id = $wid;";
                del.Parameters.AddWithValue("$wid", windowId);
                del.ExecuteNonQuery();
            }

            int order = 0;
            foreach (var tab in tabs)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO tab_sessions (
                        tab_id, window_id, document_id, title, file_path, mode, encoding, line_ending,
                        tab_order, is_active, is_dirty, caret_index, selection_length, scroll_offset,
                        zoom_percent, word_wrap, updated_at
                    ) VALUES (
                        $tid, $wid, $did, $title, $path, $mode, $enc, $le,
                        $ord, $active, $dirty, $caret, $sel, $scroll,
                        $zoom, $wrap, $upd
                    );
                    """;
                ins.Parameters.AddWithValue("$tid", tab.TabId);
                ins.Parameters.AddWithValue("$wid", windowId);
                ins.Parameters.AddWithValue("$did", tab.DocumentId);
                ins.Parameters.AddWithValue("$title", tab.Title);
                ins.Parameters.AddWithValue("$path", (object?)tab.FilePath ?? DBNull.Value);
                ins.Parameters.AddWithValue("$mode", (int)tab.Mode);
                ins.Parameters.AddWithValue("$enc", (int)tab.Encoding);
                ins.Parameters.AddWithValue("$le", (int)tab.LineEnding);
                ins.Parameters.AddWithValue("$ord", order++);
                ins.Parameters.AddWithValue("$active", tab.IsActive ? 1 : 0);
                ins.Parameters.AddWithValue("$dirty", tab.IsDirty ? 1 : 0);
                ins.Parameters.AddWithValue("$caret", tab.CaretIndex);
                ins.Parameters.AddWithValue("$sel", tab.SelectionLength);
                ins.Parameters.AddWithValue("$scroll", tab.ScrollOffset);
                ins.Parameters.AddWithValue("$zoom", tab.ZoomPercent);
                ins.Parameters.AddWithValue("$wrap", tab.WordWrap ? 1 : 0);
                ins.Parameters.AddWithValue("$upd", DateTimeOffset.UtcNow.ToString("O"));
                ins.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public List<TabSessionEntry> LoadTabSession(string windowId = "main")
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM tab_sessions WHERE window_id = $wid ORDER BY tab_order ASC;";
            cmd.Parameters.AddWithValue("$wid", windowId);
            var list = new List<TabSessionEntry>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TabSessionEntry
                {
                    TabId = r.GetString(r.GetOrdinal("tab_id")),
                    WindowId = r.GetString(r.GetOrdinal("window_id")),
                    DocumentId = r.GetString(r.GetOrdinal("document_id")),
                    Title = r.GetString(r.GetOrdinal("title")),
                    FilePath = r.IsDBNull(r.GetOrdinal("file_path")) ? null : r.GetString(r.GetOrdinal("file_path")),
                    Mode = (DocumentMode)r.GetInt32(r.GetOrdinal("mode")),
                    Encoding = (TextEncodingKind)r.GetInt32(r.GetOrdinal("encoding")),
                    LineEnding = (LineEndingKind)r.GetInt32(r.GetOrdinal("line_ending")),
                    TabOrder = r.GetInt32(r.GetOrdinal("tab_order")),
                    IsActive = r.GetInt32(r.GetOrdinal("is_active")) == 1,
                    IsDirty = r.GetInt32(r.GetOrdinal("is_dirty")) == 1,
                    CaretIndex = r.GetInt32(r.GetOrdinal("caret_index")),
                    SelectionLength = r.GetInt32(r.GetOrdinal("selection_length")),
                    ScrollOffset = r.GetDouble(r.GetOrdinal("scroll_offset")),
                    ZoomPercent = r.GetInt32(r.GetOrdinal("zoom_percent")),
                    WordWrap = r.GetInt32(r.GetOrdinal("word_wrap")) == 1,
                    UpdatedAt = ParseDate(r.GetString(r.GetOrdinal("updated_at")))
                });
            }
            return list;
        }
    }

    public void SaveRecoverySnapshot(RecoverySnapshot snapshot)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO recovery_snapshots (
                    document_id, file_path, title, mode, encoding, line_ending,
                    content_payload, content_sha256, is_dirty, saved_at
                ) VALUES (
                    $did, $path, $title, $mode, $enc, $le,
                    $payload, $sha, $dirty, $saved
                )
                ON CONFLICT(document_id) DO UPDATE SET
                    file_path = excluded.file_path,
                    title = excluded.title,
                    mode = excluded.mode,
                    encoding = excluded.encoding,
                    line_ending = excluded.line_ending,
                    content_payload = excluded.content_payload,
                    content_sha256 = excluded.content_sha256,
                    is_dirty = excluded.is_dirty,
                    saved_at = excluded.saved_at;
                """;
            cmd.Parameters.AddWithValue("$did", snapshot.DocumentId);
            cmd.Parameters.AddWithValue("$path", (object?)snapshot.FilePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", snapshot.Title);
            cmd.Parameters.AddWithValue("$mode", (int)snapshot.Mode);
            cmd.Parameters.AddWithValue("$enc", (int)snapshot.Encoding);
            cmd.Parameters.AddWithValue("$le", (int)snapshot.LineEnding);
            cmd.Parameters.AddWithValue("$payload", snapshot.ContentPayload);
            cmd.Parameters.AddWithValue("$sha", snapshot.ContentSha256);
            cmd.Parameters.AddWithValue("$dirty", snapshot.IsDirty ? 1 : 0);
            cmd.Parameters.AddWithValue("$saved", snapshot.SavedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public RecoverySnapshot? GetRecoverySnapshot(string documentId)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM recovery_snapshots WHERE document_id = $did LIMIT 1;";
            cmd.Parameters.AddWithValue("$did", documentId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return ReadSnapshot(r);
        }
    }

    public List<RecoverySnapshot> GetDirtyRecoverySnapshots()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM recovery_snapshots WHERE is_dirty = 1 ORDER BY saved_at DESC;";
            var list = new List<RecoverySnapshot>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadSnapshot(r));
            return list;
        }
    }

    public void DeleteRecoverySnapshot(string documentId)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM recovery_snapshots WHERE document_id = $did;";
            cmd.Parameters.AddWithValue("$did", documentId);
            cmd.ExecuteNonQuery();
        }
    }

    public void PushClosedTab(ClosedTabEntry entry, int maxHistory = 20)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO closed_tabs (
                    id, document_id, title, file_path, mode, recovery_content, encoding, line_ending, caret_index, closed_at
                ) VALUES (
                    $id, $did, $title, $path, $mode, $content, $enc, $le, $caret, $closed
                );
                DELETE FROM closed_tabs WHERE id NOT IN (
                    SELECT id FROM closed_tabs ORDER BY closed_at DESC LIMIT $max
                );
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$did", entry.DocumentId);
            cmd.Parameters.AddWithValue("$title", entry.Title);
            cmd.Parameters.AddWithValue("$path", (object?)entry.FilePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mode", (int)entry.Mode);
            cmd.Parameters.AddWithValue("$content", (object?)entry.RecoveryContent ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$enc", (int)entry.Encoding);
            cmd.Parameters.AddWithValue("$le", (int)entry.LineEnding);
            cmd.Parameters.AddWithValue("$caret", entry.CaretIndex);
            cmd.Parameters.AddWithValue("$closed", entry.ClosedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$max", maxHistory);
            cmd.ExecuteNonQuery();
        }
    }

    public ClosedTabEntry? PopClosedTab()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM closed_tabs ORDER BY closed_at DESC LIMIT 1;";
            ClosedTabEntry? entry = null;
            using (var r = cmd.ExecuteReader())
            {
                if (r.Read())
                {
                    entry = new ClosedTabEntry
                    {
                        Id = r.GetString(r.GetOrdinal("id")),
                        DocumentId = r.GetString(r.GetOrdinal("document_id")),
                        Title = r.GetString(r.GetOrdinal("title")),
                        FilePath = r.IsDBNull(r.GetOrdinal("file_path")) ? null : r.GetString(r.GetOrdinal("file_path")),
                        Mode = (DocumentMode)r.GetInt32(r.GetOrdinal("mode")),
                        RecoveryContent = r.IsDBNull(r.GetOrdinal("recovery_content")) ? null : r.GetString(r.GetOrdinal("recovery_content")),
                        Encoding = (TextEncodingKind)r.GetInt32(r.GetOrdinal("encoding")),
                        LineEnding = (LineEndingKind)r.GetInt32(r.GetOrdinal("line_ending")),
                        CaretIndex = r.GetInt32(r.GetOrdinal("caret_index")),
                        ClosedAt = ParseDate(r.GetString(r.GetOrdinal("closed_at")))
                    };
                }
            }
            if (entry is not null)
            {
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM closed_tabs WHERE id = $id;";
                del.Parameters.AddWithValue("$id", entry.Id);
                del.ExecuteNonQuery();
            }
            return entry;
        }
    }

    public void RecordBackup(BackupRecord record)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO backup_records (id, document_id, content_sha256, target, remote_version, archive_path, status, error_message, timestamp)
                VALUES ($id, $did, $sha, $target, $ver, $arch, $status, $err, $ts);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$did", record.DocumentId);
            cmd.Parameters.AddWithValue("$sha", record.ContentSha256);
            cmd.Parameters.AddWithValue("$target", record.Target);
            cmd.Parameters.AddWithValue("$ver", (object?)record.RemoteVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$arch", (object?)record.ArchivePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", (int)record.Status);
            cmd.Parameters.AddWithValue("$err", (object?)record.ErrorMessage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ts", record.Timestamp.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public List<BackupRecord> GetRecentBackupRecords(int limit = 25)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM backup_records ORDER BY timestamp DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$lim", limit);
            var list = new List<BackupRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new BackupRecord
                {
                    Id = r.GetString(r.GetOrdinal("id")),
                    DocumentId = r.GetString(r.GetOrdinal("document_id")),
                    ContentSha256 = r.GetString(r.GetOrdinal("content_sha256")),
                    Target = r.GetString(r.GetOrdinal("target")),
                    RemoteVersion = r.IsDBNull(r.GetOrdinal("remote_version")) ? null : r.GetString(r.GetOrdinal("remote_version")),
                    ArchivePath = r.IsDBNull(r.GetOrdinal("archive_path")) ? null : r.GetString(r.GetOrdinal("archive_path")),
                    Status = (BackupSyncStatus)r.GetInt32(r.GetOrdinal("status")),
                    ErrorMessage = r.IsDBNull(r.GetOrdinal("error_message")) ? null : r.GetString(r.GetOrdinal("error_message")),
                    Timestamp = ParseDate(r.GetString(r.GetOrdinal("timestamp")))
                });
            }
            return list;
        }
    }

    public void RegisterImageAsset(string assetId, string sha256, string mimeType, long sizeBytes, string localPath)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO image_assets (asset_id, sha256, mime_type, size_bytes, local_path, created_at)
                VALUES ($id, $sha, $mime, $size, $path, $now);
                """;
            cmd.Parameters.AddWithValue("$id", assetId);
            cmd.Parameters.AddWithValue("$sha", sha256);
            cmd.Parameters.AddWithValue("$mime", mimeType);
            cmd.Parameters.AddWithValue("$size", sizeBytes);
            cmd.Parameters.AddWithValue("$path", localPath);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private static List<DocumentRecord> ReadDocuments(SqliteCommand cmd)
    {
        var list = new List<DocumentRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadDocument(r));
        return list;
    }

    private static DocumentRecord ReadDocument(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("id")),
        Title = r.GetString(r.GetOrdinal("title")),
        FilePath = r.IsDBNull(r.GetOrdinal("file_path")) ? null : r.GetString(r.GetOrdinal("file_path")),
        Mode = (DocumentMode)r.GetInt32(r.GetOrdinal("mode")),
        Encoding = (TextEncodingKind)r.GetInt32(r.GetOrdinal("encoding")),
        LineEnding = (LineEndingKind)r.GetInt32(r.GetOrdinal("line_ending")),
        ContentSha256 = r.GetString(r.GetOrdinal("content_sha256")),
        SizeBytes = r.GetInt64(r.GetOrdinal("size_bytes")),
        IsPinned = r.GetInt32(r.GetOrdinal("is_pinned")) == 1,
        IsDeleted = r.GetInt32(r.GetOrdinal("is_deleted")) == 1,
        PreviewText = r.IsDBNull(r.GetOrdinal("preview_text")) ? null : r.GetString(r.GetOrdinal("preview_text")),
        CreatedAt = ParseDate(r.GetString(r.GetOrdinal("created_at"))),
        LastModifiedAt = ParseDate(r.GetString(r.GetOrdinal("last_modified_at"))),
        LastOpenedAt = ParseDate(r.GetString(r.GetOrdinal("last_opened_at")))
    };

    private static RecoverySnapshot ReadSnapshot(SqliteDataReader r) => new()
    {
        DocumentId = r.GetString(r.GetOrdinal("document_id")),
        FilePath = r.IsDBNull(r.GetOrdinal("file_path")) ? null : r.GetString(r.GetOrdinal("file_path")),
        Title = r.GetString(r.GetOrdinal("title")),
        Mode = (DocumentMode)r.GetInt32(r.GetOrdinal("mode")),
        Encoding = (TextEncodingKind)r.GetInt32(r.GetOrdinal("encoding")),
        LineEnding = (LineEndingKind)r.GetInt32(r.GetOrdinal("line_ending")),
        ContentPayload = r.GetString(r.GetOrdinal("content_payload")),
        ContentSha256 = r.GetString(r.GetOrdinal("content_sha256")),
        IsDirty = r.GetInt32(r.GetOrdinal("is_dirty")) == 1,
        SavedAt = ParseDate(r.GetString(r.GetOrdinal("saved_at")))
    };

    private static string? TruncatePreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string cleaned = text.ReplaceLineEndings(" ").Trim();
        return cleaned.Length <= 240 ? cleaned : cleaned[..240];
    }

    private static DateTimeOffset ParseDate(string value) =>
        DateTimeOffset.TryParse(value, out var dt) ? dt : DateTimeOffset.UtcNow;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
