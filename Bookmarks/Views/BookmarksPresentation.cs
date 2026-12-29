using Bookmarks.Services;

namespace Bookmarks.Views;

/// <summary>纯展示数据模型。界面节点由 BookmarksView.awaui 统一生成。</summary>
internal sealed class BookmarkRowView
{
    public required BookmarkItem Item { get; init; }
    public string ItemId => Item.Id;
    public string MetaText { get; init; } = string.Empty;
    public string AliasBadgeText { get; init; } = string.Empty;
    public string SourceBadgeText { get; init; } = string.Empty;
    public string PinGlyph { get; init; } = string.Empty;
    public string PinAria { get; init; } = string.Empty;
}

internal sealed class SourceFilterRow
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required int Count { get; init; }
    public string? SnapshotSubtitle { get; init; }
    public bool Selected { get; init; }
    public string CountText => Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string RowClass => Selected ? "bm-source-row is-selected" : "bm-source-row";
}

internal sealed record BannerModel(
    BannerTone Tone,
    string Message,
    string? Detail = null,
    string? Warning = null,
    string? PrimaryText = null,
    string? SecondaryText = null,
    bool PrimaryEnabled = true,
    bool SecondaryEnabled = true,
    string Kind = "message")
{
    public bool ShowPrimary => !string.IsNullOrEmpty(PrimaryText);
    public bool ShowSecondary => !string.IsNullOrEmpty(SecondaryText);
    public bool ShowActions => ShowPrimary || ShowSecondary;
    public string FrameClass => Tone switch
    {
        BannerTone.Success => "bm-banner is-success",
        BannerTone.Warning => "bm-banner is-warning",
        BannerTone.Error => "bm-banner is-error",
        _ => "bm-banner",
    };
    public string MessageClass => Tone switch
    {
        BannerTone.Success => "bm-banner-message is-success",
        BannerTone.Warning => "bm-banner-message is-warning",
        BannerTone.Error => "bm-banner-message is-error",
        _ => "bm-banner-message",
    };
}

internal readonly record struct ListEntry(BookmarkRowView? Row = null)
{
    public bool IsForm => Row is null;
    public string Key => Row?.ItemId ?? "form";
}

internal enum BannerTone
{
    Info,
    Success,
    Warning,
    Error,
}
