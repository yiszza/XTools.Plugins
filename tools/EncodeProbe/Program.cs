using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using XTools.Contracts;
using Encode;
using Encode.Services;

namespace EncodeProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length >= 1 && args[0] == "--screenshot")
        {
            var output = args.Length >= 2 ? args[1] : Path.Combine(Path.GetTempPath(), "encode-panel.png");
            var dark = args.Length < 3 || !string.Equals(args[2], "light", StringComparison.OrdinalIgnoreCase);
            var width = args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : 920;
            var scale = args.Length >= 5 && double.TryParse(args[4], System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1.0;
            return UiTests.RunScreenshot(output, dark, width, scale);
        }

        var runner = new TestRunner();
        var workspace = FindWorkspaceRoot();
        runner.Section("清单与入口");
        ManifestTests.Run(runner, workspace);
        runner.Section("首词解析");
        ParserTests.Run(runner);
        runner.Section("转换服务（参数化）");
        CodecTests.Run(runner);
        runner.Section("测试宿主：安装 / 禁用 / 重载 / 回收");
        LifecycleTests.Run(runner, workspace);

        runner.Section("面板交互（AwAUI Headless）");
        UiTests.Run(runner, workspace);

        runner.PrintSummary();
        return runner.Failures.Count == 0 ? 0 : 1;
    }

    public static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Encode"))
                && File.Exists(Path.Combine(dir.FullName, "Encode", "plugin.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("找不到工作区根目录（Encode/plugin.json）。");
    }
}

internal sealed class TestRunner
{
    private readonly List<string> _failures = new();
    private int _passed;

    public IReadOnlyList<string> Failures => _failures;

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
        var pluginDir = Path.Combine(workspace, "Encode");
        var manifestPath = Path.Combine(pluginDir, "plugin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        runner.Check("plugin.json 可反序列化且 schemaVersion=1", root.GetProperty("schemaVersion").GetInt32() == 1);
        runner.Check("contractVersion 主版本与宿主一致",
            root.GetProperty("contractVersion").GetString() == ContractVersion.Current,
            $"manifest={root.GetProperty("contractVersion").GetString()}, host={ContractVersion.Current}");
        runner.Check("id=encode", root.GetProperty("id").GetString() == "encode");
        runner.Check("entryAssembly 与输出程序集一致",
            root.GetProperty("entryAssembly").GetString() == "Encode.dll");
        runner.Check("entryType 正确",
            root.GetProperty("entryType").GetString() == "Encode.EncodePlugin");
        runner.Check("version=0.2.0", root.GetProperty("version").GetString() == "0.2.0");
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
        runner.Check("tags 不超过 5 个", !root.TryGetProperty("tags", out var tags) || tags.GetArrayLength() <= 5);

        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        runner.Check("命令数量为 1", commands.Count == 1);
        var command = commands[0];
        var manifestIds = commands.Select(c => c.GetProperty("id").GetString()!).ToArray();
        runner.Check("命令 id=convert", manifestIds.SequenceEqual(new[] { "convert" }));
        runner.Check("命令 returnType=ui", command.GetProperty("returnType").GetString() == "ui");
        runner.Check("命令说明非空", !string.IsNullOrWhiteSpace(command.GetProperty("description").GetString()));
        runner.Check("命令中文 locales 补齐",
            command.TryGetProperty("locales", out var cmdLocales)
            && cmdLocales.TryGetProperty("zh", out var cmdZh)
            && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("name").GetString())
            && !string.IsNullOrWhiteSpace(cmdZh.GetProperty("description").GetString()));

        var match = command.GetProperty("match");
        var inputTypes = match.GetProperty("inputTypes").EnumerateArray().Select(x => x.GetString()).ToArray();
        runner.Check("inputTypes 仅 text", inputTypes.SequenceEqual(new[] { "text" }));
        var keywords = match.GetProperty("keywords").EnumerateArray().Select(x => x.GetString()).ToArray();
        var requiredKeywords = new[] { "encode", "decode", "base64", "urlencode", "hex" };
        runner.Check("英文关键字完整", requiredKeywords.All(keywords.Contains),
            string.Join(",", keywords));
        runner.Check("英文关键字不超过 5 个", keywords.Length <= 5);
        var zhKeywords = command.GetProperty("locales").GetProperty("zh").GetProperty("keywords")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        runner.Check("中文关键词完整",
            new[] { "编码转换", "解码", "url解码", "url编码", "unicode" }.All(zhKeywords.Contains),
            string.Join(",", zhKeywords));


        // 入口类型、构造、初始化、GetHandlers 限时 5 秒。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var assembly = typeof(EncodePlugin).Assembly;
        var entryType = assembly.GetType("Encode.EncodePlugin", throwOnError: false);
        runner.Check("入口类型存在且为 public 无参构造",
            entryType is { IsPublic: true }
            && entryType.GetConstructor(Type.EmptyTypes) is not null
            && typeof(IPlugin).IsAssignableFrom(entryType));
        var plugin = (IPlugin)Activator.CreateInstance(entryType!)!;
        var context = new ProbePluginContext("encode", pluginDir);
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        sw.Stop();
        bool MatchesConvert(string text) => ((IInputMatcher)handlers["convert"]).CanMatch(LauncherInput.FromText(text));
        runner.Check("内容匹配命中 enc / base64 / urldecode 命令形式",
            MatchesConvert("enc hello") && MatchesConvert("base64 中文") && MatchesConvert("urldecode a+b")
            && MatchesConvert("enc") && MatchesConvert("HEX 41"));
        runner.Check("内容匹配不命中 encoder", !MatchesConvert("encoder foo"));
        runner.Check("识别常见编码", MatchesConvert("aGVsbG8=") && MatchesConvert("5Lit5paH")
            && MatchesConvert("41 42 43") && MatchesConvert(@"\u4F60\u597D") && MatchesConvert("a%20b"));
        runner.Check("普通文本与算式不当作编码", !MatchesConvert("test") && !MatchesConvert("100%20"));

        runner.Check("构造 + InitializeAsync + GetHandlers 在 5 秒内完成", sw.ElapsedMilliseconds < 5000,
            $"{sw.ElapsedMilliseconds} ms");

        var handlerKeys = handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var manifestSorted = manifestIds.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        runner.Check("命令键双向一致（清单 ⊆ 处理器 且 处理器 ⊆ 清单）",
            handlerKeys.SequenceEqual(manifestSorted),
            $"manifest=[{string.Join(",", manifestSorted)}], handlers=[{string.Join(",", handlerKeys)}]");
        runner.Check("convert 处理器实现 IUiCommandHandler",
            handlers.TryGetValue("convert", out var convert) && convert is IUiCommandHandler);
        runner.Check("处理器均实现 ICommandHandler", handlers.Values.All(h => h is ICommandHandler));
        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        runner.Check("插件 DisposeAsync 可完成", true);
    }
}

internal static class ParserTests
{
    private sealed record Case(string Input, CodecMode Mode, CodecDirection Direction, string Text);

    public static void Run(TestRunner runner)
    {
        var cases = new[]
        {
            new Case("enc hello", CodecMode.Base64, CodecDirection.Encode, "hello"),
            new Case("ENC hello", CodecMode.Base64, CodecDirection.Encode, "hello"),
            new Case("Base64 中文", CodecMode.Base64, CodecDirection.Encode, "中文"),
            new Case("编码转换 中文", CodecMode.Base64, CodecDirection.Encode, "中文"),
            new Case("编码转换", CodecMode.Base64, CodecDirection.Encode, ""),
            new Case("解码 5Lit5paH", CodecMode.Base64, CodecDirection.Decode, "5Lit5paH"),
            new Case("解码", CodecMode.Base64, CodecDirection.Decode, ""),
            new Case("hex 41", CodecMode.Hex, CodecDirection.Encode, "41"),
            new Case("urlencode a b", CodecMode.Url, CodecDirection.Encode, "a b"),
            new Case("urldecode a+b", CodecMode.Url, CodecDirection.Decode, "a+b"),
            new Case("UrlDecode x", CodecMode.Url, CodecDirection.Decode, "x"),
            new Case("unicode A", CodecMode.Unicode, CodecDirection.Encode, "A"),
            new Case("enc  hello", CodecMode.Base64, CodecDirection.Encode, " hello"),
            new Case("enc\thello", CodecMode.Base64, CodecDirection.Encode, "hello"),
            new Case("enc\nhello", CodecMode.Base64, CodecDirection.Encode, "hello"),
            new Case("encoder foo", CodecMode.Base64, CodecDirection.Encode, "encoder foo"),
            new Case("解码aGVsbG8=", CodecMode.Base64, CodecDirection.Encode, "解码aGVsbG8="),
            new Case("", CodecMode.Base64, CodecDirection.Encode, ""),
            new Case("base64", CodecMode.Base64, CodecDirection.Encode, ""),
            new Case("5Lit5paH", CodecMode.Base64, CodecDirection.Decode, "5Lit5paH"),
            new Case("41 42 43", CodecMode.Hex, CodecDirection.Decode, "41 42 43"),
            new Case("a%20b", CodecMode.Url, CodecDirection.Decode, "a%20b"),
            new Case(@"\u4F60", CodecMode.Unicode, CodecDirection.Decode, @"\u4F60"),
            new Case("hex  hello", CodecMode.Hex, CodecDirection.Encode, " hello"),
        };

        foreach (var c in cases)
        {
            var state = EncodeInputParser.Parse(c.Input);
            var ok = state.Mode == c.Mode && state.Direction == c.Direction && state.Text == c.Text
                && state.Charset == CharsetKind.Utf8;
            runner.Check($"解析 “{Escape(c.Input)}”", ok,
                $"实际 mode={state.Mode}, dir={state.Direction}, charset={state.Charset}, text=“{Escape(state.Text)}”");
        }
    }

    internal static string Escape(string value) => value
        .Replace("\\", "\\\\")
        .Replace("\n", "\\n")
        .Replace("\r", "\\r")
        .Replace("\t", "\\t");
}

internal static class CodecTests
{
    private static CodecResult Convert(CodecMode mode, CodecDirection direction, CharsetKind charset, string text) =>
        CodecService.Convert(new CodecRequest(mode, direction, charset, text));

    public static void Run(TestRunner runner)
    {
        // 第 05 节验收用例。
        var r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, "中文");
        runner.Check("base64 中文 → 5Lit5paH", r.Success && r.Value == "5Lit5paH", r.Value);

        r = Convert(CodecMode.Hex, CodecDirection.Encode, CharsetKind.Gbk, "中文");
        runner.Check("HEX 中文 GBK → D6 D0 CE C4", r.Success && r.Value == "D6 D0 CE C4", r.Value);

        r = Convert(CodecMode.Hex, CodecDirection.Encode, CharsetKind.Utf8, "中文");
        runner.Check("HEX 中文 UTF-8 → E4 B8 AD E6 96 87", r.Success && r.Value == "E4 B8 AD E6 96 87", r.Value);

        r = Convert(CodecMode.Hex, CodecDirection.Encode, CharsetKind.Utf16Le, "A");
        runner.Check("HEX A UTF-16LE → 41 00（无 BOM）", r.Success && r.Value == "41 00", r.Value);

        r = Convert(CodecMode.Url, CodecDirection.Encode, CharsetKind.Utf8, "a+b c/中");
        runner.Check("URL 编码 a+b c/中", r.Success && r.Value == "a%2Bb%20c%2F%E4%B8%AD", r.Value);

        r = Convert(CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "a+b%2520");
        runner.Check("URL 解码 a+b%2520 → a+b%20（只解一层）", r.Success && r.Value == "a+b%20", r.Value);

        r = Convert(CodecMode.Unicode, CodecDirection.Encode, CharsetKind.Utf8, "A😀");
        runner.Check("Unicode 编码 A😀", r.Success && r.Value == "\\u0041\\uD83D\\uDE00", r.Value);
        r = Convert(CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\u0041\\uD83D\\uDE00");
        runner.Check("Unicode 解码还原 A😀", r.Success && r.Value == "A😀", r.Value);

        // 参数化合法转换。
        var valid = new (string Name, CodecMode Mode, CodecDirection Dir, CharsetKind Cs, string Input, string Expected)[]
        {
            ("Base64 UTF-8 中文", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, "中文", "5Lit5paH"),
            ("Base64 UTF-16LE A", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf16Le, "A", "QQA="),
            ("Base64 GBK 中文", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Gbk, "中文", "1tDOxA=="),
            ("Base64 GB18030 中文", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Gb18030, "中文", "1tDOxA=="),
            ("Base64 解码忽略 ASCII 换行空白", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, " 5Lit\r\n5paH\t", "中文"),
            ("Base64 解码 UTF-16LE", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf16Le, "QQA=", "A"),
            ("Base64 解码 GBK", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Gbk, "1tDOxA==", "中文"),
            ("HEX 解码 GBK 带空格", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Gbk, "D6 D0 CE C4", "中文"),
            ("HEX 解码 UTF-8 连续", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "E4B8ADE69687", "中文"),
            ("HEX 解码小写与换行", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "e4 b8\nad e6 96 87", "中文"),
            ("HEX 解码 UTF-16LE", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf16Le, "41 00", "A"),
            ("HEX 解码 GB18030", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Gb18030, "D6 D0 CE C4", "中文"),
            ("URL 编码保留未保留字符", CodecMode.Url, CodecDirection.Encode, CharsetKind.Utf8, "AZaz09-._~", "AZaz09-._~"),
            ("URL 编码 emoji", CodecMode.Url, CodecDirection.Encode, CharsetKind.Utf8, "😀", "%F0%9F%98%80"),
            ("URL 解码 + 保持加号", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "a+b", "a+b"),
            ("URL 解码 UTF-8 中文", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%E4%B8%AD", "中"),
            ("URL 解码小写十六进制", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%f0%9f%98%80", "😀"),
            ("URL 解码原样中文", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "中文 空格", "中文 空格"),
            ("Unicode 编码 中", CodecMode.Unicode, CodecDirection.Encode, CharsetKind.Utf8, "中", "\\u4E2D"),
            ("Unicode 编码换行", CodecMode.Unicode, CodecDirection.Encode, CharsetKind.Utf8, "\n", "\\u000A"),
            ("Unicode 解码小写", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\u4e2d", "中"),
            ("Unicode 解码双反斜杠", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "a\\\\b", "a\\b"),
            ("Unicode 解码普通文本", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "plain 文本", "plain 文本"),
        };

        foreach (var c in valid)
        {
            r = Convert(c.Mode, c.Dir, c.Cs, c.Input);
            runner.Check($"合法：{c.Name}", r.Success && r.Value == c.Expected && r.Error is null,
                r.Success ? $"got “{r.Value}”" : r.Error?.Message ?? "failed");
        }

        // 第 05 节畸形输入与严格字符集失败。
        var invalid = new (string Name, CodecMode Mode, CodecDirection Dir, CharsetKind Cs, string Input, string ExpectedPart)[]
        {
            ("URL 解码 %%%", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%%%", "% 后需要两位"),
            ("URL 解码 %G1", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%G1", "% 后需要两位"),
            ("URL 解码 %FF", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%FF", "UTF-8"),
            ("URL 解码尾部 %", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "abc%", "% 后需要两位"),
            ("URL 解码截断 UTF-8", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%E4%B8", "UTF-8"),
            ("URL 解码过长编码", CodecMode.Url, CodecDirection.Decode, CharsetKind.Utf8, "%C0%AF", "UTF-8"),
            ("HEX 解码奇数位", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "4", "奇数位"),
            ("HEX 解码字节间半字节", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "41 4", "奇数位"),
            ("HEX 解码 0x 前缀", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "0x41", "0x"),
            ("HEX 解码非十六进制", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "41 GG", "不是十六进制"),
            ("HEX 解码 UTF-8 非法字节 FF", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "FF", "切换字符集"),
            ("HEX 解码 UTF-8 截断序列", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "E4 B8", "UTF-8"),
            ("HEX 解码 UTF-16LE 奇数字节", CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf16Le, "41", "UTF-16LE"),
            ("Base64 解码非法字符", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit!paH", "不是有效的 Base64"),
            ("Base64 解码长度错误", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit5pa", "4 的倍数"),
            ("Base64 解码 URL-safe 字符", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit5pa_", "URL-safe"),
            ("Base64 解码填充位置错误", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "5Lit=paH", "填充"),
            ("Base64 解码填充过多", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf8, "====", "填充"),
            ("Base64 解码 UTF-16LE 奇数字节", CodecMode.Base64, CodecDirection.Decode, CharsetKind.Utf16Le, "QQ==", "UTF-16LE"),
            ("Unicode 解码孤立高代理", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\uD800", "高代理项"),
            ("Unicode 解码孤立低代理", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\uDC00", "低代理项"),
            ("Unicode 解码高代理后非低代理", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\uD83D\\u0041", "高代理项"),
            ("Unicode 解码残缺转义", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\u12", "不完整"),
            ("Unicode 解码非十六进制", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\u12G4", "十六进制"),
            ("Unicode 解码其他转义", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "\\n", "不支持"),
            ("Unicode 解码尾部反斜杠", CodecMode.Unicode, CodecDirection.Decode, CharsetKind.Utf8, "abc\\", "不完整"),
            ("GBK 编码 emoji 失败", CodecMode.Base64, CodecDirection.Encode, CharsetKind.Gbk, "😀", "切换字符集"),
            ("GBK HEX 编码 emoji 失败", CodecMode.Hex, CodecDirection.Encode, CharsetKind.Gbk, "😀", "GBK"),
        };

        foreach (var c in invalid)
        {
            r = Convert(c.Mode, c.Dir, c.Cs, c.Input);
            var ok = !r.Success && r.Value == string.Empty && r.Error is not null
                && r.Error.Position >= 0
                && r.Error.Message.Contains(c.ExpectedPart, StringComparison.Ordinal);
            runner.Check($"畸形：{c.Name}", ok,
                r.Success ? $"意外成功 “{r.Value}”" : $"error=“{r.Error?.Message}” pos={r.Error?.Position}");
        }

        // NUL 标记。
        r = Convert(CodecMode.Hex, CodecDirection.Decode, CharsetKind.Utf8, "00 41");
        runner.Check("HEX 解码 00 41 标记 NUL", r.Success && r.Value == "\0A" && r.HasNul && r.ByteCount == 2,
            $"success={r.Success}, len={r.Value.Length}, hasNul={r.HasNul}, bytes={r.ByteCount}");

        // 往返：四种模式 × 字符集。
        var roundtrip = new (string Name, CodecMode Mode, CharsetKind Cs, string Text)[]
        {
            ("Base64 UTF-8", CodecMode.Base64, CharsetKind.Utf8, "  中文 A😀\r\n\t结束  "),
            ("Base64 UTF-16LE", CodecMode.Base64, CharsetKind.Utf16Le, "  中文 A😀\r\n\t结束  "),
            ("Base64 GBK", CodecMode.Base64, CharsetKind.Gbk, "  中文 A\r\n\t结束  "),
            ("Base64 GB18030", CodecMode.Base64, CharsetKind.Gb18030, "  中文 A😀\r\n\t结束  "),
            ("HEX UTF-8", CodecMode.Hex, CharsetKind.Utf8, "  中文 A😀\r\n\t结束  "),
            ("HEX UTF-16LE", CodecMode.Hex, CharsetKind.Utf16Le, "  中文 A😀\r\n\t结束  "),
            ("HEX GBK", CodecMode.Hex, CharsetKind.Gbk, "  中文 A\r\n\t结束  "),
            ("HEX GB18030", CodecMode.Hex, CharsetKind.Gb18030, "  中文 A😀\r\n\t结束  "),
            ("URL UTF-8", CodecMode.Url, CharsetKind.Utf8, "  a+b c/中😀\r\n\t-._~  "),
            ("Unicode", CodecMode.Unicode, CharsetKind.Utf8, "  A😀中\\u0041\\\r\n\t  "),
        };

        foreach (var c in roundtrip)
        {
            var encoded = Convert(c.Mode, CodecDirection.Encode, c.Cs, c.Text);
            if (!encoded.Success)
            {
                runner.Check($"往返：{c.Name}", false, "编码失败：" + encoded.Error?.Message);
                continue;
            }

            var decoded = Convert(c.Mode, CodecDirection.Decode, c.Cs, encoded.Value);
            runner.Check($"往返：{c.Name}", decoded.Success && decoded.Value == c.Text,
                decoded.Success ? $"got “{ParserTests.Escape(decoded.Value)}”" : decoded.Error?.Message);
        }

        // 空输入。
        foreach (var mode in Enum.GetValues<CodecMode>())
        {
            foreach (var dir in Enum.GetValues<CodecDirection>())
            {
                r = Convert(mode, dir, CharsetKind.Utf8, string.Empty);
                runner.Check($"空输入 {mode}/{dir} → 空结果", r.Success && r.Value == string.Empty && r.ByteCount == 0);
            }
        }

        // 上限：输入 1 MiB UTF-8。
        var oneMiB = new string('A', CodecLimits.MaxInputUtf8Bytes);
        r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, oneMiB);
        runner.Check("1 MiB ASCII 输入可转换", r.Success && r.Value.Length > 0, r.Error?.Message);
        r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, oneMiB + "A");
        runner.Check("超过 1 MiB UTF-8 输入被拒绝", !r.Success && r.Error is not null && r.Error.Message.Contains("1 MiB"));
        var cjkOver = new string('中', 400_000); // 1.2 MB UTF-8，字符数小于 1 MiB
        r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, cjkOver);
        runner.Check("按 UTF-8 字节计超过 1 MiB 的多字节输入被拒绝",
            !r.Success && r.Error is not null && r.Error.Message.Contains("1 MiB"));

        // 取消令牌。
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var threw = false;
            try
            {
                CodecService.Convert(new CodecRequest(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, "abc"), cts.Token);
            }
            catch (OperationCanceledException)
            {
                threw = true;
            }

            runner.Check("已取消的令牌抛出 OperationCanceledException", threw);
        }

        // 字符集显式异常回退，不产生替换字符。
        r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Gbk, "😀");
        runner.Check("GBK 编码 emoji 明确失败且无半截结果",
            !r.Success && r.Value == string.Empty && r.Error is not null && r.Error.Message.Contains("切换字符集"));

        // 编码结果不含换行、HEX 大写、Unicode 大写。
        r = Convert(CodecMode.Base64, CodecDirection.Encode, CharsetKind.Utf8, new string('A', 200));
        runner.Check("Base64 编码不换行", r.Success && !r.Value.Contains('\n') && !r.Value.Contains('\r'));
        r = Convert(CodecMode.Hex, CodecDirection.Encode, CharsetKind.Utf8, "\u00ab");
        runner.Check("HEX 大写", r.Success && r.Value == "C2 AB", r.Value);
    }
}

internal sealed class ProbePluginContext : IPluginContext
{
    private readonly ProbeStorage _storage = new();
    private readonly ProbeLogger _log = new();

    public ProbePluginContext(string pluginId, string pluginDirectory)
    {
        PluginId = pluginId;
        PluginDirectory = pluginDirectory;
        DataDirectory = Path.Combine(Path.GetTempPath(), "encode-probe-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
    }

    public string PluginId { get; }

    public string PluginDirectory { get; }

    public string DataDirectory { get; }

    public IPluginStorage Storage => _storage;

    public IPluginLogger Log => _log;

    public Version HostVersion => new(1, 0, 0);

    public IReadOnlyList<string> LogMessages => _log.Messages;

    private sealed class ProbeStorage : IPluginStorage
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

        public void Set(string key, string? value)
        {
            if (value is null)
            {
                _values.Remove(key);
            }
            else
            {
                _values[key] = value;
            }
        }

        public bool Remove(string key) => _values.Remove(key);

        public IReadOnlyDictionary<string, string> GetAll() => _values;
    }

    private sealed class ProbeLogger : IPluginLogger
    {
        public List<string> Messages { get; } = new();

        public void Debug(string message) => Messages.Add("[DBG] " + message);

        public void Info(string message) => Messages.Add("[INF] " + message);

        public void Warn(string message) => Messages.Add("[WRN] " + message);

        public void Error(string message, Exception? exception = null) => Messages.Add("[ERR] " + message);
    }
}

internal static class LifecycleTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var source = Path.Combine(workspace, "Encode", "bin", "Release", "net11.0");
        if (!File.Exists(Path.Combine(source, "Encode.dll")))
        {
            runner.Check("Release 输出存在", false, source);
            return;
        }

        var host = new MiniPluginHost(source);
        try
        {
            // 第 1 轮：从本地文件夹安装 → 命令可用 → 禁用 → 命令消失 → 程序集回收（分开核验）。
            var weak = InstallAndDisable(host, cycle: 1, runner);
            runner.Check("测试宿主：禁用后命令消失（不依赖 GC）", host.CommandIds.Count == 0);
            runner.Check("测试宿主：禁用后处理器字典已释放", host.Handlers is null);
            runner.Check("测试宿主：禁用后程序集可回收（独立核验）", WaitCollected(weak));

            // 第 2、3 轮：反复开关与重载。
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

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference InstallAndDisable(MiniPluginHost host, int cycle, TestRunner runner)
    {
        host.InstallFromLocalFolderAsync().GetAwaiter().GetResult();
        if (cycle == 1)
        {
            runner.Check("测试宿主：从本地文件夹安装成功，插件 id=encode", host.PluginId == "encode");
            runner.Check("测试宿主：安装后命令列表为 [convert]",
                host.CommandIds.SequenceEqual(new[] { "convert" }),
                string.Join(",", host.CommandIds));
            runner.Check("测试宿主：convert 处理器为 IUiCommandHandler",
                host.Handlers is not null && host.Handlers.TryGetValue("convert", out var h) && h is IUiCommandHandler);
        }
        else
        {
            runner.Check($"测试宿主：第 {cycle} 次重载后命令恢复",
                host.CommandIds.SequenceEqual(new[] { "convert" }));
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
        _installDirectory = Path.Combine(Path.GetTempPath(), "encode-probe-install-" + Guid.NewGuid().ToString("N"));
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
        _loadContext = new AssemblyLoadContext("EncodeProbeInstall", isCollectible: true);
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
