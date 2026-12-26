using Avalonia.Controls;
using Avalonia.Media;
using Bookmarks.Localization;

namespace Bookmarks.Views;

internal sealed partial class BookmarkFormPanelControl : UserControl
{
    public BookmarkFormPanelControl(
        BookmarkFormMode mode,
        string heading,
        string hint,
        string title,
        string url,
        string alias,
        string folder,
        bool pinned,
        string? error,
        bool busy,
        bool confirmDelete,
        IBrush accent,
        IBrush wellBorder)
    {
        InitializeComponent();
        var isEdit = mode == BookmarkFormMode.Edit;
        Frame.BorderBrush = isEdit ? accent : wellBorder;
        HeadingText.Text = heading;
        HintText.Text = hint;
        TitleBoxView.Text = title;
        UrlBoxView.Text = url;
        AliasBoxView.Text = alias;
        FolderBoxView.Text = folder;
        PinnedCheckView.IsChecked = pinned;
        PinnedCheckView.IsEnabled = !busy;
        ErrorTextView.Text = error ?? string.Empty;
        ErrorTextView.IsVisible = !string.IsNullOrEmpty(error);

        var confirming = confirmDelete && isEdit;
        ConfirmDeleteButtonView.IsVisible = confirming;
        DeleteCancelButtonView.IsVisible = confirming;
        DeleteWarningText.IsVisible = confirming;
        SaveButtonView.IsVisible = !confirming;
        CancelButtonView.IsVisible = !confirming;
        DeleteButtonView.IsVisible = !confirming && isEdit;
        CopyButtonView.IsVisible = !confirming;
        OpenButtonView.IsVisible = !confirming;

        SaveButtonView.IsEnabled = !busy;
        DeleteButtonView.IsEnabled = !busy;
        ConfirmDeleteButtonView.IsEnabled = !busy;
        DeleteCancelButtonView.IsEnabled = !busy;
        CopyButtonView.IsEnabled = !busy;
        OpenButtonView.IsEnabled = !busy;
    }

    public TextBox TitleBox => TitleBoxView;
    public TextBox UrlBox => UrlBoxView;
    public TextBox AliasBox => AliasBoxView;
    public TextBox FolderBox => FolderBoxView;
    public CheckBox PinnedCheck => PinnedCheckView;
    public TextBlock ErrorText => ErrorTextView;
    public Button SaveButton => SaveButtonView;
    public Button CancelButton => CancelButtonView;
    public Button DeleteButton => DeleteButtonView;
    public Button ConfirmDeleteButton => ConfirmDeleteButtonView;
    public Button DeleteCancelButton => DeleteCancelButtonView;
    public Button CopyButton => CopyButtonView;
    public Button OpenButton => OpenButtonView;

    public event EventHandler? SaveRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? DeleteRequested;
    public event EventHandler? ConfirmDeleteRequested;
    public event EventHandler? DeleteCancelRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? OpenRequested;

    private void OnSaveClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void OnCancelClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
    private void OnDeleteClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => DeleteRequested?.Invoke(this, EventArgs.Empty);
    private void OnConfirmDeleteClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ConfirmDeleteRequested?.Invoke(this, EventArgs.Empty);
    private void OnDeleteCancelClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => DeleteCancelRequested?.Invoke(this, EventArgs.Empty);
    private void OnCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);
}
