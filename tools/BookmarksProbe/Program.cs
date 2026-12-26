using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XTools.Contracts;
using Bookmarks;

namespace BookmarksProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length >= 1 && args[0] == "--screenshot")
        {
            var output = args.Length >= 2
                ? args[1]
                : Path.Combine(Path.GetTempPath(), "bookmarks-panel.png");
            var dark = args.Length < 3 || !string.Equals(args[2], "light", StringComparison.OrdinalIgnoreCase);
            var width = args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var w)
                ? w
                : 960;
            var height = args.Length >= 5 && double.TryParse(args[4], System.Globalization.CultureInfo.InvariantCulture, out var h)
                ? h
                : 500;
            var scale = args.Length >= 6 && double.TryParse(args[5], System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0
                ? s
                : 1.0;
            var scenario = args.Length >= 7 ? args[6] : "main";
            return UiTests.RunScreenshot(output, dark, width, height, scale, scenario);
        }

        var runner = new TestRunner();
        var workspace = FindWorkspaceRoot();
        try
        {
            Guard(runner, "清单与入口", () =>
            {
                runner.Section("清单与入口");
                ManifestTests.Run(runner, workspace);
            });
            Guard(runner, "网址与字段校验（UrlPolicy）", () =>
            {
                runner.Section("网址与字段校验（UrlPolicy）");
                PolicyAndReaderTests.RunPolicy(runner);
            });
            Guard(runner, "ChromiumReader 导入读取", () =>
            {
                runner.Section("ChromiumReader 导入读取");
                PolicyAndReaderTests.RunReader(runner);
            });
            Guard(runner, "书签库、搜索与激活", () =>
            {
                runner.Section("书签库、搜索与激活");
                StoreTests.Run(runner);
            });
            Guard(runner, "测试宿主：安装 / 禁用 / 重载 / 回收", () =>
            {
                runner.Section("测试宿主：安装 / 禁用 / 重载 / 回收");
                LifecycleTests.Run(runner, workspace);
            });
            Guard(runner, "管理面板交互（Avalonia）", () =>
            {
                runner.Section("管理面板交互（Avalonia）");
                UiTests.Run(runner, workspace);
            });
        }
        finally
        {
            TempWorkspace.TryDelete(TempWorkspace.Root);
        }

        runner.PrintSummary();
        return runner.Failures.Count == 0 ? 0 : 1;
    }

    private static void Guard(TestRunner runner, string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            runner.Check(name + " 测试异常", false, ex.ToString());
        }
    }

    public static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Bookmarks"))
                && File.Exists(Path.Combine(dir.FullName, "Bookmarks", "plugin.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("找不到工作区根目录（Bookmarks/plugin.json）。");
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
}

internal static class ManifestTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var pluginDir = Path.Combine(workspace, "Bookmarks");
        var manifestPath = Path.Combine(pluginDir, "plugin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        runner.Check("plugin.json 可反序列化且 schemaVersion=1", root.GetProperty("schemaVersion").GetInt32() == 1);
        runner.Check("contractVersion 与宿主 ContractVersion.Current 一致",
            root.GetProperty("contractVersion").GetString() == ContractVersion.Current,
            $"manifest={root.GetProperty("contractVersion").GetString()}, host={ContractVersion.Current}");
        runner.Check("契约常量与程序集版本一致", ContractVersion.Current == typeof(ContractVersion).Assembly.GetName().Version!.ToString(3));
        runner.Check("id=bookmarks", root.GetProperty("id").GetString() == "bookmarks");
        runner.Check("name/description 非空",
            !string.IsNullOrWhiteSpace(root.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(root.GetProperty("description").GetString()));
        runner.Check("entryAssembly 与输出程序集一致",
            root.GetProperty("entryAssembly").GetString() == "Bookmarks.dll");
        runner.Check("entryType 正确",
            root.GetProperty("entryType").GetString() == "Bookmarks.BookmarksPlugin");
        runner.Check("version=0.1.0", root.GetProperty("version").GetString() == "0.1.0");
        var iconPath = Path.Combine(pluginDir, root.GetProperty("icon").GetString() ?? string.Empty);
        var iconBytes = File.Exists(iconPath) ? File.ReadAllBytes(iconPath) : [];
        runner.Check("icon 资源存在且格式有效",
            File.Exists(iconPath)
            && new FileInfo(iconPath).Length > 100
            && (iconPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? iconBytes.Take(8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })
                : Encoding.UTF8.GetString(iconBytes).TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase)));
        runner.Check("README.md 存在且非空",
            File.Exists(Path.Combine(pluginDir, "README.md"))
            && new FileInfo(Path.Combine(pluginDir, "README.md")).Length > 0);
        runner.Check("插件中文 locales 补齐",
            root.TryGetProperty("locales", out var locales)
            && locales.TryGetProperty("zh", out var zh)
            && !string.IsNullOrWhiteSpace(zh.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(zh.GetProperty("description").GetString()));
        runner.Check("tags 不超过 5 个", !root.TryGetProperty("tags", out var tags) || tags.GetArrayLength() <= 5);

        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        runner.Check("命令数量为 2", commands.Count == 2);
        var find = commands.Single(c => c.GetProperty("id").GetString() == "find");
        var manage = commands.Single(c => c.GetProperty("id").GetString() == "manage");
        runner.Check("命令 id 为 find 与 manage",
            commands.Select(c => c.GetProperty("id").GetString()).SequenceEqual(new[] { "find", "manage" }));
        runner.Check("find returnType=results，manage returnType=ui",
            find.GetProperty("returnType").GetString() == "results"
            && manage.GetProperty("returnType").GetString() == "ui");
        foreach (var command in commands)
        {
            var id = command.GetProperty("id").GetString()!;
            runner.Check($"{id} 说明与中文 locales 非空",
                !string.IsNullOrWhiteSpace(command.GetProperty("description").GetString())
                && command.TryGetProperty("locales", out var cmdLocales)
                && cmdLocales.TryGetProperty("zh", out var cmdZh)
                && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("name").GetString())
                && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("description").GetString()));

            var match = command.GetProperty("match");
            var inputTypes = match.GetProperty("inputTypes").EnumerateArray().Select(x => x.GetString()).ToArray();
            runner.Check($"{id} inputTypes 仅 text", inputTypes.SequenceEqual(new[] { "text" }));
        }

        var findMatch = find.GetProperty("match");
        var findKeywords = findMatch.GetProperty("keywords").EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("find 英文关键字完整（bm/go/bookmark/bookmarks/find）",
            findKeywords.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
                new[] { "bm", "go", "bookmark", "bookmarks", "find" }.OrderBy(x => x, StringComparer.Ordinal)));
        var findZhKeywords = find.GetProperty("locales").GetProperty("zh").GetProperty("keywords")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("find 中文关键词包含书签", findZhKeywords.Contains("书签", StringComparer.Ordinal));

        var manageMatch = manage.GetProperty("match");
        var manageKeywords = manageMatch.GetProperty("keywords").EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("manage 英文关键字完整（bmgr/manage/bookmark manager/websites/shortcuts）",
            manageKeywords.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
                new[] { "bmgr", "manage", "bookmark manager", "websites", "shortcuts" }.OrderBy(x => x, StringComparer.Ordinal)));
        var manageZhKeywords = manage.GetProperty("locales").GetProperty("zh").GetProperty("keywords")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("manage 中文关键词完整（网址管理/书签管理/收藏网址）",
            manageZhKeywords.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
                new[] { "网址管理", "书签管理", "收藏网址" }.OrderBy(x => x, StringComparer.Ordinal)));

        // 入口类型、构造、初始化、GetHandlers 共限 5 秒。
        var sw = Stopwatch.StartNew();
        var assembly = typeof(BookmarksPlugin).Assembly;
        var entryType = assembly.GetType("Bookmarks.BookmarksPlugin", throwOnError: false);
        runner.Check("入口类型存在且为 public 无参构造 IPlugin",
            entryType is { IsPublic: true }
            && entryType.GetConstructor(Type.EmptyTypes) is not null
            && typeof(IPlugin).IsAssignableFrom(entryType));

        var dataDir = TempWorkspace.CreateDirectory("manifest-data");
        var context = new ProbePluginContext("bookmarks", dataDir, pluginDir);
        var plugin = (IPlugin)Activator.CreateInstance(entryType!)!;
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        sw.Stop();
        bool MatchesFind(string text) => ((IInputMatcher)handlers["find"]).CanMatch(LauncherInput.FromText(text));
        runner.Check("find 内容匹配命中中英文关键词与参数形式",
            MatchesFind("bm") && MatchesFind("bm 文档") && MatchesFind("BM 文档")
            && MatchesFind("go gh") && MatchesFind("GO GH") && MatchesFind("书签 文档")
            && MatchesFind("bookmark 文档") && MatchesFind("bookmarks") && MatchesFind("find 文档")
            && MatchesFind("书签"));
        runner.Check("find 内容匹配不命中 bmgr / bm文档 / google / g g",
            !MatchesFind("bmgr") && !MatchesFind("bm文档") && !MatchesFind("google")
            && !MatchesFind("g g") && !MatchesFind("bookmarked"));
        bool MatchesManage(string text) => ((IInputMatcher)handlers["manage"]).CanMatch(LauncherInput.FromText(text));
        runner.Check("manage 内容匹配命中中英文关键词与参数形式",
            MatchesManage("bmgr") && MatchesManage("BMGR") && MatchesManage("bmgr 任意")
            && MatchesManage("manage") && MatchesManage("bookmark manager")
            && MatchesManage("websites") && MatchesManage("shortcuts")
            && MatchesManage("收藏网址") && MatchesManage("收藏网址 https://example.org/a")
            && MatchesManage("网址管理") && MatchesManage("书签管理"));
        runner.Check("manage 内容匹配不命中 bmgrx / 收藏网址abc / managed",
            !MatchesManage("bmgrx") && !MatchesManage("收藏网址abc") && !MatchesManage("managed"));
        runner.Check("仅有效网址可以直接收藏", MatchesManage("https://example.com/a")
            && !MatchesManage("https://user@example.com") && !MatchesManage("file:///test"));

        runner.Check("构造 + InitializeAsync + GetHandlers 在 5 秒内完成", sw.ElapsedMilliseconds < 5000,
            $"{sw.ElapsedMilliseconds} ms");

        var handlerKeys = handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var manifestSorted = commands.Select(c => c.GetProperty("id").GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        runner.Check("命令键双向一致（清单 ⊆ 处理器 且 处理器 ⊆ 清单）",
            handlerKeys.SequenceEqual(manifestSorted),
            $"manifest=[{string.Join(",", manifestSorted)}], handlers=[{string.Join(",", handlerKeys)}]");
        runner.Check("find 处理器实现 IResultsCommandHandler",
            handlers.TryGetValue("find", out var findHandler) && findHandler is IResultsCommandHandler);
        runner.Check("manage 处理器实现 IUiCommandHandler",
            handlers.TryGetValue("manage", out var manageHandler) && manageHandler is IUiCommandHandler);
        runner.Check("处理器均实现 ICommandHandler", handlers.Values.All(h => h is ICommandHandler));

        // 处理器重验完整输入：非前缀输入返回空列表。
        var resultsHandler = (IResultsCommandHandler)handlers["find"];
        var commandContext = new CommandContext
        {
            Plugin = context,
            CommandId = "find",
            CancellationToken = CancellationToken.None,
            Dispatcher = new ProbeDispatcher(),
        };
        var empty = resultsHandler.QueryAsync(commandContext, LauncherInput.FromText("google")).GetAwaiter().GetResult();
        runner.Check("处理器重验：google 返回空列表", empty.Count == 0);
        var uiHandler = (IUiCommandHandler)handlers["manage"];
        var layoutContext = new ProbeLayoutContext(context, new ProbeDispatcher());
        runner.Check("manage 处理器重验：bmgrx 返回 null",
            uiHandler.CreateLayout(layoutContext, LauncherInput.FromText("bmgrx")) is null);

        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        runner.Check("插件 DisposeAsync 可完成", true);
    }
}

internal static class LifecycleTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var source = Path.Combine(workspace, "Bookmarks", "bin", "Release", "net11.0");
        if (!File.Exists(Path.Combine(source, "Bookmarks.dll")))
        {
            runner.Check("Release 输出存在", false, source);
            return;
        }

        var forbidden = Directory.GetFiles(source)
            .Select(Path.GetFileName)
            .Where(name => name is not null && (
                name.StartsWith("XTools.Contracts", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("FluentAvalonia", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("SkiaSharp", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("HarfBuzzSharp", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("BookmarksProbe", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        runner.Check("Release 输出不含宿主共享程序集 / PDB / runtimeconfig / 探针",
            forbidden.Length == 0,
            string.Join(",", forbidden));

        var host = new MiniPluginHost(source);
        try
        {
            var weak = InstallAndDisable(host, cycle: 1, runner);
            runner.Check("测试宿主：禁用后命令消失（不依赖 GC）", host.CommandIds.Count == 0);
            runner.Check("测试宿主：禁用后处理器字典已释放", host.Handlers is null);
            runner.Check("测试宿主：禁用后程序集可回收（独立核验）", WaitCollected(weak));

            for (var cycle = 2; cycle <= 3; cycle++)
            {
                var cycleWeak = InstallAndDisable(host, cycle, runner);
                runner.Check($"测试宿主：第 {cycle} 次禁用后命令消失", host.CommandIds.Count == 0);
                runner.Check($"测试宿主：第 {cycle} 次重载后处理器字典已释放", host.Handlers is null);
                runner.Check($"测试宿主：第 {cycle} 次禁用后程序集可回收", WaitCollected(cycleWeak));
            }
        }
        finally
        {
            host.Cleanup();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InstallAndDisable(MiniPluginHost host, int cycle, TestRunner runner)
    {
        var installElapsed = host.InstallFromLocalFolderAsync().GetAwaiter().GetResult();
        if (cycle == 1)
        {
            runner.Check("测试宿主：从本地文件夹安装成功，插件 id=bookmarks", host.PluginId == "bookmarks");
            runner.Check("测试宿主：安装后命令列表为 [find, manage]",
                host.CommandIds.SequenceEqual(new[] { "find", "manage" }),
                string.Join(",", host.CommandIds));
            runner.Check("测试宿主：find 为 IResultsCommandHandler，manage 为 IUiCommandHandler",
                host.Handlers is not null
                && host.Handlers.TryGetValue("find", out var find) && find is IResultsCommandHandler
                && host.Handlers.TryGetValue("manage", out var manage) && manage is IUiCommandHandler);
            runner.Check("测试宿主：构造 + 初始化 + GetHandlers 在 5 秒内",
                installElapsed.ElapsedMilliseconds < 5000, $"{installElapsed.ElapsedMilliseconds} ms");
        }
        else
        {
            runner.Check($"测试宿主：第 {cycle} 次重载后命令恢复",
                host.CommandIds.SequenceEqual(new[] { "find", "manage" }));
        }

        return host.DisableAsync().GetAwaiter().GetResult();
    }

    private static bool WaitCollected(WeakReference weak)
    {
        for (var i = 0; i < 50 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(25);
        }

        return !weak.IsAlive;
    }
}

/// <summary>模拟宿主：从本地文件夹安装插件、持有命令列表、禁用并卸载可回收 AssemblyLoadContext。</summary>
internal sealed class MiniPluginHost
{
    private readonly string _sourceFolder;
    private readonly string _installDirectory;
    private AssemblyLoadContext? _loadContext;
    private IPlugin? _plugin;
    private IReadOnlyDictionary<string, ICommandHandler>? _handlers;
    private string _entryAssemblyName = string.Empty;
    private string _entryTypeName = string.Empty;

    public MiniPluginHost(string sourceFolder)
    {
        _sourceFolder = sourceFolder;
        _installDirectory = Path.Combine(Path.GetTempPath(), "bookmarks-probe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_installDirectory);
    }

    public string PluginId { get; private set; } = string.Empty;

    public IReadOnlyDictionary<string, ICommandHandler>? Handlers => _handlers;

    public IReadOnlyList<string> CommandIds =>
        _handlers is null ? Array.Empty<string>() : _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    public async Task<Stopwatch> InstallFromLocalFolderAsync()
    {
        var sw = Stopwatch.StartNew();
        foreach (var file in Directory.GetFiles(_sourceFolder))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(_installDirectory, name), overwrite: true);
        }

        var manifestPath = Path.Combine(_installDirectory, "plugin.json");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var root = doc.RootElement;
        PluginId = root.GetProperty("id").GetString()!;
        _entryAssemblyName = root.GetProperty("entryAssembly").GetString()!;
        _entryTypeName = root.GetProperty("entryType").GetString()!;
        var manifestIds = root.GetProperty("commands").EnumerateArray()
            .Select(c => c.GetProperty("id").GetString()!)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var entryPath = Path.Combine(_installDirectory, _entryAssemblyName);
        _loadContext = new AssemblyLoadContext("BookmarksProbeInstall", isCollectible: true);
        var assembly = _loadContext.LoadFromAssemblyPath(entryPath);
        var type = assembly.GetType(_entryTypeName, throwOnError: true)!;
        _plugin = (IPlugin)Activator.CreateInstance(type)!;
        var dataDir = TempWorkspace.CreateDirectory("host-data");
        await _plugin.InitializeAsync(new ProbePluginContext(PluginId, dataDir, _installDirectory), CancellationToken.None);
        _handlers = _plugin.GetHandlers();
        var keys = _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (!keys.SequenceEqual(manifestIds))
        {
            throw new InvalidOperationException("处理器键与清单命令 id 不一致。");
        }

        sw.Stop();
        return sw;
    }

    public async Task<WeakReference> DisableAsync()
    {
        var plugin = _plugin ?? throw new InvalidOperationException("插件未安装。");
        var weak = new WeakReference(plugin.GetType().Assembly);
        _handlers = null;
        _plugin = null;
        var sw = Stopwatch.StartNew();
        await plugin.DisposeAsync();
        sw.Stop();
        if (sw.ElapsedMilliseconds >= 3000)
        {
            throw new TimeoutException($"插件 DisposeAsync 超过 3 秒：{sw.ElapsedMilliseconds} ms");
        }

        var context = _loadContext;
        _loadContext = null;
        context?.Unload();
        return weak;
    }

    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_installDirectory))
            {
                Directory.Delete(_installDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

