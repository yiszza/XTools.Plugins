using System.Drawing;
using System.Runtime.InteropServices;
using Canvas = AwAUI.Graphics.Bitmap;

namespace Screenshot.Capture;

/// <summary>每一笔使用独立的色块缓存，只修改圆形笔刷扫过的像素。</summary>
internal sealed class MosaicBrush(Canvas canvas, double diameter, int blockSize)
{
    private readonly float _radius = (float)Math.Max(1, diameter / 2);
    private readonly int _block = Math.Clamp(blockSize, 2, 128);
    private readonly Dictionary<(int X, int Y), uint> _colors = [];
    private PointF? _last;

    public void PaintTo(PointF point)
    {
        var from = _last ?? point;
        _last = point;
        var dx = point.X - from.X;
        var dy = point.Y - from.Y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        var nx = length > 0 ? -dy * _radius / length : 0;
        var ny = length > 0 ? dx * _radius / length : 0;
        var top = Math.Max(0, (int)MathF.Floor(Math.Min(from.Y, point.Y) - _radius));
        var bottom = Math.Min(canvas.Height, (int)MathF.Ceiling(Math.Max(from.Y, point.Y) + _radius));

        // Intersect each pixel row with both round caps and the two parallel sides.
        // This covers fast, widely spaced pointer events without filling their bounding box.
        for (var y = top; y < bottom; y++)
        {
            var scan = y + 0.5f;
            var left = float.PositiveInfinity;
            var right = float.NegativeInfinity;
            IncludeCap(from);
            IncludeCap(point);
            if (dy != 0)
            {
                IncludeSide(nx, ny);
                IncludeSide(-nx, -ny);
            }
            if (left > right) continue;
            var start = Math.Max(0, (int)MathF.Ceiling(left - 0.5f));
            var end = Math.Min(canvas.Width, (int)MathF.Floor(right - 0.5f) + 1);
            FillRow(y, start, end);

            void IncludeCap(PointF center)
            {
                var distance = scan - center.Y;
                if (Math.Abs(distance) > _radius) return;
                var half = MathF.Sqrt(_radius * _radius - distance * distance);
                left = Math.Min(left, center.X - half);
                right = Math.Max(right, center.X + half);
            }

            void IncludeSide(float offsetX, float offsetY)
            {
                var t = (scan - from.Y - offsetY) / dy;
                if (t is < 0 or > 1) return;
                var x = from.X + offsetX + t * dx;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }
        }
    }

    private void FillRow(int y, int start, int end)
    {
        var row = Pixels(y);
        var top = y - y % _block;
        for (var x = start; x < end;)
        {
            var left = x - x % _block;
            // Sample the entire cell before the stroke changes its first pixel.
            if (!_colors.TryGetValue((left, top), out var color))
            {
                color = Average(left, top);
                _colors.Add((left, top), color);
            }
            var next = Math.Min(left + _block, end);
            row[x..next].Fill(color);
            x = next;
        }
    }

    private uint Average(int left, int top)
    {
        var right = Math.Min(left + _block, canvas.Width);
        var bottom = Math.Min(top + _block, canvas.Height);
        uint r = 0, g = 0, b = 0;
        for (var y = top; y < bottom; y++)
        {
            foreach (var pixel in Pixels(y)[left..right])
            {
                b += pixel & 255;
                g += (pixel >> 8) & 255;
                r += (pixel >> 16) & 255;
            }
        }
        var count = (uint)((right - left) * (bottom - top));
        return 0xff000000u | (r / count << 16) | (g / count << 8) | (b / count);
    }

    private Span<uint> Pixels(int y) => MemoryMarshal.Cast<byte, uint>(canvas.GetRow(y));
}
