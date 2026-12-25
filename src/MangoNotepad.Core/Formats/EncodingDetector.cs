using System.Text;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Formats;

public static class EncodingDetector
{
    static EncodingDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public sealed record DecodedText(string Text, TextEncodingKind Encoding, LineEndingKind LineEnding);

    public static DecodedText Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return new DecodedText(string.Empty, TextEncodingKind.Utf8, LineEndingKind.CrLf);
        }

        TextEncodingKind kind;
        int offset = 0;
        string text;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            kind = TextEncodingKind.Utf8Bom;
            offset = 3;
            text = new UTF8Encoding(false, false).GetString(bytes, offset, bytes.Length - offset);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            kind = TextEncodingKind.Utf16Le;
            offset = 2;
            text = Encoding.Unicode.GetString(bytes, offset, bytes.Length - offset);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            kind = TextEncodingKind.Utf16Be;
            offset = 2;
            text = Encoding.BigEndianUnicode.GetString(bytes, offset, bytes.Length - offset);
        }
        else if (IsValidUtf8(bytes))
        {
            kind = TextEncodingKind.Utf8;
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        else
        {
            kind = TextEncodingKind.Ansi;
            text = Encoding.GetEncoding(1252).GetString(bytes);
        }

        var lineEnding = DetectLineEnding(text);
        return new DecodedText(text, kind, lineEnding);
    }

    public static byte[] Encode(string text, TextEncodingKind encodingKind, LineEndingKind lineEnding)
    {
        string normalized = NormalizeLineEndings(text, lineEnding);
        return encodingKind switch
        {
            TextEncodingKind.Utf8 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(normalized),
            TextEncodingKind.Utf8Bom => AddPrefix(
                [0xEF, 0xBB, 0xBF],
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(normalized)),
            TextEncodingKind.Utf16Le => AddPrefix(
                [0xFF, 0xFE],
                Encoding.Unicode.GetBytes(normalized)),
            TextEncodingKind.Utf16Be => AddPrefix(
                [0xFE, 0xFF],
                Encoding.BigEndianUnicode.GetBytes(normalized)),
            TextEncodingKind.Ansi => Encoding.GetEncoding(1252).GetBytes(normalized),
            _ => new UTF8Encoding(false).GetBytes(normalized)
        };
    }

    public static LineEndingKind DetectLineEnding(string text)
    {
        if (string.IsNullOrEmpty(text))
            return LineEndingKind.CrLf;

        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    cr++;
                }
            }
            else if (c == '\n')
            {
                lf++;
            }
        }

        if (crlf == 0 && lf == 0 && cr == 0)
            return LineEndingKind.CrLf;
        if (crlf >= lf && crlf >= cr)
            return LineEndingKind.CrLf;
        if (lf >= cr)
            return LineEndingKind.Lf;
        return LineEndingKind.Cr;
    }

    public static string NormalizeLineEndings(string text, LineEndingKind lineEnding)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        string target = lineEnding.ToSequence();
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                sb.Append(target);
            }
            else if (c == '\n')
            {
                sb.Append(target);
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Converts any line endings to \r (standard WinUI TextBox internal format) for reliable caret/index math.</summary>
    public static string ToEditorText(string text) => NormalizeLineEndings(text, LineEndingKind.Lf);

    private static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static byte[] AddPrefix(byte[] bom, byte[] content)
    {
        var result = new byte[bom.Length + content.Length];
        Buffer.BlockCopy(bom, 0, result, 0, bom.Length);
        Buffer.BlockCopy(content, 0, result, bom.Length, content.Length);
        return result;
    }
}
