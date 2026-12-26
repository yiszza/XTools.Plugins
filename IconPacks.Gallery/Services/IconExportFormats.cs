using System.Globalization;
using System.Text.RegularExpressions;
using IconPacks.Tags;

namespace IconPacks.Gallery.Services;

/// <summary>导出格式：仅 SVG 完整标记与 Path 路径数据字符串（d）。</summary>
internal enum IconExportFormat
{
    Svg,
    Path,
}

/// <summary>
/// 从 IconPacks 常量中解析 viewBox 信息。IconPacksGenerator 会在路径前写入 "MminX minYzMmaxX maxYz"
/// 两个零面积子路径，用于固定 Geometry.Bounds 到原始 viewBox；Path 保留前缀，只有 SVG 导出将其转为 viewBox 属性。
/// </summary>
internal sealed record IconPathInfo(
    string ViewBoxText,
    string Width24Text,
    string Height24Text,
    string CleanPathData);

internal static partial class IconExportFormats
{
    private static readonly Regex ViewBoxPrefixRegex = BuildViewBoxPrefixRegex();

    public static string FormatId(IconExportFormat format) => format == IconExportFormat.Path ? "path" : "svg";

    public static IconExportFormat ParseFormatId(string? value) =>
        string.Equals(value, "svg", StringComparison.OrdinalIgnoreCase) ? IconExportFormat.Svg : IconExportFormat.Path;

    public static IconPathInfo GetPathInfo(IconEntry icon)
    {
        var full = icon.PathData ?? string.Empty;
        var match = ViewBoxPrefixRegex.Match(full);
        if (!match.Success)
        {
            return new IconPathInfo("0 0 24 24", "24", "24", full);
        }

        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minX)
            || !double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minY)
            || !double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxX)
            || !double.TryParse(match.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxY))
        {
            return new IconPathInfo("0 0 24 24", "24", "24", full);
        }

        var width = maxX - minX;
        var height = maxY - minY;
        if (width <= 0 || height <= 0)
        {
            return new IconPathInfo("0 0 24 24", "24", "24", full);
        }

        var heightAt24 = 24.0 * height / width;
        return new IconPathInfo(
            $"{FormatNumber(minX)} {FormatNumber(minY)} {FormatNumber(width)} {FormatNumber(height)}",
            "24",
            heightAt24.ToString("0.##", CultureInfo.InvariantCulture),
            full[match.Length..]);
    }

    public static string Export(IconEntry icon, IconExportFormat format, string colorHex)
    {
        ArgumentNullException.ThrowIfNull(icon);
        if (format == IconExportFormat.Path)
        {
            return icon.PathData;
        }

        var info = GetPathInfo(icon);
        var fill = NormalizeHexColor(colorHex);
        var cleanD = EscapeXmlAttribute(info.CleanPathData);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{info.Width24Text}\" height=\"{info.Height24Text}\" viewBox=\"{info.ViewBoxText}\" fill=\"{fill}\"><path d=\"{cleanD}\" fill=\"{fill}\" /></svg>";
    }

    public static string NormalizeHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return "#1F1F1F";
        }

        var trimmed = hex.Trim();
        if (trimmed.StartsWith('#') && (trimmed.Length is 4 or 7 or 9))
        {
            return trimmed.ToUpperInvariant();
        }

        return "#1F1F1F";
    }

    private static string FormatNumber(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string EscapeXmlAttribute(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;");

    [GeneratedRegex(@"^M(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*z\s*M(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*z\s*", RegexOptions.CultureInvariant)]
    private static partial Regex BuildViewBoxPrefixRegex();
}