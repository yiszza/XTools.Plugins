using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bookmarks.Localization;
using Bookmarks.Services;

namespace Bookmarks.Views;

internal sealed partial class BookmarkItemRowControl : UserControl
{
    public BookmarkItemRowControl(BookmarkItem item, string sourceLabel, bool enabled)
    {
        InitializeComponent();
        TitleText.Text = item.Title;
        UrlText.Text = item.Url;
        ToolTip.SetTip(TitleText, item.Title);
        ToolTip.SetTip(UrlText, item.Url);

        PinnedBadgeView.IsVisible = item.Pinned;
        AliasBadgeView.IsVisible = !string.IsNullOrEmpty(item.Alias);
        AliasBadgeText.Text = Strings.bookmarks_bookmarks_layout_150.CurrentValue + item.Alias;
        SourceBadgeView.IsVisible = !item.IsCustom;
        SourceBadgeText.Text = Strings.bookmarks_bookmarks_layout_149.CurrentValue + sourceLabel;

        var folder = Strings.bookmarks_bookmarks_layout_144.CurrentValue
            + (string.IsNullOrEmpty(item.Folder) ? "—" : item.Folder);
        MetaText.Text = string.IsNullOrEmpty(item.Alias)
            ? folder + " · " + (item.IsCustom
                ? Strings.bookmarks_bookmarks_layout_146.CurrentValue
                : Strings.bookmarks_bookmarks_layout_147.CurrentValue)
            : folder;
        ToolTip.SetTip(MetaText, MetaText.Text);

        EditButtonView.IsVisible = item.IsCustom;
        PinButtonView.IsVisible = item.IsCustom;
        SaveAsCopyButtonView.IsVisible = !item.IsCustom;
        if (item.IsCustom)
        {
            var pinName = item.Pinned ? Strings.bookmarks_bookmarks_layout_142.CurrentValue : Strings.bookmarks_bookmarks_layout_141.CurrentValue;
            PinButtonView.Content = item.Pinned ? "\uE77A" : "\uE718";
            ToolTip.SetTip(PinButtonView, pinName);
            AutomationProperties.SetName(PinButtonView, pinName);
        }

        EditButtonView.IsEnabled = enabled;
        PinButtonView.IsEnabled = enabled;
        SaveAsCopyButtonView.IsEnabled = enabled;
        CopyButtonView.IsEnabled = enabled;
        OpenButtonView.IsEnabled = enabled;
    }

    public Border Container => ContainerView;

    public Button EditButton => EditButtonView;

    public Button PinButton => PinButtonView;

    public Button SaveAsCopyButton => SaveAsCopyButtonView;

    public Button CopyButton => CopyButtonView;

    public Button OpenButton => OpenButtonView;

    public event EventHandler? EditRequested;
    public event EventHandler? PinRequested;
    public event EventHandler? SaveAsCopyRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? OpenRequested;

    private void OnEditClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => EditRequested?.Invoke(this, EventArgs.Empty);
    private void OnPinClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => PinRequested?.Invoke(this, EventArgs.Empty);
    private void OnSaveAsCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SaveAsCopyRequested?.Invoke(this, EventArgs.Empty);
    private void OnCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);
}
