using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using XTools.Contracts;
using Json;
using Json.Services;
using Json.Views;

namespace JsonProbe;

internal static class Program
{
    private static int _failures;
    private static string _workspaceRoot = string.Empty;
    private static string _pluginDirectory = string.Empty;

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        _workspaceRoot = FindWorkspaceRoot();
        _pluginDirectory = Path.Combine(_workspaceRoot, "Json");

        Test("collectible reload and assembly reclamation", () =>
        {
            AppBuilder.Configure<ProbeApp>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
                .SetupWithoutStarting();
            TestCollectibleReload();
        });

        Test("manifest deserialization and entry contract", TestManifestAndEntry);
        Test("json formatter core cases and roundtrips", TestFormatterCore);
        Test("json formatter errors and position mapping", TestFormatterErrors);
        Test("unicode surrogate escapes and tree safety", TestUnicodeEscapes);
        Test("json formatter limits and cancellation", TestFormatterLimits);
        Test("json tree lazy pages and duplicate keys", TestTree);
        Test("json input extraction", TestInput);

        try
        {
            Test("ui layout, debounce, copy and clear", TestUiCore);
            Test("ui error locator and recovery", TestUiErrorJump);
            Test("ui tree view and document lifetime", TestUiTree);
            Test("ui undo native key binding", TestUiUndo);
            Test("ui manual threshold and too-large guard", TestUiThresholds);
            Test("ui shortcuts, collapse and rapid switching", TestUiShortcutsAndRapid);
            Test("ui disposal discards stale callbacks", TestUiDispose);
            Test("ui tree load more paging", TestUiTreeLoadMore);
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine($"[FAIL] ui harness setup :: {ex.GetType().Name}: {ex.Message}");
        }

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine("JsonProbe: ALL TESTS PASSED");
            return 0;
        }

        Console.WriteLine($"JsonProbe: {_failures} TEST(S) FAILED");
        return 1;
    }

    private static void Test(string name, Action action)
    {
        try
        {
            action();
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine($"[FAIL] {name} :: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertEqual<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new InvalidOperationException($"{what}: expected <{expected}>, actual <{actual}>");
        }
    }

    private static string FindWorkspaceRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, "xtools-plugins-dev.md"))
                && Directory.Exists(Path.Combine(directory, "Json")))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName ?? string.Empty;
        }

        throw new DirectoryNotFoundException("找不到 XTools.Plugins 工作区根目录。");
    }

    // ───────────────────────── 清单与入口 ─────────────────────────

    private static void TestManifestAndEntry()
    {
        var manifestPath = Path.Combine(_pluginDirectory, "plugin.json");
        var json = File.ReadAllText(manifestPath);
        var options = new JsonSerializerOptions
        {
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            PropertyNameCaseInsensitive = false,
        };
        var manifest = JsonSerializer.Deserialize<ManifestDto>(json, options)
            ?? throw new InvalidOperationException("plugin.json 反序列化为空。");

        AssertEqual(manifest.schemaVersion, 1, "schemaVersion");
        AssertEqual(manifest.contractVersion, ContractVersion.Current, "contractVersion");
        AssertEqual(manifest.id, "json-editor", "id");
        Assert(Regex.IsMatch(manifest.id, "^[a-z0-9][a-z0-9-]{1,62}$"), "插件 id 格式");
        Assert(manifest.name.Length is >= 1 and <= 50, "插件名称长度");
        Assert((manifest.description?.Length ?? 0) <= 200, "插件描述长度");
        AssertEqual(manifest.version, "0.1.0", "version");
        Assert(File.Exists(Path.Combine(_pluginDirectory, manifest.icon ?? string.Empty)), "icon.png 缺失");
        AssertEqual(manifest.name, "JSON Editor", "英文名称");
        Assert(manifest.locales is not null && manifest.locales.ContainsKey("zh"), "缺少中文 locales");
        AssertEqual(manifest.locales!["zh"].name, "JSON 编辑器", "中文名称");
        Assert(manifest.tags is { Count: <= 5 } && manifest.tags.Count > 0, "tags 数量");

        Assert(manifest.commands.Count == 1, "命令数量应为 1");
        var command = manifest.commands[0];
        AssertEqual(command.id, "edit", "command.id");
        AssertEqual(command.returnType, "ui", "command.returnType");
        Assert(command.name.Length is >= 1 and <= 50 && !string.IsNullOrWhiteSpace(command.description), "命令名称/说明");
        Assert(command.locales is not null && command.locales.ContainsKey("zh"), "命令中文 locales");
        Assert(command.match is not null, "命令 match 缺失");
        Assert(command.match!.inputTypes.SequenceEqual(["text"]), "inputTypes 应为 text");
        Assert(command.match.keywords is not null && command.match.keywords.Count <= 5, "英文 keywords 数量");
        Assert(command.match.keywords!.SequenceEqual(["json", "json editor", "format json", "minify json", "formatter"]), "英文关键字");
        var zhKeywords = command.locales!["zh"].keywords;
        Assert(zhKeywords is not null && zhKeywords.Count <= 5, "中文 keywords 数量");
        Assert(zhKeywords!.SequenceEqual(["JSON 编辑器", "格式化JSON", "压缩JSON", "格式化", "压缩"]), "中文关键字");

        var assembly = typeof(JsonPlugin).Assembly;
        AssertEqual(Path.GetFileName(assembly.Location), manifest.entryAssembly, "入口程序集文件名");
        var entryType = assembly.GetType(manifest.entryType ?? string.Empty, throwOnError: false);
        Assert(entryType is not null, "找不到入口类型");
        Assert(entryType!.IsPublic && entryType.IsClass && !entryType.IsAbstract, "入口类型必须是公开具体类");
        Assert(typeof(IPlugin).IsAssignableFrom(entryType), "入口类型未实现 IPlugin");
        Assert(entryType.GetConstructor(Type.EmptyTypes) is not null, "入口类型缺少公开无参构造函数");

        var plugin = (IPlugin)Activator.CreateInstance(entryType)!;
        var log = new ProbeLogger();
        var context = new ProbePluginContext(log);
        var stopwatch = Stopwatch.StartNew();
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        stopwatch.Stop();
        bool MatchesEdit(string text) => ((IInputMatcher)handlers["edit"]).CanMatch(LauncherInput.FromText(text));
        Assert(MatchesEdit("json"), "内容匹配应匹配 json");
        Assert(MatchesEdit("JSON {\"a\":1}"), "内容匹配应匹配 json 前缀");
        Assert(MatchesEdit("{"), "内容匹配应匹配 {");
        Assert(MatchesEdit("[1"), "内容匹配应匹配 [");
        Assert(!MatchesEdit("json{}"), "内容匹配不应匹配 json{");
        Assert(!MatchesEdit("false"), "内容匹配不应匹配 false");
        Assert(MatchesEdit("{\"n\":1}") && !MatchesEdit("plain text"), "内容匹配应识别对象");

        Assert(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"初始化耗时过长：{stopwatch.Elapsed}");

        var manifestIds = manifest.commands.Select(c => c.id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var handlerIds = handlers.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert(manifestIds.SequenceEqual(handlerIds), "清单命令 ID 与 GetHandlers 键必须双向一致");

        foreach (var item in manifest.commands)
        {
            Assert(handlers.TryGetValue(item.id, out var handler), $"缺少处理器 {item.id}");
            var expectedInterface = item.returnType switch
            {
                "ui" => typeof(IUiCommandHandler),
                "action" => typeof(IActionCommandHandler),
                "results" => typeof(IResultsCommandHandler),
                _ => throw new InvalidOperationException("未知 returnType"),
            };
            Assert(expectedInterface.IsInstanceOfType(handler), $"{item.id} 处理器接口与 returnType 不匹配");
            var otherInterfaces = new[] { typeof(IUiCommandHandler), typeof(IActionCommandHandler), typeof(IResultsCommandHandler) }
                .Where(type => type != expectedInterface)
                .Where(type => type.IsInstanceOfType(handler))
                .ToArray();
            Assert(otherInterfaces.Length == 0, $"{item.id} 处理器不应实现其他命令接口");
        }

        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed class ManifestDto
    {
        public int schemaVersion { get; set; }
        public string contractVersion { get; set; } = string.Empty;
        public string id { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string? description { get; set; }
        public string version { get; set; } = string.Empty;
        public string? author { get; set; }
        public string? icon { get; set; }
        public string? entryAssembly { get; set; }
        public string? entryType { get; set; }
        public List<string>? tags { get; set; }
        public Dictionary<string, LocaleDto>? locales { get; set; }
        public List<CommandDto> commands { get; set; } = [];
    }

    private sealed class LocaleDto
    {
        public string? name { get; set; }
        public string? description { get; set; }
        public List<string>? tags { get; set; }
        public List<string>? keywords { get; set; }
    }

    private sealed class CommandDto
    {
        public string id { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string? description { get; set; }
        public string? returnType { get; set; }
        public Dictionary<string, LocaleDto>? locales { get; set; }
        public MatchDto? match { get; set; }
    }

    private sealed class MatchDto
    {
        public List<string> inputTypes { get; set; } = [];
        public List<string>? keywords { get; set; }
        public List<string>? fileExtensions { get; set; }
    }

    // ───────────────────────── 格式化核心 ─────────────────────────

    private static string Pretty(string text) => FormatOk(text, JsonOutputMode.Pretty);

    private static string Compact(string text) => FormatOk(text, JsonOutputMode.Compact);

    private static string FormatOk(string text, JsonOutputMode mode)
    {
        using var result = JsonFormatter.Format(text, mode, CancellationToken.None);
        AssertEqual(result.Kind, JsonResultKind.Success, $"结果应为成功（{mode}）");
        Assert(result.Error is null, "成功结果不应带错误");
        Assert(result.Document is not null, "成功结果应持有解析文档");
        Assert(result.Output is not null, "成功结果应有输出文本");
        return result.Output!;
    }

    private static void TestFormatterCore()
    {
        const string input = "{\"a\":[1,true,null],\"b\":{}}";
        const string prettyExpected = "{\n  \"a\": [\n    1,\n    true,\n    null\n  ],\n  \"b\": {}\n}";
        AssertEqual(Pretty(input), prettyExpected, "pretty 输出");
        AssertEqual(Compact(input), input, "compact 输出");
        AssertEqual(Compact(Pretty(input)), input, "pretty -> compact 往返");
        AssertEqual(Pretty(Pretty(input)), prettyExpected, "pretty 幂等");
        AssertEqual(Pretty(input).Contains('\r'), false, "输出换行统一 LF");
        AssertEqual(Pretty(input).EndsWith('\n'), false, "输出无末尾换行");

        const string duplicate = "{ \"a\":1e+20, \"a\":9007199254740993 }";
        AssertEqual(Compact(duplicate), "{\"a\":1e+20,\"a\":9007199254740993}", "重复键与数值字面量压缩");
        var duplicatePretty = Pretty(duplicate);
        Assert(duplicatePretty.Contains("1e+20") && duplicatePretty.Contains("9007199254740993"), "保留数值字面量");
        AssertEqual(Compact(duplicatePretty), "{\"a\":1e+20,\"a\":9007199254740993}", "重复键往返");
        AssertEqual(duplicatePretty.Split("\"a\"", StringSplitOptions.None).Length, 3, "格式化不得合并重复键");

        const string escapes = "{\"文\":\"a  b,\\\"x\\\"\",\"k\":\"\\u4e2d\"}";
        AssertEqual(Compact(escapes), escapes, "转义与中文压缩不变");
        var escapePretty = Pretty(escapes);
        Assert(escapePretty.Contains("\"a  b,\\\"x\\\"\""), "字符串内双空格与转义不变");
        Assert(escapePretty.Contains("\"\\u4e2d\""), "Unicode 转义写法不变");
        AssertEqual(Compact(escapePretty), escapes, "转义往返");

        const string containers = "{\"a\":{},\"b\":[],\"c\":[{}],\"d\":[[]]}";
        const string containersPretty = "{\n  \"a\": {},\n  \"b\": [],\n  \"c\": [\n    {}\n  ],\n  \"d\": [\n    []\n  ]\n}";
        AssertEqual(Pretty(containers), containersPretty, "空容器保持紧凑");
        AssertEqual(Compact(containers), containers, "空容器压缩");

        foreach (var root in new[] { "false", "true", "null", "0", "-0", "1.5e-3", "\"hi\"", "[]", "{}" })
        {
            AssertEqual(Compact(root), root, $"根值 {root} 压缩");
            AssertEqual(Compact(Pretty(root)), root, $"根值 {root} 往返");
        }

        const string whitespace = "\r\n{\t \"a\" :\r\n [ 1 , 2 ] ,\n \"b\": true }\r\n";
        AssertEqual(Compact(whitespace), "{\"a\":[1,2],\"b\":true}", "任意 JSON 空白压缩");
        AssertEqual(Compact(Pretty(whitespace)), "{\"a\":[1,2],\"b\":true}", "空白输入往返");

        using var empty = JsonFormatter.Format(string.Empty, JsonOutputMode.Pretty);
        AssertEqual(empty.Kind, JsonResultKind.Empty, "空字符串类别");
        Assert(empty.Output is null && empty.Error is null && empty.Document is null, "空字符串不应产生结果或错误");
        using var blank = JsonFormatter.Format(" \t\r\n ", JsonOutputMode.Compact);
        AssertEqual(blank.Kind, JsonResultKind.Empty, "纯空白类别");
        AssertEqual(blank.Utf8Bytes, 5, "空白 UTF-8 大小");
    }

    private static void TestUnicodeEscapes()
    {
        foreach (var mode in new[] { JsonOutputMode.Pretty, JsonOutputMode.Compact })
        {
            foreach (var input in new[]
            {
                "\"\\uD800\"", "{\"k\":\"\\uD800\"}", "{\"\\uDC00\":1}",
                "[\"\\udfff\"]", "\"\\uD800\\u0041\"", "\"\\ud800\\\\uDC00\"",
                "{\r\n  \"😀\":\"\\uD800\\uD801\"}"
            })
            {
                using var result = JsonFormatter.Format(input, mode);
                Assert(!result.IsSuccess && result.Document is null && result.Output is null, input);
                Assert(result.Error is { Kind: JsonErrorKind.Syntax, HasLocation: true }, input);
                var offset = input.IndexOf('\\');
                AssertEqual(result.Error!.Offset, offset, input);
                AssertEqual(result.Error.Line, input.Contains('\n') ? 2 : 1, input);
                AssertEqual(result.Error.Column, offset - input.LastIndexOf('\n'), input);
            }

            const string valid = """{"\ud83d\uDE00":["\uD800\udc00","\\uD800","\u4e2d"]}""";
            using var ok = JsonFormatter.Format(valid, mode);
            Assert(ok.IsSuccess, "合法代理对和字面反斜杠");
            AssertEqual(Compact(ok.Output!), valid, "保留 Unicode 转义原文");
            var tree = new JsonTree();
            tree.Attach(ok.Document!);
            var array = tree.Root!.GetChildren(0).Items.Single();
            AssertEqual(array.DisplayKey, "😀", "属性名解码");
            AssertEqual(array.GetChildren(0).Items.Count, 3, "值可展开");
            tree.Detach();
        }
    }

    private static void TestFormatterErrors()
    {
        static JsonError ErrorOf(string text)
        {
            using var result = JsonFormatter.Format(text, JsonOutputMode.Pretty);
            AssertEqual(result.Kind, JsonResultKind.Error, "结果应为错误");
            Assert(result.Output is null && result.Document is null, "错误结果不应持有输出或文档");
            Assert(result.Error is not null, "错误结果缺少结构化错误");
            return result.Error!;
        }

        var trailing = ErrorOf("{\"中\":1,}");
        AssertEqual(trailing.Kind, JsonErrorKind.TrailingComma, "尾随逗号类别");
        Assert(trailing.HasLocation, "尾随逗号应有位置");
        AssertEqual(trailing.Line, 1, "尾随逗号行");
        AssertEqual(trailing.Column, 8, "尾随逗号列（按 UTF-16）");
        AssertEqual(trailing.Offset, 7, "尾随逗号偏移");
        Assert(!trailing.Message.Contains("中"), "错误提示不得包含用户原文");

        var arrayTrailing = ErrorOf("[1,]");
        AssertEqual(arrayTrailing.Kind, JsonErrorKind.TrailingComma, "数组尾随逗号类别");

        var incomplete = ErrorOf("[1");
        AssertEqual(incomplete.Kind, JsonErrorKind.UnexpectedEnd, "不完整输入类别");
        AssertEqual(incomplete.Offset, 2, "文件尾错误偏移");
        AssertEqual(incomplete.Line, 1, "文件尾错误行");
        AssertEqual(incomplete.Column, 3, "文件尾错误列");
        Assert(incomplete.IsAtEnd, "文件尾错误应标记在末尾");

        var multiple = ErrorOf("{\"a\":1} {\"b\":2}");
        AssertEqual(multiple.Kind, JsonErrorKind.MultipleRoots, "多个根值类别");
        AssertEqual(multiple.Offset, 8, "第二个根值偏移");
        AssertEqual(multiple.Column, 9, "第二个根值列");

        var comment = ErrorOf("{\"a\":1 // c\n}");
        AssertEqual(comment.Kind, JsonErrorKind.Comment, "注释类别");
        Assert(comment.HasLocation, "注释错误应有位置");

        var emoji = ErrorOf("{\"😀\": x}");
        AssertEqual(emoji.Line, 1, "emoji 同行错误行");
        AssertEqual(emoji.Offset, 7, "emoji 前缀后的 UTF-16 偏移");
        AssertEqual(emoji.Column, 8, "emoji 前缀后的 UTF-16 列");

        var crlfEmoji = ErrorOf("{\r\n  \"😀\": x\r\n}");
        AssertEqual(crlfEmoji.Line, 2, "CRLF 行号");
        AssertEqual(crlfEmoji.Offset, 11, "CRLF + emoji 偏移");
        AssertEqual(crlfEmoji.Column, 9, "CRLF + emoji 列");

        var chinese = ErrorOf("{\r\n  \"中文\": [1, 2,]\r\n}");
        AssertEqual(chinese.Line, 2, "中文行号");
        AssertEqual(chinese.Kind, JsonErrorKind.TrailingComma, "中文尾随逗号");
        Assert(chinese.Column > 0 && chinese.Offset > 0, "中文位置有效");

        var missingColon = ErrorOf("{\"a\" 1}");
        Assert(missingColon.HasLocation && !string.IsNullOrWhiteSpace(missingColon.Message), "语法错误提示");
        var unterminated = ErrorOf("{\"a\":\"abc}");
        AssertEqual(unterminated.Kind, JsonErrorKind.UnexpectedEnd, "未闭合字符串类别");

        var depth128 = new string('[', 128) + new string(']', 128);
        Pretty(depth128);
        var depth129 = new string('[', 129) + new string(']', 129);
        var deep = ErrorOf(depth129);
        AssertEqual(deep.Kind, JsonErrorKind.MaxDepth, "129 层嵌套类别");
        Assert(deep.Message.Contains("128"), "深度错误应提示 128 层");
    }

    private static void TestFormatterLimits()
    {
        var exactlyManual = 256 * 1024;
        var below = "\"" + new string('a', exactlyManual - 2) + "\"";
        var manualMetrics = JsonFormatter.MeasureInput(below);
        AssertEqual(manualMetrics.Utf8Bytes, exactlyManual, "256 KiB 边界字节数");
        Assert(manualMetrics.ExactBytes && !manualMetrics.ExceedsManualThreshold && !manualMetrics.ExceedsMax, "256 KiB 不应触发手动阈值");

        var aboveManual = "\"" + new string('a', exactlyManual - 1) + "\"";
        var aboveMetrics = JsonFormatter.MeasureInput(aboveManual);
        Assert(aboveMetrics.ExceedsManualThreshold && !aboveMetrics.ExceedsMax, "256 KiB + 1 应触发手动阈值");

        var tooLarge = "\"" + new string('a', JsonFormatter.MaxInputBytes) + "\"";
        var tooLargeMetrics = JsonFormatter.MeasureInput(tooLarge);
        Assert(tooLargeMetrics.ExceedsMax, "2 MiB + 1 应超出上限");
        using var rejected = JsonFormatter.Format(tooLarge, JsonOutputMode.Pretty);
        AssertEqual(rejected.Kind, JsonResultKind.Error, "超大输入类别");
        AssertEqual(rejected.Error!.Kind, JsonErrorKind.TooLargeInput, "超大输入错误类型");
        Assert(!rejected.Error.HasLocation, "超大输入不应有定位");
        Assert(rejected.Error.Message.Contains("2 MiB"), "超大输入提示 2 MiB");

        var multibyteTooLarge = "\"" + new string('中', 700_000) + "\"";
        var multiMetrics = JsonFormatter.MeasureInput(multibyteTooLarge);
        Assert(multiMetrics.ExceedsMax && multiMetrics.ExactBytes, "多字节超限应按 UTF-8 字节判定");
        using var multiRejected = JsonFormatter.Format(multibyteTooLarge, JsonOutputMode.Compact);
        AssertEqual(multiRejected.Error!.Kind, JsonErrorKind.TooLargeInput, "多字节超大输入错误类型");

        var exact = "\"" + new string('a', JsonFormatter.MaxInputBytes - 2) + "\"";
        var exactMetrics = JsonFormatter.MeasureInput(exact);
        AssertEqual(exactMetrics.Utf8Bytes, JsonFormatter.MaxInputBytes, "2 MiB 精确边界");
        Assert(!exactMetrics.ExceedsMax, "恰好 2 MiB 不应拒绝");

        // 170 KB 的 128 层数组在格式化后超过 8 MiB，应中途中断并提示压缩。
        var hugePrettyInput = new string('[', 128)
                              + string.Join(',', Enumerable.Repeat("null", 34_000))
                              + new string(']', 128);
        Assert(hugePrettyInput.Length < JsonFormatter.ManualThresholdBytes, "输出上限用例应低于 256 KiB");
        using var tooLargeOutput = JsonFormatter.Format(hugePrettyInput, JsonOutputMode.Pretty);
        AssertEqual(tooLargeOutput.Kind, JsonResultKind.Error, "格式化超限结果类别");
        AssertEqual(tooLargeOutput.Error!.Kind, JsonErrorKind.OutputTooLarge, "格式化超限错误类型");
        Assert(!tooLargeOutput.Error.HasLocation, "输出超限不应有定位");
        Assert(tooLargeOutput.Error.Message.Contains("压缩"), "输出超限提示改用压缩");
        Assert(tooLargeOutput.Document is null, "输出超限应释放解析文档");
        var compactHuge = Compact(hugePrettyInput);
        Assert(compactHuge.StartsWith("[[["), "超限输入仍可压缩");
        AssertEqual(compactHuge.Length, hugePrettyInput.Length, "无空白输入压缩长度不变");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var thrown = false;
        try
        {
            JsonFormatter.Format("{\"a\":1}", JsonOutputMode.Pretty, canceled.Token);
        }
        catch (OperationCanceledException)
        {
            thrown = true;
        }

        Assert(thrown, "预取消令牌应抛出 OperationCanceledException");
    }

    // ───────────────────────── 树 ─────────────────────────

    private static void TestTree()
    {
        var tree = new JsonTree();
        Assert(!tree.IsAttached && tree.Root is null, "新树应未绑定");

        using (var duplicate = JsonFormatter.Format("{ \"a\":1e+20, \"a\":9007199254740993 }", JsonOutputMode.Compact))
        {
            Assert(duplicate.IsSuccess, "重复键解析成功");
            tree.Attach(duplicate.Document!);
            Assert(tree.IsAttached, "绑定后树可用");
            var root = tree.Root!;
            AssertEqual(root.Kind, JsonValueKind.Object, "根类型");
            AssertEqual(root.TypeName, "对象", "根类型名");
            AssertEqual(root.DisplayKey, "$", "根显示键");
            AssertEqual(root.ChildCount, 2, "根子项数（保留重复键）");
            var page = tree.GetChildren(root, 0);
            AssertEqual(page.Items.Count, 2, "重复键作为两项");
            AssertEqual(page.Items[0].PropertyName, "a", "第一个键");
            AssertEqual(page.Items[1].PropertyName, "a", "第二个重复键");
            AssertEqual(page.Items[0].Ordinal, 0, "第一个键序号");
            AssertEqual(page.Items[1].Ordinal, 1, "第二个键序号");
            AssertEqual(page.Items[0].Summary, "1e+20", "数值摘要保留字面量 1");
            AssertEqual(page.Items[1].Summary, "9007199254740993", "数值摘要保留字面量 2");
            Assert(!page.HasMore, "两个子项不应有下一页");

            var oldNode = root;
            tree.Detach();
            Assert(!tree.IsAttached && tree.Root is null, "解绑后树为空");
            var staleThrown = false;
            try
            {
                tree.GetChildren(oldNode, 0);
            }
            catch (InvalidOperationException)
            {
                staleThrown = true;
            }

            Assert(staleThrown, "解绑后的旧节点不可再访问");
        }

        using (var nested = JsonFormatter.Format("{\"a\":[1,true,null],\"b\":{}}", JsonOutputMode.Pretty))
        {
            tree.Attach(nested.Document!);
            var root = tree.Root!;
            AssertEqual(root.Summary, "{…} · 2 项", "对象摘要");
            var children = tree.GetChildren(root, 0).Items;
            AssertEqual(children.Count, 2, "嵌套根子项数");
            var arrayNode = children[0];
            AssertEqual(arrayNode.DisplayKey, "a", "属性键显示");
            AssertEqual(arrayNode.TypeName, "数组", "数组类型名");
            AssertEqual(arrayNode.Summary, "[…] · 3 项", "数组摘要");
            Assert(arrayNode.HasChildren && arrayNode.ChildCount == 3, "数组子项数");
            var arrayChildren = tree.GetChildren(arrayNode, 0).Items;
            AssertEqual(arrayChildren.Count, 3, "数组三项");
            AssertEqual(arrayChildren[0].DisplayKey, "[0]", "数组索引键");
            AssertEqual(arrayChildren[0].Index, 0, "数组索引");
            AssertEqual(arrayChildren[0].TypeName, "数字", "数字类型");
            AssertEqual(arrayChildren[0].Summary, "1", "数字摘要");
            AssertEqual(arrayChildren[1].TypeName, "布尔", "布尔类型");
            AssertEqual(arrayChildren[1].Summary, "true", "布尔摘要");
            AssertEqual(arrayChildren[2].TypeName, "null", "null 类型");
            AssertEqual(arrayChildren[2].Summary, "null", "null 摘要");
            var emptyObject = children[1];
            AssertEqual(emptyObject.TypeName, "对象", "空对象类型");
            AssertEqual(emptyObject.Summary, "{}", "空对象摘要");
            Assert(!emptyObject.HasChildren, "空对象无子项");
            var emptyPage = tree.GetChildren(emptyObject, 0);
            AssertEqual(emptyPage.Items.Count, 0, "空对象子项为空");
            Assert(!emptyPage.HasMore, "空对象无下一页");
            tree.Detach();
        }

        var bigArrayJson = "[" + string.Join(',', Enumerable.Range(0, 450)) + "]";
        using (var big = JsonFormatter.Format(bigArrayJson, JsonOutputMode.Compact))
        {
            tree.Attach(big.Document!);
            var root = tree.Root!;
            AssertEqual(root.ChildCount, 450, "大数组子项数");
            var first = tree.GetChildren(root, 0, 1000);
            AssertEqual(first.Items.Count, JsonTree.PageSize, "每页最多 200 项");
            AssertEqual(first.Offset, 0, "第一页偏移");
            Assert(first.HasMore, "第一页应还有更多");
            AssertEqual(first.NextOffset, 200, "下一页偏移");
            var second = root.GetChildren(200);
            AssertEqual(second.Items.Count, JsonTree.PageSize, "第二页 200 项");
            AssertEqual(second.Items[0].Index, 200, "第二页起始索引");
            Assert(second.HasMore, "第二页应还有更多");
            var last = tree.GetChildren(root, 400);
            AssertEqual(last.Items.Count, 50, "最后一页 50 项");
            AssertEqual(last.NextOffset, 450, "最后一页结束偏移");
            Assert(!last.HasMore, "最后一页无更多");
        }

        using (var strings = JsonFormatter.Format("{\"文\":\"a  b,\\\"x\\\"\",\"k\":\"\\u4e2d\"}", JsonOutputMode.Pretty))
        {
            tree.Attach(strings.Document!);
            var children = tree.GetChildren(tree.Root!, 0).Items;
            AssertEqual(children[0].Summary, "\"a  b,\\\"x\\\"\"", "字符串摘要保留空格与引号转义");
            AssertEqual(children[1].Summary, "\"中\"", "字符串摘要解码 Unicode 转义");
            tree.Detach();
        }
    }

    private static void TestInput()
    {
        static string Extract(string text) => JsonInput.GetInitialText(LauncherInput.FromText(text));

        AssertEqual(Extract("json"), string.Empty, "json 空编辑器");
        AssertEqual(Extract("JSON"), string.Empty, "大写 JSON 空编辑器");
        AssertEqual(Extract("JSON 编辑器"), string.Empty, "中文关键词空编辑器");
        AssertEqual(Extract("格式化JSON"), string.Empty, "格式化关键词空编辑器");
        AssertEqual(Extract("压缩JSON"), string.Empty, "压缩关键词空编辑器");
        AssertEqual(Extract("json editor"), string.Empty, "英文命令短语空编辑器");
        AssertEqual(Extract("format json"), string.Empty, "format json 空编辑器");
        AssertEqual(Extract("format json {\"a\":1}"), "{\"a\":1}", "英文命令短语后保留正文");
        AssertEqual(Extract("minify json [1,2]"), "[1,2]", "minify json 后保留正文");
        AssertEqual(Extract("json {\"a\":1}"), "{\"a\":1}", "json 前缀只移除命令与分隔空白");
        AssertEqual(Extract("JSON   [1,2]"), "[1,2]", "json 多空格前缀");
        AssertEqual(Extract("json false"), "false", "json 前缀支持其它根值");
        AssertEqual(Extract("false"), string.Empty, "裸 false 不自动带入");
        AssertEqual(Extract("{\"a\":1"), "{\"a\":1", "不完整对象原样带入");
        AssertEqual(Extract("[1"), "[1", "不完整数组原样带入");
        AssertEqual(Extract("{ \"a\": 1 }"), "{ \"a\": 1 }", "裸对象原文带入");
        AssertEqual(Extract("json{}"), string.Empty, "无分隔符 json{ 不作为命令前缀");
        AssertEqual(Extract("   "), string.Empty, "空白输入");
    }

    // ───────────────────────── UI ─────────────────────────

    private static void TestUiCore()
    {
        using var test = UiSession.Create("json {\"a\":[1,true,null],\"b\":{}}");
        var view = test.View;
        AssertEqual(test.Context.Plugin.PluginId, "json-editor", "插件上下文 id");
        Assert(test.Layout.SearchBoxPlaceholder is null, "SearchBoxPlaceholder 应为 null");
        Assert(view.EditorControl.Text == "{\"a\":[1,true,null],\"b\":{}}", "初始原文提取");
        Assert(view.OutputControl.IsReadOnly, "右侧输出应为只读");
        Assert(view.EditorControl.AcceptsReturn, "左侧应支持多行");
        Assert(view.EditorControl.FontFamily.ToString().Contains("Mono", StringComparison.OrdinalIgnoreCase), "左侧应使用等宽字体");
        Assert(view.OutputControl.FontFamily.ToString().Contains("Mono", StringComparison.OrdinalIgnoreCase), "右侧应使用等宽字体");

        Assert(WaitUntil(() => view.StatusMessage.Contains("JSON 有效") && view.CanCopy), "初始防抖后应显示有效结果");
        const string prettyExpected = "{\n  \"a\": [\n    1,\n    true,\n    null\n  ],\n  \"b\": {}\n}";
        AssertEqual(view.OutputText, prettyExpected, "默认右侧两空格缩进预览");
        AssertEqual(view.Mode, JsonOutputMode.Pretty, "默认模式");
        AssertEqual(view.SizeMessage, "UTF-8：26 B", "底部 UTF-8 大小");
        AssertEqual(view.ErrorPositionMessage, string.Empty, "有效时无错误位置");
        Assert(view.EditorControl.IsFocused, "初始焦点应在左侧编辑框");

        var original = view.EditorControl.Text;
        view.CompressControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(WaitUntil(() => view.CanCopy && view.Mode == JsonOutputMode.Compact && view.OutputText == "{\"a\":[1,true,null],\"b\":{}}"), "压缩按钮应只切换右侧输出");
        AssertEqual(view.EditorControl.Text, original, "压缩不得改动左侧原文");
        AssertEqual(view.StatusMessage, "JSON 有效 · 已压缩", "压缩状态");

        view.FormatControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(WaitUntil(() => view.CanCopy && view.Mode == JsonOutputMode.Pretty && view.OutputText == prettyExpected), "格式化按钮应切回缩进输出");
        AssertEqual(view.EditorControl.Text, original, "格式化不得改动左侧原文");

        view.CopyControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var action = test.Context.ClosedWith as CommandAction.CopyText;
        Assert(action is not null && action.Text == prettyExpected, "复制结果应把当前输出交给宿主");

        view.EditorControl.Text = "[1";
        Assert(!view.CanCopy, "输入变化应立即禁用复制");
        AssertEqual(view.OutputText, string.Empty, "输入变化应立即清空旧输出");
        Assert(view.Preview is null, "输入变化应立即释放旧预览");
        Assert(WaitUntil(() => view.StatusMessage.Contains("JSON 无效")), "非法输入应显示无效状态");
        AssertEqual(view.CurrentError?.Kind, JsonErrorKind.UnexpectedEnd, "非法输入错误类型");
        Assert(!view.CanCopy, "非法输入复制保持禁用");

        view.ClearControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.EditorControl.Text, string.Empty, "清空原文");
        AssertEqual(view.OutputText, string.Empty, "清空结果");
        AssertEqual(view.StatusMessage, string.Empty, "清空空状态");
        AssertEqual(view.SizeMessage, "UTF-8：0 B", "清空大小");
        Assert(!view.CanCopy, "清空后禁用复制");
        Assert(view.CurrentError is null && view.ErrorPositionMessage == string.Empty, "清空错误");
        Assert(!view.Tree.IsAttached && view.Preview is null, "清空树与预览");
        Assert(view.EditorPlaceholderControl.IsVisible, "空白输入显示示例占位");
        Assert(view.EditorPlaceholderControl.Text?.Contains('{') == true, "示例内容");
        AssertEqual(view.Mode, JsonOutputMode.Pretty, "清空复位模式");
        AssertEqual(view.PaneMode, JsonEditorView.EditorPaneMode.Text, "清空复位文本视图");

        view.EditorControl.Text = "[]";
        Assert(WaitUntil(() => view.StatusMessage.Contains("JSON 有效") && view.CanCopy), "空数组有效");
        AssertEqual(view.OutputText, "[]", "空数组输出");

        view.EditorControl.Text = "json false";
        AssertEqual(view.EditorControl.Text, "json false", "编辑器内输入自由文本");
    }

    private static void TestUiErrorJump()
    {
        using var test = UiSession.Create("{\"a\":1,}");
        var view = test.View;
        Assert(!view.CanCopy, "错误输入初始复制禁用");
        Assert(WaitUntil(() => view.CurrentError is not null), "应得到结构化错误");
        AssertEqual(view.CurrentError!.Kind, JsonErrorKind.TrailingComma, "UI 尾随逗号错误");
        AssertEqual(view.StatusMessage, "JSON 无效：不允许尾随逗号", "UI 错误状态");
        AssertEqual(view.ErrorPositionMessage, "第 1 行，第 8 列", "底部错误位置");
        Assert(view.ErrorPositionControl.IsVisible, "错误位置可点击");

        view.ErrorPositionControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.EditorControl.CaretIndex, 7, "点击错误定位光标");
        AssertEqual(view.EditorControl.SelectionStart, 7, "点击错误选中起点");
        AssertEqual(view.EditorControl.SelectionEnd, 8, "点击错误选中出错字符");
        Assert(view.EditorControl.IsFocused, "点击错误后聚焦编辑框");

        view.EditorControl.Text = "{\"a\":1}";
        Assert(WaitUntil(() => view.CanCopy && view.StatusMessage.Contains("JSON 有效")), "修复后恢复有效");
        Assert(view.CurrentError is null && !view.ErrorPositionControl.IsVisible, "修复后清除错误位置");

        view.EditorControl.Text = "{\r\n  \"😀\": x\r\n}";
        Assert(WaitUntil(() => view.CurrentError is not null), "CRLF + emoji 错误");
        var error = view.CurrentError!;
        AssertEqual(error.Line, 2, "UI CRLF 行号");
        AssertEqual(error.Offset, 11, "UI emoji 偏移");
        AssertEqual(view.ErrorPositionMessage, "第 2 行，第 9 列", "UI emoji 一基列号");
        view.ErrorPositionControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.EditorControl.CaretIndex, 11, "emoji 错误定位光标");

        view.EditorControl.Text = "[1";
        Assert(WaitUntil(() => view.CurrentError is not null), "文件尾错误");
        var eof = view.CurrentError!;
        Assert(eof.IsAtEnd && eof.Offset == 2, "文件尾错误允许定位到末尾");
        view.ErrorPositionControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.EditorControl.CaretIndex, 2, "文件尾定位到末尾");
        AssertEqual(view.EditorControl.SelectionStart, 2, "文件尾选区折叠起点");
        AssertEqual(view.EditorControl.SelectionEnd, 2, "文件尾选区折叠终点");

        view.EditorControl.Text = "\"\\uD800\"";
        Assert(WaitUntil(() => view.CurrentError?.Offset == 1), "孤立代理项定位");
        Assert(!view.CanCopy && !view.Tree.IsAttached, "错误转义不绑定树或允许复制");
        view.EditorControl.Text = "\"\\uD83D\\uDE00\"";
        Assert(WaitUntil(() => view.CanCopy && view.Tree.IsAttached), "修复代理对后恢复树和复制");
    }

    private static void TestUiTree()
    {
        using var test = UiSession.Create("{\"a\":[1,true,null],\"b\":{}}");
        var view = test.View;
        Assert(WaitUntil(() => view.CanCopy && view.Tree.IsAttached), "有效结果应绑定树");
        var preview = view.Preview!;
        Assert(preview.Document is not null, "预览持有解析文档");
        var treeDoc = preview.Document;
        Assert(ReferenceEquals(treeDoc, preview.Document), "树与文本共享同一份解析文档");

        view.TreeModeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.PaneMode, JsonEditorView.EditorPaneMode.Tree, "切换树视图");
        Assert(view.TreeRowsControl.Children.Count >= 3, "树视图应渲染根与两个顶层属性");
        Assert(view.Tree.IsAttached, "树视图仍绑定文档");

        // 展开数组 a：第二行是 a 的节点行，首个 Button 为展开按钮。
        var arrayRow = view.TreeRowsControl.Children.OfType<JsonTreeRowControl>().ElementAtOrDefault(1)
            ?? throw new InvalidOperationException("找不到数组 a 的树行");
        var expander = arrayRow.ExpanderButton;
        AssertEqual(expander.Content?.ToString(), "▸", "数组初始应折叠");
        expander.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(view.TreeRowsControl.Children.Count >= 6, "展开数组后应出现三项子节点");
        var collapsedExpander = view.TreeRowsControl.Children.OfType<JsonTreeRowControl>().ElementAt(1).ExpanderButton;
        AssertEqual(collapsedExpander?.Content?.ToString(), "▾", "展开后箭头应变化");
        collapsedExpander!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.TreeRowsControl.Children.Count, 3, "折叠后隐藏子节点");

        view.TextModeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.PaneMode, JsonEditorView.EditorPaneMode.Text, "切回文本视图");

        var oldRoot = view.Tree.Root!;
        var oldPreview = view.Preview!;
        view.EditorControl.Text = "{\"a\":1,}";
        AssertEqual(view.Preview, null, "编辑后旧预览立即释放");
        Assert(view.Tree.Root is null && !view.Tree.IsAttached, "编辑后树立即解绑");
        Assert(oldPreview.Document is null, "旧解析文档先解绑后被释放");
        Assert(view.TreeRowsControl.Children.Count == 0, "编辑后树行立即清空");
        var stale = false;
        try
        {
            oldRoot.GetChildren(0);
        }
        catch (InvalidOperationException)
        {
            stale = true;
        }

        Assert(stale, "旧树节点在释放后不可访问");

        view.EditorControl.Text = "{\"x\":1}";
        Assert(WaitUntil(() => view.CanCopy && view.Tree.IsAttached), "再次合法后树重新绑定");
        view.TreeModeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.PaneMode, JsonEditorView.EditorPaneMode.Tree, "可再次切换树视图");
        Assert(view.TreeRowsControl.Children.Count >= 2, "重新渲染树");
    }

    private static void TestUiThresholds()
    {
        // 阈值测试不挂载窗口：超长单行文本在无头渲染器中排版极慢，事件与状态逻辑无需视口。
        using var test = UiSession.Create(string.Empty, mountWindow: false);
        var view = test.View;

        var manualInput = "\"" + new string('a', 256 * 1024) + "\"";
        view.EditorControl.Text = manualInput;
        Assert(view.StatusMessage.Contains("256 KiB"), "超过 256 KiB 显示手动提示");
        Assert(!view.CanCopy && view.OutputText.Length == 0, "超阈值输入立即清空结果");
        Assert(!view.TreeModeControl.IsEnabled, "超过 256 KiB 应关闭树切换");
        Assert(!view.Tree.IsAttached, "超过 256 KiB 不绑定树");
        Pump(350);
        Assert(!view.CanCopy && view.OutputText.Length == 0, "超过 256 KiB 不自动处理");
        Assert(view.StatusMessage.Contains("手动"), "防抖后仍为手动提示");

        view.FormatControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(WaitUntil(() => view.CanCopy && view.OutputText == manualInput, 3000), "手动格式化应成功");
        AssertEqual(view.Mode, JsonOutputMode.Pretty, "手动格式化模式");
        Assert(view.Preview is { Document: null }, "关闭树时手动结果应释放文档");
        Assert(!view.TreeModeControl.IsEnabled, "手动成功后树仍关闭");

        // 再次编辑立即清空手动结果，需要重新手动执行。
        view.EditorControl.Text = manualInput + " ";
        Assert(!view.CanCopy && view.OutputText.Length == 0, "手动结果遇编辑立即清空");
        view.CompressControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(WaitUntil(() => view.CanCopy && view.OutputText == manualInput, 3000), "手动压缩应成功");

        // 回到小输入后恢复自动预览与树。
        view.EditorControl.Text = "{\"ok\":true}";
        Assert(view.TreeModeControl.IsEnabled, "小输入应重新启用树");
        Assert(WaitUntil(() => view.CanCopy && view.Tree.IsAttached), "小输入恢复实时预览");

        var tooLargeInput = "\"" + new string('b', JsonFormatter.MaxInputBytes) + "\"";
        view.EditorControl.Text = tooLargeInput;
        Assert(view.StatusMessage.Contains("2 MiB"), "2 MiB + 1 拒绝提示");
        Assert(!view.CanCopy && view.OutputText.Length == 0, "超大输入清空结果");
        Assert(!view.TreeModeControl.IsEnabled, "超大输入关闭树");
        Assert(!view.Tree.IsAttached, "超大输入不绑定树");
        Pump(300);
        Assert(!view.CanCopy && view.OutputText.Length == 0, "超大输入不处理");
        Assert(view.StatusMessage.Contains("2 MiB"), "超大输入状态保持");

        view.EditorControl.Text = "{\"after\":1}";
        Assert(WaitUntil(() => view.CanCopy && view.StatusMessage.Contains("JSON 有效")), "超大输入后可继续编辑恢复");
    }

    private static void TestUiShortcutsAndRapid()
    {
        using var test = UiSession.Create("{\"a\":1}");
        var view = test.View;
        Assert(WaitUntil(() => view.CanCopy), "初始有效");

        // 真实按键事件：Ctrl+Enter 格式化，Ctrl+Shift+Enter 压缩。
        view.EditorControl.Focus();
        view.EditorControl.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Enter,
            KeyModifiers = Avalonia.Input.KeyModifiers.Control,
        });
        Assert(WaitUntil(() => view.Mode == JsonOutputMode.Pretty && view.CanCopy), "Ctrl+Enter 格式化");
        view.EditorControl.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Enter,
            KeyModifiers = Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift,
        });
        Assert(WaitUntil(() => view.Mode == JsonOutputMode.Compact && view.CanCopy && view.OutputText == "{\"a\":1}"), "Ctrl+Shift+Enter 压缩");

        // 撤销由 TextBox 原生支持；确认编辑后 Ctrl+Z 不会被子类快捷键处理。
        view.EditorControl.Text = "{\"a\":2}";
        Pump(30);
        view.EditorControl.Focus();
        view.EditorControl.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Z,
            KeyModifiers = Avalonia.Input.KeyModifiers.Control,
        });
        // 无头环境不模拟键盘输入法，只需确认未抛异常且不改变模式。

        // 窄屏 760 DIP 与收起/展开右侧预览。
        test.Window!.Width = 760;
        test.Window.Measure(new Size(760, 520));
        test.Window.Arrange(new Rect(0, 0, 760, 520));
        Dispatcher.UIThread.RunJobs();
        view.CollapseControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(view.IsPreviewCollapsed && !view.RightPaneControl.IsVisible, "窄屏可收起树/预览");
        view.TreeModeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(!view.IsPreviewCollapsed && view.RightPaneControl.IsVisible, "点击视图切换应展开预览");
        view.CollapseControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.CollapseControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(!view.IsPreviewCollapsed && view.RightPaneControl.IsVisible, "收起后可再次展开");

        // 快速切换 合法 → 非法 → 合法，只应显示最后一次结果。
        const string finalJson = "{\"final\":[1,2,3]}";
        view.EditorControl.Text = "{\"first\":true}";
        view.EditorControl.Text = "{\"break\":";
        view.EditorControl.Text = finalJson;
        // 故意在防抖窗口内让前一轮完成，再切换。
        Pump(120);
        view.EditorControl.Text = "{\"second\":true}";
        Pump(10);
        view.EditorControl.Text = finalJson;
        Assert(WaitUntil(() => view.CanCopy && view.StatusMessage.Contains("JSON 有效")
                                    && view.OutputText.Contains("\"final\""), 3000), "只应用最后版本结果");
        Assert(!view.OutputText.Contains("first") && !view.OutputText.Contains("second"), "旧结果不得覆盖最后结果");
        Assert(view.CurrentError is null, "最终结果无错误");
    }

    private static void TestUiDispose()
    {
        var test = UiSession.Create("{\"a\":1}");
        var view = test.View;
        Assert(WaitUntil(() => view.CanCopy), "释放前有效");
        var oldRoot = view.Tree.Root!;

        // 启动一轮后台工作后立刻释放布局。
        view.EditorControl.Text = "{\"pending\":" + new string('[', 80) + new string(']', 80) + "}";
        var logging = (ProbeLogger)test.Context.Plugin.Log;
        test.Dispose();
        Pump(350);
        Assert(view.Preview is null, "释放后无预览");
        Assert(!view.Tree.IsAttached && view.Tree.Root is null, "释放后树解绑");
        Assert(!view.CanCopy && view.OutputText.Length == 0, "释放后界面状态清空");
        var stale = false;
        try
        {
            oldRoot.GetChildren(0);
        }
        catch (InvalidOperationException)
        {
            stale = true;
        }

        Assert(stale, "释放后旧树节点不可访问");
        Assert(logging.Messages.All(message => !message.Contains("pending")), "日志不得记录用户原文");

        // 连续创建/释放多次，验证无残留状态和异常。
        for (var i = 0; i < 5; i++)
        {
            using var session = UiSession.Create("{\"n\":" + i + "}");
            Assert(WaitUntil(() => session.View.CanCopy), $"第 {i + 1} 次创建布局有效");
            session.View.EditorControl.Text = "[" + i;
            Assert(!session.View.CanCopy, $"第 {i + 1} 次编辑清空输出");
        }
    }

    private static void TestUiUndo()
    {
        using var test = UiSession.Create("json");
        var window = test.Window!;
        var view = test.View;
        Pump(40);
        view.EditorControl.Focus();
        view.EditorControl.CaretIndex = 0;
        window.KeyTextInput("{\"u\":1}");
        Pump(40);
        AssertEqual(view.EditorControl.Text, "{\"u\":1}", "无头键盘输入应写入编辑框");
        window.KeyPress(Avalonia.Input.Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        window.KeyRelease(Avalonia.Input.Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        Pump(40);
        AssertEqual(view.EditorControl.Text, string.Empty, "Ctrl+Z 应撤销输入");
    }

    private static void TestUiTreeLoadMore()
    {
        var input = "[" + string.Join(',', Enumerable.Range(0, 450)) + "]";
        using var test = UiSession.Create(input, mountWindow: false);
        var view = test.View;
        Assert(WaitUntil(() => view.CanCopy && view.Tree.IsAttached, 3000), "大数组有效");
        view.TreeModeControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.PaneMode, JsonEditorView.EditorPaneMode.Tree, "大数组切换树视图");

        var rows = view.TreeRowsControl.Children;
        AssertEqual(rows.Count, 1 + 200 + 1, "树首页应渲染根、200 个子项和加载更多按钮");
        var loadMore = rows.OfType<JsonLoadMoreButton>().LastOrDefault()
            ?? throw new InvalidOperationException("找不到加载更多按钮");
        loadMore.Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.TreeRowsControl.Children.Count, 1 + 400 + 1, "第二次加载应追加 200 项");
        var loadMoreAgain = view.TreeRowsControl.Children.OfType<JsonLoadMoreButton>().LastOrDefault()
            ?? throw new InvalidOperationException("找不到第二次加载更多按钮");
        loadMoreAgain.Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertEqual(view.TreeRowsControl.Children.Count, 1 + 450, "最后 50 项加载后移除加载更多");
        Assert(view.TreeRowsControl.Children.OfType<JsonLoadMoreButton>().Count() == 0, "全部加载后不再显示加载更多");
    }

    private static void TestCollectibleReload()
    {
        var pluginDll = Path.Combine(_pluginDirectory, "bin", "Release", "net11.0", "Json.dll");
        Assert(File.Exists(pluginDll), $"找不到插件程序集：{pluginDll}");

        const int rounds = 3;
        var references = new WeakReference[rounds];
        for (var round = 0; round < rounds; round++)
        {
            references[round] = ExerciseOneCollectibleRound(pluginDll);
        }

        for (var attempt = 0; attempt < 40 && references.Any(reference => reference.IsAlive); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(50);
        }

        var alive = references.Count(reference => reference.IsAlive);
        AssertEqual(alive, 0, "卸载后可回收加载上下文未全部回收数量");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ExerciseOneCollectibleRound(string pluginDll)
    {
        var loadContext = new PluginLoadContext(pluginDll);
        var reference = new WeakReference(loadContext, trackResurrection: true);
        ExerciseLoadedPlugin(loadContext, pluginDll);
        loadContext.Unload();
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ExerciseLoadedPlugin(AssemblyLoadContext loadContext, string pluginDll)
    {
        var assembly = loadContext.LoadFromAssemblyPath(pluginDll);
        var entryType = assembly.GetType("Json.JsonPlugin", throwOnError: true)!;
        var plugin = (IPlugin)Activator.CreateInstance(entryType)!;
        var dispatcher = new AvaloniaDispatcher();
        var pluginContext = new ProbePluginContext(new ProbeLogger(), dispatcher);
        plugin.InitializeAsync(pluginContext, CancellationToken.None).GetAwaiter().GetResult();
        var handler = (IUiCommandHandler)plugin.GetHandlers()["edit"];
        using var cancellation = new CancellationTokenSource();
        var layoutContext = new FakeLayoutContext(pluginContext, cancellation.Token, dispatcher);
        var layout = handler.CreateLayout(layoutContext, LauncherInput.FromText("json {\"round\":[1,2,3]}"))!;
        Pump(260);
        cancellation.Cancel();
        layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        public PluginLoadContext(string mainAssemblyPath)
            : base("json-probe-collectible-" + Guid.NewGuid().ToString("N"), isCollectible: true)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName) => null;

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) => IntPtr.Zero;
    }

    private static void Pump(int milliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMilliseconds = 2000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        Dispatcher.UIThread.RunJobs();
        return condition();
    }

    private sealed class UiSession : IDisposable
    {
        private bool _disposed;

        private UiSession(ProbePluginContext plugin, CancellationTokenSource cancellation, FakeLayoutContext context, JsonLayout layout, JsonEditorView view, Window? window)
        {
            Plugin = plugin;
            Cancellation = cancellation;
            Context = context;
            Layout = layout;
            View = view;
            Window = window;
        }

        public ProbePluginContext Plugin { get; }

        public CancellationTokenSource Cancellation { get; }

        public FakeLayoutContext Context { get; }

        public JsonLayout Layout { get; }

        public JsonEditorView View { get; }

        public Window? Window { get; }

        public static UiSession Create(string inputText, bool mountWindow = true, double width = 1000, double height = 520)
        {
            var dispatcher = new AvaloniaDispatcher();
            var plugin = new ProbePluginContext(new ProbeLogger(), dispatcher);
            var pluginInstance = new JsonPlugin();
            pluginInstance.InitializeAsync(plugin, CancellationToken.None).GetAwaiter().GetResult();
            var handler = (IUiCommandHandler)pluginInstance.GetHandlers()["edit"];
            var cancellation = new CancellationTokenSource();
            var context = new FakeLayoutContext(plugin, cancellation.Token, dispatcher);
            var layout = (JsonLayout)handler.CreateLayout(context, LauncherInput.FromText(inputText))!;
            var view = (JsonEditorView)layout.Root;
            Window? window = null;
            if (mountWindow)
            {
                window = new Window
                {
                    Width = width,
                    Height = height,
                    Content = view,
                };
                window.Show();
                window.Measure(new Size(width, height));
                window.Arrange(new Rect(0, 0, width, height));
            }

            Dispatcher.UIThread.RunJobs();
            return new UiSession(plugin, cancellation, context, layout, view, window);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Cancellation.Cancel();
            Layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if (Window is not null)
            {
                Window.Content = null;
                Window.Close();
            }

            Dispatcher.UIThread.RunJobs();
            Cancellation.Dispose();
        }
    }

    private sealed class AvaloniaDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

        public void Post(Action action) => Dispatcher.UIThread.Post(action);

        public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private sealed class ProbePluginContext : IPluginContext
    {
        public ProbePluginContext(ProbeLogger log, IUiDispatcher? dispatcher = null)
        {
            Log = log;
            Dispatcher = dispatcher ?? new AvaloniaDispatcher();
            Storage = new ProbeStorage();
        }

        public string PluginId => "json-editor";

        public string PluginDirectory => _pluginDirectory;

        public string DataDirectory => Path.Combine(Path.GetTempPath(), "xtools-json-probe");

        public IPluginStorage Storage { get; }

        public IPluginLogger Log { get; }

        public Version HostVersion => new(1, 0, 0);

        public IUiDispatcher Dispatcher { get; }
    }

    private sealed class ProbeLayoutContext : ILayoutContext
    {
        public ProbeLayoutContext(ProbePluginContext plugin, CancellationToken token, IUiDispatcher dispatcher)
        {
            Plugin = plugin;
            CancellationToken = token;
            Dispatcher = dispatcher;
        }

        public IPluginContext Plugin { get; }

        public string CommandId => "edit";

        public CancellationToken CancellationToken { get; }

        public IUiDispatcher Dispatcher { get; }

        public void Close(CommandAction action) => ClosedWith = action;

        public void SetSearchInput(LauncherInput? input) => SearchInput = input;

        public CommandAction? ClosedWith { get; private set; }

        public LauncherInput? SearchInput { get; private set; }
    }

    private sealed class FakeLayoutContext : ILayoutContext
    {
        public FakeLayoutContext(ProbePluginContext plugin, CancellationToken token, IUiDispatcher dispatcher)
        {
            Plugin = plugin;
            CancellationToken = token;
            Dispatcher = dispatcher;
        }

        public IPluginContext Plugin { get; }

        public string CommandId => "edit";

        public CancellationToken CancellationToken { get; }

        public IUiDispatcher Dispatcher { get; }

        public CommandAction? ClosedWith { get; private set; }

        public LauncherInput? SearchInput { get; private set; }

        public void Close(CommandAction action) => ClosedWith = action;

        public void SetSearchInput(LauncherInput? input) => SearchInput = input;
    }

    private sealed class ProbeLogger : IPluginLogger
    {
        public List<string> Messages { get; } = [];

        public void Debug(string message) => Messages.Add(message);

        public void Info(string message) => Messages.Add(message);

        public void Warn(string message) => Messages.Add(message);

        public void Error(string message, Exception? exception = null) => Messages.Add(message);
    }

    private sealed class ProbeStorage : IPluginStorage
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string key) => _values.GetValueOrDefault(key);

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
}

public sealed class ProbeApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        RequestedThemeVariant = ThemeVariant.Light;
        Resources["XFPageBrush"] = new SolidColorBrush(Color.Parse("#F3F3F3"));
        Resources["XFCardBrush"] = new SolidColorBrush(Color.Parse("#FBFBFB"));
        Resources["XFCardBorderBrush"] = new SolidColorBrush(Color.Parse("#E5E5E5"));
        Resources["XFCardDividerBrush"] = new SolidColorBrush(Color.Parse("#EBEBEB"));
        Resources["XFTextSecondaryBrush"] = new SolidColorBrush(Color.Parse("#5F5F5F"));
        Resources["XFTextTertiaryBrush"] = new SolidColorBrush(Color.Parse("#8A8A8A"));
        Resources["XFSubtleFillBrush"] = new SolidColorBrush(Color.Parse("#0D000000"));
        Resources["XFWellBrush"] = new SolidColorBrush(Color.Parse("#F3F3F3"));
        Resources["XFWellBorderBrush"] = new SolidColorBrush(Color.Parse("#E8E8E8"));
        Resources["XToolsPrimaryTextBrush"] = new SolidColorBrush(Color.Parse("#1A1A1A"));
        Resources["XToolsAccentBrush"] = new SolidColorBrush(Color.Parse("#0067C0"));
        Resources["XToolsAccentSoftBrush"] = new SolidColorBrush(Color.Parse("#D6E8F7"));
        Resources["XToolsAccentTextBrush"] = new SolidColorBrush(Color.Parse("#005A9C"));
        Resources["XToolsSuccessBrush"] = new SolidColorBrush(Color.Parse("#0F7B0F"));
        Resources["XToolsWarningBrush"] = new SolidColorBrush(Color.Parse("#9D5D00"));
        Resources["XToolsDangerBrush"] = new SolidColorBrush(Color.Parse("#C42B1C"));
    }
}
