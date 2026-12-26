using System.Drawing;
using Color.Services;
using Color.Localization;

namespace Color.Capture;

/// <summary>物理像素坐标点。</summary>
internal readonly record struct PhysicalPoint(int X, int Y);

/// <summary>
/// 单台显示器的物理边界、工作区与缩放比例。
/// Physical bounds, work area and scale of a single monitor.
/// </summary>
internal readonly record struct MonitorInfo(Rectangle Bounds, Rectangle WorkArea, double Scale, string DeviceName);

/// <summary>
/// 一帧桌面快照：按显示器物理矩形缓存 BGRA 字节，保存左上原点和行跨度。
/// One desktop frame: BGRA bytes cached per monitor physical rectangle with its top-left origin and row stride.
/// </summary>
internal sealed class DesktopFrame
{
    public DesktopFrame(Rectangle bounds, int width, int height, int stride, byte[] pixels, double scale = 1.0)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), Strings.color_desktop_frame_004.CurrentValue);
        }

        if (stride < width * 4)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), Strings.color_desktop_frame_003.CurrentValue);
        }

        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length < stride * height)
        {
            throw new ArgumentException(Strings.color_desktop_frame_002.CurrentValue, nameof(pixels));
        }

        Bounds = bounds;
        Width = width;
        Height = height;
        Stride = stride;
        Pixels = pixels;
        Scale = scale > 0 && double.IsFinite(scale) ? scale : 1.0;
    }

    public Rectangle Bounds { get; }

    /// <summary>该显示器物理像素到 DIP 的缩放比例。</summary>
    public double Scale { get; }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    /// <summary>顶向下 BGRA 字节；A 通道忽略。</summary>
    public byte[] Pixels { get; }

    public int Left => Bounds.X;

    public int Top => Bounds.Y;

    public int Right => Bounds.X + Width;

    public int Bottom => Bounds.Y + Height;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    /// <summary>
    /// 按物理坐标取样，索引为 (y - top) * stride + (x - left) * 4，读取 B、G、R，忽略 A。
    /// Samples by physical coordinate using (y - top) * stride + (x - left) * 4, reading B, G, R and ignoring A.
    /// </summary>
    public bool TrySample(int x, int y, out RgbColor color)
    {
        if (!Contains(x, y))
        {
            color = default;
            return false;
        }

        var index = ((y - Top) * Stride) + ((x - Left) * 4);
        if (index < 0 || index + 2 >= Pixels.Length)
        {
            color = default;
            return false;
        }

        var b = Pixels[index];
        var g = Pixels[index + 1];
        var r = Pixels[index + 2];
        color = new RgbColor(r, g, b);
        return true;
    }

    /// <summary>
    /// 把本帧复制为连续行（每行恰好 Width * 4 字节）的 BGRA 字节数组，供位图显示使用。
    /// Copies this frame into tightly packed BGRA rows (Width * 4 bytes per row) for bitmap display.
    /// </summary>
    public byte[] CopyTightBgra()
    {
        var rowBytes = Width * 4;
        if (Stride == rowBytes)
        {
            var copy = new byte[rowBytes * Height];
            Buffer.BlockCopy(Pixels, 0, copy, 0, copy.Length);
            return copy;
        }

        var result = new byte[rowBytes * Height];
        for (var y = 0; y < Height; y++)
        {
            Buffer.BlockCopy(Pixels, y * Stride, result, y * rowBytes, rowBytes);
        }

        return result;
    }
}

/// <summary>
/// 一次桌面抓取：所有显示器帧的集合；显示器之间的空隙不可采样。
/// One desktop capture: a set of per-monitor frames; gaps between monitors cannot be sampled.
/// </summary>
internal sealed class DesktopSnapshot : IDisposable
{
    private readonly List<DesktopFrame> _frames;
    private bool _disposed;

    public DesktopSnapshot(IEnumerable<DesktopFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        _frames = frames.ToList();
        if (_frames.Count == 0)
        {
            throw new ArgumentException(Strings.color_desktop_frame_001.CurrentValue, nameof(frames));
        }
    }

    public IReadOnlyList<DesktopFrame> Frames => _frames;

    public bool IsDisposed => _disposed;

    public bool TryFindFrame(int x, int y, out DesktopFrame? frame)
    {
        if (!_disposed)
        {
            foreach (var candidate in _frames)
            {
                if (candidate.Contains(x, y))
                {
                    frame = candidate;
                    return true;
                }
            }
        }

        frame = null;
        return false;
    }

    public bool TrySample(int x, int y, out RgbColor color) =>
        TrySample(x, y, out color, out _);

    public bool TrySample(int x, int y, out RgbColor color, out DesktopFrame? frame)
    {
        if (TryFindFrame(x, y, out frame) && frame is not null)
        {
            return frame.TrySample(x, y, out color);
        }

        color = default;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _frames.Clear();
    }
}
