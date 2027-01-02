using Screenshot.Localization;
namespace Screenshot.Translation;

/// <summary>
/// 界面可选的语言项。
/// A language entry shown in the panel's selectors.
/// </summary>
internal sealed record LanguageOption(string Code, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// 语言代码目录：统一使用 BCP-47 风格的规范代码，中文区分简繁。
/// Language code catalog: canonical BCP-47-style codes with Simplified and Traditional Chinese kept apart.
/// </summary>
internal static class LanguageCatalog
{
    public const string Auto = "auto";
    public const string SimplifiedChinese = "zh-Hans";
    public const string TraditionalChinese = "zh-Hant";
    public const string English = "en";

    public static IReadOnlyList<LanguageOption> SourceOptions =>
    [
        new(Auto, Strings.language_auto_detect.CurrentValue),
        new(SimplifiedChinese, Strings.language_simplified_chinese.CurrentValue),
        new(TraditionalChinese, Strings.language_traditional_chinese.CurrentValue),
        new(English, "English"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("fr", "Français"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("ru", "Русский"),
        new("pt", "Português"),
        new("it", "Italiano"),
        new("ar", "العربية"),
        new("th", "ไทย"),
        new("vi", "Tiếng Việt"),
        new("id", "Bahasa Indonesia"),
        new("tr", "Türkçe"),
        new("nl", "Nederlands"),
        new("pl", "Polski"),
        new("uk", "Українська"),
        new("cs", "Čeština"),
    ];

    public static IReadOnlyList<LanguageOption> TargetOptions => SourceOptions;

    public static string AutoTarget(string source, System.Globalization.CultureInfo locale)
    {
        var local = Normalize(locale.Name);
        var preferred = Primary(local) switch
        {
            "zh" => local == TraditionalChinese || local.StartsWith("zh-hant-", StringComparison.Ordinal)
                ? TraditionalChinese : SimplifiedChinese,
            var code when TargetOptions.Any(option => option.Code == code && code != Auto) => code,
            _ => English,
        };
        // 外语优先译成本地语言。本地语言译成英语，英语环境下英译中。
        if (Primary(source) != Primary(preferred)) return preferred;
        return preferred == English ? SimplifiedChinese : English;
    }

    /// <summary>供提示文案使用的简短中文语言名。</summary>
    public static string LabelOf(string code) => Normalize(code) switch
    {
        Auto => Strings.language_auto_detect.CurrentValue,
        SimplifiedChinese => Strings.language_simplified_chinese.CurrentValue,
        TraditionalChinese => Strings.language_traditional_chinese.CurrentValue,
        "en" => Strings.language_english.CurrentValue,
        "ja" => Strings.language_japanese.CurrentValue,
        "ko" => Strings.language_korean.CurrentValue,
        "fr" => Strings.language_french.CurrentValue,
        "de" => Strings.language_german.CurrentValue,
        "es" => Strings.language_spanish.CurrentValue,
        "ru" => Strings.language_russian.CurrentValue,
        "pt" => Strings.language_portuguese.CurrentValue,
        "it" => Strings.language_italian.CurrentValue,
        "ar" => Strings.language_arabic.CurrentValue,
        "th" => Strings.language_thai.CurrentValue,
        "vi" => Strings.language_vietnamese.CurrentValue,
        "id" => Strings.language_indonesian.CurrentValue,
        "tr" => Strings.language_turkish.CurrentValue,
        "nl" => Strings.language_dutch.CurrentValue,
        "pl" => Strings.language_polish.CurrentValue,
        "uk" => Strings.language_ukrainian.CurrentValue,
        "cs" => Strings.language_czech.CurrentValue,
        "fi" => Strings.language_finnish.CurrentValue,
        "et" => Strings.language_estonian.CurrentValue,
        "lv" => Strings.language_latvian.CurrentValue,
        "lt" => Strings.language_lithuanian.CurrentValue,
        "hi" => Strings.language_hindi.CurrentValue,
        _ => code,
    };

    /// <summary>把各种写法归一到规范代码；未知代码转为小写原样返回。</summary>
    public static string Normalize(string? raw)
    {
        var code = (raw ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        if (code.Length == 0)
        {
            return Auto;
        }

        return code switch
        {
            "zh" or "zh-cn" or "zh-hans" or "zh-chs" or "zh-sg" => SimplifiedChinese,
            "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" or "zh-cht" => TraditionalChinese,
            "iw" => "he",
            "in" => "id",
            "ji" => "yi",
            "nb" or "nn" => "no",
            "fil" => "tl",
            _ => code,
        };
    }

    /// <summary>语言的主代码，例如 zh-Hans → zh、en-US → en。</summary>
    public static string Primary(string code)
    {
        var normalized = Normalize(code);
        if (normalized is SimplifiedChinese or TraditionalChinese)
        {
            return "zh";
        }

        var dash = normalized.IndexOf('-');
        return dash > 0 ? normalized[..dash] : normalized;
    }

    public static bool IsAuto(string code) => string.Equals(code, Auto, StringComparison.OrdinalIgnoreCase);
}
