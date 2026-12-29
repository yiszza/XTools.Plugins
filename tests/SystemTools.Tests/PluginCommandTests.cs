using System.Text.Json;
using Echoes;
using XTools.Contracts;
using SystemTools;
using Xunit;

namespace SystemTools.Tests;

/// <summary>清单与处理器必须一一对应，结果命令必须返回可用数据。</summary>
public sealed class PluginCommandTests
{
    [Fact]
    public async Task 清单命令与处理器一一对应且返回类型匹配()
    {
        var plugin = new SystemToolsPlugin();
        await plugin.InitializeAsync(new FakePluginContext(), CancellationToken.None);
        var handlers = plugin.GetHandlers();

        var manifest = ReadManifestCommands();
        Assert.NotEmpty(manifest);

        foreach (var (id, returnType) in manifest)
        {
            Assert.True(handlers.ContainsKey(id), $"清单命令 {id} 没有对应处理器");
            var handler = handlers[id];
            if (string.Equals(returnType, "action", StringComparison.Ordinal))
            {
                Assert.IsAssignableFrom<IActionCommandHandler>(handler);
            }
            else if (string.Equals(returnType, "results", StringComparison.Ordinal))
            {
                Assert.IsAssignableFrom<IResultsCommandHandler>(handler);
            }
            else
            {
                Assert.IsAssignableFrom<IUiCommandHandler>(handler);
            }
        }

        foreach (var id in handlers.Keys)
        {
            Assert.True(
                manifest.Any(command => string.Equals(command.Id, id, StringComparison.Ordinal)),
                $"处理器 {id} 没有写进清单，用户搜索不到");
        }
    }

    [Fact]
    public async Task 磁盘空间列出已就绪磁盘并在选中时打开()
    {
        var context = CreateCommandContext();
        var handler = new DiskSpaceHandler(context.Plugin);

        var items = await handler.QueryAsync(context, LauncherInput.FromText("disks"));

        Assert.NotEmpty(items);
        Assert.Equal(items.Count, items.Select(item => item.Id).Distinct().Count());
        foreach (var item in items)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.False(string.IsNullOrWhiteSpace(item.Subtitle));
        }

        var first = items[0];
        if (Directory.Exists(first.Id))
        {
            var action = await handler.ActivateAsync(context, LauncherInput.FromText("disks"), first.Id);
            var open = Assert.IsType<CommandAction.OpenPath>(action);
            Assert.Equal(first.Id, open.Path);
        }
    }

    [Fact]
    public async Task 系统概览包含版本与内存等条目并支持复制()
    {
        var context = CreateCommandContext();
        var handler = new SystemSummaryHandler(context.Plugin);

        var items = await handler.QueryAsync(context, LauncherInput.FromText("system summary"));

        var ids = items.Select(item => item.Id).ToList();
        Assert.Contains("version", ids);
        Assert.Contains("uptime", ids);
        Assert.Contains("cpu", ids);
        Assert.Contains("host", ids);
        Assert.All(items, item => Assert.False(string.IsNullOrWhiteSpace(item.Subtitle)));

        var version = items.First(item => item.Id == "version");
        var action = await handler.ActivateAsync(context, LauncherInput.FromText("system summary"), "version");
        var copy = Assert.IsType<CommandAction.CopyText>(action);
        Assert.Equal(version.Title, copy.Text);
    }

    [Fact]
    public async Task 系统设置页面结果项跟随界面语言()
    {
        var context = CreateCommandContext();
        var handler = new SysPagesHandler(context.Plugin);
        var original = Thread.CurrentThread.CurrentUICulture;
        var originalEchoes = TranslationProvider.Culture;
        try
        {
            var englishCulture = new System.Globalization.CultureInfo("en-US");
            Thread.CurrentThread.CurrentUICulture = englishCulture;
            TranslationProvider.SetCulture(englishCulture);
            var english = await handler.QueryAsync(context, LauncherInput.FromText("settings pages"));
            Assert.Contains(english, item => item.Title == "Display");

            var chineseCulture = new System.Globalization.CultureInfo("zh-CN");
            Thread.CurrentThread.CurrentUICulture = chineseCulture;
            TranslationProvider.SetCulture(chineseCulture);
            var chinese = await handler.QueryAsync(context, LauncherInput.FromText("settings pages"));
            Assert.Contains(chinese, item => item.Title == "显示");
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = original;
            TranslationProvider.SetCulture(originalEchoes);
        }
    }

    private static List<(string Id, string ReturnType)> ReadManifestCommands()
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(PluginCommandTests).Assembly.Location)!, "plugin.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document
            .RootElement.GetProperty("commands")
            .EnumerateArray()
            .Select(command => (
                command.GetProperty("id").GetString() ?? string.Empty,
                command.GetProperty("returnType").GetString() ?? string.Empty))
            .ToList();
    }

    private static CommandContext CreateCommandContext() => new()
    {
        Plugin = new FakePluginContext(),
        CommandId = "test",
        CancellationToken = CancellationToken.None,
        Dispatcher = new NoopDispatcher(),
    };

    private sealed class FakePluginContext : IPluginContext
    {
        public string PluginId => "systemtools";

        public string PluginDirectory => AppContext.BaseDirectory;

        public string DataDirectory => Path.GetTempPath();

        public IPluginStorage Storage => throw new NotSupportedException();

        public IPluginLogger Log { get; } = new NoopLogger();

        public Version HostVersion => new(1, 3);
    }

    private sealed class NoopLogger : IPluginLogger
    {
        public void Debug(string message)
        {
        }

        public void Info(string message)
        {
        }

        public void Warn(string message)
        {
        }

        public void Error(string message, Exception? exception = null)
        {
        }
    }

    private sealed class NoopDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Post(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
