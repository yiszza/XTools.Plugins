using System.Globalization;
using Echoes;
using SystemTools;
using XTools.Contracts;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SystemTools.Tests;

/// <summary>高危动作必须在用户明确确认后才执行，取消或确认界面异常时默认拒绝。</summary>
public sealed class ConfirmationTests
{
    private static readonly string[] ExpectedHighRiskCommands =
    [
        "sleep",
        "shutdown",
        "restart",
        "empty-recycle",
        "restart-explorer",
    ];

    [Fact]
    public async Task 高危命令均包装为确认处理器()
    {
        var plugin = new SystemToolsPlugin();
        await plugin.InitializeAsync(new FakePluginContext(), CancellationToken.None);
        var handlers = plugin.GetHandlers();

        Assert.Equal(
            ExpectedHighRiskCommands.OrderBy(id => id),
            DangerousActionPrompts.CommandIds.OrderBy(id => id));

        foreach (var commandId in ExpectedHighRiskCommands)
        {
            var handler = Assert.IsAssignableFrom<IActionCommandHandler>(handlers[commandId]);
            Assert.IsType<ConfirmationRequiredHandler>(handler);
            Assert.True(handler.PreserveLauncherOnHotkey, $"{commandId} 的确认框应保留启动器作为所属窗口");
        }

        Assert.IsNotType<ConfirmationRequiredHandler>(handlers["lock"]);
    }

    [Fact]
    public async Task 取消确认时普通执行与快捷键都不执行原动作()
    {
        var inner = new RecordingHandler();
        var confirmation = new RecordingConfirmationService { Answer = false };
        var prompt = new ConfirmationPrompt("确认关机？", "电脑将立即关闭。", "关机", "取消");
        var handler = new ConfirmationRequiredHandler(
            new FakePluginContext(),
            "shutdown",
            inner,
            () => prompt,
            confirmation);
        var commandContext = CreateCommandContext();

        var action = await handler.ExecuteAsync(commandContext, LauncherInput.FromText("shutdown"));
        var keepOpen = Assert.IsType<CommandAction.KeepOpen>(action);
        Assert.Null(keepOpen.Toast);
        Assert.Equal(0, inner.Calls);
        Assert.Equal(1, confirmation.Calls);
        Assert.Equal(prompt, confirmation.LastPrompt);

        action = await handler.ExecuteHotkeyAsync(commandContext, LauncherInput.FromText("shutdown"));
        keepOpen = Assert.IsType<CommandAction.KeepOpen>(action);
        Assert.Null(keepOpen.Toast);
        Assert.Equal(0, inner.Calls);
        Assert.Equal(2, confirmation.Calls);
    }

    [Fact]
    public async Task 用户确认后才执行原动作并保留其结果()
    {
        var expected = new CommandAction.KeepOpen("已完成");
        var inner = new RecordingHandler { Result = expected };
        var confirmation = new RecordingConfirmationService { Answer = true };
        var handler = new ConfirmationRequiredHandler(
            new FakePluginContext(),
            "empty-recycle",
            inner,
            () => new ConfirmationPrompt("确认清空回收站？", "无法恢复。", "清空回收站", "取消"),
            confirmation);

        var action = await handler.ExecuteAsync(CreateCommandContext(), LauncherInput.FromText("empty recycle"));

        Assert.Same(expected, action);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(1, confirmation.Calls);
    }

    [Fact]
    public async Task 确认界面异常时按拒绝处理并提示用户()
    {
        var inner = new RecordingHandler();
        var confirmation = new RecordingConfirmationService { Throw = true };
        var handler = new ConfirmationRequiredHandler(
            new FakePluginContext(),
            "restart",
            inner,
            () => new ConfirmationPrompt("确认重启？", "电脑将立即重启。", "重启", "取消"),
            confirmation);

        var action = await handler.ExecuteAsync(CreateCommandContext(), LauncherInput.FromText("restart"));

        var keepOpen = Assert.IsType<CommandAction.KeepOpen>(action);
        Assert.False(string.IsNullOrWhiteSpace(keepOpen.Toast));
        Assert.Equal(0, inner.Calls);
    }

    [Fact]
    public void 高危动作确认文案跟随界面语言()
    {
        var original = Thread.CurrentThread.CurrentUICulture;
        var originalEchoes = TranslationProvider.Culture;
        try
        {
            var english = new CultureInfo("en-US");
            Thread.CurrentThread.CurrentUICulture = english;
            TranslationProvider.SetCulture(english);
            var shutdownEn = DangerousActionPrompts.Create("shutdown");
            Assert.Equal("Shut down now?", shutdownEn.Title);
            Assert.Equal("Shut down", shutdownEn.ConfirmText);
            Assert.Equal("Cancel", shutdownEn.CancelText);
            Assert.Contains("Unsaved work", shutdownEn.Message);

            foreach (var commandId in ExpectedHighRiskCommands)
            {
                var prompt = DangerousActionPrompts.Create(commandId);
                Assert.False(string.IsNullOrWhiteSpace(prompt.Title));
                Assert.False(string.IsNullOrWhiteSpace(prompt.Message));
                Assert.False(string.IsNullOrWhiteSpace(prompt.ConfirmText));
                Assert.False(string.IsNullOrWhiteSpace(prompt.CancelText));
            }

            var chinese = new CultureInfo("zh-CN");
            Thread.CurrentThread.CurrentUICulture = chinese;
            TranslationProvider.SetCulture(chinese);
            var shutdownZh = DangerousActionPrompts.Create("shutdown");
            Assert.Equal("确认关机？", shutdownZh.Title);
            Assert.Equal("关机", shutdownZh.ConfirmText);
            Assert.Equal("取消", shutdownZh.CancelText);
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = original;
            TranslationProvider.SetCulture(originalEchoes);
        }
    }

    private static CommandContext CreateCommandContext() => new()
    {
        Plugin = new FakePluginContext(),
        CommandId = "test",
        CancellationToken = CancellationToken.None,
        Dispatcher = new NoopDispatcher(),
    };

    private sealed class RecordingHandler : ICommandHandler, IActionCommandHandler
    {
        public int Calls { get; private set; }

        public CommandAction Result { get; init; } = new CommandAction.KeepOpen("done");

        public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingConfirmationService : IConfirmationService
    {
        public bool Answer { get; init; }

        public bool Throw { get; init; }

        public int Calls { get; private set; }

        public ConfirmationPrompt? LastPrompt { get; private set; }

        public Task<bool> ConfirmAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
        {
            Calls++;
            LastPrompt = prompt;
            if (Throw)
            {
                throw new InvalidOperationException("模拟确认窗口不可用");
            }

            return Task.FromResult(Answer);
        }
    }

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
