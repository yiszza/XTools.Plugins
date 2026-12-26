using System.Text;
using System.Text.Json;
using Todo.Services;

namespace TodoProbe;

internal static class StoreTests
{
    public static void Run(TestRunner runner)
    {
        BasicCrudAndPersistence(runner);
        StateTransitions(runner);
        ConcurrencyAndStale(runner);
        WriteFailure(runner);
        Corruption(runner);
        Validation(runner);
    }

    private static void BasicCrudAndPersistence(TestRunner runner)
    {
        using var temp = new TempDirectory();
        var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
        var logger = new ProbeLogger();
        using var store = new TodoStore(temp.Path, logger, time);
        runner.Check("Load 前 Current.IsLoaded=false", !store.IsLoaded);
        store.Load();
        runner.Check("空目录 Load 后健康且为空", store.Current.IsLoaded && store.Current.Health == TodoStoreHealth.Healthy && store.Current.Items.Count == 0);
        runner.Check("Load 不创建数据文件", !File.Exists(temp.FilePath));

        var remind = new DateTimeOffset(2026, 12, 18, 11, 0, 0, TimeSpan.Zero);
        var added = store.Add("  买牛奶  ", remind);
        runner.Equal("新增标题会 Trim", "买牛奶", added.Title);
        runner.Equal("新增 revision=1", 1, added.Revision);
        runner.Equal("新增 createdUtc=now", time.GetUtcNow(), added.CreatedUtc);
        runner.Equal("新增 updatedUtc=now", time.GetUtcNow(), added.UpdatedUtc);
        runner.Equal("新增 remindAtUtc 转 UTC", remind, added.RemindAtUtc);
        runner.Check("新增默认未完成、未通知", added.CompletedUtc is null && added.NotifiedForUtc is null && !added.IsCompleted);
        runner.Check("新增生成非空 Guid", added.Id != Guid.Empty);
        runner.Check("首次写入无备份文件", !File.Exists(temp.BackupPath));
        runner.Check("目录中无残留临时文件",
            Directory.GetFiles(temp.Path).Select(Path.GetFileName).SequenceEqual([TodoStore.FileName]));

        // JSON 结构检查。
        using (var doc = JsonDocument.Parse(File.ReadAllText(temp.FilePath)))
        {
            var root = doc.RootElement;
            runner.Check("文件 schemaVersion=1", root.GetProperty("schemaVersion").GetInt32() == 1);
            var items = root.GetProperty("items");
            runner.Check("文件 items 数组含 1 项", items.GetArrayLength() == 1);
            var item = items[0];
            runner.Check("文件字段名齐全",
                item.TryGetProperty("id", out _) && item.TryGetProperty("title", out _)
                && item.TryGetProperty("createdUtc", out _) && item.TryGetProperty("updatedUtc", out _)
                && item.TryGetProperty("remindAtUtc", out _) && item.TryGetProperty("completedUtc", out _)
                && item.TryGetProperty("notifiedForUtc", out _) && item.TryGetProperty("revision", out _));
            runner.Equal("文件标题", "买牛奶", item.GetProperty("title").GetString());
            var created = item.GetProperty("createdUtc").GetString()!;
            var updated = item.GetProperty("updatedUtc").GetString()!;
            var remindText = item.GetProperty("remindAtUtc").GetString()!;
            runner.Check("文件时间为 UTC ISO 8601（Z 结尾）",
                created.EndsWith("Z", StringComparison.Ordinal) && updated.EndsWith("Z", StringComparison.Ordinal)
                && remindText.EndsWith("Z", StringComparison.Ordinal));
            runner.Equal("文件 createdUtc 值", "2026-12-18T10:30:00.0000000Z", created);
            runner.Equal("文件 remindAtUtc 值", "2026-12-18T11:00:00.0000000Z", remindText);
            runner.Check("文件 completedUtc / notifiedForUtc 为 null",
                item.GetProperty("completedUtc").ValueKind == JsonValueKind.Null
                && item.GetProperty("notifiedForUtc").ValueKind == JsonValueKind.Null);
        }

        runner.Check("日志不记录用户标题", logger.Messages.All(m => !m.Contains("买牛奶", StringComparison.Ordinal)),
            string.Join(" | ", logger.Messages));

        // 重启后记录保留。
        using (var restarted = new TodoStore(temp.Path, new ProbeLogger(), FakeTimeProvider.FixedAtLocal(2026, 12, 19, 8, 0)))
        {
            restarted.Load();
            runner.Equal("重启后任务数", 1, restarted.Current.Items.Count);
            var loaded = restarted.Current.Items[0];
            runner.Check("重启后字段一致", loaded.Id == added.Id && loaded.Title == "买牛奶" && loaded.Revision == 1
                && loaded.RemindAtUtc == remind && loaded.CreatedUtc == added.CreatedUtc);
        }

        // 标记通知：记录计划时间而不是展示时刻；仅改标题保留标记。
        time.Advance(TimeSpan.FromMinutes(7));
        runner.Equal("MarkNotified 成功", MarkNotifiedResult.Notified, store.MarkNotified(added.Id, remind));
        var notified = store.Current.Find(added.Id)!;
        runner.Equal("notifiedForUtc 记录计划时间而非展示时刻", (DateTimeOffset?)remind, notified.NotifiedForUtc);
        runner.Equal("MarkNotified 后 revision=2", 2, notified.Revision);
        using (var doc = JsonDocument.Parse(File.ReadAllText(temp.FilePath)))
        {
            var item = doc.RootElement.GetProperty("items")[0];
            runner.Equal("文件 notifiedForUtc 等于计划时间", "2026-12-18T11:00:00.0000000Z", item.GetProperty("notifiedForUtc").GetString());
        }

        runner.Equal("重复 MarkNotified 不再写入", MarkNotifiedResult.NotApplicable, store.MarkNotified(added.Id, remind));
        runner.Equal("重复 MarkNotified 不改 revision", 2, store.Current.Find(added.Id)!.Revision);

        var titled = store.Update(added.Id, 2, "买牛奶（低脂）", remind);
        runner.Equal("仅改标题 revision=3", 3, titled.Revision);
        runner.Equal("仅改标题保留通知标记", (DateTimeOffset?)remind, titled.NotifiedForUtc);
        runner.Equal("仅改标题保留提醒时间", (DateTimeOffset?)remind, titled.RemindAtUtc);

        var noChange = store.Update(added.Id, 3, "买牛奶（低脂）", remind);
        runner.Equal("无实际变化的更新不递增 revision", 3, noChange.Revision);

        ExpectError(runner, "过期 revision 更新被拒绝", TodoStoreError.Stale, () => store.Update(added.Id, 2, "旧值", remind));
        runner.Equal("过期更新不覆盖较新标题", "买牛奶（低脂）", store.Current.Find(added.Id)!.Title);

        // 改提醒时间清空标记并保留上一版备份。
        var beforeChange = File.ReadAllBytes(temp.FilePath);
        var newRemind = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var rescheduled = store.Update(added.Id, 3, "买牛奶（低脂）", newRemind);
        runner.Equal("改提醒时间 revision=4", 4, rescheduled.Revision);
        runner.Check("改提醒时间清空通知标记", rescheduled.NotifiedForUtc is null);
        runner.Check("原子替换后保留上一版为 .bak", File.Exists(temp.BackupPath) && File.ReadAllBytes(temp.BackupPath).SequenceEqual(beforeChange));

        store.MarkNotified(added.Id, newRemind);
        var cancelledRemind = store.Update(added.Id, 5, "买牛奶（低脂）", null);
        runner.Equal("取消提醒后 revision=6", 6, cancelledRemind.Revision);
        runner.Check("取消提醒清空时间与标记", cancelledRemind.RemindAtUtc is null && cancelledRemind.NotifiedForUtc is null);

        // 完成。
        time.Advance(TimeSpan.FromMinutes(1));
        var completed = store.Complete(added.Id, 6);
        runner.Equal("完成写入 completedUtc=now", time.GetUtcNow(), completed.CompletedUtc);
        runner.Equal("完成后 revision=7", 7, completed.Revision);
        var completedAgain = store.Complete(added.Id, 7);
        runner.Check("重复完成幂等", completedAgain.Revision == 7 && completedAgain.CompletedUtc == completed.CompletedUtc);
        ExpectError(runner, "过期 revision 完成被拒绝", TodoStoreError.Stale, () => store.Complete(added.Id, 6));

        // 删除。
        ExpectError(runner, "过期 revision 删除被拒绝", TodoStoreError.Stale, () => store.Delete(added.Id, 6));
        runner.Check("过期删除不删除任务", store.Current.Find(added.Id) is not null);
        store.Delete(added.Id, 7);
        runner.Check("删除后内存快照移除", store.Current.Find(added.Id) is null);
        ExpectError(runner, "再次删除返回 NotFound", TodoStoreError.NotFound, () => store.Delete(added.Id, 7));
        using (var reloaded = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            reloaded.Load();
            runner.Check("删除后重启不再出现", reloaded.Current.Items.Count == 0);
        }
    }

    private static void StateTransitions(TestRunner runner)
    {
        using var temp = new TempDirectory();
        var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
        using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
        store.Load();
        var now = time.GetUtcNow();

        // 未来提醒：完成后恢复保留。
        var future = store.Add("未来提醒", now.AddMinutes(30));
        var futureCompleted = store.Complete(future.Id, 1);
        var restoredFuture = store.Restore(future.Id, futureCompleted.Revision);
        runner.Check("恢复：未来提醒保留且不清标记",
            !restoredFuture.ReminderCleared && restoredFuture.Item.CompletedUtc is null
            && restoredFuture.Item.RemindAtUtc == future.RemindAtUtc && restoredFuture.Item.Revision == 3);

        // 原提醒已过：恢复时清掉提醒时间与标记并告知调用方。
        var past = store.Add("过期提醒", now.AddMinutes(5));
        store.MarkNotified(past.Id, past.RemindAtUtc!.Value);
        var pastRev = store.Current.Find(past.Id)!.Revision;
        time.Advance(TimeSpan.FromMinutes(10));
        var pastCompleted = store.Complete(past.Id, pastRev);
        var restoredPast = store.Restore(past.Id, pastCompleted.Revision);
        runner.Check("恢复：已过提醒被清除并提示",
            restoredPast.ReminderCleared && restoredPast.Item.RemindAtUtc is null
            && restoredPast.Item.NotifiedForUtc is null && restoredPast.Item.CompletedUtc is null);

        // 提醒前完成，到点后恢复也会清理过期提醒。
        var beforeDue = store.Add("提前完成", time.GetUtcNow().AddMinutes(3));
        var beforeCompleted = store.Complete(beforeDue.Id, 1);
        time.Advance(TimeSpan.FromMinutes(5));
        var restoredBeforeDue = store.Restore(beforeDue.Id, beforeCompleted.Revision);
        runner.Check("提前完成且到点后恢复清除提醒", restoredBeforeDue.ReminderCleared && restoredBeforeDue.Item.RemindAtUtc is null);

        // 稍后提醒：当前 UTC + 10 分钟，清空标记。
        var snoozeTime = time.GetUtcNow();
        var snoozeItem = store.Add("稍后提醒", snoozeTime.AddMinutes(-5));
        store.MarkNotified(snoozeItem.Id, snoozeItem.RemindAtUtc!.Value);
        var snoozeRev = store.Current.Find(snoozeItem.Id)!.Revision;
        var snoozed = store.Snooze(snoozeItem.Id, snoozeRev);
        runner.Equal("稍后提醒设为当前 UTC + 10 分钟", (DateTimeOffset?)snoozeTime.AddMinutes(10), snoozed.RemindAtUtc);
        runner.Check("稍后提醒清空通知标记", snoozed.NotifiedForUtc is null && !snoozed.IsCompleted);
        var completedItem = store.Add("已完成不可稍后", null);
        var completedDone = store.Complete(completedItem.Id, 1);
        ExpectError(runner, "已完成任务不允许稍后提醒", TodoStoreError.Stale, () => store.Snooze(completedItem.Id, completedDone.Revision));

        // 清除标记条件：完成或改时间后的旧计划 MarkNotified 不再写入。
        runner.Equal("完成项 MarkNotified 返回 NotApplicable", MarkNotifiedResult.NotApplicable, store.MarkNotified(past.Id, now.AddMinutes(5)));
        var changed = store.Add("改期", now.AddMinutes(20));
        store.Update(changed.Id, 1, "改期", now.AddMinutes(40));
        runner.Equal("改期后旧计划 MarkNotified 返回 NotApplicable", MarkNotifiedResult.NotApplicable, store.MarkNotified(changed.Id, now.AddMinutes(20)));
        runner.Equal("改期后新计划 MarkNotified 成功", MarkNotifiedResult.Notified, store.MarkNotified(changed.Id, now.AddMinutes(40)));

        // 写入文件后再读取，确认状态持久化。
        using var reloaded = new TodoStore(temp.Path, new ProbeLogger(), time);
        reloaded.Load();
        var reloadedSnooze = reloaded.Current.Find(snoozeItem.Id)!;
        runner.Check("稍后提醒状态重启后保留", reloadedSnooze.RemindAtUtc == snoozeTime.AddMinutes(10) && reloadedSnooze.NotifiedForUtc is null);
    }

    private static void ConcurrencyAndStale(TestRunner runner)
    {
        using var temp = new TempDirectory();
        var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
        using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
        store.Load();

        // 同一实例并发新增全部落盘。
        var tasks = Enumerable.Range(0, 24)
            .Select(i => Task.Run(() => store.Add("并发-" + i, null)))
            .ToArray();
        Task.WaitAll(tasks);
        runner.Equal("同一实例 24 个并发新增全部保留", 24, store.Current.Items.Count);
        runner.Equal("并发新增 id 唯一", 24, store.Current.Items.Select(i => i.Id).Distinct().Count());
        using (var verify = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            verify.Load();
            runner.Equal("并发新增重启后仍为 24 条", 24, verify.Current.Items.Count);
        }

        // 两个实例共享同一文件：写入前重读磁盘，不覆盖对方较新修改。
        using var storeA = new TodoStore(temp.Path, new ProbeLogger(), time);
        using var storeB = new TodoStore(temp.Path, new ProbeLogger(), time);
        storeA.Load();
        storeB.Load();

        var itemA = storeA.Add("A 的任务", null);
        var itemB = storeB.Add("B 的任务", null);
        runner.Check("B 写入前重读磁盘并保留 A 的新增", storeB.Current.Items.Any(i => i.Id == itemA.Id) && storeB.Current.Items.Count == 26);
        var reloadA = new TodoStore(temp.Path, new ProbeLogger(), time);
        reloadA.Load();
        runner.Check("文件同时包含 A 与 B 的任务", reloadA.Current.Items.Any(i => i.Id == itemA.Id) && reloadA.Current.Items.Any(i => i.Id == itemB.Id));

        // B 完成 itemB 后，A 用旧 revision 尝试修改必须失败且不覆盖 B。
        var bCompleted = storeB.Complete(itemB.Id, 1);
        ExpectError(runner, "另一实例用旧 revision 完成被拒绝", TodoStoreError.Stale, () => storeA.Complete(itemB.Id, 1));
        using (var check = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            check.Load();
            var stored = check.Current.Find(itemB.Id)!;
            runner.Check("B 的完成修改未被覆盖", stored.CompletedUtc == bCompleted.CompletedUtc && stored.Revision == 2);
        }

        // A 修改自己的任务时保留 B 的较新修改。
        var updatedA = storeA.Update(itemA.Id, 1, "A 的任务（改）", null);
        runner.Equal("A 在并发后仍可更新自己的任务", "A 的任务（改）", updatedA.Title);
        using (var check = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            check.Load();
            runner.Check("并发更新保留 B 的完成状态", check.Current.Find(itemB.Id)!.CompletedUtc == bCompleted.CompletedUtc);
            runner.Equal("并发更新保存 A 的新标题", "A 的任务（改）", check.Current.Find(itemA.Id)!.Title);
        }

        // 外部较新修改：旧快照写入前会先同步磁盘。
        var externalNew = storeB.Update(itemA.Id, updatedA.Revision, "外部新标题", null);
        ExpectError(runner, "外部更新后旧 revision 更新被拒绝", TodoStoreError.Stale, () => storeA.Update(itemA.Id, updatedA.Revision, "旧标题", null));
        using (var check = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            check.Load();
            runner.Equal("外部较新修改未被覆盖", "外部新标题", check.Current.Find(itemA.Id)!.Title);
            runner.Equal("外部修改 revision 保持", externalNew.Revision, check.Current.Find(itemA.Id)!.Revision);
        }
    }

    private static void WriteFailure(TestRunner runner)
    {
        using var temp = new TempDirectory();
        var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
        var logger = new ProbeLogger();
        using var store = new TodoStore(temp.Path, logger, time);
        store.Load();
        var first = store.Add("保留旧数据", null);
        var bytesBefore = File.ReadAllBytes(temp.FilePath);
        var versionBefore = store.Current.Version;

        using (var lockStream = new FileStream(temp.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ExpectError(runner, "目标文件被占用时保存失败返回 IoFailure", TodoStoreError.IoFailure, () => store.Add("不应保存", null));
            runner.Check("写入失败后旧快照保持不变",
                store.Current.Items.Count == 1 && store.Current.Items[0].Id == first.Id && store.Current.Version == versionBefore);
            runner.Check("写入失败后旧文件字节不变", File.ReadAllBytes(temp.FilePath).SequenceEqual(bytesBefore));
            runner.Check("写入失败后不残留临时文件",
                Directory.GetFiles(temp.Path).Select(Path.GetFileName).OrderBy(x => x).SequenceEqual(new[] { TodoStore.FileName }.OrderBy(x => x)));
        }

        // 解除占用后重试成功，旧数据仍在。
        var second = store.Add("重试成功", null);
        runner.Check("解除占用后重试成功且保留旧数据",
            store.Current.Items.Select(i => i.Id).OrderBy(x => x).SequenceEqual(new[] { first.Id, second.Id }.OrderBy(x => x)));
        using (var verify = new TodoStore(temp.Path, new ProbeLogger(), time))
        {
            verify.Load();
            runner.Equal("重试后文件包含两条任务", 2, verify.Current.Items.Count);
        }

        // 更新失败同样保留旧状态与旧文件。
        var bytesBeforeUpdate = File.ReadAllBytes(temp.FilePath);
        using (var lockStream = new FileStream(temp.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ExpectError(runner, "更新时写入失败返回 IoFailure", TodoStoreError.IoFailure,
                () => store.Update(first.Id, 1, "不应生效", null));
            runner.Equal("更新失败后内存标题不变", "保留旧数据", store.Current.Find(first.Id)!.Title);
            runner.Check("更新失败后文件字节不变", File.ReadAllBytes(temp.FilePath).SequenceEqual(bytesBeforeUpdate));
        }
    }

    private static void Corruption(TestRunner runner)
    {
        // 损坏主文件 + 有效备份：隔离损坏文件并从备份恢复。
        using (var temp = new TempDirectory())
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            using (var store = new TodoStore(temp.Path, new ProbeLogger(), time))
            {
                store.Load();
                store.Add("第一版", null); // main=第一版，无备份
                store.Add("第二版", null); // main=第一、二版，backup=第一版
            }

            const string corruptText = "{ this is not valid json";
            File.WriteAllText(temp.FilePath, corruptText, new UTF8Encoding(false));
            using var recovered = new TodoStore(temp.Path, new ProbeLogger(), time);
            recovered.Load();
            var quarantine = Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*");
            runner.Check("损坏主文件已隔离留存", quarantine.Length == 1 && File.ReadAllText(quarantine[0]) == corruptText);
            runner.Check("校验备份后自动恢复为健康状态",
                recovered.Current.Health == TodoStoreHealth.Healthy && recovered.Current.IsLoaded && recovered.Current.RecoveredFromBackup
                && recovered.Current.Items.Count == 1 && recovered.Current.Items[0].Title == "第一版");
            runner.Check("恢复后主文件重新有效", File.Exists(temp.FilePath) && IsValidDocument(File.ReadAllText(temp.FilePath)));
            runner.Check("备份文件仍保留", File.Exists(temp.BackupPath));

            // 恢复后允许继续写入，并清除恢复标记。
            var added = recovered.Add("恢复后新增", null);
            runner.Check("从备份恢复后可继续写入", recovered.Current.Find(added.Id) is not null && !recovered.Current.RecoveredFromBackup && recovered.Current.Items.Count == 2);
        }

        // 损坏且无备份：隔离留存，只读，不用空库覆盖。
        using (var temp = new TempDirectory())
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            const string corruptText = "{\"schemaVersion\":1,\"items\":[{\"id\":\"broken\"}]}";
            File.WriteAllText(temp.FilePath, corruptText, new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            runner.Check("损坏且无备份：状态为 Corrupted 且已加载（只读）",
                store.Current.IsLoaded && store.Current.Health == TodoStoreHealth.Corrupted && store.Current.Items.Count == 0
                && !string.IsNullOrEmpty(store.Current.HealthDetail));
            var quarantine = Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*");
            runner.Check("损坏文件被隔离留存", quarantine.Length == 1 && File.ReadAllText(quarantine[0]) == corruptText);
            ExpectError(runner, "损坏只读状态下新增被拒绝", TodoStoreError.StorageUnavailable, () => store.Add("空库覆盖", null));
            runner.Check("损坏只读状态下没有创建空主文件", !File.Exists(temp.FilePath));
            runner.Check("隔离文件仍保留", File.Exists(quarantine[0]) && File.ReadAllText(quarantine[0]) == corruptText);
        }

        // 损坏 + 无效备份：仍只读，不覆盖无效备份。
        using (var temp = new TempDirectory())
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            File.WriteAllText(temp.FilePath, "not-json-main", new UTF8Encoding(false));
            File.WriteAllText(temp.BackupPath, "not-json-backup", new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            runner.Check("损坏且备份无效：Corrupted", store.Current.Health == TodoStoreHealth.Corrupted);
            runner.Check("无效备份保持原样", File.ReadAllText(temp.BackupPath) == "not-json-backup");
            ExpectError(runner, "损坏且备份无效：写入被拒绝", TodoStoreError.StorageUnavailable, () => store.Add("x", null));
            runner.Check("主文件已隔离且未写回", !File.Exists(temp.FilePath) && Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*").Length == 1);
        }

        // 未知版本：只读、不隔离、不覆盖。
        using (var temp = new TempDirectory())
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            const string future = "{\"schemaVersion\":2,\"items\":[],\"futureField\":true}";
            File.WriteAllText(temp.FilePath, future, new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            runner.Check("未知版本进入只读状态",
                store.Current.IsLoaded && store.Current.Health == TodoStoreHealth.UnsupportedVersion && !string.IsNullOrEmpty(store.Current.HealthDetail));
            runner.Check("未知版本文件未被隔离或改写", File.ReadAllText(temp.FilePath) == future && Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*").Length == 0);
            ExpectError(runner, "未知版本拒绝新增", TodoStoreError.StorageUnavailable, () => store.Add("x", null));
            ExpectError(runner, "未知版本拒绝 Reload 之外的写入", TodoStoreError.StorageUnavailable, () => store.Add("y", null));
            runner.Check("未知版本写入被拒后文件仍不变", File.ReadAllText(temp.FilePath) == future);
        }

        // 损坏隔离文件名唯一，不覆盖旧隔离文件。
        using (var temp = new TempDirectory())
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            File.WriteAllText(temp.Path + "/" + TodoStore.FileName + ".corrupt-20261218-103000", "older");
            File.WriteAllText(temp.FilePath, "bad", new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            var quarantine = Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*");
            runner.Check("重复时间戳的隔离文件不互相覆盖", quarantine.Length == 2 && File.ReadAllText(quarantine.First(f => f.EndsWith("103000", StringComparison.Ordinal))) == "older");
        }
    }

    private static void Validation(TestRunner runner)
    {
        var cases = new (string Name, string Json)[]
        {
            ("非 JSON", "not json"),
            ("根不是对象", "[]"),
            ("缺少 schemaVersion", "{\"items\":[]}"),
            ("schemaVersion=0", "{\"schemaVersion\":0,\"items\":[]}"),
            ("items 缺失", "{\"schemaVersion\":1}"),
            ("item 为空", "{\"schemaVersion\":1,\"items\":[null]}"),
            ("id 无效", "{\"schemaVersion\":1,\"items\":[{\"id\":\"nope\",\"title\":\"x\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}"),
            ("id 重复", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"a\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1},{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"b\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}"),
            ("空标题", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"   \",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}"),
            ("标题过长", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"" + new string('甲', 201) + "\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}"),
            ("时间格式无效", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"a\",\"createdUtc\":\"yesterday\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}"),
            ("revision=0", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"a\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":0}]}"),
            ("remindAtUtc 无效", "{\"schemaVersion\":1,\"items\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"title\":\"a\",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"remindAtUtc\":\"\",\"revision\":1}]}"),
        };

        foreach (var (name, json) in cases)
        {
            using var temp = new TempDirectory();
            File.WriteAllText(temp.FilePath, json, new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
            store.Load();
            runner.Check($"校验失败判为损坏：{name}",
                store.Current.Health == TodoStoreHealth.Corrupted && Directory.GetFiles(temp.Path, TodoStore.FileName + ".corrupt-*").Length == 1);
        }

        // 可选字段缺省与标题 Trim 的合法文件。
        using (var temp = new TempDirectory())
        {
            var id = Guid.NewGuid().ToString("D");
            var json = "{\"schemaVersion\":1,\"items\":[{\"id\":\"" + id + "\",\"title\":\"  最小记录  \",\"createdUtc\":\"2026-12-18T10:30:00Z\",\"updatedUtc\":\"2026-12-18T10:30:00Z\",\"revision\":1}]}";
            File.WriteAllText(temp.FilePath, json, new UTF8Encoding(false));
            using var store = new TodoStore(temp.Path, new ProbeLogger(), FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
            store.Load();
            var item = store.Current.Items.FirstOrDefault();
            runner.Check("缺省可选字段的最小合法记录可加载且标题 Trim",
                store.Current.Health == TodoStoreHealth.Healthy && item is not null && item.Title == "最小记录"
                && item.RemindAtUtc is null && item.CompletedUtc is null && item.NotifiedForUtc is null);
        }
    }

    private static bool IsValidDocument(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.GetProperty("schemaVersion").GetInt32() == 1 && doc.RootElement.GetProperty("items").GetArrayLength() == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void ExpectError(TestRunner runner, string name, TodoStoreError kind, Action action)
    {
        try
        {
            action();
            runner.Check(name, false, "未抛出异常");
        }
        catch (TodoStoreException ex)
        {
            runner.Check(name, ex.Kind == kind, $"kind={ex.Kind}, message={ex.Message}");
        }
        catch (Exception ex)
        {
            runner.Check(name, false, "异常类型=" + ex.GetType().Name);
        }
    }
}
