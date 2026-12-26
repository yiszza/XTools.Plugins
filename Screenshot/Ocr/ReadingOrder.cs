using Sdcb.SimdPaddleOCR;

namespace Screenshot.Ocr;

/// <summary>
/// 把检测到的文本行重排为阅读顺序：先按纵向重叠聚类成“行带”，带内再按横坐标排序，并保留几何信息。
/// Reorders detected text lines into reading order: cluster vertically overlapping lines into rows, sort each row by X,
/// and keep the geometry so the UI can align text with the source image.
/// 检测模型输出的顺序并不保证可读，截图这类多列界面尤其明显。
/// The detector's order is not guaranteed to read well, especially for multi-column screenshots.
/// </summary>
internal static class ReadingOrder
{
    public static IReadOnlyList<OcrRow> BuildRows(PaddleOcrLine[] lines)
    {
        var items = lines
            .Where(static line => !string.IsNullOrWhiteSpace(line.Text))
            .Select(static line => new OcrLine(
                line.Text.Trim(),
                Left(line.Box),
                Top(line.Box),
                Right(line.Box),
                Bottom(line.Box)))
            .OrderBy(static item => item.Top)
            .ThenBy(static item => item.Left)
            .ToList();

        var bands = new List<Band>();
        foreach (var item in items)
        {
            Band? target = null;
            foreach (var band in bands)
            {
                if (band.Overlaps(item))
                {
                    target = band;
                    break;
                }
            }

            if (target is null)
            {
                bands.Add(new Band(item));
            }
            else
            {
                target.Add(item);
            }
        }

        return bands
            .OrderBy(static band => band.Top)
            .Select(static band => new OcrRow(band.Items.OrderBy(static item => item.Left).ToArray()))
            .ToArray();
    }

    private static float Left(PaddleOcrDetectionBox box) => Math.Min(Math.Min(box.X1, box.X2), Math.Min(box.X3, box.X4));

    private static float Right(PaddleOcrDetectionBox box) => Math.Max(Math.Max(box.X1, box.X2), Math.Max(box.X3, box.X4));

    private static float Top(PaddleOcrDetectionBox box) => Math.Min(Math.Min(box.Y1, box.Y2), Math.Min(box.Y3, box.Y4));

    private static float Bottom(PaddleOcrDetectionBox box) => Math.Max(Math.Max(box.Y1, box.Y2), Math.Max(box.Y3, box.Y4));

    private sealed class Band
    {
        private readonly List<OcrLine> _items = [];

        public Band(OcrLine first)
        {
            _items.Add(first);
            Top = first.Top;
            Bottom = first.Bottom;
        }

        public double Top { get; private set; }

        public double Bottom { get; private set; }

        public IReadOnlyList<OcrLine> Items => _items;

        public void Add(OcrLine item)
        {
            _items.Add(item);
            Top = Math.Min(Top, item.Top);
            Bottom = Math.Max(Bottom, item.Bottom);
        }

        /// <summary>
        /// 纵向重叠超过较矮一方高度的一半时视为同一行。
        /// Two lines belong to the same row when their vertical overlap exceeds half of the shorter height.
        /// </summary>
        public bool Overlaps(OcrLine item)
        {
            var overlap = Math.Min(Bottom, item.Bottom) - Math.Max(Top, item.Top);
            var shortest = Math.Min(Bottom - Top, item.Bottom - item.Top);
            return shortest > 0 && overlap >= shortest * 0.5;
        }
    }
}
