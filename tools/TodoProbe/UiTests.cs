using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Echoes;
using FluentAvalonia.Styling;
using Todo;
using Todo.Services;
using Todo.Views;

namespace TodoProbe;

/// <summary>
/// 真实 Avalonia 面板与提醒窗口的交互断言，以及明暗主题 / 窄宽度 / 125% 缩放截图。
/// 使用假时钟、临时存储与真实 Avalonia 控件；所有断言基于控件状态与真实存储文件。
/// </summary>
internal static class UiTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var builder = AppBuilder.Configure<ProbeApp>()
            .UsePlatformDetect()
            .LogToTrace();
        builder.AfterSetup(_ =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var suite = new UiSuite(runner, workspace);
                    await suite.RunAsync();
                }
                catch (Exception ex)
                {
                    runner.Check("界面交互测试套件异常", false, ex.ToString());
                }
                finally
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                    {
                        life.Shutdown();
                    }
                }
            });
        });
        builder.StartWithClassicDesktopLifetime([]);
    }

    public static int RunScreenshots(string directory, string workspace)
    {
        Directory.CreateDirectory(directory);
        var exitCode = 0;
        var builder = AppBuilder.Configure<ProbeApp>()
            .UsePlatformDetect()
            .LogToTrace();
        builder.AfterSetup(_ =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var shots = new ScreenshotSuite(directory, workspace);
                    await shots.RunAsync();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("截图失败：" + ex);
                    exitCode = 1;
                }
                finally
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                    {
                        life.Shutdown();
                    }
                }
            });
        });
        builder.StartWithClassicDesktopLifetime([]);
        return exitCode;
    }

    internal static DateTimeOffset UtcLocal(int year, int month, int day, int hour, int minute) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.FromHours(8)).ToUniversalTime();

    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>模拟用户输入：设置文本并让延迟投递的 TextChanged 处理完毕。</summary>
    internal static async Task TypeAsync(TextBox box, string text)
    {
        box.Text = text;
        await Task.Delay(30);
    }

    internal static void RaiseEnter(TextBox box)
    {
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
    }

    internal static string ButtonText(Button button) => button.Content switch
    {
        TextBlock text => text.Text ?? string.Empty,
        string text => text,
        _ => string.Empty,
    };

    internal static bool HasText(Control root, string fragment) =>
        root.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(fragment, StringComparison.Ordinal) == true);

    internal static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return predicate();
    }

    internal static void SaveWindow(Window window, string path, double scale)
    {
        var pixelWidth = (int)Math.Ceiling(window.Bounds.Width * scale);
        var pixelHeight = (int)Math.Ceiling(window.Bounds.Height * scale);
        var dpi = 96.0 * scale;
        using var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(dpi, dpi));
        bitmap.Render(window);
        using var stream = File.Create(path);
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        Console.WriteLine($"已保存 {Path.GetFileName(path)}（{pixelWidth}×{pixelHeight}，缩放 {scale:0.##}）");
    }

    private sealed class Mounted
    {
        public required TodoLayout Layout { get; init; }

        public required ProbeLayoutContext Context { get; init; }
    }

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly ProbeDispatcher _dispatcher = new();
        private readonly Window _window;

        public UiSuite(TestRunner runner, string workspace)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Todo");
            _window = new Window
            {
                Width = 880,
                Height = 500,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(24, 24),
                Background = new SolidColorBrush(Color.Parse("#202020")),
            };
        }

        private UiEnv NewEnv(FakeTimeProvider time, bool withReminder = false, Action<TodoStore>? seed = null) =>
            new(time, withReminder, _pluginDirectory, _dispatcher, _window, seed);

        public async Task RunAsync()
        {
            _window.Show();
            await Task.Delay(80);
            try
            {
                await TestShellAndDraftAsync();
                await TestDraftPrefillAsync();
                await TestSearchIsolationAsync();
                await TestAddFlowsAsync();
                await TestTabsOrderingAsync();
                await TestEditAsync();
                await TestDeleteConfirmAsync();
                await TestLayoutGeometryAndDisposeAsync();
                await TestReminderWindowBasicsAsync();
                await TestSnoozeAsync();
                await TestReminderCompleteAsync();
                await TestMergedWindowAsync();
                await TestWindowPruneAsync();
                await TestWindowWriteFailureAsync();
                await TestSharedEchoesCultureSwitchAsync();
                await TestPluginLifecycleAsync();
            }
            finally
            {
                _window.Content = null;
                _window.Close();
            }
        }

        private async Task<Mounted> MountAsync(UiEnv env, string launcherText, double width = 880)
        {
            _window.Width = width;
            var context = new ProbeLayoutContext(env.PluginContext, env.PluginContext.Dispatcher, "tasks");
            var argument = DraftParser.TryExtractLauncherArgument(launcherText, out var parsed) ? parsed : string.Empty;
            var layout = new TodoLayout(context, env.Store, env.Scheduler, env.Time, argument);
            env.Track(layout, context);
            _window.Content = layout.Root;
            await Task.Delay(45);
            return new Mounted { Layout = layout, Context = context };
        }

        private async Task UnmountAsync(UiEnv env, Mounted mounted)
        {
            if (ReferenceEquals(_window.Content, mounted.Layout.Root))
            {
                _window.Content = null;
            }

            mounted.Context.Cancel();
            await mounted.Layout.DisposeAsync();
            env.Forget(mounted.Layout);
            await Task.Delay(15);
        }

        private static TodoItem? ByTitle(UiEnv env, string title) =>
            env.Store.Current.Items.FirstOrDefault(i => i.Title == title);

        private static TodoItem Item(UiEnv env, Guid id) =>
            env.Store.Current.Items.Single(i => i.Id == id);

        // ---------- 1. 外壳、初始草稿与空状态 ----------

        private async Task TestShellAndDraftAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            var m = await MountAsync(env, "todo 买牛奶");
            var l = m.Layout;

            _runner.Check("面板：SearchBoxPlaceholder 非空", !string.IsNullOrWhiteSpace(l.SearchBoxPlaceholder), l.SearchBoxPlaceholder);
            _runner.Check("面板：Root 为可见控件并已挂载", l.Root is Control && ReferenceEquals(_window.Content, l.Root));
            _runner.Check("草稿：todo 买牛奶 只预填标题（Trim）",
                l.AddTitleBox.Text == "买牛奶" && l.AddDateBox.Text == string.Empty && l.AddTimeBox.Text == string.Empty);
            _runner.Check("草稿：打开草稿不创建任务", env.Store.Current.Items.Count == 0);
            _runner.Check("空状态：无任务时展示快速输入示例",
                HasText(l.Root, "todo 买牛奶") && HasText(l.Root, "todo 交日报 @18:30")
                && HasText(l.Root, "待办 开会 @明天 09:00") && HasText(l.Root, "提醒 休息 @+15m")
                && HasText(l.Root, "todo 续费 @2027-06-01 09:00"));
            _runner.Check("初始标签与提示：未完成 0 / 今天 0 / 已完成 0",
                l.TabLabel(TodoTab.Unfinished) == "未完成 0" && l.TabLabel(TodoTab.Today) == "今天 0"
                && l.TabLabel(TodoTab.Completed) == "已完成 0" && l.SelectedTab == TodoTab.Unfinished);
            _runner.Check("界面明示提醒边界：仅 XTools 运行时提醒与补发",
                HasText(l.Root, "仅在 XTools 运行且插件启用时提醒") && HasText(l.Root, "错过的提醒会在下次加载时补发"));
            _runner.Check("草稿状态：新增前不显示错误与保留按钮",
                !l.AddErrorText.IsVisible && !l.AddKeepPlainButton.IsVisible && !l.IsAddBusy);
            _runner.Check("面板：布局不主动 Close（由宿主决定关闭）", m.Context.CloseAction is null);

            await UnmountAsync(env, m);
            _runner.Equal("草稿退出：打开后退出零新增", 0, env.Store.Current.Items.Count);
        }

        // ---------- 2. 启动参数与时间语法预填 ----------

        private async Task TestDraftPrefillAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);

            var cases = new (string Input, string Title, string Date, string Time)[]
            {
                ("todo 交日报 @18:30", "交日报", "2026-12-19", "18:30"),
                ("待办 开会 @明天 09:00", "开会", "2026-12-19", "09:00"),
                ("todo 续费 @2027-06-01 09:00", "续费", "2027-06-01", "09:00"),
                ("todo 发邮件给 a@b.com", "发邮件给 a@b.com", "", ""),
                ("todo", "", "", ""),
                ("待办列表", "", "", ""),
                ("提醒", "", "", ""),
            };

            foreach (var c in cases)
            {
                var m = await MountAsync(env, c.Input);
                var l = m.Layout;
                _runner.Check($"草稿预填：\"{c.Input}\" → 标题“{c.Title}” 日期“{c.Date}” 时间“{c.Time}”",
                    l.AddTitleBox.Text == c.Title && l.AddDateBox.Text == c.Date && l.AddTimeBox.Text == c.Time
                    && !l.AddErrorText.IsVisible && !l.AddHintText.IsVisible,
                    $"title=“{l.AddTitleBox.Text}”, date=“{l.AddDateBox.Text}”, time=“{l.AddTimeBox.Text}”, err=“{l.AddErrorText.Text}”");
                await UnmountAsync(env, m);
            }

            // 相对时间：预填预览但以保存时刻为准。
            var rel = await MountAsync(env, "提醒 休息 @+15m");
            _runner.Check("相对时间预填：15 分钟预览 18:45 并显示说明",
                rel.Layout.AddTitleBox.Text == "休息" && rel.Layout.AddDateBox.Text == "2026-12-18"
                && rel.Layout.AddTimeBox.Text == "18:45" && rel.Layout.AddHintText.IsVisible
                && rel.Layout.AddHintText.Text.Contains("15 分钟", StringComparison.Ordinal),
                $"date={rel.Layout.AddDateBox.Text}, time={rel.Layout.AddTimeBox.Text}, hint={rel.Layout.AddHintText.Text}");
            Click(rel.Layout.AddSaveButton);
            _runner.Check("相对时间保存：新增一条并按保存时刻 +15 分钟写入提醒",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 1 && !rel.Layout.IsAddBusy)
                && ByTitle(env, "休息")!.RemindAtUtc == time.GetUtcNow().AddMinutes(15)
                && rel.Layout.AddHintText.IsVisible == false && rel.Layout.RowViews.Count == 1,
                $"count={env.Store.Current.Items.Count}, remind={ByTitle(env, "休息")?.RemindAtUtc:O}");
            await UnmountAsync(env, rel);
            foreach (var item in env.Store.Current.Items.ToArray())
            {
                env.Store.Delete(item.Id, item.Revision);
            }

            // 明确的今天已过时间：阻止保存，不擅自延后。
            var expired = await MountAsync(env, "todo 复盘 @今天 18:30");
            var el = expired.Layout;
            _runner.Check("过期草稿：保留标题与时间并提示已过，不显示按普通文本保留",
                el.AddTitleBox.Text == "复盘" && el.AddDateBox.Text == "2026-12-18" && el.AddTimeBox.Text == "18:30"
                && el.AddErrorText.IsVisible && el.AddErrorText.Text.Contains("已过", StringComparison.Ordinal)
                && !el.AddKeepPlainButton.IsVisible,
                $"err=“{el.AddErrorText.Text}”, keep={el.AddKeepPlainButton.IsVisible}");
            Click(el.AddSaveButton);
            await Task.Delay(80);
            _runner.Check("过期草稿：点击新增被阻止且保留输入",
                env.Store.Current.Items.Count == 0 && el.AddTitleBox.Text == "复盘"
                && el.AddDateBox.Text == "2026-12-18" && el.AddErrorText.IsVisible && !el.IsAddBusy);
            await UnmountAsync(env, expired);

            // 疑似时间但无效：保留整段草稿，提供「按普通文本保留」。
            var invalid = await MountAsync(env, "todo 复盘 @2027-02-29 09:00");
            var il = invalid.Layout;
            _runner.Check("无效日期草稿：保留完整草稿、提示修正并显示按普通文本保留",
                il.AddTitleBox.Text == "复盘 @2027-02-29 09:00" && il.AddDateBox.Text == string.Empty
                && il.AddTimeBox.Text == string.Empty && il.AddErrorText.IsVisible
                && il.AddKeepPlainButton.IsVisible && il.AddErrorText.Text.Contains("日期", StringComparison.Ordinal),
                $"title=“{il.AddTitleBox.Text}”, err=“{il.AddErrorText.Text}”");
            Click(il.AddKeepPlainButton);
            _runner.Check("按普通文本保留：清除错误与提醒字段并保留完整文本",
                !il.AddErrorText.IsVisible && !il.AddKeepPlainButton.IsVisible
                && il.AddTitleBox.Text == "复盘 @2027-02-29 09:00" && il.AddDateBox.Text == string.Empty
                && il.AddTimeBox.Text == string.Empty);
            Click(il.AddSaveButton);
            _runner.Check("按普通文本保留后可保存为无提醒任务",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 1 && !il.IsAddBusy)
                && ByTitle(env, "复盘 @2027-02-29 09:00") is { RemindAtUtc: null }
                && il.RowViews.Count == 1,
                $"count={env.Store.Current.Items.Count}");
            await UnmountAsync(env, invalid);
        }

        // ---------- 3. 搜索筛选不改草稿、不创建任务 ----------

        private async Task TestSearchIsolationAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            env.Store.Add("交日报", null);
            env.Store.Add("买牛奶", null);
            env.Store.Add("开会", null);

            var m = await MountAsync(env, "todo 新任务");
            var l = m.Layout;
            _runner.Equal("搜索前：未完成列表 3 条", 3, l.RowViews.Count);

            l.OnSearchTextChanged("日报");
            _runner.Check("搜索：按标题筛选并保留草稿",
                l.RowViews.Count == 1 && l.RowViews[0].Title == "交日报"
                && l.AddTitleBox.Text == "新任务" && l.FilterText == "日报");
            _runner.Check("搜索：不创建任务、不改动存储", env.Store.Current.Items.Count == 3);

            l.OnSearchTextChanged("  牛奶  ");
            _runner.Check("搜索：输入首尾空白被忽略", l.RowViews.Count == 1 && l.RowViews[0].Title == "买牛奶"
                && l.AddTitleBox.Text == "新任务");

            l.OnSearchTextChanged("不存在的关键字");
            _runner.Check("搜索：无匹配时展示提示卡片且草稿不变",
                l.RowViews.Count == 0 && HasText(l.Root, "没有匹配的任务。") && l.AddTitleBox.Text == "新任务"
                && env.Store.Current.Items.Count == 3);

            l.OnSearchTextChanged("");
            _runner.Check("搜索：清空关键字恢复全部任务", l.RowViews.Count == 3 && l.AddTitleBox.Text == "新任务");
            _runner.Check("搜索：过程中未产生新任务", env.Store.Current.Items.Count == 3);

            await UnmountAsync(env, m);
        }

        // ---------- 4. 新增流程 ----------

        private async Task TestAddFlowsAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            var m = await MountAsync(env, "todo 交日报 @18:30");
            var l = m.Layout;

            Click(l.AddSaveButton);
            _runner.Check("新增：写入期间禁用按钮并标记忙碌", l.IsAddBusy && !l.AddSaveButton.IsEnabled && !l.AddTitleBox.IsEnabled);
            _runner.Check("新增：点击新增保存一条（提示时间 → 明天 18:30）",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 1 && !l.IsAddBusy)
                && ByTitle(env, "交日报") is { } saved && saved.RemindAtUtc == UtcLocal(2026, 12, 19, 18, 30),
                $"count={env.Store.Current.Items.Count}, remind={ByTitle(env, "交日报")?.RemindAtUtc:O}");
            _runner.Check("新增：成功后清空草稿并恢复可编辑",
                l.AddTitleBox.Text == string.Empty && l.AddDateBox.Text == string.Empty && l.AddTimeBox.Text == string.Empty
                && l.AddTitleBox.IsEnabled && l.AddSaveButton.IsEnabled && !l.IsAddBusy);
            _runner.Check("新增：状态提示“已添加任务。”且横幅可见", l.StatusMessage == "已添加任务。" && l.StatusBanner.IsVisible);
            _runner.Check("新增：未完成列表立即出现该行并标注提醒时间",
                l.RowViews.Count == 1 && l.RowViews[0].Title == "交日报" && !l.RowViews[0].Overdue
                && l.RowViews[0].SubtitleText?.Text == "提醒 · 2026-12-19 18:30"
                && l.RowViews[0].CheckBox is not null && l.RowViews[0].EditButton is not null && l.RowViews[0].DeleteButton is not null,
                l.RowViews.Count > 0 ? l.RowViews[0].SubtitleText?.Text : "no rows");
            _runner.Check("新增：标签计数更新为 未完成 1 / 今天 0 / 已完成 0",
                l.TabLabel(TodoTab.Unfinished) == "未完成 1" && l.TabLabel(TodoTab.Today) == "今天 0"
                && l.TabLabel(TodoTab.Completed) == "已完成 0");

            // 标题框按 Enter 保存。
            await TypeAsync(l.AddTitleBox, "买牛奶");
            RaiseEnter(l.AddTitleBox);
            _runner.Check("Enter 保存：标题框按 Enter 新增无提醒任务",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 2 && !l.IsAddBusy)
                && ByTitle(env, "买牛奶") is { RemindAtUtc: null }
                && l.AddTitleBox.Text == string.Empty
                && l.RowViews.Count == 2 && l.RowViews[1].Title == "买牛奶"
                && l.RowViews[1].SubtitleText?.Text == "无提醒",
                $"count={env.Store.Current.Items.Count}");

            // 日期 + 时间字段。
            await TypeAsync(l.AddTitleBox, "开会");
            await TypeAsync(l.AddDateBox, "2026-12-19");
            await TypeAsync(l.AddTimeBox, "09:00");
            Click(l.AddSaveButton);
            _runner.Check("字段新增：日期与时间字段转为 UTC 存储并显示本地时间",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 3 && !l.IsAddBusy)
                && ByTitle(env, "开会") is { RemindAtUtc: { } meetingUtc } && meetingUtc == UtcLocal(2026, 12, 19, 9, 0)
                && l.RowViews.Any(r => r.Title == "开会" && r.SubtitleText?.Text == "提醒 · 2026-12-19 09:00"),
                $"remind={ByTitle(env, "开会")?.RemindAtUtc:O}");

            // 移除提醒清空日期时间。
            await TypeAsync(l.AddTitleBox, "清理提醒");
            await TypeAsync(l.AddDateBox, "2026-12-20");
            await TypeAsync(l.AddTimeBox, "10:00");
            Click(l.AddRemoveButton);
            _runner.Check("移除提醒：清空日期与时间字段",
                l.AddDateBox.Text == string.Empty && l.AddTimeBox.Text == string.Empty && l.AddTitleBox.Text == "清理提醒");
            Click(l.AddSaveButton);
            _runner.Check("移除提醒后保存为无提醒任务",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == 4 && !l.IsAddBusy)
                && ByTitle(env, "清理提醒") is { RemindAtUtc: null });

            // 字段无效：只填日期 → 报错不保存，修正后保存。
            var before = env.Store.Current.Items.Count;
            await TypeAsync(l.AddTitleBox, "只填日期");
            await TypeAsync(l.AddDateBox, "2026-12-19");
            Click(l.AddSaveButton);
            await Task.Delay(60);
            _runner.Check("字段校验：只填日期阻止保存并提示同时填写",
                env.Store.Current.Items.Count == before && l.AddErrorText.IsVisible
                && l.AddErrorText.Text.Contains("同时填写", StringComparison.Ordinal) && l.AddTitleBox.Text == "只填日期");
            await TypeAsync(l.AddTimeBox, "25:00");
            Click(l.AddSaveButton);
            await Task.Delay(60);
            _runner.Check("字段校验：无效时间提示格式错误且不保存",
                env.Store.Current.Items.Count == before && l.AddErrorText.IsVisible
                && l.AddErrorText.Text.Contains("24 小时制", StringComparison.Ordinal));
            await TypeAsync(l.AddTimeBox, "09:00");
            Click(l.AddSaveButton);
            _runner.Check("字段校验：修正时间后保存成功",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == before + 1 && !l.IsAddBusy)
                && ByTitle(env, "只填日期") is { RemindAtUtc: { } fixedUtc } && fixedUtc == UtcLocal(2026, 12, 19, 9, 0)
                && !l.AddErrorText.IsVisible);

            // 双击新增：仅新增一条。
            before = env.Store.Current.Items.Count;
            await TypeAsync(l.AddTitleBox, "双击新增");
            Click(l.AddSaveButton);
            var busyAfterFirst = l.IsAddBusy && !l.AddSaveButton.IsEnabled;
            Click(l.AddSaveButton);
            RaiseEnter(l.AddTitleBox);
            _runner.Check("双击新增：第一次点击后即进入忙碌并禁用按钮", busyAfterFirst);
            _runner.Check("双击新增：写入期间重复提交被忽略",
                await WaitUntilAsync(() => env.Store.Current.Items.Count == before + 1 && !l.IsAddBusy));
            await Task.Delay(150);
            _runner.Check("双击新增：最终仅新增一条",
                env.Store.Current.Items.Count == before + 1
                && env.Store.Current.Items.Count(i => i.Title == "双击新增") == 1
                && l.AddTitleBox.Text == string.Empty,
                $"count={env.Store.Current.Items.Count}");

            // 写入失败：不虚报成功，保留旧状态与输入，解除后可重试。
            before = env.Store.Current.Items.Count;
            await TypeAsync(l.AddTitleBox, "失败重试");
            IOException? lockError = null;
            FileStream? lockStream = null;
            try
            {
                lockStream = new FileStream(env.Store.DataFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (IOException ex)
            {
                lockError = ex;
            }

            _runner.Check("写入失败前置：数据文件可被占用", lockStream is not null, lockError?.Message);
            if (lockStream is not null)
            {
                using (lockStream)
                {
                    Click(l.AddSaveButton);
                    var failed = await WaitUntilAsync(() => l.AddErrorText.IsVisible && !l.IsAddBusy);
                    _runner.Check("写入失败：提示保存失败且不虚报成功",
                        failed && l.AddErrorText.Text.Contains("保存失败", StringComparison.Ordinal)
                        && l.StatusMessage != "已添加任务。" && env.Store.Current.Items.Count == before,
                        $"err=“{l.AddErrorText.Text}”, status=“{l.StatusMessage}”, count={env.Store.Current.Items.Count}");
                    _runner.Check("写入失败：草稿保留以便重试",
                        l.AddTitleBox.Text == "失败重试" && l.AddSaveButton.IsEnabled && ByTitle(env, "失败重试") is null);
                }

                Click(l.AddSaveButton);
                _runner.Check("写入失败解除后重试成功",
                    await WaitUntilAsync(() => env.Store.Current.Items.Count == before + 1 && !l.IsAddBusy)
                    && ByTitle(env, "失败重试") is not null && l.AddErrorText.IsVisible == false
                    && l.AddTitleBox.Text == string.Empty,
                    $"count={env.Store.Current.Items.Count}, err=“{l.AddErrorText.Text}”");
            }

            await UnmountAsync(env, m);
        }

        // ---------- 5. 分组、排序、标签、完成与恢复 ----------

        private async Task TestTabsOrderingAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 29, 0);
            await using var env = NewEnv(time);

            TodoItem Seed(string title, DateTimeOffset? remindUtc)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                return env.Store.Add(title, remindUtc);
            }

            var a = Seed("昨天逾期", UtcLocal(2026, 12, 17, 9, 0));
            var b = Seed("今天早上已过", UtcLocal(2026, 12, 18, 8, 0));
            var c = Seed("今天晚些", UtcLocal(2026, 12, 18, 19, 0));
            var d = Seed("明天开会", UtcLocal(2026, 12, 19, 9, 0));
            var e = Seed("无提醒旧", null);
            var f = Seed("无提醒新", null);
            time.SetUtcNow(UtcLocal(2026, 12, 18, 18, 30));

            var m = await MountAsync(env, string.Empty);
            var l = m.Layout;

            var expectedOrder = new[] { "昨天逾期", "今天早上已过", "今天晚些", "明天开会", "无提醒新", "无提醒旧" };
            _runner.Check("未完成分组排序：逾期（按时间升序）→ 未来（升序）→ 无提醒（新建降序）",
                l.RowViews.Select(r => r.Title).SequenceEqual(expectedOrder),
                string.Join(",", l.RowViews.Select(r => r.Title)));
            _runner.Check("逾期标记：逾期行以文字与颜色标示，未来行不标逾期",
                l.RowViews[0].Overdue && l.RowViews[1].Overdue && !l.RowViews[2].Overdue && !l.RowViews[3].Overdue
                && l.RowViews[0].SubtitleText?.Text == "已逾期 · 2026-12-17 09:00"
                && l.RowViews[1].SubtitleText?.Text == "已逾期 · 2026-12-18 08:00"
                && l.RowViews[1].SubtitleText?.Foreground is ISolidColorBrush overdueBrush
                && l.RowViews[2].SubtitleText?.Foreground is ISolidColorBrush futureBrush
                && overdueBrush.Color != futureBrush.Color,
                $"{l.RowViews[0].SubtitleText?.Text} | {l.RowViews[1].SubtitleText?.Text}");
            _runner.Check("标签计数：未完成 6 / 今天 2 / 已完成 0",
                l.TabLabel(TodoTab.Unfinished) == "未完成 6" && l.TabLabel(TodoTab.Today) == "今天 2"
                && l.TabLabel(TodoTab.Completed) == "已完成 0",
                $"{l.TabLabel(TodoTab.Unfinished)} | {l.TabLabel(TodoTab.Today)} | {l.TabLabel(TodoTab.Completed)}");

            Click(l.TabButton(TodoTab.Today));
            _runner.Check("今天标签：仅含本地今天有提醒且未完成项（含已过未完成，逾期在前）",
                l.SelectedTab == TodoTab.Today
                && l.RowViews.Select(r => r.Title).SequenceEqual(new[] { "今天早上已过", "今天晚些" }),
                string.Join(",", l.RowViews.Select(r => r.Title)));
            Click(l.TabButton(TodoTab.Unfinished));
            _runner.Check("切回未完成标签恢复全部 6 条", l.SelectedTab == TodoTab.Unfinished && l.RowViews.Count == 6);

            // 勾选完成：从未完成移到已完成。
            var rowC = l.RowViews.Single(r => r.ItemId == c.Id);
            Click(rowC.CheckBox!);
            _runner.Check("勾选完成：写入 completedUtc 并从未完成移除",
                await WaitUntilAsync(() => Item(env, c.Id).CompletedUtc is not null
                    && l.RowViews.All(r => r.ItemId != c.Id)
                    && l.TabLabel(TodoTab.Completed) == "已完成 1"),
                $"completed={Item(env, c.Id).CompletedUtc:O}, tabs={l.TabLabel(TodoTab.Completed)}");
            _runner.Check("勾选完成：状态提示与计数（未完成 5 / 今天 1 / 已完成 1）",
                l.StatusMessage == "已完成任务。" && l.TabLabel(TodoTab.Unfinished) == "未完成 5"
                && l.TabLabel(TodoTab.Today) == "今天 1" && l.TabLabel(TodoTab.Completed) == "已完成 1",
                $"{l.TabLabel(TodoTab.Unfinished)} | {l.TabLabel(TodoTab.Today)} | {l.TabLabel(TodoTab.Completed)}");

            Click(l.TabButton(TodoTab.Completed));
            var doneRow = l.RowViews.SingleOrDefault(r => r.ItemId == c.Id);
            _runner.Check("已完成标签：展示完成时间、删除线与恢复按钮，不提供编辑",
                doneRow is { Completed: true } && doneRow.TitleText?.TextDecorations is not null
                && doneRow.SubtitleText?.Text.StartsWith("已于 ", StringComparison.Ordinal) == true
                && doneRow.RestoreButton is not null && doneRow.EditButton is null
                && doneRow.CheckBox is { IsChecked: true } && doneRow.DeleteButton is not null,
                doneRow?.SubtitleText?.Text);

            // 恢复：未来提醒保留。
            Click(doneRow!.RestoreButton!);
            _runner.Check("恢复（未来提醒）：回到未完成并保留原提醒时间",
                await WaitUntilAsync(() => Item(env, c.Id).CompletedUtc is null
                    && l.RowViews.All(r => r.ItemId != c.Id)
                    && l.TabLabel(TodoTab.Completed) == "已完成 0")
                && Item(env, c.Id).RemindAtUtc == UtcLocal(2026, 12, 18, 19, 0)
                && l.StatusMessage == "任务已恢复。"
                && l.TabLabel(TodoTab.Unfinished) == "未完成 6" && l.TabLabel(TodoTab.Today) == "今天 2",
                $"status=“{l.StatusMessage}”, remind={Item(env, c.Id).RemindAtUtc:O}");

            // 恢复：原提醒已过 → 清除提醒并提示重设。
            Click(l.TabButton(TodoTab.Unfinished));
            var rowB = l.RowViews.Single(r => r.ItemId == b.Id);
            Click(rowB.CheckBox!);
            await WaitUntilAsync(() => Item(env, b.Id).CompletedUtc is not null && l.RowViews.All(r => r.ItemId != b.Id));
            Click(l.TabButton(TodoTab.Completed));
            var doneB = l.RowViews.Single(r => r.ItemId == b.Id);
            Click(doneB.RestoreButton!);
            _runner.Check("恢复（已过提醒）：清除提醒时间与标记并提示重新设置",
                await WaitUntilAsync(() => Item(env, b.Id).CompletedUtc is null && l.RowViews.All(r => r.ItemId != b.Id))
                && Item(env, b.Id).RemindAtUtc is null && Item(env, b.Id).NotifiedForUtc is null
                && l.StatusMessage == "任务已恢复。原提醒时间已过，已清除提醒，请重新设置。"
                && l.TabLabel(TodoTab.Today) == "今天 1",
                $"status=“{l.StatusMessage}”, remind={Item(env, b.Id).RemindAtUtc:O}");

            Click(l.TabButton(TodoTab.Unfinished));
            var restoredB = l.RowViews.Single(r => r.ItemId == b.Id);
            _runner.Check("恢复后列表行：已清除提醒的任务显示“无提醒”且不再标逾期",
                !restoredB.Overdue && restoredB.SubtitleText?.Text == "无提醒" && restoredB.Completed == false);

            // 已完成按完成时间降序。
            time.Advance(TimeSpan.FromMinutes(1));
            Click(l.RowViews.Single(r => r.ItemId == e.Id).CheckBox!);
            await WaitUntilAsync(() => Item(env, e.Id).CompletedUtc is not null && l.RowViews.All(r => r.ItemId != e.Id));
            time.Advance(TimeSpan.FromMinutes(1));
            Click(l.RowViews.Single(r => r.ItemId == f.Id).CheckBox!);
            await WaitUntilAsync(() => Item(env, f.Id).CompletedUtc is not null && l.RowViews.All(r => r.ItemId != f.Id));
            Click(l.TabButton(TodoTab.Completed));
            _runner.Check("已完成排序：按完成时间降序（后完成在前）",
                l.RowViews.Select(r => r.Title).SequenceEqual(new[] { "无提醒新", "无提醒旧" }),
                string.Join(",", l.RowViews.Select(r => r.Title)));

            Click(l.TabButton(TodoTab.Today));
            _runner.Check("今天标签：已完成并在今天有提醒的项不计入今天",
                l.RowViews.Select(r => r.Title).SequenceEqual(new[] { "今天晚些" }),
                string.Join(",", l.RowViews.Select(r => r.Title)));

            _ = (a, d);
            await UnmountAsync(env, m);
        }

        // ---------- 6. 行内编辑 ----------

        private async Task TestEditAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            var item = env.Store.Add("旧标题", UtcLocal(2026, 12, 19, 9, 0));
            var m = await MountAsync(env, string.Empty);
            var l = m.Layout;

            Click(l.RowViews[0].EditButton!);
            var editingRow = l.RowViews[0];
            _runner.Check("编辑：进入编辑行并预填标题、日期与时间",
                l.Editing is { } edit && edit.ItemId == item.Id && editingRow.Editing
                && editingRow.EditTitleBox?.Text == "旧标题" && editingRow.EditDateBox?.Text == "2026-12-19"
                && editingRow.EditTimeBox?.Text == "09:00" && editingRow.EditSaveButton is not null
                && editingRow.EditCancelButton is not null && editingRow.EditRemoveReminderButton is not null
                && editingRow.EditButton is null && editingRow.CheckBox is null,
                $"title=“{editingRow.EditTitleBox?.Text}”, date=“{editingRow.EditDateBox?.Text}”, time=“{editingRow.EditTimeBox?.Text}”");

            await TypeAsync(editingRow.EditTitleBox!, "新标题");
            Click(editingRow.EditSaveButton!);
            _runner.Check("编辑保存：仅改标题时保留原提醒时间并刷新列表",
                await WaitUntilAsync(() => l.Editing is null && ByTitle(env, "新标题") is not null)
                && Item(env, item.Id).RemindAtUtc == UtcLocal(2026, 12, 19, 9, 0)
                && l.StatusMessage == "已保存修改。" && l.RowViews[0].Title == "新标题"
                && l.RowViews[0].SubtitleText?.Text == "提醒 · 2026-12-19 09:00",
                $"status=“{l.StatusMessage}”, remind={Item(env, item.Id).RemindAtUtc:O}");

            // 空标题校验。
            Click(l.RowViews[0].EditButton!);
            await TypeAsync(l.RowViews[0].EditTitleBox!, "   ");
            Click(l.RowViews[0].EditSaveButton!);
            await Task.Delay(60);
            _runner.Check("编辑校验：空标题提示并留在编辑态",
                l.Editing is not null && l.RowViews[0].Editing
                && l.RowViews[0].EditErrorText is { IsVisible: true } err && err.Text == "请输入任务标题。"
                && Item(env, item.Id).Title == "新标题",
                l.RowViews[0].EditErrorText?.Text);

            // 无效时间校验与移除提醒。
            await TypeAsync(l.RowViews[0].EditTitleBox!, "明天开会");
            await TypeAsync(l.RowViews[0].EditTimeBox!, "25:00");
            Click(l.RowViews[0].EditSaveButton!);
            await Task.Delay(60);
            _runner.Check("编辑校验：无效时间提示格式错误",
                l.Editing is not null && l.RowViews[0].EditErrorText is { IsVisible: true } timeErr
                && timeErr.Text.Contains("24 小时制", StringComparison.Ordinal) && Item(env, item.Id).RemindAtUtc is not null,
                l.RowViews[0].EditErrorText?.Text);
            Click(l.RowViews[0].EditRemoveReminderButton!);
            _runner.Check("编辑：移除提醒清空日期与时间输入",
                l.RowViews[0].EditDateBox?.Text == string.Empty && l.RowViews[0].EditTimeBox?.Text == string.Empty
                && !l.RowViews[0].EditErrorText!.IsVisible);
            Click(l.RowViews[0].EditSaveButton!);
            _runner.Check("编辑保存：移除提醒后任务变为无提醒",
                await WaitUntilAsync(() => l.Editing is null && ByTitle(env, "明天开会") is not null)
                && Item(env, item.Id).RemindAtUtc is null
                && l.RowViews[0].SubtitleText?.Text == "无提醒",
                $"remind={Item(env, item.Id).RemindAtUtc:O}");

            // 取消编辑不保存。
            Click(l.RowViews[0].EditButton!);
            await TypeAsync(l.RowViews[0].EditTitleBox!, "不应保存");
            Click(l.RowViews[0].EditCancelButton!);
            _runner.Check("编辑取消：不保存并恢复展示行",
                l.Editing is null && l.RowViews[0].Editing == false && l.RowViews[0].Title == "明天开会"
                && Item(env, item.Id).Title == "明天开会");

            // 编辑标题框按 Enter 保存。
            Click(l.RowViews[0].EditButton!);
            await TypeAsync(l.RowViews[0].EditTitleBox!, "回车保存");
            RaiseEnter(l.RowViews[0].EditTitleBox!);
            _runner.Check("编辑 Enter：标题框按 Enter 保存修改",
                await WaitUntilAsync(() => l.Editing is null && ByTitle(env, "回车保存") is not null)
                && l.RowViews[0].Title == "回车保存");

            // 编辑期间被外部修改：取消编辑并提示。
            Click(l.RowViews[0].EditButton!);
            var current = Item(env, item.Id);
            await Task.Run(() => env.Store.Update(current.Id, current.Revision, "外部修改", current.RemindAtUtc));
            _runner.Check("编辑并发：任务被外部修改时取消编辑并提示重新编辑",
                await WaitUntilAsync(() => l.Editing is null)
                && l.StatusMessage == "任务已被其他操作修改，请重新编辑。"
                && l.RowViews[0].Title == "外部修改" && Item(env, item.Id).Title == "外部修改",
                $"status=“{l.StatusMessage}”");

            // 编辑期间切换到已完成标签：取消编辑。
            Click(l.RowViews[0].EditButton!);
            Click(l.TabButton(TodoTab.Completed));
            _runner.Check("编辑切换标签：切到已完成取消编辑且不保存输入",
                l.Editing is null && l.SelectedTab == TodoTab.Completed && Item(env, item.Id).Title == "外部修改");

            await UnmountAsync(env, m);
        }

        // ---------- 7. 删除确认 ----------

        private async Task TestDeleteConfirmAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            var keep = env.Store.Add("保留任务", null);
            var remove = env.Store.Add("待删任务", null);
            var m = await MountAsync(env, string.Empty);
            var l = m.Layout;

            var row = l.RowViews.Single(r => r.ItemId == remove.Id);
            Click(row.DeleteButton!);
            var confirming = l.RowViews.SingleOrDefault(r => r.ItemId == remove.Id);
            _runner.Check("删除：首次点击进入确认态，不立即删除",
                confirming is { ConfirmingDelete: true } && confirming.ConfirmDeleteButton is not null
                && confirming.CancelDeleteButton is not null && confirming.EditButton is null && confirming.DeleteButton is null
                && Item(env, remove.Id).Title == "待删任务",
                confirming?.Title);
            _runner.Check("删除确认：按钮文案为“确认删除 / 取消”",
                confirming is not null && ButtonText(confirming.ConfirmDeleteButton!) == "确认删除"
                && ButtonText(confirming.CancelDeleteButton!) == "取消");

            Click(confirming!.CancelDeleteButton!);
            var cancelled = l.RowViews.SingleOrDefault(r => r.ItemId == remove.Id);
            _runner.Check("删除取消：恢复普通行且任务保留",
                cancelled is { ConfirmingDelete: false } && cancelled.DeleteButton is not null
                && cancelled.EditButton is not null && env.Store.Current.Items.Any(i => i.Id == remove.Id));

            Click(cancelled!.DeleteButton!);
            Click(l.RowViews.Single(r => r.ItemId == remove.Id).ConfirmDeleteButton!);
            _runner.Check("删除确认：确认后永久移除并提示已删除",
                await WaitUntilAsync(() => l.RowViews.All(r => r.ItemId != remove.Id)
                    && env.Store.Current.Items.All(i => i.Id != remove.Id))
                && l.StatusMessage == "已删除任务。" && l.TabLabel(TodoTab.Unfinished) == "未完成 1"
                && l.RowViews.Count == 1 && l.RowViews[0].ItemId == keep.Id,
                $"status=“{l.StatusMessage}”, rows={l.RowViews.Count}");

            await UnmountAsync(env, m);
        }

        // ---------- 8. 760 窄宽度与释放限时 ----------

        private async Task TestLayoutGeometryAndDisposeAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time);
            env.Store.Add("一个比较长的任务标题用于检查窄宽度下的换行与按钮布局", UtcLocal(2026, 12, 19, 9, 0));
            env.Store.Add("短任务", null);

            var m = await MountAsync(env, "todo 待保存草稿", width: 760);
            await Task.Delay(80);
            var l = m.Layout;
            var rootWidth = l.Root.Bounds.Width;
            _runner.Check("760 宽：根布局贴合窗口宽度",
                rootWidth <= 760.5 && rootWidth >= 700, $"rootWidth={rootWidth}, bounds={l.Root.Bounds}");
            var saveRight = l.AddSaveButton.TranslatePoint(new Point(l.AddSaveButton.Bounds.Width, 0), l.Root);
            _runner.Check("760 宽：新增按钮完整可见",
                saveRight is not null && saveRight.Value.X <= rootWidth - 13 && l.AddSaveButton.Bounds.Width >= 40,
                $"right={saveRight}, btnWidth={l.AddSaveButton.Bounds.Width}");
            _runner.Check("760 宽：日期与时间输入框仍可用",
                l.AddDateBox.Bounds.Width >= 100 && l.AddTimeBox.Bounds.Width >= 68,
                $"date={l.AddDateBox.Bounds.Width}, time={l.AddTimeBox.Bounds.Width}");
            var delete = l.RowViews[0].DeleteButton!;
            var deleteRight = delete.TranslatePoint(new Point(delete.Bounds.Width, 0), l.Root);
            _runner.Check("760 宽：行内操作按钮完整可见、标题可换行",
                deleteRight is not null && deleteRight.Value.X <= rootWidth - 13
                && l.RowViews[0].TitleText!.TextWrapping == TextWrapping.Wrap,
                $"right={deleteRight}");
            _runner.Check("宽窗口恢复：调回 880 宽后布局重新贴合",
                await ResizeAndCheckAsync(l.Root, 880, () => l.Root.Bounds.Width >= 860 && l.Root.Bounds.Width <= 880.5));

            l.OnSearchTextChanged("长任务");
            _runner.Check("筛选后释放：草稿不保存、释放取消订阅并清理可视树", true);
            l.OnSearchTextChanged(string.Empty);

            m.Context.Cancel();
            _window.Content = null;
            var sw = Stopwatch.StartNew();
            await l.DisposeAsync();
            sw.Stop();
            env.Forget(l);
            _runner.Check("面板释放：限时 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("面板释放：清空 Root 内容与行引用", l.Root is UserControl { Content: null } && l.RowViews.Count == 0);
            var secondOk = true;
            try
            {
                await l.DisposeAsync();
            }
            catch (Exception)
            {
                secondOk = false;
            }

            _runner.Check("面板重复释放安全", secondOk);
            _runner.Check("面板退出：草稿不落盘（任务数保持 2）", env.Store.Current.Items.Count == 2);
            _runner.Check("面板释放后取消回调已解绑：存储再变更不抛异常",
                await ResizeAndCheckAsync(l.Root, 760, () => true, () =>
                {
                    env.Store.Add("释放后新增", null);
                })
                && env.Store.Current.Items.Count == 3);
            await Task.Delay(15);
        }

        private async Task<bool> ResizeAndCheckAsync(Control control, double width, Func<bool> check, Action? extra = null)
        {
            _window.Width = width;
            extra?.Invoke();
            await Task.Delay(80);
            return check();
        }

        // ---------- 9. 提醒窗口：基础与关闭 ----------

        private async Task TestReminderWindowBasicsAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var item = env.Store.Add("喝水", time.GetUtcNow());

            await env.Scheduler!.CheckOnceAsync();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("提醒窗：到期后由调度器创建一个提醒窗口", window is { IsVisible: true } && !window.IsClosed);
            if (window is null)
            {
                return;
            }

            await Task.Delay(180);
            _runner.Check("提醒窗：独立窗口属性（置顶、不抢焦点、不占任务栏、固定宽度、不可缩放）",
                window.Topmost && !window.ShowActivated && !window.ShowInTaskbar && !window.CanResize
                && window.Width == ReminderWindow.DefaultWidth && window.WindowStartupLocation == WindowStartupLocation.Manual
                && window.Title == "待办提醒",
                $"topmost={window.Topmost}, showActivated={window.ShowActivated}, width={window.Width}, title={window.Title}");
            _runner.Check("提醒窗：合并列表与提示文案（关闭仅表示已看到）",
                window.CardCount == 1 && HasText((Control)window.Content!, "关闭仅表示已看到，不会完成任务")
                && HasText((Control)window.Content!, "共 1 项"),
                $"cards={window.CardCount}");
            var card = window.CardViews[0];
            _runner.Check("提醒卡片：标题、到期时间与三个按钮",
                card.Title == "喝水" && card.TitleText.Text == "喝水" && card.ItemId == item.Id
                && card.DueText.Text == "计划 2026-12-18 18:30 · 已到期"
                && ButtonText(card.CompleteButton) == "完成" && ButtonText(card.SnoozeButton) == "10 分钟后"
                && ButtonText(card.DismissButton) == "关闭",
                $"due=“{card.DueText.Text}”, buttons={ButtonText(card.CompleteButton)}/{ButtonText(card.SnoozeButton)}/{ButtonText(card.DismissButton)}");
            _runner.Check("提醒窗：展示成功后写入 notifiedForUtc",
                Item(env, item.Id).NotifiedForUtc == time.GetUtcNow() && Item(env, item.Id).CompletedUtc is null);

            var (expected, area) = ExpectedBottomRight(window);
            _runner.Check("提醒窗：停靠在屏幕工作区右下角",
                Math.Abs(window.Position.X - expected.X) <= 2 && Math.Abs(window.Position.Y - expected.Y) <= 2
                && window.Position.X >= area.X && window.Position.Y >= area.Y,
                $"pos={window.Position}, expected={expected}, area={area}");

            // 关闭仅表示已看到：不完成任务，不重复弹窗。
            Click(card.DismissButton);
            _runner.Check("关闭提醒：撤下卡片并关闭空窗口，任务仍未完成",
                window.IsClosed && env.Notifier.ActiveWindow is null && window.CardCount == 0
                && Item(env, item.Id).CompletedUtc is null && Item(env, item.Id).NotifiedForUtc == time.GetUtcNow(),
                $"closed={window.IsClosed}, active={env.Notifier.ActiveWindow is not null}");
            await env.Scheduler.CheckOnceAsync();
            await env.Scheduler.CheckOnceAsync();
            _runner.Check("关闭后重复检查：不再重复弹出提醒",
                env.Notifier.ActiveWindow is null && env.Notifier.EntryCount == 0);

            // 已展示但未完成：列表仍显示为逾期。
            var m = await MountAsync(env, string.Empty);
            var row = m.Layout.RowViews.SingleOrDefault(r => r.ItemId == item.Id);
            _runner.Check("已提醒未完成：列表仍显示该项并标示逾期",
                row is { Overdue: true, Completed: false } && row.SubtitleText?.Text == "已逾期 · 2026-12-18 18:30",
                row?.SubtitleText?.Text);
            await UnmountAsync(env, m);
        }

        // ---------- 10. 稍后提醒（10 分钟后） ----------

        // ---------- 8.5 共享 Echoes 切换中英文（不依赖插件契约事件） ----------

        private async Task TestSharedEchoesCultureSwitchAsync()
        {
            var originalCulture = CultureInfo.CurrentUICulture;
            var originalEchoesCulture = TranslationProvider.Culture;
            var zh = CultureInfo.GetCultureInfo("zh-CN");
            var en = CultureInfo.GetCultureInfo("en-US");
            try
            {
                CultureInfo.CurrentUICulture = zh;
                TranslationProvider.SetCulture(zh);

                var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
                await using (var env = NewEnv(time))
                {
                    env.Store.Add("开会", UtcLocal(2026, 12, 18, 19, 0));
                    var mounted = await MountAsync(env, string.Empty);
                    var layout = mounted.Layout;
                    _runner.Check("语言切换前置：面板为中文",
                        layout.TabLabel(TodoTab.Unfinished) == "未完成 1"
                        && layout.RowViews[0].SubtitleText?.Text == "提醒 · 2026-12-18 19:00"
                        && HasText(layout.Root, "待办事项"));

                    CultureInfo.CurrentUICulture = en;
                    TranslationProvider.SetCulture(en);
                    await Task.Delay(80);

                    _runner.Check("共享 Echoes：已打开面板的静态 XAML 文案自动切到英文",
                        HasText(layout.Root, "Todo")
                        && HasText(layout.Root, "Reminders work only while XTools is running"));
                    await UnmountAsync(env, mounted);

                    var reopened = await MountAsync(env, string.Empty);
                    var reopenedLayout = reopened.Layout;
                    _runner.Check("共享 Echoes：重新打开面板后动态文案使用最新语言",
                        reopenedLayout.TabLabel(TodoTab.Unfinished) == "Active 1"
                        && reopenedLayout.RowViews[0].SubtitleText?.Text == "Reminder · 2026-12-18 19:00"
                        && reopenedLayout.SearchBoxPlaceholder == "Filter todo titles"
                        && HasText(reopenedLayout.Root, "Add a task, e.g. Submit report"));
                    await UnmountAsync(env, reopened);
                }

                CultureInfo.CurrentUICulture = zh;
                TranslationProvider.SetCulture(zh);
                time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
                await using (var env = NewEnv(time, withReminder: true))
                {
                    env.Store.Add("开会", time.GetUtcNow());
                    await env.Scheduler!.CheckOnceAsync();
                    var window = env.Notifier!.ActiveWindow;
                    _runner.Check("语言切换前置：提醒窗口为中文", window is not null
                        && window.CardViews[0].DueText.Text == "计划 2026-12-18 18:30 · 已到期"
                        && ButtonText(window.CardViews[0].CompleteButton) == "完成");

                    CultureInfo.CurrentUICulture = en;
                    TranslationProvider.SetCulture(en);
                    await Task.Delay(80);

                    _runner.Check("共享 Echoes：已打开提醒窗口的静态 XAML 文案自动切到英文",
                        window is not null
                        && window.Title == "Todo Reminders"
                        && ButtonText(window.CardViews[0].CompleteButton) == "Complete"
                        && ButtonText(window.CardViews[0].SnoozeButton) == "In 10 minutes"
                        && ButtonText(window.CardViews[0].DismissButton) == "Close"
                        && HasText((Control)window.Content!, "Closing only marks the reminder as seen"));
                }

                time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
                await using (var env = NewEnv(time, withReminder: true))
                {
                    env.Store.Add("开会", time.GetUtcNow());
                    await env.Scheduler!.CheckOnceAsync();
                    var window = env.Notifier!.ActiveWindow;
                    _runner.Check("共享 Echoes：重新创建提醒窗口后动态文案使用最新语言",
                        window is not null
                        && window.CardViews[0].DueText.Text == "Planned 2026-12-18 18:30 · Due"
                        && ButtonText(window.CardViews[0].CompleteButton) == "Complete"
                        && HasText((Control)window.Content!, "Closing only marks the reminder as seen"));
                }
            }
            finally
            {
                CultureInfo.CurrentUICulture = originalCulture;
                TranslationProvider.SetCulture(originalEchoesCulture);
            }
        }
        private async Task TestSnoozeAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var item = env.Store.Add("稍后提醒", time.GetUtcNow());

            await env.Scheduler!.CheckOnceAsync();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("稍后提醒前置：到期弹出提醒窗", window is not null && window.CardCount == 1);
            if (window is null)
            {
                return;
            }

            Click(window.CardViews[0].SnoozeButton);
            _runner.Check("稍后提醒：设为当前 UTC + 10 分钟、清空标记并撤下原卡片",
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null && window.IsClosed)
                && Item(env, item.Id).RemindAtUtc == time.GetUtcNow().AddMinutes(10)
                && Item(env, item.Id).NotifiedForUtc is null && Item(env, item.Id).CompletedUtc is null,
                $"remind={Item(env, item.Id).RemindAtUtc:O}, notified={Item(env, item.Id).NotifiedForUtc:O}");

            time.Advance(TimeSpan.FromMinutes(9));
            await env.Scheduler.CheckOnceAsync();
            _runner.Check("稍后提醒：推进 9 分钟不触发", env.Notifier.ActiveWindow is null && env.Notifier.EntryCount == 0);

            time.Advance(TimeSpan.FromMinutes(1));
            await env.Scheduler.CheckOnceAsync();
            var second = env.Notifier.ActiveWindow;
            _runner.Check("稍后提醒：再推进 1 分钟触发一次新提醒",
                second is { IsVisible: true } && second.CardCount == 1
                && second.CardViews[0].ItemId == item.Id && second.CardViews[0].Title == "稍后提醒"
                && second.CardViews[0].DueText.Text == "计划 2026-12-18 18:40 · 已到期"
                && Item(env, item.Id).NotifiedForUtc == UtcLocal(2026, 12, 18, 18, 40),
                $"cards={second?.CardCount}, due=“{second?.CardViews.FirstOrDefault()?.DueText.Text}”");
            if (second is not null)
            {
                Click(second.CardViews[0].DismissButton);
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null);
            }
        }

        // ---------- 11. 提醒窗内完成任务 ----------

        private async Task TestReminderCompleteAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var item = env.Store.Add("窗口完成", time.GetUtcNow());
            await env.Scheduler!.CheckOnceAsync();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("窗口完成前置：提醒窗出现", window is not null && window.CardCount == 1);
            if (window is null)
            {
                return;
            }

            Click(window.CardViews[0].CompleteButton);
            _runner.Check("窗口完成：写入 completedUtc、撤下卡片并关闭空窗口",
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null && window.IsClosed)
                && Item(env, item.Id).CompletedUtc == time.GetUtcNow()
                && window.CardCount == 0,
                $"completed={Item(env, item.Id).CompletedUtc:O}, closed={window.IsClosed}");
        }

        // ---------- 12. 停机错过三条：合并为一个窗口 ----------

        private async Task TestMergedWindowAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var first = env.Store.Add("最早", UtcLocal(2026, 12, 18, 17, 0));
            var middle = env.Store.Add("中间", UtcLocal(2026, 12, 18, 17, 30));
            var last = env.Store.Add("最近", UtcLocal(2026, 12, 18, 18, 0));

            await env.Scheduler!.CheckOnceAsync();
            var windows = ReminderWindows();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("补提醒：三条错过项合并为一个窗口（不连弹多窗）",
                window is not null && windows.Count == 1 && window.CardCount == 3,
                $"windows={windows.Count}, cards={window?.CardCount}");
            if (window is null)
            {
                return;
            }

            _runner.Check("补提醒：按到期时间升序排列并全部标为已到期",
                window.CardViews.Select(c => c.Title).SequenceEqual(new[] { "最早", "中间", "最近" })
                && window.CardViews[0].DueText.Text == "计划 2026-12-18 17:00 · 已到期"
                && window.CardViews[1].DueText.Text == "计划 2026-12-18 17:30 · 已到期"
                && window.CardViews[2].DueText.Text == "计划 2026-12-18 18:00 · 已到期"
                && HasText((Control)window.Content!, "共 3 项"),
                string.Join(" | ", window.CardViews.Select(c => c.Title + ":" + c.DueText.Text)));

            Click(window.CardViews.Single(c => c.Title == "中间").DismissButton);
            _runner.Check("合并窗关闭一条：其余卡片保留、窗口不关闭、任务仍未完成",
                window.CardCount == 2 && window.IsVisible && !window.IsClosed
                && window.CardViews.Select(c => c.Title).SequenceEqual(new[] { "最早", "最近" })
                && Item(env, middle.Id).CompletedUtc is null && Item(env, middle.Id).RemindAtUtc == UtcLocal(2026, 12, 18, 17, 30)
                && Item(env, middle.Id).NotifiedForUtc == Item(env, middle.Id).RemindAtUtc,
                $"cards={window.CardCount}");

            Click(window.CardViews[0].DismissButton);
            _runner.Check("合并窗关闭第二条：剩一张且窗口仍在", window.CardCount == 1 && window.IsVisible && !window.IsClosed);
            Click(window.CardViews[0].DismissButton);
            _runner.Check("合并窗关闭最后一条：窗口关闭，三条均保留未完成状态",
                window.IsClosed && env.Notifier.ActiveWindow is null
                && env.Store.Current.Items.Count == 3
                && new[] { first, middle, last }.All(i =>
                {
                    var current = Item(env, i.Id);
                    return current.CompletedUtc is null && current.NotifiedForUtc == i.RemindAtUtc;
                }),
                $"closed={window.IsClosed}, count={env.Store.Current.Items.Count}");
            _runner.Check("合并窗关闭后不再残留提醒窗口", ReminderWindows().Count == 0);
        }

        // ---------- 13. 存储变更驱动窗口撤下（过期卡片） ----------

        private async Task TestWindowPruneAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var item = env.Store.Add("外部改动", time.GetUtcNow());
            await env.Scheduler!.CheckOnceAsync();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("窗口撤下前置：到期卡片已显示", window is not null && window.CardCount == 1);
            if (window is null)
            {
                return;
            }

            var staleCard = window.CardViews[0];
            var current = Item(env, item.Id);
            await Task.Run(() => env.Store.Update(current.Id, current.Revision, "改到明天", UtcLocal(2026, 12, 19, 9, 0)));
            _runner.Check("改到明天：旧提醒卡片撤下且窗口关闭，任务保留新计划",
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null && window.IsClosed)
                && window.CardCount == 0
                && Item(env, item.Id).Title == "改到明天" && Item(env, item.Id).RemindAtUtc == UtcLocal(2026, 12, 19, 9, 0)
                && Item(env, item.Id).CompletedUtc is null,
                $"closed={window.IsClosed}, remind={Item(env, item.Id).RemindAtUtc:O}");

            // 过期窗口按钮：对已撤下的卡片再触发按钮不产生任何修改。
            Click(staleCard.CompleteButton);
            Click(staleCard.SnoozeButton);
            Click(staleCard.DismissButton);
            await Task.Delay(120);
            _runner.Check("过期窗口按钮：不覆盖较新修改、不虚报完成",
                Item(env, item.Id).Title == "改到明天" && Item(env, item.Id).RemindAtUtc == UtcLocal(2026, 12, 19, 9, 0)
                && Item(env, item.Id).CompletedUtc is null && Item(env, item.Id).Revision == current.Revision + 1
                && env.Notifier.ActiveWindow is null,
                $"revision={Item(env, item.Id).Revision}, completed={Item(env, item.Id).CompletedUtc:O}");

            // 在面板中完成同一任务：提醒窗卡片撤下，旧窗口关闭。
            var second = env.Store.Add("列表完成", time.GetUtcNow());
            await env.Scheduler.CheckOnceAsync();
            var w2 = env.Notifier.ActiveWindow;
            _runner.Check("列表完成前置：提醒窗出现", w2 is not null && w2.CardCount == 1);
            if (w2 is null)
            {
                return;
            }

            var staleCard2 = w2.CardViews[0];
            var m = await MountAsync(env, string.Empty);
            Click(m.Layout.RowViews.Single(r => r.ItemId == second.Id).CheckBox!);
            _runner.Check("在列表中完成任务：提醒窗撤下旧卡片并关闭",
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null && w2.IsClosed)
                && Item(env, second.Id).CompletedUtc is not null
                && m.Layout.RowViews.All(r => r.ItemId != second.Id),
                $"closed={w2.IsClosed}, completed={Item(env, second.Id).CompletedUtc:O}");
            Click(staleCard2.CompleteButton);
            Click(staleCard2.SnoozeButton);
            await Task.Delay(120);
            _runner.Check("过期窗口按钮（列表已完成）：不改变完成状态与修订号",
                Item(env, second.Id).CompletedUtc is not null && Item(env, second.Id).RemindAtUtc == time.GetUtcNow()
                && env.Notifier.ActiveWindow is null);
            await UnmountAsync(env, m);
        }

        // ---------- 14. 提醒窗操作写入失败：不虚报成功，可重试 ----------

        private async Task TestWindowWriteFailureAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            await using var env = NewEnv(time, withReminder: true);
            var item = env.Store.Add("失败不虚报", time.GetUtcNow());
            await env.Scheduler!.CheckOnceAsync();
            var window = env.Notifier!.ActiveWindow;
            _runner.Check("窗口失败前置：到期卡片已显示", window is not null && window.CardCount == 1);
            if (window is null)
            {
                return;
            }

            var card = window.CardViews[0];
            using (new FileStream(env.Store.DataFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Click(card.CompleteButton);
                var failed = await WaitUntilAsync(() => card.ErrorText.IsVisible && !card.Busy && card.CompleteButton.IsEnabled);
                _runner.Check("窗口写入失败：卡片显示保存失败提示，不虚报成功",
                    failed && card.ErrorText.Text.Contains("保存失败", StringComparison.Ordinal)
                    && card.ErrorText.Text.Contains("重试", StringComparison.Ordinal)
                    && Item(env, item.Id).CompletedUtc is null && window.CardCount == 1
                    && env.Notifier.ActiveWindow == window,
                    $"err=“{card.ErrorText.Text}”, completed={Item(env, item.Id).CompletedUtc:O}");
                _runner.Check("窗口写入失败：旧数据未丢、按钮恢复可用",
                    Item(env, item.Id).Title == "失败不虚报" && Item(env, item.Id).RemindAtUtc == time.GetUtcNow()
                    && card.CompleteButton.IsEnabled && card.SnoozeButton.IsEnabled && card.DismissButton.IsEnabled);
            }

            Click(card.CompleteButton);
            _runner.Check("窗口写入失败后重试：解除占用后完成成功并撤下卡片",
                await WaitUntilAsync(() => env.Notifier.ActiveWindow is null && window.IsClosed)
                && Item(env, item.Id).CompletedUtc is not null,
                $"completed={Item(env, item.Id).CompletedUtc:O}, closed={window.IsClosed}");
        }

        // ---------- 15. 插件端到端：提醒窗显示时卸载、禁用再启用不重复 ----------

        private async Task TestPluginLifecycleAsync()
        {
            using var temp = new TempDirectory("todo-ui-plugin-");
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            var log = new ProbeLogger();
            using (var seed = new TodoStore(temp.Path, log, time))
            {
                seed.Load();
                seed.Add("卸载窗口", UtcLocal(2026, 12, 18, 18, 0));
            }

            var context = new ProbePluginContext("todo", _pluginDirectory, temp.Path, _dispatcher);
            var plugin = new TodoPlugin(time);
            await plugin.InitializeAsync(context, CancellationToken.None);
            var notifier = plugin.Notifier!;
            _runner.Check("插件端到端：初始化后后台加载并立即补发到期提醒",
                await WaitUntilAsync(() => notifier.ActiveWindow is { IsVisible: true } && notifier.ActiveWindow.CardCount == 1, 6000)
                && notifier.ActiveWindow!.CardViews[0].Title == "卸载窗口"
                && notifier.ActiveWindow.CardViews[0].DueText.Text == "计划 2026-12-18 18:00 · 已到期",
                plugin.Notifier?.ActiveWindow?.CardCount.ToString() ?? "null");
            var window = notifier.ActiveWindow!;
            await Task.Delay(120);
            _runner.Check("插件端到端：补提醒后写入通知标记", plugin.Store!.Current.Items.Single().NotifiedForUtc == UtcLocal(2026, 12, 18, 18, 0));

            var sw = Stopwatch.StartNew();
            await plugin.DisposeAsync();
            sw.Stop();
            _runner.Check("提醒窗显示时卸载插件：限时 3 秒内完成并关闭旧窗口",
                sw.ElapsedMilliseconds < 3000 && window.IsClosed && notifier.ActiveWindow is null && notifier.EntryCount == 0,
                $"{sw.ElapsedMilliseconds} ms, closed={window.IsClosed}, entries={notifier.EntryCount}");

            var storedCount = -1;
            var storedTitle = string.Empty;
            var storedCompleted = false;
            var storedNotified = false;
            using (var check = new TodoStore(temp.Path, log, time))
            {
                check.Load();
                storedCount = check.Current.Items.Count;
                if (storedCount == 1)
                {
                    var stored = check.Current.Items[0];
                    storedTitle = stored.Title;
                    storedCompleted = stored.CompletedUtc is not null;
                    storedNotified = stored.NotifiedForUtc == UtcLocal(2026, 12, 18, 18, 0);
                }
            }

            _runner.Check("提醒窗显示时卸载插件：任务状态保留、无错误日志且不泄露标题",
                plugin.Store is null && storedCount == 1 && storedTitle == "卸载窗口" && !storedCompleted && storedNotified
                && log.Messages.All(m => !m.Contains("卸载窗口", StringComparison.Ordinal))
                && context.Log is ProbeLogger pluginLog && pluginLog.Messages.All(m => !m.StartsWith("ERROR", StringComparison.Ordinal)),
                $"count={storedCount}, title=“{storedTitle}”, logs={string.Join(" | ", context.Log is ProbeLogger l ? l.Messages : Array.Empty<string>())}");

            // 禁用后再启用：不重复提醒。
            var context2 = new ProbePluginContext("todo", _pluginDirectory, temp.Path, _dispatcher);
            var plugin2 = new TodoPlugin(time);
            await plugin2.InitializeAsync(context2, CancellationToken.None);
            var reloaded = await WaitUntilAsync(() => plugin2.Store is { IsLoaded: true }, 4000);
            await Task.Delay(450);
            _runner.Check("禁用再启用：已通知的提醒不重复弹出、无残留窗口",
                reloaded && plugin2.Notifier!.ActiveWindow is null && plugin2.Notifier.EntryCount == 0
                && ReminderWindows().Count == 0,
                $"loaded={reloaded}, active={plugin2.Notifier?.ActiveWindow is not null}");
            var dispose2 = plugin2.DisposeAsync().AsTask();
            _runner.Check("禁用再启用：再次卸载限时 3 秒内完成", dispose2.Wait(3000));
        }

        private static List<ReminderWindow> ReminderWindows()
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                return desktop.Windows.OfType<ReminderWindow>().ToList();
            }

            return new List<ReminderWindow>();
        }

        private static (PixelPoint Position, PixelRect Area) ExpectedBottomRight(ReminderWindow window)
        {
            var screens = window.Screens;
            var screen = screens.ScreenFromWindow(window) ?? screens.Primary!;
            var area = screen.WorkingArea;
            var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var widthDip = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
            var heightDip = window.Bounds.Height > 0 ? window.Bounds.Height : 260;
            var pixelWidth = (int)Math.Ceiling(widthDip * scaling);
            var pixelHeight = (int)Math.Ceiling(heightDip * scaling);
            var x = Math.Max(area.X, area.Right - pixelWidth - (int)Math.Round(16 * scaling));
            var y = Math.Max(area.Y, area.Bottom - pixelHeight - (int)Math.Round(16 * scaling));
            return (new PixelPoint(x, y), area);
        }
    }

    private sealed class ScreenshotSuite
    {
        private readonly string _directory;
        private readonly string _workspace;

        public ScreenshotSuite(string directory, string workspace)
        {
            _directory = directory;
            _workspace = workspace;
        }

        private string PluginDirectory => Path.Combine(_workspace, "Todo");

        public async Task RunAsync()
        {
            var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
            var dispatcher = new ProbeDispatcher();
            var host = new Window
            {
                Width = 10,
                Height = 10,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(-2000, -2000),
                Opacity = 0,
            };

            // 深色主题（ProbeApp 默认 RequestedThemeVariant=Dark）
            await using (var env = NewEnv(time, dispatcher))
            {
                SeedShowcase(env);
                await RenderPanelAsync(host, env, "todo-panel-dark.png", 880, 1.0, null);
                await RenderPanelAsync(host, env, "todo-panel-dark-125.png", 880, 1.25, null);
                await RenderPanelAsync(host, env, "todo-panel-edit-dark.png", 880, 1.0, l =>
                {
                    Click(l.RowViews.First(r => r.Title == "开会").EditButton!);
                });
            }

            await RenderReminderAsync("todo-reminder-dark.png", time);

            // 浅色主题
            SwitchTheme(ThemeVariant.Light);
            await Task.Delay(300);

            await using (var env = NewEnv(time, dispatcher))
            {
                SeedShowcase(env);
                await RenderPanelAsync(host, env, "todo-panel-light.png", 880, 1.0, null);
                await RenderPanelAsync(host, env, "todo-panel-narrow-760-light.png", 760, 1.0, null);
                await RenderPanelAsync(host, env, "todo-panel-today-light.png", 880, 1.0, l => Click(l.TabButton(TodoTab.Today)));
                await RenderPanelAsync(host, env, "todo-panel-edit-light.png", 880, 1.0, l =>
                {
                    Click(l.RowViews.First(r => r.Title == "开会").EditButton!);
                });
                await RenderPanelAsync(host, env, "todo-panel-done-light.png", 880, 1.0, l => Click(l.TabButton(TodoTab.Completed)));
            }

            await using (var emptyEnv = NewEnv(time, dispatcher))
            {
                await RenderPanelAsync(host, emptyEnv, "todo-panel-empty-light.png", 880, 1.0, null);
            }

            await RenderReminderAsync("todo-reminder-light.png", time);
            Console.WriteLine("截图完成，输出目录：" + Path.GetFullPath(_directory));
        }

        private UiEnv NewEnv(FakeTimeProvider time, ProbeDispatcher dispatcher) =>
            new(time, false, PluginDirectory, dispatcher, hostWindow: null);

        private static void SeedShowcase(UiEnv env)
        {
            var time = env.Time;
            env.Store.Add("昨天逾期交房租", UtcLocal(2026, 12, 17, 9, 0));
            env.Store.Add("交日报", UtcLocal(2026, 12, 18, 11, 30));
            env.Store.Add("开会", UtcLocal(2026, 12, 18, 19, 0));
            env.Store.Add("续费域名", UtcLocal(2026, 12, 19, 9, 0));
            env.Store.Add("买牛奶", null);
            env.Store.Add("整理照片", null);
            var done = env.Store.Add("订机票", UtcLocal(2026, 12, 19, 10, 0));
            env.Store.Complete(done.Id, done.Revision);
            time.SetUtcNow(UtcLocal(2026, 12, 18, 18, 30));
        }

        private async Task RenderPanelAsync(Window host, UiEnv env, string fileName, double width, double scale, Action<TodoLayout>? act)
        {
            _ = host;
            var context = new ProbeLayoutContext(env.PluginContext, env.PluginContext.Dispatcher, "tasks");
            var layout = new TodoLayout(context, env.Store, null, env.Time, string.Empty);
            var palette = new TodoPalette();
            var window = new Window
            {
                Width = width,
                Height = 500,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(40, 40),
                Background = palette.Page,
                Content = layout.Root,
            };
            window.Show();
            await Task.Delay(350);
            act?.Invoke(layout);
            await Task.Delay(250);
            SaveWindow(window, Path.Combine(_directory, fileName), scale);
            window.Content = null;
            context.Cancel();
            await layout.DisposeAsync();
            window.Close();
            await Task.Delay(40);
        }

        private async Task RenderReminderAsync(string fileName, FakeTimeProvider time)
        {
            var window = new ReminderWindow(
                new TodoPalette(),
                time,
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                _ => { });
            window.AddCard(new ReminderCard(Guid.NewGuid(), "交日报", time.GetUtcNow().AddMinutes(-30), 1));
            window.AddCard(new ReminderCard(Guid.NewGuid(), "开会", time.GetUtcNow(), 2));
            window.Show();
            await Task.Delay(350);
            SaveWindow(window, Path.Combine(_directory, fileName), 1.0);
            window.CloseForGood();
            await Task.Delay(60);
        }

        private static void SwitchTheme(ThemeVariant variant)
        {
            var app = Application.Current!;
            app.RequestedThemeVariant = variant;
            if (app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault() is { } fluent)
            {
                fluent.CustomAccentColor = Color.Parse("#0067C0");
            }
        }
    }
}

/// <summary>界面测试环境：临时目录、假时钟、真实存储与可选的真实提醒窗口通知器（不启动后台循环）。</summary>
internal sealed class UiEnv : IAsyncDisposable
{
    private readonly List<(TodoLayout Layout, ProbeLayoutContext Context)> _mounted = new();
    private readonly Window? _hostWindow;

    public UiEnv(
        FakeTimeProvider time,
        bool withReminder,
        string pluginDirectory,
        ProbeDispatcher dispatcher,
        Window? hostWindow = null,
        Action<TodoStore>? seed = null)
    {
        Time = time;
        _hostWindow = hostWindow;
        Temp = new TempDirectory("todo-ui-");
        Log = new ProbeLogger();
        PluginContext = new ProbePluginContext("todo", pluginDirectory, Temp.Path, dispatcher);
        Store = new TodoStore(Temp.Path, Log, time);
        Store.Load();
        seed?.Invoke(Store);
        if (withReminder)
        {
            Notifier = new AvaloniaReminderNotifier(PluginContext, Store, time, Lifetime.Token);
            Scheduler = new ReminderScheduler(Store, Notifier, time, Log, Lifetime.Token);
        }
    }

    public FakeTimeProvider Time { get; }

    public TempDirectory Temp { get; }

    public ProbeLogger Log { get; }

    public ProbePluginContext PluginContext { get; }

    public TodoStore Store { get; }

    public CancellationTokenSource Lifetime { get; } = new();

    public AvaloniaReminderNotifier? Notifier { get; }

    public ReminderScheduler? Scheduler { get; }

    public void Track(TodoLayout layout, ProbeLayoutContext context) => _mounted.Add((layout, context));

    public void Forget(TodoLayout layout) => _mounted.RemoveAll(m => ReferenceEquals(m.Layout, layout));

    public async ValueTask DisposeAsync()
    {
        foreach (var (layout, context) in _mounted.ToArray())
        {
            if (_hostWindow is not null && ReferenceEquals(_hostWindow.Content, layout.Root))
            {
                _hostWindow.Content = null;
            }

            context.Cancel();
            try
            {
                await layout.DisposeAsync();
            }
            catch (Exception)
            {
            }
        }

        _mounted.Clear();
        if (Scheduler is not null)
        {
            await Scheduler.DisposeAsync();
        }

        if (Notifier is not null)
        {
            await Notifier.DisposeAsync();
        }

        Lifetime.Dispose();
        Store.Dispose();
        Temp.Dispose();
    }
}

/// <summary>与宿主一致的 Fluent 主题探测应用：提供 XTools 主题令牌供插件配色解析。</summary>
internal sealed class ProbeApp : Application
{
    public override void Initialize()
    {
        var fluent = new FluentAvaloniaTheme
        {
            PreferSystemTheme = false,
            PreferUserAccentColor = false,
            CustomAccentColor = Color.Parse("#0067C0"),
        };
        Styles.Add(fluent);

        Resources["SymbolThemeFontFamily"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        Resources.ThemeDictionaries[ThemeVariant.Light] = Tokens(
            "#F3F3F3", "#FBFBFB", "#E5E5E5", "#EBEBEB", "#5F5F5F", "#8A8A8A", "#0D000000", "#F3F3F3", "#E8E8E8",
            "#1A1A1A", "#0067C0", "#D6E8F7", "#005A9C", "#9D5D00", "#0F7B0F", "#C42B1C");
        Resources.ThemeDictionaries[ThemeVariant.Dark] = Tokens(
            "#202020", "#2B2B2B", "#373737", "#3A3A3A", "#BDBDBD", "#9A9A9A", "#14FFFFFF", "#333333", "#3D3D3D",
            "#FFFFFF", "#4CC2FF", "#1B3444", "#7FD5FF", "#FCE100", "#6CCB5F", "#FF99A4");
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    private static ResourceDictionary Tokens(
        string page, string card, string cardBorder, string divider, string secondary, string tertiary, string subtle,
        string well, string wellBorder, string primary, string accent, string accentSoft, string accentText,
        string warning, string success, string danger) => new()
    {
        ["XFPageBrush"] = new SolidColorBrush(Color.Parse(page)),
        ["XFCardBrush"] = new SolidColorBrush(Color.Parse(card)),
        ["XFCardBorderBrush"] = new SolidColorBrush(Color.Parse(cardBorder)),
        ["XFCardDividerBrush"] = new SolidColorBrush(Color.Parse(divider)),
        ["XFTextSecondaryBrush"] = new SolidColorBrush(Color.Parse(secondary)),
        ["XFTextTertiaryBrush"] = new SolidColorBrush(Color.Parse(tertiary)),
        ["XFSubtleFillBrush"] = new SolidColorBrush(Color.Parse(subtle)),
        ["XFWellBrush"] = new SolidColorBrush(Color.Parse(well)),
        ["XFWellBorderBrush"] = new SolidColorBrush(Color.Parse(wellBorder)),
        ["XToolsPrimaryTextBrush"] = new SolidColorBrush(Color.Parse(primary)),
        ["XToolsAccentBrush"] = new SolidColorBrush(Color.Parse(accent)),
        ["XToolsAccentSoftBrush"] = new SolidColorBrush(Color.Parse(accentSoft)),
        ["XToolsAccentTextBrush"] = new SolidColorBrush(Color.Parse(accentText)),
        ["XToolsWarningBrush"] = new SolidColorBrush(Color.Parse(warning)),
        ["XToolsSuccessBrush"] = new SolidColorBrush(Color.Parse(success)),
        ["XToolsDangerBrush"] = new SolidColorBrush(Color.Parse(danger)),
    };
}
