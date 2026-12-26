using Screenshot.Localization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Screenshot.Views;

/// <summary>
/// 弹出保存对话框让用户选择路径并写入 PNG；取消时返回 null。
/// Opens a save dialog so the user chooses the path and writes the PNG; returns null when cancelled.
/// </summary>
internal static class ImageSavePicker
{
    public static async Task<string?> PickAndSaveAsync(Window owner, byte[] png)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.view_image_save_picker_save_screenshot.CurrentValue,
            SuggestedFileName = $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            DefaultExtension = "png",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(Strings.view_image_save_picker_png_image.CurrentValue) { Patterns = ["*.png"] },
            ],
        });

        if (file is null)
        {
            return null;
        }

        await using (var stream = await file.OpenWriteAsync())
        {
            await stream.WriteAsync(png);
        }

        return file.TryGetLocalPath() ?? file.Name;
    }
}
