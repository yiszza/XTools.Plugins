namespace Screenshot.Services;

/// <summary>
/// 截图模式。
/// The capture mode.
/// </summary>
internal enum ShotMode
{
    /// <summary>
    /// 所有显示器拼接的整个桌面。
    /// The whole desktop, spanning all monitors.
    /// </summary>
    FullScreen,

    /// <summary>
    /// 单击选中的窗口或拖选的自定义区域。
    /// A selected window or a manually drawn region.
    /// </summary>
    Region,

    /// <summary>
    /// 框选区域后滚动内容并自动拼接的长截图。
    /// A long screenshot stitched while scrolling content inside a selected region.
    /// </summary>
    Long,
}
