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
            "Square" => "<rect x='4.5' y='4.5' width='15' height='15' rx='2'/>",
            "Circle" => "<circle cx='12' cy='12' r='7.6'/>",
            "Arrow" => "<path d='M5.5 18.5L18.5 5.5M10.5 5.5h8v8'/>",
            "Pen" => "<path d='M4.5 19.5L5.6 15 15.8 4.8Q17 3.6 18.2 4.8L19.2 5.8Q20.4 7 19.2 8.2L9 18.4Z M13.8 6.8L17.2 10.2'/>",
            "Text" => "<path d='M5.5 8V5.5H18.5V8M12 5.5V18.5M9 18.5H15'/>",
            "Mosaic" => "<g stroke='none'><path fill='white' d='M4 4h5v5H4ZM15 4h5v5h-5ZM9.5 9.5h5v5h-5ZM4 15h5v5H4ZM15 15h5v5h-5Z'/><path fill='#9299a7' d='M9.5 4h5v5h-5ZM4 9.5h5v5H4ZM15 9.5h5v5h-5ZM9.5 15h5v5h-5Z'/></g>",
            "Undo" => "<path d='M9 14L5 10 9 6M5 10H15C18.5 10 20 12 20 14.5S18.5 19 15 19H11'/>",
            "Clear" => "<path d='M5 7.5H19M9 7.5V5H15V7.5M7 7.5L8 18.5H16L17 7.5M10.5 11V15.5M13.5 11V15.5'/>",
            "LongShot" => "<path d='M5 5V19M19 5V19M12 4V20M9 7L12 4 15 7M9 17L12 20 15 17'/>",
            "Save" => "<path d='M12 4V14M8 10L12 14 16 10M5 15V19H19V15'/>",
            "Cancel" => "<path d='M6.5 6.5L17.5 17.5M17.5 6.5L6.5 17.5' stroke='#ff827b' stroke-width='2.2'/>",
            "Check" => "<path d='M5 12.5L10 17.5 19 7' stroke='#102f24' stroke-width='2.5'/>",
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        var markup = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='none' stroke='white' stroke-width='1.9' stroke-linecap='round' stroke-linejoin='round'>{body}</svg>";
        return SvgDocument.Parse(markup, SvgParseOptions.Default);
    }
}
