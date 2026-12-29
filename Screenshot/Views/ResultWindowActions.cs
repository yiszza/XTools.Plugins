using Screenshot.Capture;
using Screenshot.Localization;
using XTools.Contracts;

namespace Screenshot.Views;

internal static class ResultWindowActions
{
    public static void Complete(IScreenshotWindow window, Action<string> warn, CommandAction action)
    {
        if (action is CommandAction.KeepOpen { Toast: { } message })
        {
            if (!string.IsNullOrWhiteSpace(message)) warn(message);
            return;
        }

        var text = action switch
        {
            CommandAction.CopyText copy => copy.Text,
            CommandAction.PasteText paste => paste.Text,
            _ => null,
        };
        if (text is not null && !ClipboardText.TrySet(text, window.NativeWindow.TryGetPlatformHandle()?.Handle ?? 0))
        {
            warn(Strings.view_ocr_result_window_clipboard_write_failed_try_again.CurrentValue);
            return;
        }

        window.Close();
        if (action is CommandAction.PasteText) _ = PasteToForegroundAsync();
    }

    private static async Task PasteToForegroundAsync()
    {
        await Task.Delay(120).ConfigureAwait(false);
        ClipboardText.SendPasteShortcut();
    }
}
