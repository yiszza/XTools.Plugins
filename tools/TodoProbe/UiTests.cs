using System.Diagnostics;
using Todo.Services;
using Todo.Views;
using XTools.Contracts;

namespace TodoProbe;

internal static class UiTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        UiPump.RunAsync(async () =>
        {
            try { await new Suite(runner).RunAsync(); }
            catch (Exception ex) { runner.Check("AwAUI 界面测试异常", false, ex.ToString()); }
        });
    }

    public static int RunScreenshots(string outputDirectory, string workspace)
    {
        Directory.CreateDirectory(outputDirectory);
        var code = 0;
        UiPump.RunAsync(async () =>
        {
            try
            {
                using var temp = new TempDirectory("todo-shots-");
                var time = FakeTimeProvider.FixedAtLocal(2026, 12, 29, 9, 0);
                using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
                store.Load();
                var t1 = store.Add("写季度汇报", new DateTimeOffset(2026, 12, 29, 2, 0, 0, TimeSpan.Zero));
                var t2 = store.Add("确认设计稿", new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
                store.Add("给妈妈打电话", null);

                using var host = new HeadlessTodoHost(760, 540, true, UiPump.Dispatcher);
                UiPump.FrameTick = () => host.Host.RunFrame();
                var layout = new TodoLayout(CreateLayoutContext(), store, null, time, string.Empty);
                host.MountLayout(layout);
                await Task.Delay(80);
                host.SaveScreenshot(System.IO.Path.Combine(outputDirectory, "todo-main-dark.png"));
                host.SetTheme(false);
                await Task.Delay(40);
                host.SaveScreenshot(System.IO.Path.Combine(outputDirectory, "todo-main-light.png"));
                layout.View.SetAddTitle("预填的新任务");
                await layout.DisposeAsync();

                var reminderCards = new List<ReminderCardItem>
                {
                    new() { Key = ReminderCardKey.Create(t1.Id, t1.RemindAtUtc!.Value), ItemId = t1.Id, RemindAtUtc = t1.RemindAtUtc.Value, Revision = t1.Revision, Title = t1.Title, DueText = "已到期 · 2026-12-29 10:00", IsOverdue = true },
                    new() { Key = ReminderCardKey.Create(t2.Id, t2.RemindAtUtc!.Value), ItemId = t2.Id, RemindAtUtc = t2.RemindAtUtc.Value, Revision = t2.Revision, Title = t2.Title, DueText = "计划提醒 · 2026-12-29 18:00" },
                };
                var reminderView = new ReminderWindowView(reminderCards, _ => { }, _ => { }, _ => { }, () => { });
                host.Unmount();
                host.SetTheme(true);
                host.Host.Mount(new ReminderWindowView(reminderCards, _ => { }, _ => { }, _ => { }, () => { }));
                await Task.Delay(50);
                host.SaveScreenshot(System.IO.Path.Combine(outputDirectory, "todo-reminder-dark.png"));
                UiPump.FrameTick = null;
                Console.WriteLine($"Todo 截图已保存到 {outputDirectory}");
            }
            catch (Exception ex) { Console.WriteLine(ex); code = 1; }
        });
        return code;
    }

    private static ProbeLayoutContext CreateLayoutContext()
    {
        var plugin = new ProbePluginContext("todo", AppContext.BaseDirectory, TempDirectoryPath(), UiPump.Dispatcher);
        return new ProbeLayoutContext(plugin, UiPump.Dispatcher, "tasks");
    }

    private static string TempDirectoryPath() => Path.Combine(Path.GetTempPath(), "todo-ui-" + Guid.NewGuid().ToString("N"));

    private sealed class Suite
    {
        private readonly TestRunner _runner;
        private HeadlessTodoHost? _host;

        public Suite(TestRunner runner) => _runner = runner;

        public async Task RunAsync()
        {
            using var temp = new TempDirectory("todo-ui-main-");
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 29, 10, 0);
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            var nowUtc = time.GetUtcNow();
            _host = new HeadlessTodoHost(760, 540, false, UiPump.Dispatcher);
            UiPump.FrameTick = () => _host.Host.RunFrame();
            var draft = Mount(store, time, string.Empty).View;
            var examples = _host.MountedByClass("td-example-chip");
            _runner.Equal("空列表显示五个示例", 5, examples.Count);
            _host.Host.Root.Input.DispatchClick(examples[3]);
            await PumpDelayAsync(40);
            _runner.Check("示例仅预填相对提醒，不直接保存", draft.AddTitle == "休息" && draft.AddTime == "10:15" && store.Current.Items.Count == 0);
            _runner.Check("已有草稿时示例不可覆盖输入", _host.MountedByClass("td-example-chip").All(e => e.IsDisabled));
            _runner.Check("英文示例可解析", DraftParser.ParseDraft("Team meeting @tomorrow 09:00", time).LocalRemindDateTime == new DateTime(2026, 12, 30, 9, 0, 0));
            var first = store.Add("写周报", nowUtc.AddMinutes(30));
            var second = store.Add("买牛奶", null);

            var layout = Mount(store, time, string.Empty);
            var view = layout.View;
            _runner.Equal("面板初始未完成行数", 2, view.Rows.Count);
            _runner.Equal("面板未完成标签计数", "未完成 2", view.UnfinishedLabel);
            _runner.Check("AwAUI 面板 DOM 已挂载", _host.MountedByClass("td-root").Count == 1 && _host.MountedByClass("td-row").Count == 2);

            // Real input + DOM save button.
            var titleInputs = _host.MountedByClass("td-add-title-input");
            _runner.Equal("找到新增标题输入节点", 1, titleInputs.Count);
            ((AwAUI.UI.InputElement)titleInputs[0]).Focus();
            _host.Host.Root.Input.DispatchTextInput("DOM 任务");
            await PumpDelayAsync(40);
            _runner.Equal("真实文本输入进入草稿", "DOM 任务", view.AddTitle);
            ClickDom("td-add-save-btn");
            _runner.Check("DOM 点击新增后任务落库", await WaitAsync(() => store.Current.Items.Any(i => i.Title == "DOM 任务") && view.AddTitle.Length == 0));
            _runner.Check("保存后草稿清空", view.AddTitle.Length == 0);

            // Prefill invalid relative reminder and keep plain text.
            var prefillLayout = Mount(store, time, "提醒 休息 @+abc");
            _runner.Check("无效相对时间预填显示错误", prefillLayout.View.AddError.Length > 0 && prefillLayout.View.AddTitle.Length > 0);
            prefillLayout.View.KeepPlain();
            _runner.Check("保留为普通文本清除日期时间与错误", prefillLayout.View.AddDate.Length == 0 && prefillLayout.View.AddTime.Length == 0 && prefillLayout.View.AddError.Length == 0);
            prefillLayout.View.SetAddTitle("纯文本备忘");
            await prefillLayout.View.SubmitAddAsync();
            _runner.Check("普通文本可保存", store.Current.Items.Any(i => i.Title == "纯文本备忘" && i.RemindAtUtc is null));

            var filterLayout = Mount(store, time, "todo");
            filterLayout.OnSearchTextChanged("买牛奶");
            _runner.Equal("宿主搜索框只筛选标题", 1, filterLayout.View.Rows.Count);
            filterLayout.OnSearchTextChanged(string.Empty);

            // Complete, switch tabs, restore.
            await filterLayout.View.CompleteItemAsync(first);
            _runner.Check("完成后原任务标记完成", store.Current.Find(first.Id)!.CompletedUtc is not null);
            filterLayout.View.SelectTab(TodoTab.Completed);
            _runner.Check("已完成标签显示已完成项", filterLayout.View.Rows.Any(r => r.ItemId == first.Id && r.Completed));
            var completedRow = filterLayout.View.Rows.First(r => r.ItemId == first.Id);
            await filterLayout.View.RestoreItemAsync(completedRow.Item);
            filterLayout.View.SelectTab(TodoTab.Unfinished);
            _runner.Check("恢复后回到未完成列表", filterLayout.View.Rows.Any(r => r.ItemId == first.Id));

            // Delete confirm and cancel/confirm.
            filterLayout.View.RequestDelete(second.Id);
            _runner.Check("删除先进入确认态", filterLayout.View.Rows.First(r => r.ItemId == second.Id).ConfirmingDelete);
            filterLayout.View.CancelDelete(second.Id);
            _runner.Check("取消删除保留任务", !filterLayout.View.Rows.First(r => r.ItemId == second.Id).ConfirmingDelete);
            filterLayout.View.RequestDelete(second.Id);
            await filterLayout.View.DeleteItemAsync(second);
            _runner.Check("确认删除移除任务", store.Current.Find(second.Id) is null);

            // Inline edit saves and store conflict cancels.
            filterLayout.View.BeginEditById(first.Id);
            await PumpDelayAsync(30);
            _host.PumpFrames();
            _runner.Check("就地编辑节点挂载", filterLayout.View.Editing is not null && _host.MountedByClass("td-edit-panel").Count == 1);
            filterLayout.View.SetEditTitle("写周报（已修改）");
            filterLayout.View.SetEditDate("2026-12-29");
            filterLayout.View.SetEditTime("16:20");
            await filterLayout.View.SubmitEditAsync();
            _runner.Check("就地编辑保存成功", store.Current.Find(first.Id)!.Title == "写周报（已修改）");

            filterLayout.View.BeginEditById(first.Id);
            var current = store.Current.Find(first.Id)!;
            store.Update(current.Id, current.Revision, "外部修改", current.RemindAtUtc);
            _runner.Check("外部并发修改取消当前编辑并提示", filterLayout.View.Editing is null && filterLayout.View.StatusMessage.Length > 0);

            // Unmount and verify dispose state.
            var disposeLayout = Mount(store, time, string.Empty);
            var disposedView = disposeLayout.View;
            await disposeLayout.DisposeAsync();
            _runner.Check("布局释放状态安全", disposedView.IsDisposed);
            await TestNotifierAsync();
        }

        private async Task TestNotifierAsync()
        {
            using var temp = new TempDirectory("todo-notifier-");
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 29, 12, 0);
            using var store = new TodoStore(temp.Path, new ProbeLogger(), time);
            store.Load();
            var due = time.GetUtcNow().AddMinutes(-1);
            var a = store.Add("提醒 A", due);
            var b = store.Add("提醒 B", due);
            using var lifetime = new CancellationTokenSource();
            var context = new ProbePluginContext("todo", AppContext.BaseDirectory, temp.Path, UiPump.Dispatcher);
            await using var notifier = new AwAuiReminderNotifier(context, store, time, lifetime.Token);
            var windows = new List<FakeReminderWindow>();
            notifier.WindowFactory = callbacks =>
            {
                var fake = new FakeReminderWindow(callbacks);
                windows.Add(fake);
                return fake;
            };

            await notifier.ShowAsync([new ReminderCard(a.Id, a.Title, due, a.Revision), new ReminderCard(b.Id, b.Title, due, b.Revision)], CancellationToken.None);
            _runner.Check("通知器合并为一个窗口两张卡片", windows.Count == 1 && notifier.EntryCount == 2 && windows[0].CardCount == 2);
            await windows[0].ClickCompleteAsync(a.Id);
            _runner.Check("提醒窗口点击完成写入库并撤下卡片", await WaitAsync(() => store.Current.Find(a.Id)!.CompletedUtc is not null && notifier.EntryCount == 1));
            windows[0].ClickDismiss(b.Id);
            _runner.Check("关闭卡片不修改任务完成状态", store.Current.Find(b.Id)!.CompletedUtc is null && notifier.EntryCount == 0 && windows[0].IsClosed);

            await notifier.ShowAsync([new ReminderCard(b.Id, b.Title, due, store.Current.Find(b.Id)!.Revision)], CancellationToken.None);
            var window2 = windows[^1];
            await window2.ClickSnoozeAsync(b.Id);
            _runner.Check("稍后提醒 10 分钟并移除卡片", await WaitAsync(() => notifier.EntryCount == 0 && store.Current.Find(b.Id)!.RemindAtUtc > time.GetUtcNow()));

            // Verify ReminderWindowView DOM and real button click wiring.
            var items = new List<ReminderCardItem>
            {
                new() { Key = ReminderCardKey.Create(b.Id, due), ItemId = b.Id, RemindAtUtc = due, Revision = 1, Title = b.Title, DueText = "已到期", IsOverdue = true },
            };
            var completedClicks = 0;
            var view = new ReminderWindowView(items, _ => completedClicks++, _ => { }, _ => { }, () => { });
            _host!.Unmount();
            _host.MountNode(view);
            await PumpDelayAsync(30);
            var buttons = _host.MountedByClass("rw-complete-btn");
            _runner.Check("提醒卡片 AwAUI DOM 挂载", buttons.Count == 1 && _host.MountedByClass("rw-root").Count == 1);
            if (buttons.Count > 0) _host.Host.Root.Input.DispatchClick(buttons[0]);
            await PumpDelayAsync(20);
            _runner.Equal("提醒卡片完成按钮触发回调", 1, completedClicks);
            _host.Unmount();
        }

        private TodoLayout Mount(TodoStore store, TimeProvider time, string argument)
        {
            _host!.Unmount();
            var context = CreateLayoutContext();
            var layout = new TodoLayout(context, store, null, time, argument);
            _host.MountLayout(layout);
            _host.PumpFrames();
            return layout;
        }

        private void ClickDom(string className)
        {
            var nodes = _host!.MountedByClass(className);
            _runner.Check($"找到按钮 .{className}", nodes.Count > 0);
            if (nodes.Count > 0)
            {
                _host.Host.Root.Input.DispatchClick(nodes[0]);
                _host.PumpFrames();
            }
        }

        private static async Task PumpDelayAsync(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                UiPump.Tick();
                await Task.Delay(5);
            }
            UiPump.Tick();
        }

        private static async Task<bool> WaitAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                await Task.Delay(10);
            }
            return condition();
        }
    }

    private sealed class FakeReminderWindow : IReminderWindowHandle
    {
        private readonly ReminderWindowCallbacks _callbacks;
        private readonly List<ReminderCard> _cards = new();
        private bool _closed;

        public FakeReminderWindow(ReminderWindowCallbacks callbacks) => _callbacks = callbacks;
        public bool IsClosed => _closed;
        public bool IsVisible { get; private set; }
        public int CardCount => _cards.Count;
        public event EventHandler? Closed;

        public void Show() => IsVisible = true;
        public ReminderCardItem AddCard(ReminderCard card)
        {
            StoreCard(card);
            return new ReminderCardItem { Key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc), ItemId = card.ItemId, RemindAtUtc = card.RemindAtUtc, Revision = card.Revision, Title = card.Title };
        }
        private void StoreCard(ReminderCard card) { if (_cards.All(c => !(c.ItemId == card.ItemId && c.RemindAtUtc == card.RemindAtUtc))) _cards.Add(card); }
        public void UpdateCard(ReminderCard card)
        {
            var i = _cards.FindIndex(c => c.ItemId == card.ItemId && c.RemindAtUtc == card.RemindAtUtc);
            if (i >= 0) _cards[i] = card; else _cards.Add(card);
        }
        public int RemoveCard(ReminderCardKey key)
        {
            _cards.RemoveAll(c => ReminderCardKey.Create(c.ItemId, c.RemindAtUtc) == key);
            return _cards.Count;
        }
        public void SetCardBusy(ReminderCardKey key, bool busy) { }
        public void SetCardError(ReminderCardKey key, string? message) { }
        public void RefreshNow() { }
        public void PositionBottomRight() { }

        public async Task ClickCompleteAsync(Guid id)
        {
            var card = _cards.First(c => c.ItemId == id);
            await _callbacks.Complete(card);
        }

        public async Task ClickSnoozeAsync(Guid id)
        {
            var card = _cards.First(c => c.ItemId == id);
            await _callbacks.Snooze(card);
        }

        public void ClickDismiss(Guid id)
        {
            var card = _cards.First(c => c.ItemId == id);
            _callbacks.Dismiss(card);
        }

        public void CloseForGood()
        {
            if (_closed) return;
            _closed = true;
            IsVisible = false;
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }
}
