using XTools.Contracts;
using Encode.Services;
using Encode.Views;
using Encode.Localization;

namespace Encode;

/// <summary>
/// 编码转换工具插件入口。仅负责路由：把命令输入解析为面板初始状态并创建新的布局。
/// Entry point of the encoding converter plugin. Routing only: parses the command input into the panel's
/// initial state and creates a fresh layout.
/// </summary>
public sealed class EncodePlugin : IPlugin
{
    private IPluginContext? _context;

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.Log.Info("编码转换工具已初始化。");
        return Task.CompletedTask;
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        if (_context is null)
        {
            throw new InvalidOperationException(Strings.encode_encode_plugin_001.CurrentValue);
        }

        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["convert"] = new ConvertHandler(_context),
        };
    }

    public ValueTask DisposeAsync()
    {
        _context = null;
        return ValueTask.CompletedTask;
    }
}

/// <summary>“编码转换”界面命令处理器。</summary>
internal sealed class ConvertHandler : IUiCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input) => EncodeInputParser.IsCandidate(input.Text);

    private readonly IPluginContext _plugin;

    public ConvertHandler(IPluginContext plugin)
    {
        _plugin = plugin;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        var initial = EncodeInputParser.Parse(input?.Text);
        return new EncodeLayout(context, initial);
    }
}
