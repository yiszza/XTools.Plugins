using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using XTools.Contracts;
using Bookmarks;
using Bookmarks.Services;
using Bookmarks.Views;

namespace BookmarksProbe;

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
                    runner.Check("面板交互测试套件异常", false, ex.ToString());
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

    public static int RunScreenshot(
        string outputPath,
        bool dark,
        double width,
        double height,
        double scale,
        string scenario)
    {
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
                    if (!dark && Application.Current is { } app)
                    {
                        app.RequestedThemeVariant = ThemeVariant.Light;
                        if (app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault() is { } fluent)
                        {
                            fluent.CustomAccentColor = Color.Parse("#0067C0");
                        }

                        await Task.Delay(200);
                    }

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var dispatcher = new ProbeDispatcher();
                    var dataDir = TempWorkspace.CreateDirectory("screenshot-" + scenario);
                    string? chromeFixture = null;
                    string customId = string.Empty;
                    string command = "bmgr";

                    if (!string.Equals(scenario, "empty", StringComparison.OrdinalIgnoreCase))
                    {
                        var seedContext = new ProbePluginContext("bookmarks", dataDir);
                        using (var seed = new BookmarkStore(dataDir, seedContext.Log))
                        {
                            await seed.LoadAsync();
                            if (string.Equals(scenario, "add", StringComparison.OrdinalIgnoreCase))
                            {
                                // 表单预填场景仍带一些背景数据，便于看到列表与表单关系。
                                var gh = await seed.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true));
                                customId = gh.Id;
                            }
                            else
                            {
                                var fixtureDir = TempWorkspace.CreateDirectory("screenshot-fixture");
                                var chromePath = ChromiumFixture.WriteSource(fixtureDir, "Chrome", "Default",
                                    ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
                                var edgePath = ChromiumFixture.WriteSource(fixtureDir, "Edge", "Profile 1",
                                    ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
                                await seed.CommitImportAsync(ReadData(chromePath), false,
                                    now: new DateTimeOffset(2026, 12, 18, 9, 5, 0, TimeSpan.Zero));
                                await seed.CommitImportAsync(ReadData(edgePath), false,
                                    now: new DateTimeOffset(2026, 12, 18, 10, 15, 0, TimeSpan.Zero));
                                var gh = await seed.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true));
                                customId = gh.Id;
                                var docs = await seed.AddCustomAsync(new CustomBookmarkInput("文档速查", "https://docs.example.com/Folder?Q=1#Top", "docs", "开发/文档", false));
                                await seed.TouchLastOpenedAsync(docs.Id, new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
                                await seed.TouchLastOpenedAsync(gh.Id, new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero));
                                if (string.Equals(scenario, "preview", StringComparison.OrdinalIgnoreCase))
                                {
                                    chromeFixture = chromePath;
                                }
                            }
                        }
                    }

                    var pluginContext = new ProbePluginContext("bookmarks", dataDir);
                    var plugin = new BookmarksPlugin();
                    await plugin.InitializeAsync(pluginContext, CancellationToken.None);
                    var manage = (IUiCommandHandler)plugin.GetHandlers()["manage"];
                    var layoutContext = new ProbeLayoutContext(pluginContext, dispatcher);
                    if (string.Equals(scenario, "add", StringComparison.OrdinalIgnoreCase))
                    {
                        command = "收藏网址 https://example.org/a";
                    }

                    var layout = (BookmarksLayout)manage.CreateLayout(layoutContext, LauncherInput.FromText(command))!;
                    if (string.Equals(scenario, "edit", StringComparison.OrdinalIgnoreCase) && customId.Length > 0)
                    {
                        layout.BeginEditForm(customId);
                    }
                    else if (string.Equals(scenario, "preview", StringComparison.OrdinalIgnoreCase) && chromeFixture is not null)
                    {
                        await layout.StartImportFromPathAsync(chromeFixture);
                    }
                    else if (string.Equals(scenario, "prompt", StringComparison.OrdinalIgnoreCase))
                    {
                        // 触发错误/重试提示的场景由外部固定路径不存在模拟。
                        await layout.StartImportFromPathAsync(Path.Combine(dataDir, "missing-Bookmarks"));
                    }

                    var palette = new BookmarksPalette(dark);
                    var window = new Window
                    {
                        Width = width,
                        Height = height,
                        CanResize = false,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(40, 40),
                        Background = palette.Page,
                        Content = layout.Root,
                    };
                    window.Show();
                    await Task.Delay(900);
                    var pixelWidth = (int)Math.Ceiling(window.Bounds.Width * scale);
                    var pixelHeight = (int)Math.Ceiling(window.Bounds.Height * scale);
                    var dpi = 96.0 * scale;
                    using (var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(dpi, dpi)))
                    {
                        bitmap.Render(window);
                        using var stream = File.Create(outputPath);
                        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    }

                    Console.WriteLine($"已保存面板截图 {Path.GetFullPath(outputPath)}（{pixelWidth}×{pixelHeight}，{(dark ? "dark" : "light")}，场景 {scenario}，缩放 {scale:0.##}）");
                    window.Content = null;
                    await layout.DisposeAsync();
                    await plugin.DisposeAsync();
                    window.Close();
                    TempWorkspace.TryDelete(dataDir);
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

    private static ChromiumBookmarkData ReadData(string path)
    {
        var result = ChromiumReader.ReadFileAsync(path).GetAwaiter().GetResult();
        if (!result.Success || result.Data is null)
        {
            throw new InvalidOperationException("fixture read failed: " + result.Message);
        }

        return result.Data;
    }

    private sealed class UiEnv : IAsyncDisposable
    {
        public UiEnv(string dir, ProbePluginContext context, BookmarksPlugin plugin, IReadOnlyDictionary<string, ICommandHandler> handlers)
        {
            Dir = dir;
            Context = context;
            Plugin = plugin;
            Handlers = handlers;
        }

        public string Dir { get; }

        public ProbePluginContext Context { get; }

        public BookmarksPlugin Plugin { get; }

        public IReadOnlyDictionary<string, ICommandHandler> Handlers { get; }

        public IUiCommandHandler Manage => (IUiCommandHandler)Handlers["manage"];

        public IResultsCommandHandler Find => (IResultsCommandHandler)Handlers["find"];

        public long LastDisposeElapsedMs { get; private set; }

        public async ValueTask DisposeAsync()
        {
            var sw = Stopwatch.StartNew();
            await Plugin.DisposeAsync();
            sw.Stop();
            LastDisposeElapsedMs = sw.ElapsedMilliseconds;
            TempWorkspace.TryDelete(Dir);
        }
    }

    private sealed class Harness
    {
        public Harness(UiEnv env, BookmarksLayout layout, ProbeLayoutContext context)
        {
            Env = env;
            Layout = layout;
            Context = context;
        }

        public UiEnv Env { get; }

        public BookmarksLayout Layout { get; }

        public ProbeLayoutContext Context { get; }
    }

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly ProbeDispatcher _dispatcher = new();
        private Window _window = null!;
        private Harness? _current;

        public UiSuite(TestRunner runner, string workspace)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Bookmarks");
        }

        public async Task RunAsync()
        {
            _window = new Window
            {
                Width = 960,
                Height = 500,
                CanResize = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(40, 40),
                Background = new SolidColorBrush(Color.Parse("#202020")),
            };
            _window.Show();
            await Task.Delay(80);

            await TestInitialEmptyAndDisposeAsync();
            await TestManagePrefillCommandAsync();
            await TestSeededSourcesFilterAndThemeAsync();
            await TestAddEditDeletePinCopyOpenAsync();
            await TestImportRefreshRemoveAndEmptyConfirmAsync();
            await TestCorruptStoreUiAsync();
            await TestPrivacyStaleCallbackAndDisposeAsync();
            await TestLargeListPagingAsync();

            await UnmountLayoutAsync();
            _window.Close();
        }

        private static async Task<UiEnv> CreateEnvAsync(string label, Func<string, Task>? prepare = null)
        {
            var dir = TempWorkspace.CreateDirectory(label);
            if (prepare is not null)
            {
                await prepare(dir).ConfigureAwait(true);
            }

            var context = new ProbePluginContext("bookmarks", dir);
            var plugin = new BookmarksPlugin();
            await plugin.InitializeAsync(context, CancellationToken.None).ConfigureAwait(true);
            return new UiEnv(dir, context, plugin, plugin.GetHandlers());
        }

        private async Task<Harness> MountLayoutAsync(
            UiEnv env,
            string commandText = "bmgr",
            double width = 960,
            double height = 500,
            Action<BookmarksLayout>? configure = null)
        {
            await UnmountLayoutAsync();
            var context = new ProbeLayoutContext(env.Context, _dispatcher);
            var layout = (BookmarksLayout?)env.Manage.CreateLayout(context, LauncherInput.FromText(commandText));
            if (layout is null)
            {
                throw new InvalidOperationException("CreateLayout 返回 null。");
            }

            configure?.Invoke(layout);
            _window.Width = width;
            _window.Height = height;
            _window.Content = layout.Root;
            await Task.Delay(50);
            var harness = new Harness(env, layout, context);
            _current = harness;
            return harness;
        }

        private async Task UnmountLayoutAsync()
        {
            if (_current is null)
            {
                return;
            }

            var harness = _current;
            _current = null;
            _window.Content = null;
            harness.Context.Cancel();
            await harness.Layout.DisposeAsync();
            await Task.Delay(10);
        }

        private async Task CloseEnvAsync(UiEnv env)
        {
            await UnmountLayoutAsync();
            await env.DisposeAsync();
        }

        private static async Task WaitForAsync(Func<bool> predicate, int timeoutMs = 6000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (predicate())
                {
                    return;
                }

                await Task.Delay(15);
            }

            if (!predicate())
            {
                throw new TimeoutException("等待界面状态超时。");
            }
        }

        private static async Task<bool> TryWaitAsync(Func<bool> predicate, int timeoutMs = 4000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (predicate())
                {
                    return true;
                }

                await Task.Delay(15);
            }

            return predicate();
        }

        private static void Click(Button? button)
        {
            if (button is null)
            {
                throw new InvalidOperationException("按钮不存在。");
            }

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        private static string ButtonText(Button? button) =>
            button is not null && button.Classes.Contains("icon") ? Avalonia.Automation.AutomationProperties.GetName(button) ?? string.Empty :
            button?.Content is TextBlock text ? text.Text ?? string.Empty : button?.Content?.ToString() ?? string.Empty;

        private static string JoinTexts(Control control)
        {
            var list = control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            if (list.Count == 0)
            {
                list = control.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            }

            return string.Join(" | ", list);
        }

        private static string JoinAllRootTexts(BookmarksLayout layout) => JoinTexts(layout.Root);

        private static async Task<BookmarkSnapshot> ReadSnapshotAsync(string dir)
        {
            var context = new ProbePluginContext("bookmarks", dir);
            using var store = new BookmarkStore(dir, context.Log);
            await store.LoadAsync().ConfigureAwait(false);
            return store.Current;
        }

        private static async Task SeedStoreAsync(string dir, Func<BookmarkStore, Task> seed)
        {
            var context = new ProbePluginContext("bookmarks", dir);
            using var store = new BookmarkStore(dir, context.Log);
            await store.LoadAsync().ConfigureAwait(true);
            await seed(store).ConfigureAwait(true);
        }

        private static string WriteChromeFixture(string product, string profile, Dictionary<string, object?> roots)
        {
            var fixtureDir = TempWorkspace.CreateDirectory("ui-fixture-" + product);
            return ChromiumFixture.WriteSource(fixtureDir, product, profile, ChromiumFixture.Build(roots));
        }

        private static async Task<string> PrepareSeededAsync(string dir)
        {
            var chromePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("seed-chrome"), "Chrome", "Default",
                ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            var edgePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("seed-edge"), "Edge", "Profile 1",
                ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
            await SeedStoreAsync(dir, async store =>
            {
                await store.CommitImportAsync(ReadData(chromePath), false, now: new DateTimeOffset(2026, 12, 18, 9, 5, 0, TimeSpan.Zero));
                await store.CommitImportAsync(ReadData(edgePath), false, now: new DateTimeOffset(2026, 12, 18, 10, 15, 0, TimeSpan.Zero));
                var gh = await store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true));
                var docs = await store.AddCustomAsync(new CustomBookmarkInput("文档速查", "https://docs.example.com/Folder?Q=1#Top", "docs", "开发/文档", false));
                await store.TouchLastOpenedAsync(gh.Id, new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
                await store.TouchLastOpenedAsync(docs.Id, new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero));
            });
            return chromePath;
        }

        private async Task TestInitialEmptyAndDisposeAsync()
        {
            var env = await CreateEnvAsync("ui-empty");
            var h = await MountLayoutAsync(env);
            var l = h.Layout;

            _runner.Check("面板：SearchBoxPlaceholder 正确", l.SearchBoxPlaceholder == "筛选标题、网址、别名或目录");
            _runner.Check("空状态：左列显示 全部/自建 来源与计数",
                l.SourceRows.Any(r => r.Key == "all" && r.Count == 0 && r.Title == "全部网址")
                && l.SourceRows.Any(r => r.Key == "custom" && r.Count == 0 && r.Title == "自建快捷网址"));
            _runner.Check("空状态：左列说明只影响插件，提示 Chrome / Edge Bookmarks 路径",
                JoinAllRootTexts(l).Contains("只影响本插件") && JoinAllRootTexts(l).Contains("bookmarks.v1.json")
                && JoinAllRootTexts(l).Contains("%LOCALAPPDATA%\\Google\\Chrome\\User Data")
                && JoinAllRootTexts(l).Contains("%LOCALAPPDATA%\\Microsoft\\Edge\\User Data"));
            _runner.Check("空状态：提供「添加网址」与「选择浏览器书签文件」按钮",
                ButtonText(l.EmptyAddButton) == "添加网址"
                && ButtonText(l.EmptyPickButton) == "选择浏览器书签文件"
                && l.EmptyAddButton is not null && l.EmptyPickButton is not null);
            _runner.Check("来源页操作按钮：新增来源 / 刷新 / 移除（无导入来源时刷新移除禁用）",
                ButtonText(l.LeftAddSourceButton) == "新增来源"
                && ButtonText(l.LeftRefreshButton) == "刷新"
                && ButtonText(l.LeftRemoveButton) == "移除"
                && l.LeftAddSourceButton is { IsEnabled: true }
                && l.LeftRefreshButton is { IsEnabled: false }
                && l.LeftRemoveButton is { IsEnabled: false });
            _runner.Check("管理界面显示快照时间占位（暂无导入来源）",
                l.HeaderTitleText?.Text == "全部网址"
                && l.SnapshotTimeText?.Text?.Contains("暂无浏览器书签快照") == true,
                l.SnapshotTimeText?.Text ?? "null");

            Click(l.EmptyAddButton);
            await Task.Delay(20);
            _runner.Check("点击「添加网址」就地展开新建表单",
                l.FormMode == BookmarkFormMode.Add && l.FormTitleBox is not null && l.FormUrlBox is not null
                && l.FormAliasBox is not null && l.FormFolderBox is not null && l.FormPinnedBox is not null
                && ButtonText(l.FormSaveButton) == "保存" && ButtonText(l.FormCancelButton) == "取消");
            Click(l.FormCancelButton);
            await Task.Delay(20);
            _runner.Check("取消新建表单回到空状态",
                l.FormMode is null && l.EmptyAddButton is not null && l.EmptyPickButton is not null);

            l.OnSearchTextChanged("docs");
            await Task.Delay(20);
            _runner.Check("空库筛选无结果不报错且显示筛选空状态",
                l.FilterText == "docs" && l.FilteredItemCount == 0 && l.EmptyStateMessage?.Text?.Contains("没有匹配") == true);
            l.OnSearchTextChanged(string.Empty);
            await Task.Delay(20);
            _runner.Check("清空筛选恢复空状态", l.FilterText == string.Empty && l.FilteredItemCount == 0);

            var sw = Stopwatch.StartNew();
            await UnmountLayoutAsync();
            sw.Stop();
            _runner.Check("布局释放 DisposeAsync 在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("释放后根控件内容已清空", l.Root is Border { Child: null });
            await l.DisposeAsync();
            l.OnSearchTextChanged("after-dispose");
            await Task.Delay(30);
            _runner.Check("重复释放安全且释放后搜索回调不再更新界面",
                l.Root is Border { Child: null } && l.FilterText == string.Empty);
            await CloseEnvAsync(env);
            _runner.Check("插件 DisposeAsync 在 3 秒内完成", env.LastDisposeElapsedMs < 3000, $"{env.LastDisposeElapsedMs} ms");
        }

        private async Task TestManagePrefillCommandAsync()
        {
            var env = await CreateEnvAsync("ui-prefill");
            var h = await MountLayoutAsync(env, "收藏网址 https://example.org/a");
            var l = h.Layout;
            _runner.Check("收藏网址 <url> 预填新建表单且不自动保存",
                l.FormMode == BookmarkFormMode.Add && l.FormUrlBox?.Text == "https://example.org/a"
                && l.FormTitleBox?.Text == string.Empty);
            _runner.Check("预填表单确认前书签库为空", (await ReadSnapshotAsync(env.Dir)).Items.Count == 0);
            l.FormTitleBox!.Text = "Example";
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormMode is null);
            _runner.Check("预填表单点击保存后才写入",
                (await ReadSnapshotAsync(env.Dir)).Items.Any(i => i.Title == "Example" && i.Url == "https://example.org/a"));
            await CloseEnvAsync(env);
        }

        private async Task TestSeededSourcesFilterAndThemeAsync()
        {
            var env = await CreateEnvAsync("ui-seeded", async dir => await PrepareSeededAsync(dir));
            var h = await MountLayoutAsync(env);
            var l = h.Layout;

            _runner.Check("左列显示来源与条目数（全部 13 / 自建 2 / Chrome 8 / Edge 3）",
                l.SourceRows.Single(r => r.Key == "all").Count == 13
                && l.SourceRows.Single(r => r.Key == "custom").Count == 2
                && l.SourceRows.Single(r => r.Title == "Chrome · Default").Count == 8
                && l.SourceRows.Single(r => r.Title == "Edge · Profile 1").Count == 3,
                string.Join(";", l.SourceRows.Select(r => $"{r.Key}:{r.Count}")));
            var expectedLatest = new DateTimeOffset(2026, 12, 18, 10, 15, 0, TimeSpan.Zero).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            _runner.Check("全部视图显示最近快照时间",
                l.SnapshotTimeText?.Text?.Contains(expectedLatest) == true,
                l.SnapshotTimeText?.Text ?? "null");
            _runner.Check("右列列表显示条目（未筛选显示全部 13 条）",
                l.RowViews.Count == 13 && l.FilteredItemCount == 13);

            Click(l.SourceRows.Single(r => r.Title == "Chrome · Default").Button);
            await Task.Delay(30);
            var expectedChrome = new DateTimeOffset(2026, 12, 18, 9, 5, 0, TimeSpan.Zero).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            _runner.Check("选择 Chrome 来源：标题与快照时间对应该来源",
                l.SelectedFilterKey.StartsWith("source:", StringComparison.Ordinal)
                && l.HeaderTitleText?.Text == "Chrome · Default"
                && l.SnapshotTimeText?.Text?.Contains(expectedChrome) == true,
                $"{l.HeaderTitleText?.Text} / {l.SnapshotTimeText?.Text}");
            _runner.Check("导入来源列表全部为只读操作（另存为/复制/打开）",
                l.RowViews.Count == 8 && l.RowViews.All(r => r.EditButton is null && r.PinButton is null
                    && r.SaveAsCopyButton is not null && r.CopyButton is not null && r.OpenButton is not null));

            var sharedRow = l.RowViews.Single(r => r.Item.Title == "共享文档");
            var sharedText = JoinTexts(sharedRow.Container!);
            _runner.Check("导入条目行显示标题、域名、只读来源、目录与别名占位",
                sharedText.Contains("共享文档") && sharedText.Contains("docs.example.com")
                && sharedText.Contains("只读 · Chrome · Default") && sharedText.Contains("目录：书签栏/中文资料/嵌套目录")
                && sharedText.Contains("别名：—"),
                sharedText);

            l.OnSearchTextChanged("嵌套目录");
            await Task.Delay(30);
            _runner.Check("实时筛选目录：嵌套目录命中 2 条",
                l.FilteredItemCount == 2 && l.RowViews.Count == 2
                && l.RowViews.Any(r => r.Item.Title == "共享文档") && l.RowViews.Any(r => r.Item.Title == "目录搜索目标"),
                $"filtered={l.FilteredItemCount}");
            l.OnSearchTextChanged("嵌套目录 共享");
            await Task.Delay(30);
            _runner.Check("实时筛选多词命中目录", l.FilteredItemCount == 1 && l.RowViews.Count == 1 && l.RowViews[0].Item.Title == "共享文档",
                $"filtered={l.FilteredItemCount}");
            l.OnSearchTextChanged("emptytitle.example.com");
            await Task.Delay(30);
            _runner.Check("实时筛选网址域名命中空标题回退条目",
                l.RowViews.Count == 1 && l.RowViews[0].Item.Title.Equals("emptytitle.example.com", StringComparison.OrdinalIgnoreCase));
            l.OnSearchTextChanged("不存在zzz");
            await Task.Delay(30);
            _runner.Check("筛选无结果显示空状态与添加/选择按钮",
                l.RowViews.Count == 0 && l.EmptyAddButton is not null && l.EmptyPickButton is not null
                && l.EmptyStateMessage?.Text?.Contains("没有匹配") == true);
            l.OnSearchTextChanged(string.Empty);
            await Task.Delay(30);
            _runner.Check("清空筛选恢复来源列表", l.RowViews.Count == 8);

            // 切回全部并检查自建行标题/域名/别名/置顶/操作。
            Click(l.SourceRows.Single(r => r.Key == "all").Button);
            await Task.Delay(30);
            l.OnSearchTextChanged("gh");
            await Task.Delay(30);
            var ghRow = l.RowViews.Single();
            var ghText = JoinTexts(ghRow.Container!);
            _runner.Check("自建行显示标题、域名、别名、置顶与操作按钮",
                ghRow.Item.Title == "GitHub" && ghText.Contains("github.com") && ghText.Contains("别名 gh")
                && ghText.Contains("置顶") && ghText.Contains("目录：开发")
                && ghRow.EditButton is not null && ghRow.PinButton is not null
                && ghRow.CopyButton is not null && ghRow.OpenButton is not null);
            l.OnSearchTextChanged("example.com/Folder");
            await Task.Delay(30);
            _runner.Check("实时筛选完整网址命中自建文档", l.RowViews.Count == 1 && l.RowViews[0].Item.Title == "文档速查");
            l.OnSearchTextChanged(string.Empty);
            await Task.Delay(30);
            _runner.Check("清空筛选后全部条目恢复", l.FilteredItemCount == 13);

            // 760 DIP 窄宽与明暗主题。
            _window.Width = 760;
            await Task.Delay(120);
            _runner.Check("760 DIP 宽度可布局（根控件宽度不超出窗口）",
                l.Root.Bounds.Width > 0 && l.Root.Bounds.Width <= 760.5,
                $"bounds={l.Root.Bounds.Width:0.##}");
            _window.Width = 960;
            await Task.Delay(80);

            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            await Task.Delay(120);
            var lightPalette = new BookmarksPalette();
            _runner.Check("浅色主题读取宿主浅色令牌",
                lightPalette.Page is SolidColorBrush { Color: var c1 } && c1 == Color.Parse("#F3F3F3"),
                (lightPalette.Page as SolidColorBrush)?.Color.ToString() ?? "null");
            await UnmountLayoutAsync();
            var lightHarness = await MountLayoutAsync(env);
            _runner.Check("浅色主题下管理布局可正常挂载与渲染",
                lightHarness.Layout.Root is Border { Background: SolidColorBrush bg } && bg.Color == Color.Parse("#F3F3F3")
                && lightHarness.Layout.RowViews.Count == 13);
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            await Task.Delay(120);
            var darkPalette = new BookmarksPalette();
            _runner.Check("深色主题读取宿主深色令牌",
                darkPalette.Page is SolidColorBrush { Color: var c2 } && c2 == Color.Parse("#202020"),
                (darkPalette.Page as SolidColorBrush)?.Color.ToString() ?? "null");

            await CloseEnvAsync(env);
        }

        private async Task TestAddEditDeletePinCopyOpenAsync()
        {
            var chromePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("edit-chrome"), "Chrome", "Default",
                ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            var env = await CreateEnvAsync("ui-edit", async dir =>
            {
                await SeedStoreAsync(dir, async store =>
                {
                    await store.CommitImportAsync(ReadData(chromePath), false, now: new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
                    await store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true));
                });
            });
            var h = await MountLayoutAsync(env);
            var l = h.Layout;
            var ghId = l.RowViews.Single(r => r.Item.IsCustom && r.Item.Title == "GitHub").ItemId;

            // 新建校验与保存。
            Click(l.AddButton);
            await Task.Delay(20);
            _runner.Check("点击标题栏「添加网址」展开表单", l.FormMode == BookmarkFormMode.Add);
            l.FormTitleBox!.Text = "Example";
            l.FormUrlBox!.Text = "javascript:alert(1)";
            l.FormAliasBox!.Text = "ex";
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormErrorText?.IsVisible == true);
            _runner.Check("表单保存拒绝 javascript 协议并提示", l.FormErrorText?.Text?.Contains("HTTP") == true,
                l.FormErrorText?.Text ?? "null");
            l.FormUrlBox!.Text = "https://example.org/a";
            l.FormAliasBox!.Text = "ex";
            l.FormFolderBox!.Text = " 目录A ";
            l.FormPinnedBox!.IsChecked = true;
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormMode is null);
            _runner.Check("有效表单确认后保存，并自动置顶与去空白",
                l.RowViews.Any(r => r.Item.Title == "Example"));
            var snap = await ReadSnapshotAsync(env.Dir);
            var example = snap.Items.Single(i => i.Title == "Example");
            _runner.Check("保存后的自建项字段正确",
                example.Alias == "ex" && example.Folder == "目录A" && example.Pinned && example.Url == "https://example.org/a"
                && example.SourceId is null);
            var exampleRowText = JoinTexts(l.RowViews.Single(r => r.ItemId == example.Id).Container!);
            _runner.Check("新保存行显示标题、域名、别名与置顶",
                exampleRowText.Contains("Example") && exampleRowText.Contains("example.org")
                && exampleRowText.Contains("别名 ex") && exampleRowText.Contains("置顶"), exampleRowText);

            // 别名冲突在表单提示（大小写不敏感）。
            Click(l.AddButton);
            await Task.Delay(20);
            l.FormTitleBox!.Text = "Conflict";
            l.FormUrlBox!.Text = "https://example.org/b";
            l.FormAliasBox!.Text = "GH";
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormErrorText?.Text?.Contains("别名") == true);
            _runner.Check("别名冲突在表单提示且不保存",
                l.FormMode == BookmarkFormMode.Add
                && l.FormErrorText?.Text?.Contains("已被使用") == true
                && (await ReadSnapshotAsync(env.Dir)).Items.Count == snap.Items.Count);
            l.FormAliasBox!.Text = "ok2";
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormMode is null);
            _runner.Check("修改别名后保存成功",
                (await ReadSnapshotAsync(env.Dir)).Items.Any(i => i.Title == "Conflict" && i.Alias == "ok2"));

            // 编辑表单就地展开。
            var beforeEditCount = l.RowViews.Count;
            Click(l.RowViews.Single(r => r.ItemId == ghId).EditButton);
            await Task.Delay(20);
            _runner.Check("编辑表单就地展开（该行被表单替换）",
                l.FormMode == BookmarkFormMode.Edit && l.FormItemId == ghId
                && l.FormTitleBox!.Text == "GitHub" && l.FormUrlBox!.Text == "https://github.com/"
                && l.FormAliasBox!.Text == "gh" && l.FormFolderBox!.Text == "开发" && l.FormPinnedBox!.IsChecked == true
                && l.RowViews.Count == beforeEditCount - 1 && l.RowViews.All(r => r.ItemId != ghId),
                $"rows={l.RowViews.Count}/{beforeEditCount}, mode={l.FormMode}");
            _runner.Check("编辑表单提供保存/取消/删除/复制网址/打开",
                ButtonText(l.FormSaveButton) == "保存" && ButtonText(l.FormCancelButton) == "取消"
                && ButtonText(l.FormDeleteButton) == "删除" && ButtonText(l.FormCopyButton) == "复制网址"
                && ButtonText(l.FormOpenButton) == "打开");
            l.FormTitleBox!.Text = "GitHub Edited";
            l.FormUrlBox!.Text = "https://github.com/Edited?Q=One#Frag";
            l.FormAliasBox!.Text = "gh2";
            l.FormPinnedBox!.IsChecked = false;
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormMode is null);
            var editedSnap = await ReadSnapshotAsync(env.Dir);
            var edited = editedSnap.Items.Single(i => i.Id == ghId);
            _runner.Check("编辑保存保留 ID 并更新目标与字段（URL 大小写原样保存）",
                edited.Title == "GitHub Edited" && edited.Url == "https://github.com/Edited?Q=One#Frag"
                && edited.Alias == "gh2" && !edited.Pinned && edited.Folder == "开发");

            // 取消编辑不改动。
            Click(l.RowViews.Single(r => r.ItemId == example.Id).EditButton);
            await Task.Delay(20);
            l.FormTitleBox!.Text = "Do Not Save";
            Click(l.FormCancelButton);
            await Task.Delay(20);
            _runner.Check("取消编辑不保存修改", l.FormMode is null
                && (await ReadSnapshotAsync(env.Dir)).Items.Single(i => i.Id == example.Id).Title == "Example");

            // 置顶切换。
            Click(l.RowViews.Single(r => r.ItemId == example.Id).PinButton);
            await WaitForAsync(() => ButtonText(l.RowViews.Single(r => r.ItemId == example.Id).PinButton) == "置顶");
            _runner.Check("置顶按钮切换为取消置顶", !(await ReadSnapshotAsync(env.Dir)).Items.Single(i => i.Id == example.Id).Pinned);
            Click(l.RowViews.Single(r => r.ItemId == example.Id).PinButton);
            await WaitForAsync(() => ButtonText(l.RowViews.Single(r => r.ItemId == example.Id).PinButton) == "取消置顶");
            _runner.Check("再次点击恢复置顶", (await ReadSnapshotAsync(env.Dir)).Items.Single(i => i.Id == example.Id).Pinned);

            // 复制网址通过宿主 CopyText 动作。
            Click(l.RowViews.Single(r => r.ItemId == example.Id).CopyButton);
            _runner.Check("行内复制网址调用 context.Close(CopyText(url))",
                h.Context.CloseAction is CommandAction.CopyText { Text: "https://example.org/a" },
                h.Context.CloseAction?.ToString() ?? "null");

            // 打开行通过宿主 OpenUrl 并更新使用时间（重新挂载新上下文验证）。
            var h2 = await MountLayoutAsync(env);
            var l2 = h2.Layout;
            Click(l2.RowViews.Single(r => r.ItemId == edited.Id).OpenButton);
            await WaitForAsync(() => h2.Context.CloseAction is not null);
            _runner.Check("行内打开调用 context.Close(OpenUrl(url))",
                h2.Context.CloseAction is CommandAction.OpenUrl { Url: "https://github.com/Edited?Q=One#Frag" },
                h2.Context.CloseAction?.ToString() ?? "null");
            _runner.Check("管理页打开有效条目更新使用时间",
                (await ReadSnapshotAsync(env.Dir)).Items.Single(i => i.Id == edited.Id).LastOpenedUtc.HasValue);

            // 导入项「另存为快捷网址」。
            var h3 = await MountLayoutAsync(env);
            var l3 = h3.Layout;
            Click(l3.SourceRows.Single(r => r.Title == "Chrome · Default").Button);
            await Task.Delay(20);
            var importedRow = l3.RowViews.Single(r => r.Item.Title == "共享文档");
            Click(importedRow.SaveAsCopyButton);
            await Task.Delay(20);
            _runner.Check("另存为快捷网址就地展开预填表单",
                l3.FormMode == BookmarkFormMode.Copy && l3.FormTitleBox!.Text == "共享文档"
                && l3.FormUrlBox!.Text == "https://docs.example.com/Shared/Guide?Q=1#Top"
                && l3.FormAliasBox!.Text == string.Empty && l3.FormPinnedBox!.IsChecked == false);
            l3.FormAliasBox!.Text = "copyex";
            Click(l3.FormSaveButton);
            await WaitForAsync(() => l3.FormMode is null);
            var copiedSnap = await ReadSnapshotAsync(env.Dir);
            _runner.Check("另存为创建自建副本且保留导入项",
                copiedSnap.Items.Any(i => i.SourceId is null && i.Title == "共享文档" && i.Alias == "copyex")
                && copiedSnap.Items.Any(i => i.SourceId is not null && i.Title == "共享文档"));

            // 删除流程：确认删除与取消删除。
            var h4 = await MountLayoutAsync(env);
            var l4 = h4.Layout;
            Click(l4.RowViews.Single(r => r.ItemId == example.Id).EditButton);
            await Task.Delay(20);
            Click(l4.FormDeleteButton);
            await Task.Delay(20);
            _runner.Check("删除需展开确认删除按钮",
                l4.FormDeleteConfirming && ButtonText(l4.FormConfirmDeleteButton) == "确认删除"
                && l4.RowViews.Any(r => r.ItemId == example.Id) == false);
            Click(l4.FormDeleteCancelButton);
            await Task.Delay(20);
            _runner.Check("取消删除回到编辑表单",
                !l4.FormDeleteConfirming && l4.FormMode == BookmarkFormMode.Edit);
            Click(l4.FormDeleteButton);
            await Task.Delay(20);
            Click(l4.FormConfirmDeleteButton);
            await WaitForAsync(() => l4.FormMode is null);
            var afterDelete = await ReadSnapshotAsync(env.Dir);
            _runner.Check("确认删除后条目移除且表单关闭",
                afterDelete.Items.All(i => i.Id != example.Id) && l4.RowViews.All(r => r.ItemId != example.Id));

            // 新建表单的复制网址与打开（不自动保存）。
            var h5 = await MountLayoutAsync(env);
            var l5 = h5.Layout;
            var countBeforeFormActions = (await ReadSnapshotAsync(env.Dir)).Items.Count;
            Click(l5.AddButton);
            await Task.Delay(20);
            l5.FormUrlBox!.Text = "not-a-url";
            Click(l5.FormCopyButton);
            await Task.Delay(20);
            _runner.Check("表单复制拒绝无效网址并保留表单",
                l5.FormMode == BookmarkFormMode.Add && l5.FormErrorText?.IsVisible == true && h5.Context.CloseAction is null);
            l5.FormUrlBox!.Text = "https://example.org/form";
            Click(l5.FormCopyButton);
            _runner.Check("表单复制网址调用 CopyText",
                h5.Context.CloseAction is CommandAction.CopyText { Text: "https://example.org/form" });

            var h6 = await MountLayoutAsync(env);
            var l6 = h6.Layout;
            Click(l6.AddButton);
            await Task.Delay(20);
            l6.FormUrlBox!.Text = "https://example.org/form-open";
            Click(l6.FormOpenButton);
            await WaitForAsync(() => h6.Context.CloseAction is not null);
            _runner.Check("表单打开未保存网址仅校验后 OpenUrl，不保存",
                h6.Context.CloseAction is CommandAction.OpenUrl { Url: "https://example.org/form-open" }
                && (await ReadSnapshotAsync(env.Dir)).Items.Count == countBeforeFormActions);

            await CloseEnvAsync(env);
        }

        private async Task TestImportRefreshRemoveAndEmptyConfirmAsync()
        {
            var chromePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("import-chrome"), "Chrome", "Default",
                ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            var edgePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("import-edge"), "Edge", "Profile 1",
                ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
            var env = await CreateEnvAsync("ui-import", async dir =>
            {
                await SeedStoreAsync(dir, async store =>
                {
                    await store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true));
                });
            });
            var h = await MountLayoutAsync(env);
            var l = h.Layout;

            // 取消文件选择。
            l.FilePickerOverride = () => Task.FromResult<string?>(null);
            Click(l.PickFileButton);
            await WaitForAsync(() => l.BannerMessage?.Contains("已取消选择") == true);
            CheckPersisted(env.Dir, snap => snap.Sources.Count == 0 && snap.Items.Count == 1, "取消文件选择不改动数据");

            // 新导入：确认前不保存，确认后新增来源。
            l.FilePickerOverride = () => Task.FromResult<string?>(chromePath);
            Click(l.PickFileButton);
            await WaitForAsync(() => l.PreviewOpen);
            _runner.Check("导入预览展示有效数、跳过数和新增来源",
                l.PreviewValidCount == 8 && l.PreviewSkippedCount == 6
                && l.PreviewReplaceText == "将新增来源：Chrome · Default"
                && ButtonText(l.ConfirmImportButton) == "确认导入"
                && l.PreviewSummaryText?.Text == "有效 8 条 · 跳过 6 条",
                $"{l.PreviewSummaryText?.Text} / {l.PreviewReplaceText}");
            CheckPersisted(env.Dir, snap => snap.Sources.Count == 0 && snap.Items.Count == 1, "确认前不写入导入来源");
            Click(l.ConfirmImportButton);
            await WaitForAsync(() => !l.PreviewOpen && l.SelectedFilterKey.StartsWith("source:", StringComparison.Ordinal));
            CheckPersisted(env.Dir, snap => snap.Sources.Count == 1 && snap.Items.Count == 9
                && snap.Sources[0].Browser == "Chrome" && snap.Sources[0].Profile == "Default"
                && snap.Items.Any(i => i.IsCustom && i.Alias == "gh"), "确认导入新增来源且保留自建项");
            _runner.Check("导入成功界面选中来源、显示条目数与快照时间",
                l.HeaderTitleText?.Text == "Chrome · Default"
                && l.SnapshotTimeText?.Text?.StartsWith("快照时间：") == true
                && l.RowViews.Count == 8
                && l.SourceRows.Single(r => r.Title == "Chrome · Default").Count == 8
                && l.SourceRows.Single(r => r.Key == "custom").Count == 1
                && l.BannerMessage?.Contains("已新增来源") == true && l.BannerMessage.Contains("有效 8 条")
                && l.BannerMessage.Contains("跳过 6 条"),
                l.BannerMessage ?? "null");

            // 打开导入条目并记录使用时间，然后再次导入相同文件（替换来源，不重复，不丢使用时间）。
            var sharedId = l.RowViews.Single(r => r.Item.Title == "共享文档").ItemId;
            Click(l.RowViews.Single(r => r.ItemId == sharedId).OpenButton);
            await WaitForAsync(() => h.Context.CloseAction is CommandAction.OpenUrl);
            var firstSnap = await ReadSnapshotAsync(env.Dir);
            var opened = firstSnap.Items.Single(i => i.Id == sharedId);
            _runner.Check("打开导入条目返回 OpenUrl 并保存使用时间",
                h.Context.CloseAction is CommandAction.OpenUrl { Url: "https://docs.example.com/Shared/Guide?Q=1#Top" }
                && opened.LastOpenedUtc.HasValue);

            var h2 = await MountLayoutAsync(env);
            var l2 = h2.Layout;
            l2.FilePickerOverride = () => Task.FromResult<string?>(chromePath);
            Click(l2.PickFileButton);
            await WaitForAsync(() => l2.PreviewOpen);
            _runner.Check("重复选择同一文件显示将替换对应来源",
                l2.PreviewReplaceText == "将替换来源：Chrome · Default" && l2.PreviewValidCount == 8 && l2.PreviewSkippedCount == 6);
            Click(l2.ConfirmImportButton);
            await WaitForAsync(() => !l2.PreviewOpen && l2.BannerMessage?.Contains("已替换") == true);
            var secondSnap = await ReadSnapshotAsync(env.Dir);
            _runner.Check("确认后只替换对应来源并沿用稳定 ID 的使用时间，无重复来源",
                secondSnap.Sources.Count == 1 && secondSnap.Items.Count(i => i.SourceId is not null) == 8
                && secondSnap.Items.Single(i => i.Id == sharedId).LastOpenedUtc == opened.LastOpenedUtc
                && secondSnap.Items.Count(i => i.IsCustom) == 1,
                $"sources={secondSnap.Sources.Count}, imported={secondSnap.Items.Count(i => i.SourceId is not null)}");

            // 手动刷新：修改文件内容后点击刷新，确认预览后更新来源快照且保留使用时间。
            var roots = ChromiumFixture.StandardChrome();
            var bar = (Dictionary<string, object?>)roots["bookmark_bar"]!;
            var children = (List<Dictionary<string, object?>>)bar["children"]!;
            children.Add(ChromiumFixture.Url("新增刷新项", "https://refresh.example.com/new", "33333333-3333-3333-3333-333333333333", "999"));
            File.WriteAllText(chromePath, ChromiumFixture.Build(roots), new UTF8Encoding(false));
            Click(l2.SourceRows.Single(r => r.Title == "Chrome · Default").Button);
            await Task.Delay(20);
            Click(l2.LeftRefreshButton);
            await Task.Delay(50);
            await WaitForAsync(() => l2.PreviewOpen);
            _runner.Check("刷新显示有效数、跳过数与将替换的来源",
                l2.PreviewValidCount == 9 && l2.PreviewSkippedCount == 6
                && l2.PreviewReplaceText == "将替换来源：Chrome · Default");
            CheckPersisted(env.Dir, snap => snap.Items.Count(i => i.SourceId is not null) == 8, "刷新确认前保留旧快照");
            Click(l2.ConfirmImportButton);
            await WaitForAsync(() => !l2.PreviewOpen && l2.BannerMessage?.Contains("已替换") == true);
            var refreshedSnap = await ReadSnapshotAsync(env.Dir);
            _runner.Check("刷新确认后替换快照、来源不重复且保留使用时间",
                refreshedSnap.Sources.Count == 1 && refreshedSnap.Items.Count(i => i.SourceId is not null) == 9
                && refreshedSnap.Items.Any(i => i.Title == "新增刷新项")
                && refreshedSnap.Items.Single(i => i.Id == sharedId).LastOpenedUtc == opened.LastOpenedUtc
                && refreshedSnap.Items.Count(i => i.IsCustom) == 1);

            // 源文件截断：旧数据不变、显示重试，修复后重试成功；预览取消也可重试。
            var goodJson = File.ReadAllText(chromePath);
            File.WriteAllText(chromePath, "{\"roots\":", new UTF8Encoding(false));
            Click(l2.LeftRefreshButton);
            await WaitForAsync(() => l2.BannerMessage?.Contains("旧数据未更改") == true && l2.RetryButton is not null);
            _runner.Check("刷新遇到截断文件：保留旧快照并提示重试",
                l2.BannerMessage?.Contains("旧数据未更改") == true && l2.RetryButton is not null && !l2.PreviewOpen,
                l2.BannerMessage ?? "null");
            var afterFailure = await ReadSnapshotAsync(env.Dir);
            _runner.Check("读取失败后旧数据与自建项完全不变",
                afterFailure.Sources.Count == 1 && afterFailure.Items.Count == 10
                && afterFailure.Items.Single(i => i.Id == sharedId).LastOpenedUtc == opened.LastOpenedUtc);
            File.WriteAllText(chromePath, goodJson, new UTF8Encoding(false));
            Click(l2.RetryButton);
            await WaitForAsync(() => l2.PreviewOpen);
            _runner.Check("重试读取恢复预览", l2.PreviewValidCount == 9 && l2.PreviewReplaceText == "将替换来源：Chrome · Default");
            Click(l2.CancelImportButton);
            await Task.Delay(30);
            _runner.Check("取消导入预览后旧数据不变并有重试提示",
                !l2.PreviewOpen && l2.BannerMessage?.Contains("已取消导入") == true
                && l2.BannerMessage.Contains("可重试") && l2.RetryButton is not null);
            Click(l2.RetryButton);
            await WaitForAsync(() => l2.PreviewOpen);
            Click(l2.ConfirmImportButton);
            await WaitForAsync(() => !l2.PreviewOpen && l2.BannerMessage?.Contains("已替换") == true);

            // 新增 Edge 来源。
            l2.FilePickerOverride = () => Task.FromResult<string?>(edgePath);
            Click(l2.PickFileButton);
            await WaitForAsync(() => l2.PreviewOpen);
            _runner.Check("新增第二个来源显示 Edge · Profile 1 有效 3 条",
                l2.PreviewReplaceText == "将新增来源：Edge · Profile 1" && l2.PreviewValidCount == 3);
            Click(l2.ConfirmImportButton);
            await WaitForAsync(() => !l2.PreviewOpen && l2.SelectedFilterKey.StartsWith("source:", StringComparison.Ordinal));
            CheckPersisted(env.Dir, snap => snap.Sources.Count == 2 && snap.Items.Count(i => i.SourceId is not null) == 12,
                "导入第二个来源");

            // 移除来源：确认后清除该来源条目，保留自建与其他来源。
            Click(l2.SourceRows.Single(r => r.Title == "Chrome · Default").Button);
            await Task.Delay(20);
            Click(l2.LeftRemoveButton);
            await WaitForAsync(() => l2.ConfirmRemoveSourceButton is not null);
            await Task.Delay(20);
            _runner.Check("移除来源显示确认与只影响插件的说明",
                l2.ConfirmRemoveSourceButton is not null && JoinAllRootTexts(l2).Contains("只清除本插件")
                && JoinAllRootTexts(l2).Contains("浏览器书签文件不受影响"), JoinAllRootTexts(l2));
            Click(l2.CancelRemoveSourceButton);
            await Task.Delay(20);
            _runner.Check("取消移除来源不改动数据",
                l2.ConfirmRemoveSourceButton is null
                && (await ReadSnapshotAsync(env.Dir)).Sources.Count == 2);
            Click(l2.LeftRemoveButton);
            await WaitForAsync(() => l2.ConfirmRemoveSourceButton is not null);
            Click(l2.ConfirmRemoveSourceButton);
            await WaitForAsync(() => l2.SelectedFilterKey == "all");
            var removedSnap = await ReadSnapshotAsync(env.Dir);
            _runner.Check("确认移除只清除 Chrome 快照，保留自建与 Edge 来源",
                removedSnap.Sources.Count == 1 && removedSnap.Sources[0].Browser == "Edge"
                && removedSnap.Items.Count(i => i.SourceId is not null) == 3
                && removedSnap.Items.Any(i => i.IsCustom && i.Alias == "gh")
                && l2.BannerMessage?.Contains("已移除来源") == true && l2.BannerMessage.Contains("保留") == true
                && l2.HeaderTitleText?.Text == "全部网址");

            // 空快照覆盖需额外确认。
            var edgeRoots = ChromiumFixture.StandardEdge();
            File.WriteAllText(edgePath, ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = ChromiumFixture.Folder("收藏夹栏", [], "empty-root"),
            }), new UTF8Encoding(false));
            Click(l2.SourceRows.Single(r => r.Title == "Edge · Profile 1").Button);
            await Task.Delay(20);
            var beforeEmptySnap = await ReadSnapshotAsync(env.Dir);
            Click(l2.LeftRefreshButton);
            await Task.Delay(50);
            await WaitForAsync(() => l2.PreviewOpen);
            _runner.Check("空快照预览显示有效 0 条与替换来源",
                l2.PreviewRequiresEmptyConfirmation && l2.PreviewValidCount == 0 && l2.PreviewSkippedCount == 0
                && l2.PreviewReplaceText == "将替换来源：Edge · Profile 1"
                && ButtonText(l2.ConfirmImportButton) == "确认导入"
                && l2.PreviewEmptyWarningText?.Text?.Contains("额外确认") == true);
            Click(l2.ConfirmImportButton);
            await Task.Delay(30);
            var afterFirstClick = await ReadSnapshotAsync(env.Dir);
            _runner.Check("空快照第一次确认仅进入再次确认，不覆盖旧数据",
                l2.PreviewOpen && l2.PreviewEmptyAcknowledged && ButtonText(l2.ConfirmImportButton) == "确认导入空快照"
                && afterFirstClick.Items.Count(i => i.SourceId is not null) == 3
                && l2.PreviewEmptyWarningText?.Text?.Contains("再次点击") == true);
            Click(l2.ConfirmImportButton);
            await WaitForAsync(() => !l2.PreviewOpen && l2.BannerMessage?.Contains("已替换") == true);
            var emptySnap = await ReadSnapshotAsync(env.Dir);
            _runner.Check("空快照再次确认后覆盖对应来源并保留自建项",
                emptySnap.Sources.Count == 1 && emptySnap.Sources[0].Browser == "Edge"
                && emptySnap.Items.Count(i => i.SourceId is not null) == 0
                && emptySnap.Items.Any(i => i.IsCustom && i.Alias == "gh")
                && emptySnap.Sources[0].RefreshedUtc != beforeEmptySnap.Sources.Single(s => s.Browser == "Edge").RefreshedUtc);
            _runner.Check("空来源界面显示空状态按钮",
                l2.EmptyAddButton is not null && l2.EmptyPickButton is not null);

            await CloseEnvAsync(env);
        }

        private void CheckPersisted(string dir, Func<BookmarkSnapshot, bool> predicate, string name)
        {
            var snapshot = ReadSnapshotAsync(dir).GetAwaiter().GetResult();
            _runner.Check(name, predicate(snapshot));
        }

        private async Task TestCorruptStoreUiAsync()
        {
            foreach (var (label, content, expectedText) in new (string, string, string)[]
            {
                ("ui-corrupt", "{ broken json", "损坏"),
                ("ui-unsupported", "{\"schemaVersion\":2,\"sources\":[],\"items\":[]}", "版本"),
            })
            {
                var env = await CreateEnvAsync(label, dir =>
                {
                    File.WriteAllText(Path.Combine(dir, "bookmarks.v1.json"), content, new UTF8Encoding(false));
                    return Task.CompletedTask;
                });
                var h = await MountLayoutAsync(env);
                var l = h.Layout;
                _runner.Check($"{label}：管理界面显示损坏/未知版本恢复提示",
                    l.HealthBannerText?.Text?.Contains(expectedText) == true
                    && (expectedText == "损坏" ? l.HealthBannerText.Text.Contains("保留") : l.HealthBannerText.Text.Contains("拒绝覆盖")),
                    l.HealthBannerText?.Text ?? "null");
                Click(l.AddButton);
                await Task.Delay(20);
                _runner.Check($"{label}：损坏状态阻止新建并保留原文件",
                    l.FormMode is null && l.BannerMessage is not null
                    && FindFileText(env.Dir, content));
                await CloseEnvAsync(env);
            }
        }

        private static bool FindFileText(string dir, string expected)
        {
            var path = Path.Combine(dir, "bookmarks.v1.json");
            return File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == expected;
        }

        private async Task TestPrivacyStaleCallbackAndDisposeAsync()
        {
            const string sentinel = "SECRET_SENTINEL_中文_123";
            var env = await CreateEnvAsync("ui-privacy");
            var h = await MountLayoutAsync(env);
            var l = h.Layout;
            l.OnSearchTextChanged(sentinel);
            await Task.Delay(20);
            Click(l.AddButton);
            await Task.Delay(20);
            l.FormTitleBox!.Text = sentinel;
            l.FormUrlBox!.Text = "https://example.com/" + sentinel;
            l.FormAliasBox!.Text = "secret_alias";
            Click(l.FormSaveButton);
            await WaitForAsync(() => l.FormMode is null);
            _runner.Check("含敏感原文的条目可保存并在筛选结果中显示",
                l.FilteredItemCount == 1 && l.RowViews.Any(r => r.Item.Title == sentinel));
            l.OnSearchTextChanged(string.Empty);
            await Task.Delay(20);
            _runner.Check("清空筛选后显示已保存条目", l.RowViews.Count == 1);

            var logs = string.Join("\n", env.Context.LogMessages);
            _runner.Check("日志只含事件/计数/错误类型，不含用户原文",
                !logs.Contains(sentinel, StringComparison.Ordinal)
                && !logs.Contains("secret_alias", StringComparison.Ordinal)
                && !logs.Contains("example.com/" + sentinel, StringComparison.Ordinal)
                && logs.Contains("书签插件已初始化"), logs);

            // 关闭布局时取消挂起的文件选择回调，过期回调不得更新界面。
            var fixturePath = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("stale-fixture"), "Chrome", "Default",
                ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            l.FilePickerOverride = async () =>
            {
                await Task.Delay(350);
                return fixturePath;
            };
            Click(l.PickFileButton);
            var previousBanner = l.BannerMessage;
            var sw = Stopwatch.StartNew();
            await UnmountLayoutAsync();
            sw.Stop();
            _runner.Check("释放含待处理读取的布局在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            await Task.Delay(500);
            _runner.Check("释放后过期回调不更新界面且不清空根控件",
                l.Root is Border { Child: null } && l.PreviewOpen == false && l.BannerMessage == previousBanner);
            await l.DisposeAsync();
            _runner.Check("布局重复 DisposeAsync 安全", l.Root is Border { Child: null });

            await env.DisposeAsync();
            _runner.Check("插件 DisposeAsync 在 3 秒内完成", env.LastDisposeElapsedMs < 3000, $"{env.LastDisposeElapsedMs} ms");
        }

        private async Task TestLargeListPagingAsync()
        {
            var children = new List<Dictionary<string, object?>>();
            for (var i = 0; i < 125; i++)
            {
                children.Add(ChromiumFixture.Url(
                    "Item " + i.ToString("D3"),
                    "https://paging.example.com/item/" + i,
                    "90000000-0000-0000-0000-" + i.ToString("D12"),
                    i.ToString()));
            }

            var fixture = ChromiumFixture.WriteSource(TempWorkspace.CreateDirectory("paging-fixture"), "Chrome", "Default",
                ChromiumFixture.Build(new Dictionary<string, object?>
                {
                    ["bookmark_bar"] = ChromiumFixture.Folder("书签栏", children),
                }));
            var env = await CreateEnvAsync("ui-paging", async dir =>
            {
                await SeedStoreAsync(dir, async store =>
                {
                    await store.CommitImportAsync(ReadData(fixture), false, now: new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
                });
            });
            var h = await MountLayoutAsync(env);
            var l = h.Layout;
            _runner.Check("大列表首屏最多显示 100 条并提供显示更多",
                l.FilteredItemCount == 125 && l.RowViews.Count == 100 && l.LoadMoreButton is not null
                && ButtonText(l.LoadMoreButton) == "显示更多",
                $"filtered={l.FilteredItemCount}, rows={l.RowViews.Count}");
            Click(l.LoadMoreButton);
            await Task.Delay(30);
            _runner.Check("点击显示更多加载剩余条目",
                l.RowViews.Count == 125 && l.LoadMoreButton is null);
            l.OnSearchTextChanged("Item 12");
            await Task.Delay(30);
            _runner.Check("大列表筛选实时命中 Item 12/120-124/112",
                l.FilteredItemCount == 7 && l.RowViews.Count == 7
                && l.RowViews.All(r => r.Item.Title.Contains("12", StringComparison.Ordinal)),
                $"filtered={l.FilteredItemCount}, titles={string.Join(",", l.RowViews.Select(r => r.Item.Title))}");
            await CloseEnvAsync(env);
        }
    }
}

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

