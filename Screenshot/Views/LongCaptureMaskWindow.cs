using Avalonia.Controls;

namespace Screenshot.Views;

/// <summary>长截图选区外的一条半透明遮罩窗口；窗口骨架由 XAML 定义。</summary>
internal sealed partial class LongCaptureMaskWindow : Window
{
    public LongCaptureMaskWindow()
    {
        InitializeComponent();
    }

    public Border Frame => FrameBorder;
}
