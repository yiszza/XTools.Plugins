using System.Globalization;
using System.Xml;

namespace IconPacks.Gallery.Services;

internal readonly record struct SvgViewBox(double MinX, double MinY, double Width, double Height)
{
    // Dimensions alone help position the preview but are not an explicit SVG viewBox.
    private bool IsSizeFallback { get; init; }

    public string PreserveCanvas(string pathData)
    {
        if (IsSizeFallback)
            return pathData;

        // Match IconPacksGenerator: two zero-area subpaths at opposite canvas corners.
        static string Format(double value)
        {
            var number = value.ToString("0.######", CultureInfo.InvariantCulture);
            return number == "-0" ? "0" : number;
        }

        return $"M{Format(MinX)} {Format(MinY)}zM{Format(MinX + Width)} {Format(MinY + Height)}z{pathData}";
    }

    public static SvgViewBox? TryRead(string svgPath)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            };

            using var reader = XmlReader.Create(svgPath, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || !string.Equals(reader.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var viewBox = reader.GetAttribute("viewBox");
                if (!string.IsNullOrWhiteSpace(viewBox))
                {
                    var parts = viewBox.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 4
                        && TryNumber(parts[0], out var minX)
                        && TryNumber(parts[1], out var minY)
                        && TryNumber(parts[2], out var width)
                        && TryNumber(parts[3], out var height)
                        && width > 0 && height > 0
                        && double.IsFinite(minX + width) && double.IsFinite(minY + height))
                    {
                        return new SvgViewBox(minX, minY, width, height);
                    }
                }

                if (TryLength(reader.GetAttribute("width"), out var w)
                    && TryLength(reader.GetAttribute("height"), out var h)
                    && w > 0 && h > 0)
                {
                    return new SvgViewBox(0, 0, w, h) { IsSizeFallback = true };
                }

                return null;
            }
        }
        catch (Exception)
        {
            // 无法确定画布时保留原路径，预览使用几何边界。
        }

        return null;
    }

    private static bool TryNumber(string value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static bool TryLength(string? value, out double number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var span = value.AsSpan().Trim();
        foreach (var unit in new[] { "px", "pt", "pc", "mm", "cm", "in" })
        {
            if (span.EndsWith(unit.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                span = span[..^unit.Length];
                break;
            }
        }

        return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }
}
