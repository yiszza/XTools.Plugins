using System.Globalization;
using System.Text.RegularExpressions;
using AwAUI.UI;
using AwAUI.Svg;

namespace IconPacks.Gallery.Services;

/// <summary>
/// 使用 AwAUI 内建 SVG 解析与图片解码渲染矢量预览，替代原 Avalonia 自定义几何控件与 Skia/Svg.Skia 光栅化管线。
/// 预览按原始 SVG viewBox 输出完整 SVG 标记，保留用户坐标系、内边距与原图颜色，颜色与渐变不受转换影响。
/// </summary>
internal static partial class PathPreviewSvg
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ImageSource?> SourceCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SvgDocument> DocCache = new(StringComparer.Ordinal);
    private const int MaxCacheEntries = 512;

    public static ImageSource? FileImage(string? svgPath)
    {
        if (string.IsNullOrWhiteSpace(svgPath) || !File.Exists(svgPath)) return null;
        try { return CreateImage(File.ReadAllText(svgPath)); }
        catch { return null; }
    }

    public static ImageSource? PathImage(string? pathData, SvgViewBox? viewBox, string fillHex)
    {
        var markup = BuildSvgMarkup(pathData, viewBox, fillHex);
        lock (Gate)
        {
            if (SourceCache.TryGetValue(markup, out var cached)) return cached;
            var source = CreateImage(markup);
            TrimIfNeeded(SourceCache);
            SourceCache[markup] = source;
            return source;
        }
    }

    /// <summary>
    /// 原版 Avalonia Path 使用 Stretch=Uniform，会把几何边界铺满控件尺寸。
    /// 对固定 24×24 的 UI 图标按实际显示边界生成紧致 viewBox，避免保留 24 网格留白导致图标整体缩小。
    /// </summary>
    public static SvgDocument? IconDocument(string? pathData, string fillHex, double opacity = 1)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return null;
        var d = EscapeXml(pathData.Trim());
        var color = IconExportFormats.NormalizeHexColor(fillHex);
        var opacityText = opacity.ToString("0.###", CultureInfo.InvariantCulture);
        var key = "icon|" + color + "|" + opacityText + "|" + d;
        var opacityAttr = opacity < 0.999 ? $" fill-opacity=\"{opacityText}\"" : string.Empty;
        lock (Gate)
        {
            if (DocCache.TryGetValue(key, out var cached)) return cached;
            var markup = $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"{d}\" fill=\"{color}\"{opacityAttr}/></svg>";
            var doc = ParseOrNull(markup);
            if (doc is not null)
            {
                try
                {
                    var b = doc.ToDisplayList(SvgRenderOptions.Default).Bounds;
                    if (float.IsFinite(b.X) && float.IsFinite(b.Y) && float.IsFinite(b.Width) && float.IsFinite(b.Height) && b.Width > 0 && b.Height > 0)
                    {
                        var vb = string.Join(" ", F(b.X), F(b.Y), F(b.Width), F(b.Height));
                        markup = $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{vb}\"><path d=\"{d}\" fill=\"{color}\"{opacityAttr}/></svg>";
                        doc = ParseOrNull(markup) ?? doc;
                    }
                }
                catch (Exception)
                {
                    // 边界计算失败时退回 24 网格文档，不影响预览显示。
                }
            }
            TrimIfNeeded(DocCache);
            DocCache[key] = doc!;
            return doc;
        }
    }

    public static SvgDocument? PathDocument(string? pathData, string viewBoxText, string fillHex)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return null;
        var vb = string.IsNullOrWhiteSpace(viewBoxText) ? "0 0 24 24" : viewBoxText;
        var d = EscapeXml(pathData.Trim());
        var key = vb + "|" + fillHex + "|" + d;
        lock (Gate)
        {
            if (DocCache.TryGetValue(key, out var cached)) return cached;
            var doc = ParseOrNull($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{vb}\"><path d=\"{d}\" fill=\"{fillHex}\"/></svg>");
            TrimIfNeeded(DocCache);
            DocCache[key] = doc!;
            return doc;
        }
    }

    internal static string BuildSvgMarkup(string? pathData, SvgViewBox? viewBox, string fillHex)
    {
        var d = EscapeXml((pathData ?? string.Empty).Trim());
        string vb;
        if (viewBox is { } box && box.Width > 0 && box.Height > 0)
        {
            vb = string.Join(" ", F(box.MinX), F(box.MinY), F(box.Width), F(box.Height));
        }
        else
        {
            vb = TryReadMarkerViewBox(d, out var fromMarkers) ? fromMarkers : "0 0 24 24";
        }
        var color = IconExportFormats.NormalizeHexColor(fillHex);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{vb}\"><path d=\"{d}\" fill=\"{color}\"/></svg>";
    }

    private static bool TryReadMarkerViewBox(string d, out string viewBox)
    {
        var m = MarkerPrefixRegex().Match(d);
        if (!m.Success
            || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minX)
            || !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minY)
            || !double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxX)
            || !double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxY)
            || maxX <= minX || maxY <= minY)
        {
            viewBox = string.Empty;
            return false;
        }
        viewBox = string.Join(" ", F(minX), F(minY), F(maxX - minX), F(maxY - minY));
        return true;
    }

    private static ImageSource? CreateImage(string markup)
    {
        var doc = ParseOrNull(markup);
        return doc is null ? null : ImageSource.FromSvg(doc);
    }

    private static SvgDocument? ParseOrNull(string markup)
    {
        try { return SvgDocument.Parse(markup, SvgParseOptions.Default); }
        catch { return null; }
    }

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string EscapeXml(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;");

    private static void TrimIfNeeded<T>(Dictionary<string, T> cache)
    {
        if (cache.Count >= MaxCacheEntries) cache.Clear();
    }

    [GeneratedRegex(@"^M(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*z\s*M(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*z", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerPrefixRegex();
}
