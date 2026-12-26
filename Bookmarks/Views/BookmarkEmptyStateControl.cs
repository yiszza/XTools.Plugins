using Avalonia.Controls;

namespace Bookmarks.Views;

internal sealed partial class BookmarkEmptyStateControl : UserControl
{
    public BookmarkEmptyStateControl(string title, string message, string pathHint)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        HintText.Text = pathHint;
        ToolTip.SetTip(PickButtonView, pathHint);
    }

    public TextBlock MessageTextControl => MessageText;
    public Button AddButton => AddButtonView;
    public Button PickButton => PickButtonView;

    public event EventHandler? AddRequested;
    public event EventHandler? PickRequested;

    private void OnAddClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);
    private void OnPickClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => PickRequested?.Invoke(this, EventArgs.Empty);
}
