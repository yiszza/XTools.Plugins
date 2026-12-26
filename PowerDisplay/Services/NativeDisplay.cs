using System.Runtime.InteropServices;

namespace PowerDisplay.Services;

/// <summary>
/// 显示器枚举与 DDC/CI 的原生互操作声明（user32 / dxva2）。
/// Native interop for display enumeration and DDC/CI (user32 / dxva2).
/// </summary>
internal static unsafe class NativeDisplay
{
    internal const uint QdcOnlyActivePaths = 0x00000002;
    internal const uint DeviceInfoGetSourceName = 1;
    internal const uint DeviceInfoGetTargetName = 2;
    internal const int ErrorInsufficientBuffer = 122;

    /// <summary>VCP 0x10：MCCS 亮度代码。</summary>
    internal const byte VcpBrightness = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public Rational RefreshRate;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathInfo
    {
        public PathSourceInfo SourceInfo;
        public PathTargetInfo TargetInfo;
        public uint Flags;
    }

    /// <summary>DISPLAYCONFIG_MODE_INFO：查询只用到它的占位大小（64 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ModeInfo
    {
        public uint InfoType;
        public uint Id;
        public Luid AdapterId;
        public fixed byte Padding[48];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceDeviceName
    {
        public DeviceInfoHeader Header;
        public fixed char ViewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        public fixed char MonitorFriendlyDeviceName[64];
        public fixed char MonitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfoEx
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        public fixed char DeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PhysicalMonitor
    {
        public IntPtr Handle;
        public fixed char Description[128];
    }

    internal delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr clip, IntPtr data);

    [DllImport("user32.dll")]
    internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    internal static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        PathInfo* paths,
        ref uint modeCount,
        ModeInfo* modes,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetSourceDeviceName(SourceDeviceName* deviceName);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetTargetDeviceName(TargetDeviceName* deviceName);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    internal static extern bool GetMonitorInfo(IntPtr hMonitor, MonitorInfoEx* info);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, PhysicalMonitor* monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool DestroyPhysicalMonitor(IntPtr hPhysicalMonitor);

    // Rusty Twinkle Tray 路线：Dxva2 高层亮度接口，不依赖显示器能力串。
    // The Rusty Twinkle Tray path: Dxva2's high-level brightness API, independent of the capability string.
    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetMonitorBrightness(
        IntPtr hPhysicalMonitor,
        out uint minimumBrightness,
        out uint currentBrightness,
        out uint maximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool SetMonitorBrightness(IntPtr hPhysicalMonitor, uint newBrightness);

    /// <summary>请显示器把当前设置写入非易失存储；失败无害，仅尽力而为。</summary>
    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool SaveCurrentMonitorSettings(IntPtr hPhysicalMonitor);

    // PowerDisplay 路线：直接读写 VCP 0x10 的底层接口，作为高层接口失败时的回退。
    // The PowerDisplay path: raw VCP 0x10 access, used as the fallback when the high-level API fails.
    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool GetVCPFeatureAndVCPFeatureReply(
        IntPtr hPhysicalMonitor,
        byte vcpCode,
        IntPtr vcpType,
        out uint currentValue,
        out uint maximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    internal static extern bool SetVCPFeature(IntPtr hPhysicalMonitor, byte vcpCode, uint newValue);

    /// <summary>读取以 NUL 结尾的固定宽度字符缓冲区。</summary>
    internal static string ReadFixedString(char* buffer, int capacity)
    {
        var length = 0;
        while (length < capacity && buffer[length] != '\0')
        {
            length++;
        }

        return length == 0 ? string.Empty : new string(buffer, 0, length);
    }
}
