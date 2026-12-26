using XTools.Contracts;
using Bookmarks.Localization;

namespace Bookmarks.Services;

/// <summary>
/// 共享激活逻辑：按结果 ID 内的条目 ID 与目标版本重查当前快照，URL 变化或条目消失时拒绝打开；
/// 有效时尽力更新使用时间（失败不阻止打开），返回宿主 CommandAction.OpenUrl。
/// </summary>
internal static class BookmarkActivator
{
    public static string StaleMessage =>
        Strings.bookmarks_bookmark_activator_005.CurrentValue;

    public static async Task<CommandAction> ActivateAsync(
        BookmarkStore store,
        string? resultId,
        CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        cancellationToken.ThrowIfCancellationRequested();

        if (!BookmarkSearch.TryParseResultId(resultId, out var itemId, out var targetVersion))
        {
            return new CommandAction.KeepOpen(StaleMessage);
        }

        var snapshot = store.Current;
        if (!snapshot.TryGetItem(itemId, out var item) ||
            !string.Equals(BookmarkSearch.TargetVersion(item), targetVersion, StringComparison.Ordinal))
        {
            return new CommandAction.KeepOpen(StaleMessage);
        }

        if (!UrlPolicy.TryValidateUrl(item.Url, out var parts, out _))
        {
            return new CommandAction.KeepOpen(Strings.bookmarks_bookmark_activator_004.CurrentValue);
        }

        await store.TouchLastOpenedSoftAsync(item.Id, now, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new CommandAction.OpenUrl(parts.Url);
    }
}
