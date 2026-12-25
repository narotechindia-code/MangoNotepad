using System.Text.Json;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Storage;

public static class FileRepository
{
    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static async Task WriteAllBytesAtomicAsync(string filePath, byte[] bytes, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await fs.WriteAsync(bytes, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(fullPath))
            {
                File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, fullPath, overwrite: false);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore temp cleanup failures
            }
        }
    }

    public static async Task<EncodingDetector.DecodedText> LoadPlainTextAsync(string filePath, CancellationToken ct = default)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);
        return EncodingDetector.Decode(bytes);
    }

    public static async Task<string> SavePlainTextAsync(
        string filePath,
        string content,
        TextEncodingKind encoding,
        LineEndingKind lineEnding,
        CancellationToken ct = default)
    {
        byte[] bytes = EncodingDetector.Encode(content, encoding, lineEnding);
        await WriteAllBytesAtomicAsync(filePath, bytes, ct).ConfigureAwait(false);
        return MnoteSerializer.ComputeSha256Hex(bytes);
    }

    public static async Task<MnoteDocument> LoadMnoteAsync(string filePath, CancellationToken ct = default)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);
        var doc = MnoteSerializer.DeserializeFromBytes(bytes);
        doc.Title = Path.GetFileNameWithoutExtension(filePath);
        return doc;
    }

    public static async Task<(string Sha256, long SizeBytes)> SaveMnoteAsync(
        string filePath,
        MnoteDocument document,
        CancellationToken ct = default)
    {
        document.Title = Path.GetFileNameWithoutExtension(filePath);
        byte[] bytes = MnoteSerializer.SerializeToBytes(document);
        await WriteAllBytesAtomicAsync(filePath, bytes, ct).ConfigureAwait(false);
        return (MnoteSerializer.ComputeSha256Hex(bytes), bytes.LongLength);
    }

    public static AppSettings LoadSettings(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath))
                return new AppSettings();
            string json = File.ReadAllText(settingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, SettingsJsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static async Task SaveSettingsAsync(string settingsPath, AppSettings settings, CancellationToken ct = default)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJsonOptions);
        await WriteAllBytesAtomicAsync(settingsPath, bytes, ct).ConfigureAwait(false);
    }
}
