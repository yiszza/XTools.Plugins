using Todo.Services;

namespace TodoProbe;

internal static class SchedulerTests
{
    public static void Run(TestRunner runner)
    {
        ExactDueAndDedupe(runner);
        StartAfterLoadAndRestart(runner);
        FutureAndWithdrawnBeforeDue(runner);
        SnoozeTiming(runner);
        DowntimeMerged(runner);
        InFlightMerge(runner);
        DisplayFailureRetry(runner);
        MarkerFailureDedupeRetry(runner);
        ModificationDuringShow(runner);
    }

    private sealed class Ctx : IDisposable
    {
        public required TempDirectory Temp { get; init; }

        public required FakeTimeProvider Time { get; init; }

        public required ProbeLogger Log { get; init; }

        public required TodoStore Store { get; init; }

        public required RecordingNotifier Notifier { get; init; }

        public required ReminderScheduler Scheduler { get; init; }

        public void Dispose()
        {
            Scheduler.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Store.Dispose();
            Temp.Dispose();
        }
    }

    private static Ctx Create(FakeTimeProvider time)
    {
        var temp = new TempDirectory();
        var log = new ProbeLogger();
        var store = new TodoStore(temp.Path, log, time);
        store.Load();
        var notifier = new RecordingNotifier();
        var scheduler = new ReminderScheduler(store, notifier, time, log);
        return new Ctx { Temp = temp, Time = time, Log = log, Store = store, Notifier = notifier, Scheduler = scheduler };
    }

    private static void Check(TestRunner runner, string name, Func<Task> action) =>
        action().GetAwaiter().GetResult();

    private static void ExactDueAndDedupe(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        const string secretTitle = "秘密标题绝不进日志";
        var item = ctx.Store.Add(secretTitle, now);
        runner.Equal("调度间隔为 15 秒", 15000, ctx.Scheduler.CheckIntervalMs);

        Check(runner, "到期检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("到期项触发一次提醒", 1, ctx.Notifier.CallCount);
        var call = ctx.Notifier.Calls[0];
        runner.Check("卡片内容与计划时间正确", call.Count == 1 && call[0].ItemId == item.Id && call[0].Title == secretTitle
            && call[0].RemindAtUtc == now && call[0].Revision == 1);
        var after = ctx.Store.Current.Find(item.Id)!;
        runner.Equal("展示成功后 notifiedForUtc 等于计划时间", (DateTimeOffset?)now, after.NotifiedForUtc);
        runner.Equal("展示标记后 revision=2", 2, after.Revision);
        runner.Check("提醒后任务仍未完成", after.CompletedUtc is null && after.NotifiedForUtc == after.RemindAtUtc);

        for (var i = 0; i < 2; i++)
        {
            Check(runner, "重复检查", () => ctx.Scheduler.CheckOnceAsync());
        }

        runner.Equal("重复检查三次只出现一个提醒", 1, ctx.Notifier.CallCount);
        runner.Equal("重复检查不再改写标记", 2, ctx.Store.Current.Find(item.Id)!.Revision);

        // 新到期项只提醒新项。
        var second = ctx.Store.Add("第二项", now.AddMinutes(-1));
        Check(runner, "新增到期项检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("新增到期项再触发一次", 2, ctx.Notifier.CallCount);
        runner.Check("第二次展示只包含新到期项", ctx.Notifier.Calls[1].Count == 1 && ctx.Notifier.Calls[1][0].ItemId == second.Id);
        runner.Check("日志只含事件计数与错误类型，不含用户原文",
            ctx.Log.Messages.All(m => !m.Contains(secretTitle, StringComparison.Ordinal) && !m.Contains("第二项", StringComparison.Ordinal)),
            string.Join(" | ", ctx.Log.Messages));
    }

    private static void StartAfterLoadAndRestart(TestRunner runner)
    {
        var temp = new TempDirectory();
        try
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            var now = time.GetUtcNow();
            var log = new ProbeLogger();
            using (var seed = new TodoStore(temp.Path, log, time))
            {
                seed.Load();
                seed.Add("停机遗漏", now.AddMinutes(-45));
            }

            var store = new TodoStore(temp.Path, log, time);
            var notifier = new RecordingNotifier();
            var scheduler = new ReminderScheduler(store, notifier, time, log);
            scheduler.Start();
            var completed = TestRunner.WaitUntil(
                () => store.IsLoaded && notifier.CallCount == 1 && store.Current.Items.Count == 1 && store.Current.Items[0].NotifiedForUtc is not null,
                4000);
            runner.Check("后台加载完成后立即检查到期项（无需等待 15 秒）", completed,
                $"loaded={store.IsLoaded}, calls={notifier.CallCount}");
            if (completed)
            {
                var item = store.Current.Items[0];
                runner.Equal("启动补提醒写入 notifiedForUtc", (DateTimeOffset?)item.RemindAtUtc, item.NotifiedForUtc);
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            scheduler.DisposeAsync().AsTask().GetAwaiter().GetResult();
            sw.Stop();
            runner.Check("调度器释放取消循环并等待后台任务结束（<3 秒）", sw.ElapsedMilliseconds < 3000 && scheduler.LoopTask is null, $"{sw.ElapsedMilliseconds} ms");
            store.Dispose();

            // 正常重启：不重复提醒。
            using var store2 = new TodoStore(temp.Path, new ProbeLogger(), time);
            store2.Load();
            var notifier2 = new RecordingNotifier();
            var scheduler2 = new ReminderScheduler(store2, notifier2, time, new ProbeLogger());
            scheduler2.CheckOnceAsync().GetAwaiter().GetResult();
            runner.Equal("正常重启不重复提醒", 0, notifier2.CallCount);
            scheduler2.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            temp.Dispose();
        }
    }

    private static void FutureAndWithdrawnBeforeDue(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        var completed = ctx.Store.Add("提醒前完成", now.AddMinutes(5));
        var deleted = ctx.Store.Add("提醒前删除", now.AddMinutes(5));
        var moved = ctx.Store.Add("改到明天", now.AddMinutes(5));
        var nextDay = new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);
        ctx.Store.Complete(completed.Id, 1);
        ctx.Store.Delete(deleted.Id, 1);
        ctx.Store.Update(moved.Id, 1, "改到明天", nextDay);

        Check(runner, "未到期检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("未来任务不到点不提醒", 0, ctx.Notifier.CallCount);

        ctx.Time.Advance(TimeSpan.FromMinutes(6));
        Check(runner, "到点检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("提醒前完成 / 删除 / 改期的原计划均不弹窗", 0, ctx.Notifier.CallCount);

        ctx.Time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(6));
        Check(runner, "改期后的新时间检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("改期后的新时间到达时才提醒", 1, ctx.Notifier.CallCount);
        runner.Check("只提醒改期任务", ctx.Notifier.CallCount == 1 && ctx.Notifier.Calls[0].Count == 1 && ctx.Notifier.Calls[0][0].ItemId == moved.Id);
    }

    private static void SnoozeTiming(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        var item = ctx.Store.Add("稍后提醒任务", now.AddMinutes(-10));
        Check(runner, "首次到期检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("首次提醒触发一次", 1, ctx.Notifier.CallCount);

        var shownRev = ctx.Store.Current.Find(item.Id)!.Revision;
        ctx.Store.Snooze(item.Id, shownRev);
        ctx.Time.Advance(TimeSpan.FromMinutes(9));
        Check(runner, "推进 9 分钟检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("稍后提醒后 9 分钟不触发", 1, ctx.Notifier.CallCount);

        ctx.Time.Advance(TimeSpan.FromMinutes(1));
        Check(runner, "推进 10 分钟检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("稍后提醒后 10 分钟触发一次", 2, ctx.Notifier.CallCount);
        var second = ctx.Notifier.Calls[1];
        runner.Check("第二次提醒使用新的计划时间",
            second.Count == 1 && second[0].ItemId == item.Id && second[0].RemindAtUtc == now.AddMinutes(10));
        var stored = ctx.Store.Current.Find(item.Id)!;
        runner.Check("新计划通知标记记录新计划时间", stored.NotifiedForUtc == now.AddMinutes(10) && stored.CompletedUtc is null);

        ctx.Time.Advance(TimeSpan.FromMinutes(30));
        Check(runner, "继续推进检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("新计划只触发一次", 2, ctx.Notifier.CallCount);
    }

    private static void DowntimeMerged(TestRunner runner)
    {
        var temp = new TempDirectory();
        try
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            var now = time.GetUtcNow();
            var log = new ProbeLogger();
            using (var seed = new TodoStore(temp.Path, log, time))
            {
                seed.Load();
                seed.Add("停机遗漏-最早", now.AddHours(-3));
                seed.Add("停机遗漏-中间", now.AddMinutes(-30));
                seed.Add("停机遗漏-最近", now.AddMinutes(-5));
            }

            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            var notifier = new RecordingNotifier();
            var scheduler = new ReminderScheduler(store, notifier, time, new ProbeLogger());
            scheduler.CheckOnceAsync().GetAwaiter().GetResult();
            runner.Equal("停机错过三条只发起一次展示（合并为一个窗口）", 1, notifier.CallCount);
            var cards = notifier.Calls[0];
            runner.Check("合并窗口包含三条且按到期时间升序",
                cards.Count == 3
                && cards[0].Title == "停机遗漏-最早" && cards[1].Title == "停机遗漏-中间" && cards[2].Title == "停机遗漏-最近");
            runner.Check("合并展示后全部保留未完成状态",
                store.Current.Items.Count == 3 && store.Current.Items.All(i => i.CompletedUtc is null && i.NotifiedForUtc == i.RemindAtUtc));
            runner.Equal("合并展示不残留待写标记", 0, scheduler.PendingMarkerCount);

            scheduler.CheckOnceAsync().GetAwaiter().GetResult();
            runner.Equal("关闭合并窗后再次检查不重复提醒", 1, notifier.CallCount);
            scheduler.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            temp.Dispose();
        }
    }

    private static void InFlightMerge(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        ctx.Store.Add("合并请求", now.AddMinutes(-1));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ctx.Notifier.OnShow = async (_, ct) => await gate.Task.WaitAsync(ct).ConfigureAwait(false);

        var first = ctx.Scheduler.CheckOnceAsync();
        runner.Check("在途展示已开始", TestRunner.WaitUntil(() => ctx.Notifier.CallCount == 1, 2000));
        var second = ctx.Scheduler.CheckOnceAsync();
        Thread.Sleep(60);
        gate.SetResult();
        Task.WhenAll(first, second).GetAwaiter().GetResult();
        runner.Equal("并发的在途检查按 (id, remindAtUtc) 合并且不重复展示", 1, ctx.Notifier.CallCount);
        runner.Check("在途合并后已落盘标记", ctx.Store.Current.Items[0].NotifiedForUtc == ctx.Store.Current.Items[0].RemindAtUtc);
    }

    private static void DisplayFailureRetry(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        var item = ctx.Store.Add("展示失败重试", now.AddMinutes(-1));
        ctx.Notifier.ShowFailure = new InvalidOperationException("display failed");
        Check(runner, "展示失败检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("展示失败记录一次尝试", 1, ctx.Notifier.CallCount);
        var pending = ctx.Store.Current.Find(item.Id)!;
        runner.Check("展示失败保持待提醒不写标记", pending.NotifiedForUtc is null && pending.Revision == 1);
        runner.Equal("展示失败不进入去重队列", 0, ctx.Scheduler.PendingMarkerCount);

        ctx.Notifier.ShowFailure = null;
        Check(runner, "下一轮重试展示", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("展示恢复后下一轮重试成功", 2, ctx.Notifier.CallCount);
        runner.Equal("重试成功后写入标记", (DateTimeOffset?)item.RemindAtUtc, ctx.Store.Current.Find(item.Id)!.NotifiedForUtc);
        Check(runner, "再次检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("重试成功后不再重复", 2, ctx.Notifier.CallCount);
    }

    private static void MarkerFailureDedupeRetry(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        var item = ctx.Store.Add("标记写失败", now.AddMinutes(-2));
        var warningEvents = new List<string?>();
        ctx.Scheduler.PersistenceWarningChanged += () => warningEvents.Add(ctx.Scheduler.PersistenceWarning);

        using (var lockStream = new FileStream(ctx.Store.DataFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(runner, "标记写失败首轮", () => ctx.Scheduler.CheckOnceAsync());
            runner.Equal("展示成功但标记写失败：只展示一次", 1, ctx.Notifier.CallCount);
            runner.Equal("标记写失败进入待重试队列", 1, ctx.Scheduler.PendingMarkerCount);
            runner.Check("标记写失败提示保存异常", !string.IsNullOrEmpty(ctx.Scheduler.PersistenceWarning));
            runner.Check("标记写失败不影响展示后的任务状态", ctx.Store.Current.Find(item.Id)!.NotifiedForUtc is null);
            var warnings = ctx.Scheduler.PersistenceWarning;

            Check(runner, "标记写失败再次检查", () => ctx.Scheduler.CheckOnceAsync());
            runner.Equal("会话内去重：标记写失败后不重复弹提醒", 1, ctx.Notifier.CallCount);
            runner.Equal("待重试队列保持 1 项", 1, ctx.Scheduler.PendingMarkerCount);
            runner.Equal("保存异常提示保持", warnings, ctx.Scheduler.PersistenceWarning);
        }

        Check(runner, "解除占用后重试落盘", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("重试成功后清空待写队列", 0, ctx.Scheduler.PendingMarkerCount);
        runner.Check("重试成功后清除保存异常提示", ctx.Scheduler.PersistenceWarning is null);
        var stored = ctx.Store.Current.Find(item.Id)!;
        runner.Check("重试成功落盘 notifiedForUtc", stored.NotifiedForUtc == item.RemindAtUtc && stored.Revision == 2);
        runner.Equal("重试落盘过程不重复展示", 1, ctx.Notifier.CallCount);
        runner.Check("提示事件经历出现与清除", warningEvents.Count >= 2 && warningEvents[0] is not null && warningEvents[^1] is null,
            string.Join(" → ", warningEvents.Select(w => w is null ? "null" : "warning")));

        Check(runner, "落盘后再次检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("落盘后不再重复提醒", 1, ctx.Notifier.CallCount);
    }

    private static void ModificationDuringShow(TestRunner runner)
    {
        using var ctx = Create(FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30));
        var now = ctx.Time.GetUtcNow();
        var first = ctx.Store.Add("同时展示 A", now.AddMinutes(-2));
        var second = ctx.Store.Add("同时展示 B", now.AddMinutes(-1));
        ctx.Notifier.OnShow = (cards, _) =>
        {
            var target = cards.First(c => c.ItemId == second.Id);
            ctx.Store.Complete(target.ItemId, target.Revision);
            return Task.CompletedTask;
        };

        Check(runner, "展示期间任务被完成", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("合并展示一次", 1, ctx.Notifier.CallCount);
        runner.Equal("展示的卡片包含两项", 2, ctx.Notifier.Calls[0].Count);
        var storedFirst = ctx.Store.Current.Find(first.Id)!;
        var storedSecond = ctx.Store.Current.Find(second.Id)!;
        runner.Check("展示后仍待办的一项写入标记", storedFirst.NotifiedForUtc == first.RemindAtUtc);
        runner.Check("展示期间被完成的项不写提醒标记", storedSecond.CompletedUtc is not null && storedSecond.NotifiedForUtc is null);
        runner.Equal("展示期间被完成的项不进入待重试", 0, ctx.Scheduler.PendingMarkerCount);

        Check(runner, "再次检查", () => ctx.Scheduler.CheckOnceAsync());
        runner.Equal("已完成项不再提醒", 1, ctx.Notifier.CallCount);
    }
}
