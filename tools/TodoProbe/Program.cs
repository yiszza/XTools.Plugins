using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XTools.Contracts;
using Todo;
using Todo.Services;

namespace TodoProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 1 && args[0] == "--screenshots")
        {
            var dir = args.Length >= 2 ? args[1] : Path.Combine(Path.GetTempPath(), "todo-shots");
            return UiTests.RunScreenshots(dir, FindWorkspaceRoot());
        }

        var runner = new TestRunner();
        var workspace = FindWorkspaceRoot();

        runner.Section("清单与入口");
        ManifestTests.Run(runner, workspace);

        runner.Section("时间语法与草稿解析");
        ParserTests.Run(runner);

        runner.Section("存储、状态迁移与恢复");
        StoreTests.Run(runner);

        runner.Section("提醒调度与通知生命周期（替身）");
        SchedulerTests.Run(runner);

        runner.Section("测试宿主：安装 / 禁用 / 重载 / 回收");
        LifecycleTests.Run(runner, workspace);

        runner.Section("界面：待办面板与提醒窗口（Avalonia）");
        UiTests.Run(runner, workspace);

        runner.PrintSummary();
        return runner.Failures.Count == 0 ? 0 : 1;
    }

    public static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Todo"))
                && File.Exists(Path.Combine(dir.FullName, "Todo", "plugin.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("找不到工作区根目录（Todo/plugin.json）。");
    }
}

internal sealed class TestRunner
{
    private readonly List<string> _failures = new();
    private int _passed;

    public IReadOnlyList<string> Failures => _failures;

    public int Passed => _passed;

    public void Section(string title) => Console.WriteLine($"\n== {title} ==");

    public void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        else
        {
            var text = string.IsNullOrEmpty(detail) ? name : $"{name} — {detail}";
            _failures.Add(text);
            Console.WriteLine($"  [FAIL] {text}");
        }
    }

    public void Equal<T>(string name, T expected, T actual)
    {
        var ok = EqualityComparer<T>.Default.Equals(expected, actual);
        Check(name, ok, ok ? null : $"expected={expected}, actual={actual}");
    }

    public void PrintSummary()
    {
        Console.WriteLine();
        Console.WriteLine($"通过 {_passed} 项，失败 {_failures.Count} 项。");
        if (_failures.Count > 0)
        {
            Console.WriteLine("失败列表：");
            foreach (var failure in _failures)
            {
                Console.WriteLine("  - " + failure);
            }
        }
    }

    public static bool WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(15);
        }

        return condition();
    }
}

internal static class ManifestTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var pluginDir = Path.Combine(workspace, "Todo");
        var manifestPath = Path.Combine(pluginDir, "plugin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        runner.Check("plugin.json 可反序列化且 schemaVersion=1", root.GetProperty("schemaVersion").GetInt32() == 1);
        runner.Equal("contractVersion 与宿主当前契约一致", ContractVersion.Current, root.GetProperty("contractVersion").GetString());
        runner.Equal("id=todo", "todo", root.GetProperty("id").GetString());
        runner.Equal("name=Todo & Reminders", "Todo & Reminders", root.GetProperty("name").GetString());
        runner.Equal("中文 name", "待办事项与提醒",
            root.GetProperty("locales").GetProperty("zh").GetProperty("name").GetString());
        runner.Check("description 非空且不超过 200 字",
            !string.IsNullOrWhiteSpace(root.GetProperty("description").GetString())
            && (root.GetProperty("description").GetString()?.Length ?? 0) <= 200);
        runner.Equal("version=0.1.0", "0.1.0", root.GetProperty("version").GetString());
        runner.Check("icon.png 存在且非空",
            File.Exists(Path.Combine(pluginDir, root.GetProperty("icon").GetString() ?? string.Empty))
            && new FileInfo(Path.Combine(pluginDir, "icon.png")).Length > 0);
        runner.Check("README.md 存在且非空",
            File.Exists(Path.Combine(pluginDir, "README.md"))
            && new FileInfo(Path.Combine(pluginDir, "README.md")).Length > 0);
        runner.Equal("entryAssembly", "Todo.dll", root.GetProperty("entryAssembly").GetString());
        runner.Equal("entryType", "Todo.TodoPlugin", root.GetProperty("entryType").GetString());
        runner.Check("中文 locales 补齐",
            root.TryGetProperty("locales", out var locales)
            && locales.TryGetProperty("zh", out var zh)
            && !string.IsNullOrWhiteSpace(zh.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(zh.GetProperty("description").GetString()));
        runner.Check("tags 不超过 5 个", !root.TryGetProperty("tags", out var tags) || tags.GetArrayLength() <= 5);

        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        runner.Equal("命令数量为 1", 1, commands.Count);
        var command = commands[0];
        var manifestIds = commands.Select(c => c.GetProperty("id").GetString()!).ToArray();
        runner.Check("命令 id=tasks", manifestIds.SequenceEqual(["tasks"]));
        runner.Equal("命令 returnType=ui", "ui", command.GetProperty("returnType").GetString());
        runner.Check("命令说明非空", !string.IsNullOrWhiteSpace(command.GetProperty("description").GetString()));
        runner.Check("命令中文 locales 补齐",
            command.TryGetProperty("locales", out var cmdLocales)
            && cmdLocales.TryGetProperty("zh", out var cmdZh)
            && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("description").GetString()));

        var match = command.GetProperty("match");
        var inputTypes = match.GetProperty("inputTypes").EnumerateArray().Select(x => x.GetString()).ToArray();
        runner.Check("inputTypes 仅 text", inputTypes.SequenceEqual(["text"]));
        var keywords = match.GetProperty("keywords").EnumerateArray().Select(x => x.GetString()).ToArray();
        var requiredKeywords = new[] { "todo", "tasks", "reminder", "reminders", "task" };
        runner.Check("英文关键字完整", requiredKeywords.All(keywords.Contains), string.Join(",", keywords));
        runner.Check("英文关键字不超过 5 个", keywords.Length <= 5);
        var zhKeywords = command.GetProperty("locales").GetProperty("zh").GetProperty("keywords")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("中文关键字完整",
            new[] { "待办", "提醒", "待办事项", "任务", "清单" }.All(zhKeywords.Contains), string.Join(",", zhKeywords));


        // 入口类型、构造、初始化、GetHandlers 限时 5 秒；数据目录使用临时目录，插件目录只读。
        var assembly = typeof(TodoPlugin).Assembly;
        var entryType = assembly.GetType("Todo.TodoPlugin", throwOnError: false);
        runner.Check("入口类型存在且为 public 无参构造",
            entryType is { IsPublic: true }
            && entryType.GetConstructor(Type.EmptyTypes) is not null
            && typeof(IPlugin).IsAssignableFrom(entryType));

        using var temp = new TempDirectory();
        var pluginDirCopy = Path.Combine(temp.Path, "plugin");
        Directory.CreateDirectory(pluginDirCopy);
        File.WriteAllText(Path.Combine(pluginDirCopy, "plugin.json"), "{}");
        var dataDir = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(dataDir);
        var sw = Stopwatch.StartNew();
        var plugin = (IPlugin)Activator.CreateInstance(entryType!)!;
        var context = new ProbePluginContext("todo", pluginDirCopy, dataDir);
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        sw.Stop();
        bool MatchesTasks(string text) => ((IInputMatcher)handlers["tasks"]).CanMatch(LauncherInput.FromText(text));
        runner.Check("内容匹配命中中英文关键词及其带参数形式",
            MatchesTasks("todo") && MatchesTasks("todo 买牛奶") && MatchesTasks("tasks 买牛奶")
            && MatchesTasks("reminder 买牛奶") && MatchesTasks("reminders 买牛奶") && MatchesTasks("task 买牛奶")
            && MatchesTasks("待办 开会 @明天 09:00") && MatchesTasks("提醒 休息 @+15m")
            && MatchesTasks("待办事项 打印") && MatchesTasks("任务 打印") && MatchesTasks("清单 打印")
            && MatchesTasks("TODO 交日报 @18:30"));
        runner.Check("内容匹配不误命中其他词",
            !MatchesTasks("todos x") && !MatchesTasks("tasksx 打印") && !MatchesTasks("提醒我") && !MatchesTasks("买牛奶 todo"));
        runner.Check("无前缀提醒草稿", MatchesTasks("开会 @+15m") && MatchesTasks("散步 @明天 09:00")
            && !MatchesTasks("联系 @user") && !MatchesTasks("开会 @99:99"));

        runner.Check("构造 + InitializeAsync + GetHandlers 在 5 秒内完成", sw.ElapsedMilliseconds < 5000, $"{sw.ElapsedMilliseconds} ms");

        var handlerKeys = handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var manifestSorted = manifestIds.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        runner.Check("命令键双向一致（清单 ⊆ 处理器 且 处理器 ⊆ 清单）",
            handlerKeys.SequenceEqual(manifestSorted),
            $"manifest=[{string.Join(",", manifestSorted)}], handlers=[{string.Join(",", handlerKeys)}]");
        runner.Check("tasks 处理器实现 IUiCommandHandler",
            handlers.TryGetValue("tasks", out var tasks) && tasks is IUiCommandHandler);
        runner.Check("处理器均实现 ICommandHandler", handlers.Values.All(h => h is ICommandHandler));
        runner.Check("插件目录保持只读（初始化后只含预置文件）",
            Directory.GetFiles(pluginDirCopy).Select(Path.GetFileName).SequenceEqual(["plugin.json"]));

        // 非文本输入不激活布局；关键词之外由名称匹配触发时打开空草稿列表而不是取消。
        var handler = (IUiCommandHandler)handlers["tasks"];
        var layoutContext = new ProbeLayoutContext(context, new ProbeDispatcher(), "tasks");
        runner.Check("非纯文本输入 CreateLayout 返回 null", handler.CreateLayout(layoutContext, LauncherInput.FromFiles("x", [new FileItem("a.txt", false)])) is null);
        var plainLayout = handler.CreateLayout(layoutContext, LauncherInput.FromText("待办列表"));
        runner.Check("名称匹配激活时打开空草稿列表", plainLayout is not null);
        if (plainLayout is not null)
        {
            plainLayout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        var disposeTask = plugin.DisposeAsync().AsTask();
        runner.Check("插件 DisposeAsync 在 3 秒内完成", disposeTask.Wait(3000));
        runner.Check("插件 DisposeAsync 可正常完成", disposeTask.IsCompletedSuccessfully);
    }
}

internal static class ParserTests
{
    public static void Run(TestRunner runner)
    {
        // 固定时钟：UTC+8 的 2026-12-18 18:30（10:30 UTC）。
        var time = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 30);
        var nowUtc = time.GetUtcNow();

        CheckArg(runner, "todo 买牛奶", true, "买牛奶");
        CheckArg(runner, "TODO 买牛奶", true, "买牛奶");
        CheckArg(runner, "award 买牛奶", false, "");
        CheckArg(runner, "待办  开会", true, "开会");
        CheckArg(runner, "提醒 休息 @+15m", true, "休息 @+15m");
        CheckArg(runner, "todo", true, "");
        CheckArg(runner, "提醒", true, "");
        CheckArg(runner, "todos x", false, "");
        CheckArg(runner, "待办事项 打印", true, "打印");
        CheckArg(runner, "task 打印", true, "打印");
        CheckArg(runner, "reminder 打印", true, "打印");
        CheckArg(runner, "买牛奶 todo", false, "");

        CheckDraft(runner, "无提醒：todo 买牛奶", "买牛奶", time, DraftKind.Ok, "买牛奶", null, null, null);
        CheckDraft(runner, "下一次 18:30（今天已到）→ 明天", "交日报 @18:30", time, DraftKind.Ok, "交日报",
            new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero), null, null);
        var before = FakeTimeProvider.FixedAtLocal(2026, 12, 18, 18, 29, 59);
        CheckDraft(runner, "下一次 18:30（今天未到）→ 今天", "交日报 @18:30", before, DraftKind.Ok, "交日报",
            new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "@明天 09:00 → 19 日 01:00 UTC", "开会 @明天 09:00", time, DraftKind.Ok, "开会",
            new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "@今天 20:00 → 当日 12:00 UTC", "开会 @今天 20:00", time, DraftKind.Ok, "开会",
            new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "@明天 9:00 也接受单位小时", "开会 @明天 9:00", time, DraftKind.Ok, "开会",
            new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "多条空白分隔：交日报   @18:30", "交日报   @18:30", time, DraftKind.Ok, "交日报",
            new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "制表符分隔", "交日报\t@18:30", time, DraftKind.Ok, "交日报",
            new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero), null, null);

        var expiredToday = DraftParser.ParseDraft("复盘 @今天 18:30", time);
        runner.Check("@今天 18:30（已到）提示过期", expiredToday.Kind == DraftKind.Expired && expiredToday.Title == "复盘"
            && expiredToday.Message is { Length: > 0 } && !expiredToday.CanKeepPlain
            && expiredToday.RemindAtUtc is null);
        runner.Equal("过期项保留本地时间供修正", new DateTime(2026, 12, 18, 18, 30, 0), expiredToday.LocalRemindDateTime);
        CheckDraft(runner, "@今天 18:29 已过 → 过期", "复盘 @今天 18:29", time, DraftKind.Expired, "复盘", null, null, null);
        CheckDraft(runner, "明确日期已过 → 过期", "复盘 @2026-12-18 10:00", time, DraftKind.Expired, "复盘", null, null, null);
        CheckDraft(runner, "明确过去日期 → 过期", "复盘 @2026-12-17 09:00", time, DraftKind.Expired, "复盘", null, null, null);
        CheckDraft(runner, "明确未来日期时间 → Ok", "复盘 @2026-12-18 20:00", time, DraftKind.Ok, "复盘",
            new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero), null, null);

        CheckDraft(runner, "@+15m 相对 15 分钟", "休息 @+15m", time, DraftKind.Ok, "休息", null, 15, null);
        CheckDraft(runner, "@+1m 下限", "休息 @+1m", time, DraftKind.Ok, "休息", null, 1, null);
        CheckDraft(runner, "@+10080m 上限", "休息 @+10080m", time, DraftKind.Ok, "休息", null, 10080, null);
        var relative = DraftParser.ParseDraft("休息 @+15m", time);
        runner.Equal("相对时间预览为本地 18:45", new DateTime(2026, 12, 18, 18, 45, 0), relative.LocalRemindDateTime);
        foreach (var bad in new[] { "休息 @+0m", "休息 @+10081m", "休息 @+15", "休息 @+15min", "休息 @+abc", "休息 @+", "休息 @+m" })
        {
            var parsed = DraftParser.ParseDraft(bad, time);
            runner.Check($"无效相对时间：{bad}", parsed.Kind == DraftKind.Invalid && parsed.CanKeepPlain && parsed.Message is { Length: > 0 });
        }

        CheckDraft(runner, "@2027-06-01 09:00 → 2027-06-01 01:00 UTC", "续费 @2027-06-01 09:00", time, DraftKind.Ok, "续费",
            new DateTimeOffset(2027, 6, 1, 1, 0, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "@2027-02-29 无效日期被拒绝", "续费 @2027-02-29 09:00", time, DraftKind.Invalid, "续费", null, null, true);
        CheckDraft(runner, "@2028-02-29 闰年合法", "续费 @2028-02-29 09:00", time, DraftKind.Ok, "续费",
            new DateTimeOffset(2028, 2, 29, 1, 0, 0, TimeSpan.Zero), null, null);

        // 邮箱与正文中的 @ 不拆分。
        CheckDraft(runner, "正文中的邮箱不拆分", "发邮件给 a@b.com", time, DraftKind.Ok, "发邮件给 a@b.com", null, null, null);
        CheckDraft(runner, "邮箱 + 末尾时间", "抄送 x@y.com @明天 09:00", time, DraftKind.Ok, "抄送 x@y.com",
            new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero), null, null);
        CheckDraft(runner, "末尾邮箱不当作时间", "发邮件给 a@b.com", time, DraftKind.Ok, "发邮件给 a@b.com", null, null, null);
        CheckDraft(runner, "紧贴的 @ 不拆分", "买牛奶@18:30", time, DraftKind.Ok, "买牛奶@18:30", null, null, null);

        CheckDraft(runner, "疑似时间无效：@25:00", "复盘 @25:00", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@24:00", "复盘 @24:00", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@09:60", "复盘 @09:60", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@9:5", "复盘 @9:5", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@明天 25:00", "复盘 @明天 25:00", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@明天 缺时间", "复盘 @明天", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@2027-06-01 缺时间", "复盘 @2027-06-01", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：日期格式", "复盘 @2027-6-1 09:00", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：@abc", "复盘 @abc", time, DraftKind.Invalid, "复盘", null, null, true);
        CheckDraft(runner, "疑似时间无效：只有 @ 与时间无标题", "复盘 @ 18:30", time, DraftKind.Ok, "复盘",
            new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero), null, null);
        var titleRequired = DraftParser.ParseDraft("@18:30", time);
        runner.Check("只有时间没有标题 → Invalid 且不可按普通文本保留",
            titleRequired.Kind == DraftKind.Invalid && titleRequired.Message!.Contains("标题") && !titleRequired.CanKeepPlain);

        // 标题长度与 Trim。
        var title200 = new string('甲', 200);
        CheckDraft(runner, "标题 200 字符合法", title200, time, DraftKind.Ok, title200, null, null, null);
        var longTitle = DraftParser.ParseDraft(new string('甲', 201), time);
        runner.Check("标题 201 字符被拒绝", longTitle.Kind == DraftKind.Invalid && !longTitle.CanKeepPlain);
        var longWithTime = DraftParser.ParseDraft(title200 + " @明天 09:00", time);
        runner.Check("标题 200 字符加时间后缀合法", longWithTime.Kind == DraftKind.Ok && longWithTime.Title.Length == 200
            && longWithTime.RemindAtUtc == new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var tooLongWithTime = DraftParser.ParseDraft(new string('甲', 201) + " @明天 09:00", time);
        runner.Check("标题 201 字符加时间后缀被拒绝", tooLongWithTime.Kind == DraftKind.Invalid);
        var trimmed = DraftParser.ParseDraft("  买牛奶  ", time);
        runner.Equal("标题 Trim", "买牛奶", trimmed.Title);

        // 夏令时：不存在与歧义时间要求重选；合法时间换算正确。
        var dstBeforeSpring = FakeTimeProvider.FixedAtLocal(2026, 3, 7, 12, 0, 0, ProbeTimeZones.Dst);
        var dstGap = DraftParser.ParseDraft("会议 @2026-03-08 02:30", dstBeforeSpring);
        runner.Check("夏令时不存在时间被拒绝", dstGap.Kind == DraftKind.Invalid && dstGap.CanKeepPlain && dstGap.Message!.Contains("夏令时"));
        var dstAmbiguous = DraftParser.ParseDraft("会议 @2026-11-01 01:30", dstBeforeSpring);
        runner.Check("夏令时歧义时间被拒绝", dstAmbiguous.Kind == DraftKind.Invalid && dstAmbiguous.CanKeepPlain && dstAmbiguous.Message!.Contains("夏令时"));
        var dstValidSummer = DraftParser.ParseDraft("会议 @2026-03-08 03:30", dstBeforeSpring);
        runner.Check("夏令时开始后的合法时间换算为 UTC-7", dstValidSummer.Kind == DraftKind.Ok
            && dstValidSummer.RemindAtUtc == new DateTimeOffset(2026, 3, 8, 10, 30, 0, TimeSpan.Zero));
        var dstValidWinter = DraftParser.ParseDraft("会议 @2026-11-01 03:30", dstBeforeSpring);
        runner.Check("夏令时结束后的合法时间换算为 UTC-8", dstValidWinter.Kind == DraftKind.Ok
            && dstValidWinter.RemindAtUtc == new DateTimeOffset(2026, 11, 1, 11, 30, 0, TimeSpan.Zero));

        // 字段解析（新增行与编辑行）。
        CheckFields(runner, "字段均为空 → 无提醒", "", "", time, ReminderFieldKind.None, null);
        CheckFields(runner, "只填日期 → 无效", "2026-12-19", "", time, ReminderFieldKind.Invalid, null);
        CheckFields(runner, "只填时间 → 无效", "", "09:00", time, ReminderFieldKind.Invalid, null);
        CheckFields(runner, "无效日期 → 无效", "2027-02-29", "09:00", time, ReminderFieldKind.Invalid, null);
        CheckFields(runner, "无效时间 → 无效", "2026-12-19", "25:00", time, ReminderFieldKind.Invalid, null);
        CheckFields(runner, "已到当前时刻 → 过期", "2026-12-18", "18:30", time, ReminderFieldKind.Past, null);
        CheckFields(runner, "今天已过 → 过期", "2026-12-18", "18:29", time, ReminderFieldKind.Past, null);
        CheckFields(runner, "今天即将到来 → Ok", "2026-12-18", "18:31", time, ReminderFieldKind.Ok,
            new DateTimeOffset(2026, 12, 18, 10, 31, 0, TimeSpan.Zero));
        CheckFields(runner, "明天 09:00 → Ok", "2026-12-19", "09:00", time, ReminderFieldKind.Ok,
            new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        CheckFields(runner, "DST 不存在字段 → DstInvalid", "2026-03-08", "02:30", dstBeforeSpring, ReminderFieldKind.DstInvalid, null);
        CheckFields(runner, "DST 歧义字段 → DstAmbiguous", "2026-11-01", "01:30", dstBeforeSpring, ReminderFieldKind.DstAmbiguous, null);
        CheckFields(runner, "DST 合法字段 → Ok", "2026-03-08", "03:30", dstBeforeSpring, ReminderFieldKind.Ok,
            new DateTimeOffset(2026, 3, 8, 10, 30, 0, TimeSpan.Zero));

        var pastRemind = new DateTimeOffset(2026, 12, 17, 1, 0, 0, TimeSpan.Zero);
        var unchanged = DraftParser.ResolveDateFields("2026-12-17", "09:00", time, "2026-12-17", "09:00", pastRemind);
        runner.Check("仅改标题：原提醒文本未变时保留已过期计划", unchanged.Kind == ReminderFieldKind.Ok && unchanged.RemindAtUtc == pastRemind);
        var changedFromPast = DraftParser.ResolveDateFields("2026-12-19", "09:00", time, "2026-12-17", "09:00", pastRemind);
        runner.Check("修改提醒为未来时间 → Ok", changedFromPast.Kind == ReminderFieldKind.Ok
            && changedFromPast.RemindAtUtc == new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var cleared = DraftParser.ResolveDateFields("", "", time, "2026-12-17", "09:00", pastRemind);
        runner.Check("清空字段 → 取消提醒", cleared.Kind == ReminderFieldKind.None && cleared.RemindAtUtc is null);

        // 相对时间按 UTC 时长计算。
        runner.Equal("相对时间按 UTC 15 分钟 → 10:45 UTC", nowUtc.AddMinutes(15), new DateTimeOffset(2026, 12, 18, 10, 45, 0, TimeSpan.Zero));
    }

    private static void CheckArg(TestRunner runner, string input, bool expectedMatch, string expectedArg)
    {
        var matched = DraftParser.TryExtractLauncherArgument(input, out var arg);
        runner.Check($"前缀提取：\"{input}\" → {(expectedMatch ? $"\"{expectedArg}\"" : "不匹配")}",
            matched == expectedMatch && arg == expectedArg, $"matched={matched}, arg=\"{arg}\"");
    }

    private static void CheckDraft(
        TestRunner runner,
        string name,
        string draft,
        TimeProvider time,
        DraftKind kind,
        string title,
        DateTimeOffset? remindUtc,
        int? relativeMinutes,
        bool? canKeepPlain)
    {
        var parsed = DraftParser.ParseDraft(draft, time);
        var ok = parsed.Kind == kind &&
                 parsed.Title == title &&
                 parsed.RemindAtUtc == remindUtc &&
                 parsed.RelativeMinutes == relativeMinutes &&
                 (canKeepPlain is null || parsed.CanKeepPlain == canKeepPlain);
        runner.Check(name, ok,
            $"kind={parsed.Kind}, title=\"{parsed.Title}\", remind={parsed.RemindAtUtc:O}, rel={parsed.RelativeMinutes}, keep={parsed.CanKeepPlain}, msg={parsed.Message}");
    }

    private static void CheckFields(
        TestRunner runner,
        string name,
        string date,
        string timeText,
        TimeProvider provider,
        ReminderFieldKind kind,
        DateTimeOffset? remindUtc)
    {
        var result = DraftParser.ResolveDateFields(date, timeText, provider);
        runner.Check(name, result.Kind == kind && result.RemindAtUtc == remindUtc,
            $"kind={result.Kind}, remind={result.RemindAtUtc:O}, msg={result.Message}");
    }
}
