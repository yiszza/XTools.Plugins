using Screenshot.Localization;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Screenshot.Capture;

/// <summary>
/// 图像像素效果：马赛克。
/// Image pixel effects: mosaic.
/// </summary>
internal static class ImageEffects
{
    /// <summary>
    /// 就地把矩形区域像素化。位图必须为 32 位 ARGB，且调用时不能有该位图的活动 Graphics。
    /// Pixelates a rectangular area in place. The bitmap must be 32-bit ARGB and have no active Graphics.
    /// </summary>
    public static void Pixelate(Bitmap bitmap, Rectangle area, int blockSize)
    {
        var bounds = Rectangle.Intersect(area, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        blockSize = Math.Clamp(blockSize, 2, 128);
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
        {
            throw new ArgumentException(Strings.capture_image_effects_mosaic_processing_requires_32_bit_argb.CurrentValue, nameof(bitmap));
        }

        // 只锁定需要处理的区域，避免为大截图分配整张位图大小的缓冲区；
        // 局部的 stride 仍按整张位图宽度计算，所以逐行只拷贝区域内的像素。
        // Lock only the affected area to avoid a full-bitmap buffer; its stride still spans the whole bitmap,
        // so copy only the in-area bytes row by row.
        var data = bitmap.LockBits(bounds, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var rowBytes = bounds.Width * 4;
            var buffer = new byte[rowBytes * bounds.Height];
            for (var row = 0; row < bounds.Height; row++)
            {
                Marshal.Copy(data.Scan0 + (row * stride), buffer, row * rowBytes, rowBytes);
            }

            for (var blockY = 0; blockY < bounds.Height; blockY += blockSize)
            {
                var yEnd = Math.Min(blockY + blockSize, bounds.Height);
                for (var blockX = 0; blockX < bounds.Width; blockX += blockSize)
                {
                    var xEnd = Math.Min(blockX + blockSize, bounds.Width);
                    long sumB = 0;
                    long sumG = 0;
                    long sumR = 0;
                    var count = 0;
                    for (var y = blockY; y < yEnd; y++)
                    {
                        var rowOffset = y * rowBytes;
                        for (var x = blockX; x < xEnd; x++)
                        {
                            var index = rowOffset + (x * 4);
                            sumB += buffer[index];
                            sumG += buffer[index + 1];
                            sumR += buffer[index + 2];
                            count++;
                        }
                    }

                    if (count == 0)
                    {
                        continue;
                    }

                    var avgB = (byte)(sumB / count);
                    var avgG = (byte)(sumG / count);
                    var avgR = (byte)(sumR / count);
                    for (var y = blockY; y < yEnd; y++)
                    {
                        var rowOffset = y * rowBytes;
                        for (var x = blockX; x < xEnd; x++)
                        {
                            var index = rowOffset + (x * 4);
                            buffer[index] = avgB;
                            buffer[index + 1] = avgG;
                            buffer[index + 2] = avgR;
                            buffer[index + 3] = 255;
                        }
                    }
                }
            }

            for (var row = 0; row < bounds.Height; row++)
            {
                Marshal.Copy(buffer, row * rowBytes, data.Scan0 + (row * stride), rowBytes);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
