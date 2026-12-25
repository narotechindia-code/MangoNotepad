using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Formats;

public static class PlainTextMetrics
{
    public static TextStats Compute(string text, int caretIndex)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new TextStats(1, 1, 1, 0, 0, 0);
        }

        int clampedCaret = Math.Clamp(caretIndex, 0, text.Length);
        int line = 1;
        int col = 1;
        int totalLines = 1;
        int charsNoSpaces = 0;
        int words = 0;
        bool inWord = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool isNewLine = false;
            int step = 1;

            if (c == '\r')
            {
                isNewLine = true;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    step = 2;
            }
            else if (c == '\n')
            {
                isNewLine = true;
            }

            if (isNewLine)
            {
                totalLines++;
                if (i < clampedCaret)
                {
                    line++;
                    col = 1;
                }
                inWord = false;
                if (step == 2) i++;
                continue;
            }

            if (i < clampedCaret)
            {
                col++;
            }

            if (!char.IsWhiteSpace(c))
            {
                charsNoSpaces++;
                if (!inWord)
                {
                    words++;
                    inWord = true;
                }
            }
            else
            {
                inWord = false;
            }
        }

        return new TextStats(line, col, totalLines, text.Length, charsNoSpaces, words);
    }

    public static int GetOffsetForLine(string text, int targetLine)
    {
        if (targetLine <= 1 || string.IsNullOrEmpty(text))
            return 0;

        int currentLine = 1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                currentLine++;
                if (currentLine == targetLine)
                    return Math.Min(i + 1, text.Length);
            }
            else if (c == '\n')
            {
                currentLine++;
                if (currentLine == targetLine)
                    return Math.Min(i + 1, text.Length);
            }
        }

        return text.Length;
    }

    public static string BuildLineNumbersText(int totalLines)
    {
        int count = Math.Max(1, totalLines);
        var sb = new System.Text.StringBuilder(count * 5);
        for (int i = 1; i <= count; i++)
        {
            if (i > 1) sb.Append('\n');
            sb.Append(i);
        }
        return sb.ToString();
    }

    public static FindResult? FindNext(
        string text,
        string query,
        int startIndex,
        bool matchCase,
        bool wrapAround,
        bool wholeWord = false)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
            return null;

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int searchFrom = Math.Clamp(startIndex, 0, text.Length);

        int idx = FindMatchingIndex(text, query, searchFrom, forward: true, comparison, wholeWord);
        if (idx >= 0)
            return new FindResult(idx, query.Length);

        if (wrapAround && searchFrom > 0)
        {
            idx = FindMatchingIndex(text, query, 0, forward: true, comparison, wholeWord);
            if (idx >= 0)
                return new FindResult(idx, query.Length);
        }

        return null;
    }

    public static FindResult? FindPrevious(
        string text,
        string query,
        int startIndex,
        bool matchCase,
        bool wrapAround,
        bool wholeWord = false)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
            return null;

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int searchFrom = Math.Clamp(startIndex - 1, 0, text.Length - 1);

        int idx = FindMatchingIndex(text, query, searchFrom, forward: false, comparison, wholeWord);
        if (idx >= 0)
            return new FindResult(idx, query.Length);

        if (wrapAround)
        {
            idx = FindMatchingIndex(text, query, text.Length - 1, forward: false, comparison, wholeWord);
            if (idx >= 0)
                return new FindResult(idx, query.Length);
        }

        return null;
    }

    public static (string ResultText, int Replacements) ReplaceAll(
        string text,
        string query,
        string replacement,
        bool matchCase,
        bool wholeWord = false)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
            return (text, 0);

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var sb = new System.Text.StringBuilder(text.Length);
        int pos = 0;
        int count = 0;

        while (pos < text.Length)
        {
            int idx = text.IndexOf(query, pos, comparison);
            if (idx < 0)
            {
                sb.Append(text, pos, text.Length - pos);
                break;
            }

            if (wholeWord && !IsWholeWordMatch(text, idx, query.Length))
            {
                sb.Append(text, pos, idx - pos + 1);
                pos = idx + 1;
                continue;
            }

            sb.Append(text, pos, idx - pos);
            sb.Append(replacement);
            pos = idx + query.Length;
            count++;
        }

        return (sb.ToString(), count);
    }

    private static int FindMatchingIndex(
        string text,
        string query,
        int startIndex,
        bool forward,
        StringComparison comparison,
        bool wholeWord)
    {
        int pos = startIndex;
        while (forward ? pos <= text.Length - query.Length : pos >= 0)
        {
            int idx = forward
                ? text.IndexOf(query, pos, comparison)
                : text.LastIndexOf(query, pos, comparison);

            if (idx < 0)
                return -1;

            if (!wholeWord || IsWholeWordMatch(text, idx, query.Length))
                return idx;

            pos = forward ? idx + 1 : idx - 1;
        }
        return -1;
    }

    private static bool IsWholeWordMatch(string text, int index, int length)
    {
        bool leftOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]) && text[index - 1] != '_';
        int end = index + length;
        bool rightOk = end >= text.Length || !char.IsLetterOrDigit(text[end]) && text[end] != '_';
        return leftOk && rightOk;
    }
}
