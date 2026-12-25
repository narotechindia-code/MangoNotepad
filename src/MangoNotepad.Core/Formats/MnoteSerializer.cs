using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Formats;

/// <summary>
/// Serializes and deserializes versioned .mnote ZIP packages with integrity verification.
/// Layout:
///   manifest.json
///   document.json
///   assets/&lt;assetId&gt;.&lt;ext&gt;
/// </summary>
public static class MnoteSerializer
{
    public const string ManifestEntryName = "manifest.json";
    public const string DocumentEntryName = "document.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
    };

    public static bool IsSupportedImageExtension(string? extension) =>
        !string.IsNullOrWhiteSpace(extension) && SupportedImageExtensions.Contains(extension);

    public static string GetMimeTypeFromExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".bmp" => "image/bmp",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };

    public static string GetExtensionFromMimeType(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/bmp" => ".bmp",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        _ => ".png"
    };

    public static MnoteAssetManifestItem AddOrReuseImageAsset(
        MnoteDocument document,
        byte[] imageBytes,
        string fileExtension)
    {
        if (imageBytes.Length == 0)
            throw new ArgumentException("Image data cannot be empty.", nameof(imageBytes));

        string ext = fileExtension.StartsWith('.') ? fileExtension.ToLowerInvariant() : "." + fileExtension.ToLowerInvariant();
        if (!SupportedImageExtensions.Contains(ext))
            throw new NotSupportedException($"Unsupported image format '{ext}'. Allowed: PNG, JPG, BMP, GIF, WebP.");

        string sha = ComputeSha256Hex(imageBytes);
        var existing = document.Assets.FirstOrDefault(a => string.Equals(a.Sha256, sha, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (!document.AssetBytes.ContainsKey(existing.AssetId))
                document.AssetBytes[existing.AssetId] = imageBytes;
            return existing;
        }

        string assetId = sha[..16];
        var item = new MnoteAssetManifestItem
        {
            AssetId = assetId,
            FileName = $"{assetId}{ext}",
            MimeType = GetMimeTypeFromExtension(ext),
            Sha256 = sha,
            SizeBytes = imageBytes.LongLength
        };

        document.Assets.Add(item);
        document.AssetBytes[assetId] = imageBytes;
        return item;
    }

    public static void PruneUnusedAssets(MnoteDocument document)
    {
        var usedIds = document.Blocks
            .Where(b => b.Type == MnoteBlockType.Image && !string.IsNullOrWhiteSpace(b.ImageAssetId))
            .Select(b => b.ImageAssetId!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        document.Assets.RemoveAll(a => !usedIds.Contains(a.AssetId));
        var unusedBytes = document.AssetBytes.Keys.Where(k => !usedIds.Contains(k)).ToList();
        foreach (var k in unusedBytes)
            document.AssetBytes.Remove(k);
    }

    public static byte[] SerializeToBytes(MnoteDocument document)
    {
        PruneUnusedAssets(document);
        document.SchemaVersion = MnoteDocument.CurrentSchemaVersion;
        document.ModifiedAt = DateTimeOffset.UtcNow;

        byte[] docJsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        string docSha = ComputeSha256Hex(docJsonBytes);

        var manifest = new MnoteManifest
        {
            SchemaVersion = MnoteDocument.CurrentSchemaVersion,
            DocumentId = document.DocumentId,
            AppVersion = "26.12.25",
            DocumentSha256 = docSha,
            SavedAt = document.ModifiedAt
        };
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(zip, ManifestEntryName, manifestBytes, CompressionLevel.Optimal);
            WriteZipEntry(zip, DocumentEntryName, docJsonBytes, CompressionLevel.Optimal);

            foreach (var asset in document.Assets)
            {
                if (!document.AssetBytes.TryGetValue(asset.AssetId, out var raw))
                    continue;
                // Store compressed image formats without wasting CPU trying to recompress them.
                WriteZipEntry(zip, $"assets/{asset.FileName}", raw, CompressionLevel.NoCompression);
            }
        }
        return ms.ToArray();
    }

    public static MnoteDocument DeserializeFromBytes(byte[] packageBytes)
    {
        if (packageBytes.Length == 0)
            throw new InvalidDataException("The .mnote document file is empty.");

        using var ms = new MemoryStream(packageBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException("Missing manifest.json inside .mnote package.");
        var docEntry = zip.GetEntry(DocumentEntryName)
            ?? throw new InvalidDataException("Missing document.json inside .mnote package.");

        byte[] manifestBytes = ReadZipEntry(manifestEntry);
        var manifest = JsonSerializer.Deserialize<MnoteManifest>(manifestBytes, JsonOptions)
            ?? throw new InvalidDataException("Invalid manifest.json in .mnote package.");

        if (manifest.SchemaVersion > MnoteDocument.CurrentSchemaVersion)
        {
            throw new NotSupportedException(
                $"This document uses .mnote schema version {manifest.SchemaVersion}, which is newer than this version of MangoNotepad supports ({MnoteDocument.CurrentSchemaVersion}).");
        }

        byte[] docBytes = ReadZipEntry(docEntry);
        if (!string.IsNullOrEmpty(manifest.DocumentSha256))
        {
            string actualSha = ComputeSha256Hex(docBytes);
            if (!string.Equals(actualSha, manifest.DocumentSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Document integrity check failed (SHA-256 mismatch). The .mnote file may be corrupted.");
            }
        }

        var document = JsonSerializer.Deserialize<MnoteDocument>(docBytes, JsonOptions)
            ?? throw new InvalidDataException("Invalid document.json inside .mnote package.");

        document.AssetBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in document.Assets)
        {
            var entry = zip.GetEntry($"assets/{asset.FileName}");
            if (entry is null)
                continue;

            byte[] assetBytes = ReadZipEntry(entry);
            if (!string.IsNullOrEmpty(asset.Sha256))
            {
                string actualAssetSha = ComputeSha256Hex(assetBytes);
                if (!string.Equals(actualAssetSha, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Embedded image '{asset.FileName}' failed integrity verification.");
                }
            }
            document.AssetBytes[asset.AssetId] = assetBytes;
        }

        if (document.Blocks.Count == 0)
            document.Blocks.Add(new MnoteBlock { Type = MnoteBlockType.Paragraph });

        return document;
    }

    /// <summary>Serializes an MnoteDocument (including base64 assets) as a compact UTF-8 JSON string for SQLite recovery snapshots.</summary>
    public static string SerializeForRecovery(MnoteDocument document)
    {
        var envelope = new RecoveryEnvelope
        {
            Document = document,
            AssetsBase64 = document.AssetBytes.ToDictionary(kv => kv.Key, kv => Convert.ToBase64String(kv.Value))
        };
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    public static MnoteDocument DeserializeFromRecovery(string json)
    {
        var envelope = JsonSerializer.Deserialize<RecoveryEnvelope>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid recovery snapshot.");
        var doc = envelope.Document ?? new MnoteDocument();
        doc.AssetBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (envelope.AssetsBase64 is not null)
        {
            foreach (var kv in envelope.AssetsBase64)
            {
                try { doc.AssetBytes[kv.Key] = Convert.FromBase64String(kv.Value); } catch { /* skip corrupt asset */ }
            }
        }
        return doc;
    }

    public static string ComputeSha256Hex(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexStringLower(hash);
    }

    public static string ComputeSha256Hex(string text) =>
        ComputeSha256Hex(Encoding.UTF8.GetBytes(text));

    private static void WriteZipEntry(ZipArchive zip, string entryName, byte[] data, CompressionLevel level)
    {
        var entry = zip.CreateEntry(entryName, level);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static byte[] ReadZipEntry(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class RecoveryEnvelope
    {
        public MnoteDocument? Document { get; set; }
        public Dictionary<string, string>? AssetsBase64 { get; set; }
    }
}
