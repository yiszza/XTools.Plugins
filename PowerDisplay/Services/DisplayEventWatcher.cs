using System.Runtime.InteropServices;
using XTools.Contracts;
using PowerDisplay.Localization;

namespace PowerDisplay.Services;

internal enum DisplayEventKind
{
    /// <summary>显示拓扑或分辨率变化（WM_DISPLAYCHANGE）。</summary>
    DisplayChanged,

    /// <summary>系统从睡眠恢复。</summary>
    Resume,

    /// <summary>会话显示状态变为开启（显示器重新点亮）。</summary>
    DisplayTurnedOn,
}

/// <summary>
/// 系统显示事件监听：在独立线程上创建一个从不显示的顶层窗口，接收 WM_DISPLAYCHANGE 与 WM_POWERBROADCAST
/// （含 GUID_SESSION_DISPLAY_STATUS 电源设置通知），用于在显示器唤醒 / 切换后刷新列表并恢复上次亮度。
/// Rusty Twinkle Tray 与 PowerDisplay 都依赖这类事件来在显示器"忘记"亮度后重新写入。
/// Listens for display and power broadcasts on a dedicated thread with a never-shown top-level window:
/// WM_DISPLAYCHANGE and WM_POWERBROADCAST (including the GUID_SESSION_DISPLAY_STATUS notification),
/// so the list can be refreshed and saved brightness restored after wake / topology changes.
/// </summary>
internal sealed unsafe class DisplayEventWatcher : IDisposable
{
    private const uint WmQuit = 0x0012;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint PbtApmResumeSuspend = 0x0007;
    private const uint PbtApmResumeAutomatic = 0x0012;
    private const uint PbtPowerSettingChange = 0x8013;
    private const uint DeviceNotifyWindowHandle = 0;
    private const string ClassName = "XToolsPowerDisplayEventWindow";

    // GUID_SESSION_DISPLAY_STATUS: 0 = off, 1 = on, 2 = dimmed.
    private static readonly Guid SessionDisplayStatus = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");

    private readonly IPluginLogger _log;
    private readonly Action<DisplayEventKind> _onEvent;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly WndProcDelegate _wndProc;

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hwnd;
    private IntPtr _powerNotify;
    private bool _skipFirstDisplayStatus = true;
    private volatile bool _disposed;

    internal DisplayEventWatcher(IPluginLogger log, Action<DisplayEventKind> onEvent)
    {
        _log = log;
        _onEvent = onEvent;
        _wndProc = WndProc;
    }

    /// <summary>启动监听线程并等待窗口创建完成（通常几毫秒）。</summary>
    public void Start()
    {
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "PowerDisplay.EventWatcher",
        };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(2)))
        {
            throw new InvalidOperationException(Strings.watcher_start_timeout.CurrentValue);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        _thread?.Join(TimeSpan.FromSeconds(1.5));
    }

    private void ThreadMain()
    {
        var instance = GetModuleHandleW(null);
        var classPtr = IntPtr.Zero;
        string? registeredClass = null;
        try
        {
            _threadId = GetCurrentThreadId();
            classPtr = Marshal.StringToHGlobalUni(ClassName);
            var windowClass = new WndClassEx
            {
                Size = (uint)sizeof(WndClassEx),
                WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                Instance = instance,
                ClassName = classPtr,
            };

            if (RegisterClassExW(ref windowClass) == 0)
            {
                _log.Warn($"注册显示事件窗口类失败（错误 {Marshal.GetLastWin32Error()}），将无法自动感知显示器唤醒。");
                return;
            }

            registeredClass = ClassName;

            // 顶层（不可见）窗口：WM_DISPLAYCHANGE 与 WM_POWERBROADCAST 只会广播给顶层窗口。
            // Top-level (never shown) window: WM_DISPLAYCHANGE and WM_POWERBROADCAST are only broadcast to top-level windows.
            _hwnd = CreateWindowExW(
                0,
                ClassName,
                "PowerDisplay.EventWindow",
                0,
                0,
                0,
                0,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                instance,
                IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                _log.Warn($"创建显示事件窗口失败（错误 {Marshal.GetLastWin32Error()}），将无法自动感知显示器唤醒。");
                return;
            }

            var guid = SessionDisplayStatus;
            _powerNotify = RegisterPowerSettingNotification(_hwnd, ref guid, DeviceNotifyWindowHandle);

            _ready.Set();

            while (GetMessageW(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"显示事件监听初始化失败：{ex.Message}");
        }
        finally
        {
            _ready.Set();
            if (_powerNotify != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotify);
                _powerNotify = IntPtr.Zero;
            }

            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }

            if (registeredClass is not null)
            {
                UnregisterClassW(registeredClass, instance);
            }

            if (classPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(classPtr);
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmDisplayChange:
                Raise(DisplayEventKind.DisplayChanged);
                break;

            case WmPowerBroadcast:
                var code = unchecked((uint)wParam.ToInt64());
                if (code is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                {
                    Raise(DisplayEventKind.Resume);
                }
                else if (code == PbtPowerSettingChange && lParam != IntPtr.Zero)
                {
                    // POWERBROADCAST_SETTING { GUID PowerSetting; DWORD DataLength; BYTE Data[]; }
                    var setting = Marshal.PtrToStructure<Guid>(lParam);
                    if (setting == SessionDisplayStatus)
                    {
                        if (_skipFirstDisplayStatus)
                        {
                            // 注册通知后系统会立即回报一次当前状态，忽略这次以免启动时白白刷新一遍。
                            // The system reports the current state right after registration; skip it to avoid a startup refresh.
                            _skipFirstDisplayStatus = false;
                        }
                        else if (Marshal.ReadByte(lParam, 20) == 1)
                        {
                            Raise(DisplayEventKind.DisplayTurnedOn);
                        }
                    }
                }

                break;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void Raise(DisplayEventKind kind)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _onEvent(kind);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"处理显示事件失败：{ex.Message}");
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public IntPtr MenuName;
        public IntPtr ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref Msg message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out Msg message, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessageW(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSettingGuid, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
}
