using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XTools.Contracts;
using Color;
using Color.Capture;
using Color.Services;
using Color.Views;

namespace ColorProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length >= 1 && args[0] == "--screenshot")
        {
            var output = args.Length >= 2 ? args[1] : Path.Combine(Path.GetTempPath(), "color-panel.png");
            var dark = args.Length < 3 || !string.Equals(args[2], "light", StringComparison.OrdinalIgnoreCase);
            var width = args.Length >= 4 && double.TryParse(args[3], CultureInfo.InvariantCulture, out var w) ? w : 800;
            var scale = args.Length >= 5 && double.TryParse(args[4], CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1.0;
            return UiTests.RunScreenshot(output, dark, width, scale);
        }

        if (args.Length >= 1 && args[0] == "--magnifier")
        {
            var output = args.Length >= 2 ? args[1] : Path.Combine(Path.GetTempPath(), "color-magnifier.png");
            return UiTests.RunMagnifierScreenshot(output);
        }

        var runner = new TestRunner();
        var workspace = FindWorkspaceRoot();

        runner.Section("清单与入口");
        ManifestTests.Run(runner, workspace);
        runner.Section("色值解析与格式化");
        CodecTests.Run(runner);
        runner.Section("历史与默认格式存储");
        StoreTests.Run(runner);
        runner.Section("桌面帧取样与放大镜几何");
        FrameTests.Run(runner);
        runner.Section("取色会话（模拟帧与剪贴板替身）");
        SessionTests.Run(runner).GetAwaiter().GetResult();
        runner.Section("测试宿主：安装 / 禁用 / 重载 / 回收");
        LifecycleTests.Run(runner, workspace);

        runner.Section("颜色面板交互（Avalonia）");
        UiTests.Run(runner, workspace);

        runner.PrintSummary();
        return runner.Failures.Count == 0 ? 0 : 1;
    }

    public static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Color"))
                && File.Exists(Path.Combine(dir.FullName, "Color", "plugin.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("找不到工作区根目录（Color/plugin.json）。");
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
        var pluginDir = Path.Combine(workspace, "Color");
        var manifestPath = Path.Combine(pluginDir, "plugin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        runner.Check("plugin.json 可反序列化且 schemaVersion=1", root.GetProperty("schemaVersion").GetInt32() == 1);
        runner.Check("contractVersion 与宿主当前版本一致",
            root.GetProperty("contractVersion").GetString() == ContractVersion.Current,
            $"manifest={root.GetProperty("contractVersion").GetString()}, host={ContractVersion.Current}");
        runner.Check("id=color", root.GetProperty("id").GetString() == "color");
        runner.Check("name=Color Picker", root.GetProperty("name").GetString() == "Color Picker");
        runner.Check("中文 name=取色器",
            root.GetProperty("locales").GetProperty("zh").GetProperty("name").GetString() == "取色器");
        runner.Check("插件 description 非空", !string.IsNullOrWhiteSpace(root.GetProperty("description").GetString()));
        runner.Check("version=0.1.0", root.GetProperty("version").GetString() == "0.1.0");
        runner.Check("entryAssembly=Color.dll",
            root.GetProperty("entryAssembly").GetString() == "Color.dll");
        runner.Check("entryType=Color.ColorPlugin",
            root.GetProperty("entryType").GetString() == "Color.ColorPlugin");
        runner.Check("icon.png 存在且非空",
            File.Exists(Path.Combine(pluginDir, root.GetProperty("icon").GetString() ?? string.Empty))
            && new FileInfo(Path.Combine(pluginDir, "icon.png")).Length > 0);
        runner.Check("README.md 存在且非空",
            File.Exists(Path.Combine(pluginDir, "README.md"))
            && new FileInfo(Path.Combine(pluginDir, "README.md")).Length > 0);
        runner.Check("中文 locales 补齐",
            root.TryGetProperty("locales", out var locales)
            && locales.TryGetProperty("zh", out var zh)
            && !string.IsNullOrWhiteSpace(zh.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(zh.GetProperty("description").GetString()));
        runner.Check("tags 不超过 5 个",
            !root.TryGetProperty("tags", out var tags) || tags.GetArrayLength() <= 5);

        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        runner.Check("命令数量为 2", commands.Count == 2);
        var manifestIds = commands.Select(c => c.GetProperty("id").GetString()!).ToArray();
        runner.Check("命令 id 为 pick 与 palette",
            manifestIds.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(new[] { "palette", "pick" }),
            string.Join(",", manifestIds));

        var pick = commands.Single(c => c.GetProperty("id").GetString() == "pick");
        var palette = commands.Single(c => c.GetProperty("id").GetString() == "palette");
        runner.Check("pick returnType=action", pick.GetProperty("returnType").GetString() == "action");
        runner.Check("palette returnType=ui", palette.GetProperty("returnType").GetString() == "ui");

        foreach (var command in new[] { pick, palette })
        {
            var id = command.GetProperty("id").GetString();
            runner.Check($"{id} 命令说明非空", !string.IsNullOrWhiteSpace(command.GetProperty("description").GetString()));
            runner.Check($"{id} 命令中文 locales 补齐",
                command.TryGetProperty("locales", out var cmdLocales)
                && cmdLocales.TryGetProperty("zh", out var cmdZh)
                && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("name").GetString())
                && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("description").GetString()));
            var match = command.GetProperty("match");
            var inputTypes = match.GetProperty("inputTypes").EnumerateArray().Select(x => x.GetString()).ToArray();
            runner.Check($"{id} inputTypes 仅 text", inputTypes.SequenceEqual(new[] { "text" }));
            var keywords = match.GetProperty("keywords").EnumerateArray().Select(x => x.GetString()).ToArray();
            runner.Check($"{id} 英文关键字不超过 5 个", keywords.Length <= 5);
            var zhKeywords = command.GetProperty("locales").GetProperty("zh").GetProperty("keywords")
                .EnumerateArray().Select(x => x.GetString()!).ToArray();
            runner.Check($"{id} 中文关键字不超过 5 个", zhKeywords.Length <= 5);
            if (id == "pick")
            {
                var required = new[] { "pick", "color picker", "eyedropper", "screen color", "hex" };
                runner.Check("pick 英文关键字完整", required.All(keywords.Contains), string.Join(",", keywords));
                runner.Check("pick 中文关键字包含取色/吸管/取色器",
                    new[] { "取色", "吸管", "取色器" }.All(zhKeywords.Contains));
            }
            else
            {
                var required = new[] { "palette", "color", "convert", "hex", "rgb" };
                runner.Check("palette 英文关键字完整", required.All(keywords.Contains), string.Join(",", keywords));
                runner.Check("palette 中文关键字包含调色板/颜色转换/色值",
                    new[] { "调色板", "颜色转换", "色值" }.All(zhKeywords.Contains));
            }
        }

        var pickMatch = pick.GetProperty("match");
        runner.Check("pick 未配置正则（仅靠关键字）",
            !pickMatch.TryGetProperty("regex", out var pickRegex) || string.IsNullOrEmpty(pickRegex.GetString()));


        // 入口类型、构造、初始化、GetHandlers 限时 5 秒。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var assembly = typeof(ColorPlugin).Assembly;
        var entryType = assembly.GetType("Color.ColorPlugin", throwOnError: false);
        runner.Check("入口类型存在且为 public 无参构造",
            entryType is { IsPublic: true }
            && entryType.GetConstructor(Type.EmptyTypes) is not null
            && typeof(IPlugin).IsAssignableFrom(entryType));
        var plugin = (IPlugin)Activator.CreateInstance(entryType!)!;
        var context = new ProbePluginContext("color", pluginDir);
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        sw.Stop();
        bool MatchesPalette(string text) => ((IInputMatcher)handlers["palette"]).CanMatch(LauncherInput.FromText(text));
        runner.Check("palette 内容匹配命中 color / 裸 HEX / rgb( / hsl(",
            MatchesPalette("color")
            && MatchesPalette("color #09f")
            && MatchesPalette("color rgb(0, 153, 255)")
            && MatchesPalette("palette #09f")
            && MatchesPalette("convert #09f")
            && MatchesPalette("hex #09f")
            && MatchesPalette("调色板 #09f")
            && MatchesPalette("颜色转换 #09f")
            && MatchesPalette("#09f")
            && MatchesPalette("#0099FF")
            && MatchesPalette("rgb(0,153,255)")
            && MatchesPalette("HSL(204,100%,50%)")
            && MatchesPalette("COLOR hsl(204,100%,50%)"));
        runner.Check("palette 内容匹配不命中 colorful / #abcd / #1234567 / 任意文本",
            !MatchesPalette("colorful")
            && !MatchesPalette("#abcd")
            && !MatchesPalette("#1234567")
            && !MatchesPalette("hello"));
        runner.Check("拒绝无效色值", !MatchesPalette("rgb(256,0,0)") && !MatchesPalette("hsl("));

        runner.Check("构造 + InitializeAsync + GetHandlers 在 5 秒内完成", sw.ElapsedMilliseconds < 5000,
            $"{sw.ElapsedMilliseconds} ms");

        var handlerKeys = handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var manifestSorted = manifestIds.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        runner.Check("命令键双向一致（清单 ⊆ 处理器 且 处理器 ⊆ 清单）",
            handlerKeys.SequenceEqual(manifestSorted),
            $"manifest=[{string.Join(",", manifestSorted)}], handlers=[{string.Join(",", handlerKeys)}]");
        runner.Check("pick 处理器实现 IActionCommandHandler",
            handlers.TryGetValue("pick", out var pickHandler) && pickHandler is IActionCommandHandler);
        runner.Check("palette 处理器实现 IUiCommandHandler",
            handlers.TryGetValue("palette", out var paletteHandler) && paletteHandler is IUiCommandHandler);
        runner.Check("处理器均实现 ICommandHandler", handlers.Values.All(h => h is ICommandHandler));
        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        runner.Check("插件 DisposeAsync 可完成", true);
    }
}

internal static class CodecTests
{
    private static void CheckParse(TestRunner runner, string input, string expectedHex, string? expectedRgb = null, string? expectedHsl = null)
    {
        var ok = ColorCodec.TryParse(input, out var color, out var error);
        var actualHex = ok ? color.Hex : "(error)";
        var actualRgb = ok ? color.RgbText : error ?? string.Empty;
        var actualHsl = ok ? color.HslText : string.Empty;
        var pass = ok && color.Hex == expectedHex
            && (expectedRgb is null || color.RgbText == expectedRgb)
            && (expectedHsl is null || color.HslText == expectedHsl);
        runner.Check($"解析 “{input}” → {expectedHex}", pass, $"hex={actualHex}, rgb={actualRgb}, hsl={actualHsl}, error={error}");
    }

    private static void CheckInvalid(TestRunner runner, string input, string? expectedPart = null)
    {
        var ok = ColorCodec.TryParse(input, out var color, out var error);
        var pass = !ok && !string.IsNullOrWhiteSpace(error)
            && (expectedPart is null || error.Contains(expectedPart, StringComparison.Ordinal));
        runner.Check($"拒绝 “{input}”", pass, ok ? $"意外解析为 {color.Hex}" : $"error={error}");
    }

    public static void Run(TestRunner runner)
    {
        // 第 05 节验收用例。
        CheckParse(runner, "#09f", "#0099FF", "rgb(0, 153, 255)", "hsl(204, 100%, 50%)");
        CheckParse(runner, "#0099FF", "#0099FF", "rgb(0, 153, 255)", "hsl(204, 100%, 50%)");
        CheckParse(runner, "#09F", "#0099FF");
        CheckParse(runner, "hsl(360,100%,50%)", "#FF0000", "rgb(255, 0, 0)", "hsl(0, 100%, 50%)");
        CheckParse(runner, "hsl(360, 100%, 50%)", "#FF0000", "rgb(255, 0, 0)", "hsl(0, 100%, 50%)");
        CheckParse(runner, "hsl(0, 0%, 50%)", "#808080", "rgb(128, 128, 128)", "hsl(0, 0%, 50.2%)");
        CheckParse(runner, "#000000", "#000000", "rgb(0, 0, 0)", "hsl(0, 0%, 0%)");
        CheckParse(runner, "#FFFFFF", "#FFFFFF", "rgb(255, 255, 255)", "hsl(0, 0%, 100%)");
        CheckParse(runner, "#808080", "#808080", "rgb(128, 128, 128)", "hsl(0, 0%, 50.2%)");
        CheckParse(runner, "hsl(0, 0%, 100%)", "#FFFFFF", "rgb(255, 255, 255)", "hsl(0, 0%, 100%)");
        CheckParse(runner, "hsl(120, 0%, 25%)", "#404040", "rgb(64, 64, 64)", "hsl(0, 0%, 25.1%)");
        CheckParse(runner, "HSL(204, 100%, 50%)", "#0099FF", "rgb(0, 153, 255)", "hsl(204, 100%, 50%)");
        CheckParse(runner, "RGB( 0 , 153 , 255 )", "#0099FF", "rgb(0, 153, 255)", "hsl(204, 100%, 50%)");
        CheckParse(runner, "  #09f  ", "#0099FF");
        CheckParse(runner, "hsl( 204 , 100% , 50% )", "#0099FF");
        CheckParse(runner, "hsl(204.5, 50.25%, 40.75%)", "#34719C", "rgb(52, 113, 156)", "hsl(204.81, 50%, 40.78%)");
        CheckParse(runner, "hsl(360.0, 100%, 50%)", "#FF0000");
        CheckParse(runner, "hsl(0, 100%, 0%)", "#000000", "rgb(0, 0, 0)", "hsl(0, 0%, 0%)");
        CheckParse(runner, "hsl(0, 100%, 100%)", "#FFFFFF", "rgb(255, 255, 255)", "hsl(0, 0%, 100%)");

        // 非法输入。
        CheckInvalid(runner, "#abcd");
        CheckInvalid(runner, "#12345");
        CheckInvalid(runner, "#1234567");
        CheckInvalid(runner, "#GGG");
        CheckInvalid(runner, "#12G456");
        CheckInvalid(runner, "#");
        CheckInvalid(runner, "rgb(-1, 0, 0)");
        CheckInvalid(runner, "rgb(256, 0, 0)");
        CheckInvalid(runner, "rgb(0, 300, 0)");
        CheckInvalid(runner, "rgb(0, 0, 999)");
        CheckInvalid(runner, "rgb(1.5, 0, 0)");
        CheckInvalid(runner, "rgb(0, 153)");
        CheckInvalid(runner, "rgb(0, 153, 255, 0)");
        CheckInvalid(runner, "rgb(0, 153, 255) extra");
        CheckInvalid(runner, "hsl(361, 100%, 50%)");
        CheckInvalid(runner, "hsl(-1, 100%, 50%)");
        CheckInvalid(runner, "hsl(0, 101%, 50%)");
        CheckInvalid(runner, "hsl(0, 100%, 101%)");
        CheckInvalid(runner, "hsl(0, -1%, 50%)");
        CheckInvalid(runner, "hsl(0, 100, 50%)");
        CheckInvalid(runner, "hsl(0, 100%, 50)");
        CheckInvalid(runner, "hsl(0, 100%, 50%, 1)");
        CheckInvalid(runner, "cmyk(0, 0, 0, 0)");
        CheckInvalid(runner, "hello");
        CheckInvalid(runner, "");
        CheckInvalid(runner, "   ");
        CheckInvalid(runner, "#09f00");

        // 无彩色 H 与 S 为 0 且无 NaN。
        var hslGray = ColorCodec.ToHsl(new RgbColor(90, 90, 90));
        runner.Check("灰色 ToHsl H=0、S=0、无 NaN",
            hslGray.H == 0 && hslGray.S == 0 && double.IsFinite(hslGray.H) && double.IsFinite(hslGray.S) && double.IsFinite(hslGray.L),
            $"h={hslGray.H}, s={hslGray.S}, l={hslGray.L}");
        var hslBlack = ColorCodec.ToHsl(new RgbColor(0, 0, 0));
        runner.Check("黑色 ToHsl 无 NaN", hslBlack == (0, 0, 0), hslBlack.ToString());
        var hslWhite = ColorCodec.ToHsl(new RgbColor(255, 255, 255));
        runner.Check("白色 ToHsl 无 NaN", hslWhite.H == 0 && hslWhite.S == 0 && hslWhite.L == 100, hslWhite.ToString());

        // 中点远离零舍入。
        runner.Check("HSL 50% 亮度转 byte 中点远离零 → 128",
            ColorCodec.FromHsl(0, 0, 50) == new RgbColor(128, 128, 128),
            ColorCodec.FromHsl(0, 0, 50).Hex);
        runner.Check("HSL 10% 亮度 25.5 → 26",
            ColorCodec.FromHsl(0, 0, 10) == new RgbColor(26, 26, 26),
            ColorCodec.FromHsl(0, 0, 10).Hex);

        // 标准 HSL 互转若干颜色。
        var pairs = new (RgbColor Rgb, string Hex, string Hsl)[]
        {
            (new RgbColor(255, 0, 0), "#FF0000", "hsl(0, 100%, 50%)"),
            (new RgbColor(0, 255, 0), "#00FF00", "hsl(120, 100%, 50%)"),
            (new RgbColor(0, 0, 255), "#0000FF", "hsl(240, 100%, 50%)"),
            (new RgbColor(255, 255, 0), "#FFFF00", "hsl(60, 100%, 50%)"),
            (new RgbColor(0, 255, 255), "#00FFFF", "hsl(180, 100%, 50%)"),
            (new RgbColor(255, 0, 255), "#FF00FF", "hsl(300, 100%, 50%)"),
            (new RgbColor(0, 153, 255), "#0099FF", "hsl(204, 100%, 50%)"),
        };
        foreach (var p in pairs)
        {
            runner.Check($"HSL 格式化 {p.Hex} → {p.Hsl}",
                p.Rgb.Hex == p.Hex && p.Rgb.HslText == p.Hsl,
                $"{p.Rgb.Hex} {p.Rgb.HslText}");
            var parsed = ColorCodec.TryParse(p.Hsl, out var back, out var err);
            runner.Check($"HSL 解析往返 {p.Hsl} → {p.Hex}", parsed && back == p.Rgb, err ?? back.Hex);
        }

        // 函数名大小写与空格。
        runner.Check("函数名大小写不敏感",
            ColorCodec.TryParse("rGb(1,2,3)", out var c1, out _) && c1 == new RgbColor(1, 2, 3)
            && ColorCodec.TryParse("HsL(120,100%,50%)", out var c2, out _) && c2 == new RgbColor(0, 255, 0));

        // 格式名解析与格式化。
        runner.Check("格式名解析 HEX/RGB/HSL",
            ColorCodec.TryParseFormat("HEX", out var f1) && f1 == CopyFormat.Hex
            && ColorCodec.TryParseFormat("rgb", out var f2) && f2 == CopyFormat.Rgb
            && ColorCodec.TryParseFormat(" Hsl ", out var f3) && f3 == CopyFormat.Hsl);
        runner.Check("未知格式名回退失败并给出 HEX",
            !ColorCodec.TryParseFormat("cmyk", out var f4) && f4 == CopyFormat.Hex);
        var sample = new RgbColor(0, 153, 255);
        runner.Check("Format 三种格式",
            ColorCodec.Format(sample, CopyFormat.Hex) == "#0099FF"
            && ColorCodec.Format(sample, CopyFormat.Rgb) == "rgb(0, 153, 255)"
            && ColorCodec.Format(sample, CopyFormat.Hsl) == "hsl(204, 100%, 50%)");

        // 区域文化下仍用小数点。
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var gray = new RgbColor(128, 128, 128);
            runner.Check("区域文化下 HSL 使用 InvariantCulture 小数点",
                gray.HslText == "hsl(0, 0%, 50.2%)" && gray.RgbText == "rgb(128, 128, 128)",
                $"{gray.HslText} / {gray.RgbText}");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}

internal static class StoreTests
{
    public static void Run(TestRunner runner)
    {
        var storage = new ProbeStorage();
        var log = new ProbeLogger();
        var store = new ColorStore(storage, log);
        runner.Check("首次默认格式为 HEX", store.LoadFormat() == CopyFormat.Hex);
        runner.Check("首次最近颜色为空", store.LoadRecent().Count == 0);

        store.SaveFormat(CopyFormat.Rgb);
        runner.Check("format.v1 保存 RGB", storage.Get(ColorStore.FormatKey) == "RGB", storage.Get(ColorStore.FormatKey) ?? "(null)");
        runner.Check("重启后默认格式仍为 RGB", new ColorStore(storage, log).LoadFormat() == CopyFormat.Rgb);

        storage.Set(ColorStore.FormatKey, "nonsense");
        runner.Check("损坏的默认格式回退 HEX", new ColorStore(storage, log).LoadFormat() == CopyFormat.Hex);
        storage.Set(ColorStore.FormatKey, null);
        runner.Check("缺失默认格式回退 HEX", new ColorStore(storage, log).LoadFormat() == CopyFormat.Hex);

        // 去重置顶与上限 20。
        storage.Set(ColorStore.RecentKey, null);
        var repeated = store.AddRecent(new RgbColor(0x12, 0x34, 0x56));
        repeated = store.AddRecent(new RgbColor(0x12, 0x34, 0x56));
        repeated = store.AddRecent(new RgbColor(0x12, 0x34, 0x56));
        runner.Check("重复复制相同颜色只保留一条", repeated.Count == 1 && repeated[0] == "#123456",
            string.Join(",", repeated));

        for (var i = 0; i < 21; i++)
        {
            store.AddRecent(new RgbColor((byte)i, 0, 0));
        }

        var recent = store.LoadRecent();
        runner.Check("连续 21 种颜色仅保留最近 20 个", recent.Count == 20, $"count={recent.Count}");
        runner.Check("最近颜色按最近使用排序，最旧被挤出",
            recent[0] == "#140000" && recent[19] == "#010000" && !recent.Contains("#000000") && !recent.Contains("#123456"),
            string.Join(",", recent));
        runner.Check("最近颜色均为大写 #RRGGBB 且无重复",
            recent.All(h => Regex.IsMatch(h, "^#[0-9A-F]{6}$"))
            && recent.Distinct(StringComparer.Ordinal).Count() == recent.Count);

        var raw = storage.Get(ColorStore.RecentKey) ?? string.Empty;
        runner.Check("recent.v1 为 JSON 数组", raw.StartsWith('[') && raw.EndsWith(']'), raw);
        using (var parsed = JsonDocument.Parse(raw))
        {
            runner.Check("recent.v1 JSON 数组长度 20",
                parsed.RootElement.ValueKind == JsonValueKind.Array && parsed.RootElement.GetArrayLength() == 20);
        }

        // 去重置顶。
        store.AddRecent(new RgbColor(0x05, 0, 0));
        var moved = store.LoadRecent();
        runner.Check("再次复制已有颜色去重置顶",
            moved.Count == 20 && moved[0] == "#050000" && moved.Count(h => h == "#050000") == 1,
            string.Join(",", moved.Take(3)));

        // 损坏历史回退。
        storage.Set(ColorStore.RecentKey, "not json");
        runner.Check("损坏的最近历史返回空且不影响格式", store.LoadRecent().Count == 0 && store.LoadFormat() == CopyFormat.Hex);
        storage.Set(ColorStore.RecentKey, "{}");
        runner.Check("非数组最近历史返回空", store.LoadRecent().Count == 0);
        storage.Set(ColorStore.RecentKey, "[\"#ff0000\",123,null,\"#abcd\",\"bad\",\"#00FF00\",\"#ff0000\"]");
        var sanitized = store.LoadRecent();
        runner.Check("历史中的损坏项被忽略并规范化去重",
            sanitized.SequenceEqual(new[] { "#FF0000", "#00FF00" }),
            string.Join(",", sanitized));
        runner.Check("损坏历史下仍可继续记录", store.AddRecent(new RgbColor(0, 0, 255)).SequenceEqual(new[] { "#0000FF", "#FF0000", "#00FF00" }));

        // 第 05 节：连取相同色再取 21 种，切 RGB 后重启。
        var storage2 = new ProbeStorage();
        var store2 = new ColorStore(storage2);
        store2.AddRecent(new RgbColor(0xAA, 0xBB, 0xCC));
        store2.AddRecent(new RgbColor(0xAA, 0xBB, 0xCC));
        for (var i = 0; i < 21; i++)
        {
            store2.AddRecent(new RgbColor(0, (byte)i, 0));
        }

        store2.SaveFormat(CopyFormat.Rgb);
        var restarted = new ColorStore(storage2);
        var afterRestart = restarted.LoadRecent();
        runner.Check("重启后：去重且仅存 20 色",
            afterRestart.Count == 20
            && afterRestart.Distinct().Count() == 20
            && afterRestart[0] == "#001400"
            && !afterRestart.Contains("#AABBCC")
            && !afterRestart.Contains("#000000"),
            string.Join(",", afterRestart.Take(3)));
        runner.Check("重启后：默认格式仍为 RGB", restarted.LoadFormat() == CopyFormat.Rgb);

        // 清空。
        var cleared = store2.ClearRecent();
        runner.Check("清空后历史为空", cleared.Count == 0 && new ColorStore(storage2).LoadRecent().Count == 0);
        runner.Check("清空不影响默认格式", new ColorStore(storage2).LoadFormat() == CopyFormat.Rgb);
    }
}

internal static class FrameTests
{
    public static void Run(TestRunner runner)
    {
        // 第 05 节：模拟左屏原点 (-1920,-100)，取 (-1919,-98) 命中局部 (1,2)，含 stride 填充，红蓝不颠倒。
        var color = new RgbColor(0x12, 0x34, 0x56);
        var frame = TestFrames.FrameWithPixel(-1920, -100, 1920, 1080, 1, 2, color, padding: 16);
        runner.Check("左屏负原点取样 (-1919,-98) 命中局部 (1,2) 且 R/B 不颠倒",
            frame.TrySample(-1919, -98, out var sampled) && sampled == color,
            sampled.ToString());
        runner.Check("stride 填充字节不参与取样",
            frame.Stride == (1920 * 4) + 16
            && frame.TrySample(-1920, -100, out var zero) && zero == new RgbColor(0, 0, 0));
        runner.Check("Alpha 通道被忽略", sampled == new RgbColor(0x12, 0x34, 0x56));
        runner.Check("显示器边界外不可取样",
            !frame.TrySample(-1921, -98, out _)
            && !frame.TrySample(0, -98, out _)
            && !frame.TrySample(-1919, -101, out _)
            && !frame.TrySample(-1919, 980, out _));
        runner.Check("左上角与右下角可取样",
            frame.TrySample(-1920, -100, out _) && frame.TrySample(-1, 979, out _));

        // 多显示器：按物理坐标选帧，空隙不可采样。
        var left = TestFrames.SolidFrame(-1920, -100, 1920, 1080, 0x10, 0x20, 0x30);
        var right = TestFrames.SolidFrame(0, 0, 1920, 1080, 0x40, 0x50, 0x60);
        using var snapshot = new DesktopSnapshot([left, right]);
        runner.Check("多屏：左屏取到左屏帧颜色",
            snapshot.TrySample(-1919, -98, out var leftColor, out var leftFrame)
            && leftColor == new RgbColor(0x10, 0x20, 0x30) && ReferenceEquals(leftFrame, left));
        runner.Check("多屏：右屏取到右屏帧颜色",
            snapshot.TrySample(0, 0, out var rightColor, out var rightFrame)
            && rightColor == new RgbColor(0x40, 0x50, 0x60) && ReferenceEquals(rightFrame, right));

        var gapped = new DesktopSnapshot(
        [
            TestFrames.SolidFrame(0, 0, 100, 100, 1, 2, 3),
            TestFrames.SolidFrame(200, 0, 100, 100, 4, 5, 6),
        ]);
        runner.Check("显示器之间的空隙不可采样", !gapped.TrySample(150, 50, out _));
        gapped.Dispose();
        runner.Check("Dispose 后快照不可采样", !gapped.TrySample(10, 10, out _) && gapped.IsDisposed);

        // 11 × 11 网格边缘缺失留空。
        var small = TestFrames.SolidFrame(0, 0, 10, 10, 9, 8, 7);
        runner.Check("网格中心格为采样点颜色",
            PickerGeometry.SampleCell(small, 5, 5, 0, 0) == new RgbColor(9, 8, 7));
        runner.Check("网格边缘缺失格留空",
            PickerGeometry.SampleCell(small, 0, 0, -1, 0) is null
            && PickerGeometry.SampleCell(small, 0, 0, 0, -1) is null
            && PickerGeometry.SampleCell(small, 0, 0, 5, 5) == new RgbColor(9, 8, 7)
            && PickerGeometry.SampleCell(small, 9, 9, 1, 1) is null);
        runner.Check("网格为 11 × 11", PickerGeometry.GridSize == 11 && PickerGeometry.GridRadius == 5);

        // 方向键步进：每次 1 个物理像素并夹在显示器边界内。
        var moved = PickerGeometry.MoveSample(frame, -1919, -98, 1, 0);
        runner.Check("方向键右移 1 物理像素", moved == new PhysicalPoint(-1918, -98), moved.ToString());
        moved = PickerGeometry.MoveSample(frame, -1919, -98, 0, -1);
        runner.Check("方向键上移 1 物理像素", moved == new PhysicalPoint(-1919, -99), moved.ToString());
        moved = PickerGeometry.MoveSample(frame, -1920, -100, -1, -1);
        runner.Check("方向键在左上边界夹紧", moved == new PhysicalPoint(-1920, -100), moved.ToString());
        moved = PickerGeometry.MoveSample(frame, -1, 979, 1, 1);
        runner.Check("方向键在右下边界夹紧", moved == new PhysicalPoint(-1, 979), moved.ToString());

        // 放大镜定位与翻转。
        var panelW = PickerGeometry.MagnifierWidth;
        var panelH = PickerGeometry.MagnifierHeight;
        runner.Check("放大镜尺寸固定为 194 × 234", Math.Abs(panelW - 194) < 0.01 && Math.Abs(panelH - 234) < 0.01,
            $"{panelW} × {panelH}");
        var normal = PickerGeometry.ComputeMagnifierPlacement(100, 100, panelW, panelH, 800, 600);
        runner.Check("默认位于光标右下",
            Math.Abs(normal.Left - 118) < 0.01 && Math.Abs(normal.Top - 118) < 0.01,
            normal.ToString());
        var flipped = PickerGeometry.ComputeMagnifierPlacement(750, 550, panelW, panelH, 800, 600);
        runner.Check("靠近右下边缘翻转到光标另一侧",
            Math.Abs(flipped.Left - (750 - PickerGeometry.PlacementGap - panelW)) < 0.01
            && Math.Abs(flipped.Top - (550 - PickerGeometry.PlacementGap - panelH)) < 0.01,
            flipped.ToString());
        var clamped = PickerGeometry.ComputeMagnifierPlacement(795, 595, panelW, panelH, 800, 600);
        runner.Check("翻转后仍夹在窗口内",
            clamped.Left >= PickerGeometry.EdgeMargin
            && clamped.Top >= PickerGeometry.EdgeMargin
            && clamped.Left + panelW <= 800 - PickerGeometry.EdgeMargin + 0.01
            && clamped.Top + panelH <= 600 - PickerGeometry.EdgeMargin + 0.01,
            clamped.ToString());
    }
}

internal static class SessionTests
{
    private static DesktopSnapshot SingleFrameSnapshot(RgbColor color) =>
        new([TestFrames.FrameWithPixel(-100, -50, 200, 150, 10, 20, color, padding: 8)]);

    private static PickerSession CreateSession(
        ProbePluginContext context,
        FakePickerPresenter presenter,
        Func<DesktopSnapshot> capture,
        Func<string>? topology = null,
        Func<PhysicalPoint>? cursor = null,
        int hideSettle = 10,
        int topologyPoll = 40)
    {
        var store = new ColorStore(context.Storage, context.Log);
        return new PickerSession(
            context,
            store,
            presenter,
            capture,
            topology ?? (() => "A"),
            cursor ?? (() => new PhysicalPoint(-90, -30)),
            hideSettle,
            topologyPoll);
    }

    private static CommandContext Command(ProbePluginContext context, CancellationToken token = default) => new()
    {
        Plugin = context,
        CommandId = "pick",
        CancellationToken = token,
        Dispatcher = context.Dispatcher,
    };

    public static async Task Run(TestRunner runner)
    {
        // 1. 确认成功：按默认格式写入纯文本、记录历史、关闭覆盖层、释放快照。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            var color = new RgbColor(0x00, 0x99, 0xFF);
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, color));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(color));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var action = await session.StartAsync(Command(context));
            sw.Stop();
            runner.Check("确认成功：ExecuteAsync 立即返回 Hide", action is CommandAction.Hide && sw.ElapsedMilliseconds < 200,
                $"{action} {sw.ElapsedMilliseconds}ms");
            runner.Check("确认成功：等待隐藏延时后抓屏并显示覆盖层",
                await TestWait.UntilAsync(() => presenter.ShowCount == 1 && !session.IsActive));
            runner.Check("确认成功：写入 HEX 纯文本", presenter.Interaction.WrittenTexts.SequenceEqual(new[] { "#0099FF" }),
                string.Join(",", presenter.Interaction.WrittenTexts));
            runner.Check("确认成功：记录最近颜色", new ColorStore(context.Storage).LoadRecent().SequenceEqual(new[] { "#0099FF" }));
            runner.Check("确认成功：覆盖层关闭且快照已释放",
                presenter.Interaction.Disposed && presenter.LastSnapshot is { IsDisposed: true });
            runner.Check("确认成功：光标传入覆盖层", presenter.LastCursor == new PhysicalPoint(-90, -30));
        }

        // 2. 按已保存的 RGB / HSL 格式复制。
        foreach (var (format, expected) in new[]
        {
            (CopyFormat.Rgb, "rgb(0, 153, 255)"),
            (CopyFormat.Hsl, "hsl(204, 100%, 50%)"),
        })
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            new ColorStore(context.Storage).SaveFormat(format);
            var presenter = new FakePickerPresenter();
            var color = new RgbColor(0, 153, 255);
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, color));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(color));
            await session.StartAsync(Command(context));
            runner.Check($"确认成功：默认格式 {format} 写入 {expected}",
                await TestWait.UntilAsync(() => presenter.Interaction.WrittenTexts.Count == 1 && !session.IsActive)
                && presenter.Interaction.WrittenTexts[0] == expected,
                string.Join(",", presenter.Interaction.WrittenTexts));
        }

        // 3. 剪贴板失败：显示重试提示、不记录历史；重试成功才记录。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            var color = new RgbColor(0xAB, 0xCD, 0xEF);
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, color));
            presenter.Interaction.EnqueueWrite((_, _) => Task.FromResult(false));
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, color));
            presenter.Interaction.EnqueueWrite((_, _) => Task.FromResult(true));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(color));
            await session.StartAsync(Command(context));
            runner.Check("剪贴板失败后重试成功：尝试两次、提示一次、仅成功时记录历史",
                await TestWait.UntilAsync(() => presenter.Interaction.WrittenTexts.Count == 1 && !session.IsActive)
                && presenter.Interaction.AttemptedTexts.Count == 2
                && presenter.Interaction.CopyFailedNotifications == 1
                && new ColorStore(context.Storage).LoadRecent().SequenceEqual(new[] { "#ABCDEF" }),
                $"attempts={presenter.Interaction.AttemptedTexts.Count}, failed={presenter.Interaction.CopyFailedNotifications}, history={string.Join(",", new ColorStore(context.Storage).LoadRecent())}");
            runner.Check("剪贴板失败重试后覆盖层最终关闭", presenter.Interaction.Disposed);
        }

        // 4. 剪贴板失败后取消：不记录历史。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            var color = new RgbColor(0x11, 0x22, 0x33);
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, color));
            presenter.Interaction.EnqueueWrite((_, _) => Task.FromResult(false));
            presenter.Interaction.EnqueueChoice(new PickerChoice(false, default));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(color));
            await session.StartAsync(Command(context));
            runner.Check("剪贴板失败后取消：提示一次、无历史、关闭覆盖层",
                await TestWait.UntilAsync(() => !session.IsActive)
                && presenter.Interaction.CopyFailedNotifications == 1
                && new ColorStore(context.Storage).LoadRecent().Count == 0
                && presenter.Interaction.Disposed);
        }

        // 5. 剪贴板抛异常按失败处理。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            presenter.Interaction.EnqueueChoice(new PickerChoice(true, new RgbColor(1, 2, 3)));
            presenter.Interaction.EnqueueWrite((_, _) => throw new InvalidOperationException("clipboard busy"));
            presenter.Interaction.EnqueueChoice(new PickerChoice(false, default));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(1, 2, 3)));
            await session.StartAsync(Command(context));
            runner.Check("剪贴板异常：转为可重试提示且无历史",
                await TestWait.UntilAsync(() => !session.IsActive)
                && presenter.Interaction.CopyFailedNotifications == 1
                && new ColorStore(context.Storage).LoadRecent().Count == 0);
            var logs = string.Join("\n", context.LogMessages);
            runner.Check("剪贴板异常日志只记错误类型，不含异常消息原文",
                logs.Contains("InvalidOperationException", StringComparison.Ordinal) && !logs.Contains("clipboard busy", StringComparison.Ordinal));
        }

        // 6. 取消（Esc / 右键）：不写剪贴板、不记录历史。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            presenter.Interaction.EnqueueChoice(new PickerChoice(false, default));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(9, 9, 9)));
            await session.StartAsync(Command(context));
            runner.Check("取消：无剪贴板写入、无历史、关闭覆盖层",
                await TestWait.UntilAsync(() => !session.IsActive)
                && presenter.Interaction.AttemptedTexts.Count == 0
                && new ColorStore(context.Storage).LoadRecent().Count == 0
                && presenter.Interaction.Disposed);
        }

        // 7. 连续触发：最多一个会话，重复触发只提示。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(1, 1, 1)), hideSettle: 60);
            var first = await session.StartAsync(Command(context));
            var second = await session.StartAsync(Command(context));
            var third = await session.StartAsync(Command(context));
            runner.Check("连续触发：首次 Hide，后续只返回提示",
                first is CommandAction.Hide
                && second is CommandAction.KeepOpen { Toast: { } t1 } && t1.Contains("正在取色")
                && third is CommandAction.KeepOpen,
                $"{first} / {second} / {third}");
            runner.Check("连续触发：只显示一个覆盖层", await TestWait.UntilAsync(() => presenter.ShowCount == 1));
            await Task.Delay(120);
            runner.Check("连续触发：仍只有一个会话与覆盖层", presenter.ShowCount == 1 && session.IsActive);
            await session.DisposeAsync();
            runner.Check("连续触发后释放：会话结束且覆盖层关闭",
                await TestWait.UntilAsync(() => !session.IsActive) && presenter.Interaction.Disposed);
        }

        // 8. 命令取消令牌在返回后取消不影响会话生命周期。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            presenter.Interaction.EnqueueChoice(new PickerChoice(false, default));
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(2, 2, 2)));
            using var cts = new CancellationTokenSource();
            var action = await session.StartAsync(Command(context, cts.Token));
            cts.Cancel();
            runner.Check("命令令牌取消后会话仍正常启动并取消收尾",
                action is CommandAction.Hide
                && await TestWait.UntilAsync(() => presenter.ShowCount == 1 && !session.IsActive)
                && presenter.Interaction.Disposed);
        }

        // 9. 抓屏失败：不显示覆盖层、释放会话、不记录历史、日志不含异常原文。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            var captureAttempts = 0;
            await using var session = CreateSession(context, presenter, () =>
            {
                if (Interlocked.Increment(ref captureAttempts) == 1)
                {
                    throw new InvalidOperationException("screen secret");
                }

                return SingleFrameSnapshot(new RgbColor(6, 6, 6));
            });
            var action = await session.StartAsync(Command(context));
            runner.Check("抓屏失败：仍返回 Hide 并统一释放会话",
                action is CommandAction.Hide && await TestWait.UntilAsync(() => !session.IsActive));
            runner.Check("抓屏失败：不显示覆盖层、无历史", presenter.ShowCount == 0 && new ColorStore(context.Storage).LoadRecent().Count == 0);
            var logs = string.Join("\n", context.LogMessages);
            runner.Check("抓屏失败：日志只含错误类型",
                logs.Contains("InvalidOperationException", StringComparison.Ordinal) && !logs.Contains("screen secret", StringComparison.Ordinal));
            var retry = await session.StartAsync(Command(context));
            runner.Check("抓屏失败后可重新开始取色", retry is CommandAction.Hide && await TestWait.UntilAsync(() => presenter.ShowCount == 1));
            await session.DisposeAsync();
        }

        // 10. 显示拓扑变化：结束会话并清理覆盖层。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            var topology = "A";
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(3, 3, 3)), topology: () => topology, topologyPoll: 30);
            await session.StartAsync(Command(context));
            runner.Check("拓扑变化前覆盖层已显示", await TestWait.UntilAsync(() => presenter.ShowCount == 1));
            topology = "B";
            runner.Check("显示拓扑变化后会话结束并关闭覆盖层",
                await TestWait.UntilAsync(() => !session.IsActive && presenter.Interaction.Disposed)
                && new ColorStore(context.Storage).LoadRecent().Count == 0);
        }

        // 11. 禁用 / 卸载时正在取色：取消并清理，不写入剪贴板。
        {
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var presenter = new FakePickerPresenter();
            await using var session = CreateSession(context, presenter, () => SingleFrameSnapshot(new RgbColor(4, 4, 4)));
            await session.StartAsync(Command(context));
            runner.Check("禁用前覆盖层已显示", await TestWait.UntilAsync(() => presenter.ShowCount == 1));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await session.DisposeAsync();
            sw.Stop();
            runner.Check("禁用时正在取色：3 秒内结束、关闭覆盖层、无剪贴板写入与历史",
                sw.ElapsedMilliseconds < 3000
                && !session.IsActive
                && presenter.Interaction.Disposed
                && presenter.Interaction.AttemptedTexts.Count == 0
                && new ColorStore(context.Storage).LoadRecent().Count == 0,
                $"{sw.ElapsedMilliseconds}ms, disposed={presenter.Interaction.Disposed}");
        }

        // 12. 覆盖层控制器：确认与取消互斥、失败重试复位、方向键精确步进、右键取消（不创建真实窗口）。
        {
            var frame = TestFrames.FrameWithPixel(-1920, -100, 100, 100, 1, 2, new RgbColor(0x12, 0x34, 0x56));
            var snapshot = new DesktopSnapshot([frame]);
            var context = new ProbePluginContext("color", AppContext.BaseDirectory);
            var interaction = new PickerOverlayInteraction(snapshot, new PhysicalPoint(-1919, -98), context.Dispatcher, context.Log);
            var choiceTask = interaction.NextChoiceAsync(CancellationToken.None);
            interaction.HandleKey(Avalonia.Input.Key.Enter);
            var first = await choiceTask;
            runner.Check("覆盖层确认：取到初始光标像素", first.Confirmed && first.Color == new RgbColor(0x12, 0x34, 0x56), first.ToString());
            var secondTask = interaction.NextChoiceAsync(CancellationToken.None);
            interaction.HandleKey(Avalonia.Input.Key.Enter);
            await Task.Delay(30);
            runner.Check("确认中再次确认 / 取消被忽略（互斥）", !secondTask.IsCompleted);
            await interaction.NotifyCopyFailedAsync(CancellationToken.None);
            runner.Check("失败提示后复位并允许再次确认", !secondTask.IsCompleted);
            interaction.HandleKey(Avalonia.Input.Key.Enter);
            var retry = await secondTask;
            runner.Check("重试确认得到同一像素", retry.Confirmed && retry.Color == new RgbColor(0x12, 0x34, 0x56));
            await interaction.DisposeAsync();
            snapshot.Dispose();

            // 方向键步进与右键取消。
            var frame2 = TestFrames.SolidFrame(-1920, -100, 100, 100, 0x33, 0x22, 0x11);
            // 在局部 (5,5) 放一个不同颜色，验证右移 1 像素精确命中。
            var pixels = frame2.Pixels;
            var stride = frame2.Stride;
            var target = (5 * stride) + (6 * 4);
            pixels[target] = 0xAA;
            pixels[target + 1] = 0xBB;
            pixels[target + 2] = 0xCC;
            pixels[target + 3] = 0xFF;
            var snapshot2 = new DesktopSnapshot([frame2]);
            var interaction2 = new PickerOverlayInteraction(snapshot2, new PhysicalPoint(-1915, -95), context.Dispatcher, context.Log);
            var moveTask = interaction2.NextChoiceAsync(CancellationToken.None);
            interaction2.HandleKey(Avalonia.Input.Key.Right);
            interaction2.HandleKey(Avalonia.Input.Key.Enter);
            var moved = await moveTask;
            runner.Check("方向键右移 1 物理像素命中相邻像素",
                moved.Confirmed && moved.Color == new RgbColor(0xCC, 0xBB, 0xAA), moved.ToString());
            await interaction2.NotifyCopyFailedAsync(CancellationToken.None);
            var cancelTask = interaction2.NextChoiceAsync(CancellationToken.None);
            interaction2.HandleKey(Avalonia.Input.Key.Escape);
            var canceled = await cancelTask;
            runner.Check("Esc 取消", !canceled.Confirmed);
            await interaction2.DisposeAsync();
            snapshot2.Dispose();

            var snapshot3 = new DesktopSnapshot([TestFrames.SolidFrame(-1920, -100, 100, 100, 1, 2, 3)]);
            var interaction3 = new PickerOverlayInteraction(snapshot3, new PhysicalPoint(-1919, -98), context.Dispatcher, context.Log);
            var rightTask = interaction3.NextChoiceAsync(CancellationToken.None);
            interaction3.HandlePointerPressed(snapshot3.Frames[0], 1, 2, rightButton: true, leftButton: false);
            var rightCanceled = await rightTask;
            runner.Check("右键取消", !rightCanceled.Confirmed);
            await interaction3.DisposeAsync();
            snapshot3.Dispose();
        }
    }
}

internal static class LifecycleTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var source = Path.Combine(workspace, "Color", "bin", "Release", "net11.0");
        if (!File.Exists(Path.Combine(source, "Color.dll")))
        {
            runner.Check("Release 输出存在", false, source);
            return;
        }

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
        host.InstallFromLocalFolderAsync().GetAwaiter().GetResult();
        if (cycle == 1)
        {
            runner.Check("测试宿主：从本地文件夹安装成功，插件 id=color", host.PluginId == "color");
            runner.Check("测试宿主：安装后命令列表为 [palette, pick]",
                host.CommandIds.SequenceEqual(new[] { "palette", "pick" }),
                string.Join(",", host.CommandIds));
            runner.Check("测试宿主：pick 为 IActionCommandHandler，palette 为 IUiCommandHandler",
                host.Handlers is not null
                && host.Handlers.TryGetValue("pick", out var pick) && pick is IActionCommandHandler
                && host.Handlers.TryGetValue("palette", out var palette) && palette is IUiCommandHandler);
        }
        else
        {
            runner.Check($"测试宿主：第 {cycle} 次重载后命令恢复",
                host.CommandIds.SequenceEqual(new[] { "palette", "pick" }));
        }

        return host.DisableAsync().GetAwaiter().GetResult();
    }

    private static bool WaitCollected(WeakReference weak)
    {
        for (var i = 0; i < 40 && weak.IsAlive; i++)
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
        _installDirectory = Path.Combine(Path.GetTempPath(), "color-probe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_installDirectory);
    }

    public string PluginId { get; private set; } = string.Empty;

    public IReadOnlyDictionary<string, ICommandHandler>? Handlers => _handlers;

    public IReadOnlyList<string> CommandIds =>
        _handlers is null ? Array.Empty<string>() : _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    public async Task InstallFromLocalFolderAsync()
    {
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
        _loadContext = new AssemblyLoadContext("ColorProbeInstall", isCollectible: true);
        var assembly = _loadContext.LoadFromAssemblyPath(entryPath);
        var type = assembly.GetType(_entryTypeName, throwOnError: true)!;
        _plugin = (IPlugin)Activator.CreateInstance(type)!;
        await _plugin.InitializeAsync(new ProbePluginContext(PluginId, _installDirectory), CancellationToken.None);
        _handlers = _plugin.GetHandlers();
        var keys = _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (!keys.SequenceEqual(manifestIds))
        {
            throw new InvalidOperationException("处理器键与清单命令 id 不一致。");
        }
    }

    public async Task<WeakReference> DisableAsync()
    {
        var plugin = _plugin ?? throw new InvalidOperationException("插件未安装。");
        var weak = new WeakReference(plugin.GetType().Assembly);
        _handlers = null;
        _plugin = null;
        await plugin.DisposeAsync();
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
