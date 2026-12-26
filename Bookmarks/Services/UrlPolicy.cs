using System.Globalization;
using System.Text.RegularExpressions;
using Bookmarks.Localization;

namespace Bookmarks.Services;

/// <summary>校验通过的网址信息：保存用原文（去首尾空白），规范键用于合并比较。</summary>
internal sealed record UrlParts(string Url, string CanonicalUrl, string Host, string Domain);

/// <summary>自建快捷网址表单校验后的规范化值。</summary>
internal sealed record CustomBookmarkValues(string Title, string Url, string CanonicalUrl, string Host, string? Alias, string Folder, bool Pinned);

/// <summary>自建快捷网址校验结果，按字段给出用户可操作的短提示。</summary>
internal sealed record CustomBookmarkValidation(
    bool IsValid,
    CustomBookmarkValues? Values,
    string? TitleError,
    string? UrlError,
    string? AliasError)
{
    public string? FirstError => TitleError ?? UrlError ?? AliasError;
}

/// <summary>
/// 网址与字段统一校验：保存、导入、激活都走这里。只接受 Uri.TryCreate 成功的 HTTP/HTTPS 绝对地址，
/// 要求主机非空，拒绝用户信息、反斜杠、控制字符及其他协议；保存原文以保留路径、查询、片段大小写。
/// </summary>
internal static class UrlPolicy
{
    public const int MaxTitleLength = 120;
    public const int MaxAliasLength = 32;

    private static readonly Regex AliasPattern = new(
        "^[a-zA-Z0-9_-]{1,32}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool TryValidateUrl(string? raw, out UrlParts parts, out string error)
    {
        parts = default!;
        var text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            error = Strings.bookmarks_url_policy_080.CurrentValue;
            return false;
        }

        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                error = Strings.bookmarks_url_policy_079.CurrentValue;
                return false;
            }
        }

        if (text.Contains('\\'))
        {
            error = Strings.bookmarks_url_policy_078.CurrentValue;
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            error = Strings.bookmarks_url_policy_077.CurrentValue;
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = Strings.bookmarks_url_policy_076.CurrentValue;
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = Strings.bookmarks_url_policy_075.CurrentValue;
            return false;
        }

        // Uri.UserInfo 在 authority 为空用户信息（例如 https://@example.com）时可能为空，这里直接检查 authority。
        if (AuthorityContainsAt(text))
        {
            error = Strings.bookmarks_url_policy_074.CurrentValue;
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || uri.HostNameType == UriHostNameType.Unknown)
        {
            error = Strings.bookmarks_url_policy_073.CurrentValue;
            return false;
        }

        var canonical = BuildCanonical(uri);
        var host = uri.Host;
        parts = new UrlParts(text, canonical, host, host);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeTitle(string? raw, out string title, out string error)
    {
        title = raw?.Trim() ?? string.Empty;
        if (title.Length == 0)
        {
            error = Strings.bookmarks_url_policy_072.CurrentValue;
            return false;
        }

        if (title.Length > MaxTitleLength)
        {
            error = Strings.bookmarks_url_policy_071.CurrentValue;
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeAlias(string? raw, out string? alias, out string error)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            alias = null;
            error = string.Empty;
            return true;
        }

        if (!AliasPattern.IsMatch(trimmed))
        {
            alias = null;
            error = Strings.bookmarks_url_policy_070.CurrentValue;
            return false;
        }

        alias = trimmed;
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeFolder(string? raw, out string folder)
    {
        folder = raw?.Trim() ?? string.Empty;
        return true;
    }

    public static CustomBookmarkValidation ValidateCustom(
        string? title,
        string? url,
        string? alias,
        string? folder,
        bool pinned)
    {
        var titleOk = TryNormalizeTitle(title, out var normalizedTitle, out var titleError);
        var urlOk = TryValidateUrl(url, out var parts, out var urlError);
        var aliasOk = TryNormalizeAlias(alias, out var normalizedAlias, out var aliasError);
        TryNormalizeFolder(folder, out var normalizedFolder);

        if (!titleOk || !urlOk || !aliasOk)
        {
            return new CustomBookmarkValidation(
                false,
                null,
                titleOk ? null : titleError,
                urlOk ? null : urlError,
                aliasOk ? null : aliasError);
        }

        return new CustomBookmarkValidation(
            true,
            new CustomBookmarkValues(
                normalizedTitle,
                parts.Url,
                parts.CanonicalUrl,
                parts.Host,
                normalizedAlias,
                normalizedFolder,
                pinned),
            null,
            null,
            null);
    }

    /// <summary>读取已保存的网址时得到规范比较键；地址无效时返回 null。</summary>
    public static string? TryGetCanonical(string? url) =>
        TryValidateUrl(url, out var parts, out _) ? parts.CanonicalUrl : null;

    public static string? TryGetHost(string? url) =>
        TryValidateUrl(url, out var parts, out _) ? parts.Host : null;

    private static bool AuthorityContainsAt(string text)
    {
        var schemeSeparator = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0)
        {
            return false;
        }

        for (var i = schemeSeparator + 3; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '/' or '?' or '#')
            {
                break;
            }

            if (ch == '@')
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildCanonical(Uri uri)
    {
        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.Host.ToLowerInvariant();
        var port = uri.IsDefaultPort
            ? string.Empty
            : ":" + uri.Port.ToString(CultureInfo.InvariantCulture);

        // 路径、查询、片段保留原始大小写，因此 /A 与 /a、不同查询或片段不会被错误合并。
        return scheme + "://" + host + port + uri.AbsolutePath + uri.Query + uri.Fragment;
    }
}
