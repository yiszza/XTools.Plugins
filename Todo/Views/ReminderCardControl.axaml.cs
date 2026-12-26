using Avalonia.Controls;

namespace Todo.Views;

/// <summary>提醒窗口中的单张卡片；视觉结构由 XAML 定义，按钮事件由 <see cref="ReminderWindow"/> 绑定。</summary>
internal partial class ReminderCardControl : UserControl
{
    public ReminderCardControl()
    {
        InitializeComponent();
    }

    internal Border CardBorderControl => CardBorder;

    internal TextBlock TitleTextControl => TitleText;

    internal TextBlock DueTextControl => DueText;

    internal TextBlock ErrorTextControl => ErrorText;

    internal Button CompleteButtonControl => CompleteButton;

    internal Button SnoozeButtonControl => SnoozeButton;

    internal Button DismissButtonControl => DismissButton;
}
