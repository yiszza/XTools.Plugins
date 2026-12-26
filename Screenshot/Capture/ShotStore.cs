using System.Globalization;
using XTools.Contracts;

namespace Screenshot.Capture;

/// <summary>
/// 一条已保存截图的记录。
/// A record of a saved screenshot.
/// </summary>
internal sealed record RecentShot(string Path, DateTime LastWriteTime);

/// <summary>
/// 截图的保存目录、文件命名与历史枚举。
/// Save directory, file naming, and history enumeration for screenshots.
/// </summary>
internal static class ShotStore
{
    /// <summary>
    /// 默认子目录名。
    /// The default sub-directory name.
    /// </summary>
    public const string DefaultFolderName = "XTools Screenshots";

    /// <summary>
    /// 解析默认保存目录：优先“图片”文件夹，取不到时退回插件数据目录。
    /// Resolves the default save directory: the Pictures folder when available, otherwise the plugin data directory.
    /// </summary>
    public static string ResolveDefaultDirectory(IPluginContext context)
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return string.IsNullOrWhiteSpace(pictures)
            ? context.DataDirectory
            : Path.Combine(pictures, DefaultFolderName);
    }

    /// <summary>
    /// 把 PNG 字节写入保存目录，返回完整路径。
    /// Writes PNG bytes into the save directory and returns the full path.
    /// </summary>
    public static string Save(byte[] png, string directory)
    {
        Directory.CreateDirectory(directory);

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"Screenshot_{stamp}.png");
        var index = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"Screenshot_{stamp}_{index.ToString(CultureInfo.InvariantCulture)}.png");
            index++;
        }

        File.WriteAllBytes(path, png);
        return path;
    }

    /// <summary>
    /// 按修改时间从新到旧枚举截图。
    /// Enumerates screenshots from newest to oldest by last write time.
    /// </summary>
    public static IReadOnlyList<RecentShot> Enumerate(string directory, int maximum)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            return Directory
                .EnumerateFiles(directory, "*.png")
                .Select(path => new RecentShot(path, File.GetLastWriteTime(path)))
                .OrderByDescending(shot => shot.LastWriteTime)
                .Take(Math.Max(0, maximum))
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }
}
