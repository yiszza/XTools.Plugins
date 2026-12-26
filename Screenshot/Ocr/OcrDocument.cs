namespace Screenshot.Ocr;

/// <summary>
/// 一次识别的结果：按阅读顺序排好的行、每行的原图坐标与耗时。
/// The result of one recognition run: rows in reading order, their source coordinates, and timing.
/// </summary>
internal sealed class OcrDocument
{
    public OcrDocument(IReadOnlyList<OcrRow> rows, int detectedCount, TimeSpan elapsed)
    {
        Rows = rows;
        DetectedCount = detectedCount;
        Elapsed = elapsed;
        Lines = rows.SelectMany(static row => row.Lines).ToArray();
    }

    /// <summary>
    /// 阅读顺序下的视觉行。
    /// Visual rows in reading order.
    /// </summary>
    public IReadOnlyList<OcrRow> Rows { get; }

    /// <summary>
    /// 按阅读顺序扁平化后的文本行，带原图坐标。
    /// Flattened text lines in reading order, with source coordinates.
    /// </summary>
    public IReadOnlyList<OcrLine> Lines { get; }

    /// <summary>
    /// 检测到的文本框数量。
    /// The number of detected text boxes.
    /// </summary>
    public int DetectedCount { get; }

    /// <summary>
    /// 推理耗时。
    /// The inference time.
    /// </summary>
    public TimeSpan Elapsed { get; }

    /// <summary>
    /// 有效文本行数。
    /// The number of usable text lines.
    /// </summary>
    public int LineCount => Lines.Count;

    /// <summary>
    /// 是否有可用的文字。
    /// Whether there is any usable text.
    /// </summary>
    public bool HasText => Lines.Count > 0;

    /// <summary>
    /// 逐行文本，用换行连接。
    /// Line-by-line text joined with newlines.
    /// </summary>
    public string Text => string.Join('\n', Lines.Select(static line => line.Text));

    /// <summary>
    /// 合并成一行的文本。
    /// The text merged into a single line.
    /// </summary>
    public string SingleLineText => TextMerger.Merge(Lines.Select(static line => line.Text).ToArray());
}
