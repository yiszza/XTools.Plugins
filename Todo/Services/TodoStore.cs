using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using XTools.Contracts;
using Todo.Localization;

namespace Todo.Services;


/// <summary>
/// 待办数据仓库：管理 DataDirectory 下的 todos.v1.json。
/// 所有写入在单写锁内先重读磁盘上的最新项，按 id 与 revision 拒绝过期操作；变更写入同目录临时文件并刷新，
/// 再原子替换主文件并保留上一版为 .bak，成功后才发布不可变快照并在锁外通知订阅者。
/// 损坏文件会隔离留存并尝试从校验通过的备份恢复；未知版本只读，绝不以空库覆盖。
/// </summary>
internal sealed class TodoStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const string FileName = "todos.v1.json";
    public const string BackupFileName = FileName + ".bak";
    public const int MaxTitleLength = 200;

    private static string UnsupportedReadOnlyMessage =>
        Strings.store_version_newer.CurrentValue;

    private static string CorruptReadOnlyMessage =>
        Strings.store_corrupt_readonly.CurrentValue;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    private readonly string _dataDirectory;
    private readonly string _filePath;
    private readonly string _backupPath;
    private readonly IPluginLogger _log;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private TodoSnapshot _snapshot = TodoSnapshot.Loading;
    private int _disposed;

    public TodoStore(string dataDirectory, IPluginLogger log, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new ArgumentException(Strings.data_dir_empty.CurrentValue, nameof(dataDirectory));
        }

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _filePath = Path.Combine(_dataDirectory, FileName);
        _backupPath = Path.Combine(_dataDirectory, BackupFileName);
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>数据变更通知。总是在释放写锁之后、在触发变更的线程上调用；订阅者自行切回 UI 线程。</summary>
    public event Action<TodoSnapshot>? Changed;

    public string DataFilePath => _filePath;

    public string BackupFilePath => _backupPath;

    public TodoSnapshot Current => Volatile.Read(ref _snapshot);

    public bool IsLoaded => Current.IsLoaded;

    /// <summary>加载数据文件；已经加载过时直接返回。损坏与未知版本不会抛出，而是反映在快照的 Health 中。</summary>
    public void Load(CancellationToken cancellationToken = default)
    {
        LoadCore(force: false, cancellationToken);
    }

    /// <summary>重新读取磁盘并恢复/隔离损坏文件；用于界面上的重试入口。</summary>
    public void Reload(CancellationToken cancellationToken = default)
    {
        LoadCore(force: true, cancellationToken);
    }

    public TodoItem Add(string title, DateTimeOffset? remindAtUtc, CancellationToken cancellationToken = default)
    {
        var normalizedTitle = NormalizeTitle(title);
        var remind = remindAtUtc?.ToUniversalTime();
        return Mutate(
            (items, now) =>
            {
                var item = new TodoItem
                {
                    Id = Guid.NewGuid(),
                    Title = normalizedTitle,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                    RemindAtUtc = remind,
                    CompletedUtc = null,
                    NotifiedForUtc = null,
                    Revision = 1,
                };
                var next = new List<TodoItem>(items.Count + 1);
                next.AddRange(items);
                next.Add(item);
                return new MutationResult<TodoItem>(next, Changed: true, item);
            },
            cancellationToken);
    }

    /// <summary>
    /// 更新标题与提醒时间。仅改标题时保留通知标记；改提醒时间或取消提醒会清空标记，旧提醒由调度器与提醒窗撤下。
    /// </summary>
    public TodoItem Update(
        Guid id,
        int expectedRevision,
        string newTitle,
        DateTimeOffset? newRemindAtUtc,
        CancellationToken cancellationToken = default)
    {
        var normalizedTitle = NormalizeTitle(newTitle);
        var remind = newRemindAtUtc?.ToUniversalTime();
        return Mutate(
            (items, now) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    throw NotFound();
                }

                var existing = items[index];
                if (existing.Revision != expectedRevision)
                {
                    throw Stale();
                }

                var titleChanged = !string.Equals(existing.Title, normalizedTitle, StringComparison.Ordinal);
                var remindChanged = !SameInstant(existing.RemindAtUtc, remind);
                if (!titleChanged && !remindChanged)
                {
                    return new MutationResult<TodoItem>(items, Changed: false, existing);
                }

                var updated = existing with
                {
                    Title = normalizedTitle,
                    RemindAtUtc = remind,
                    NotifiedForUtc = remindChanged ? null : existing.NotifiedForUtc,
                    UpdatedUtc = now,
                    Revision = existing.Revision + 1,
                };
                var next = Replace(items, index, updated);
                return new MutationResult<TodoItem>(next, Changed: true, updated);
            },
            cancellationToken);
    }

    public TodoItem Complete(Guid id, int expectedRevision, CancellationToken cancellationToken = default)
    {
        return Mutate(
            (items, now) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    throw NotFound();
                }

                var existing = items[index];
                if (existing.Revision != expectedRevision)
                {
                    throw Stale();
                }

                if (existing.CompletedUtc is not null)
                {
                    return new MutationResult<TodoItem>(items, Changed: false, existing);
                }

                var updated = existing with
                {
                    CompletedUtc = now,
                    UpdatedUtc = now,
                    Revision = existing.Revision + 1,
                };
                return new MutationResult<TodoItem>(Replace(items, index, updated), Changed: true, updated);
            },
            cancellationToken);
    }

    /// <summary>
    /// 恢复未完成。原提醒时间已过则清除提醒时间与通知标记，并在结果中告知调用方以提示重新设置；未来时间保留。
    /// </summary>
    public RestoreResult Restore(Guid id, int expectedRevision, CancellationToken cancellationToken = default)
    {
        return Mutate(
            (items, now) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    throw NotFound();
                }

                var existing = items[index];
                if (existing.Revision != expectedRevision)
                {
                    throw Stale();
                }

                if (existing.CompletedUtc is null)
                {
                    return new MutationResult<RestoreResult>(items, Changed: false, new RestoreResult(existing, false));
                }

                var remind = existing.RemindAtUtc;
                var notified = existing.NotifiedForUtc;
                var cleared = false;
                if (remind is { } r && r <= now)
                {
                    remind = null;
                    notified = null;
                    cleared = true;
                }

                var updated = existing with
                {
                    CompletedUtc = null,
                    RemindAtUtc = remind,
                    NotifiedForUtc = notified,
                    UpdatedUtc = now,
                    Revision = existing.Revision + 1,
                };
                return new MutationResult<RestoreResult>(
                    Replace(items, index, updated),
                    Changed: true,
                    new RestoreResult(updated, cleared));
            },
            cancellationToken);
    }

    public void Delete(Guid id, int expectedRevision, CancellationToken cancellationToken = default)
    {
        Mutate<bool>(
            (items, _) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    throw NotFound();
                }

                if (items[index].Revision != expectedRevision)
                {
                    throw Stale();
                }

                var next = new List<TodoItem>(items.Count - 1);
                for (var i = 0; i < items.Count; i++)
                {
                    if (i != index)
                    {
                        next.Add(items[i]);
                    }
                }

                return new MutationResult<bool>(next, Changed: true, true);
            },
            cancellationToken);
    }

    /// <summary>稍后提醒：提醒时间设为当前 UTC 加 10 分钟，清空通知标记，旧卡片由提醒窗撤下。</summary>
    public TodoItem Snooze(Guid id, int expectedRevision, CancellationToken cancellationToken = default)
    {
        return Mutate(
            (items, now) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    throw NotFound();
                }

                var existing = items[index];
                if (existing.Revision != expectedRevision)
                {
                    throw Stale();
                }

                if (existing.CompletedUtc is not null)
                {
                    throw new TodoStoreException(TodoStoreError.Stale, Strings.store_task_completed_cannot_snooze.CurrentValue);
                }

                var updated = existing with
                {
                    RemindAtUtc = now.AddMinutes(10),
                    NotifiedForUtc = null,
                    UpdatedUtc = now,
                    Revision = existing.Revision + 1,
                };
                return new MutationResult<TodoItem>(Replace(items, index, updated), Changed: true, updated);
            },
            cancellationToken);
    }

    /// <summary>
    /// 提醒展示成功后记录 notifiedForUtc = 当时展示的计划时间。
    /// 写入前在锁内复查当前计划：已删除、已完成或提醒时间已变的项返回 NotApplicable 且不写入。
    /// 写入失败抛出 TodoStoreException，由调度器保持待重试。
    /// </summary>
    public MarkNotifiedResult MarkNotified(
        Guid id,
        DateTimeOffset shownRemindAtUtc,
        CancellationToken cancellationToken = default)
    {
        var shown = shownRemindAtUtc.ToUniversalTime();
        return Mutate(
            (items, now) =>
            {
                var index = FindIndex(items, id);
                if (index < 0)
                {
                    return new MutationResult<MarkNotifiedResult>(items, false, MarkNotifiedResult.NotApplicable);
                }

                var existing = items[index];
                if (existing.CompletedUtc is not null ||
                    !SameInstant(existing.RemindAtUtc, shown) ||
                    SameInstant(existing.NotifiedForUtc, existing.RemindAtUtc))
                {
                    return new MutationResult<MarkNotifiedResult>(items, false, MarkNotifiedResult.NotApplicable);
                }

                var updated = existing with
                {
                    NotifiedForUtc = existing.RemindAtUtc,
                    UpdatedUtc = now,
                    Revision = existing.Revision + 1,
                };
                return new MutationResult<MarkNotifiedResult>(
                    Replace(items, index, updated),
                    Changed: true,
                    MarkNotifiedResult.Notified);
            },
            cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _gate.Dispose();
    }

    private void LoadCore(bool force, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        TodoSnapshot? toNotify = null;
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            var current = _snapshot;
            if (current.IsLoaded && !force)
            {
                return;
            }

            var resolved = ResolveLoadLocked();
            var next = new TodoSnapshot(
                Array.AsReadOnly(resolved.Items.ToArray()),
                current.Version + 1,
                IsLoaded: true,
                resolved.Health,
                resolved.Detail,
                resolved.Recovered);
            Volatile.Write(ref _snapshot, next);
            toNotify = next;

            if (resolved.Health == TodoStoreHealth.Healthy)
            {
                _log.Info(
                    $"待办数据加载完成：任务数={resolved.Items.Count}，来源={(resolved.Recovered ? "备份恢复" : "数据文件")}。");
            }
            else
            {
                _log.Warn($"待办数据加载完成：状态={resolved.Health}，任务数=0。");
            }
        }
        finally
        {
            _gate.Release();
        }

        if (toNotify is not null)
        {
            RaiseChanged(toNotify);
        }
    }

    private ResolvedLoad ResolveLoadLocked()
    {
        var disk = ReadDisk(_filePath);
        switch (disk.Status)
        {
            case DiskStatus.Ok:
                return new ResolvedLoad(disk.Items, TodoStoreHealth.Healthy, null, false);
            case DiskStatus.Missing:
                return new ResolvedLoad([], TodoStoreHealth.Healthy, null, false);
            case DiskStatus.UnsupportedVersion:
                return new ResolvedLoad([], TodoStoreHealth.UnsupportedVersion, UnsupportedReadOnlyMessage, false);
        }

        // 损坏：先隔离原文件，再校验备份并恢复；任何一步失败都保持只读，绝不用空库覆盖。
        var quarantined = TryQuarantineCorruptFile();
        if (quarantined && File.Exists(_backupPath))
        {
            var backup = ReadDisk(_backupPath);
            if (backup.Status == DiskStatus.Ok)
            {
                try
                {
                    RestoreBackupBytesToMain();
                    _log.Warn($"待办数据文件损坏：已隔离原文件，并从有效备份恢复，任务数={backup.Items.Count}。");
                    return new ResolvedLoad(backup.Items, TodoStoreHealth.Healthy, null, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
                {
                    _log.Warn($"待办数据从备份恢复失败：{ex.GetType().Name}");
                    return new ResolvedLoad(
                        [],
                        TodoStoreHealth.Corrupted,
                        Strings.store_corrupt_restore_failed.CurrentValue,
                        false);
                }
            }

            _log.Warn($"待办数据备份无效：状态={backup.Status}。");
        }

        var detail = quarantined
            ? Strings.store_corrupt_no_backup.CurrentValue
            : Strings.store_corrupt_cannot_quarantine.CurrentValue;
        return new ResolvedLoad([], TodoStoreHealth.Corrupted, detail, false);
    }

    private bool TryQuarantineCorruptFile()
    {
        try
        {
            var stamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var basePath = _filePath + ".corrupt-" + stamp;
            var target = basePath;
            for (var i = 1; File.Exists(target) && i < 1000; i++)
            {
                target = basePath + "-" + i.ToString(CultureInfo.InvariantCulture);
            }

            File.Move(_filePath, target);
            _log.Warn("待办数据文件损坏：原文件已隔离留存。");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            _log.Warn($"待办数据文件隔离失败：{ex.GetType().Name}");
            return false;
        }
    }

    private void RestoreBackupBytesToMain()
    {
        var bytes = File.ReadAllBytes(_backupPath);
        var tempPath = Path.Combine(_dataDirectory, "." + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            // 损坏的主文件已被移走；这里以不覆盖的方式放回。
            File.Move(tempPath, _filePath, overwrite: false);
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
                // 清理临时文件失败不影响原备份。
            }
        }
    }

    private T Mutate<T>(
        Func<List<TodoItem>, DateTimeOffset, MutationResult<T>> apply,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        TodoSnapshot? toNotify = null;
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            var snapshot = _snapshot;
            if (!snapshot.IsLoaded)
            {
                throw new TodoStoreException(TodoStoreError.StorageUnavailable, Strings.data_not_loaded_retry.CurrentValue);
            }

            if (snapshot.Health != TodoStoreHealth.Healthy)
            {
                throw new TodoStoreException(
                    TodoStoreError.StorageUnavailable,
                    snapshot.HealthDetail ?? CorruptReadOnlyMessage);
            }

            // 写锁内重读磁盘上的最新项，避免覆盖其他窗口或其他实例的较新修改。
            var disk = ReadDisk(_filePath);
            List<TodoItem> latest;
            if (disk.Status == DiskStatus.Ok)
            {
                latest = disk.Items;
            }
            else if (disk.Status == DiskStatus.Missing)
            {
                latest = [];
            }
            else if (disk.Status == DiskStatus.UnsupportedVersion)
            {
                var unhealthy = PublishLocked([], TodoStoreHealth.UnsupportedVersion, UnsupportedReadOnlyMessage, false, true);
                toNotify = unhealthy;
                throw new TodoStoreException(TodoStoreError.StorageUnavailable, UnsupportedReadOnlyMessage);
            }
            else
            {
                var unhealthy = PublishLocked([], TodoStoreHealth.Corrupted, CorruptReadOnlyMessage, false, true);
                toNotify = unhealthy;
                throw new TodoStoreException(TodoStoreError.StorageUnavailable, CorruptReadOnlyMessage);
            }

            if (!ItemsEqual(latest, snapshot.Items))
            {
                var refreshed = PublishLocked(latest, TodoStoreHealth.Healthy, null, false, true);
                toNotify = refreshed;
                _log.Info($"待办数据在写入前已同步磁盘较新内容：任务数={latest.Count}。");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var now = _timeProvider.GetUtcNow().ToUniversalTime();
            var result = apply(latest, now);
            if (!result.Changed)
            {
                return result.Value;
            }

            WriteItemsAtomic(result.Items, cancellationToken);
            var committed = PublishLocked(result.Items, TodoStoreHealth.Healthy, null, false, true);
            toNotify = committed;
            return result.Value;
        }
        finally
        {
            _gate.Release();
            if (toNotify is not null)
            {
                RaiseChanged(toNotify);
            }
        }
    }

    private TodoSnapshot PublishLocked(
        IReadOnlyList<TodoItem> items,
        TodoStoreHealth health,
        string? detail,
        bool recovered,
        bool isLoaded)
    {
        var previous = _snapshot;
        var next = new TodoSnapshot(
            Array.AsReadOnly(items.ToArray()),
            previous.Version + 1,
            isLoaded,
            health,
            detail,
            recovered);
        Volatile.Write(ref _snapshot, next);
        return next;
    }

    private void WriteItemsAtomic(IReadOnlyList<TodoItem> items, CancellationToken cancellationToken)
    {
        var document = new TodoDocumentDto
        {
            SchemaVersion = SchemaVersion,
            Items = new List<TodoItemDto?>(items.Count),
        };
        foreach (var item in items)
        {
            document.Items.Add(ToDto(item));
        }

        var tempPath = Path.Combine(_dataDirectory, "." + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(_filePath))
            {
                // 原子替换，并把上一版保留为 .bak。
                File.Replace(tempPath, _filePath, _backupPath, ignoreMetadataErrors: true);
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
            _log.Warn($"保存待办数据失败：{ex.GetType().Name}");
            throw new TodoStoreException(TodoStoreError.IoFailure, Strings.save_failed_permissions.CurrentValue, ex);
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

    private DiskRead ReadDisk(string path)
    {
        if (!File.Exists(path))
        {
            return new DiskRead(DiskStatus.Missing, [], null, 0);
        }

        byte[] bytes;
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                8192,
                FileOptions.SequentialScan);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            _log.Warn($"读取待办数据文件失败：{ex.GetType().Name}");
            return new DiskRead(DiskStatus.Corrupted, [], "read-error", 0);
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Corrupted("root-not-object");
            }

            if (!root.TryGetProperty("schemaVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var version))
            {
                return Corrupted("schemaVersion-missing");
            }

            if (version > SchemaVersion)
            {
                return new DiskRead(DiskStatus.UnsupportedVersion, [], null, version);
            }

            if (version < SchemaVersion)
            {
                return Corrupted("schemaVersion-unsupported");
            }

            var dto = JsonSerializer.Deserialize<TodoDocumentDto>(bytes, JsonOptions);
            if (dto is null || dto.Items is null)
            {
                return Corrupted("items-missing");
            }

            var items = new List<TodoItem>(dto.Items.Count);
            var ids = new HashSet<Guid>();
            foreach (var itemDto in dto.Items)
            {
                if (itemDto is null)
                {
                    return Corrupted("item-null");
                }

                if (!Guid.TryParse(itemDto.Id, out var id) || id == Guid.Empty || !ids.Add(id))
                {
                    return Corrupted("id-invalid");
                }

                var title = itemDto.Title?.Trim() ?? string.Empty;
                if (title.Length == 0 || title.Length > MaxTitleLength)
                {
                    return Corrupted("title-invalid");
                }

                if (!TryParseRequiredUtc(itemDto.CreatedUtc, out var created) ||
                    !TryParseRequiredUtc(itemDto.UpdatedUtc, out var updated))
                {
                    return Corrupted("timestamp-invalid");
                }

                if (!TryParseOptionalUtc(itemDto.RemindAtUtc, out var remindAt) ||
                    !TryParseOptionalUtc(itemDto.CompletedUtc, out var completedAt) ||
                    !TryParseOptionalUtc(itemDto.NotifiedForUtc, out var notifiedFor))
                {
                    return Corrupted("timestamp-invalid");
                }

                if (itemDto.Revision < 1)
                {
                    return Corrupted("revision-invalid");
                }

                items.Add(new TodoItem
                {
                    Id = id,
                    Title = title,
                    CreatedUtc = created,
                    UpdatedUtc = updated,
                    RemindAtUtc = remindAt,
                    CompletedUtc = completedAt,
                    NotifiedForUtc = notifiedFor,
                    Revision = itemDto.Revision,
                });
            }

            return new DiskRead(DiskStatus.Ok, items, null, SchemaVersion);
        }
        catch (JsonException)
        {
            return Corrupted("json-invalid");
        }
        catch (NotSupportedException)
        {
            return Corrupted("json-invalid");
        }
    }

    private DiskRead Corrupted(string reason)
    {
        _log.Warn($"待办数据文件校验失败：原因={reason}。");
        return new DiskRead(DiskStatus.Corrupted, [], reason, 0);
    }

    private static bool TryParseRequiredUtc(string? text, out DateTimeOffset value)
    {
        if (!TryParseUtc(text, out value))
        {
            return false;
        }

        return value != default;
    }

    private static bool TryParseOptionalUtc(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (text is null)
        {
            return true;
        }

        if (!TryParseUtc(text, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryParseUtc(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return false;
        }

        value = parsed.ToUniversalTime();
        return true;
    }

    private static TodoItemDto ToDto(TodoItem item) => new()
    {
        Id = item.Id.ToString("D"),
        Title = item.Title,
        CreatedUtc = FormatUtc(item.CreatedUtc),
        UpdatedUtc = FormatUtc(item.UpdatedUtc),
        RemindAtUtc = item.RemindAtUtc is { } r ? FormatUtc(r) : null,
        CompletedUtc = item.CompletedUtc is { } c ? FormatUtc(c) : null,
        NotifiedForUtc = item.NotifiedForUtc is { } n ? FormatUtc(n) : null,
        Revision = item.Revision,
    };

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private void RaiseChanged(TodoSnapshot snapshot)
    {
        var handlers = Changed?.GetInvocationList();
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<TodoSnapshot>)handler)(snapshot);
            }
            catch (Exception ex)
            {
                _log.Warn($"待办数据变更通知处理失败：{ex.GetType().Name}");
            }
        }
    }

    private static string NormalizeTitle(string? title)
    {
        var trimmed = title?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new TodoStoreException(TodoStoreError.Validation, Strings.title_required.CurrentValue);
        }

        if (trimmed.Length > MaxTitleLength)
        {
            throw new TodoStoreException(TodoStoreError.Validation, string.Format(Strings.title_too_long.CurrentValue, 200));
        }

        return trimmed;
    }

    private static int FindIndex(List<TodoItem> items, Guid id)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static List<TodoItem> Replace(List<TodoItem> items, int index, TodoItem updated)
    {
        var next = new List<TodoItem>(items);
        next[index] = updated;
        return next;
    }

    private static bool SameInstant(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Value.UtcTicks == right.Value.UtcTicks;
    }

    private static bool ItemsEqual(List<TodoItem> left, IReadOnlyList<TodoItem> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static TodoStoreException NotFound() =>
        new(TodoStoreError.NotFound, Strings.store_task_not_found.CurrentValue);

    private static TodoStoreException Stale() =>
        new(TodoStoreError.Stale, Strings.store_task_stale.CurrentValue);

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(TodoStore));
        }
    }

    private enum DiskStatus
    {
        Ok,
        Missing,
        Corrupted,
        UnsupportedVersion,
    }

    private sealed record DiskRead(DiskStatus Status, List<TodoItem> Items, string? Detail, int Version);

    private sealed record ResolvedLoad(List<TodoItem> Items, TodoStoreHealth Health, string? Detail, bool Recovered);

    private sealed record MutationResult<T>(List<TodoItem> Items, bool Changed, T Value);

    private sealed class TodoDocumentDto
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("items")]
        public List<TodoItemDto?>? Items { get; set; }
    }

    private sealed class TodoItemDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("createdUtc")]
        public string? CreatedUtc { get; set; }

        [JsonPropertyName("updatedUtc")]
        public string? UpdatedUtc { get; set; }

        [JsonPropertyName("remindAtUtc")]
        public string? RemindAtUtc { get; set; }

        [JsonPropertyName("completedUtc")]
        public string? CompletedUtc { get; set; }

        [JsonPropertyName("notifiedForUtc")]
        public string? NotifiedForUtc { get; set; }

        [JsonPropertyName("revision")]
        public int Revision { get; set; }
    }
}
