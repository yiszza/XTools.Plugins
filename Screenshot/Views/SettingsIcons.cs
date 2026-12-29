using AwAUI.Svg;

namespace Screenshot.Views;

internal static class SettingsIcons
{
    public static SvgDocument Folder => Get("folder", true);
    public static SvgDocument Ocr => Get("ocr", true);
    public static SvgDocument OcrTitle => Get("ocr-title", true);
    public static SvgDocument Globe => Get("globe", true);
    public static SvgDocument SelectAll => Get("select-all", true);
    public static SvgDocument SelectNone => Get("select-none", false);
    public static SvgDocument MoveTop => Get("move-top", false);
    public static SvgDocument MoveUp => Get("move-up", false);
    public static SvgDocument MoveDown => Get("move-down", false);

    private static readonly Dictionary<string, SvgDocument> Cache = new(StringComparer.Ordinal);

    private static SvgDocument Get(string key, bool accent)
    {
        var cacheKey = key + (accent ? "-a" : "");
        return Cache.GetValueOrDefault(cacheKey) ?? (Cache[cacheKey] = Create(key, accent));
    }

    private static SvgDocument Create(string key, bool accent)
    {
        var data = key switch
        {
            "folder" => "M2 6 V5 Q2 3.5 3.5 3.5 H8 L10 6 H16.5 Q18 6 18 7.5 V15 Q18 16.5 16.5 16.5 H3.5 Q2 16.5 2 15 Z M2 8.5 H18",
            "ocr" => "M3 7 V4 Q3 3 4 3 H7 M13 3 H16 Q17 3 17 4 V7 M17 13 V16 Q17 17 16 17 H13 M7 17 H4 Q3 17 3 16 V13 M7 7 H13 M10 7 V13 M8.5 13 H11.5",
            "ocr-title" => "M 9,2 H 5 Q 2,2 2,5 V 9 M 17,2 H 21 Q 24,2 24,5 V 9 M 2,17 V 21 Q 2,24 5,24 H 9 M 24,17 V 21 Q 24,24 21,24 H 17 M 8,10 V 8 H 18 V 10 M 13,8 V 18 M 11,18 H 15",
            "globe" => "M2 10 A8 8 0 1 0 18 10 A8 8 0 1 0 2 10 Z M2 10 H18 M10 2 C5 6 5 14 10 18 C15 14 15 6 10 2 Z",
            "select-all" => "M2 10 L5 13 L12 6 M8 12 L10.5 14.5 L18 7",
            "select-none" => "M4 5 H16 M4 10 H10 M4 15 H9 M13 11 L17 15 M17 11 L13 15",
            "move-top" => "M5 4 H15 M5 12 L10 7 L15 12 M10 8 V16",
            "move-up" => "M5 12 L10 7 L15 12",
            "move-down" => "M5 8 L10 13 L15 8",
            _ => "M5 12 L10 7 L15 12",
        };
        var stroke = accent ? "#58B6E5" : "#BDBDBD";
        var viewBox = key == "ocr-title" ? "0 0 26 26" : "0 0 20 20";
        var strokeWidth = key == "ocr-title" ? 2 : 1.4;
        var markup = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='{viewBox}' width='20' height='20' fill='none' stroke='{stroke}' stroke-width='{strokeWidth}' stroke-linecap='round' stroke-linejoin='round'><path d='{data}'/></svg>";
        return SvgDocument.Parse(markup, SvgParseOptions.Default);
    }
}
