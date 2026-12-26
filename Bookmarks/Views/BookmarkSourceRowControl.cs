using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;

namespace Bookmarks.Views;

internal sealed partial class BookmarkSourceRowControl : UserControl
{
    public BookmarkSourceRowControl(
        string title,
        int count,
        string? subtitle,
        bool selected,
        IBrush primaryText,
        IBrush accentSoft,
        IBrush tertiaryText,
        string? tooltip)
    {
        InitializeComponent();
        SelectionMark.IsVisible = selected;
        TitleText.Text = title;
        TitleText.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        TitleText.Foreground = primaryText;
        CountText.Text = count.ToString(CultureInfo.InvariantCulture);
        SubtitleText.Text = subtitle ?? string.Empty;
        SubtitleText.IsVisible = !string.IsNullOrEmpty(subtitle);
        SubtitleText.Foreground = tertiaryText;
        RowButton.Background = selected ? accentSoft : Brushes.Transparent;
        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTip.SetTip(RowButton, tooltip);
        }
    }

    public Button Button => RowButton;

    public event EventHandler? Clicked;

    private void OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Clicked?.Invoke(this, EventArgs.Empty);
}
