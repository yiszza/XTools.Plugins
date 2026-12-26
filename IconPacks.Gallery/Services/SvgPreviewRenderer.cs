using SkiaSharp;
using Svg.Skia;

namespace IconPacks.Gallery.Services;

/// <summary>
/// 用宿主自带的 Svg.Skia / SkiaSharp 在后台线程渲染原始 SVG（保留颜色、渐变、描边等），
/// 返回 PNG 字节供 UI 线程创建 Avalonia Bitmap。Svg.Skia 解析器非线程安全，串行执行。
/// </summary>
internal static class SvgPreviewRenderer
{
    private static readonly object RenderLock = new();

    public static byte[]? RenderPng(string svgPath, int maxEdgePixels = 512)
    {
        if (string.IsNullOrWhiteSpace(svgPath) || maxEdgePixels <= 0 || !File.Exists(svgPath))
        {
            return null;
        }

        lock (RenderLock)
        {
            SKPicture? picture = null;
            SKSvg? svg = null;
            try
            {
                svg = SKSvg.CreateFromFile(svgPath);
                picture = svg?.Picture;
                if (picture is null)
                {
                    return null;
                }

                var cull = picture.CullRect;
                if (cull.Width <= 0 || cull.Height <= 0)
                {
                    return null;
                }

                var scale = maxEdgePixels / Math.Max(cull.Width, cull.Height);
                var width = Math.Max(1, (int)Math.Round(cull.Width * scale));
                var height = Math.Max(1, (int)Math.Round(cull.Height * scale));

                using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
                if (surface is null)
                {
                    return null;
                }

                var canvas = surface.Canvas;
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(scale);
                canvas.Translate(-cull.Left, -cull.Top);
                canvas.DrawPicture(picture);
                canvas.Flush();

                using var image = surface.Snapshot();
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                if (data is null)
                {
                    return null;
                }

                using var stream = data.AsStream();
                using var output = new MemoryStream();
                stream.CopyTo(output);
                return output.ToArray();
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                picture?.Dispose();
                (svg as IDisposable)?.Dispose();
            }
        }
    }
}
