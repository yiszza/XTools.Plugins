namespace Bookmarks.Services;

internal enum FindQueryKind
{
    None,
    Terms,
    Alias,
}

internal sealed record FindQuery(FindQueryKind Kind, string[] Terms, string JoinedQuery, string? ExactAlias)
{
    public static FindQuery None { get; } = new(FindQueryKind.None, [], string.Empty, null);
}

internal sealed record ManageCommand(bool IsMatch, bool OpenAddForm, string UrlPrefill)
{
    public static ManageCommand NoMatch { get; } = new(false, false, string.Empty);
}

/// <summary>
/// 命令输入前缀解析：仅前缀完整且与参数以空白分隔时生效；英文忽略大小写。
/// 直接输入有效网址时打开预填表单，仍需手动保存。
/// </summary>
internal static class BookmarkInputParser
{
    private static readonly string[] FindSearchPrefixes =
    [
        "bookmarks", "bookmark", "find", "bm", "书签",
    ];

    private static readonly string[] ManagePrefixes =
    [
        "bookmark manager", "bookmarks manager", "manage", "websites", "shortcuts", "bmgr",
        "网址管理", "书签管理", "收藏网址",
    ];

    private static bool TryStripPrefix(string text, string prefix, out string args)
    {
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (text.Length == prefix.Length || char.IsWhiteSpace(text[prefix.Length])))
        {
            args = text.Length == prefix.Length ? string.Empty : text[prefix.Length..].Trim();
            return true;
        }

        args = string.Empty;
        return false;
    }

    private static bool HasAnyPrefix(string text, IEnumerable<string> prefixes) =>
        prefixes.Any(prefix => TryStripPrefix(text, prefix, out _));

    public static bool IsFindCommand(string text) =>
        HasAnyPrefix(text, FindSearchPrefixes) || HasAnyPrefix(text, ["go"]);

    private static bool IsBookmarkUrl(string text) =>
        text.Length <= 8192
        && (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        && !text.Any(char.IsWhiteSpace) && UrlPolicy.TryValidateUrl(text, out _, out _);

    public static bool IsManageCommand(string text) =>
        HasAnyPrefix(text, ManagePrefixes) || IsBookmarkUrl(text);

    public static FindQuery ParseFind(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return FindQuery.None;
        }

        var text = raw.Trim();
        if (TryStripPrefix(text, "go", out var alias))
        {
            return alias.Length == 0
                ? FindQuery.None
                : new FindQuery(FindQueryKind.Alias, [alias], alias, alias);
        }

        foreach (var prefix in FindSearchPrefixes)
        {
            if (!TryStripPrefix(text, prefix, out var args))
            {
                continue;
            }

            var terms = args.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return new FindQuery(FindQueryKind.Terms, terms, string.Join(" ", terms), null);
        }

        return FindQuery.None;
    }

    public static ManageCommand ParseManage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ManageCommand.NoMatch;
        }

        var text = raw.Trim();
        if (string.Equals(text, "bmgr", StringComparison.OrdinalIgnoreCase))
        {
            return new ManageCommand(true, false, string.Empty);
        }

        foreach (var prefix in ManagePrefixes)
        {
            if (!TryStripPrefix(text, prefix, out var args))
            {
                continue;
            }

            return prefix is "收藏网址" or "manage" or "bookmark manager" or "bookmarks manager"
                ? new ManageCommand(true, true, args)
                : new ManageCommand(true, false, string.Empty);
        }

        return IsBookmarkUrl(text) ? new ManageCommand(true, true, text) : ManageCommand.NoMatch;
    }
}
