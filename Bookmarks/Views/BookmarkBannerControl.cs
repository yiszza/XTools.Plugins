using Avalonia.Controls;
using Avalonia.Media;

namespace Bookmarks.Views;

internal sealed partial class BookmarkBannerControl : UserControl
{
    public BookmarkBannerControl(
        IBrush borderBrush,
        IBrush background,
        IBrush messageBrush,
        string message,
        string? primaryText = null,
        string? secondaryText = null,
        string? detail = null,
        string? warning = null,
        IBrush? warningBrush = null)
    {
        InitializeComponent();
        Frame.BorderBrush = borderBrush;
        Frame.Background = background;
        MessageText.Foreground = messageBrush;
        MessageText.Text = message;
        DetailText.Text = detail ?? string.Empty;
        DetailText.IsVisible = !string.IsNullOrEmpty(detail);
        WarningText.Text = warning ?? string.Empty;
        WarningText.IsVisible = !string.IsNullOrEmpty(warning);
        if (warningBrush is not null)
        {
            WarningText.Foreground = warningBrush;
        }

        PrimaryButtonView.IsVisible = !string.IsNullOrEmpty(primaryText);
        PrimaryButtonText.Text = primaryText ?? string.Empty;
        SecondaryButtonView.IsVisible = !string.IsNullOrEmpty(secondaryText);
        SecondaryButtonText.Text = secondaryText ?? string.Empty;
        ActionsPanel.IsVisible = PrimaryButtonView.IsVisible || SecondaryButtonView.IsVisible;
    }

    public TextBlock MessageTextControl => MessageText;
    public TextBlock DetailTextControl => DetailText;
    public TextBlock WarningTextControl => WarningText;
    public Button PrimaryButton => PrimaryButtonView;
    public Button SecondaryButton => SecondaryButtonView;

    public event EventHandler? PrimaryRequested;
    public event EventHandler? SecondaryRequested;

    private void OnPrimaryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => PrimaryRequested?.Invoke(this, EventArgs.Empty);
    private void OnSecondaryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SecondaryRequested?.Invoke(this, EventArgs.Empty);
}
