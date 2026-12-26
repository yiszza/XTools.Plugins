using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Screenshot.Views;

/// <summary>文字标注输入对话框；控件结构定义在 XAML，代码后置只处理确认与取消。</summary>
internal sealed partial class TextInputWindow : Window
{
    public TextInputWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        KeyDown += OnKeyDown;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        InputBox.Focus();
        InputBox.SelectAll();
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Finish(InputBox.Text);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Finish(null);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Finish(InputBox.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Finish(null);
        }
    }

    private void Finish(string? text)
    {
        Close(string.IsNullOrWhiteSpace(text) ? null : text.Trim());
    }
}
