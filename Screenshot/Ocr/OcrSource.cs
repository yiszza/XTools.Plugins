using Screenshot.Localization;
using XTools.Contracts;

namespace Screenshot.Ocr;

/// <summary>
/// 一次识别使用的图片来源：内存中的图片字节或磁盘路径。
/// The image source for one recognition run: in-memory bytes or a file on disk.
/// </summary>
internal sealed class OcrSource
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff",
    };

    private OcrSource(byte[]? data, string? path, string displayName)
    {
        Data = data;
        Path = path;
        DisplayName = displayName;
    }

    /// <summary>
    /// 内存中的图片字节；来自磁盘时为 <see langword="null"/>。
    /// In-memory image bytes; <see langword="null"/> when the image comes from disk.
    /// </summary>
    public byte[]? Data { get; }

    /// <summary>
    /// 磁盘图片路径；来自内存时为 <see langword="null"/>。
    /// The on-disk image path; <see langword="null"/> for in-memory images.
    /// </summary>
    public string? Path { get; }

    /// <summary>
    /// 展示用的来源名称。
    /// A display name for the source.
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// 从内存图片字节创建来源。
    /// Creates a source from in-memory image bytes.
    /// </summary>
    public static OcrSource FromBytes(byte[] data, string displayName) => new(data, null, displayName);

    /// <summary>
    /// 从启动器输入里挑选第一张可识别的图片：优先内存图片，其次是图片文件。
    /// Picks the first usable image from the launcher input: in-memory images first, then image files.
    /// </summary>
    public static OcrSource? FromInput(LauncherInput input)
    {
        foreach (var item in input.Items)
        {
            switch (item)
            {
                case ImageItem image when image.HasInMemoryData:
                    return new OcrSource(image.PngData.ToArray(), null, Strings.ocr_source_clipboard_image.CurrentValue);

                case ImageItem image when !string.IsNullOrEmpty(image.ImagePath) && File.Exists(image.ImagePath):
                    return new OcrSource(null, image.ImagePath, System.IO.Path.GetFileName(image.ImagePath));

                case FileItem file when !file.IsDirectory && IsImageFile(file.Path):
                    return new OcrSource(null, file.Path, System.IO.Path.GetFileName(file.Path));
            }
        }

        return null;
    }

    /// <summary>
    /// 读取完整图片字节，供界面预览使用。
    /// Reads the full image bytes for the UI preview.
    /// </summary>
    public byte[] ReadAllBytes() =>
        Data ?? (string.IsNullOrEmpty(Path) ? [] : File.ReadAllBytes(Path));

    /// <summary>
    /// 判断路径是否为支持的图片文件。
    /// Checks whether the path points to a supported image file.
    /// </summary>
    public static bool IsImageFile(string path) =>
        !string.IsNullOrEmpty(path) && ImageExtensions.Contains(System.IO.Path.GetExtension(path));
}
