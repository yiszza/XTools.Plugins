using AwAUI.Platform;
using XTools.Contracts;
using Screenshot.Localization;

namespace Screenshot.Views;

internal static class ImageSavePicker
{
    public static async Task<string?> PickAndSaveAsync(IScreenshotWindow owner, byte[] png)
    {
        var files = owner.Files;
        if (files is null || !files.IsSupported) return null;

        var result = await files.PickSaveFileAsync(new FilePickerOptions
        {
            Title = Strings.view_image_save_picker_save_screenshot.CurrentValue,
            SuggestedFileName = $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            DefaultExtension = "png",
            AllowMultiple = false,
            FileTypes =
            {
                new FilePickerFileType(Strings.view_image_save_picker_png_image.CurrentValue) { Patterns = { "*.png" } },
            },
        }, CancellationToken.None).ConfigureAwait(true);

        if (!result.IsOk || result.Value is null) return null;
        var target = result.Value;
        await using (var stream = await target.OpenWriteAsync().ConfigureAwait(true))
        {
            await stream.WriteAsync(png).ConfigureAwait(true);
        }
        return string.IsNullOrWhiteSpace(target.Path) ? target.Name : target.Path;
    }
}
