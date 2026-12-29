using System.Text.Json.Serialization;

namespace Bookmarks.Services;

/// <summary>bookmarks.v1.json 顶层文档。</summary>
internal sealed class BookmarkDocument
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("sources")]
    public List<BookmarkSource> Sources { get; set; } = [];

    [JsonPropertyName("items")]
    public List<BookmarkItem> Items { get; set; } = [];
}

/// <summary>导入的浏览器书签来源（本插件内的快照元数据）。</summary>
internal sealed record BookmarkSource
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("browser")]
    public string Browser { get; init; } = string.Empty;

    [JsonPropertyName("profile")]
    public string Profile { get; init; } = string.Empty;

    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonPropertyName("refreshedUtc")]
    public DateTimeOffset RefreshedUtc { get; init; }
}

/// <summary>一条网址。自建项 sourceId 为 null；导入项保留来源 ID 与稳定激活 ID。</summary>
internal sealed record BookmarkItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("sourceId")]
    public string? SourceId { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("alias")]
    public string? Alias { get; init; }

    [JsonPropertyName("folder")]
    public string Folder { get; init; } = string.Empty;

    [JsonPropertyName("pinned")]
    public bool Pinned { get; init; }

    [JsonPropertyName("lastOpenedUtc")]
    public DateTimeOffset? LastOpenedUtc { get; init; }

    [JsonIgnore]
    public bool IsCustom => SourceId is null;
}

/// <summary>不可变内存快照；只在加载或写入成功后整体替换。</summary>
internal sealed class BookmarkSnapshot
{
    private readonly Dictionary<string, BookmarkItem> _byId;
    private readonly Dictionary<string, BookmarkSource> _sourceById;
    private readonly Dictionary<string, int> _sourceCounts = new(StringComparer.Ordinal);
    private readonly int _customCount;

    public BookmarkSnapshot(IEnumerable<BookmarkSource> sources, IEnumerable<BookmarkItem> items, long revision)
    {
        var sourceArray = sources.ToArray();
        var itemArray = items.ToArray();
        _byId = new Dictionary<string, BookmarkItem>(itemArray.Length, StringComparer.Ordinal);
        foreach (var item in itemArray)
        {
            _byId[item.Id] = item;
            if (item.SourceId is { } sourceId)
                _sourceCounts[sourceId] = _sourceCounts.GetValueOrDefault(sourceId) + 1;
            else
                _customCount++;
        }

        _sourceById = new Dictionary<string, BookmarkSource>(sourceArray.Length, StringComparer.Ordinal);
        foreach (var source in sourceArray)
        {
            _sourceById[source.Id] = source;
        }

        Sources = Array.AsReadOnly(sourceArray);
        Items = Array.AsReadOnly(itemArray);
        Revision = revision;
    }

    public static BookmarkSnapshot Empty { get; } = new([], [], 0);

    public IReadOnlyList<BookmarkSource> Sources { get; }

    public IReadOnlyList<BookmarkItem> Items { get; }

    public long Revision { get; }

    public bool TryGetItem(string? id, out BookmarkItem item)
    {
        if (id is not null && _byId.TryGetValue(id, out var found))
        {
            item = found;
            return true;
        }

        item = default!;
        return false;
    }

    public BookmarkSource? FindSource(string? id) =>
        id is not null && _sourceById.TryGetValue(id, out var source) ? source : null;

    public int CountItems(string? sourceId) =>
        sourceId is null ? _customCount : _sourceCounts.GetValueOrDefault(sourceId);
}

/// <summary>自建快捷网址的新增或编辑输入（未校验的原始字段）。</summary>
internal sealed record CustomBookmarkInput(string? Title, string? Url, string? Alias, string? Folder, bool Pinned);

internal enum BookmarkStoreHealth
{
    Healthy,
    Corrupted,
    UnsupportedVersion,
}

internal enum BookmarkErrorKind
{
    Validation,
    AliasConflict,
    NotFound,
    ReadOnlySource,
    StorageUnavailable,
    EmptyConfirmationRequired,
    IoFailure,
}

internal sealed class BookmarkStoreException : Exception
{
    public BookmarkStoreException(BookmarkErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public BookmarkErrorKind Kind { get; }
}

/// <summary>导入前的确认信息：有效数、跳过数、新增或替换来源。</summary>
internal sealed record ImportPreview(
    ChromiumBookmarkData Data,
    bool IsReplacement,
    string? ReplacingSourceId,
    string ReplacingLabel,
    string TargetLabel)
{
    public int ValidCount => Data.Entries.Count;

    public int SkippedCount => Data.SkippedCount;

    public bool IsEmpty => Data.Entries.Count == 0;
}

internal sealed record ImportCommitResult(
    BookmarkSource Source,
    bool Replaced,
    int ReplacedItemCount,
    int ValidCount,
    int SkippedCount);

internal sealed record SourceRemovalResult(int RemovedItems, int RemainingSources);
