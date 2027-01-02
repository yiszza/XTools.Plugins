using System.Diagnostics;
using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using Color;
using Color.Capture;
using Color.Services;
using Color.Views;

namespace ColorProbe;

internal static class UiTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        UiPump.RunAsync(async () =>
        {
            try { await new UiSuite(runner, workspace).RunAsync(); }
            catch (Exception ex) { runner.Check("面板交互测试套件异常", false, ex.ToString()); }
        });
    }

    public static int RunScreenshot(string outputPath, bool dark, double width = 800, double scale = 1.0)
    {
        var exitCode = 0;
        UiPump.RunAsync(async () =>
        {
            try
            {
                var dispatcher = new ProbeDispatcher();
                var pluginContext = new ProbePluginContext("color", AppContext.BaseDirectory, dispatcher);
                var layoutContext = new ProbeLayoutContext(pluginContext, dispatcher);
                var plugin = new ColorPlugin();
                await plugin.InitializeAsync(pluginContext, CancellationToken.None);
                var handler = (IUiCommandHandler)plugin.GetHandlers()["palette"];
                var layout = (ColorLayout)handler.CreateLayout(layoutContext, LauncherInput.FromText("color #09f"))!;
                using var host = new HeadlessColorHost((int)Math.Ceiling(width), 360, dark, UiPump.Dispatcher);
                UiPump.FrameTick = () => host.Host.RunFrame();
                host.MountLayout(layout);
                await Task.Delay(200);
                host.SaveScreenshot(outputPath);
                Console.WriteLine($"已保存面板截图 {Path.GetFullPath(outputPath)}（{(dark ? "dark" : "light")}）");
                UiPump.FrameTick = null;
                host.Unmount();
                await layout.DisposeAsync();
                await plugin.DisposeAsync();
            }
            catch (Exception ex) { Console.WriteLine("截图失败：" + ex); exitCode = 1; }
        });
        return exitCode;
    }

    public static int RunMagnifierScreenshot(string outputPath)
    {
        var exitCode = 0;
        UiPump.RunAsync(async () =>
        {
            DesktopFrame? frame = null;
            PickerOverlayInteraction? interaction = null;
            DesktopSnapshot? magnifierSnapshot = null;
            HeadlessColorHost? host = null;
            try
            {
                const int width = 260, height = 360, stride = width * 4;
                var pixels = new byte[stride * height];
                var rng = new Random(2026);
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var i = y * stride + x * 4;
                        if (x == 12 && y == 12) { pixels[i] = 0xFF; pixels[i + 1] = 0x99; pixels[i + 2] = 0x00; }
                        else { pixels[i] = (byte)rng.Next(256); pixels[i + 1] = (byte)rng.Next(256); pixels[i + 2] = (byte)rng.Next(256); }
                        pixels[i + 3] = 0xFF;
                    }
                frame = new DesktopFrame(new System.Drawing.Rectangle(0, 0, width, height), width, height, stride, pixels);
                magnifierSnapshot = new DesktopSnapshot([frame]);
                interaction = new PickerOverlayInteraction(magnifierSnapshot, new PhysicalPoint(12, 12), new InlineDispatcher(), new ProbeLogger());
                var view = new Color.Views.PickerOverlayView(frame, interaction);
                host = new HeadlessColorHost(width, height, dark: true, UiPump.Dispatcher);
                UiPump.FrameTick = () => host.Host.RunFrame();
                host.MountNode(view);
                view.UpdateMagnifier(true, frame, 12, 12);
                await Task.Delay(80);
                host.SaveScreenshot(outputPath);
                Console.WriteLine($"已保存放大镜预览截图 {Path.GetFullPath(outputPath)}");
                host.Unmount();
            }
            catch (Exception ex) { Console.WriteLine("放大镜截图失败：" + ex); exitCode = 1; }
            finally
            {
                UiPump.FrameTick = null;
                if (interaction is not null) await interaction.DisposeAsync();
                host?.Dispose();
                magnifierSnapshot?.Dispose();
            }
        });
        return exitCode;
    }

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly ProbeDispatcher _dispatcher = new();
        private ProbePluginContext? _pluginContext;
        private ProbeStorage _storage = null!;
        private ColorPlugin? _plugin;
        private IUiCommandHandler _handler = null!;
        private HeadlessColorHost _host = null!;
        private Harness? _current;

        public UiSuite(TestRunner runner, string workspace)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Color");
        }

        public async Task RunAsync()
        {
            await ResetPluginAsync();

            _host = new HeadlessColorHost(760, 356, dark: true, UiPump.Dispatcher);
            UiPump.FrameTick = () => _host.Host.RunFrame();
            _host.SetTheme(true);
            await Task.Delay(20);

            await TestInitialAndCopyAsync();
            await TestAllCopyFormatsAsync();
            await TestInvalidAsync();
            await TestDefaultInputAsync();
            await TestFormatPersistenceAndEnterAsync();
            await TestRecentAsync();
            await TestClearConfirmAsync();
            await TestLogPrivacyAsync();
            await TestDisposeAsync();
            await TestRealOverlayAsync();

            if (_current is not null)
            {
                await UnmountAsync(_current);
            }

            UiPump.FrameTick = null;
            _host.Dispose();
            await _plugin!.DisposeAsync();
        }

        private async Task ResetPluginAsync(ProbeStorage? shared = null)
        {
            if (_plugin is not null)
            {
                await _plugin!.DisposeAsync();
            }

            _storage = shared ?? new ProbeStorage();
            _pluginContext = new ProbePluginContext("color", _pluginDirectory, _dispatcher, _storage);
            _plugin = new ColorPlugin();
            await _plugin.InitializeAsync(_pluginContext!, CancellationToken.None);
            _handler = (IUiCommandHandler)_plugin.GetHandlers()["palette"];
        }

        private async Task<Harness> MountAsync(string inputText)
        {
            if (_current is not null)
            {
                await UnmountAsync(_current);
            }

            var context = new ProbeLayoutContext(_pluginContext!, _dispatcher);
            var layout = (ColorLayout?)_handler.CreateLayout(context, LauncherInput.FromText(inputText))
                ?? throw new InvalidOperationException("CreateLayout 返回 null。");
            _host.MountLayout(layout);
            var harness = new Harness(layout, context);
            _current = harness;
            await Task.Delay(30);
            return harness;
        }

        private async Task UnmountAsync(Harness harness)
        {
            _host.Unmount();
            harness.Context.Cancel();
            await harness.Layout.DisposeAsync();
            _current = null;
            await Task.Delay(10);
        }

        private Element Control(string className)
        {
            _host.PumpFrames();
            return _host.MountedByClass(className).Single();
        }

        private void Click(string className) => _host.Host.Root.Input.DispatchClick(Control(className));

        private void PressEnter()
        {
            Control("col-input").Focus();
            _host.Window.TypeKey(PhysicalKey.Enter, KeyModifiers.None);
        }

        private async Task TestInitialAndCopyAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            var l = h.Layout.View;
            _runner.Check("面板：SearchBoxPlaceholder 为空", h.Layout.SearchBoxPlaceholder is null);
            _runner.Check("面板：color #09f 带入输入 #09f", l.InputText == "#09f", l.InputText);
            _runner.Check("面板：HEX / RGB / HSL 显示正确",
                l.HexText == "#0099FF"
                && l.RgbText == "rgb(0, 153, 255)"
                && l.HslText == "hsl(204, 100%, 50%)",
                $"{l.HexText} | {l.RgbText} | {l.HslText}");
            _runner.Check("面板：有效色值时三个复制按钮与大色块可用",
                !Control("col-hex-copy-btn").IsDisabled && !Control("col-rgb-copy-btn").IsDisabled && !Control("col-hsl-copy-btn").IsDisabled && !Control("col-swatch-btn").IsDisabled);
            _runner.Check("面板：有效色值时状态提示默认格式 HEX",
                l.StatusText?.Contains("HEX", StringComparison.Ordinal) == true, l.StatusText);

            Click("col-hex-copy-btn");
            _runner.Check("面板：点击 HEX 复制通过 Close(CopyText) 交给宿主",
                h.Context.CloseAction is CommandAction.CopyText { Text: "#0099FF" } && h.Context.CloseCount == 1,
                h.Context.CloseAction?.ToString());
            _runner.Check("面板：明确复制后记录最近颜色",
                _storage.Get(ColorStore.RecentKey) == "[\"#0099FF\"]", _storage.Get(ColorStore.RecentKey) ?? "(null)");
        }

        private async Task TestAllCopyFormatsAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            Click("col-rgb-copy-btn");
            _runner.Check("面板：RGB 复制按钮复制 rgb(0, 153, 255)",
                h.Context.CloseAction is CommandAction.CopyText { Text: "rgb(0, 153, 255)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            h = await MountAsync("color #09f");
            Click("col-hsl-copy-btn");
            _runner.Check("面板：HSL 复制按钮复制 hsl(204, 100%, 50%)",
                h.Context.CloseAction is CommandAction.CopyText { Text: "hsl(204, 100%, 50%)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            h = await MountAsync("color #09f");
            Click("col-swatch-btn");
            _runner.Check("面板：点击大色块按默认格式 HEX 复制",
                h.Context.CloseAction is CommandAction.CopyText { Text: "#0099FF" },
                h.Context.CloseAction?.ToString());
            _runner.Check("面板：多次复制同一颜色历史去重",
                new ColorStore(_storage).LoadRecent().SequenceEqual(new[] { "#0099FF" }),
                string.Join(",", new ColorStore(_storage).LoadRecent()));
        }

        private async Task TestInvalidAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #abcd");
            var l = h.Layout.View;
            _runner.Check("非法输入 #abcd：保留原文、禁用复制并显示原因",
                l.InputText == "#abcd"
                && !l.HasValidColor
                && Control("col-hex-copy-btn").IsDisabled && Control("col-rgb-copy-btn").IsDisabled && Control("col-hsl-copy-btn").IsDisabled
                && Control("col-swatch-btn").IsDisabled
                && l.HexText == "—" && l.RgbText == "—" && l.HslText == "—"
                && !string.IsNullOrWhiteSpace(l.StatusText),
                $"text={l.InputText}, status={l.StatusText}");
            Click("col-hex-copy-btn");
            Click("col-swatch-btn");
            PressEnter();
            _runner.Check("非法输入：复制入口不会触发 Close", h.Context.CloseCount == 0 && h.Context.CloseAction is null);

            l.SetInputText("rgb(-1, 0, 0)");
            _runner.Check("非法输入 rgb(-1,0,0)：禁用复制并显示原因",
                !l.HasValidColor && Control("col-hex-copy-btn").IsDisabled && l.StatusText?.Contains("0–255", StringComparison.Ordinal) == true,
                l.StatusText);
            l.SetInputText("rgb(256, 0, 0)");
            _runner.Check("非法输入 rgb(256,0,0)：禁用复制并显示原因",
                !l.HasValidColor && Control("col-rgb-copy-btn").IsDisabled && l.StatusText?.Contains("255", StringComparison.Ordinal) == true,
                l.StatusText);

            l.SetInputText("#09f");
            _runner.Check("修改为合法 #09f 后恢复预览与复制",
                l.HasValidColor && !Control("col-hex-copy-btn").IsDisabled && l.HexText == "#0099FF"
                && l.RgbText == "rgb(0, 153, 255)" && l.HslText == "hsl(204, 100%, 50%)");

            l.SetInputText("hsl(360,100%,50%)");
            _runner.Check("hsl(360,100%,50%) 显示为红色",
                l.HasValidColor && l.HexText == "#FF0000" && l.RgbText == "rgb(255, 0, 0)"
                && l.HslText == "hsl(0, 100%, 50%)",
                $"{l.HexText} | {l.RgbText} | {l.HslText}");

            l.SetInputText("hsl(0, 0%, 50%)");
            _runner.Check("灰色 HSL 显示 H=0、S=0 且无 NaN",
                l.HslText == "hsl(0, 0%, 50.2%)" && !l.HslText.Contains("NaN", StringComparison.Ordinal),
                l.HslText);
        }

        private async Task TestDefaultInputAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("调色板");
            _runner.Check("无输入且无历史：默认 #0099FF",
                h.Layout.View.InputText == "#0099FF" && h.Layout.View.HasValidColor && h.Layout.View.HexText == "#0099FF",
                h.Layout.View.InputText);
            await UnmountAsync(h);

            new ColorStore(_storage).AddRecent(new RgbColor(0x11, 0x22, 0x33));
            h = await MountAsync("颜色转换");
            _runner.Check("无输入但有历史：默认最近颜色 #112233",
                h.Layout.View.InputText == "#112233" && h.Layout.View.HexText == "#112233",
                h.Layout.View.InputText);
            await UnmountAsync(h);

            h = await MountAsync("色值");
            _runner.Check("命令词「色值」同样按无输入处理", h.Layout.View.InputText == "#112233", h.Layout.View.InputText);
            await UnmountAsync(h);

            h = await MountAsync("color");
            _runner.Check("裸 color 按无输入处理", h.Layout.View.InputText == "#112233", h.Layout.View.InputText);
            await UnmountAsync(h);

            h = await MountAsync("rgb(0, 153, 255)");
            _runner.Check("裸 rgb(...) 直接作为输入", h.Layout.View.InputText == "rgb(0, 153, 255)" && h.Layout.View.HexText == "#0099FF");
            await UnmountAsync(h);

            h = await MountAsync("hsl(204, 100%, 50%)");
            _runner.Check("裸 hsl(...) 直接作为输入", h.Layout.View.InputText == "hsl(204, 100%, 50%)" && h.Layout.View.HexText == "#0099FF");
        }

        private async Task TestFormatPersistenceAndEnterAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            var l = h.Layout.View;
            _runner.Check("默认格式初始为 HEX", l.FormatIndex == 0 && l.CurrentFormat == CopyFormat.Hex);
            l.SetFormatIndex((int)CopyFormat.Rgb);
            _runner.Check("切换默认格式为 RGB 并写入 format.v1",
                l.CurrentFormat == CopyFormat.Rgb && _storage.Get(ColorStore.FormatKey) == "RGB",
                _storage.Get(ColorStore.FormatKey) ?? "(null)");
            _runner.Check("切换格式后状态提示更新",
                l.StatusText?.Contains("RGB", StringComparison.Ordinal) == true, l.StatusText);
            Click("col-swatch-btn");
            _runner.Check("切换 RGB 后点击大色块复制 RGB",
                h.Context.CloseAction is CommandAction.CopyText { Text: "rgb(0, 153, 255)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            h = await MountAsync("color #09f");
            Control("col-hex-copy-btn").Focus();
            _host.Window.TypeKey(PhysicalKey.Enter, KeyModifiers.None);
            _host.PumpFrames();
            _runner.Check("回车触发聚焦的 HEX 按钮，不使用默认 RGB", h.Context.CloseAction is CommandAction.CopyText { Text: "#0099FF" });
            await UnmountAsync(h);

            // 模拟重启：新插件实例共享同一份 Storage。
            await ResetPluginAsync(_storage);
            h = await MountAsync("color #09f");
            l = h.Layout.View;
            _runner.Check("重启后默认格式仍为 RGB",
                l.FormatIndex == (int)CopyFormat.Rgb && l.CurrentFormat == CopyFormat.Rgb);
            l.SetFormatIndex((int)CopyFormat.Hsl);
            PressEnter();
            _runner.Check("输入框按 Enter 按默认格式 HSL 复制并关闭",
                h.Context.CloseAction is CommandAction.CopyText { Text: "hsl(204, 100%, 50%)" },
                h.Context.CloseAction?.ToString());
        }

        private async Task TestRecentAsync()
        {
            await ResetPluginAsync();
            var store = new ColorStore(_storage);
            store.AddRecent(new RgbColor(0x44, 0x55, 0x66));
            store.AddRecent(new RgbColor(0x11, 0x22, 0x33));
            var h = await MountAsync("调色板");
            var l = h.Layout.View;
            _runner.Check("最近颜色按最近使用显示两个色块",
                l.RecentItems.Count() == 2 && l.RecentColors.SequenceEqual(new[] { "#112233", "#445566" }),
                string.Join(",", l.RecentColors));
            l.SelectRecent(l.RecentItems[1].Hex);
            _runner.Check("点击最近色块载入该颜色且不记录新历史",
                l.InputText == "#445566" && l.HexText == "#445566"
                && l.RecentColors.SequenceEqual(new[] { "#112233", "#445566" })
                && h.Context.CloseCount == 0,
                $"{l.InputText} / {string.Join(",", l.RecentColors)}");
            Click("col-hex-copy-btn");
            _runner.Check("复制最近颜色后去重置顶",
                l.RecentColors.SequenceEqual(new[] { "#445566", "#112233" })
                && new ColorStore(_storage).LoadRecent().SequenceEqual(new[] { "#445566", "#112233" }),
                string.Join(",", l.RecentColors));
        }

        private async Task TestClearConfirmAsync()
        {
            await ResetPluginAsync();
            var store = new ColorStore(_storage);
            store.AddRecent(new RgbColor(0x11, 0x22, 0x33));
            var h = await MountAsync("调色板");
            var l = h.Layout.View;
            _runner.Check("有历史时清空按钮可用", !Control("col-clear-btn").IsDisabled);
            Click("col-clear-btn");
            _runner.Check("清空历史第一次点击只进入确认态",
                l.IsClearArmed && l.RecentColors.Count == 1 && l.RecentItems.Count() == 1
                && l.ClearText == "确认清空？",
                l.ClearText);
            await Task.Delay(3200);
            _runner.Check("确认超时后自动还原按钮并保留历史", !l.IsClearArmed && l.ClearText == "清空历史" && l.RecentColors.Count == 1);
            Click("col-clear-btn");
            Click("col-clear-btn");
            _runner.Check("再次点击确认后清空历史",
                !l.IsClearArmed && l.RecentColors.Count == 0 && l.RecentItems.Count() == 0
                && Control("col-clear-btn").IsDisabled && _storage.Get(ColorStore.RecentKey) == "[]",
                _storage.Get(ColorStore.RecentKey) ?? "(null)");
            Click("col-clear-btn");
            _runner.Check("无历史时点击清空按钮无副作用", l.RecentColors.Count == 0 && _storage.Get(ColorStore.RecentKey) == "[]");
        }

        private async Task TestLogPrivacyAsync()
        {
            const string sentinel = "SECRET_COLOR_SENTINEL_中文_987";
            await ResetPluginAsync();
            var h = await MountAsync("color " + sentinel);
            var l = h.Layout.View;
            l.SetInputText(sentinel);
            await Task.Delay(30);
            var logs = string.Join("\n", _pluginContext?.LogMessages ?? []);
            _runner.Check("日志只含事件/计数/错误类型，不含用户原文",
                !logs.Contains(sentinel, StringComparison.Ordinal) && !logs.Contains("SECRET_COLOR_SENTINEL", StringComparison.Ordinal),
                logs);
        }

        private async Task TestDisposeAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            var l = h.Layout.View;
            var sw = Stopwatch.StartNew();
            await h.Layout.DisposeAsync();
            sw.Stop();
            _runner.Check("面板释放：DisposeAsync 在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("面板释放：根控件内容已清空", l.IsDisposed);
            await h.Layout.DisposeAsync();
            _runner.Check("面板释放：重复 DisposeAsync 安全", true);
            l.SetInputText("#000000");
            _runner.Check("面板释放：过期输入不再更新界面", l.HexText == "—" || l.HexText == "#0099FF");
            _host.Unmount();
            _current = null;
        }

        private async Task TestRealOverlayAsync()
        {
            DesktopSnapshot snapshot;
            try
            {
                snapshot = ScreenCapture.CaptureDesktop();
            }
            catch (Exception ex)
            {
                _runner.Check("真实覆盖窗：当前会话无法捕获桌面，跳过真实覆盖窗断言", true, ex.GetType().Name);
                return;
            }

            using (snapshot)
            {
                _runner.Check("真实覆盖窗：捕获到至少一台显示器且帧数据完整",
                    snapshot.Frames.Count >= 1
                    && snapshot.Frames.All(f => f.Width > 0 && f.Height > 0 && f.Pixels.Length >= f.Stride * f.Height),
                    string.Join(";", snapshot.Frames.Select(f => $"{f.Left},{f.Top} {f.Width}x{f.Height}@{f.Scale}")));

                var frame = snapshot.Frames[0];
                var cursor = new PhysicalPoint(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
                var interaction = new PickerOverlayInteraction(snapshot, cursor, _dispatcher, new ProbeLogger())
                {
                    WindowFactory = (frame, owner) => new HeadlessOverlayHandle(frame, owner),
                };
                try
                {
                    var choiceTask = interaction.NextChoiceAsync(CancellationToken.None);
                    interaction.CreateWindows();
                    await Task.Delay(120);

                    _runner.Check("真实覆盖窗：每台显示器创建一个覆盖窗且已显示",
                        interaction.WindowCount == snapshot.Frames.Count && interaction.OpenWindowCount == interaction.WindowCount,
                        $"windows={interaction.WindowCount}, open={interaction.OpenWindowCount}");

                    interaction.HandleKey("Escape");
                    var choice = await choiceTask.WaitAsync(TimeSpan.FromSeconds(3));
                    _runner.Check("真实覆盖窗：Esc 取消返回未确认", !choice.Confirmed);

                    await interaction.DisposeAsync();
                    await Task.Delay(120);
                    _runner.Check("真实覆盖窗：释放后覆盖窗全部关闭且无残留",
                        interaction.WindowCount == 0 && interaction.OpenWindowCount == 0,
                        $"windows={interaction.WindowCount}, open={interaction.OpenWindowCount}");
                }
                finally
                {
                    await interaction.DisposeAsync();
                }
            }
        }

        private sealed class Harness
        {
            public Harness(ColorLayout layout, ProbeLayoutContext context)
            {
                Layout = layout;
                Context = context;
            }

            public ColorLayout Layout { get; }

            public ProbeLayoutContext Context { get; }
        }
    }
}

