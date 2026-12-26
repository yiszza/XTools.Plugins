namespace Screenshot.Translation;

/// <summary>用户输入的命令文本，拆出待翻译正文与“中译英”等快捷目标语言暗示。</summary>
internal sealed record ParsedInput(string Text, string? SourceHint, string? TargetHint);

/// <summary>
/// 从“翻译 hello”“translate hello”“翻译：hello”之类的输入里提取待翻译正文。
/// Extracts the text to translate from inputs such as "翻译 hello", "translate hello" or "翻译：hello".
/// </summary>
internal static class InputTextParser
{
    private static readonly (string Trigger, string? Source, string? Target)[] Hints =
    [
        ("中译英", "zh-Hans", "en"),
        ("英译中", "en", "zh-Hans"),
        ("中译日", "zh-Hans", "ja"),
        ("日译中", "ja", "zh-Hans"),
        ("中译韩", "zh-Hans", "ko"),
        ("韩译中", "ko", "zh-Hans"),
        ("zh2en", "zh-Hans", "en"),
        ("en2zh", "en", "zh-Hans"),
        ("zh2ja", "zh-Hans", "ja"),
        ("ja2zh", "ja", "zh-Hans"),
        ("zh2ko", "zh-Hans", "ko"),
        ("ko2zh", "ko", "zh-Hans"),
    ];

    private static readonly string[] PlainTriggers =
    [
        "图片翻译", "翻译图片", "识图翻译", "拍照翻译",
        "翻译文本", "文本翻译", "翻译一下", "text translate", "image translate",
        "translate", "translation", "translator", "fanyi", "翻译", "fy",
    ];

    private static readonly string[] CaptureTriggers =
    [
        "截图并翻译", "截图翻译", "截屏并翻译", "截屏翻译", "截图并译", "截屏并译",
        "截图转译", "截屏转译", "截图译", "截屏译",
        "screenshottranslate", "capturetranslate", "shottranslate",
        "capture translate", "shot translate", "screenshot translate", "translate screenshot",
    ];

    public static ParsedInput Parse(string? input)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return new ParsedInput(string.Empty, null, null);
        }

        // “截图并翻译 中译英”这类带方向暗示的截图命令：先剥掉截图触发词，再按普通输入解析。
        // Screenshot translation commands such as "截图并翻译 中译英": strip the capture trigger first, then parse normally.
        foreach (var trigger in CaptureTriggers)
        {
            if (!text.StartsWith(trigger, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (text.Length == trigger.Length)
            {
                return new ParsedInput(string.Empty, null, null);
            }

            var next = text[trigger.Length];
            if (!char.IsWhiteSpace(next) && next is not (':' or '：' or ',' or '，' or '、'))
            {
                continue;
            }

            return Parse(Clean(text[trigger.Length..]));
        }

        // 先匹配带方向暗示的触发词，再匹配普通触发词。
        foreach (var (trigger, source, target) in Hints)
        {
            if (!text.StartsWith(trigger, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (text.Length == trigger.Length)
            {
                return new ParsedInput(string.Empty, source, target);
            }

            var next = text[trigger.Length];
            if (!char.IsWhiteSpace(next) && next is not (':' or '：' or ',' or '，' or '、'))
            {
                continue;
            }

            return new ParsedInput(Clean(text[trigger.Length..]), source, target);
        }

        foreach (var trigger in PlainTriggers)
        {
            if (!text.StartsWith(trigger, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (text.Length == trigger.Length)
            {
                return new ParsedInput(string.Empty, null, null);
            }

            var next = text[trigger.Length];
            if (char.IsWhiteSpace(next) || next is ':' or '：' or ',' or '，' or '、')
            {
                return new ParsedInput(Clean(text[trigger.Length..]), null, null);
            }

            // “翻译hello”这类无分隔写法：仅对长度不少于 2 的中文触发词做切分，避免误伤普通单词。
            if (trigger.Length >= 2 && trigger.Any(static c => c > 0x7F))
            {
                return new ParsedInput(Clean(text[trigger.Length..]), null, null);
            }
        }

        return new ParsedInput(text, null, null);
    }

    private static string Clean(string value) => value.TrimStart(' ', '\t', ':', '：', ',', '，', '、').Trim();
}
