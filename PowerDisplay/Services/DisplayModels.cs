namespace PowerDisplay.Services;

/// <summary>
/// 亮度读写所走的 Dxva2 接口。每台显示器两个接口各探测一次，优先用高层接口，失败时自动换另一个并记住。
/// The Dxva2 path used for brightness reads and writes. Both paths are probed once per display; the
/// high-level one is preferred, and failures switch to the other path and remember the working one.
/// </summary>
internal enum BrightnessBackend
{
    /// <summary>GetMonitorBrightness / SetMonitorBrightness（Rusty Twinkle Tray 路线）。</summary>
    HighLevel,

    /// <summary>GetVCPFeatureAndVCPFeatureReply / SetVCPFeature 0x10（PowerDisplay 路线）。</summary>
    Vcp,
}

internal readonly record struct MonitorWriteResult(bool Success, string? Error)
{
    public static MonitorWriteResult Ok() => new(true, null);

    public static MonitorWriteResult Fail(string error) => new(false, error);
}
