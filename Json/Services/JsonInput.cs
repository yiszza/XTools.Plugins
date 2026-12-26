using XTools.Contracts;

namespace Json.Services;

/// <summary>
/// 从启动器输入中提取编辑器的初始原文：命令短语只移除自身和分隔空白；
/// 以 <c>{</c> 或 <c>[</c> 开头的裸文本原样带入，其余输入打开空编辑器。
/// </summary>
public static class JsonInput
{
    private static readonly string[] CommandPhrases =
    [
        "format json", "minify json", "json editor", "formatter",
        "格式化 json", "格式化json", "压缩 json", "压缩json", "编辑 json", "编辑json",
        "json 编辑器", "json编辑器", "格式化", "压缩", "json",
    ];

    private static bool TryStripCommandPhrase(string text, out string remainder)
    {
        foreach (var phrase in CommandPhrases)
        {
            if (text.StartsWith(phrase, StringComparison.OrdinalIgnoreCase)
                && (text.Length == phrase.Length || char.IsWhiteSpace(text[phrase.Length])))
            {
                remainder = text.Length == phrase.Length ? string.Empty : text[phrase.Length..].TrimStart();
                return true;
            }
        }

        remainder = text;
        return false;
    }

    // 允许尚未输入完整的对象和数组，完整校验交给编辑器。
    internal static bool IsCandidate(string text) =>
        text.Length > 0 && (text[0] is '{' or '[' || TryStripCommandPhrase(text, out _));

    /// <summary>从命令输入生成编辑器初始文本。</summary>
    public static string GetInitialText(LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.IsTextOnly)
        {
            return string.Empty;
        }

        var text = input.Text;
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (text[0] is '{' or '[')
        {
            return text;
        }

        return TryStripCommandPhrase(text, out var remainder) ? remainder : string.Empty;
    }
}
