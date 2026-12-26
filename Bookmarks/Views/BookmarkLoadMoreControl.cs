using Avalonia.Controls;

namespace Bookmarks.Views;

internal sealed partial class BookmarkLoadMoreControl : UserControl
{
    public BookmarkLoadMoreControl(string info, string buttonText, bool enabled)
    {
        InitializeComponent();
        InfoText.Text = info;
        MoreButtonView.Content = buttonText;
        MoreButtonView.IsEnabled = enabled;
    }

    public Button MoreButton => MoreButtonView;

    public event EventHandler? Clicked;

    private void OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Clicked?.Invoke(this, EventArgs.Empty);
}
