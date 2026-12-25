namespace MangoNotepad.Core.Models;

public enum DocumentMode
{
    PlainText = 0,
    Enhanced = 1
}

public enum TextEncodingKind
{
    Utf8 = 0,
    Utf8Bom = 1,
    Utf16Le = 2,
    Utf16Be = 3,
    Ansi = 4
}

public enum LineEndingKind
{
    CrLf = 0,
    Lf = 1,
    Cr = 2
}

public static class FormatDisplayExtensions
{
    public static string ToDisplayName(this TextEncodingKind encoding) => encoding switch
    {
        TextEncodingKind.Utf8 => "UTF-8",
        TextEncodingKind.Utf8Bom => "UTF-8 with BOM",
        TextEncodingKind.Utf16Le => "UTF-16 LE",
        TextEncodingKind.Utf16Be => "UTF-16 BE",
        TextEncodingKind.Ansi => "ANSI",
        _ => "UTF-8"
    };

    public static string ToDisplayName(this LineEndingKind lineEnding) => lineEnding switch
    {
        LineEndingKind.CrLf => "Windows (CRLF)",
        LineEndingKind.Lf => "Unix (LF)",
        LineEndingKind.Cr => "Macintosh (CR)",
        _ => "Windows (CRLF)"
    };

    public static string ToSequence(this LineEndingKind lineEnding) => lineEnding switch
    {
        LineEndingKind.CrLf => "\r\n",
        LineEndingKind.Lf => "\n",
        LineEndingKind.Cr => "\r",
        _ => "\r\n"
    };
}

public sealed class DocumentRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Untitled";
    public string? FilePath { get; set; }
    public DocumentMode Mode { get; set; } = DocumentMode.PlainText;
    public TextEncodingKind Encoding { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind LineEnding { get; set; } = LineEndingKind.CrLf;
    public string ContentSha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool IsPinned { get; set; }
    public bool IsDeleted { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastModifiedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastOpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? PreviewText { get; set; }
}

public sealed class TabSessionEntry
{
    public string TabId { get; set; } = Guid.NewGuid().ToString("N");
    public string WindowId { get; set; } = "main";
    public string DocumentId { get; set; } = string.Empty;
    public string Title { get; set; } = "Untitled";
    public string? FilePath { get; set; }
    public DocumentMode Mode { get; set; } = DocumentMode.PlainText;
    public TextEncodingKind Encoding { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind LineEnding { get; set; } = LineEndingKind.CrLf;
    public int TabOrder { get; set; }
    public bool IsActive { get; set; }
    public bool IsDirty { get; set; }
    public int CaretIndex { get; set; }
    public int SelectionLength { get; set; }
    public double ScrollOffset { get; set; }
    public int ZoomPercent { get; set; } = 100;
    public bool WordWrap { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClosedTabEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DocumentId { get; set; } = string.Empty;
    public string Title { get; set; } = "Untitled";
    public string? FilePath { get; set; }
    public DocumentMode Mode { get; set; } = DocumentMode.PlainText;
    public string? RecoveryContent { get; set; }
    public TextEncodingKind Encoding { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind LineEnding { get; set; } = LineEndingKind.CrLf;
    public int CaretIndex { get; set; }
    public DateTimeOffset ClosedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RecoverySnapshot
{
    public string DocumentId { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public string Title { get; set; } = "Untitled";
    public DocumentMode Mode { get; set; } = DocumentMode.PlainText;
    public TextEncodingKind Encoding { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind LineEnding { get; set; } = LineEndingKind.CrLf;
    public string ContentPayload { get; set; } = string.Empty;
    public string ContentSha256 { get; set; } = string.Empty;
    public bool IsDirty { get; set; }
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record TextStats(int Line, int Column, int TotalLines, int Characters, int CharactersNoSpaces, int Words);

public sealed record FindResult(int StartIndex, int Length);
