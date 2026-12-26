using Avalonia.Controls;
using Avalonia.Media;
using Color.Services;

namespace Color.Views;

internal sealed partial class RecentColorButton : UserControl
{
    public RecentColorButton(string hex, RgbColor color, IBrush borderBrush, string tooltip)
    {
        Hex = hex;
        InitializeComponent();
        ButtonView.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
        ButtonView.BorderBrush = borderBrush;
        ToolTip.SetTip(ButtonView, tooltip);
    }

    public string Hex { get; }

    public Button Button => ButtonView;

    public event EventHandler<string>? Selected;

    private void OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Selected?.Invoke(this, Hex);
}

