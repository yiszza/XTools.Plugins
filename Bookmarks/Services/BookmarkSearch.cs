using System.Security.Cryptography;
using System.Text;
using Bookmarks.Localization;

namespace Bookmarks.Services;

internal enum BookmarkMatchTier
{
    ExactAlias = 0,
    ExactTitle = 1,
    TitlePrefix = 2,
    TitleContains = 3,
    Host = 4,
    Other = 5,
}

internal sealed record BookmarkSearchResult(
    string ItemId,
    string ResultId,
    string Title,
    string Subtitle,
    string Url,
    string Domain,
    bool IsCustom);

/// <summary>
/// 纯函数搜索与排序：支持多词全部命中、相同规范 URL 合并（匹配候选中优先自建）、最多 12 条。
/// 不访问磁盘、网络或可变静态状态；响应取消令牌。
/// </summary>
internal static class BookmarkSearch
{
    public const int MaxResults = 12;

    private readonly record struct Candidate(
        BookmarkItem Item,
        BookmarkMatchTier Tier,
        string CanonicalUrl,
        string Host);

    public static IReadOnlyList<BookmarkSearchResult> Search(
        BookmarkSnapshot snapshot,
        FindQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        return query.Kind switch
        {
            FindQueryKind.Alias => SearchAlias(snapshot, query.ExactAlias, cancellationToken),
            FindQueryKind.Terms => SearchTerms(snapshot, query, cancellationToken),
            _ => Array.Empty<BookmarkSearchResult>(),
        };
    }

    public static string TargetVersion(BookmarkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(item.Id + "\n" + item.Url));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static string BuildResultId(BookmarkItem item) =>
        BuildResultId(item.Id, TargetVersion(item));

    public static string BuildResultId(string itemId, string targetVersion) =>
        itemId + "|" + targetVersion;

    public static bool TryParseResultId(string? resultId, out string itemId, out string targetVersion)
    {
        itemId = string.Empty;
        targetVersion = string.Empty;
        if (string.IsNullOrEmpty(resultId))
        {
            return false;
        }

        var separator = resultId.LastIndexOf('|');
        if (separator <= 0 || separator >= resultId.Length - 1)
        {
            return false;
        }

        var id = resultId[..separator];
        var version = resultId[(separator + 1)..];
        if (id.Length == 0 || version.Length != 16)
        {
            return false;
        }

        foreach (var ch in version)
        {
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
            {
                return false;
            }
        }

        itemId = id;
        targetVersion = version;
        return true;
    }

    private static IReadOnlyList<BookmarkSearchResult> SearchAlias(
        BookmarkSnapshot snapshot,
        string? exactAlias,
        CancellationToken cancellationToken)
    {
        var alias = exactAlias?.Trim() ?? string.Empty;
        if (alias.Length == 0)
        {
            return Array.Empty<BookmarkSearchResult>();
        }

        var candidates = new List<Candidate>();
        var items = snapshot.Items;
        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var item = items[i];
            if (!item.IsCustom || string.IsNullOrEmpty(item.Alias) ||
                !string.Equals(item.Alias, alias, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryCreateCandidate(item, BookmarkMatchTier.ExactAlias, out var candidate))
            {
                continue;
            }

            candidates.Add(candidate);
        }

        return Finish(candidates, snapshot, cancellationToken);
    }

    private static IReadOnlyList<BookmarkSearchResult> SearchTerms(
        BookmarkSnapshot snapshot,
        FindQuery query,
        CancellationToken cancellationToken)
    {
        var candidates = new List<Candidate>();
        var items = snapshot.Items;

        if (query.Terms.Length == 0)
        {
            // 空查询只列置顶和最近使用，共用同档排序规则。
            for (var i = 0; i < items.Count; i++)
            {
                if ((i & 127) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var item = items[i];
                if (!item.Pinned && !item.LastOpenedUtc.HasValue)
                {
                    continue;
                }

                if (TryCreateCandidate(item, BookmarkMatchTier.ExactAlias, out var candidate))
                {
                    candidates.Add(candidate);
                }
            }

            return Finish(candidates, snapshot, cancellationToken);
        }

        var terms = query.Terms;
        var joined = query.JoinedQuery;
        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var item = items[i];
            if (!TryCreateCandidate(item, BookmarkMatchTier.Other, out var candidate))
            {
                continue;
            }

            var host = candidate.Host;
            var allMatched = true;
            foreach (var term in terms)
            {
                if (!MatchesTerm(item, host, term))
                {
                    allMatched = false;
                    break;
                }
            }

            if (!allMatched)
            {
                continue;
            }

            var tier = Classify(item, host, joined);
            candidates.Add(candidate with { Tier = tier });
        }

        return Finish(candidates, snapshot, cancellationToken);
    }

    private static bool TryCreateCandidate(BookmarkItem item, BookmarkMatchTier tier, out Candidate candidate)
    {
        if (!UrlPolicy.TryValidateUrl(item.Url, out var parts, out _))
        {
            candidate = default;
            return false;
        }

        candidate = new Candidate(item, tier, parts.CanonicalUrl, parts.Host);
        return true;
    }

    private static bool MatchesTerm(BookmarkItem item, string host, string term) =>
        (!string.IsNullOrEmpty(item.Alias) && item.Alias.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        item.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        host.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        item.Url.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        item.Folder.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static BookmarkMatchTier Classify(BookmarkItem item, string host, string joined)
    {
        if (!string.IsNullOrEmpty(item.Alias) &&
            string.Equals(item.Alias, joined, StringComparison.OrdinalIgnoreCase))
        {
            return BookmarkMatchTier.ExactAlias;
        }

        if (string.Equals(item.Title, joined, StringComparison.OrdinalIgnoreCase))
        {
            return BookmarkMatchTier.ExactTitle;
        }

        if (item.Title.StartsWith(joined, StringComparison.OrdinalIgnoreCase))
        {
            return BookmarkMatchTier.TitlePrefix;
        }

        if (item.Title.Contains(joined, StringComparison.OrdinalIgnoreCase))
        {
            return BookmarkMatchTier.TitleContains;
        }

        if (host.Contains(joined, StringComparison.OrdinalIgnoreCase))
        {
            return BookmarkMatchTier.Host;
        }

        return BookmarkMatchTier.Other;
    }

    private static IReadOnlyList<BookmarkSearchResult> Finish(
        List<Candidate> candidates,
        BookmarkSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (candidates.Count == 0)
        {
            return Array.Empty<BookmarkSearchResult>();
        }

        candidates.Sort(CompareCandidates);

        // 相同规范 URL 合并：匹配候选中优先自建；若都是自建或都是导入，保留排序更高的一条。
        var groups = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (!groups.TryGetValue(candidate.CanonicalUrl, out var existing))
            {
                groups[candidate.CanonicalUrl] = candidate;
            }
            else if (!existing.Item.IsCustom && candidate.Item.IsCustom)
            {
                groups[candidate.CanonicalUrl] = candidate;
            }
        }

        var representatives = new List<Candidate>(groups.Count);
        foreach (var candidate in groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            representatives.Add(candidate);
        }

        representatives.Sort(CompareCandidates);

        var results = new List<BookmarkSearchResult>(
            Math.Min(MaxResults, representatives.Count));
        foreach (var candidate in representatives)
        {
            if (results.Count >= MaxResults)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var item = candidate.Item;
            results.Add(new BookmarkSearchResult(
                item.Id,
                BuildResultId(item),
                item.Title,
                BuildSubtitle(item, candidate.Host, snapshot),
                item.Url,
                candidate.Host,
                item.IsCustom));
        }

        return results.AsReadOnly();
    }

    private static int CompareCandidates(Candidate left, Candidate right)
    {
        var comparison = left.Tier.CompareTo(right.Tier);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = right.Item.Pinned.CompareTo(left.Item.Pinned);
        if (comparison != 0)
        {
            return comparison;
        }

        var rightTime = right.Item.LastOpenedUtc ?? DateTimeOffset.MinValue;
        var leftTime = left.Item.LastOpenedUtc ?? DateTimeOffset.MinValue;
        comparison = rightTime.CompareTo(leftTime);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = StringComparer.OrdinalIgnoreCase.Compare(left.Item.Title, right.Item.Title);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = StringComparer.Ordinal.Compare(left.Item.Id, right.Item.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        return StringComparer.Ordinal.Compare(left.CanonicalUrl, right.CanonicalUrl);
    }

    private static string BuildSubtitle(BookmarkItem item, string host, BookmarkSnapshot snapshot)
    {
        var parts = new List<string>(4);
        if (!string.IsNullOrEmpty(host))
        {
            parts.Add(host);
        }

        if (item.IsCustom)
        {
            parts.Add(Strings.bookmarks_bookmark_search_009.CurrentValue);
        }
        else
        {
            var source = snapshot.FindSource(item.SourceId);
            parts.Add(source is null ? Strings.bookmarks_bookmark_search_008.CurrentValue : source.Browser + " · " + source.Profile);
        }

        if (!string.IsNullOrEmpty(item.Alias))
        {
            parts.Add(Strings.bookmarks_bookmark_search_007.CurrentValue + item.Alias);
        }

        if (!string.IsNullOrEmpty(item.Folder))
        {
            parts.Add(Strings.bookmarks_bookmark_search_006.CurrentValue + item.Folder);
        }

        return string.Join(" · ", parts);
    }
}
