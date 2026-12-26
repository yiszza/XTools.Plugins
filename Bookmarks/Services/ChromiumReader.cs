using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bookmarks.Localization;

namespace Bookmarks.Services;

internal enum ChromiumReadErrorKind
{
    None,
    NotFound,
    Unreadable,
    TooLarge,
    Malformed,
    TooDeep,
    TooManyNodes,
}

internal sealed record ChromiumReadResult
{
    public bool Success { get; init; }

    public ChromiumReadErrorKind Error { get; init; }

    public string? Message { get; init; }

    public ChromiumBookmarkData? Data { get; init; }

    public static ChromiumReadResult Ok(ChromiumBookmarkData data) =>
        new() { Success = true, Error = ChromiumReadErrorKind.None, Data = data };

    public static ChromiumReadResult Fail(ChromiumReadErrorKind kind, string message) =>
        new() { Success = false, Error = kind, Message = message };
}

internal sealed record ChromiumEntry(string Title, string Url, string Folder, string NodeKey);

internal sealed record ChromiumBookmarkData(
    string Path,
    string Browser,
    string Profile,
    IReadOnlyList<ChromiumEntry> Entries,
    int SkippedCount);

/// <summary>
/// Chromium Bookmarks 快照读取：仅读取用户选择的单个 Bookmarks 文件（FileShare.ReadWrite | FileShare.Delete），
/// 不访问其他浏览器数据；限制 32 MiB、嵌套深度 128、5 万节点；结构或超限失败时整个导入不生效。
/// </summary>
internal static class ChromiumReader
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int MaxDepth = 128;
    public const int MaxNodes = 50_000;

    private static string RetrySuffix =>
        Strings.bookmarks_chromium_reader_069.CurrentValue;

    public static async Task<ChromiumReadResult> ReadFileAsync(
        string? path,
        string? browserOverride = null,
        string? profileOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path))
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.NotFound, Strings.bookmarks_chromium_reader_068.CurrentValue + RetrySuffix);
        }

        string fullPath;
        try
        {
            var cleaned = path.Trim().Trim('"');
            if (cleaned.Length == 0)
            {
                return ChromiumReadResult.Fail(ChromiumReadErrorKind.NotFound, Strings.bookmarks_chromium_reader_067.CurrentValue + RetrySuffix);
            }

            fullPath = Path.GetFullPath(cleaned);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.NotFound, Strings.bookmarks_chromium_reader_066.CurrentValue + RetrySuffix);
        }

        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.NotFound, Strings.bookmarks_chromium_reader_065.CurrentValue + RetrySuffix);
        }

        if (info.Length > MaxBytes)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.TooLarge, Strings.bookmarks_chromium_reader_064.CurrentValue + RetrySuffix);
        }

        var buffer = new byte[81920];
        MemoryStream memory;
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                buffer.Length,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (stream.Length > MaxBytes)
            {
                return ChromiumReadResult.Fail(ChromiumReadErrorKind.TooLarge, Strings.bookmarks_chromium_reader_063.CurrentValue + RetrySuffix);
            }

            memory = new MemoryStream((int)Math.Min(stream.Length, MaxBytes));
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxBytes)
                {
                    await memory.DisposeAsync().ConfigureAwait(false);
                    return ChromiumReadResult.Fail(ChromiumReadErrorKind.TooLarge, Strings.bookmarks_chromium_reader_062.CurrentValue + RetrySuffix);
                }

                memory.Write(buffer, 0, read);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.Unreadable, Strings.bookmarks_chromium_reader_061.CurrentValue + RetrySuffix);
        }
        catch (IOException)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.Unreadable, Strings.bookmarks_chromium_reader_060.CurrentValue + RetrySuffix);
        }
        catch (NotSupportedException)
        {
            return ChromiumReadResult.Fail(ChromiumReadErrorKind.Unreadable, Strings.bookmarks_chromium_reader_059.CurrentValue + RetrySuffix);
        }

        await using (memory)
        {
            var bytes = memory.GetBuffer().AsMemory(0, (int)memory.Length);
            if (bytes.Length >= 3 && bytes.Span[0] == 0xEF && bytes.Span[1] == 0xBB && bytes.Span[2] == 0xBF)
            {
                bytes = bytes[3..];
            }

            DetectSource(fullPath, browserOverride, profileOverride, out var browser, out var profile);
            return ParseUtf8(bytes, fullPath, browser, profile, cancellationToken);
        }
    }

    /// <summary>从 UTF-8 JSON 字节解析；测试可直接调用，无需真实浏览器档案。</summary>
    internal static ChromiumReadResult ParseUtf8(
        ReadOnlyMemory<byte> bytes,
        string fullPath,
        string browser,
        string profile,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 512,
            });
        }
        catch (JsonException)
        {
            return ChromiumReadResult.Fail(
                ChromiumReadErrorKind.Malformed,
                Strings.bookmarks_chromium_reader_058.CurrentValue + RetrySuffix);
        }

        using (document)
        {
            try
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return ChromiumReadResult.Fail(ChromiumReadErrorKind.Malformed, Strings.bookmarks_chromium_reader_057.CurrentValue + RetrySuffix);
                }

                if (!root.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object)
                {
                    return ChromiumReadResult.Fail(ChromiumReadErrorKind.Malformed, Strings.bookmarks_chromium_reader_056.CurrentValue + RetrySuffix);
                }

                var entries = new List<ChromiumEntry>();
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                var skipped = 0;
                var nodeCount = 0;

                foreach (var rootProperty in roots.EnumerateObject())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rootElement = rootProperty.Value;
                    if (rootElement.ValueKind != JsonValueKind.Object)
                    {
                        return ChromiumReadResult.Fail(ChromiumReadErrorKind.Malformed, Strings.bookmarks_chromium_reader_055.CurrentValue + RetrySuffix);
                    }

                    var rootName = ReadRootName(rootElement, rootProperty.Name);
                    VisitNode(
                        rootElement,
                        depth: 0,
                        folderPath: string.Empty,
                        rootFolderName: rootName,
                        isRoot: true,
                        entries,
                        seenKeys,
                        skippedRef: ref skipped,
                        nodeCountRef: ref nodeCount,
                        cancellationToken);
                }

                var data = new ChromiumBookmarkData(
                    fullPath,
                    browser,
                    profile,
                    entries.AsReadOnly(),
                    skipped);
                return ChromiumReadResult.Ok(data);
            }
            catch (ParseAbort abort)
            {
                return ChromiumReadResult.Fail(abort.Kind, abort.Message);
            }
        }
    }

    internal static void DetectSource(
        string fullPath,
        string? browserOverride,
        string? profileOverride,
        out string browser,
        out string profile)
    {
        var segments = fullPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var userDataIndex = -1;
        for (var i = 0; i < segments.Length; i++)
        {
            if (string.Equals(segments[i], "User Data", StringComparison.OrdinalIgnoreCase))
            {
                userDataIndex = i;
                break;
            }
        }

        var detectedBrowser = "Chromium";
        if (userDataIndex > 0)
        {
            var product = segments[userDataIndex - 1];
            if (string.Equals(product, "Chrome", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segments[Math.Max(0, userDataIndex - 2)], "Google", StringComparison.OrdinalIgnoreCase))
            {
                detectedBrowser = "Chrome";
            }
            else if (string.Equals(product, "Edge", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(segments[Math.Max(0, userDataIndex - 2)], "Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                detectedBrowser = "Edge";
            }
        }
        else
        {
            if (segments.Any(static s => string.Equals(s, "Chrome", StringComparison.OrdinalIgnoreCase)) ||
                segments.Any(static s => string.Equals(s, "Google", StringComparison.OrdinalIgnoreCase)))
            {
                detectedBrowser = "Chrome";
            }
            else if (segments.Any(static s => string.Equals(s, "Edge", StringComparison.OrdinalIgnoreCase)) ||
                     segments.Any(static s => string.Equals(s, "Microsoft", StringComparison.OrdinalIgnoreCase)))
            {
                detectedBrowser = "Edge";
            }
        }

        var detectedProfile = "Default";
        if (userDataIndex >= 0 && userDataIndex + 1 < segments.Length - 1)
        {
            detectedProfile = segments[userDataIndex + 1];
        }
        else if (segments.Length >= 2)
        {
            detectedProfile = segments[^2];
        }

        browser = string.IsNullOrWhiteSpace(browserOverride) ? detectedBrowser : browserOverride.Trim();
        profile = string.IsNullOrWhiteSpace(profileOverride) ? detectedProfile : profileOverride.Trim();
    }

    private static string ReadRootName(JsonElement rootElement, string propertyName)
    {
        var name = ReadString(rootElement, "name")?.Trim() ?? string.Empty;
        if (name.Length > 0)
        {
            return name;
        }

        return propertyName switch
        {
            "bookmark_bar" => Strings.bookmarks_chromium_reader_054.CurrentValue,
            "other" => Strings.bookmarks_chromium_reader_053.CurrentValue,
            "synced" => Strings.bookmarks_chromium_reader_052.CurrentValue,
            "trash" => Strings.bookmarks_chromium_reader_051.CurrentValue,
            _ => propertyName,
        };
    }

    private static void VisitNode(
        JsonElement element,
        int depth,
        string folderPath,
        string rootFolderName,
        bool isRoot,
        List<ChromiumEntry> entries,
        HashSet<string> seenKeys,
        ref int skippedRef,
        ref int nodeCountRef,
        CancellationToken cancellationToken)
    {
        if ((nodeCountRef & 255) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ParseAbort(ChromiumReadErrorKind.Malformed, Strings.bookmarks_chromium_reader_050.CurrentValue + RetrySuffix);
        }

        nodeCountRef++;
        if (nodeCountRef > MaxNodes)
        {
            throw new ParseAbort(
                ChromiumReadErrorKind.TooManyNodes,
                Strings.bookmarks_chromium_reader_049.CurrentValue + RetrySuffix);
        }

        if (depth > MaxDepth)
        {
            throw new ParseAbort(
                ChromiumReadErrorKind.TooDeep,
                Strings.bookmarks_chromium_reader_048.CurrentValue + RetrySuffix);
        }

        var type = ReadString(element, "type")?.Trim();
        if (isRoot)
        {
            // roots 下每个根节点按文件夹处理，目录路径从根名称开始。
            VisitFolder(element, depth, folderPath: rootFolderName, entries, seenKeys, ref skippedRef, ref nodeCountRef, cancellationToken);
            return;
        }

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrEmpty(type) && !TryGetChildren(element, out _) && element.TryGetProperty("url", out _)))
        {
            VisitUrl(element, folderPath, entries, seenKeys, ref skippedRef);
            return;
        }

        if (string.IsNullOrEmpty(type) || string.Equals(type, "folder", StringComparison.OrdinalIgnoreCase))
        {
            var name = ReadString(element, "name")?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                name = Strings.bookmarks_chromium_reader_047.CurrentValue;
            }

            var nextPath = folderPath.Length == 0 ? name : folderPath + "/" + name;
            VisitFolder(element, depth, nextPath, entries, seenKeys, ref skippedRef, ref nodeCountRef, cancellationToken);
            return;
        }

        // 其他类型节点不参与导入，计入跳过。
        skippedRef++;
    }

    private static void VisitFolder(
        JsonElement element,
        int depth,
        string folderPath,
        List<ChromiumEntry> entries,
        HashSet<string> seenKeys,
        ref int skippedRef,
        ref int nodeCountRef,
        CancellationToken cancellationToken)
    {
        if (!element.TryGetProperty("children", out var children))
        {
            return;
        }

        if (children.ValueKind != JsonValueKind.Array)
        {
            throw new ParseAbort(ChromiumReadErrorKind.Malformed, Strings.bookmarks_chromium_reader_046.CurrentValue + RetrySuffix);
        }

        foreach (var child in children.EnumerateArray())
        {
            VisitNode(
                child,
                depth + 1,
                folderPath,
                rootFolderName: folderPath,
                isRoot: false,
                entries,
                seenKeys,
                ref skippedRef,
                ref nodeCountRef,
                cancellationToken);
        }
    }

    private static void VisitUrl(
        JsonElement element,
        string folderPath,
        List<ChromiumEntry> entries,
        HashSet<string> seenKeys,
        ref int skippedRef)
    {
        var rawUrl = ReadString(element, "url");
        if (!UrlPolicy.TryValidateUrl(rawUrl, out var parts, out _))
        {
            skippedRef++;
            return;
        }

        var title = ReadString(element, "name")?.Trim() ?? string.Empty;
        if (title.Length == 0)
        {
            title = parts.Domain;
        }

        if (title.Length > UrlPolicy.MaxTitleLength)
        {
            title = title[..UrlPolicy.MaxTitleLength];
        }

        var nodeKey = BuildNodeKey(element, folderPath, parts.CanonicalUrl);
        if (!seenKeys.Add(nodeKey))
        {
            // 同一文件内缺少 GUID/ID 且目录与规范 URL 相同，或 GUID 重复时只保留第一条。
            skippedRef++;
            return;
        }

        entries.Add(new ChromiumEntry(title, parts.Url, folderPath, nodeKey));
    }

    private static string BuildNodeKey(JsonElement element, string folderPath, string canonicalUrl)
    {
        var guid = ReadString(element, "guid")?.Trim();
        if (!string.IsNullOrEmpty(guid))
        {
            return "g:" + guid.ToLowerInvariant();
        }

        if (element.TryGetProperty("id", out var idElement))
        {
            string? nodeId = idElement.ValueKind switch
            {
                JsonValueKind.String => idElement.GetString()?.Trim(),
                JsonValueKind.Number => idElement.GetRawText(),
                _ => null,
            };

            if (!string.IsNullOrEmpty(nodeId))
            {
                return "n:" + nodeId;
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(folderPath + "\n" + canonicalUrl));
        return "h:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool TryGetChildren(JsonElement element, out JsonElement children)
    {
        if (element.TryGetProperty("children", out children) && children.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        children = default;
        return false;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class ParseAbort : Exception
    {
        public ParseAbort(ChromiumReadErrorKind kind, string message)
            : base(message)
        {
            Kind = kind;
            Message = message;
        }

        public ChromiumReadErrorKind Kind { get; }

        public new string Message { get; }
    }
}
