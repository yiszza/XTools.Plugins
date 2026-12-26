using System.Diagnostics;
using System.Text;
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
using Encode;
using Encode.Services;
using Encode.Views;

namespace EncodeProbe;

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

    public static int RunScreenshot(string outputPath, bool dark, double width = 920, double scale = 1.0)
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
                        // 与 OcrProbe --variants 相同的浅色预览方式：运行时切换主题后重新写入强调色。
                        app.RequestedThemeVariant = ThemeVariant.Light;
                        if (app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault() is { } fluent)
                        {
                            fluent.CustomAccentColor = Color.Parse("#0067C0");
                        }

                        await Task.Delay(250);
                    }

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var dispatcher = new ProbeDispatcher();
                    var pluginContext = new ProbePluginContext("encode", AppContext.BaseDirectory);
                    var layoutContext = new ProbeLayoutContext(pluginContext, dispatcher);
                    var plugin = new EncodePlugin();
                    await plugin.InitializeAsync(pluginContext, CancellationToken.None);
                    var handler = (IUiCommandHandler)plugin.GetHandlers()["convert"];
                    var layout = (EncodeLayout)handler.CreateLayout(layoutContext, LauncherInput.FromText("base64 中文"))!;

                    var palette = new EncodePalette(dark);
                    var window = new Window
                    {
                        Width = width,
                        Height = 460,
                        CanResize = false,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(40, 40),
                        Background = palette.Page,
                        Content = layout.Root,
                    };
                    window.Show();
                    await Task.Delay(3000);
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

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly ProbeDispatcher _dispatcher = new();
        private readonly ProbePluginContext _pluginContext;
        private EncodePlugin _plugin = null!;
        private IUiCommandHandler _handler = null!;
        private Window _window = null!;
        private Harness? _current;

        public UiSuite(TestRunner runner, string workspace)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Encode");
            _pluginContext = new ProbePluginContext("encode", _pluginDirectory);
        }

        public async Task RunAsync()
        {
            _plugin = new EncodePlugin();
            await _plugin.InitializeAsync(_pluginContext, CancellationToken.None);
            _handler = (IUiCommandHandler)_plugin.GetHandlers()["convert"];

            _window = new Window
            {
                Width = 920,
                Height = 460,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(40, 40),
                Background = new SolidColorBrush(Color.Parse("#202020")),
            };
            _window.Show();
            await Task.Delay(60);

            await TestInitialAndCopyAsync();
            await TestSwapAsync();
            await TestRoutingAsync();
            await TestHexCharsetsAsync();
            await TestUrlModesAsync();
            await TestUnicodeModeAsync();
            await TestWhitespaceRoundtripAsync();
            await TestDebounceAndRapidSwitchAsync();
            await TestMalformedAsync();
            await TestCharsetFailuresAsync();
            await TestNulAsync();
            await TestClearAsync();
            await TestManualAndLimitsAsync();
            await TestLogPrivacyAsync();
            await TestDisposeAsync();

            if (_current is not null)
            {
                await UnmountAsync(_current);
            }

            _window.Close();
            await _plugin.DisposeAsync();
        }

        private async Task<Harness> MountAsync(string inputText)
        {
            if (_current is not null)
            {
                await UnmountAsync(_current);
            }

            var context = new ProbeLayoutContext(_pluginContext, _dispatcher);
            var layout = (EncodeLayout?)_handler.CreateLayout(context, LauncherInput.FromText(inputText))
                ?? throw new InvalidOperationException("CreateLayout 返回 null。");
            _window.Content = layout.Root;
            var harness = new Harness(layout, context);
            _current = harness;
            await Task.Delay(25);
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

        private static async Task<bool> WaitForAsync(Func<bool> predicate, int timeoutMs = 4000)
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

        private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        private static void SetOptions(EncodeLayout layout, CodecMode mode, CodecDirection direction, CharsetKind charset)
        {
            layout.ModeBox.SelectedIndex = (int)mode;
            layout.DirectionBox.SelectedIndex = (int)direction;
            if (mode is CodecMode.Base64 or CodecMode.Hex)
            {
                layout.CharsetBox.SelectedIndex = (int)charset;
            }
        }

        private async Task TestInitialAndCopyAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout;
            _runner.Check("面板：SearchBoxPlaceholder 为空", l.SearchBoxPlaceholder is null);
            _runner.Check("路由：base64 中文 → Base64 编码并带入中文",
                l.CurrentMode == CodecMode.Base64 && l.CurrentDirection == CodecDirection.Encode && l.InputBox.Text == "中文");
            _runner.Check("面板：150ms 防抖后输出 5Lit5paH",
                await WaitForAsync(() => l.OutputBox.Text == "5Lit5paH"),
                $"output=“{l.OutputBox.Text}”, status=“{l.StatusText.Text}”");
            _runner.Check("面板：成功后可交换与复制", l.SwapButton.IsEnabled && l.CopyButton.IsEnabled && l.HasResult);
            _runner.Check("面板：底部显示字符数与字节数",
                (l.StatsText.Text ?? string.Empty).Contains("字符数 2") && (l.StatsText.Text ?? string.Empty).Contains("字节数 6"),
                l.StatsText.Text);
            _runner.Check("面板：输入可编辑、输出只读", !l.InputBox.IsReadOnly && l.OutputBox.IsReadOnly);
            _runner.Check("面板：成功状态提示", l.StatusText.Text == "转换完成", l.StatusText.Text);

            Click(l.CopyButton);
            _runner.Check("复制：context.Close(CopyText(结果))",
                h.Context.CloseAction is CommandAction.CopyText { Text: "5Lit5paH" },
                h.Context.CloseAction?.ToString());
        }

        private async Task TestSwapAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout;
            await WaitForAsync(() => l.OutputBox.Text == "5Lit5paH");
            Click(l.SwapButton);
            _runner.Check("交换并反向：立即作废旧结果",
                l.OutputBox.Text == string.Empty && !l.SwapButton.IsEnabled && !l.CopyButton.IsEnabled && !l.HasResult);
            _runner.Check("交换并反向：结果覆盖输入、方向反转、模式字符集保留",
                l.InputBox.Text == "5Lit5paH"
                && l.CurrentDirection == CodecDirection.Decode
                && l.DirectionBox.SelectedIndex == 1
                && l.CurrentMode == CodecMode.Base64
                && l.CurrentCharset == CharsetKind.Utf8);
            _runner.Check("交换并反向：还原中文",
                await WaitForAsync(() => l.OutputBox.Text == "中文"),
                $"output=“{l.OutputBox.Text}”, status=“{l.StatusText.Text}”");
        }

        private async Task TestRoutingAsync()
        {
            var cases = new (string Input, CodecMode Mode, CodecDirection Direction, string Carried, string? Expected, bool CharsetEnabled)[]
            {
                ("enc hello", CodecMode.Base64, CodecDirection.Encode, "hello", System.Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")), true),
                ("ENC hello", CodecMode.Base64, CodecDirection.Encode, "hello", System.Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")), true),
                ("enc  hello", CodecMode.Base64, CodecDirection.Encode, " hello", System.Convert.ToBase64String(Encoding.UTF8.GetBytes(" hello")), true),
                ("解码 5Lit5paH", CodecMode.Base64, CodecDirection.Decode, "5Lit5paH", "中文", true),
                ("解码", CodecMode.Base64, CodecDirection.Decode, string.Empty, null, true),
                ("编码转换 中文", CodecMode.Base64, CodecDirection.Encode, "中文", "5Lit5paH", true),
                ("base64", CodecMode.Base64, CodecDirection.Encode, string.Empty, null, true),
                ("encoder foo", CodecMode.Base64, CodecDirection.Encode, "encoder foo", System.Convert.ToBase64String(Encoding.UTF8.GetBytes("encoder foo")), true),
                ("enc 5Lit5paH", CodecMode.Base64, CodecDirection.Encode, "5Lit5paH", System.Convert.ToBase64String(Encoding.UTF8.GetBytes("5Lit5paH")), true),
                ("hex 中文", CodecMode.Hex, CodecDirection.Encode, "中文", "E4 B8 AD E6 96 87", true),
                ("hex A", CodecMode.Hex, CodecDirection.Encode, "A", "41", true),
                ("urlencode a+b c/中", CodecMode.Url, CodecDirection.Encode, "a+b c/中", "a%2Bb%20c%2F%E4%B8%AD", false),
                ("urldecode a+b%2520", CodecMode.Url, CodecDirection.Decode, "a+b%2520", "a+b%20", false),
                ("unicode A😀", CodecMode.Unicode, CodecDirection.Encode, "A😀", "\\u0041\\uD83D\\uDE00", false),
            };

            foreach (var c in cases)
            {
                var h = await MountAsync(c.Input);
                var l = h.Layout;
                var stateOk = l.CurrentMode == c.Mode
                    && l.CurrentDirection == c.Direction
                    && l.InputBox.Text == c.Carried
                    && l.CharsetBox.IsEnabled == c.CharsetEnabled;
                _runner.Check($"路由面板：{c.Input} 初始状态", stateOk,
                    $"mode={l.CurrentMode}, dir={l.CurrentDirection}, text=“{l.InputBox.Text}”, charsetEnabled={l.CharsetBox.IsEnabled}");

                if (c.Expected is not null)
                {
                    var produced = await WaitForAsync(() => l.OutputBox.Text == c.Expected);
                    _runner.Check($"路由面板：{c.Input} 输出 “{c.Expected}”", produced,
                        $"output=“{l.OutputBox.Text}”, status=“{l.StatusText.Text}”");
                }
                else
                {
                    await Task.Delay(220);
                    _runner.Check($"路由面板：{c.Input} 空输入无输出",
                        l.InputBox.Text == string.Empty && l.OutputBox.Text == string.Empty && !l.HasResult);
                }

                if (c.Input == "urldecode a+b%2520")
                {
                    await Task.Delay(400);
                    _runner.Check("URL 解码只解一层：等待后不会多解一次", l.OutputBox.Text == "a+b%20",
                        $"output=“{l.OutputBox.Text}”");
                }
            }
        }

        private async Task TestHexCharsetsAsync()
        {
            var h = await MountAsync("hex 中文");
            var l = h.Layout;
            _runner.Check("HEX UTF-8 中文", await WaitForAsync(() => l.OutputBox.Text == "E4 B8 AD E6 96 87"),
                l.OutputBox.Text);
            l.CharsetBox.SelectedIndex = (int)CharsetKind.Gbk;
            _runner.Check("切换字符集立即作废旧结果",
                l.OutputBox.Text == string.Empty && !l.SwapButton.IsEnabled && !l.CopyButton.IsEnabled);
            _runner.Check("HEX GBK 中文", await WaitForAsync(() => l.OutputBox.Text == "D6 D0 CE C4"), l.OutputBox.Text);
            l.CharsetBox.SelectedIndex = (int)CharsetKind.Gb18030;
            _runner.Check("HEX GB18030 中文", await WaitForAsync(() => l.OutputBox.Text == "D6 D0 CE C4"), l.OutputBox.Text);
            l.CharsetBox.SelectedIndex = (int)CharsetKind.Utf16Le;
            _runner.Check("HEX UTF-16LE 中文", await WaitForAsync(() => l.OutputBox.Text == "2D 4E 87 65"), l.OutputBox.Text);
            Click(l.SwapButton);
            _runner.Check("HEX GBK 之外往返：UTF-16LE 解码还原中文",
                await WaitForAsync(() => l.OutputBox.Text == "中文"), l.OutputBox.Text);

            // GBK 往返。
            h = await MountAsync("hex 中文");
            l = h.Layout;
            await WaitForAsync(() => l.OutputBox.Text == "E4 B8 AD E6 96 87");
            l.CharsetBox.SelectedIndex = (int)CharsetKind.Gbk;
            await WaitForAsync(() => l.OutputBox.Text == "D6 D0 CE C4");
            Click(l.SwapButton);
            _runner.Check("HEX GBK 交换解码还原中文",
                await WaitForAsync(() => l.OutputBox.Text == "中文"), l.OutputBox.Text);
        }

        private async Task TestUrlModesAsync()
        {
            var h = await MountAsync("urlencode a+b c/中");
            var l = h.Layout;
            _runner.Check("URL 编码 a+b c/中",
                await WaitForAsync(() => l.OutputBox.Text == "a%2Bb%20c%2F%E4%B8%AD"), l.OutputBox.Text);
            _runner.Check("URL 模式字符集选择禁用", !l.CharsetBox.IsEnabled);
            Click(l.SwapButton);
            _runner.Check("URL 编码交换后方向为解码且模式仍为 URL",
                l.CurrentMode == CodecMode.Url && l.CurrentDirection == CodecDirection.Decode
                && l.InputBox.Text == "a%2Bb%20c%2F%E4%B8%AD");
            _runner.Check("URL 解码往返还原 a+b c/中",
                await WaitForAsync(() => l.OutputBox.Text == "a+b c/中"), l.OutputBox.Text);

            // 切回 Base64 后字符集恢复可用。
            l.ModeBox.SelectedIndex = (int)CodecMode.Base64;
            _runner.Check("从 URL 切回 Base64 后字符集恢复可用", l.CharsetBox.IsEnabled);
        }

        private async Task TestUnicodeModeAsync()
        {
            var h = await MountAsync("unicode A😀");
            var l = h.Layout;
            _runner.Check("Unicode 编码 A😀",
                await WaitForAsync(() => l.OutputBox.Text == "\\u0041\\uD83D\\uDE00"), l.OutputBox.Text);
            _runner.Check("Unicode 模式字符集选择禁用", !l.CharsetBox.IsEnabled);
            Click(l.SwapButton);
            _runner.Check("Unicode 解码交换还原 A😀",
                await WaitForAsync(() => l.OutputBox.Text == "A😀"), l.OutputBox.Text);
            _runner.Check("Unicode 交换后方向为解码", l.CurrentDirection == CodecDirection.Decode);
        }

        private async Task TestWhitespaceRoundtripAsync()
        {
            const string original = "  前后空格\n第二行\r\n\t制表  ";
            var expected = System.Convert.ToBase64String(Encoding.UTF8.GetBytes(original));
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            l.InputBox.Text = original;
            _runner.Check("空白往返：编码保留首尾空格与换行",
                await WaitForAsync(() => l.OutputBox.Text == expected),
                $"output=“{l.OutputBox.Text}”");
            Click(l.SwapButton);
            _runner.Check("空白往返：交换后输入为编码结果",
                l.InputBox.Text == expected && l.CurrentDirection == CodecDirection.Decode);
            _runner.Check("空白往返：解码结果逐字符还原（不 Trim、不改换行）",
                await WaitForAsync(() => l.OutputBox.Text == original),
                $"output=“{ParserTests.Escape(l.OutputBox.Text ?? string.Empty)}”");
            _runner.Check("空白往返：面板输入未被改写", l.InputBox.Text == expected);
        }

        private async Task TestDebounceAndRapidSwitchAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            l.InputBox.Text = "中文";
            await Task.Delay(40);
            _runner.Check("150ms 防抖：40ms 时尚未输出",
                l.OutputBox.Text == string.Empty && !l.HasResult && l.StatusText.Text == "正在转换…",
                $"status=“{l.StatusText.Text}”");
            _runner.Check("150ms 防抖：随后输出结果",
                await WaitForAsync(() => l.OutputBox.Text == "5Lit5paH"), l.OutputBox.Text);

            l.InputBox.Text = "AB";
            _runner.Check("输入变化立即作废旧结果",
                l.OutputBox.Text == string.Empty && !l.SwapButton.IsEnabled && !l.CopyButton.IsEnabled && !l.HasResult);

            l.ModeBox.SelectedIndex = (int)CodecMode.Hex;
            l.ModeBox.SelectedIndex = (int)CodecMode.Url;
            l.ModeBox.SelectedIndex = (int)CodecMode.Unicode;
            _runner.Check("快速切到 Unicode：字符集选择禁用", !l.CharsetBox.IsEnabled);
            _runner.Check("快速切模式：最终输出对应 Unicode",
                await WaitForAsync(() => l.OutputBox.Text == "\\u0041\\u0042"),
                $"mode={l.CurrentMode}, output=“{l.OutputBox.Text}”");
            await Task.Delay(400);
            _runner.Check("快速切模式：无旧任务乱序覆盖",
                l.CurrentMode == CodecMode.Unicode && l.OutputBox.Text == "\\u0041\\u0042" && l.StatusText.Text == "转换完成");

            l.ModeBox.SelectedIndex = (int)CodecMode.Hex;
            _runner.Check("切回 HEX 后字符集选择恢复", l.CharsetBox.IsEnabled);
            _runner.Check("切回 HEX 后输出对应 HEX", await WaitForAsync(() => l.OutputBox.Text == "41 42"), l.OutputBox.Text);
        }

        private async Task TestMalformedAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            var cases = new (string Name, CodecMode Mode, CodecDirection Direction, CharsetKind Charset, string Input, string Expected)[]
            {
                ("Base64 解码 %%%", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "%%%", "不是有效的 Base64"),
                ("Base64 解码长度错误", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit5pa", "4 的倍数"),
                ("Base64 解码 URL-safe", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit5pa_", "URL-safe"),
                ("Base64 解码 UTF-16LE 奇数字节", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf16Le, "QQ==", "UTF-16LE"),
                ("HEX 解码奇数位", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "41 4", "奇数位"),
                ("HEX 解码 0x 前缀", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "0x41", "0x"),
                ("HEX 解码非十六进制", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "41 GG", "不是十六进制"),
                ("HEX 解码 UTF-8 FF", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "FF", "切换字符集"),
                ("HEX 解码 UTF-16LE 奇数字节", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf16Le, "41", "UTF-16LE"),
                ("URL 解码 %G1", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%G1", "% 后需要两位"),
                ("URL 解码 %%%", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%%%", "% 后需要两位"),
                ("URL 解码 %FF", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%FF", "UTF-8"),
                ("Unicode 解码孤立高代理", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\uD800", "高代理项"),
                ("Unicode 解码孤立低代理", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\uDC00", "低代理项"),
                ("Unicode 解码残缺转义", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\u12", "不完整"),
                ("Unicode 解码其他转义", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\n", "不支持"),
                ("GBK HEX 编码 emoji 失败", CodecMode.Hex, CodecDirection.Encode, CharsetKind.Gbk, "😀", "切换字符集"),
                ("GBK Base64 编码 emoji 失败", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Gbk, "😀", "切换字符集"),
            };

            foreach (var c in cases)
            {
                SetOptions(l, c.Mode, c.Direction, c.Charset);
                l.InputBox.Text = c.Input;
                var settled = await WaitForAsync(() => l.StatusText.Text != "正在转换…" && l.StatusText.Text != EncodeInputParser.DefaultHint);
                var ok = settled
                    && l.OutputBox.Text == string.Empty
                    && !l.HasResult
                    && !l.SwapButton.IsEnabled
                    && !l.CopyButton.IsEnabled
                    && l.InputBox.Text == c.Input
                    && (l.StatusText.Text ?? string.Empty).Contains(c.Expected, StringComparison.Ordinal);
                _runner.Check($"面板畸形输入：{c.Name}", ok,
                    $"status=“{l.StatusText.Text}”, output=“{l.OutputBox.Text}”, swap={l.SwapButton.IsEnabled}, copy={l.CopyButton.IsEnabled}");
            }

            // 错误后修正输入应恢复正常并可复制。
            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputBox.Text = "41 42";
            _runner.Check("畸形输入后恢复：HEX 解码 41 42 → AB",
                await WaitForAsync(() => l.OutputBox.Text == "AB" && l.HasResult && l.CopyButton.IsEnabled),
                $"output=“{l.OutputBox.Text}”, status=“{l.StatusText.Text}”");
        }

        private async Task TestCharsetFailuresAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            SetOptions(l, CodecMode.Hex, CodecDirection.Encode, CharsetKind.Gbk);
            l.InputBox.Text = "😀";
            await WaitForAsync(() => l.StatusText.Text != "正在转换…" && l.StatusText.Text != EncodeInputParser.DefaultHint);
            _runner.Check("GBK 编码 emoji：明确失败且原文不变",
                l.InputBox.Text == "😀"
                && l.OutputBox.Text == string.Empty
                && !l.HasResult
                && !l.SwapButton.IsEnabled
                && !l.CopyButton.IsEnabled
                && (l.StatusText.Text ?? string.Empty).Contains("GBK", StringComparison.Ordinal)
                && (l.StatusText.Text ?? string.Empty).Contains("切换字符集", StringComparison.Ordinal),
                $"status=“{l.StatusText.Text}”");

            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputBox.Text = "FF";
            await WaitForAsync(() => l.StatusText.Text != "正在转换…" && l.StatusText.Text != EncodeInputParser.DefaultHint);
            _runner.Check("UTF-8 解码 HEX FF：明确失败且无旧结果",
                l.InputBox.Text == "FF"
                && l.OutputBox.Text == string.Empty
                && !l.HasResult
                && !l.CopyButton.IsEnabled
                && (l.StatusText.Text ?? string.Empty).Contains("UTF-8", StringComparison.Ordinal)
                && (l.StatusText.Text ?? string.Empty).Contains("切换字符集", StringComparison.Ordinal),
                $"status=“{l.StatusText.Text}”");

            // 切换字符集后可恢复。
            l.InputBox.Text = "D6 D0";
            l.CharsetBox.SelectedIndex = (int)CharsetKind.Gbk;
            _runner.Check("切换 GBK 后解码 D6 D0 → 中",
                await WaitForAsync(() => l.OutputBox.Text == "中" && l.CopyButton.IsEnabled),
                $"output=“{l.OutputBox.Text}”, status=“{l.StatusText.Text}”");
        }

        private async Task TestNulAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputBox.Text = "00 41";
            _runner.Check("NUL：HEX 解码 00 41 成功",
                await WaitForAsync(() => l.HasResult && l.OutputBox.Text == "\0A"),
                $"outputLen={l.OutputBox.Text?.Length}, status=“{l.StatusText.Text}”");
            _runner.Check("NUL：禁用复制、保留交换并提示剪贴板截断",
                !l.CopyButton.IsEnabled
                && l.SwapButton.IsEnabled
                && (l.StatusText.Text ?? string.Empty).Contains("NUL", StringComparison.Ordinal)
                && (l.StatusText.Text ?? string.Empty).Contains("剪贴板", StringComparison.Ordinal),
                $"copy={l.CopyButton.IsEnabled}, swap={l.SwapButton.IsEnabled}, status=“{l.StatusText.Text}”");
            Click(l.CopyButton);
            _runner.Check("NUL：点击复制不会触发 Close", h.Context.CloseAction is null);

            SetOptions(l, CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputBox.Text = "AAAA";
            var nulOk = await WaitForAsync(() => l.HasResult && l.OutputBox.Text == "\0\0\0" && !l.CopyButton.IsEnabled && (l.StatusText.Text ?? string.Empty).Contains("NUL"));
            _runner.Check("NUL：Base64 解码 AAAA 同样禁用复制", nulOk,
                $"status=“{l.StatusText.Text}”, outputLen={l.OutputBox.Text?.Length}, outputBytes={BitConverter.ToString(Encoding.UTF8.GetBytes(l.OutputBox.Text ?? string.Empty))}");
        }

        private async Task TestClearAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout;
            await WaitForAsync(() => l.OutputBox.Text == "5Lit5paH");
            Click(l.ClearButton);
            _runner.Check("清空：输入输出清空、按钮禁用、计数归零、提示恢复",
                l.InputBox.Text == string.Empty
                && l.OutputBox.Text == string.Empty
                && !l.SwapButton.IsEnabled
                && !l.CopyButton.IsEnabled
                && l.StatsText.Text == "字符数 0 · 字节数 —"
                && l.StatusText.Text == EncodeInputParser.DefaultHint,
                $"stats=“{l.StatsText.Text}”, status=“{l.StatusText.Text}”");

            l.InputBox.Text = "abc";
            Click(l.ClearButton);
            await Task.Delay(350);
            _runner.Check("清空：取消待执行的防抖转换", l.InputBox.Text == string.Empty && l.OutputBox.Text == string.Empty && !l.HasResult);
        }

        private async Task TestManualAndLimitsAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            var big = new string('A', 70_000);
            l.InputBox.Text = big;
            await Task.Delay(350);
            _runner.Check("超过 64 KiB：不自动转换并提示手动执行",
                l.OutputBox.Text == string.Empty && !l.HasResult && (l.StatusText.Text ?? string.Empty).Contains("64 KiB", StringComparison.Ordinal),
                $"status=“{l.StatusText.Text}”");
            _runner.Check("超过 64 KiB：字符数已更新", (l.StatsText.Text ?? string.Empty).Contains("字符数 70000"), l.StatsText.Text);

            // Ctrl+Enter 走隧道事件冒泡到根布局的键盘处理器。
            var key = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                KeyModifiers = KeyModifiers.Control,
            };
            l.InputBox.RaiseEvent(key);
            _runner.Check("Ctrl+Enter 手动执行 70 KB 转换",
                await WaitForAsync(() => l.OutputBox.Text?.Length > 0, 6000),
                $"status=“{l.StatusText.Text}”");
            _runner.Check("手动执行结果正确",
                l.OutputBox.Text == System.Convert.ToBase64String(Encoding.UTF8.GetBytes(big)) && l.CopyButton.IsEnabled);

            // 每 3 个 ASCII 字符生成 4 个 Base64 字符，分别覆盖上限及超限一组。
            var exact = CodecLimits.MaxInputUtf8Bytes / 4 * 3;
            foreach (var length in new[] { exact + 1, exact })
            {
                var input = new string('A', length);
                l.InputBox.Text = input;
                l.InputBox.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Enter,
                    KeyModifiers = KeyModifiers.Control,
                });
                var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
                var ready = await WaitForAsync(() => l.HasResult, 10000);
                if (length > exact)
                {
                    _runner.Check("输出超过 1 MiB：禁用交换，仍可复制并提示原因",
                        ready && !l.SwapButton.IsEnabled && l.CopyButton.IsEnabled
                        && (l.StatusText.Text ?? string.Empty).Contains("1 MiB"));
                    Click(l.SwapButton);
                    _runner.Check("超限交换事件不会覆盖原文、结果或方向",
                        l.InputBox.Text == input && l.OutputBox.Text == expected
                        && l.DirectionBox.SelectedIndex == (int)CodecDirection.Encode);
                }
                else
                {
                    _runner.Check("输出恰好 1 MiB：恢复交换与复制",
                        ready && l.OutputBox.Text == expected && l.SwapButton.IsEnabled && l.CopyButton.IsEnabled);
                }
            }

            var over = new string('A', CodecLimits.MaxInputUtf8Bytes + 1);
            l.InputBox.Text = over;
            await Task.Delay(120);
            _runner.Check("超过 1 MiB：错误提示且无输出",
                l.OutputBox.Text == string.Empty
                && !l.HasResult
                && !l.CopyButton.IsEnabled
                && (l.StatusText.Text ?? string.Empty).Contains("1 MiB", StringComparison.Ordinal),
                $"status=“{l.StatusText.Text}”");
        }

        private async Task TestLogPrivacyAsync()
        {
            const string sentinel = "SECRET_SENTINEL_中文_123";
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            l.InputBox.Text = sentinel;
            await WaitForAsync(() => l.OutputBox.Text?.Length > 0);
            l.ModeBox.SelectedIndex = (int)CodecMode.Url;
            l.DirectionBox.SelectedIndex = (int)CodecDirection.Decode;
            l.InputBox.Text = "%FF" + sentinel;
            await WaitForAsync(() => l.StatusText.Text != "正在转换…" && l.StatusText.Text != "转换完成");
            var logs = string.Join("\n", _pluginContext.LogMessages);
            _runner.Check("日志只含事件/计数/错误类型，不含用户原文",
                !logs.Contains(sentinel, StringComparison.Ordinal) && !logs.Contains("SECRET_SENTINEL", StringComparison.Ordinal),
                logs);
        }

        private async Task TestDisposeAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout;
            l.InputBox.Text = "中文"; // 留下待执行的防抖任务
            var sw = Stopwatch.StartNew();
            await l.DisposeAsync();
            sw.Stop();
            _runner.Check("释放：DisposeAsync 在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("释放：根控件内容已清空", l.Root is Border { Child: null });
            await l.DisposeAsync();
            _runner.Check("释放：重复 DisposeAsync 安全", true);
            await Task.Delay(350);
            _runner.Check("释放：过期回调不再更新界面",
                l.InputBox.Text == string.Empty && l.OutputBox.Text == string.Empty);
            _window.Content = null;
            _current = null;
        }
    }

    private sealed class Harness
    {
        public Harness(EncodeLayout layout, ProbeLayoutContext context)
        {
            Layout = layout;
            Context = context;
        }

        public EncodeLayout Layout { get; }

        public ProbeLayoutContext Context { get; }
    }
}

internal sealed class ProbeDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();

    public ProbeLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher, string commandId = "convert")
    {
        Plugin = plugin;
        Dispatcher = dispatcher;
        CommandId = commandId;
    }

    public IPluginContext Plugin { get; }

    public string CommandId { get; }

    public CancellationToken CancellationToken => _cts.Token;

    public IUiDispatcher Dispatcher { get; }

    public CommandAction? CloseAction { get; private set; }

    public void Close(CommandAction action) => CloseAction = action;

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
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
