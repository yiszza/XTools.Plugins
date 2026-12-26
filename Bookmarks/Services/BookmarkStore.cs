using System.Text.Json;
using XTools.Contracts;
using Bookmarks.Localization;

namespace Bookmarks.Services;

/// <summary>
/// 本机明文书签库：在 DataDirectory 读写 bookmarks.v1.json。所有写入串行，先写同目录临时文件再原子替换，
/// 成功后才发布不可变内存快照；损坏文件保留并拒绝覆盖，未知版本拒绝覆盖。
/// </summary>
internal sealed class BookmarkStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const string FileName = "bookmarks.v1.json";

    private static string CorruptMessage =>
        Strings.bookmarks_bookmark_store_045.CurrentValue;

    private static string UnsupportedMessage =>
        Strings.bookmarks_bookmark_store_044.CurrentValue;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    private readonly string _dataDirectory;
    private readonly string _filePath;
    private readonly IPluginLogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private BookmarkSnapshot _snapshot = BookmarkSnapshot.Empty;
    private BookmarkStoreHealth _health = BookmarkStoreHealth.Healthy;
    private string? _healthDetail;
    private bool _loaded;
    private bool _disposed;

    public BookmarkStore(string dataDirectory, IPluginLogger log)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new ArgumentException(Strings.bookmarks_bookmark_store_043.CurrentValue, nameof(dataDirectory));
        }

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _filePath = Path.Combine(_dataDirectory, FileName);
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public string DataFilePath => _filePath;

    public BookmarkSnapshot Current => Volatile.Read(ref _snapshot);

    public BookmarkStoreHealth Health => _health;

    public string? HealthDetail => _healthDetail;

    public IPluginLogger Logger => _log;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_loaded)
            {
                return;
            }

            _loaded = true;
            if (!File.Exists(_filePath))
            {
                PublishSnapshot([], [], revision: 0);
                _health = BookmarkStoreHealth.Healthy;
                _healthDetail = null;
                _log.Info("书签库加载完成：数据文件不存在，使用空书签库。");
                return;
            }

            byte[] bytes;
            try
            {
                await using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    8192,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
                bytes = memory.ToArray();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                MarkUnhealthy(
                    BookmarkStoreHealth.Corrupted,
                    Strings.bookmarks_bookmark_store_042.CurrentValue);
                _log.Warn($"书签库读取失败：{ex.GetType().Name}");
                return;
            }

            BookmarkDocument? document;
            try
            {
                document = JsonSerializer.Deserialize<BookmarkDocument>(bytes, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                MarkUnhealthy(BookmarkStoreHealth.Corrupted, CorruptMessage);
                _log.Warn($"书签库文件损坏：{ex.GetType().Name}");
                return;
            }

            if (document is null)
            {
                MarkUnhealthy(BookmarkStoreHealth.Corrupted, CorruptMessage);
                _log.Warn("书签库文件损坏：内容为空。");
                return;
            }

            if (document.SchemaVersion != SchemaVersion)
            {
                if (document.SchemaVersion > SchemaVersion)
                {
                    MarkUnhealthy(BookmarkStoreHealth.UnsupportedVersion, UnsupportedMessage);
                    _log.Warn($"书签库版本不受支持：版本={document.SchemaVersion}");
                }
                else
                {
                    MarkUnhealthy(BookmarkStoreHealth.Corrupted, CorruptMessage);
                    _log.Warn("书签库文件损坏：缺少有效的 schemaVersion。");
                }

                return;
            }

            if (!TryValidateDocument(document, out var sources, out var items, out var validationError))
            {
                MarkUnhealthy(BookmarkStoreHealth.Corrupted, CorruptMessage);
                _log.Warn($"书签库文件损坏：{validationError}");
                return;
            }

            PublishSnapshot(sources, items, revision: 1);
            _health = BookmarkStoreHealth.Healthy;
            _healthDetail = null;
            _log.Info($"书签库加载完成：来源数={sources.Count}，条目数={items.Count}。");
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsAliasAvailable(string? alias, string? exceptItemId, BookmarkSnapshot? snapshot = null)
    {
        if (!UrlPolicy.TryNormalizeAlias(alias, out var normalized, out _))
        {
            return false;
        }

        if (normalized is null)
        {
            return true;
        }

        var current = snapshot ?? Current;
        foreach (var item in current.Items)
        {
            if (string.Equals(item.Id, exceptItemId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(item.Alias) &&
                string.Equals(item.Alias, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public ImportPreview PrepareImportPreview(ChromiumBookmarkData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var pathKey = NormalizePathOrThrow(data.Path);
        var snapshot = Current;
        var existing = FindSourceByPath(snapshot, pathKey);
        var targetLabel = BuildSourceLabel(data.Browser, data.Profile);
        return new ImportPreview(
            data,
            existing is not null,
            existing?.Id,
            existing is null ? string.Empty : BuildSourceLabel(existing.Browser, existing.Profile),
            targetLabel);
    }

    public async Task<BookmarkItem> AddCustomAsync(CustomBookmarkInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var validation = UrlPolicy.ValidateCustom(input.Title, input.Url, input.Alias, input.Folder, input.Pinned);
        if (!validation.IsValid || validation.Values is null)
        {
            throw new BookmarkStoreException(BookmarkErrorKind.Validation, validation.FirstError ?? Strings.bookmarks_bookmark_store_041.CurrentValue);
        }

        return await MutateAsync(
            (current) =>
            {
                var values = validation.Values;
                EnsureAliasAvailable(current, values.Alias, exceptItemId: null);
                var item = new BookmarkItem
                {
                    Id = Guid.NewGuid().ToString("D"),
                    SourceId = null,
                    Title = values.Title,
                    Url = values.Url,
                    Alias = values.Alias,
                    Folder = values.Folder,
                    Pinned = values.Pinned,
                    LastOpenedUtc = null,
                };
                var items = current.Items.Append(item).ToArray();
                var result = new MutationResult<BookmarkItem>(current.Sources.ToArray(), items, item);
                return result;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<BookmarkItem> UpdateCustomAsync(
        string id,
        CustomBookmarkInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var validation = UrlPolicy.ValidateCustom(input.Title, input.Url, input.Alias, input.Folder, input.Pinned);
        if (!validation.IsValid || validation.Values is null)
        {
            throw new BookmarkStoreException(BookmarkErrorKind.Validation, validation.FirstError ?? Strings.bookmarks_bookmark_store_040.CurrentValue);
        }

        return await MutateAsync(
            (current) =>
            {
                var index = FindItemIndex(current, id);
                if (index < 0)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.NotFound, Strings.bookmarks_bookmark_store_039.CurrentValue);
                }

                var existing = current.Items[index];
                if (!existing.IsCustom)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.ReadOnlySource, Strings.bookmarks_bookmark_store_038.CurrentValue);
                }

                var values = validation.Values;
                EnsureAliasAvailable(current, values.Alias, exceptItemId: id);
                var updated = existing with
                {
                    Title = values.Title,
                    Url = values.Url,
                    Alias = values.Alias,
                    Folder = values.Folder,
                    Pinned = values.Pinned,
                };
                var items = current.Items.ToArray();
                items[index] = updated;
                return new MutationResult<BookmarkItem>(current.Sources.ToArray(), items, updated);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<BookmarkItem> SetPinnedAsync(
        string id,
        bool pinned,
        CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            (current) =>
            {
                var index = FindItemIndex(current, id);
                if (index < 0)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.NotFound, Strings.bookmarks_bookmark_store_037.CurrentValue);
                }

                var existing = current.Items[index];
                if (!existing.IsCustom)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.ReadOnlySource, Strings.bookmarks_bookmark_store_036.CurrentValue);
                }

                var updated = existing with { Pinned = pinned };
                var items = current.Items.ToArray();
                items[index] = updated;
                return new MutationResult<BookmarkItem>(current.Sources.ToArray(), items, updated);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteCustomAsync(string id, CancellationToken cancellationToken = default)
    {
        await MutateAsync(
            (current) =>
            {
                var index = FindItemIndex(current, id);
                if (index < 0)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.NotFound, Strings.bookmarks_bookmark_store_035.CurrentValue);
                }

                var existing = current.Items[index];
                if (!existing.IsCustom)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.ReadOnlySource, Strings.bookmarks_bookmark_store_034.CurrentValue);
                }

                var items = current.Items.Where((_, i) => i != index).ToArray();
                return new MutationResult<bool>(current.Sources.ToArray(), items, true);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportCommitResult> CommitImportAsync(
        ChromiumBookmarkData data,
        bool emptyConfirmed,
        CancellationToken cancellationToken = default,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        var fullPath = NormalizePathOrThrow(data.Path);

        return await MutateAsync(
            (current) =>
            {
                if (data.Entries.Count == 0 && !emptyConfirmed)
                {
                    throw new BookmarkStoreException(
                        BookmarkErrorKind.EmptyConfirmationRequired,
                        Strings.bookmarks_bookmark_store_033.CurrentValue);
                }

                if (string.IsNullOrWhiteSpace(data.Browser) || string.IsNullOrWhiteSpace(data.Profile))
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.Validation, Strings.bookmarks_bookmark_store_032.CurrentValue);
                }

                var existing = FindSourceByPath(current, fullPath);
                var sourceId = existing?.Id ?? CreateUniqueId(current);
                var source = new BookmarkSource
                {
                    Id = sourceId,
                    Browser = data.Browser.Trim(),
                    Profile = data.Profile.Trim(),
                    Path = fullPath,
                    RefreshedUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime(),
                };

                var sources = current.Sources.ToList();
                if (existing is not null)
                {
                    var sourceIndex = sources.FindIndex(s => string.Equals(s.Id, existing.Id, StringComparison.Ordinal));
                    if (sourceIndex >= 0)
                    {
                        sources[sourceIndex] = source;
                    }
                    else
                    {
                        sources.Add(source);
                    }
                }
                else
                {
                    sources.Add(source);
                }

                var newItems = new List<BookmarkItem>(data.Entries.Count);
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in data.Entries)
                {
                    if (!UrlPolicy.TryValidateUrl(entry.Url, out var parts, out _))
                    {
                        throw new BookmarkStoreException(BookmarkErrorKind.Validation, Strings.bookmarks_bookmark_store_031.CurrentValue);
                    }

                    if (string.IsNullOrEmpty(entry.NodeKey))
                    {
                        throw new BookmarkStoreException(BookmarkErrorKind.Validation, Strings.bookmarks_bookmark_store_030.CurrentValue);
                    }

                    var itemId = sourceId + ":" + entry.NodeKey;
                    if (!seenIds.Add(itemId))
                    {
                        continue;
                    }

                    var title = entry.Title?.Trim() ?? string.Empty;
                    if (title.Length == 0)
                    {
                        title = parts.Domain;
                    }

                    if (title.Length > UrlPolicy.MaxTitleLength)
                    {
                        title = title[..UrlPolicy.MaxTitleLength];
                    }

                    string folder = entry.Folder?.Trim() ?? string.Empty;
                    DateTimeOffset? lastOpened = null;
                    if (current.TryGetItem(itemId, out var old) &&
                        string.Equals(old.SourceId, sourceId, StringComparison.Ordinal))
                    {
                        lastOpened = old.LastOpenedUtc;
                    }

                    newItems.Add(new BookmarkItem
                    {
                        Id = itemId,
                        SourceId = sourceId,
                        Title = title,
                        Url = parts.Url,
                        Alias = null,
                        Folder = folder,
                        Pinned = false,
                        LastOpenedUtc = lastOpened,
                    });
                }

                var replacedCount = current.Items.Count(i => string.Equals(i.SourceId, sourceId, StringComparison.Ordinal));
                var items = current.Items
                    .Where(i => !string.Equals(i.SourceId, sourceId, StringComparison.Ordinal))
                    .Concat(newItems)
                    .ToArray();
                var outcome = new ImportCommitResult(source, existing is not null, replacedCount, newItems.Count, data.SkippedCount);
                return new MutationResult<ImportCommitResult>(sources.ToArray(), items, outcome);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceRemovalResult> RemoveSourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            (current) =>
            {
                var source = current.FindSource(sourceId);
                if (source is null)
                {
                    throw new BookmarkStoreException(BookmarkErrorKind.NotFound, Strings.bookmarks_bookmark_store_029.CurrentValue);
                }

                var sources = current.Sources
                    .Where(s => !string.Equals(s.Id, sourceId, StringComparison.Ordinal))
                    .ToArray();
                var remaining = current.Items
                    .Where(i => !string.Equals(i.SourceId, sourceId, StringComparison.Ordinal))
                    .ToArray();
                var removedItems = current.Items.Count(i => string.Equals(i.SourceId, sourceId, StringComparison.Ordinal));
                var result = new SourceRemovalResult(removedItems, sources.Length);
                return new MutationResult<SourceRemovalResult>(sources, remaining, result);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TouchLastOpenedAsync(
        string itemId,
        DateTimeOffset? timestamp = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            var current = _snapshot;
            var index = FindItemIndex(current, itemId);
            if (index < 0)
            {
                return false;
            }

            EnsureWritableLocked();
            var updated = current.Items[index] with
            {
                LastOpenedUtc = (timestamp ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            };
            var items = current.Items.ToArray();
            items[index] = updated;
            await CommitLockedAsync(current, current.Sources.ToArray(), items, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>激活时尽力写入使用时间；任何存储失败都不阻止宿主打开网址，也不记录用户原文。</summary>
    public async Task TouchLastOpenedSoftAsync(
        string itemId,
        DateTimeOffset? timestamp = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await TouchLastOpenedAsync(itemId, timestamp, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"更新使用时间失败：{ex.GetType().Name}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private async Task<T> MutateAsync<T>(
        Func<BookmarkSnapshot, MutationResult<T>> mutation,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            EnsureWritableLocked();
            var current = _snapshot;
            var result = mutation(current);
            await CommitLockedAsync(current, result.Sources, result.Items, cancellationToken).ConfigureAwait(false);
            _log.Info($"书签已保存：来源数={result.Sources.Length}，条目数={result.Items.Length}。");
            return result.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CommitLockedAsync(
        BookmarkSnapshot current,
        BookmarkSource[] sources,
        BookmarkItem[] items,
        CancellationToken cancellationToken)
    {
        var next = new BookmarkSnapshot(sources, items, current.Revision + 1);
        var document = new BookmarkDocument
        {
            SchemaVersion = SchemaVersion,
            Sources = sources.ToList(),
            Items = items.ToList(),
        };

        await WriteDocumentAtomicAsync(document, cancellationToken).ConfigureAwait(false);

        // 只有原子替换成功后才发布新快照。
        Volatile.Write(ref _snapshot, next);
    }

    private async Task WriteDocumentAtomicAsync(BookmarkDocument document, CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(_dataDirectory, "." + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            await using (var stream = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             8192,
                             FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(_filePath))
            {
                File.Replace(tempPath, _filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _filePath, overwrite: false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            _log.Warn($"保存书签数据失败：{ex.GetType().Name}");
            throw new BookmarkStoreException(
                BookmarkErrorKind.IoFailure,
                Strings.bookmarks_bookmark_store_028.CurrentValue,
                ex);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时文件清理失败不影响旧文件与旧快照。
            }
        }
    }

    private void EnsureWritableLocked()
    {
        if (_health == BookmarkStoreHealth.Corrupted)
        {
            throw new BookmarkStoreException(BookmarkErrorKind.StorageUnavailable, _healthDetail ?? CorruptMessage);
        }

        if (_health == BookmarkStoreHealth.UnsupportedVersion)
        {
            throw new BookmarkStoreException(BookmarkErrorKind.StorageUnavailable, _healthDetail ?? UnsupportedMessage);
        }
    }

    private void EnsureAliasAvailable(BookmarkSnapshot current, string? alias, string? exceptItemId)
    {
        if (!IsAliasAvailable(alias, exceptItemId, current))
        {
            throw new BookmarkStoreException(BookmarkErrorKind.AliasConflict, Strings.bookmarks_bookmark_store_027.CurrentValue);
        }
    }

    private void MarkUnhealthy(BookmarkStoreHealth health, string detail)
    {
        PublishSnapshot([], [], revision: 0);
        _health = health;
        _healthDetail = detail;
    }

    private void PublishSnapshot(IReadOnlyList<BookmarkSource> sources, IReadOnlyList<BookmarkItem> items, long revision)
    {
        Volatile.Write(ref _snapshot, new BookmarkSnapshot(sources, items, revision));
    }

    private static int FindItemIndex(BookmarkSnapshot snapshot, string id)
    {
        for (var i = 0; i < snapshot.Items.Count; i++)
        {
            if (string.Equals(snapshot.Items[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static BookmarkSource? FindSourceByPath(BookmarkSnapshot snapshot, string normalizedPath)
    {
        foreach (var source in snapshot.Sources)
        {
            string pathKey;
            try
            {
                pathKey = Path.GetFullPath(source.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (string.Equals(pathKey, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }
        }

        return null;
    }

    private static string NormalizePathOrThrow(string? path)
    {
        try
        {
            var cleaned = path?.Trim() ?? string.Empty;
            if (cleaned.Length == 0)
            {
                throw new BookmarkStoreException(BookmarkErrorKind.Validation, Strings.bookmarks_bookmark_store_026.CurrentValue);
            }

            return Path.GetFullPath(cleaned);
        }
        catch (BookmarkStoreException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new BookmarkStoreException(BookmarkErrorKind.Validation, Strings.bookmarks_bookmark_store_025.CurrentValue, ex);
        }
    }

    private static string BuildSourceLabel(string browser, string profile) =>
        $"{browser} · {profile}";

    private static string CreateUniqueId(BookmarkSnapshot snapshot)
    {
        while (true)
        {
            var id = Guid.NewGuid().ToString("D");
            var exists = snapshot.Sources.Any(s => string.Equals(s.Id, id, StringComparison.Ordinal)) ||
                         snapshot.Items.Any(i => string.Equals(i.Id, id, StringComparison.Ordinal));
            if (!exists)
            {
                return id;
            }
        }
    }

    private static bool TryValidateDocument(
        BookmarkDocument document,
        out List<BookmarkSource> sources,
        out List<BookmarkItem> items,
        out string error)
    {
        sources = new List<BookmarkSource>();
        items = new List<BookmarkItem>();
        error = string.Empty;

        if (document.Sources is null || document.Items is null)
        {
            error = Strings.bookmarks_bookmark_store_024.CurrentValue;
            return false;
        }

        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in document.Sources)
        {
            if (source is null)
            {
                error = Strings.bookmarks_bookmark_store_023.CurrentValue;
                return false;
            }

            var id = source.Id?.Trim() ?? string.Empty;
            var browser = source.Browser?.Trim() ?? string.Empty;
            var profile = source.Profile?.Trim() ?? string.Empty;
            var path = source.Path?.Trim() ?? string.Empty;
            if (id.Length == 0 || browser.Length == 0 || profile.Length == 0 || path.Length == 0)
            {
                error = Strings.bookmarks_bookmark_store_022.CurrentValue;
                return false;
            }

            if (!sourceIds.Add(id))
            {
                error = Strings.bookmarks_bookmark_store_021.CurrentValue;
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                error = Strings.bookmarks_bookmark_store_020.CurrentValue;
                return false;
            }

            if (!paths.Add(fullPath))
            {
                error = Strings.bookmarks_bookmark_store_019.CurrentValue;
                return false;
            }

            if (source.RefreshedUtc == default)
            {
                error = Strings.bookmarks_bookmark_store_018.CurrentValue;
                return false;
            }

            sources.Add(source with
            {
                Id = id,
                Browser = browser,
                Profile = profile,
                Path = fullPath,
                RefreshedUtc = source.RefreshedUtc.ToUniversalTime(),
            });
        }

        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.Items)
        {
            if (item is null)
            {
                error = Strings.bookmarks_bookmark_store_017.CurrentValue;
                return false;
            }

            var id = item.Id?.Trim() ?? string.Empty;
            if (id.Length == 0 || !itemIds.Add(id))
            {
                error = Strings.bookmarks_bookmark_store_016.CurrentValue;
                return false;
            }

            if (item.SourceId is not null && !sourceIds.Contains(item.SourceId))
            {
                error = Strings.bookmarks_bookmark_store_015.CurrentValue;
                return false;
            }

            if (!UrlPolicy.TryNormalizeTitle(item.Title, out var title, out _))
            {
                error = Strings.bookmarks_bookmark_store_014.CurrentValue;
                return false;
            }

            if (!UrlPolicy.TryValidateUrl(item.Url, out var parts, out _))
            {
                error = Strings.bookmarks_bookmark_store_013.CurrentValue;
                return false;
            }

            if (!UrlPolicy.TryNormalizeAlias(item.Alias, out var alias, out _))
            {
                error = Strings.bookmarks_bookmark_store_012.CurrentValue;
                return false;
            }

            if (item.SourceId is not null && alias is not null)
            {
                error = Strings.bookmarks_bookmark_store_011.CurrentValue;
                return false;
            }

            if (alias is not null && !aliases.Add(alias))
            {
                error = Strings.bookmarks_bookmark_store_010.CurrentValue;
                return false;
            }

            UrlPolicy.TryNormalizeFolder(item.Folder, out var folder);
            var normalized = item with
            {
                Id = id,
                Title = title,
                Url = parts.Url,
                Alias = alias,
                Folder = folder,
                LastOpenedUtc = item.LastOpenedUtc?.ToUniversalTime(),
            };
            items.Add(normalized);
        }

        return true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BookmarkStore));
        }
    }

    private sealed record MutationResult<T>(BookmarkSource[] Sources, BookmarkItem[] Items, T Value);
}
