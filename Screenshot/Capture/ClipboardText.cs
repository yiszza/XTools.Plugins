using System.Runtime.InteropServices;
using System.Text;

namespace Screenshot.Capture;

/// <summary>
/// 文本剪贴板写入与 Ctrl+V 粘贴模拟，供截图识别结果窗口的“复制文本 / 粘贴到当前窗口”使用。
/// Text clipboard writing and Ctrl+V simulation for the OCR result window's copy/paste actions.
/// </summary>
internal static class ClipboardText
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int MaxAttempts = 12;
    private const int RetryDelayMilliseconds = 25;

    /// <summary>
    /// 把文本写入剪贴板；剪贴板被其他程序短暂占用时会重试。
    /// Writes text to the clipboard, retrying briefly while another program holds it open.
    /// </summary>
    /// <param name="text">
    /// 要写入的文本。
    /// The text to write.
    /// </param>
    /// <param name="owner">发起复制的窗口句柄。</param>
    /// <returns>
    /// 写入成功时为 <see langword="true"/>。
    /// <see langword="true"/> when the text was written.
    /// </returns>
    public static bool TrySet(string text, nint owner = 0)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (!OpenClipboard(owner))
            {
                Thread.Sleep(RetryDelayMilliseconds);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                {
                    continue;
                }

                var bytes = Encoding.Unicode.GetBytes(text + '\0');
                var handle = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)bytes.Length);
                if (handle == IntPtr.Zero)
                {
                    return false;
                }

                var destination = GlobalLock(handle);
                if (destination == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }

                try
                {
                    Marshal.Copy(bytes, 0, destination, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(handle);
                }

                if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    /// <summary>
    /// 向当前前台窗口发送 Ctrl+V。
    /// Sends Ctrl+V to the current foreground window.
    /// </summary>
    public static void SendPasteShortcut()
    {
        const byte VkControl = 0x11;
        const byte VkV = 0x56;
        const uint KeyUp = 0x0002;
        keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        keybd_event(VkV, 0, 0, UIntPtr.Zero);
        keybd_event(VkV, 0, KeyUp, UIntPtr.Zero);
        keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
