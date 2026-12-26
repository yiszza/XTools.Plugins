using System.Text;

namespace Screenshot.Ocr;

/// <summary>
/// 把多行识别结果拼成一段文字，按两侧字符决定要不要补空格。
/// Joins recognized lines into one paragraph, adding a space only when both sides are non-CJK.
/// </summary>
internal static class TextMerger
{
    public static string Merge(IReadOnlyList<string> lines)
    {
        var builder = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0 && NeedsSpace(builder[^1], line[0]))
            {
                builder.Append(' ');
            }

            builder.Append(line);
        }

        return builder.ToString();
    }

    private static bool NeedsSpace(char previous, char next)
    {
        if (IsCjk(previous) || IsCjk(next))
        {
            return false;
        }

        return !char.IsPunctuation(previous) && !char.IsPunctuation(next);
    }

    private static bool IsCjk(char value) => value switch
    {
        >= '\u2E80' and <= '\u9FFF' => true, // 部首、假名与 CJK 统一表意文字
        >= '\uF900' and <= '\uFAFF' => true, // CJK 兼容表意文字
        >= '\uFF00' and <= '\uFFEF' => true, // 全角字符
        _ => false,
    };
}
