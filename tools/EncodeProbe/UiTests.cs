using System.Diagnostics;
using System.Text;
using XTools.Contracts;
using Encode;
using Encode.Services;
using Encode.Views;

namespace EncodeProbe;

internal static class UiTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var pump = new PumpDispatcher();
        var sync = new PumpSynchronizationContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(sync);
        try
        {
            using var host = new HeadlessEncodeHost(920, 460, dark: false, pump);
            var suite = new UiSuite(runner, workspace, pump, host);
            var task = suite.RunAsync();
            var deadline = Environment.TickCount64 + 60000;
            while (!task.IsCompleted && Environment.TickCount64 < deadline)
            {
                sync.RunPending();
                pump.Drain();
                host.Host.RunFrame();
                sync.RunPending();
                Thread.Sleep(3);
            }
            if (!task.IsCompleted)
                throw new TimeoutException("EncodeProbe UI suite timed out");
            sync.RunPending();
            task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            runner.Check("面板交互测试套件无未捕获异常", false, ex.ToString());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static int RunScreenshot(string outputPath, bool dark, double width = 920, double scale = 1.0)
    {
        try
        {
            var pump = new PumpDispatcher();
            var pluginContext = new ProbePluginContext("encode", AppContext.BaseDirectory);
            var layoutContext = new ProbeLayoutContext(pluginContext, pump);
            var plugin = new EncodePlugin();
            plugin.InitializeAsync(pluginContext, CancellationToken.None).GetAwaiter().GetResult();
            var handler = (IUiCommandHandler)plugin.GetHandlers()["convert"];
            var layout = (EncodeLayout)handler.CreateLayout(layoutContext, LauncherInput.FromText("base64 中文"))!;
            using var host = new HeadlessEncodeHost((int)Math.Round(width), 460, dark, pump, dark ? "#4CC2FF" : "#0067C0");
            host.MountLayout(layout);
            var end = Environment.TickCount64 + 700;
            while (Environment.TickCount64 < end)
            {
                pump.Drain();
                host.Host.RunFrame();
                Thread.Sleep(10);
            }
            host.PumpFrames();
            host.SaveScreenshot(outputPath);
            layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
            plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Console.WriteLine($"已保存面板截图 {Path.GetFullPath(outputPath)}（{(dark ? "dark" : "light")}）");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("截图失败：" + ex);
            return 1;
        }
    }

    private sealed class UiSuite
    {
        private readonly TestRunner _runner;
        private readonly string _pluginDirectory;
        private readonly PumpDispatcher _pump;
        private readonly HeadlessEncodeHost _host;
        private readonly ProbePluginContext _pluginContext;
        private EncodePlugin _plugin = null!;
        private IUiCommandHandler _handler = null!;
        private Harness? _current;

        public UiSuite(TestRunner runner, string workspace, PumpDispatcher pump, HeadlessEncodeHost host)
        {
            _runner = runner;
            _pluginDirectory = Path.Combine(workspace, "Encode");
            _pump = pump;
            _host = host;
            _pluginContext = new ProbePluginContext("encode", _pluginDirectory);
        }

        public async Task RunAsync()
        {
            _plugin = new EncodePlugin();
            await _plugin.InitializeAsync(_pluginContext, CancellationToken.None);
            _handler = (IUiCommandHandler)_plugin.GetHandlers()["convert"];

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

            if (_current is not null) await UnmountAsync(_current);
            await _plugin.DisposeAsync();
        }

        private async Task<Harness> MountAsync(string inputText)
        {
            if (_current is not null) await UnmountAsync(_current);
            var context = new ProbeLayoutContext(_pluginContext, _pump);
            var layout = (EncodeLayout?)_handler.CreateLayout(context, LauncherInput.FromText(inputText))
                ?? throw new InvalidOperationException("CreateLayout 返回 null。");
            _host.MountLayout(layout);
            await PumpAsync(30);
            var harness = new Harness(layout, context);
            _current = harness;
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

        private async Task PumpAsync(int milliseconds)
        {
            var end = Environment.TickCount64 + milliseconds;
            do
            {
                _pump.Drain();
                _host.PumpFrames();
                await Task.Delay(10);
            } while (Environment.TickCount64 < end);
            _pump.Drain();
            _host.PumpFrames();
        }

        private async Task<bool> WaitForAsync(Func<bool> predicate, int timeoutMs = 4000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                _pump.Drain();
                _host.PumpFrames();
                if (predicate()) return true;
                await Task.Delay(15);
            }
            _pump.Drain();
            _host.PumpFrames();
            return predicate();
        }

        private static void SetOptions(EncodeView view, CodecMode mode, CodecDirection direction, CharsetKind charset)
        {
            view.ModeIndex = (int)mode;
            view.DirectionIndex = (int)direction;
            if (mode is CodecMode.Base64 or CodecMode.Hex) view.CharsetIndex = (int)charset;
        }

        private async Task TestInitialAndCopyAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout.View;
            _runner.Check("面板：SearchBoxPlaceholder 为空", h.Layout.SearchBoxPlaceholder is null);
            _runner.Check("路由：base64 中文 → Base64 编码并带入中文",
                l.CurrentMode == CodecMode.Base64 && l.CurrentDirection == CodecDirection.Encode && l.InputText == "中文");
            _runner.Check("面板：150ms 防抖后输出 5Lit5paH",
                await WaitForAsync(() => l.OutputText == "5Lit5paH"),
                $"output=“{l.OutputText}”, status=“{l.StatusText}”");
            _runner.Check("面板：成功后可交换与复制", l.CanSwap && l.CanCopy && l.HasResult);
            _runner.Check("面板：底部显示字符数与字节数",
                (l.StatsText ?? string.Empty).Contains("字符数 2") && (l.StatsText ?? string.Empty).Contains("字节数 6"),
                l.StatsText);
            _runner.Check("面板：打开后聚焦输入框", _host.CodeInputs()[0].IsFocused);
            _runner.Check("面板：输入可编辑、输出只读", _host.CodeInputs() is [{ ReadOnly: false }, { ReadOnly: true }]);
            _runner.Check("面板：成功状态提示", l.StatusText == "转换完成", l.StatusText);

            _host.Click("enc-copy-btn");
            _runner.Check("复制：context.Close(CopyText(结果))",
                h.Context.CloseAction is CommandAction.CopyText { Text: "5Lit5paH" },
                h.Context.CloseAction?.ToString());
        }

        private async Task TestSwapAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout.View;
            await WaitForAsync(() => l.OutputText == "5Lit5paH");
            _host.Click("enc-swap-btn");
            _runner.Check("交换并反向：立即作废旧结果",
                l.OutputText == string.Empty && !l.CanSwap && !l.CanCopy && !l.HasResult);
            _runner.Check("交换并反向：结果覆盖输入、方向反转、模式字符集保留",
                l.InputText == "5Lit5paH"
                && l.CurrentDirection == CodecDirection.Decode
                && l.DirectionIndex == 1
                && l.CurrentMode == CodecMode.Base64
                && l.CurrentCharset == CharsetKind.Utf8);
            _runner.Check("交换并反向：还原中文",
                await WaitForAsync(() => l.OutputText == "中文"),
                $"output=“{l.OutputText}”, status=“{l.StatusText}”");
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
                var l = h.Layout.View;
                var stateOk = l.CurrentMode == c.Mode
                    && l.CurrentDirection == c.Direction
                    && l.InputText == c.Carried
                    && l.CharsetEnabled == c.CharsetEnabled;
                _runner.Check($"路由面板：{c.Input} 初始状态", stateOk,
                    $"mode={l.CurrentMode}, dir={l.CurrentDirection}, text=“{l.InputText}”, charsetEnabled={l.CharsetEnabled}");

                if (c.Expected is not null)
                {
                    var produced = await WaitForAsync(() => l.OutputText == c.Expected);
                    _runner.Check($"路由面板：{c.Input} 输出 “{c.Expected}”", produced,
                        $"output=“{l.OutputText}”, status=“{l.StatusText}”");
                }
                else
                {
                    await Task.Delay(220);
                    _runner.Check($"路由面板：{c.Input} 空输入无输出",
                        l.InputText == string.Empty && l.OutputText == string.Empty && !l.HasResult);
                }

                if (c.Input == "urldecode a+b%2520")
                {
                    await Task.Delay(400);
                    _runner.Check("URL 解码只解一层：等待后不会多解一次", l.OutputText == "a+b%20",
                        $"output=“{l.OutputText}”");
                }
            }
        }

        private async Task TestHexCharsetsAsync()
        {
            var h = await MountAsync("hex 中文");
            var l = h.Layout.View;
            _runner.Check("HEX UTF-8 中文", await WaitForAsync(() => l.OutputText == "E4 B8 AD E6 96 87"),
                l.OutputText);
            l.CharsetIndex = (int)CharsetKind.Gbk;
            _runner.Check("切换字符集立即作废旧结果",
                l.OutputText == string.Empty && !l.CanSwap && !l.CanCopy);
            _runner.Check("HEX GBK 中文", await WaitForAsync(() => l.OutputText == "D6 D0 CE C4"), l.OutputText);
            l.CharsetIndex = (int)CharsetKind.Gb18030;
            _runner.Check("HEX GB18030 中文", await WaitForAsync(() => l.OutputText == "D6 D0 CE C4"), l.OutputText);
            l.CharsetIndex = (int)CharsetKind.Utf16Le;
            _runner.Check("HEX UTF-16LE 中文", await WaitForAsync(() => l.OutputText == "2D 4E 87 65"), l.OutputText);
            _host.Click("enc-swap-btn");
            _runner.Check("HEX GBK 之外往返：UTF-16LE 解码还原中文",
                await WaitForAsync(() => l.OutputText == "中文"), l.OutputText);

            // GBK 往返。
            h = await MountAsync("hex 中文");
            l = h.Layout.View;
            await WaitForAsync(() => l.OutputText == "E4 B8 AD E6 96 87");
            l.CharsetIndex = (int)CharsetKind.Gbk;
            await WaitForAsync(() => l.OutputText == "D6 D0 CE C4");
            _host.Click("enc-swap-btn");
            _runner.Check("HEX GBK 交换解码还原中文",
                await WaitForAsync(() => l.OutputText == "中文"), l.OutputText);
        }

        private async Task TestUrlModesAsync()
        {
            var h = await MountAsync("urlencode a+b c/中");
            var l = h.Layout.View;
            _runner.Check("URL 编码 a+b c/中",
                await WaitForAsync(() => l.OutputText == "a%2Bb%20c%2F%E4%B8%AD"), l.OutputText);
            _runner.Check("URL 模式字符集选择禁用", !l.CharsetEnabled);
            _host.Click("enc-swap-btn");
            _runner.Check("URL 编码交换后方向为解码且模式仍为 URL",
                l.CurrentMode == CodecMode.Url && l.CurrentDirection == CodecDirection.Decode
                && l.InputText == "a%2Bb%20c%2F%E4%B8%AD");
            _runner.Check("URL 解码往返还原 a+b c/中",
                await WaitForAsync(() => l.OutputText == "a+b c/中"), l.OutputText);

            // 切回 Base64 后字符集恢复可用。
            l.ModeIndex = (int)CodecMode.Base64;
            _runner.Check("从 URL 切回 Base64 后字符集恢复可用", l.CharsetEnabled);
        }

        private async Task TestUnicodeModeAsync()
        {
            var h = await MountAsync("unicode A😀");
            var l = h.Layout.View;
            _runner.Check("Unicode 编码 A😀",
                await WaitForAsync(() => l.OutputText == "\\u0041\\uD83D\\uDE00"), l.OutputText);
            _runner.Check("Unicode 模式字符集选择禁用", !l.CharsetEnabled);
            _host.Click("enc-swap-btn");
            _runner.Check("Unicode 解码交换还原 A😀",
                await WaitForAsync(() => l.OutputText == "A😀"), l.OutputText);
            _runner.Check("Unicode 交换后方向为解码", l.CurrentDirection == CodecDirection.Decode);
        }

        private async Task TestWhitespaceRoundtripAsync()
        {
            const string original = "  前后空格\n第二行\r\n\t制表  ";
            var expected = System.Convert.ToBase64String(Encoding.UTF8.GetBytes(original));
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            l.InputText = original;
            _runner.Check("空白往返：编码保留首尾空格与换行",
                await WaitForAsync(() => l.OutputText == expected),
                $"output=“{l.OutputText}”");
            _host.Click("enc-swap-btn");
            _runner.Check("空白往返：交换后输入为编码结果",
                l.InputText == expected && l.CurrentDirection == CodecDirection.Decode);
            _runner.Check("空白往返：解码结果逐字符还原（不 Trim、不改换行）",
                await WaitForAsync(() => l.OutputText == original),
                $"output=“{ParserTests.Escape(l.OutputText ?? string.Empty)}”");
            _runner.Check("空白往返：面板输入未被改写", l.InputText == expected);
        }

        private async Task TestDebounceAndRapidSwitchAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            l.InputText = "中文";
            await Task.Delay(40);
            _runner.Check("150ms 防抖：40ms 时尚未输出",
                l.OutputText == string.Empty && !l.HasResult && l.StatusText == "正在转换…",
                $"status=“{l.StatusText}”");
            _runner.Check("150ms 防抖：随后输出结果",
                await WaitForAsync(() => l.OutputText == "5Lit5paH"), l.OutputText);

            l.InputText = "AB";
            _runner.Check("输入变化立即作废旧结果",
                l.OutputText == string.Empty && !l.CanSwap && !l.CanCopy && !l.HasResult);

            l.ModeIndex = (int)CodecMode.Hex;
            l.ModeIndex = (int)CodecMode.Url;
            l.ModeIndex = (int)CodecMode.Unicode;
            _runner.Check("快速切到 Unicode：字符集选择禁用", !l.CharsetEnabled);
            _runner.Check("快速切模式：最终输出对应 Unicode",
                await WaitForAsync(() => l.OutputText == "\\u0041\\u0042"),
                $"mode={l.CurrentMode}, output=“{l.OutputText}”");
            await Task.Delay(400);
            _runner.Check("快速切模式：无旧任务乱序覆盖",
                l.CurrentMode == CodecMode.Unicode && l.OutputText == "\\u0041\\u0042" && l.StatusText == "转换完成");

            l.ModeIndex = (int)CodecMode.Hex;
            _runner.Check("切回 HEX 后字符集选择恢复", l.CharsetEnabled);
            _runner.Check("切回 HEX 后输出对应 HEX", await WaitForAsync(() => l.OutputText == "41 42"), l.OutputText);
        }

        private async Task TestMalformedAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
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
                l.InputText = c.Input;
                var settled = await WaitForAsync(() => l.StatusText != "正在转换…" && l.StatusText != EncodeInputParser.DefaultHint);
                var ok = settled
                    && l.OutputText == string.Empty
                    && !l.HasResult
                    && !l.CanSwap
                    && !l.CanCopy
                    && l.InputText == c.Input
                    && (l.StatusText ?? string.Empty).Contains(c.Expected, StringComparison.Ordinal);
                _runner.Check($"面板畸形输入：{c.Name}", ok,
                    $"status=“{l.StatusText}”, output=“{l.OutputText}”, swap={l.CanSwap}, copy={l.CanCopy}");
            }

            // 错误后修正输入应恢复正常并可复制。
            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputText = "41 42";
            _runner.Check("畸形输入后恢复：HEX 解码 41 42 → AB",
                await WaitForAsync(() => l.OutputText == "AB" && l.HasResult && l.CanCopy),
                $"output=“{l.OutputText}”, status=“{l.StatusText}”");
        }

        private async Task TestCharsetFailuresAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            SetOptions(l, CodecMode.Hex, CodecDirection.Encode, CharsetKind.Gbk);
            l.InputText = "😀";
            await WaitForAsync(() => l.StatusText != "正在转换…" && l.StatusText != EncodeInputParser.DefaultHint);
            _runner.Check("GBK 编码 emoji：明确失败且原文不变",
                l.InputText == "😀"
                && l.OutputText == string.Empty
                && !l.HasResult
                && !l.CanSwap
                && !l.CanCopy
                && (l.StatusText ?? string.Empty).Contains("GBK", StringComparison.Ordinal)
                && (l.StatusText ?? string.Empty).Contains("切换字符集", StringComparison.Ordinal),
                $"status=“{l.StatusText}”");

            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputText = "FF";
            await WaitForAsync(() => l.StatusText != "正在转换…" && l.StatusText != EncodeInputParser.DefaultHint);
            _runner.Check("UTF-8 解码 HEX FF：明确失败且无旧结果",
                l.InputText == "FF"
                && l.OutputText == string.Empty
                && !l.HasResult
                && !l.CanCopy
                && (l.StatusText ?? string.Empty).Contains("UTF-8", StringComparison.Ordinal)
                && (l.StatusText ?? string.Empty).Contains("切换字符集", StringComparison.Ordinal),
                $"status=“{l.StatusText}”");

            // 切换字符集后可恢复。
            l.InputText = "D6 D0";
            l.CharsetIndex = (int)CharsetKind.Gbk;
            _runner.Check("切换 GBK 后解码 D6 D0 → 中",
                await WaitForAsync(() => l.OutputText == "中" && l.CanCopy),
                $"output=“{l.OutputText}”, status=“{l.StatusText}”");
        }

        private async Task TestNulAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            SetOptions(l, CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputText = "00 41";
            _runner.Check("NUL：HEX 解码 00 41 成功",
                await WaitForAsync(() => l.HasResult && l.OutputText == "\0A"),
                $"outputLen={l.OutputText?.Length}, status=“{l.StatusText}”");
            _runner.Check("NUL：禁用复制、保留交换并提示剪贴板截断",
                !l.CanCopy
                && l.CanSwap
                && (l.StatusText ?? string.Empty).Contains("NUL", StringComparison.Ordinal)
                && (l.StatusText ?? string.Empty).Contains("剪贴板", StringComparison.Ordinal),
                $"copy={l.CanCopy}, swap={l.CanSwap}, status=“{l.StatusText}”");
            _runner.Check("NUL：复制按钮禁用", _host.Button("enc-copy-btn").IsDisabled);
            _host.Click("enc-copy-btn");
            _runner.Check("NUL：点击复制不会触发 Close", h.Context.CloseAction is null);

            SetOptions(l, CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8);
            l.InputText = "AAAA";
            var nulOk = await WaitForAsync(() => l.HasResult && l.OutputText == "\0\0\0" && !l.CanCopy && (l.StatusText ?? string.Empty).Contains("NUL"));
            _runner.Check("NUL：Base64 解码 AAAA 同样禁用复制", nulOk,
                $"status=“{l.StatusText}”, outputLen={l.OutputText?.Length}, outputBytes={BitConverter.ToString(Encoding.UTF8.GetBytes(l.OutputText ?? string.Empty))}");
        }

        private async Task TestClearAsync()
        {
            var h = await MountAsync("base64 中文");
            var l = h.Layout.View;
            await WaitForAsync(() => l.OutputText == "5Lit5paH");
            _host.Click("enc-clear-btn");
            _runner.Check("清空后聚焦输入框并禁用清空按钮", _host.Button("enc-clear-btn").IsDisabled && _host.CodeInputs()[0].IsFocused);
            _runner.Check("清空：输入输出清空、按钮禁用、计数归零、提示恢复",
                l.InputText == string.Empty
                && l.OutputText == string.Empty
                && !l.CanSwap
                && !l.CanCopy
                && l.StatsText == "字符数 0 · 字节数 —"
                && l.StatusText == EncodeInputParser.DefaultHint,
                $"stats=“{l.StatsText}”, status=“{l.StatusText}”");

            l.InputText = "abc";
            _host.Click("enc-clear-btn");
            await Task.Delay(350);
            _runner.Check("清空：取消待执行的防抖转换", l.InputText == string.Empty && l.OutputText == string.Empty && !l.HasResult);
        }

        private async Task TestManualAndLimitsAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            var big = new string('A', 70_000);
            l.InputText = big;
            await Task.Delay(350);
            _runner.Check("超过 64 KiB：不自动转换并提示手动执行",
                l.OutputText == string.Empty && !l.HasResult && (l.StatusText ?? string.Empty).Contains("64 KiB", StringComparison.Ordinal),
                $"status=“{l.StatusText}”");
            _runner.Check("超过 64 KiB：字符数已更新", (l.StatsText ?? string.Empty).Contains("字符数 70000"), l.StatsText);

            // Ctrl+Enter 立即执行；键盘路径由 AwAUI 根节点 OnKeyDownCapture 接入同一个 ExecuteNow。
            l.ExecuteNow();
            _runner.Check("Ctrl+Enter 手动执行 70 KB 转换",
                await WaitForAsync(() => l.OutputText?.Length > 0, 6000),
                $"status=“{l.StatusText}”");
            _runner.Check("手动执行结果正确",
                l.OutputText == System.Convert.ToBase64String(Encoding.UTF8.GetBytes(big)) && l.CanCopy);

            // 每 3 个 ASCII 字符生成 4 个 Base64 字符，分别覆盖上限及超限一组。
            var exact = CodecLimits.MaxInputUtf8Bytes / 4 * 3;
            foreach (var length in new[] { exact + 1, exact })
            {
                var input = new string('A', length);
                l.InputText = input;
                l.ExecuteNow();
                var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
                var ready = await WaitForAsync(() => l.HasResult, 10000);
                if (length > exact)
                {
                    _runner.Check("输出超过 1 MiB：禁用交换，仍可复制并提示原因",
                        ready && !l.CanSwap && l.CanCopy
                        && (l.StatusText ?? string.Empty).Contains("1 MiB"));
                    _runner.Check("超限交换按钮禁用", _host.Button("enc-swap-btn").IsDisabled);
                    _host.Click("enc-swap-btn");
                    _runner.Check("超限交换事件不会覆盖原文、结果或方向",
                        l.InputText == input && l.OutputText == expected
                        && l.DirectionIndex == (int)CodecDirection.Encode);
                }
                else
                {
                    _runner.Check("输出恰好 1 MiB：恢复交换与复制",
                        ready && l.OutputText == expected && l.CanSwap && l.CanCopy);
                }
            }

            var over = new string('A', CodecLimits.MaxInputUtf8Bytes + 1);
            l.InputText = over;
            await Task.Delay(120);
            _runner.Check("超过 1 MiB：错误提示且无输出",
                l.OutputText == string.Empty
                && !l.HasResult
                && !l.CanCopy
                && (l.StatusText ?? string.Empty).Contains("1 MiB", StringComparison.Ordinal),
                $"status=“{l.StatusText}”");
        }

        private async Task TestLogPrivacyAsync()
        {
            const string sentinel = "SECRET_SENTINEL_中文_123";
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            l.InputText = sentinel;
            await WaitForAsync(() => l.OutputText?.Length > 0);
            l.ModeIndex = (int)CodecMode.Url;
            l.DirectionIndex = (int)CodecDirection.Decode;
            l.InputText = "%FF" + sentinel;
            await WaitForAsync(() => l.StatusText != "正在转换…" && l.StatusText != "转换完成");
            var logs = string.Join("\n", _pluginContext.LogMessages);
            _runner.Check("日志只含事件/计数/错误类型，不含用户原文",
                !logs.Contains(sentinel, StringComparison.Ordinal) && !logs.Contains("SECRET_SENTINEL", StringComparison.Ordinal),
                logs);
        }

        private async Task TestDisposeAsync()
        {
            var h = await MountAsync(string.Empty);
            var l = h.Layout.View;
            l.InputText = "中文"; // 留下待执行的防抖任务
            var sw = Stopwatch.StartNew();
            await h.Layout.DisposeAsync();
            sw.Stop();
            _runner.Check("释放：DisposeAsync 在 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
            _runner.Check("释放：插件节点状态已清空", h.Layout.Root is AwAUI.UI.Node && l.InputText == string.Empty && l.OutputText == string.Empty);
            await h.Layout.DisposeAsync();
            _runner.Check("释放：重复 DisposeAsync 安全", true);
            await Task.Delay(350);
            _runner.Check("释放：过期回调不再更新界面",
                l.InputText == string.Empty && l.OutputText == string.Empty);
            _host.Unmount();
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
