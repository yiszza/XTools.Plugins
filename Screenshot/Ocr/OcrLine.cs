namespace Screenshot.Ocr;

/// <summary>
/// 一行识别结果及其在原图中的轴对齐包围盒（像素坐标）。
/// One recognized line with its axis-aligned bounding box in the original image (pixel coordinates).
/// </summary>
internal sealed record OcrLine(string Text, double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public double CenterY => (Top + Bottom) / 2;
}
