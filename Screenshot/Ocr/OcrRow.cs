namespace Screenshot.Ocr;

/// <summary>
/// 同一视觉行上的一组文本行：原图里纵向重叠的框归为一行，便于“左图右文”按位置对齐。
/// A group of text lines on the same visual row: boxes that overlap vertically are treated as one row so the
/// side-by-side view can align text with the source image.
/// </summary>
internal sealed class OcrRow
{
    public OcrRow(IReadOnlyList<OcrLine> lines)
    {
        Lines = lines;
        Top = lines.Min(static line => line.Top);
        Bottom = lines.Max(static line => line.Bottom);
    }

    /// <summary>
    /// 本行内的文本行，按从左到右排序。
    /// The text lines in this row, ordered left to right.
    /// </summary>
    public IReadOnlyList<OcrLine> Lines { get; }

    /// <summary>
    /// 本行的上边界（原图像素）。
    /// The top edge of this row (source pixels).
    /// </summary>
    public double Top { get; }

    /// <summary>
    /// 本行的下边界（原图像素）。
    /// The bottom edge of this row (source pixels).
    /// </summary>
    public double Bottom { get; }
}
