using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FluentAvalonia.Styling;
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

    public static int RunScreenshot(string outputPath, bool dark, double width = 800, double scale = 1.0)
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
                            fluent.CustomAccentColor = Avalonia.Media.Color.Parse("#0067C0");
                        }

                        await Task.Delay(250);
                    }

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var dispatcher = new ProbeDispatcher();
                    var pluginContext = new ProbePluginContext("color", AppContext.BaseDirectory, dispatcher);
                    var layoutContext = new ProbeLayoutContext(pluginContext, dispatcher);
                    var plugin = new ColorPlugin();
                    await plugin.InitializeAsync(pluginContext, CancellationToken.None);
                    var handler = (IUiCommandHandler)plugin.GetHandlers()["palette"];
                    var layout = (ColorLayout)handler.CreateLayout(layoutContext, LauncherInput.FromText("color #09f"))!;

                    var theme = new ColorTheme(dark);
                    var window = new Window
                    {
                        Width = width,
                        Height = 390,
                        CanResize = false,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(40, 40),
                        Background = theme.Page,
                        Content = layout.Root,
                    };
                    window.Show();
                    await Task.Delay(2500);
                    var pixelWidth = (int)Math.Ceiling(window.Bounds.Width * scale);
                    var pixelHeight = (int)Math.Ceiling(window.Bounds.Height * scale);
                    var dpi = 96.0 * scale;
                    using (var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(dpi, dpi)))
                    {
                        bitmap.Render(window);
                        using var stream = File.Create(outputPath);
                        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    }

                    Console.WriteLine($"已保存面板截图 {Path.GetFullPath(outputPath)}（{pixelWidth}×{pixelHeight}，{(dark ? "dark" : "light")}，缩放 {scale:0.##}）");
                    window.Content = null;
                    await layout.DisposeAsync();
                    await plugin.DisposeAsync();
                    window.Close();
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

    public static int RunMagnifierScreenshot(string outputPath)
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
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var width = 24;
                    var height = 24;
                    var stride = width * 4;
                    var pixels = new byte[stride * height];
                    var rng = new Random(2026);
                    for (var y = 0; y < height; y++)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            var index = (y * stride) + (x * 4);
                            if (x == 12 && y == 12)
                            {
                                pixels[index] = 0xFF;
                                pixels[index + 1] = 0x99;
                                pixels[index + 2] = 0x00;
                            }
                            else
                            {
                                pixels[index] = (byte)rng.Next(256);
                                pixels[index + 1] = (byte)rng.Next(256);
                                pixels[index + 2] = (byte)rng.Next(256);
                            }

                            pixels[index + 3] = 0xFF;
                        }
                    }

                    var frame = new DesktopFrame(new System.Drawing.Rectangle(0, 0, width, height), width, height, stride, pixels);
                    var magnifier = new PickerMagnifier
                    {
                        Width = PickerGeometry.MagnifierWidth,
                        Height = PickerGeometry.MagnifierHeight,
                    };
                    magnifier.Update(frame, 12, 12);
                    var window = new Window
                    {
                        Width = PickerGeometry.MagnifierWidth + 20,
                        Height = PickerGeometry.MagnifierHeight + 20,
                        CanResize = false,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(40, 40),
                        Background = new SolidColorBrush(Avalonia.Media.Color.Parse("#606060")),
                        Content = new Canvas { Children = { magnifier } },
                    };
                    Canvas.SetLeft(magnifier, 10);
                    Canvas.SetTop(magnifier, 10);
                    window.Show();
                    await Task.Delay(1200);
                    var pixelWidth = (int)Math.Ceiling(window.Bounds.Width);
                    var pixelHeight = (int)Math.Ceiling(window.Bounds.Height);
                    using (var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(96, 96)))
                    {
                        bitmap.Render(window);
                        using var stream = File.Create(outputPath);
                        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    }

                    Console.WriteLine($"已保存放大镜截图 {Path.GetFullPath(outputPath)}（{pixelWidth}×{pixelHeight}）");
                    magnifier.Release();
                    window.Content = null;
                    window.Close();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("放大镜截图失败：" + ex);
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

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly ProbeDispatcher _dispatcher = new();
        private ProbePluginContext? _pluginContext;
        private ProbeStorage _storage = null!;
        private ColorPlugin? _plugin;
        private IUiCommandHandler _handler = null!;
        private Window _window = null!;
        private Harness? _current;

        public UiSuite(TestRunner runner, string workspace)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Color");
        }

        public async Task RunAsync()
        {
            await ResetPluginAsync();

            _window = new Window
            {
                Width = 800,
                Height = 390,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(40, 40),
                Background = new SolidColorBrush(Avalonia.Media.Color.Parse("#202020")),
            };
            _window.Show();
            await Task.Delay(60);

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

            _window.Close();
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
            _window.Content = layout.Root;
            var harness = new Harness(layout, context);
            _current = harness;
            await Task.Delay(30);
            return harness;
        }

        private async Task UnmountAsync(Harness harness)
        {
            _window.Content = null;
            harness.Context.Cancel();
            await harness.Layout.DisposeAsync();
            _current = null;
            await Task.Delay(10);
        }

        private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        private static void PressEnter(Control control) =>
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

        private async Task TestInitialAndCopyAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            var l = h.Layout;
            _runner.Check("面板：SearchBoxPlaceholder 为空", l.SearchBoxPlaceholder is null);
            _runner.Check("面板：color #09f 带入输入 #09f", l.InputBox.Text == "#09f", l.InputBox.Text);
            _runner.Check("面板：HEX / RGB / HSL 显示正确",
                l.HexValue.Text == "#0099FF"
                && l.RgbValue.Text == "rgb(0, 153, 255)"
                && l.HslValue.Text == "hsl(204, 100%, 50%)",
                $"{l.HexValue.Text} | {l.RgbValue.Text} | {l.HslValue.Text}");
            _runner.Check("面板：有效色值时三个复制按钮与大色块可用",
                l.HexCopyButton.IsEnabled && l.RgbCopyButton.IsEnabled && l.HslCopyButton.IsEnabled && l.SwatchButton.IsEnabled);
            _runner.Check("面板：有效色值时状态提示默认格式 HEX",
                l.StatusText.Text?.Contains("HEX", StringComparison.Ordinal) == true, l.StatusText.Text);

            Click(l.HexCopyButton);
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
            Click(h.Layout.RgbCopyButton);
            _runner.Check("面板：RGB 复制按钮复制 rgb(0, 153, 255)",
                h.Context.CloseAction is CommandAction.CopyText { Text: "rgb(0, 153, 255)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            h = await MountAsync("color #09f");
            Click(h.Layout.HslCopyButton);
            _runner.Check("面板：HSL 复制按钮复制 hsl(204, 100%, 50%)",
                h.Context.CloseAction is CommandAction.CopyText { Text: "hsl(204, 100%, 50%)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            h = await MountAsync("color #09f");
            Click(h.Layout.SwatchButton);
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
            var l = h.Layout;
            _runner.Check("非法输入 #abcd：保留原文、禁用复制并显示原因",
                l.InputBox.Text == "#abcd"
                && !l.HasValidColor
                && !l.HexCopyButton.IsEnabled && !l.RgbCopyButton.IsEnabled && !l.HslCopyButton.IsEnabled
                && !l.SwatchButton.IsEnabled
                && l.HexValue.Text == "—" && l.RgbValue.Text == "—" && l.HslValue.Text == "—"
                && !string.IsNullOrWhiteSpace(l.StatusText.Text),
                $"text={l.InputBox.Text}, status={l.StatusText.Text}");
            Click(l.HexCopyButton);
            Click(l.SwatchButton);
            PressEnter(l.InputBox);
            _runner.Check("非法输入：复制入口不会触发 Close", h.Context.CloseCount == 0 && h.Context.CloseAction is null);

            l.InputBox.Text = "rgb(-1, 0, 0)";
            _runner.Check("非法输入 rgb(-1,0,0)：禁用复制并显示原因",
                !l.HasValidColor && !l.HexCopyButton.IsEnabled && l.StatusText.Text?.Contains("0–255", StringComparison.Ordinal) == true,
                l.StatusText.Text);
            l.InputBox.Text = "rgb(256, 0, 0)";
            _runner.Check("非法输入 rgb(256,0,0)：禁用复制并显示原因",
                !l.HasValidColor && !l.RgbCopyButton.IsEnabled && l.StatusText.Text?.Contains("255", StringComparison.Ordinal) == true,
                l.StatusText.Text);

            l.InputBox.Text = "#09f";
            _runner.Check("修改为合法 #09f 后恢复预览与复制",
                l.HasValidColor && l.HexCopyButton.IsEnabled && l.HexValue.Text == "#0099FF"
                && l.RgbValue.Text == "rgb(0, 153, 255)" && l.HslValue.Text == "hsl(204, 100%, 50%)");

            l.InputBox.Text = "hsl(360,100%,50%)";
            _runner.Check("hsl(360,100%,50%) 显示为红色",
                l.HasValidColor && l.HexValue.Text == "#FF0000" && l.RgbValue.Text == "rgb(255, 0, 0)"
                && l.HslValue.Text == "hsl(0, 100%, 50%)",
                $"{l.HexValue.Text} | {l.RgbValue.Text} | {l.HslValue.Text}");

            l.InputBox.Text = "hsl(0, 0%, 50%)";
            _runner.Check("灰色 HSL 显示 H=0、S=0 且无 NaN",
                l.HslValue.Text == "hsl(0, 0%, 50.2%)" && !l.HslValue.Text.Contains("NaN", StringComparison.Ordinal),
                l.HslValue.Text);
        }

        private async Task TestDefaultInputAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("调色板");
            _runner.Check("无输入且无历史：默认 #0099FF",
                h.Layout.InputBox.Text == "#0099FF" && h.Layout.HasValidColor && h.Layout.HexValue.Text == "#0099FF",
                h.Layout.InputBox.Text);
            await UnmountAsync(h);

            new ColorStore(_storage).AddRecent(new RgbColor(0x11, 0x22, 0x33));
            h = await MountAsync("颜色转换");
            _runner.Check("无输入但有历史：默认最近颜色 #112233",
                h.Layout.InputBox.Text == "#112233" && h.Layout.HexValue.Text == "#112233",
                h.Layout.InputBox.Text);
            await UnmountAsync(h);

            h = await MountAsync("色值");
            _runner.Check("命令词「色值」同样按无输入处理", h.Layout.InputBox.Text == "#112233", h.Layout.InputBox.Text);
            await UnmountAsync(h);

            h = await MountAsync("color");
            _runner.Check("裸 color 按无输入处理", h.Layout.InputBox.Text == "#112233", h.Layout.InputBox.Text);
            await UnmountAsync(h);

            h = await MountAsync("rgb(0, 153, 255)");
            _runner.Check("裸 rgb(...) 直接作为输入", h.Layout.InputBox.Text == "rgb(0, 153, 255)" && h.Layout.HexValue.Text == "#0099FF");
            await UnmountAsync(h);

            h = await MountAsync("hsl(204, 100%, 50%)");
            _runner.Check("裸 hsl(...) 直接作为输入", h.Layout.InputBox.Text == "hsl(204, 100%, 50%)" && h.Layout.HexValue.Text == "#0099FF");
        }

        private async Task TestFormatPersistenceAndEnterAsync()
        {
            await ResetPluginAsync();
            var h = await MountAsync("color #09f");
            var l = h.Layout;
            _runner.Check("默认格式初始为 HEX", l.FormatBox.SelectedIndex == 0 && l.CurrentFormat == CopyFormat.Hex);
            l.FormatBox.SelectedIndex = (int)CopyFormat.Rgb;
            _runner.Check("切换默认格式为 RGB 并写入 format.v1",
                l.CurrentFormat == CopyFormat.Rgb && _storage.Get(ColorStore.FormatKey) == "RGB",
                _storage.Get(ColorStore.FormatKey) ?? "(null)");
            _runner.Check("切换格式后状态提示更新",
                l.StatusText.Text?.Contains("RGB", StringComparison.Ordinal) == true, l.StatusText.Text);
            Click(l.SwatchButton);
            _runner.Check("切换 RGB 后点击大色块复制 RGB",
                h.Context.CloseAction is CommandAction.CopyText { Text: "rgb(0, 153, 255)" },
                h.Context.CloseAction?.ToString());
            await UnmountAsync(h);

            // 模拟重启：新插件实例共享同一份 Storage。
            await ResetPluginAsync(_storage);
            h = await MountAsync("color #09f");
            l = h.Layout;
            _runner.Check("重启后默认格式仍为 RGB",
                l.FormatBox.SelectedIndex == (int)CopyFormat.Rgb && l.CurrentFormat == CopyFormat.Rgb);
            l.FormatBox.SelectedIndex = (int)CopyFormat.Hsl;
            PressEnter(l.InputBox);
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
            var l = h.Layout;
            _runner.Check("最近颜色按最近使用显示两个色块",
                l.RecentPanel.Children.OfType<RecentColorButton>().Count() == 2 && l.RecentColors.SequenceEqual(new[] { "#112233", "#445566" }),
                string.Join(",", l.RecentColors));
            var second = l.RecentPanel.Children.OfType<RecentColorButton>().ElementAt(1).Button;
            Click(second);
            _runner.Check("点击最近色块载入该颜色且不记录新历史",
                l.InputBox.Text == "#445566" && l.HexValue.Text == "#445566"
                && l.RecentColors.SequenceEqual(new[] { "#112233", "#445566" })
                && h.Context.CloseCount == 0,
                $"{l.InputBox.Text} / {string.Join(",", l.RecentColors)}");
            Click(l.HexCopyButton);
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
            var l = h.Layout;
            _runner.Check("有历史时清空按钮可用", l.ClearButton.IsEnabled);
            Click(l.ClearButton);
            _runner.Check("清空历史第一次点击只进入确认态",
                l.IsClearArmed && l.RecentColors.Count == 1 && l.RecentPanel.Children.OfType<RecentColorButton>().Count() == 1
                && l.ClearButton.Content is TextBlock { Text: "确认清空？" },
                l.ClearButton.Content is TextBlock tb ? tb.Text : l.ClearButton.Content?.ToString());
            Click(l.ClearButton);
            _runner.Check("再次点击确认后清空历史",
                !l.IsClearArmed && l.RecentColors.Count == 0 && l.RecentPanel.Children.OfType<RecentColorButton>().Count() == 0
                && !l.ClearButton.IsEnabled && _storage.Get(ColorStore.RecentKey) == "[]",
                _storage.Get(ColorStore.RecentKey) ?? "(null)");
            Click(l.ClearButton);
            _runner.Check("无历史时点击清空按钮无副作用", l.RecentColors.Count == 0 && _storage.Get(ColorStore.RecentKey) == "[]");
        }

        private async Task TestLogPrivacyAsync()
        {
            const string sentinel = "SECRET_COLOR_SENTINEL_中文_987";
            await ResetPluginAsync();
            var h = await MountAsync("color " + sentinel);
            var l = h.Layout;
            l.InputBox.Text = sentinel;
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
            var l = h.Layout;
            var sw = Stopwatch.StartNew();
            await l.DisposeAsync();
            sw.Stop();
            _runner.Check("面板释放：DisposeAsync 在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("面板释放：根控件内容已清空", l.Root is Border { Child: null });
            await l.DisposeAsync();
            _runner.Check("面板释放：重复 DisposeAsync 安全", true);
            l.InputBox.Text = "#000000";
            _runner.Check("面板释放：过期输入不再更新界面", l.HexValue.Text == "—" || l.HexValue.Text == "#0099FF");
            _window.Content = null;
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
                var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                var baseline = desktop?.Windows.Count ?? 0;
                var interaction = new PickerOverlayInteraction(snapshot, cursor, _dispatcher, new ProbeLogger());
                try
                {
                    var choiceTask = interaction.NextChoiceAsync(CancellationToken.None);
                    interaction.CreateWindows();
                    await Task.Delay(120);

                    var afterShow = desktop?.Windows.Count ?? 0;
                    _runner.Check("真实覆盖窗：每台显示器创建一个覆盖窗且已显示",
                        interaction.WindowCount == snapshot.Frames.Count && afterShow >= baseline + snapshot.Frames.Count,
                        $"windows={interaction.WindowCount} frames={snapshot.Frames.Count} desktop={afterShow} baseline={baseline}");

                    interaction.HandleKey(Key.Escape);
                    var choice = await choiceTask.WaitAsync(TimeSpan.FromSeconds(3));
                    _runner.Check("真实覆盖窗：Esc 取消返回未确认", !choice.Confirmed);

                    await interaction.DisposeAsync();
                    await Task.Delay(120);
                    var afterClose = desktop?.Windows.Count ?? 0;
                    _runner.Check("真实覆盖窗：释放后覆盖窗全部关闭且无残留",
                        interaction.WindowCount == 0 && afterClose <= baseline,
                        $"windows={interaction.WindowCount} desktop={afterClose} baseline={baseline}");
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

internal sealed class ProbeApp : Application
{
    public override void Initialize()
    {
        var fluent = new FluentAvaloniaTheme
        {
            PreferSystemTheme = false,
            PreferUserAccentColor = false,
            CustomAccentColor = Avalonia.Media.Color.Parse("#0067C0"),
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
        ["XFPageBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(page)),
        ["XFCardBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(card)),
        ["XFCardBorderBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(cardBorder)),
        ["XFCardDividerBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(divider)),
        ["XFTextSecondaryBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(secondary)),
        ["XFTextTertiaryBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(tertiary)),
        ["XFSubtleFillBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(subtle)),
        ["XFWellBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(well)),
        ["XFWellBorderBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(wellBorder)),
        ["XToolsPrimaryTextBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(primary)),
        ["XToolsAccentBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(accent)),
        ["XToolsAccentSoftBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(accentSoft)),
        ["XToolsAccentTextBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(accentText)),
        ["XToolsWarningBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(warning)),
        ["XToolsSuccessBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(success)),
        ["XToolsDangerBrush"] = new SolidColorBrush(Avalonia.Media.Color.Parse(danger)),
    };
}
