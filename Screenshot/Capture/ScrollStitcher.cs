using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Screenshot.Capture;

/// <summary>
/// 长截图拼接器：接收同一视口连续抓到的画面，按重叠区域计算滚动位移并纵向拼接。
/// Long-screenshot stitcher: accepts successive frames of the same viewport, detects the scroll offset from overlap, and stitches vertically.
/// </summary>
internal sealed class ScrollStitcher : IDisposable
{
    /// <summary>
    /// 拼接结果允许的最大高度，防止无限滚动耗尽内存。
    /// Maximum stitched height, guarding against runaway memory use.
    /// </summary>
    public const int DefaultMaxHeight = 24000;

    private const int SampleBuckets = 24;
    private const double UnchangedThreshold = 0.8;
    private const double AcceptThreshold = 6.0;
    private const double ImprovementFactor = 0.78;

    private readonly int _width;
    private readonly int _height;
    private readonly int _minOverlap;
    private readonly int _maxHeight;
    private readonly List<FramePart> _frames = [];
    private byte[] _tailSignature;
    private bool _disposed;

    public ScrollStitcher(Bitmap firstFrame, int maxHeight = DefaultMaxHeight)
    {
        ArgumentNullException.ThrowIfNull(firstFrame);
        _width = firstFrame.Width;
        _height = firstFrame.Height;
        _minOverlap = Math.Max(12, Math.Min(48, _height / 4));
        _maxHeight = Math.Max(_height, maxHeight);
        _frames.Add(new FramePart(CloneRows(firstFrame, 0, _height), _height));
        _tailSignature = BuildSignature(firstFrame);
        TotalHeight = _height;
    }

    public int TotalHeight { get; private set; }

    public bool ReachedLimit { get; private set; }

    public bool NeedsOverlap { get; private set; }

    public int FrameCount => _frames.Count;

    /// <summary>
    /// 尝试把新一帧拼到长图底部。帧的所有权仍归调用方，接受时会复制一份。
    /// Tries to append a new frame to the bottom. The caller keeps frame ownership; accepted frames are copied.
    /// </summary>
    /// <param name="frame">新抓到的视口画面。</param>
    /// <param name="appendedRows">本次新增的行数，也就是滚动位移。</param>
    /// <returns>确实拼接了新内容时为 <see langword="true"/>。</returns>
    public bool TryAppend(Bitmap frame, out int appendedRows)
    {
        appendedRows = 0;
        if (_disposed || ReachedLimit || frame.Width != _width || frame.Height != _height)
        {
            return false;
        }

        var current = BuildSignature(frame);
        var score0 = Score(_tailSignature, current, 0);
        if (score0 == 0)
        {
            // 回到已拼接的末帧也能解除暂停，无需再追加像素。
            NeedsOverlap = false;
            return false;
        }

        var maxShift = _height - _minOverlap;
        var bestShift = -1;
        var bestScore = double.MaxValue;
        var nextScore = double.MaxValue;
        var maxAllowed = Math.Min(AcceptThreshold, score0 * ImprovementFactor);
        for (var shift = 1; shift <= maxShift; shift++)
        {
            var score = Score(_tailSignature, current, shift, Math.Min(nextScore, maxAllowed));
            if (score < bestScore)
            {
                nextScore = bestScore;
                bestScore = score;
                bestShift = shift;
            }
            else if (score < nextScore)
            {
                nextScore = score;
            }
        }

        // 行高相同的列表可能同时匹配多个位移。只有一个明显更好的候选时才能确定拼接点。
        var ambiguous = bestScore == nextScore ||
            (bestScore > 0 && nextScore - bestScore < Math.Max(UnchangedThreshold, bestScore * 0.3));
        if (bestShift < 1 || bestScore >= score0 * ImprovementFactor || ambiguous)
        {
            // 未拼入的帧不能作为基准，否则回滚会重复，跳屏会漏行。
            // Only an accepted frame may anchor the next match.
            NeedsOverlap = score0 >= UnchangedThreshold;
            return false;
        }

        // 回滚时，相似的行仍可能给出正向候选。反向匹配同样好时，不能追加。
        for (var shift = 1; shift <= maxShift; shift++)
        {
            if (Score(current, _tailSignature, shift, bestScore) <= bestScore)
            {
                NeedsOverlap = true;
                return false;
            }
        }

        NeedsOverlap = false;
        if (TotalHeight + bestShift > _maxHeight)
        {
            ReachedLimit = true;
            return false;
        }

        // 只保留本次新增的行，拼接时用不到整帧。
        // Keep only the newly added rows; the rest of the frame is never drawn.
        _frames.Add(new FramePart(CloneRows(frame, _height - bestShift, bestShift), bestShift));
        TotalHeight += bestShift;
        _tailSignature = current;
        appendedRows = bestShift;
        return true;
    }

    /// <summary>
    /// 把已接受的所有帧合成一张长图，调用方负责释放返回值。
    /// Composes accepted frames into one tall bitmap; the caller disposes the result.
    /// </summary>
    public Bitmap Compose()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = new Bitmap(_width, TotalHeight, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;

            var destinationY = 0;
            foreach (var part in _frames)
            {
                var rows = part.AppendedRows;
                var destinationRect = new Rectangle(0, destinationY, _width, rows);
                graphics.DrawImage(
                    part.Frame,
                    destinationRect,
                    new Rectangle(0, 0, _width, rows),
                    GraphicsUnit.Pixel);
                destinationY += rows;
            }

            ScreenCapture.ForceOpaqueFor(result);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static double Score(byte[] previous, byte[] current, int shift, double cutoff = double.MaxValue)
    {
        var height = previous.Length / SampleBuckets;
        var overlap = height - shift;
        if (overlap <= 0)
        {
            return double.MaxValue;
        }

        // 忽略视口顶部/底部的固定条（粘性标题、悬浮按钮等），它们不随内容滚动。
        // Ignore fixed bands at the top/bottom of the viewport (sticky headers, floating buttons) that do not scroll with content.
        var margin = Math.Min(height / 12, overlap / 6);
        var start = margin;
        var end = overlap - margin;
        if (end <= start)
        {
            return double.MaxValue;
        }

        var span = end - start;
        var step = Math.Max(1, span / 96);
        var samples = ((span + step - 1) / step) * SampleBuckets;
        long sum = 0;
        long variation = 0;
        for (var y = start; y < end; y += step)
        {
            var previousIndex = (y + shift) * SampleBuckets;
            var currentIndex = y * SampleBuckets;
            for (var bucket = 0; bucket < SampleBuckets; bucket++)
            {
                var value = previous[previousIndex + bucket];
                sum += Math.Abs(value - current[currentIndex + bucket]);
                if (y > start)
                {
                    variation += Math.Abs(value - previous[previousIndex + bucket - (step * SampleBuckets)]);
                }
            }

            // 局部平均差可能下降，只有累积差超过整段预算才能提前排除。
            if (sum > cutoff * samples)
            {
                return double.MaxValue;
            }
        }

        // 空白页边没有定位信息。稀疏文字即使错行，绝对平均差也可能很低，
        // 因此匹配误差还必须明显小于相邻采样行本身的差异。
        if (shift > 0 && (variation == 0 || sum * 4 > variation))
        {
            return double.MaxValue;
        }

        return (double)sum / samples;
    }

    /// <summary>
    /// 为每一行生成横向亮度分桶签名，用于低开销的纵向位移匹配。
    /// Builds a horizontally bucketed luminance signature per row for cheap vertical offset matching.
    /// </summary>
    private static byte[] BuildSignature(Bitmap frame)
    {
        var width = frame.Width;
        var height = frame.Height;
        var bucketOfColumn = new int[width];
        var bucketCounts = new int[SampleBuckets];
        for (var x = 0; x < width; x++)
        {
            var bucket = (int)((long)x * SampleBuckets / width);
            if (bucket >= SampleBuckets)
            {
                bucket = SampleBuckets - 1;
            }

            bucketOfColumn[x] = bucket;
            bucketCounts[bucket]++;
        }

        var data = frame.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var rowBytes = width * 4;
            var row = new byte[rowBytes];
            var signature = new byte[height * SampleBuckets];
            var sums = new int[SampleBuckets];
            for (var y = 0; y < height; y++)
            {
                // 逐行读取，避免每帧分配整张位图大小的临时缓冲区。
                // Read row by row to avoid allocating a full-bitmap temporary buffer per frame.
                Marshal.Copy(data.Scan0 + (y * stride), row, 0, rowBytes);
                Array.Clear(sums, 0, SampleBuckets);
                for (var x = 0; x < width; x++)
                {
                    var index = x * 4;
                    var b = row[index];
                    var g = row[index + 1];
                    var r = row[index + 2];
                    var luma = (r * 77 + g * 150 + b * 29) >> 8;
                    sums[bucketOfColumn[x]] += luma;
                }

                var signatureOffset = y * SampleBuckets;
                for (var bucket = 0; bucket < SampleBuckets; bucket++)
                {
                    var count = bucketCounts[bucket];
                    signature[signatureOffset + bucket] = count == 0 ? (byte)0 : (byte)(sums[bucket] / count);
                }
            }

            return signature;
        }
        finally
        {
            frame.UnlockBits(data);
        }
    }

    private static Bitmap CloneRows(Bitmap source, int top, int height)
    {
        var copy = new Bitmap(source.Width, height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(copy);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, source.Width, height),
                new Rectangle(0, top, source.Width, height),
                GraphicsUnit.Pixel);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var part in _frames)
        {
            part.Frame.Dispose();
        }

        _frames.Clear();
    }

    private sealed record FramePart(Bitmap Frame, int AppendedRows);
}
