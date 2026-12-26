using System.Text;

namespace Screenshot.Translation;

/// <summary>
/// 文本分块：保留换行与首尾空白，把超长行按句子/词边界切成预算内的片段再逐段翻译。
/// Text chunking: preserves line breaks and surrounding whitespace, splitting only over-long lines at
/// sentence or word boundaries so each request stays within the provider's budget.
/// </summary>
internal static class TextChunker
{
    public static async Task<string> TranslateAsync(
        string text,
        int maxChars,
        Func<string, CancellationToken, Task<string>> translate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var limit = Math.Max(64, maxChars);
        if (!text.Contains('\n') && !text.Contains('\r') && text.Length <= limit)
        {
            return await TranslateSegmentAsync(text, translate, cancellationToken).ConfigureAwait(false);
        }

        var output = new StringBuilder(text.Length + 16);
        foreach (var (line, lineBreak) in SplitLines(text))
        {
            if (line.Length == 0)
            {
                output.Append(lineBreak);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                output.Append(line).Append(lineBreak);
                continue;
            }

            foreach (var chunk in SplitLine(line, limit))
            {
                if (string.IsNullOrWhiteSpace(chunk))
                {
                    output.Append(chunk);
                    continue;
                }

                output.Append(await TranslateSegmentAsync(chunk, translate, cancellationToken).ConfigureAwait(false));
            }

            output.Append(lineBreak);
        }

        return output.ToString();
    }

    private static async Task<string> TranslateSegmentAsync(
        string segment,
        Func<string, CancellationToken, Task<string>> translate,
        CancellationToken cancellationToken)
    {
        var content = segment.Trim();
        if (content.Length == 0)
        {
            return segment;
        }

        var prefixLength = segment.IndexOf(content, StringComparison.Ordinal);
        var prefix = segment[..prefixLength];
        var suffix = segment[(prefixLength + content.Length)..];
        var translated = await translate(content, cancellationToken).ConfigureAwait(false);
        return prefix + translated + suffix;
    }

    private static IEnumerable<(string Line, string LineBreak)> SplitLines(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch != '\r' && ch != '\n')
            {
                continue;
            }

            var breakLength = ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            yield return (text[start..i], text.Substring(i, breakLength));
            i += breakLength - 1;
            start = i + 1;
        }

        if (start < text.Length)
        {
            yield return (text[start..], string.Empty);
        }
    }

    private static IEnumerable<string> SplitLine(string line, int limit)
    {
        if (line.Length <= limit)
        {
            yield return line;
            yield break;
        }

        var start = 0;
        while (start < line.Length)
        {
            var remaining = line.Length - start;
            if (remaining <= limit)
            {
                yield return line[start..];
                yield break;
            }

            var hardEnd = start + limit;
            if (hardEnd < line.Length && char.IsLowSurrogate(line[hardEnd]) && char.IsHighSurrogate(line[hardEnd - 1]))
            {
                hardEnd--;
            }

            // 在后半段寻找句末或词边界；找不到时退到空白或标点，再不行才硬切。
            var cut = FindBoundary(line, start, hardEnd);
            if (cut <= start)
            {
                cut = hardEnd;
            }

            yield return line[start..cut];
            start = cut;
        }
    }

    private static int FindBoundary(string line, int start, int hardEnd)
    {
        var middle = start + ((hardEnd - start) / 2);
        var whitespace = -1;
        var punctuation = -1;
        var sentence = -1;

        for (var i = hardEnd; i > middle; i--)
        {
            var ch = line[i - 1];
            if (char.IsWhiteSpace(ch))
            {
                if (whitespace < 0)
                {
                    whitespace = i;
                }

                if (sentence < 0 && IsSentenceEnd(line, i, start))
                {
                    sentence = i;
                }
            }
            else if (IsSentencePunctuation(ch) && i < hardEnd && !char.IsPunctuation(line[i]))
            {
                if (sentence < 0)
                {
                    sentence = i;
                }
            }
            else if (IsClausePunctuation(ch) && punctuation < 0)
            {
                punctuation = i;
            }
        }

        if (sentence > start)
        {
            return sentence;
        }

        if (whitespace > start)
        {
            return whitespace;
        }

        if (punctuation > start)
        {
            return punctuation;
        }

        return hardEnd;
    }

    private static bool IsSentenceEnd(string line, int index, int start)
    {
        var i = index - 1;
        while (i > start && (line[i] == '"' || line[i] == '\'' || line[i] == '”' || line[i] == '’' || line[i] == '）' || line[i] == ')' || line[i] == '」' || line[i] == '』'))
        {
            i--;
        }

        return i >= start && IsSentencePunctuation(line[i]);
    }

    private static bool IsSentencePunctuation(char ch) => ch is '.' or '!' or '?' or '。' or '！' or '？' or '；' or ';';

    private static bool IsClausePunctuation(char ch) => ch is ',' or '，' or '、' or ':' or '：' or '、';
}
