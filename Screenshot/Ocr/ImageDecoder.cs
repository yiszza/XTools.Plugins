using Screenshot.Localization;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Screenshot.Ocr;

/// <summary>
/// 交错排列的 BGRA32 像素缓冲，直接交给 OCR 推理。
/// An interleaved BGRA32 pixel buffer handed straight to the OCR engine.
/// </summary>
internal readonly record struct BgraImage(byte[] Pixels, int Width, int Height, int Stride);

/// <summary>
/// 图片解码：把内存字节或磁盘文件解码为位图，再取出 OCR 需要的 BGRA32 缓冲。
/// Image decoding: turns in-memory bytes or a file into a bitmap, then extracts the BGRA32 buffer the OCR engine expects.
/// </summary>
internal static class ImageDecoder
{
    // 与 PaddleOCR 默认的 MaxImagePixels 保持一致，避免超大图在推理前就耗尽内存。
    private const long MaxPixels = 40_000_000;

    /// <summary>
    /// 解码图片来源，返回可独立使用的位图（与原始流解耦）。
    /// Decodes the source into a bitmap that no longer depends on the source stream.
    /// </summary>
    public static Bitmap Load(OcrSource source)
    {
        if (source.Data is { Length: > 0 } data)
        {
            using var stream = new MemoryStream(data, writable: false);
            using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            return new Bitmap(decoded);
        }

        if (!string.IsNullOrEmpty(source.Path))
        {
            using var stream = File.OpenRead(source.Path);
            using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            return new Bitmap(decoded);
        }

        throw new InvalidOperationException(Strings.ocr_image_decoder_no_readable_image.CurrentValue);
    }

    /// <summary>
    /// 把位图转换为 BGRA32 交错缓冲；行步长与位图不一致时逐行复制。
    /// Converts a bitmap into an interleaved BGRA32 buffer, copying row by row when the stride differs.
    /// </summary>
    public static BgraImage ToBgra32(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException(Strings.ocr_image_decoder_invalid_image_dimensions.CurrentValue);
        }

        if ((long)width * height > MaxPixels)
        {
            throw new InvalidOperationException(string.Format(Strings.ocr_image_decoder_image_too_large_crop_shrink_before.CurrentValue, width, height));
        }

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var stride = width * 4;
            var pixels = new byte[stride * height];
            if (data.Stride == stride)
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
                }
            }

            return new BgraImage(pixels, width, height, stride);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
