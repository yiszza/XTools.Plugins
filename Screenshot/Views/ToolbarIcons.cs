using AwAUI.Svg;

namespace Screenshot.Views;

internal static class ToolbarIcons
{
    private static readonly Dictionary<string, SvgDocument> Cache = new(StringComparer.Ordinal);

    public static SvgDocument Get(string name) => Cache.GetValueOrDefault(name) ?? (Cache[name] = Create(name));

    private static SvgDocument Create(string name)
    {
        var body = name switch
        {
            "Square" => "<rect x='4' y='4' width='16' height='16' rx='2'/>",
            "Circle" => "<circle cx='12' cy='12' r='8'/>",
            "Arrow" => "<path d='M5 19L19 5M10 5h9v9'/>",
            "Pen" => "<path d='M4 20l4-1L20 7l-3-3L5 16z'/>",
            "Text" => "<path d='M5 5h14M12 5v14'/>",
            "Mosaic" => "<path d='M4 4h4v4H4zM12 4h4v4h-4zM4 12h4v4H4zM12 12h4v4h-4zM8 8h4v4H8zM16 8h4v4h-4zM8 16h4v4H8zM16 16h4v4h-4z'/>",
            _ => "<circle cx='12' cy='12' r='8'/>",
        };
        var markup = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='#CDCDD6' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'>{body}</svg>";
        return SvgDocument.Parse(markup, SvgParseOptions.Default);
    }
}
