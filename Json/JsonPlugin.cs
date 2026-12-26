using XTools.Contracts;
using Json.Views;
using Json.Services;

namespace Json;

/// <summary>
/// JSON 编辑器插件入口：提供 <c>edit</c> 界面命令，在启动器中挂载可实时校验、格式化、压缩、
/// 浏览树并复制结果的 JSON 编辑面板。
/// </summary>
public sealed class JsonPlugin : IPlugin
{
    private bool _disposed;

    /// <summary>创建插件实例；宿主通过公开无参构造函数加载。</summary>
    public JsonPlugin()
    {
    }

    /// <inheritdoc />
    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(JsonPlugin));
        }

        context.Log.Info("JSON 编辑器插件已初始化。");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(JsonPlugin));
        }

        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["edit"] = new JsonEditHandler(),
        };
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }

    /// <summary>“编辑 JSON”界面命令处理器：每次激活创建全新布局。</summary>
    private sealed class JsonEditHandler : IUiCommandHandler, IInputMatcher
    {
        public bool CanMatch(LauncherInput input) => JsonInput.IsCandidate(input.Text);

        public ILayout? CreateLayout(ILayoutContext context, LauncherInput input) =>
            new JsonLayout(context, input);
    }
}
